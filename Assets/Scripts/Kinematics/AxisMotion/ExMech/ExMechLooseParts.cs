using System.Collections.Generic;
using System.Linq;
using Parameters;
using UnityEngine;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;

/// <summary>
/// 拡張機構の腕に付いているのに、CAD では腕の部品の中ではなく、その上の組立の直下に置かれている部品（継手・配管など）を、
/// 読み込んだ時の位置で付いている腕に付ける（親を付け替える）。付けた部品は腕と一緒に動き、干渉チェック・モータ負荷の質量にも入る。
/// 決め方：部品の各メッシュの箱（部品の座標の箱）に 3×3×3 の格子点を取り、腕の各メッシュの箱（腕の部品の座標の箱を 2 mm 広げた物）の
/// 中に入る点を数える（斜めの腕でも、腕の形に沿った箱で見る）。一番多い腕に付ける。
/// 付けない物：入る点が部品の点の 5% 未満・2 番目の腕との差が 1.5 倍未満・土台（一番大きい腕より大きい物）の中の方が多い・ユニットを含む
/// </summary>
public static class ExMechLooseParts
{
    /// <summary>腕の箱を広げる量 [m]（面で接しているだけの物も拾うため）</summary>
    private const float Touch = 0.002f;
    /// <summary>付けるのに要る、腕の中に入る点の割合</summary>
    private const float MinShare = 0.05f;
    /// <summary>1 番目の腕が 2 番目の腕の何倍以上なら決めるか</summary>
    private const float Dominance = 1.5f;
    /// <summary>面で接しているとみなす距離 [m]</summary>
    private const float ContactTol = 0.0005f;
    /// <summary>面で接していると決めるのに要る点の数</summary>
    private const int MinContact = 3;
    /// <summary>面の接し方を見る時の、部品の点の数の上限（間引く）</summary>
    private const int MaxContactPoints = 1500;

    /// <summary>読めるメッシュの面（ワールドの頂点と三角形。ワールドの箱）</summary>
    private sealed class Surf
    {
        public Vector3[] W;
        public int[] T;
        public Bounds Box;
    }

    public sealed class Plan
    {
        public readonly List<(Transform part, Transform link)> Attach = new();
        public readonly List<string> Undecided = new();
        /// <summary>付けた部品の、腕ごとの点の数（ログ用）</summary>
        public readonly Dictionary<Transform, string> Detail = new();
        /// <summary>
        /// 試験の数字用（書き出す所を選んだ時だけ入れる）：付け替える部品・付け先の腕の、付け替える前の path
        /// （PrefabObjects からの path。ExMechInfo.json の path と同じ見方）と、付け先の腕のスロット（main・datas[i]・childUnit）
        /// </summary>
        public readonly Dictionary<Transform, string> RecPath = new();
        public readonly Dictionary<Transform, string> RecSlot = new();
    }

    /// <summary>メッシュの箱（部品の座標）と、ワールド → その座標の行列</summary>
    private struct Obb
    {
        public Matrix4x4 WorldToLocal;
        public Bounds Local;
    }

