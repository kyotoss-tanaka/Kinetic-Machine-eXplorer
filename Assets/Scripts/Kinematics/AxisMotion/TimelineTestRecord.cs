using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Parameters;
using UnityEngine;

/// <summary>
/// 時刻ごとの動きの試験の数字（timeline_&lt;機番&gt;.json）を書き出す（2026-12-13。Godot で 7603 を時刻で動かす時の答え）。
/// 「Kyotoss/機構の試験の数字を書き出す…」で出す所を選んだ時（SwingTestRecord.Dir）だけ動く。ふだんの動きは変えない。
/// 読み込みが済んでから 3 サイクル分（t0＝初めに書いた時の ComInner の時刻）、物理の 1 ステップごと（全部の FixedUpdate の後）に、
/// ComInner の時刻と、内部の動作のユニットごとに innerPosition・動作部・拡張機構の部品（スロット）・チャックの子の姿勢を書く。
/// 物は cadPath（設定の JSON に書いてある path）と livePath（再生中の親子のパス）の両方で示す。
/// KMX が挟んだ物（主軸・欄の _Pivot、揺動の _Command）は wrap に書き、挟んだ物（root）と中のモデル（model）の両方の姿勢を書く
/// </summary>
public class TimelineTestRecord : MonoBehaviour
{
    /// <summary>書き方の版</summary>
    private const int Version = 1;

    /// <summary>書くサイクルの数</summary>
    private const int Cycles = 3;

    /// <summary>0＝まだ見ていない・1＝書かない・2＝書いている／書いた</summary>
    private static int state;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatic()
    {
        state = 0;
    }

    /// <summary>
    /// 内部の動作の FixedUpdate から呼ぶ。書き出す所が決まっていれば、初めの 1 回だけ記録の物を作る
    /// </summary>
    public static void Ensure()
    {
        if (state != 0)
        {
            return;
        }
        if (!MotionTestRecord.Enabled)
        {
            state = 1;
            return;
        }
        state = 2;
        new GameObject("TimelineTestRecord").AddComponent<TimelineTestRecord>();
    }

    /// <summary>
    /// 書く物 1 つ。root＝KMX が動かす物（挟んだ物があればそれ）、mid＝_Command の中の _Pivot（揺動で主軸に回転中心がある時だけ）、
    /// model＝CAD のモデル（挟んだ物が無ければ root と同じ）
    /// </summary>
    private class Obj
    {
        public string cadPath;
        public string wrap;
        public Transform root;
        public Transform mid;
        public Transform model;
    }

    private class Slot
    {
        public string name;
        public Obj obj;
    }

    private class Chuck
    {
        public string name;
        public Obj obj;
    }

    private class Unit
    {
        public MotionInternal mi;
        public string name;
        public string cadPath;
        public Transform unitObject;
        public Obj move;
        public int mechIndex = -1;
        public int exType = -1;
        public readonly List<Slot> slots = new List<Slot>();
        public readonly List<Chuck> chuck = new List<Chuck>();
    }

    private class Mech
    {
        public string mechId;
        public int cycle;
        public readonly List<Unit> units = new List<Unit>();
        public readonly StringBuilder frames = new StringBuilder();
        public int count;
        /// <summary>初めに書いた時の ComInner の時刻</summary>
        public int t0 = -1;
        public bool written;
    }

    private IEnumerator Start()
    {
        var wait = new WaitForFixedUpdate();
        ComInner com = null;
        List<Mech> mechs = null;
        var tries = 0;
        while (true)
        {
            yield return wait;
            if (mechs == null)
            {
                // 読み込みが済むまで待つ（拡張機構の部品・チャックの子がまだ決まっていない）
                if (!GlobalScript.isLoaded || GlobalScript.isLoading)
                {
                    continue;
                }
                // 内部の時計（ComInner）で動く時だけ。無ければ少し待ってやめる
                if (com == null)
                {
                    com = FindFirstObjectByType<ComInner>();
                }
                if (com == null)
                {
                    if (++tries > 500)
                    {
                        Debug.LogWarning("[時刻ごとの動き] 内部の時計（ComInner）が無いので、試験の数字は書きません");
                        break;
                    }
                    continue;
                }
                mechs = Collect();
                if (mechs.Count == 0)
                {
                    mechs = null;
                    continue;
                }
            }
            var t = com.time;
            var left = false;
            foreach (var m in mechs)
            {
                if (m.written)
                {
                    continue;
                }
                if (m.t0 < 0)
                {
                    m.t0 = t;
                }
                AppendFrame(m, t);
                if (t - m.t0 >= Cycles * m.cycle)
                {
                    Write(m);
                }
                else
                {
                    left = true;
                }
            }
            if (!left)
            {
                break;
            }
        }
        Destroy(gameObject);
    }

