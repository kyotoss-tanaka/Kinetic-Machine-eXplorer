using System;
using System.Collections.Generic;
using System.Linq;
using Parameters;
using UnityEngine;
using PixyzMetadata = UnityEngine.Pixyz.UnitySDK.Components.Metadata;

/// <summary>
/// 可動範囲（機械の端）を CAD から推定する（KMXTool で可動範囲を入れていないユニットだけに使う）。
/// - シリンダ・スライドテーブル・ロータリアクチュエータ：CAD の購入品の型式（KSS購入品型式）からストローク mm・回転角 ° を読む。
///   どのシリンダがユニットを動かしているかは、モータ負荷（MotorLoadMonitor）と同じ探し方：
///   親のユニットが動かす部分の中で一番近い物、無ければ自分のパスから 3 段上まで（ほかのユニットの動く範囲の中は除く）。
///   その途中でサーボモータの方が近ければ、モータの軸なので推定しない
/// </summary>
public static class StrokeEstimator
{
    private const string PropBuyName = "KSS購入品品名";
    private const string PropBuyCode = "KSS購入品型式";
    private const int SearchLevels = 3;

    /// <summary>推定の結果（value：直動 mm・回転 °、note：どこから出したか）</summary>
    public class Result
    {
        public float value;
        public bool rotary;
        public string code;
        public string note;
    }

    /// <summary>モータの直動の推定の結果（今の位置から動ける量。動作オブジェクトの親のローカル、m）</summary>
    public class GuideResult
    {
        /// <summary>動ける範囲（動作オブジェクトの親のローカルで、動く向きの位置 m。測った時の姿勢から出した、姿勢によらない値）</summary>
        public float minPos;
        public float maxPos;
        public string note;
    }

    /// <summary>LM ガイド・プーリ（3D の形で端を測る部品）</summary>
    private enum GuideKind { Lm, Pulley }

    private static List<(string path, DriveCatalog.Kind kind, string code)> buys;
    private static List<(string path, GuideKind kind, string code)> guides;
    private static readonly Dictionary<UnitSetting, GuideResult> guideCache = new();
    private static readonly Dictionary<string, List<MeshFilter>> meshCache = new();
    private static int builtFrom = -1;
    private static Dictionary<GameObject, string> builtDict;
    private static readonly Dictionary<UnitSetting, Result> cache = new();

    /// <summary>CAD の購入品（サーボとシリンダ）を集める（読み込み直した時だけ作り直す）</summary>
    private static void Build()
    {
        var dict = GlobalScript.designPaths;
        if ((buys != null) && ReferenceEquals(dict, builtDict) && (dict.Count == builtFrom))
        {
            return;
        }
        builtDict = dict;
        builtFrom = dict.Count;
        cache.Clear();
        guideCache.Clear();
        meshCache.Clear();
        pathIndex = null;
        var list = new List<(string path, DriveCatalog.Kind kind, string code)>();
        var glist = new List<(string path, GuideKind kind, string code)>();
        foreach (var kv in dict)
        {
            if (kv.Key == null)
            {
                continue;
            }
            var md = kv.Key.GetComponent<PixyzMetadata>();
            if (md == null)
            {
                continue;
            }
            Dictionary<string, string> p;
            try
            {
                p = md.getProperties();
            }
            catch
            {
                continue;
            }
            if (p == null)
            {
                continue;
            }
            p.TryGetValue(PropBuyName, out var name);
            p.TryGetValue(PropBuyCode, out var code);
            var kind = DriveCatalog.Classify(name, code);
            var path = kv.Value.Replace('\\', '/');
            if ((kind == DriveCatalog.Kind.Servo) || (kind == DriveCatalog.Kind.Cylinder))
            {
                list.Add((path, kind, code ?? ""));
            }
            else if (kind == DriveCatalog.Kind.Pulley)
            {
                glist.Add((path, GuideKind.Pulley, code ?? ""));
            }
            else if (IsLmGuide(name))
            {
                glist.Add((path, GuideKind.Lm, code ?? ""));
            }
        }
        // LM ガイド・プーリも、同じ部品の下の節は除く
        glist.Sort((a, b) => a.path.Length.CompareTo(b.path.Length));
        guides = new List<(string path, GuideKind kind, string code)>();
        foreach (var g in glist)
        {
            if (!guides.Exists(t => (t.code == g.code) && g.path.StartsWith(t.path + "/", StringComparison.Ordinal)))
            {
                guides.Add(g);
            }
        }
        // 同じ部品の下の節にも同じプロパティが付くことがあるので、型式ごとに一番上の節だけにする
        list.Sort((a, b) => a.path.Length.CompareTo(b.path.Length));
        buys = new List<(string path, DriveCatalog.Kind kind, string code)>();
        foreach (var b in list)
        {
            if (!buys.Exists(t => (t.code == b.code) && b.path.StartsWith(t.path + "/", StringComparison.Ordinal)))
            {
                buys.Add(b);
            }
        }
    }

