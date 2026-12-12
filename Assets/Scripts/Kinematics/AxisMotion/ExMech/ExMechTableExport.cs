using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using UnityEngine;

/// <summary>
/// 拡張機構の動きを表にして Datas/ExMechTable.json に書き出す（HMX の 3D 用）。
/// 主軸の値を 1°（直動は 1mm）刻みで動かし、KMX の機構の計算（ExMechScript/ExMechInfo.RenewPos）が
/// 置いた各部品の姿勢を、prefab の元の親から見た local の位置・回転で記録する。
/// HMX は主軸の値から表を引くだけで、KMX と同じ動き（従来モードやダブルの ± の選び方も含む）になる。
/// 実行中に Ctrl+Shift+E で書き出す（ロボットの RobotAssembly.json と一緒。ParameterLoader.HandleKey）
/// </summary>
public static class ExMechTableExport
{
    public const string FileName = "ExMechTable.json";

    /// <summary>範囲を実行中に動いた範囲（seen）だけで決めた時に、両側へ足す刻みの数</summary>
    private const int SeenMarginSteps = 10;

    public class InputInfo
    {
        /// <summary>動作モード 0:直線 1:回転 2:外部(直線) 3:外部(回転)</summary>
        public int mode { get; set; }
        /// <summary>動作軸 0:X 1:Y 2:Z（主軸の動作部モデルの local）</summary>
        public int axis { get; set; }
        public bool isRotate { get; set; }
        /// <summary>主軸の値の単位（"deg" か "mm"）</summary>
        public string unit { get; set; }
        public int dir { get; set; }
        public int offset { get; set; }
        public string tag { get; set; }
        public int rate { get; set; }
        /// <summary>タグの値 → 主軸の値（表の v）の式</summary>
        public string formula { get; set; }
    }

    public class RangeInfo
    {
        public float min { get; set; }
        public float max { get; set; }
        public float step { get; set; }
        /// <summary>範囲をどこから決めたか（"actions" 動作設定の目標／"seen" 実行中に動いた範囲／"default" どちらも無い時）</summary>
        public List<string> source { get; set; } = new();
        public float? actionMin { get; set; }
        public float? actionMax { get; set; }
        public float? seenMin { get; set; }
        public float? seenMax { get; set; }
        /// <summary>seen だけで決めた時に両側へ足した幅（度・mm）</summary>
        public float? margin { get; set; }
        /// <summary>書き出した時の主軸の値</summary>
        public float current { get; set; }
    }

    public class PartInfo
    {
        /// <summary>役割（"主軸"・スロット名・"主軸の子" など）</summary>
        public string role { get; set; }
        public string objectName { get; set; }
        /// <summary>prefab の中の元の道筋（UnitInfo の path と同じ書き方）</summary>
        public string path { get; set; }
        /// <summary>姿勢の基準にした元の親の道筋（rows の位置・回転はこの親から見た local）</summary>
        public string parentPath { get; set; }
    }

    public class RowInfo
    {
        /// <summary>主軸の値（度・mm）</summary>
        public float v { get; set; }
        /// <summary>部品ごと（parts の順）に [px, py, pz, qx, qy, qz, qw]</summary>
        public List<float[]> p { get; set; } = new();
    }

    public class SlotCheck
    {
        public string slot { get; set; }
        public string modelPath { get; set; }
        /// <summary>回転中心に指定した部品（無ければ空＝モデルの原点）</summary>
        public string pivotSourcePath { get; set; }
        /// <summary>計算の基準（回転中心のピボットかモデル）の位置。基準(base)から見た mm</summary>
        public List<float> rootPosMm { get; set; }
    }

    public class CheckInfo
    {
        /// <summary>この値の時の位置（主軸の値）</summary>
        public float at { get; set; }
        /// <summary>主軸の回転中心（ピボットかモデル）。基準(base)から見た mm</summary>
        public List<float> mainRootPosMm { get; set; }
        public string mainPivotSourcePath { get; set; }
        public List<SlotCheck> slots { get; set; } = new();
        /// <summary>機構の計算が使っている値（機構ごと。並行リンクは solver・rodLenMm・linkRMm・linkN など）</summary>
        public Dictionary<string, object> values { get; set; } = new();
    }

