using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// スライダークランク機構・レバー機構・ゼネバ機構の試験に使う数字（入力と答え）を書き出す（2026-12-12）。
/// 揺動機構などと同じく、Editor のメニュー「Kyotoss/機構の試験の数字を書き出す…」で出す所を選んだ時だけ（SwingTestRecord.PrefDir を使う）。
/// 1 ユニット 1 ファイル（slider_／lever_／geneva_&lt;ユニット&gt;.json）。計算を Core に移す前と後で同じかを並べて見るため。
/// この 3 つは Transform の親子（主軸のモデルに付けた点・ガイドの空間・計算の空間）で動くので、
/// 入力は各スロット（主軸・ガイド・カムフォロア/コンロッド・スライダー）の root とモデルのワールドの位置・姿勢、
/// 答えは初期化の後の機構の値（フィールドの全部。点の GameObject は位置・姿勢）と、入力の値ごとに今の RenewPos で置いた時の様子・ログの全部
/// </summary>
public static class ExMechTestRecord
{
    /// <summary>可動範囲（lo〜hi）を等分する数</summary>
    public const int RangeSamples = 20;

    /// <summary>Transform 1 つの様子をそのまま JSON にする（ワールドの位置・姿勢と、ローカルの位置・姿勢・オイラー角）</summary>
    public static string Pose(Transform t)
    {
        if (t == null)
        {
            return "null";
        }
        string F(float f) => SwingTestRecord.F(f);
        string V(Vector3 v) => $"[{F(v.x)}, {F(v.y)}, {F(v.z)}]";
        string Q(Quaternion q) => $"[{F(q.x)}, {F(q.y)}, {F(q.z)}, {F(q.w)}]";
        return $"{{ \"name\": {SwingTestRecord.Str(t.name)}, \"pos\": {V(t.position)}, \"rot\": {Q(t.rotation)}, " +
            $"\"localPos\": {V(t.localPosition)}, \"localRot\": {Q(t.localRotation)}, \"localEuler\": {V(t.localEulerAngles)}, " +
            $"\"parent\": {(t.parent != null ? SwingTestRecord.Str(t.parent.name) : "null")}, \"parentRot\": {Q(t.parent != null ? t.parent.rotation : Quaternion.identity)} }}";
    }

    /// <summary>スロットの名前と軸（主軸・ガイド・カムフォロア/コンロッド・スライダー・axisInfos の順）</summary>
    internal static List<(string name, ExMechAxisInfo ax)> SlotList(ExMechInfo info)
    {
        var list = new List<(string, ExMechAxisInfo)>
        {
            ("main", info.mainAxis),
            ("guide", info.guideAxis),
            ("pntA", info.pntAAxis),
            ("slider", info.sliderAxis),
        };
        for (var i = 0; i < info.axisInfos.Count; i++)
        {
            list.Add(($"axis{i}", info.axisInfos[i]));
        }
        return list;
    }

    /// <summary>
    /// スロット 1 つ。parentSlot＝root の親になっているスロット（モデルか回転中心。無ければ null）、
    /// children＝モデルのすぐ下の子の名前・ローカルの位置・姿勢（スライダークランクがコンロッドの一番遠い点を探す元。2026-12-12 godot から）
    /// </summary>
    private static string Slot(List<(string name, ExMechAxisInfo ax)> all, string name, ExMechAxisInfo ax)
    {
        if ((ax == null) || (ax.model == null))
        {
            return $"{{ \"slot\": {SwingTestRecord.Str(name)}, \"hasModel\": false }}";
        }
        var root = ax.root;
        var p = root.parent;
        string parentSlot = null;
        foreach (var (n, a) in all)
        {
            if ((p != null) && (a != null) && (a.model != null) && (a != ax) && ((p == a.model.transform) || (p == a.root)))
            {
                parentSlot = n;
                break;
            }
        }
        var kids = new List<string>();
        foreach (Transform c in ax.model.transform)
        {
            var lp = c.localPosition;
            var lr = c.localRotation;
            kids.Add($"{{ \"name\": {SwingTestRecord.Str(c.name)}, \"localPos\": [{SwingTestRecord.F(lp.x)}, {SwingTestRecord.F(lp.y)}, {SwingTestRecord.F(lp.z)}], " +
                $"\"localRot\": [{SwingTestRecord.F(lr.x)}, {SwingTestRecord.F(lr.y)}, {SwingTestRecord.F(lr.z)}, {SwingTestRecord.F(lr.w)}] }}");
        }
        return $"{{ \"slot\": {SwingTestRecord.Str(name)}, \"hasModel\": true, \"rootIsModel\": {(root == ax.model.transform ? "true" : "false")}, " +
            $"\"parentSlot\": {(parentSlot != null ? SwingTestRecord.Str(parentSlot) : "null")},\n" +
            $"        \"root\": {Pose(root)},\n        \"model\": {Pose(ax.model.transform)},\n        \"children\": [{string.Join(", ", kids)}] }}";
    }