    /// <summary>
    /// 付ける計画を作る（腕の親を付け替える前に呼ぶ。腕が CAD の組立の中にある間に、その組立の直下を見る）。
    /// mainModel：主軸で動く腕のモデル（回転中心のピボットで包む前の物）
    /// </summary>
    public static Plan Make(UnitSetting us, Transform mainModel)
    {
        var plan = new Plan();
        var es = us.exMechSetting;
        if (es?.datas == null)
        {
            return plan;
        }
        // 腕：主軸の腕と、拡張機構の設定の各腕（その腕に付けた子も腕の一部。回転中心(位置のみ)の子は除く＝位置だけ使い、親子は変えない）
        var links = new List<(Transform root, List<Obb> obbs, float volume, List<Surf> surfs)>();
        var specs = new List<(Transform root, List<Transform> parts)>();
        if (mainModel != null)
        {
            specs.Add((mainModel, new List<Transform> { mainModel }));
        }
        var datas = es.datas.Where(d => d?.gameObject != null).ToList();
        foreach (var d in datas)
        {
            var ps = new List<Transform> { d.gameObject.transform };
            ps.AddRange((d.children ?? new List<ExMechChildren>()).Where(c => (c?.gameObject != null) && (c.type != 2)).Select(c => c.gameObject.transform));
            specs.Add((d.gameObject.transform, ps));
        }
        // このユニットの子のユニット（ヘッドなど）。読み込んだ時点では主軸の腕の下にあり、拡張機構を組み立て終わる時に動作端へ移される
        // （SetExMechSetting の最後）。腕の中にあっても別の付け先とし、その部品は腕の数から外す
        // （外さないと、ヘッドの部品に付いている継手が「主軸の腕に付いている」と数えられ、ヘッドが動作端へ移った後に取り残される）
        var childUnits = new List<Transform>();
        foreach (var child in us.childrenObject ?? new List<GameObject>())
        {
            if ((child == null) || !IsUnitObject(child.transform) || specs.Exists(x => x.root == child.transform))
            {
                continue;
            }
            childUnits.Add(child.transform);
            specs.Add((child.transform, new List<Transform> { child.transform }));
        }
        foreach (var (root, ps) in specs)
        {
            var list = ps.Where(p => p != null).ToList();
            var stops = childUnits.Where(u => u != root).ToList();
            var obbs = list.SelectMany(p => MeshObbs(p, stops)).ToList();
            if (obbs.Count == 0)
            {
                continue;
            }
            links.Add((root, obbs, WorldVolume(list), null));
        }
        if (links.Count == 0)
        {
            return plan;
        }
        var maxLinkVolume = links.Max(l => l.volume);
        // 見る組立：腕（入れ子でない物）の今の親
        var linkRoots = links.Select(l => l.root).ToList();
        var assemblies = datas.Select(d => d.gameObject.transform)
            .Where(t => !linkRoots.Exists(o => (o != t) && t.IsChildOf(o)))
            .Select(t => t.parent).Where(p => p != null).Distinct().ToList();
        // 拡張機構の設定で子として登録した部品（腕の子・主軸の子）は、設定どおりに付くので除く（設定を優先）
        var registered = datas.SelectMany(d => d.children ?? new List<ExMechChildren>())
            .Concat(es.main?.children ?? new List<ExMechChildren>())
            .Where(c => c?.gameObject != null).Select(c => c.gameObject.transform).ToList();
        // ユニット（ほかのユニット・自分の動く部分）は除く
        var unitTransforms = (GlobalScript.unitSettings ?? new List<UnitSetting>())
            .SelectMany(u => new[] { u?.unitObject != null ? u.unitObject.transform : null, u?.moveObject != null ? u.moveObject.transform : null })
            .Where(t => t != null).ToList();
        foreach (var asm in assemblies)
        {
            var loose = new List<Transform>();
            foreach (Transform c in asm)
            {
                if (linkRoots.Exists(l => (l == c) || l.IsChildOf(c) || c.IsChildOf(l)))
                {
                    continue;
                }
                if (unitTransforms.Exists(u => (u == c) || u.IsChildOf(c)))
                {
                    continue;
                }
                if (registered.Exists(r => (r == c) || r.IsChildOf(c)))
                {
                    continue;
                }
                if (MeshObbs(c).Count > 0)
                {
                    loose.Add(c);
                }
            }
            // 土台（一番大きい腕より大きい物）：腕ではなく土台に付いている物を見分けるのに使う
            var bases = loose.Where(c => WorldVolume(new[] { c }) > maxLinkVolume).ToList();
            var baseObbs = bases.SelectMany(b => MeshObbs(b)).ToList();
            foreach (var b in bases)
            {
                plan.Undecided.Add($"{b.name}（どの腕より大きい）");
            }
            var parts = loose.Where(c => !bases.Contains(c)).ToList();
            var pts = parts.ToDictionary(c => c, SamplePoints);
            var own = parts.ToDictionary(c => c, c => MeshObbs(c));
            // 1 回目：腕だけで決める。2 回目：1 回目で腕に付いた部品（配管など）も、その腕の一部として数え直す
            // （配管の先の継手のように、腕の板には入らず、腕に付いた部品に付いている物のため）
            Dictionary<Transform, Transform> first = null;
            Dictionary<Transform, Transform> decided = null;
            Dictionary<Transform, string> notes = null;
            for (var pass = 0; pass < 2; pass++)
            {
                decided = new Dictionary<Transform, Transform>();
                notes = new Dictionary<Transform, string>();
                foreach (var c in parts)
                {
                    var p = pts[c];
                    var scored = links.Select(l =>
                    {
                        var n = CountInside(p, l.obbs);
                        if (first != null)
                        {
                            // 1 回目でこの腕に付いた、ほかの部品の中に入る点も数える
                            var extra = first.Where(kv => (kv.Key != c) && (kv.Value == l.root)).SelectMany(kv => own[kv.Key]).ToList();
                            n = Mathf.Max(n, CountInside(p, l.obbs.Concat(extra).ToList()));
                        }
                        return (l.root, n);
                    }).OrderByDescending(s => s.n).ToList();
                    var best = scored[0];
                    var second = (scored.Count > 1) ? scored[1].n : 0;
                    var onBase = CountInside(p, baseObbs);
                    var detail = string.Join("・", scored.Where(s => s.n > 0).Take(3).Select(s => $"{s.root.name} {s.n}")) + $"/{p.Count} 点";
                    if (best.n < Mathf.Max(2, Mathf.CeilToInt(p.Count * MinShare)))
                    {
                        // 腕に付いていない（土台・フレームに付いている物、腕と少し接しているだけの物）
                        if (best.n > 0)
                        {
                            notes[c] = $"{c.name}（腕に少し触れているだけ：{detail}）";
                        }
                        continue;
                    }
                    if ((scored.Count > 1) && (best.n < second * Dominance))
                    {
                        // 1 番目と 2 番目が入れ子（リンク5 とその中の C137 など）なら、外側の腕に付ける（中の腕の点は外側の腕にも入るので差が出ない）
                        var a = best.root;
                        var b = scored[1].root;
                        if (b.IsChildOf(a) || a.IsChildOf(b))
                        {
                            var outer = b.IsChildOf(a) ? a : b;
                            if (onBase < best.n)
                            {
                                decided[c] = outer;
                                notes[c] = detail + "（入れ子なので外側）";
                                continue;
                            }
                        }
                    }
                    if (best.n < second * Dominance)
                    {
                        notes[c] = $"{c.name}（2 つの腕に付いている：{detail}）";
                        continue;
                    }
                    if (onBase >= best.n)
                    {
                        notes[c] = $"{c.name}（土台の中の方が多い 土台 {onBase}・{detail}）";
                        continue;
                    }
                    decided[c] = best.root;
                    notes[c] = detail;
                }
                first = decided;
            }
            foreach (var c in parts)
            {
                if (decided.TryGetValue(c, out var link))
                {
                    plan.Attach.Add((c, link));
                    plan.Detail[c] = notes[c];
                    if (!string.IsNullOrEmpty(SwingTestRecord.Dir))
                    {
                        plan.RecPath[c] = PrefabPath(c);
                        plan.RecPath[link] = PrefabPath(link);
                        plan.RecSlot[link] = (link == mainModel) ? "main"
                            : es.datas.FindIndex(d => d?.gameObject != null && d.gameObject.transform == link) is var di && di >= 0 ? $"datas[{di}]"
                            : "childUnit";
                    }
                }
                else if (notes.TryGetValue(c, out var why))
                {
                    plan.Undecided.Add(why);
                }
            }
        }
        return plan;
    }