    public class MechRecord
    {
        public string mechId { get; set; }
        public string name { get; set; }
        /// <summary>0:スライダークランク 1:ゼネバ 2:レバー 3:並行リンク 4:揺動</summary>
        public int type { get; set; }
        public string typeName { get; set; }
        /// <summary>ユニットの動作モデルの道筋（UnitInfo の path）</summary>
        public string unitPath { get; set; }
        /// <summary>確かめ用の mm の基準にした物（主軸の元の親）の道筋</summary>
        public string basePath { get; set; }
        /// <summary>子ユニットが載る部品の道筋（KMX は子ユニットをこの部品の下へ付け替える）</summary>
        public string childUnitParentPath { get; set; }
        public InputInfo input { get; set; }
        public RangeInfo range { get; set; }
        public List<PartInfo> parts { get; set; } = new();
        public List<RowInfo> rows { get; set; } = new();
        public CheckInfo check { get; set; }
        public string warning { get; set; }
    }

    public class FileData
    {
        public string format { get; set; } = "kmx-exmech-table 0.1";
        public string createdAt { get; set; }
        public string note { get; set; } = "座標は Unity（左手系）の local のまま。rows の p は parts の順に [px,py,pz,qx,qy,qz,qw]（parentPath の物から見た localPosition と localRotation）。" +
            "主軸の値 v は回転は度、直動は mm。表の間は線形（回転は slerp）で補ってよい。check の mm は basePath の物の位置・向きから見た値（スケールは掛けない）";
        public List<MechRecord> mechs { get; set; } = new();
    }

    private static readonly string[] TypeNames = { "スライダークランク機構", "ゼネバ機構", "レバー機構", "並行リンク機構", "揺動機構", "ピストンクランク機構" };