    /// <summary>挟んだ _Pivot の中の CAD のモデル（名前＋"_Pivot" が挟んだ物の名前になっている子）</summary>
    private static Transform InnerOfPivot(Transform pivot)
    {
        foreach (Transform c in pivot)
        {
            if (c.name + "_Pivot" == pivot.name)
            {
                return c;
            }
        }
        return null;
    }

    /// <summary>
    /// ユニットの動作部と主軸のスロット。AxisMotionBase.SetExMechSetting と同じ決め方：
    /// 主軸の子モデルに種別≧1（回転中心）があれば動作部を _Pivot で包む。揺動（種別 4）は指令だけ受ける _Command を兄弟に作る
    /// </summary>
    private static (Obj move, Obj main) MoveAndMain(MotionInternal mi, UnitSetting us)
    {
        var moveObject = mi.RecMoveObject.transform;
        var ex = us.exMechSetting;
        var info = (mi.exScript != null) ? mi.exScript.MechInfo : null;
        if ((ex == null) || (info == null) || (info.mainAxis?.model == null))
        {
            return (new Obj { cadPath = us.path, root = moveObject, model = moveObject }, null);
        }
        // 主軸のモデル（揺動では _Command に差し替える前の物。回転中心があれば _Pivot）
        var mainModel = info.mainAxis.model.transform;
        Transform pivot = null;
        var cad = mainModel;
        var hasMainPivot = ex.main?.children?.Find(d => (d.type >= 1) && (d.gameObject != null)) != null;
        if (hasMainPivot && (InnerOfPivot(mainModel) != null))
        {
            pivot = mainModel;
            cad = InnerOfPivot(mainModel);
        }
        var main = new Obj { cadPath = us.path, wrap = (pivot != null) ? "pivot" : null, root = mainModel, model = cad };
        Obj move;
        if (moveObject != mainModel)
        {
            // 揺動：動作部＝_Command（ロッドと同じ親・同じ初期のローカルの姿勢）
            move = new Obj { cadPath = us.path, wrap = (pivot != null) ? "command+pivot" : "command", root = moveObject, mid = pivot, model = cad };
        }
        else
        {
            move = new Obj { cadPath = us.path, wrap = main.wrap, root = moveObject, model = cad };
        }
        return (move, main);
    }

    /// <summary>内部の動作のユニットを機番ごとに集める</summary>
    private static List<Mech> Collect()
    {
        var loader = FindFirstObjectByType<ParameterLoader>();
        var mechs = new List<Mech>();
        foreach (var mi in FindObjectsByType<MotionInternal>(FindObjectsSortMode.None))
        {
            var us = mi.RecUnit;
            if ((us == null) || (mi.RecMoveObject == null))
            {
                continue;
            }
            var m = mechs.Find(d => d.mechId == us.mechId);
            if (m == null)
            {
                var cycle = GlobalScript.MasterCycle(us.mechId);
                m = new Mech { mechId = us.mechId, cycle = cycle > 0 ? cycle : 4000 };
                mechs.Add(m);
            }
            var (move, main) = MoveAndMain(mi, us);
            var u = new Unit
            {
                mi = mi,
                name = us.name,
                cadPath = us.path,
                unitObject = (us.unitObject != null) ? us.unitObject.transform : null,
                move = move,
            };
            var ex = us.exMechSetting;
            var info = (mi.exScript != null) ? mi.exScript.MechInfo : null;
            if ((ex != null) && (info != null))
            {
                u.exType = ex.type;
                u.mechIndex = (loader != null) ? loader.RecExMechIndex(ex) : -1;
                foreach (var (name, ax) in ExMechTestRecord.SlotList(info))
                {
                    if ((ax == null) || (ax.model == null))
                    {
                        continue;
                    }
                    Obj obj;
                    if (ax == info.mainAxis)
                    {
                        obj = main;
                    }
                    else
                    {
                        // 欄の path（同じモデルの欄が 2 つあれば初めの方）
                        var data = ex.datas?.Find(d => d.gameObject == ax.model);
                        obj = new Obj
                        {
                            cadPath = data?.path ?? "",
                            wrap = (ax.pivot != null) ? "pivot" : null,
                            root = ax.root,
                            model = ax.model.transform,
                        };
                    }
                    u.slots.Add(new Slot { name = name, obj = obj });
                }
            }
            var chuck = mi.RecChuck;
            if (chuck?.children != null)
            {
                foreach (var c in chuck.children)
                {
                    var mo = c.setting?.moveObject;
                    if (mo != null)
                    {
                        // チャックの子はユニット。cadPath はそのユニットの UnitInfo.json の path
                        u.chuck.Add(new Chuck { name = c.name, obj = new Obj { cadPath = c.setting.path, root = mo.transform, model = mo.transform } });
                    }
                }
            }
            m.units.Add(u);
        }
        foreach (var m in mechs)
        {
            m.units.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        }
        return mechs;
    }