    /// <summary>LM ガイドの品名か（LMガイド・LMブロック・リニアガイド・ミニチュアガイドなど。半角カナは全角にして見る）</summary>
    private static bool IsLmGuide(string name)
    {
        var n = (name ?? "").Normalize(System.Text.NormalizationForm.FormKC).ToUpperInvariant();
        var flat = n.Replace("ー", "").Replace("-", "");
        return (n.Contains("LM") && (n.Contains("ガイド") || n.Contains("ブロック") || flat.Contains("レル")))
            || flat.Contains("リニアガイド") || flat.Contains("リニアウエイ") || flat.Contains("リニアウェイ") || flat.Contains("ミニチュアガイド");
    }

    /// <summary>部品（CAD のパス）の下のメッシュ全部（KMX で別の所へ移された節も、CAD のパスで拾う）</summary>
    private static List<MeshFilter> MeshesOf(string partPath)
    {
        if (meshCache.TryGetValue(partPath, out var cached))
        {
            return cached;
        }
        var set = new HashSet<MeshFilter>();
        // CAD のパスを並べた索引から、partPath で始まる所だけを見る（前は部品ごとに全パスを見ていて、LM ガイドが多いと十数秒掛かった）
        var index = PathIndex();
        var i0 = LowerBound(index, partPath);
        for (var i = i0; (i < index.Count) && index[i].path.StartsWith(partPath, StringComparison.Ordinal); i++)
        {
            var (p, go) = index[i];
            if ((go == null) || !Under(p, partPath))
            {
                continue;
            }
            foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh != null)
                {
                    set.Add(mf);
                }
            }
        }
        var list = set.ToList();
        meshCache[partPath] = list;
        return list;
    }

    /// <summary>CAD のパス（'/' 区切り）と節の、パスの順（Ordinal）に並べた索引。Build で作り直す</summary>
    private static List<(string path, GameObject go)> pathIndex;

    private static List<(string path, GameObject go)> PathIndex()
    {
        if (pathIndex != null)
        {
            return pathIndex;
        }
        var list = new List<(string path, GameObject go)>(GlobalScript.designPaths.Count);
        foreach (var kv in GlobalScript.designPaths)
        {
            if ((kv.Key != null) && (kv.Value != null))
            {
                list.Add((kv.Value.Replace('\\', '/'), kv.Key));
            }
        }
        list.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
        pathIndex = list;
        return list;
    }

    /// <summary>並べた索引で、key 以上の最初の位置</summary>
    private static int LowerBound(List<(string path, GameObject go)> list, string key)
    {
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (string.CompareOrdinal(list[mid].path, key) < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        return lo;
    }

    /// <summary>メッシュの箱の角を、基準の座標（parent のローカル）で向き u・v・w に投影した範囲</summary>
    private static (Vector3 min, Vector3 max) Box(IEnumerable<MeshFilter> meshes, Transform parent, Vector3 u, Vector3 v, Vector3 w)
    {
        var min = Vector3.positiveInfinity;
        var max = Vector3.negativeInfinity;
        foreach (var mf in meshes)
        {
            var b = mf.sharedMesh.bounds;
            var m = mf.transform.localToWorldMatrix;
            for (var i = 0; i < 8; i++)
            {
                var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                var wp = m.MultiplyPoint3x4(c);
                var p = (parent != null) ? parent.InverseTransformPoint(wp) : wp;
                var q = new Vector3(Vector3.Dot(p, u), Vector3.Dot(p, v), Vector3.Dot(p, w));
                min = Vector3.Min(min, q);
                max = Vector3.Max(max, q);
            }
        }
        return (min, max);
    }

    /// <summary>
    /// モータの直動の軸が、今の位置から前後にどれだけ動けるか（動作オブジェクトの親のローカル、m）。分からなければ null。
    /// - LM ガイド：同じ LM ガイドの部品のうち、動作オブジェクトの下にある物（ブロック）と、ない物（レール）を動く向きで測り、
    ///   ブロックがレールの端に来るまで。レールは動く向きに一番長い物だけ（向きの違う LM ガイドは使わない）。何本かあれば一番狭い所
    /// - LM ガイドが無ければプーリ：動かない 2 つのプーリの間（ベルトの線上にある動く部品が、プーリに当たるまで）
    /// 今の姿勢で測るので、1 回測ったら覚えておく
    /// </summary>
    public static GuideResult GuideOf(UnitSetting us, Transform move, Vector3 moveDir)
    {
        if ((us == null) || (move == null))
        {
            return null;
        }
        Build();
        if (guideCache.TryGetValue(us, out var hit))
        {
            return hit;
        }
        GuideResult r = null;
        try
        {
            r = MeasureGuide(move, moveDir);
            if (r != null)
            {
                // 今の位置からの量 → 位置（後で別の姿勢から呼ばれても同じ範囲になるように）
                var cur = Vector3.Dot(move.localPosition, moveDir) / moveDir.sqrMagnitude;
                r.minPos += cur;
                r.maxPos += cur;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"可動範囲の推定（{us.name}）：{e.Message}");
        }
        guideCache[us] = r;
        return r;
    }

    private static GuideResult MeasureGuide(Transform move, Vector3 moveDir)
    {
        var parent = move.parent;
        var a = moveDir.normalized;
        var v = Vector3.Cross(a, Mathf.Abs(a.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        var w = Vector3.Cross(a, v);
        const float tol = 0.0005f;   // 0.5 mm

        // LM ガイド
        float lo = float.NegativeInfinity, hi = float.PositiveInfinity;
        var used = new List<string>();
        foreach (var g in guides.Where(d => d.kind == GuideKind.Lm))
        {
            var meshes = MeshesOf(g.path);
            var blocks = meshes.Where(m => m.transform.IsChildOf(move)).ToList();
            var rails = meshes.Where(m => !m.transform.IsChildOf(move)).ToList();
            if ((blocks.Count == 0) || (rails.Count == 0))
            {
                continue;
            }
            var rb = Box(rails, parent, a, v, w);
            var bb = Box(blocks, parent, a, v, w);
            var rs = rb.max - rb.min;
            var bs = bb.max - bb.min;
            // レールは動く向きに一番長く、ブロックより長い（向きの違う LM ガイドは別の軸の物）
            if ((rs.x < Mathf.Max(rs.y, rs.z)) || (rs.x <= bs.x + tol))
            {
                continue;
            }
            var dLo = rb.min.x - bb.min.x;
            var dHi = rb.max.x - bb.max.x;
            if ((dLo > tol) || (dHi < -tol))
            {
                continue;   // 今ブロックがレールから外れている：別の物
            }
            lo = Mathf.Max(lo, dLo);
            hi = Mathf.Min(hi, dHi);
            used.Add(g.code);
        }
        if ((used.Count > 0) && (hi > lo))
        {
            return new GuideResult
            {
                minPos = lo,
                maxPos = hi,
                note = $"LM ガイド {string.Join(", ", used.Distinct())} のレールの端（今の位置から {lo * 1000f:0.#}〜+{hi * 1000f:0.#} mm）",
            };
        }

        // プーリ（動かない物の、動く向きに離れた 2 つ）
        var pulleys = guides.Where(d => d.kind == GuideKind.Pulley)
            .Select(d => (d.code, meshes: MeshesOf(d.path).Where(m => !m.transform.IsChildOf(move)).ToList()))
            .Where(d => d.meshes.Count > 0)
            .Select(d => (d.code, box: Box(d.meshes, parent, a, v, w)))
            .ToList();
        (string code, (Vector3 min, Vector3 max) box) p1 = default, p2 = default;
        var best = 0f;
        for (var i = 0; i < pulleys.Count; i++)
        {
            for (var j = i + 1; j < pulleys.Count; j++)
            {
                var ci = (pulleys[i].box.min + pulleys[i].box.max) * 0.5f;
                var cj = (pulleys[j].box.min + pulleys[j].box.max) * 0.5f;
                var d = cj - ci;
                var ri = (pulleys[i].box.max.x - pulleys[i].box.min.x) * 0.5f;
                // 動く向きに離れていて、横にはずれていない（同じベルトに掛かっている）
                if ((Mathf.Abs(d.x) > best) && (Mathf.Abs(d.y) < ri * 2f) && (Mathf.Abs(d.z) < ri * 2f) && (Mathf.Abs(d.x) > ri * 4f))
                {
                    best = Mathf.Abs(d.x);
                    (p1, p2) = d.x > 0 ? (pulleys[i], pulleys[j]) : (pulleys[j], pulleys[i]);
                }
            }
        }
        if (best <= 0f)
        {
            return null;
        }
        // ベルトの線（2 つのプーリの横の範囲）にかかる動く部品
        var bandMin = Vector3.Min(p1.box.min, p2.box.min);
        var bandMax = Vector3.Max(p1.box.max, p2.box.max);
        var c1 = (p1.box.min.x + p1.box.max.x) * 0.5f;
        var c2 = (p2.box.min.x + p2.box.max.x) * 0.5f;
        var r1 = (p1.box.max.x - p1.box.min.x) * 0.5f;
        var r2 = (p2.box.max.x - p2.box.min.x) * 0.5f;
        var onBelt = move.GetComponentsInChildren<MeshFilter>(true).Where(m => m.sharedMesh != null)
            .Select(m => Box(new[] { m }, parent, a, v, w))
            .Where(b => (b.max.y >= bandMin.y) && (b.min.y <= bandMax.y) && (b.max.z >= bandMin.z) && (b.min.z <= bandMax.z)
                && (b.max.x > c1) && (b.min.x < c2))
            .ToList();
        if (onBelt.Count == 0)
        {
            return null;
        }
        var b0 = onBelt.Min(b => b.min.x);
        var b1 = onBelt.Max(b => b.max.x);
        var pLo = (c1 + r1) - b0;
        var pHi = (c2 - r2) - b1;
        if ((pLo > tol) || (pHi < -tol) || (pHi <= pLo))
        {
            return null;
        }
        return new GuideResult
        {
            minPos = pLo,
            maxPos = pHi,
            note = $"プーリ {p1.code}・{p2.code} の間（ベルトの線上の部品がプーリに当たるまで。今の位置から {pLo * 1000f:0.#}〜+{pHi * 1000f:0.#} mm）",
        };
    }

    /// <summary>ユニットが動かす範囲（ユニットのパスと、ユニットでない子のパス）</summary>
    private static List<string> MovedPaths(UnitSetting u)
    {
        var list = new List<string> { u.path.Replace('\\', '/') };
        if (u.children != null)
        {
            list.AddRange(u.children.Where(c => !c.isUnit && !string.IsNullOrEmpty(c.path)).Select(c => c.path.Replace('\\', '/')));
        }
        return list;
    }

    private static UnitSetting ParentUnit(UnitSetting u)
    {
        return GlobalScript.unitSettings.FirstOrDefault(p => (p != u) && (p.mechId == u.mechId) && !string.IsNullOrEmpty(p.path)
            && (p.children != null) && p.children.Any(c => c.isUnit && (c.name == u.name)));
    }

    private static int CommonDepth(string a, string b)
    {
        var sa = a.Split('/');
        var sb = b.Split('/');
        var n = 0;
        while ((n < sa.Length) && (n < sb.Length) && (sa[n] == sb[n]))
        {
            n++;
        }
        return n;
    }

    private static bool Under(string p, string a) => (p == a) || p.StartsWith(a + "/", StringComparison.Ordinal);

    /// <summary>
    /// ユニットを動かしているシリンダの、ストローク（直動 mm）か回転角（°）。分からなければ null
    /// </summary>
    public static Result CylinderOf(UnitSetting us)
    {
        if ((us == null) || string.IsNullOrEmpty(us.path))
        {
            return null;
        }
        Build();
        if (cache.TryGetValue(us, out var hit))
        {
            return hit;
        }
        Result r = null;
        try
        {
            r = Find(us);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"可動範囲の推定（{us.name}）：{e.Message}");
        }
        cache[us] = r;
        return r;
    }

    private static Result Find(UnitSetting us)
    {
        var path = us.path.Replace('\\', '/');
        var moved = GlobalScript.unitSettings.Where(u => !string.IsNullOrEmpty(u.path)).Select(u => (unit: u, paths: MovedPaths(u))).ToList();
        List<(string path, DriveCatalog.Kind kind, string code)> cands = null;
        string where = null;

        // 0) ユニットの動く部分がシリンダの中の部品（ロッド・テーブル）：そのシリンダ
        var own = MovedPaths(us);
        var inside = buys.Where(b => (b.kind == DriveCatalog.Kind.Cylinder) && own.Exists(p => (p != b.path) && Under(p, b.path))).ToList();
        if (inside.Count > 0)
        {
            var len = inside.Max(d => d.path.Length);
            cands = inside.Where(d => d.path.Length == len).ToList();
            where = "動く部分がこのシリンダの中";
        }

        // 1) 親のユニットが動かす部分の中（自分とほかのユニットの動く範囲の中は除く）
        var parentUnit = cands == null ? ParentUnit(us) : null;
        if (parentUnit != null)
        {
            var region = MovedPaths(parentUnit);
            var others = moved.Where(m => m.unit != parentUnit).SelectMany(m => m.paths).ToList();
            bool Excluded(string p, string rg) => others.Exists(x => (x.Length > rg.Length) && Under(x, rg) && Under(p, x));
            var c = buys.Where(b => region.Exists(rg => Under(b.path, rg) && !Excluded(b.path, rg))).ToList();
            var nearest = c.OrderByDescending(d => CommonDepth(d.path, path)).FirstOrDefault();
            if (nearest.kind == DriveCatalog.Kind.Servo)
            {
                return null;
            }
            if (nearest.kind == DriveCatalog.Kind.Cylinder)
            {
                var depth = CommonDepth(nearest.path, path);
                cands = c.Where(d => (d.kind == DriveCatalog.Kind.Cylinder) && (CommonDepth(d.path, path) == depth)).ToList();
                where = $"親ユニット「{parentUnit.name}」の動く部分";
            }
        }

        // 2) 自分のパスから上へ 1 段ずつ（ほかのユニットの動く範囲の中は除く。自分の動く部分の中は見る：シリンダのロッドが入っている）
        if (cands == null)
        {
            var excl = moved.Where(m => m.unit != us).SelectMany(m => m.paths).Where(d => !path.StartsWith(d + "/", StringComparison.Ordinal)).ToList();
            var segs = path.Split('/');
            for (var level = 1; (level <= SearchLevels) && (segs.Length - level > 0); level++)
            {
                var anc = string.Join("/", segs.Take(segs.Length - level)) + "/";
                var c = buys.Where(b => b.path.StartsWith(anc, StringComparison.Ordinal) && !excl.Exists(x => Under(b.path, x))).ToList();
                if (c.Exists(d => d.kind == DriveCatalog.Kind.Servo))
                {
                    return null;
                }
                if (c.Exists(d => d.kind == DriveCatalog.Kind.Cylinder))
                {
                    var depth = c.Where(d => d.kind == DriveCatalog.Kind.Cylinder).Max(d => CommonDepth(d.path, path));
                    cands = c.Where(d => (d.kind == DriveCatalog.Kind.Cylinder) && (CommonDepth(d.path, path) == depth)).ToList();
                    where = $"自分のパスから {level} 段上";
                    break;
                }
            }
        }
        if ((cands == null) || (cands.Count == 0))
        {
            return null;
        }
        // 型式からストローク・回転角が読める物（同じ所に何個かあっても、全部同じ値なら使う。ジョーゴのように同じシリンダが並ぶ）
        var read = cands.Select(d => (d.code, ok: DriveCatalog.CylinderStroke(d.code, out var v, out var rot), v, rot)).Where(d => d.ok).ToList();
        if (read.Count == 0)
        {
            return null;
        }
        if (read.Select(d => (d.v, d.rot)).Distinct().Count() > 1)
        {
            Debug.Log($"可動範囲の推定（{us.name}）：近くのシリンダのストロークが揃わないので使いません（{string.Join(", ", read.Select(d => d.code))}）");
            return null;
        }
        var f = read[0];
        return new Result
        {
            value = f.v,
            rotary = f.rot,
            code = f.code,
            note = $"{f.code} の{(f.rot ? "回転角" : "ストローク")} {f.v:0.#}{(f.rot ? "°" : " mm")}（{where}）",
        };
    }

    /// <summary>拡張機構の推定の結果（値は動作設定の位置と同じ表し方：直動 mm・回転 °）</summary>
    public class ExMechResult
    {
        /// <summary>解ける範囲の端（lo・hi）。端が見つからない向きは、探した所までの値</summary>
        public float lo;
        public float hi;
        public bool loLimited;
        public bool hiLimited;
        /// <summary>タイムチャートの位置のどこかで機構が解けない（リンクが届かない）</summary>
        public bool chartFailed;
        public float chartFailAt;
    }

    /// <summary>
    /// 拡張機構の可動範囲：値（主軸、モード変更なら出力）を少しずつ動かして機構を解き（ExMechInfo.solveOk）、
    /// タイムチャートの範囲（pmin〜pmax）から上下へ、解けなくなる所（リンク・ロッドが届かない所）を探す。
    /// 機構は前の解に近い方を選ぶので、飛ばさずに刻んでたどる。終わったら機構の状態と部品の姿勢を元に戻す。
    /// apply(v)：値 v を機構に入れて 1 回解き、解けたかを返す。start：今の値（ここから pmin へたどる。分からなければ NaN）
    /// </summary>
    public static ExMechResult ExMechRange(ExMechScript ex, Func<float, bool> apply, float start, float pmin, float pmax,
        float step, float reach, IEnumerable<Transform> roots)
    {
        if ((ex == null) || (ex.MechInfo == null) || (apply == null) || (step <= 0f))
        {
            return null;
        }
        // 元に戻すため、動く物の姿勢と機構の状態を取っておく
        var saved = new List<(Transform tr, Vector3 p, Quaternion r)>();
        var seen = new HashSet<Transform>();
        var all = new List<Transform>(roots ?? Enumerable.Empty<Transform>());
        all.AddRange(ExMechState.MovedRoots(ex.MechInfo));
        all.Add(ex.DriveTransform);
        foreach (var r in all)
        {
            if (r == null)
            {
                continue;
            }
            foreach (var tr in r.GetComponentsInChildren<Transform>(true))
            {
                if (seen.Add(tr))
                {
                    saved.Add((tr, tr.localPosition, tr.localRotation));
                }
            }
        }
        var state = ExMechState.Capture(ex);
        void Restore()
        {
            foreach (var (tr, p, r) in saved)
            {
                if (tr != null)
                {
                    tr.localPosition = p;
                    tr.localRotation = r;
                }
            }
            state.Restore();
        }
        // from から to へ刻んでたどる。途中で解けなくなったらその値を bad に入れて false
        float cur = float.IsNaN(start) ? pmin : start;
        bool Walk(float to, float stp, out float lastOk, out float bad)
        {
            lastOk = cur;
            bad = float.NaN;
            var n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(to - cur) / stp));
            var from = cur;
            for (var i = 1; i <= n; i++)
            {
                var v = Mathf.Lerp(from, to, (float)i / n);
                cur = v;
                if (!apply(v))
                {
                    bad = v;
                    return false;
                }
                lastOk = v;
            }
            return true;
        }
        // 端を探す：粗く進んで、解けなくなったら一つ前から細かく
        float Edge(float target, out bool limited)
        {
            limited = false;
            if (Walk(target, step, out var ok, out var bad))
            {
                return target;
            }
            limited = true;
            cur = ok;
            apply(ok);
            Walk(bad, step / 20f, out var ok2, out _);
            return ok2;
        }
        var res = new ExMechResult();
        try
        {
            // 今の値からタイムチャートの範囲をたどる（範囲の中で解けない所があれば知らせる）
            if (!float.IsNaN(start))
            {
                Walk(pmin, step, out _, out _);
            }
            cur = pmin;
            if (!apply(pmin))
            {
                res.chartFailed = true;
                res.chartFailAt = pmin;
            }
            else if (!Walk(pmax, step, out _, out var failAt))
            {
                res.chartFailed = true;
                res.chartFailAt = failAt;
            }
            if (res.chartFailed)
            {
                res.lo = pmin;
                res.hi = pmax;
                return res;
            }
            res.hi = Edge(pmax + reach, out res.hiLimited);
            // 下へは、元の状態に戻してから（端で止めた姿勢から戻ると、反対側の解を選ぶことがある）
            Restore();
            cur = float.IsNaN(start) ? pmin : start;
            if (!float.IsNaN(start))
            {
                Walk(pmin, step, out _, out _);
            }
            cur = pmin;
            apply(pmin);
            res.lo = Edge(pmin - reach, out res.loLimited);
        }
        finally
        {
            Restore();
        }
        return res;
    }
}