    /// <summary>
    /// 動いている拡張機構の表を作って書き出す。書いた先を返す（書けなければ null）
    /// </summary>
    public static string Export()
    {
        var data = new FileData { createdAt = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
        var byPath = BuildPathIndex();
        foreach (var ex in Object.FindObjectsByType<ExMechScript>(FindObjectsSortMode.None).OrderBy(e => e.unitSetting?.name))
        {
            var rec = BuildRecord(ex, byPath);
            if (rec != null)
            {
                data.mechs.Add(rec);
            }
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        Debug.LogWarning("[ExMechTable] WebGL では書き出せません");
        return null;
#else
        var path = Path.Combine(Application.streamingAssetsPath, "Datas", FileName);
        var opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 日本語をそのまま出力
        };
        File.WriteAllText(path, JsonSerializer.Serialize(data, opts));
        Debug.Log($"[ExMechTable] {data.mechs.Count} 個の拡張機構の表を書き出しました：{path}");
        return path;
#endif
    }

    /// <summary>
    /// 1 つの拡張機構の表を作る。主軸を今の値 → 最小 → 最大 → 今の値と順に動かし（解の枝を実行中と同じにするため）、
    /// 最小 → 最大の間を記録する。終わったら transform を元に戻す
    /// </summary>
    private static MechRecord BuildRecord(ExMechScript ex, Dictionary<string, GameObject> byPath)
    {
        var unit = ex.unitSetting;
        if ((unit == null) || (ex.MechInfo == null) || (ex.DriveTransform == null))
        {
            return null;
        }
        var act = unit.actionSetting;
        var rec = new MechRecord
        {
            mechId = unit.mechId,
            name = unit.name,
            type = ex.MechType,
            typeName = (ex.MechType >= 0) && (ex.MechType < TypeNames.Length) ? TypeNames[ex.MechType] : "",
        };
        if (act.exModeChange && (ex.MechType != 4) && (ex.MechType != 5))
        {
            // 回転⇔直動を入れ替える機構（スライダークランクの解く向き）は主軸の transform ではなく SetExTarget で動かすので未対応
            rec.warning = "exModeChange（回転⇔直動の入れ替え）の機構は表にしていません";
            return rec;
        }
        var isRotate = ex.IsMainRotate;
        rec.input = new InputInfo
        {
            mode = act.mode,
            axis = act.axis,
            isRotate = isRotate,
            unit = isRotate ? "deg" : "mm",
            dir = act.dir,
            offset = act.offset,
            tag = act.tag,
            rate = act.rate,
            formula = act.isExternal
                ? (isRotate ? "v[度] = dir * タグの値 / rate + offset" : "v[mm] = dir * タグの値 / rate * 1000 + offset")
                : "v = 動作設定の target * dir + offset（内部の動作）",
        };

        // 部品（動かされる物）：主軸と主軸の子、各スロットのモデルと子（回転中心(位置のみ)は親子を変えず、この機構では動かさないので除く）
        var mainCad = CadObject(ex.MechInfo.mainAxis?.model);
        var partObjs = new List<(string role, GameObject obj)>();
        void AddPart(string role, GameObject obj)
        {
            obj = CadObject(obj);
            if ((obj != null) && !partObjs.Any(p => p.obj == obj))
            {
                partObjs.Add((role, obj));
            }
        }
        AddPart("主軸", mainCad);
        if (ex.Setting?.main != null)
        {
            foreach (var c in ex.Setting.main.children.Where(c => (c.gameObject != null) && (c.type != 2)))
            {
                AddPart("主軸の子", c.gameObject);
            }
        }
        var slots = ex.GetSlots();
        foreach (var (slot, axis) in slots)
        {
            if (axis?.model == null)
            {
                continue;
            }
            AddPart(slot, axis.model);
            foreach (var c in axis.children)
            {
                AddPart(slot + "の子", c);
            }
        }
        var parents = new List<Transform>();
        foreach (var (role, obj) in partObjs)
        {
            var path = DesignPath(obj);
            var parentPath = ParentPath(path);
            Transform parent = null;
            if ((parentPath != "") && byPath.TryGetValue(parentPath, out var po) && (po != null))
            {
                parent = po.transform;
            }
            if (parent == null)
            {
                // 元の親が見つからない時は今の親から見る（parentPath は空にする）
                parent = obj.transform.parent;
                parentPath = "";
            }
            parents.Add(parent);
            rec.parts.Add(new PartInfo { role = role, objectName = obj.name, path = path, parentPath = parentPath });
        }
        rec.unitPath = DesignPath(mainCad);
        rec.childUnitParentPath = DesignPath(CadObject(ex.parentModel));

        // 確かめ用の基準＝主軸の元の親
        var baseT = (mainCad != null) ? parents[0] : ex.DriveTransform.parent;
        rec.basePath = (mainCad != null) ? rec.parts[0].parentPath : "";
        Vector3 ToMm(Vector3 w) => (baseT != null ? Quaternion.Inverse(baseT.rotation) * (w - baseT.position) : w) * 1000f;
        Vector3 ToDir(Vector3 w) => baseT != null ? Quaternion.Inverse(baseT.rotation) * w : w;

        // 範囲
        var step = 1f;
        var current = ex.ReadMainValue();
        var range = new RangeInfo { step = step, current = R(current, 3) };
        float lo = float.MaxValue, hi = float.MinValue;
        if (act.isInternal && (act.actions.Count > 0))
        {
            var vs = act.actions.Select(a => a.target * a.dir + a.offset).ToList();
            range.actionMin = vs.Min();
            range.actionMax = vs.Max();
            lo = Mathf.Min(lo, vs.Min());
            hi = Mathf.Max(hi, vs.Max());
            range.source.Add("actions");
        }
        if (ex.seenMin <= ex.seenMax)
        {
            range.seenMin = R(ex.seenMin, 3);
            range.seenMax = R(ex.seenMax, 3);
            if (ex.seenMax - ex.seenMin >= step * 0.5f)
            {
                lo = Mathf.Min(lo, ex.seenMin);
                hi = Mathf.Max(hi, ex.seenMax);
                range.source.Add("seen");
            }
        }
        if (range.source.Contains("seen") && !range.source.Contains("actions"))
        {
            // 外部の主軸は動作設定が無く、実行中に動いた範囲しか分からない。
            // 書き出しの前に端（逃げ位置など）まで動いていないことがあるので、両側に 10 刻み分足す
            lo -= step * SeenMarginSteps;
            hi += step * SeenMarginSteps;
            range.margin = step * SeenMarginSteps;
        }
        if (!(hi - lo >= step * 0.5f))
        {
            // 動作設定にも実行中にも範囲が無い（外部の主軸で、まだ動いていない）
            lo = isRotate ? -180f : -100f;
            hi = isRotate ? 180f : 100f;
            range.source.Add("default");
        }
        range.min = Mathf.Floor(lo / step) * step;
        range.max = Mathf.Ceil(hi / step) * step;
        rec.range = range;

        // 今の姿勢を控える（ユニットの下は全部）
        var unitRoot = unit.unitObject != null ? unit.unitObject.transform : ex.DriveTransform;
        var snapshot = unitRoot.GetComponentsInChildren<Transform>(true)
            .Select(t => (t, t.localPosition, t.localRotation)).ToList();
        try
        {
            // 今の値 → 最小（記録しない）
            for (var v = current; v > range.min; v -= step)
            {
                Drive(ex, v);
            }
            // 最小 → 最大（記録する）
            var lastQ = new Quaternion[partObjs.Count];
            var n = Mathf.RoundToInt((range.max - range.min) / step);
            for (var k = 0; k <= n; k++)
            {
                var v = range.min + k * step;
                Drive(ex, v);
                var row = new RowInfo { v = R(v, 3) };
                for (var i = 0; i < partObjs.Count; i++)
                {
                    var t = partObjs[i].obj.transform;
                    var parent = parents[i];
                    var lp = parent != null ? parent.InverseTransformPoint(t.position) : t.position;
                    var lq = parent != null ? Quaternion.Inverse(parent.rotation) * t.rotation : t.rotation;
                    // 隣の行と同じ側の符号にそろえる（補間で遠回りしないように）
                    if ((k > 0) && (Quaternion.Dot(lastQ[i], lq) < 0f))
                    {
                        lq = new Quaternion(-lq.x, -lq.y, -lq.z, -lq.w);
                    }
                    lastQ[i] = lq;
                    row.p.Add(new[] { R(lp.x, 6), R(lp.y, 6), R(lp.z, 6), R(lq.x, 7), R(lq.y, 7), R(lq.z, 7), R(lq.w, 7) });
                }
                rec.rows.Add(row);
            }
            // 確かめ用の値（主軸 0。範囲外なら最小）。最大から少しずつ戻して取る
            var at = ((range.min <= 0f) && (0f <= range.max)) ? 0f : range.min;
            for (var v = range.max; v > at; v -= step)
            {
                Drive(ex, v);
            }
            Drive(ex, at);
            rec.check = BuildCheck(ex, slots, at, ToMm, ToDir);
            // 確かめた値 → 今の値へ少しずつ戻す（解の枝を実行中と同じに）
            if (current >= at)
            {
                for (var v = at; v < current; v += step)
                {
                    Drive(ex, v);
                }
            }
            else
            {
                for (var v = at; v > current; v -= step)
                {
                    Drive(ex, v);
                }
            }
            Drive(ex, current);
        }
        finally
        {
            foreach (var (t, lp, lq) in snapshot)
            {
                if (t != null)
                {
                    t.localPosition = lp;
                    t.localRotation = lq;
                }
            }
        }
        return rec;
    }

    /// <summary>主軸に値を入れて機構を 1 回計算する</summary>
    private static void Drive(ExMechScript ex, float v)
    {
        ex.WriteMainValue(v);
        ex.RenewNow();
    }

    private static CheckInfo BuildCheck(ExMechScript ex, List<(string slot, ExMechAxisInfo axis)> slots, float at,
        System.Func<Vector3, Vector3> toMm, System.Func<Vector3, Vector3> toDir)
    {
        var check = new CheckInfo { at = at };
        var main = ex.MechInfo.mainAxis;
        if (main?.model != null)
        {
            check.mainRootPosMm = V(toMm(main.root.position));
            var mainPivot = ex.Setting?.main?.children?.Find(d => (d.type >= 1) && (d.gameObject != null));
            check.mainPivotSourcePath = mainPivot != null ? DesignPath(mainPivot.gameObject) : "";
        }
        foreach (var (slot, axis) in slots)
        {
            if (axis?.model == null)
            {
                continue;
            }
            check.slots.Add(new SlotCheck
            {
                slot = slot,
                modelPath = DesignPath(CadObject(axis.model)),
                pivotSourcePath = axis.pivotSource != null ? DesignPath(axis.pivotSource) : "",
                rootPosMm = V(toMm(axis.root.position)),
            });
        }
        ex.MechInfo.AddCheckValues(check.values, toMm, toDir);
        return check;
    }

    /// <summary>
    /// prefab の部品に戻す（ピボットなど組み立てで作った入れ物なら、その下の部品）
    /// </summary>
    private static GameObject CadObject(GameObject obj)
    {
        if (obj == null)
        {
            return null;
        }
        if (GlobalScript.designPaths.ContainsKey(obj))
        {
            return obj;
        }
        foreach (Transform c in obj.transform)
        {
            if (GlobalScript.designPaths.ContainsKey(c.gameObject))
            {
                return c.gameObject;
            }
        }
        return obj;
    }

    /// <summary>設計パス → 物（同じパスが複数ある時は最初＝元の prefab の物）</summary>
    private static Dictionary<string, GameObject> BuildPathIndex()
    {
        var ret = new Dictionary<string, GameObject>();
        foreach (var kv in GlobalScript.designPaths)
        {
            if (kv.Key == null)
            {
                continue;
            }
            var p = kv.Value.Replace("\\", "/");
            if (!ret.ContainsKey(p))
            {
                ret[p] = kv.Key;
            }
        }
        return ret;
    }

    private static string DesignPath(GameObject obj) => RobotAssemblyExport.DesignPath(obj);

    private static string ParentPath(string path)
    {
        var i = path.LastIndexOf('/');
        return i > 0 ? path.Substring(0, i) : "";
    }

    private static float R(float v, int digits) => (float)System.Math.Round(v, digits);

    private static List<float> V(Vector3 v) => new List<float> { R(v.x, 3), R(v.y, 3), R(v.z, 3) };
}