    private static string F(float f) => MotionTestRecord.F(f);
    private static string S(string s) => MotionTestRecord.S(s);
    private static string V(Vector3 v) => $"{F(v.x)}, {F(v.y)}, {F(v.z)}";
    private static string Q(Quaternion q) => $"{F(q.x)}, {F(q.y)}, {F(q.z)}, {F(q.w)}";

    /// <summary>再生中の親子のパス（シーンの一番上から。"/" でつなぐ）</summary>
    private static string LivePath(Transform t)
    {
        if (t == null)
        {
            return null;
        }
        var names = new List<string>();
        for (var p = t; p != null; p = p.parent)
        {
            names.Add(p.name);
        }
        names.Reverse();
        return string.Join("/", names);
    }

    private static string SN(string s) => (s != null) ? S(s) : "null";

    /// <summary>姿勢 1 つ：[localPosition(3), localRotation(4), position(3), rotation(4)]</summary>
    private static string P(Transform t) => (t != null) ? $"[{V(t.localPosition)}, {Q(t.localRotation)}, {V(t.position)}, {Q(t.rotation)}]" : "null";

    /// <summary>1 つの物の姿勢。r＝root、p＝_Command の中の _Pivot（ある時だけ）、m＝model（root と違う時だけ）</summary>
    private static string ObjFrame(Obj o)
    {
        var sb = new StringBuilder();
        sb.Append($"{{ \"r\": {P(o.root)}");
        if (o.mid != null)
        {
            sb.Append($", \"p\": {P(o.mid)}");
        }
        if (o.model != o.root)
        {
            sb.Append($", \"m\": {P(o.model)}");
        }
        sb.Append(" }");
        return sb.ToString();
    }

    /// <summary>1 つの物の見出し（パスと親のパス。再生中に親は変わらない）</summary>
    private static string ObjHead(Obj o)
    {
        var sb = new StringBuilder();
        sb.Append($"\"cadPath\": {SN(o.cadPath)}, \"wrap\": {SN(o.wrap)}, \"livePath\": {SN(LivePath(o.root))}, \"parentLivePath\": {SN(LivePath(o.root.parent))}");
        if (o.mid != null)
        {
            sb.Append($", \"pivotLivePath\": {SN(LivePath(o.mid))}, \"pivotParentLivePath\": {SN(LivePath(o.mid.parent))}");
        }
        sb.Append($", \"rootIsModel\": {(o.model == o.root ? "true" : "false")}");
        if (o.model != o.root)
        {
            sb.Append($", \"modelLivePath\": {SN(LivePath(o.model))}, \"modelParentLivePath\": {SN(LivePath(o.model?.parent))}");
        }
        return sb.ToString();
    }

    /// <summary>
    /// 1 ステップ分。u の並びは見出しの units と同じ。
    /// i＝innerPosition、move＝動作部、slots＝拡張機構のスロット（見出しの slots と同じ並び）、chuck＝チャックの子
    /// </summary>
    private static void AppendFrame(Mech m, int t)
    {
        var sb = m.frames;
        if (m.count > 0)
        {
            sb.Append(",\n");
        }
        sb.Append($"    {{ \"t\": {t}, \"u\": [");
        for (var k = 0; k < m.units.Count; k++)
        {
            var u = m.units[k];
            if (k > 0)
            {
                sb.Append(",\n      ");
            }
            sb.Append($"{{ \"i\": [{V(u.mi.RecInner)}], \"move\": {ObjFrame(u.move)}");
            if (u.slots.Count > 0)
            {
                sb.Append(", \"slots\": [" + string.Join(", ", u.slots.Select(s => ObjFrame(s.obj))) + "]");
            }
            if (u.chuck.Count > 0)
            {
                sb.Append(", \"chuck\": [" + string.Join(", ", u.chuck.Select(c => ObjFrame(c.obj))) + "]");
            }
            sb.Append(" }");
        }
        sb.Append("] }");
        m.count++;
    }