    /// <summary>計画どおり付ける（ワールドの位置・向きは変えない）</summary>
    public static void Apply(UnitSetting us, Plan plan, ExMechReport report = null)
    {
        if ((plan == null) || ((plan.Attach.Count == 0) && (plan.Undecided.Count == 0)))
        {
            WriteTestRecord(us, plan);
            return;
        }
        foreach (var (part, link) in plan.Attach)
        {
            if ((part != null) && (link != null))
            {
                part.SetParent(link, true);
            }
        }
        WriteTestRecord(us, plan);
        var msg = $"組立の直下で腕に入っていない部品 {plan.Attach.Count} 個を、付いている腕に付けました";
        if (plan.Attach.Count > 0)
        {
            msg += "：" + string.Join("、", plan.Attach.Select(a => $"{a.part.name}→{a.link.name}（{(plan.Detail.TryGetValue(a.part, out var d) ? d : "")}）"));
        }
        if (plan.Undecided.Count > 0)
        {
            msg += $"。付けなかった {plan.Undecided.Count} 個：" + string.Join("、", plan.Undecided);
        }
        // 読み込みの細かい行（うまく行けば出さない。ExMechReport）
        if (report != null)
        {
            report.Detail(msg);
        }
        else
        {
            ExMechLog.Detail($"拡張機構: {us.name} {msg}");
        }
    }