    /// <summary>スロット（主軸・ガイド・カムフォロア/コンロッド・スライダー・axisInfos）と workSpace の様子</summary>
    public static string Slots(ExMechInfo info)
    {
        var all = SlotList(info);
        var list = all.ConvertAll(s => Slot(all, s.name, s.ax));
        return "[\n      " + string.Join(",\n      ", list) + "\n    ]";
    }

    /// <summary>
    /// 機構の値（フィールドの全部。数・向き・姿勢・文字はそのまま、GameObject・IFrame は位置・姿勢。スロット・ログ・ほかの型は除く）。
    /// Core の解き方（SliderCrankSolver など。2026-12-12 Core に移した分）の値も「SliderCrankSolver.armM」の名前で入れる
    /// </summary>
    public static string Fields(ExMechInfo info)
    {
        var parts = new List<string>();
        AddFields(parts, info, true);
        return "{\n      " + string.Join(",\n      ", parts) + "\n    }";
    }

    private static void AddFields(List<string> parts, object o, bool intoCore)
    {
        string F(float f) => SwingTestRecord.F(f);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (var t = o.GetType(); (t != null) && (t != typeof(object)); t = t.BaseType)
        {
            foreach (var f in t.GetFields(flags))
            {
                if (f.Name == "recInput")
                {
                    // 書き出しの入力そのもの（入れ子にしない）
                    continue;
                }
                var v = f.GetValue(o);
                if (intoCore && (v != null) && f.FieldType.IsClass && (f.FieldType.Namespace == "Kmx.Core.Mechanisms") && !(v is ExMechDiagResult))
                {
                    AddFields(parts, v, false);
                    continue;
                }
                string s = v switch
                {
                    bool b => b ? "true" : "false",
                    int n => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    float x => F(x),
                    string str => SwingTestRecord.Str(str),
                    Vector2 v2 => $"[{F(v2.x)}, {F(v2.y)}]",
                    Vector3 v3 => $"[{F(v3.x)}, {F(v3.y)}, {F(v3.z)}]",
                    Quaternion q => $"[{F(q.x)}, {F(q.y)}, {F(q.z)}, {F(q.w)}]",
                    Kmx.Core.Math3D.Vec3 v3 => $"[{F(v3.x)}, {F(v3.y)}, {F(v3.z)}]",
                    Kmx.Core.Math3D.Quat q => $"[{F(q.x)}, {F(q.y)}, {F(q.z)}, {F(q.w)}]",
                    GameObject go => go != null ? Pose(go.transform) : "null",
                    TransformFrame tf => Pose(tf.transform),
                    List<float> lf => "[" + string.Join(", ", lf.ConvertAll(F)) + "]",
                    _ => null,
                };
                if ((s == null) && (v == null) && ((f.FieldType == typeof(GameObject)) || (f.FieldType == typeof(IFrame))))
                {
                    s = "null";
                }
                if (s != null)
                {
                    parts.Add($"\"{t.Name}.{f.Name}\": {s}");
                }
            }
        }
    }