    private static void Write(Mech m)
    {
        m.written = true;
        var sb = new StringBuilder();
        sb.Append("  \"input\": {\n");
        sb.Append($"    \"version\": {Version},\n");
        sb.Append("    \"coordinates\": \"Unity の座標（左手系・Y が上）。位置は m、回転は四元数 [x, y, z, w]（Unity の Quaternion）。" +
            "姿勢 1 つは [localPosition(3), localRotation(4), position(3), rotation(4)]（ローカルは親から見た値、後ろの 2 つはワールド）。" +
            "innerPosition は内部の動作の位置：回転の軸は localEulerAngles と同じ度、直動の軸は localPosition と同じ m\",\n");
        sb.Append("    \"paths\": \"cadPath は設定の JSON に書いてある path（プレハブの一番上の下から）。ユニットと動作部は UnitInfo.json の path、" +
            "拡張機構のスロットは ExMechInfo.json の datas の path（主軸 main だけは UnitInfo.json の path。ExMechInfo.json の main には path が無い）、" +
            "チャックの子は ChuckUnitInfo.json の name のユニットの UnitInfo.json の path。livePath は再生中の親子のパス（シーンの一番上から）で、" +
            "読み込みの時に親が変わる（ユニットの下・拡張機構の (ExMech) の下など）ので、cadPath と親が違う。" +
            "動作部は KMX が包むことがある：wrap=pivot は主軸の子モデルに回転中心がある時、CAD のモデルを <名前>_Pivot で包み、KMX は _Pivot を動かす。" +
            "wrap=command は揺動（種別 4）の時、ロッドの兄弟に <名前>_Command を作り、KMX は _Command を動かして機構がロッドを置く。" +
            "wrap=command+pivot はその両方（_Command は _Pivot の兄弟、p が _Pivot）。拡張機構の欄の回転中心も wrap=pivot（<モデル名>_Pivot）。" +
            "wrap があれば livePath・r は挟んだ物、modelLivePath・m は中の CAD のモデル。wrap が null なら r だけ（rootIsModel=true）\",\n");
        sb.Append($"    \"mechId\": {S(m.mechId)}, \"cycleMs\": {m.cycle}, \"cycles\": {Cycles}, \"t0\": {m.t0}, \"fixedDeltaTime\": {F(Time.fixedDeltaTime)}, \"useVirtualTime\": {(ComInner.useVirtualTime ? "true" : "false")},\n");
        sb.Append("    \"units\": [\n");
        for (var k = 0; k < m.units.Count; k++)
        {
            var u = m.units[k];
            sb.Append($"      {{ \"unit\": {S(u.name)}, \"isRotate\": {(u.mi.isRotate ? "true" : "false")}, \"cadPath\": {SN(u.cadPath)}, \"livePath\": {SN(LivePath(u.unitObject))},\n");
            sb.Append($"        \"move\": {{ {ObjHead(u.move)} }}");
            if (u.exType >= 0)
            {
                sb.Append($",\n        \"mechIndex\": {u.mechIndex}, \"exType\": {u.exType}, \"slots\": [\n");
                sb.Append(string.Join(",\n", u.slots.Select(s => $"          {{ \"slot\": {S(s.name)}, {ObjHead(s.obj)} }}")));
                sb.Append("\n        ]");
            }
            if (u.chuck.Count > 0)
            {
                sb.Append(",\n        \"chuck\": [\n");
                sb.Append(string.Join(",\n", u.chuck.Select(c => $"          {{ \"name\": {S(c.name)}, \"parentUnit\": {S(u.name)}, {ObjHead(c.obj)} }}")));
                sb.Append("\n        ]");
            }
            sb.Append($" }}{(k + 1 < m.units.Count ? "," : "")}\n");
        }
        sb.Append("    ]\n  },\n");
        sb.Append("  \"answer\": {\n");
        sb.Append($"    \"frameCount\": {m.count},\n");
        sb.Append("    \"frames\": [\n");
        sb.Append(m.frames);
        sb.Append("\n    ]\n  }\n");
        MotionTestRecord.Write("timeline", "時刻ごとの動き", m.mechId, sb.ToString());
    }
}