    /// <summary>PrefabObjects（ParameterLoader がプレハブを置く入れ物）からの path。無ければ一番上からの path の頭に「?/」を付ける</summary>
    private static string PrefabPath(Transform t)
    {
        var names = new List<string>();
        for (var p = t; p != null; p = p.parent)
        {
            if (p.name == "PrefabObjects")
            {
                names.Reverse();
                return string.Join("/", names);
            }
            names.Add(p.name);
        }
        names.Reverse();
        return "?/" + string.Join("/", names);
    }

    /// <summary>
    /// 試験の数字を書き出す（2026-12-12 godot から。Editor のメニュー「Kyotoss/機構の試験の数字を書き出す…」で出す所を選んだ時だけ）。
    /// loose_&lt;ユニット&gt;.json：付け替えた部品ごとに、部品と付け先の腕の付け替える前の path（PrefabObjects から）、付け先のスロット、
    /// 付け替えた後の腕のローカルの位置・姿勢と、付けなかった物（ログと同じ文）
    /// </summary>
    private static void WriteTestRecord(UnitSetting us, Plan plan)
    {
        var dir = SwingTestRecord.Dir;
        if (string.IsNullOrEmpty(dir) || (us == null))
        {
            return;
        }
        try
        {
            string F(float f) => SwingTestRecord.F(f);
            string S(string s) => SwingTestRecord.Str(s ?? "");
            var rows = new List<string>();
            foreach (var (part, link) in plan?.Attach ?? new List<(Transform, Transform)>())
            {
                if ((part == null) || (link == null))
                {
                    continue;
                }
                var lp = part.localPosition;
                var lr = part.localRotation;
                rows.Add($"{{ \"part\": {S(part.name)}, \"path\": {S(plan.RecPath.TryGetValue(part, out var pp) ? pp : null)}, " +
                    $"\"link\": {S(link.name)}, \"linkPath\": {S(plan.RecPath.TryGetValue(link, out var lpth) ? lpth : null)}, " +
                    $"\"slot\": {S(plan.RecSlot.TryGetValue(link, out var sl) ? sl : null)}, " +
                    $"\"localPos\": [{F(lp.x)}, {F(lp.y)}, {F(lp.z)}], \"localRot\": [{F(lr.x)}, {F(lr.y)}, {F(lr.z)}, {F(lr.w)}], " +
                    $"\"detail\": {S(plan.Detail.TryGetValue(part, out var d) ? d : null)} }}");
            }
            var undecided = (plan?.Undecided ?? new List<string>()).ConvertAll(S);
            var sb = new System.Text.StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"unit\": {S(us.name)},\n");
            sb.Append("  \"kind\": \"組立の直下の部品の付け替え\",\n");
            sb.Append("  \"answer\": {\n");
            sb.Append("    \"attach\": [\n      " + string.Join(",\n      ", rows) + "\n    ],\n");
            sb.Append("    \"undecided\": [" + string.Join(", ", undecided) + "]\n");
            sb.Append("  }\n}\n");
            System.IO.Directory.CreateDirectory(dir);
            var safe = string.Concat(us.name.Split(System.IO.Path.GetInvalidFileNameChars()));
            var path = System.IO.Path.Combine(dir, $"loose_{safe}.json");
            System.IO.File.WriteAllText(path, sb.ToString(), new System.Text.UTF8Encoding(false));
            Debug.Log($"[拡張機構] 組立の直下の部品の付け替えの試験の数字を書き出しました：{path}");
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[拡張機構] 組立の直下の部品の付け替えの試験の数字を書き出せません：{ex.Message}");
        }
    }

    /// <summary>この下のメッシュの箱（部品の座標）。腕の側は Touch だけ広げる</summary>
    private static List<Obb> MeshObbs(Transform root, ICollection<Transform> stops = null)
    {
        var list = new List<Obb>();
        foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            if (UnderStop(mf.transform, root, stops))
            {
                continue;
            }
            var mesh = mf.sharedMesh;
            if (mesh == null)
            {
                continue;
            }
            var b = mesh.bounds;
            var s = mf.transform.lossyScale;
            var scale = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            if (scale > 1e-9f)
            {
                b.Expand(2f * Touch / scale);
            }
            list.Add(new Obb { WorldToLocal = mf.transform.worldToLocalMatrix, Local = b });
        }
        return list;
    }

    /// <summary>部品の各メッシュの箱（部品の座標）の 3×3×3 の格子点（ワールド）</summary>
    private static List<Vector3> SamplePoints(Transform root)
    {
        var pts = new List<Vector3>();
        foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var mesh = mf.sharedMesh;
            if (mesh == null)
            {
                continue;
            }
            var b = mesh.bounds;
            var m = mf.transform.localToWorldMatrix;
            for (var i = 0; i < 3; i++)
            {
                for (var j = 0; j < 3; j++)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        var p = b.min + Vector3.Scale(b.size, new Vector3(i * 0.5f, j * 0.5f, k * 0.5f));
                        pts.Add(m.MultiplyPoint3x4(p));
                    }
                }
            }
        }
        return pts;
    }

    /// <summary>この下の読めるメッシュの面（ワールド）。読めないメッシュ（isReadable でない）は飛ばす</summary>
    private static List<Surf> Surfaces(IEnumerable<Transform> roots, ICollection<Transform> stops = null)
    {
        var list = new List<Surf>();
        foreach (var r in roots.Where(r => r != null))
        {
            foreach (var mf in r.GetComponentsInChildren<MeshFilter>(true))
            {
                if (UnderStop(mf.transform, r, stops))
                {
                    continue;
                }
                var mesh = mf.sharedMesh;
                if ((mesh == null) || !mesh.isReadable)
                {
                    continue;
                }
                var v = mesh.vertices;
                var tris = new List<int>();
                for (var sm = 0; sm < mesh.subMeshCount; sm++)
                {
                    if (mesh.GetTopology(sm) == MeshTopology.Triangles)
                    {
                        tris.AddRange(mesh.GetTriangles(sm));
                    }
                }
                if ((v.Length == 0) || (tris.Count == 0))
                {
                    continue;
                }
                var m = mf.transform.localToWorldMatrix;
                var w = new Vector3[v.Length];
                for (var i = 0; i < v.Length; i++)
                {
                    w[i] = m.MultiplyPoint3x4(v[i]);
                }
                list.Add(new Surf { W = w, T = tris.ToArray(), Box = WorldBox(w) });
            }
        }
        return list;
    }

    /// <summary>ユニットの入れ物か（動く部分 MovableObject_ を持つ。AxisMotionBase.SetExMechSetting と同じ見分け方）</summary>
    private static bool IsUnitObject(Transform t)
    {
        for (var i = 0; i < t.childCount; i++)
        {
            if (t.GetChild(i).name.StartsWith("MovableObject_"))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>t が、root の中にある別の腕（stops のうち root より下の物）の中にあるか</summary>
    private static bool UnderStop(Transform t, Transform root, ICollection<Transform> stops)
    {
        if (stops == null)
        {
            return false;
        }
        foreach (var s in stops)
        {
            if ((s != null) && (s != root) && s.IsChildOf(root) && t.IsChildOf(s))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>この下の読めるメッシュの頂点（ワールド。max を超えたら間引く）</summary>
    private static List<Vector3> Vertices(Transform root, int max)
    {
        var all = new List<Vector3>();
        foreach (var s in Surfaces(new[] { root }))
        {
            all.AddRange(s.W);
        }
        if (all.Count <= max)
        {
            return all;
        }
        var step = (float)all.Count / max;
        var list = new List<Vector3>(max);
        for (var f = 0f; f < all.Count; f += step)
        {
            list.Add(all[(int)f]);
        }
        return list;
    }

    private static Bounds WorldBox(IList<Vector3> pts)
    {
        var b = new Bounds(pts[0], Vector3.zero);
        for (var i = 1; i < pts.Count; i++)
        {
            b.Encapsulate(pts[i]);
        }
        return b;
    }

    /// <summary>点のうち、面から ContactTol 以内にある物の数（box に掛かる三角形だけ見る）</summary>
    private static int Contact(List<Vector3> pts, List<Surf> surfs, Bounds box)
    {
        var tris = new List<(Vector3 a, Vector3 b, Vector3 c)>();
        foreach (var s in surfs)
        {
            if (!s.Box.Intersects(box))
            {
                continue;
            }
            for (var i = 0; i + 2 < s.T.Length; i += 3)
            {
                var a = s.W[s.T[i]];
                var b = s.W[s.T[i + 1]];
                var c = s.W[s.T[i + 2]];
                var lo = Vector3.Min(a, Vector3.Min(b, c));
                var hi = Vector3.Max(a, Vector3.Max(b, c));
                if ((hi.x < box.min.x) || (lo.x > box.max.x) || (hi.y < box.min.y) || (lo.y > box.max.y) || (hi.z < box.min.z) || (lo.z > box.max.z))
                {
                    continue;
                }
                tris.Add((a, b, c));
            }
        }
        if (tris.Count == 0)
        {
            return 0;
        }
        var tol2 = ContactTol * ContactTol;
        var n = 0;
        foreach (var p in pts)
        {
            foreach (var (a, b, c) in tris)
            {
                if ((ClosestOnTriangle(p, a, b, c) - p).sqrMagnitude <= tol2)
                {
                    n++;
                    break;
                }
            }
        }
        return n;
    }

    /// <summary>三角形 abc の上で点 p に一番近い点（Ericson, Real-Time Collision Detection 5.1.5）</summary>
    private static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        var d1 = Vector3.Dot(ab, ap);
        var d2 = Vector3.Dot(ac, ap);
        if ((d1 <= 0f) && (d2 <= 0f))
        {
            return a;
        }
        var bp = p - b;
        var d3 = Vector3.Dot(ab, bp);
        var d4 = Vector3.Dot(ac, bp);
        if ((d3 >= 0f) && (d4 <= d3))
        {
            return b;
        }
        var vc = d1 * d4 - d3 * d2;
        if ((vc <= 0f) && (d1 >= 0f) && (d3 <= 0f))
        {
            return a + ab * (d1 / (d1 - d3));
        }
        var cp = p - c;
        var d5 = Vector3.Dot(ab, cp);
        var d6 = Vector3.Dot(ac, cp);
        if ((d6 >= 0f) && (d5 <= d6))
        {
            return c;
        }
        var vb = d5 * d2 - d1 * d6;
        if ((vb <= 0f) && (d2 >= 0f) && (d6 <= 0f))
        {
            return a + ac * (d2 / (d2 - d6));
        }
        var va = d3 * d6 - d5 * d4;
        if ((va <= 0f) && ((d4 - d3) >= 0f) && ((d5 - d6) >= 0f))
        {
            return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
        }
        var denom = 1f / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }

    /// <summary>箱のどれかの中に入る点の数</summary>
    private static int CountInside(List<Vector3> pts, List<Obb> obbs)
    {
        var n = 0;
        foreach (var p in pts)
        {
            foreach (var o in obbs)
            {
                if (o.Local.Contains(o.WorldToLocal.MultiplyPoint3x4(p)))
                {
                    n++;
                    break;
                }
            }
        }
        return n;
    }

    /// <summary>この下のメッシュ全部を包むワールドの箱の体積</summary>
    private static float WorldVolume(IEnumerable<Transform> roots)
    {
        Bounds? all = null;
        foreach (var r in roots)
        {
            foreach (var mf in r.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf.sharedMesh;
                if (mesh == null)
                {
                    continue;
                }
                var m = mf.transform.localToWorldMatrix;
                var b = mesh.bounds;
                for (var i = 0; i < 8; i++)
                {
                    var p = m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                    if (all == null)
                    {
                        all = new Bounds(p, Vector3.zero);
                    }
                    else
                    {
                        var a = all.Value;
                        a.Encapsulate(p);
                        all = a;
                    }
                }
            }
        }
        return (all == null) ? 0f : all.Value.size.x * all.Value.size.y * all.Value.size.z;
    }
}