    /// <summary>入力を取る（書き出す所が決まっていない時は null）。Initialize の初め、何も動かす前に呼ぶ</summary>
    public static string Capture(ExMechInfo info)
    {
        if (string.IsNullOrEmpty(SwingTestRecord.Dir))
        {
            return null;
        }
        try
        {
            return $"{{\n    \"slots\": {Slots(info)},\n    \"workSpace\": {Pose(info.workSpace != null ? info.workSpace.transform : null)},\n    \"fields\": {Fields(info)}\n  }}";
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[機構] 試験の数字の入力を取れません：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 入力の値ごとに setInput で入れて RenewPos で置き、その時の様子を取る。終わったら診断と同じく初めに戻す（Transform と機構の値）。
    /// extra＝戻す Transform（主軸のモデルなど。スロットの root は ExMechDiag.Save が入れる）
    /// </summary>
    public static string Samples(ExMechInfo info, IEnumerable<float> values, Action<float> setInput, params Transform[] extra)
    {
        string F(float f) => SwingTestRecord.F(f);
        string V(Vector3 v) => $"[{F(v.x)}, {F(v.y)}, {F(v.z)}]";
        var rows = new List<string>();
        var saved = ExMechDiag.Save(info, extra);
        try
        {
            foreach (var a in values)
            {
                setInput(a);
                info.solveOk = true;
                info.RenewPos();
                rows.Add($"{{ \"value\": {F(a)}, \"ok\": {(info.solveOk ? "true" : "false")}, \"nowPos\": {V(info.nowPos)}, \"nowAngle\": {V(info.nowAngle)},\n" +
                    $"        \"slots\": {Slots(info).Replace("\n      ", "\n          ").Replace("\n    ]", "\n        ]")},\n" +
                    $"        \"fields\": {Fields(info).Replace("\n      ", "\n          ").Replace("\n    }", "\n        }")} }}");
            }
        }
        finally
        {
            saved.Restore();
            info.solveOk = true;
        }
        return "[\n      " + string.Join(",\n      ", rows) + "\n    ]";
    }

    /// <summary>lo〜hi の RangeSamples 等分（と、足す値）</summary>
    public static List<float> Range(float lo, float hi, params float[] more)
    {
        var list = new List<float>();
        for (var i = 0; i <= RangeSamples; i++)
        {
            list.Add(lo + ((hi - lo) * i / RangeSamples));
        }
        list.AddRange(more);
        return list;
    }

    /// <summary>
    /// ストロークで動く機構（ピストンクランク・揺動）の、置いた後の様子（2026-12-12。piston_／swing_ の答えの "pose" に入れる）。
    /// 指令のモデル（commandModel）を、ロッドの向き dirWorld へストローク s だけ動かす（RenewPos が読み返すと s になる）。
    /// lo〜hi を RangeSamples 等分し、値ごとに今の RenewPos で置いた各スロットの root・モデルの様子と機構の値を取る。終わったら初めに戻す。
    /// input は Capture の答え（Initialize の初めに取った物）
    /// </summary>
    public static string StrokePose(ExMechInfo info, string input, Vector3 dirWorld, float lo, float hi)
    {
        if ((input == null) || (info.commandModel == null))
        {
            return null;
        }
        var cmd = info.commandModel.transform;
        var parent = cmd.parent;
        var init = info.initExPos;
        var samples = Samples(info, Range(lo, hi), s =>
        {
            var w = dirWorld * s;
            cmd.localPosition = init + (parent != null ? parent.InverseTransformVector(w) : w);
        }, cmd, info.mainAxis != null && info.mainAxis.model != null ? info.mainAxis.model.transform : null);
        return $"{{\n    \"input\": {input},\n    \"inputKind\": \"stroke\",\n    \"lo\": {SwingTestRecord.F(lo)},\n    \"hi\": {SwingTestRecord.F(hi)},\n" +
            $"    \"fields\": {Fields(info)},\n    \"samples\": {samples}\n  }}";
    }

    /// <summary>書き出す（prefix＝slider・lever・geneva）。input は Capture の答え。samples は Samples の答え</summary>
    public static void Write(string prefix, string kind, string unit, string input, ExMechInfo info, string inputKind, float lo, float hi, string samples)
    {
        var dir = SwingTestRecord.Dir;
        if (string.IsNullOrEmpty(dir) || (input == null))
        {
            return;
        }
        try
        {
            string S(string s) => SwingTestRecord.Str(s ?? "");
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"unit\": {S(unit)},\n");
            sb.Append($"  \"kind\": {S(kind)},\n");
            sb.Append($"  \"input\": {input},\n");
            sb.Append("  \"answer\": {\n");
            sb.Append($"    \"inputKind\": {S(inputKind)},\n");
            sb.Append($"    \"lo\": {SwingTestRecord.F(lo)},\n    \"hi\": {SwingTestRecord.F(hi)},\n");
            sb.Append($"    \"fields\": {Fields(info)},\n");
            sb.Append($"    \"samples\": {samples},\n");
            sb.Append($"    \"logLine\": {S(info.report.LastLine)},\n");
            sb.Append($"    \"logFull\": {S(info.report.LastFull)}\n");
            sb.Append("  }\n}\n");
            Directory.CreateDirectory(dir);
            var safe = string.Concat(unit.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(dir, $"{prefix}_{safe}.json");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[{kind}] 試験の数字を書き出しました：{path}");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[{kind}] 試験の数字を書き出せません：{ex.Message}");
        }
    }
}
