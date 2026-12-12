using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// 揺動機構の試験に使う数字（入力と答え）を書き出す。Editor で「Kyotoss/機構の試験の数字を書き出す…」で出す所を選んだ時だけ。
/// 1 ユニット 1 ファイル（swing_&lt;ユニット&gt;.json）。Core の試験（CoreTests）がこの入力で SwingSolver を解き、答えと比べる
/// </summary>
public static class SwingTestRecord
{
    public const string PrefDir = "KMX_SwingRecord_Dir";

    /// <summary>答えに残すストロークの刻みの数（lo〜hi を等分）</summary>
    const int Samples = 10;

    public static string Dir
    {
        get
        {
#if UNITY_EDITOR
            return UnityEditor.EditorPrefs.GetString(PrefDir, "");
#else
            return "";
#endif
        }
    }

    public static void Write(string unit, Vector3 a, Vector3 c, Vector3 j0, Vector3 dir0, float lo, float hi,
        List<PartFrame> frames, SwingSolver.AxisChoice choice, string pose = null)
    {
        var dir = Dir;
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }
        try
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"unit\": {Str(unit)},\n");
            sb.Append("  \"input\": {\n");
            sb.Append($"    \"a\": {V(a.ToCore())},\n    \"c\": {V(c.ToCore())},\n    \"j0\": {V(j0.ToCore())},\n    \"dir0\": {V(dir0.ToCore())},\n");
            sb.Append($"    \"lo\": {F(lo)},\n    \"hi\": {F(hi)},\n");
            sb.Append("    \"frames\": [\n");
            for (var i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                sb.Append($"      {{ \"part\": {f.part}, \"isPivot\": {(f.isPivot ? "true" : "false")}, \"rot\": {Q(f.rot)} }}{(i + 1 < frames.Count ? "," : "")}\n");
            }
            sb.Append("    ]\n  },\n");
            sb.Append("  \"answer\": {\n");
            if (choice.fail != null)
            {
                sb.Append($"    \"fail\": {Str(choice.fail)}\n");
            }
            else
            {
                var g = new SwingSolver.Geom(a.ToCore(), c.ToCore(), j0.ToCore(), choice.axis, dir0.ToCore());
                sb.Append($"    \"axis\": {V(choice.axis)},\n");
                sb.Append($"    \"label\": {Str(choice.pick.Label)},\n");
                sb.Append($"    \"pass\": {(choice.trial.pass ? "true" : "false")},\n");
                sb.Append($"    \"thLo\": {F(choice.trial.thLo)},\n    \"thHi\": {F(choice.trial.thHi)},\n    \"maxDev\": {F(choice.trial.maxDev)},\n");
                sb.Append($"    \"radial\": {F(choice.pick.radial)},\n");
                sb.Append("    \"samples\": [\n");
                for (var i = 0; i <= Samples; i++)
                {
                    var s = lo + (hi - lo) * i / Samples;
                    var th = g.SolveFromStart(s, out var ok);
                    var jt = g.Joint(th);
                    var body = g.BodyAngle(s, jt);
                    sb.Append($"      {{ \"stroke\": {F(s)}, \"ok\": {(ok ? "true" : "false")}, \"th\": {F(th)}, \"body\": {F(body)}, \"joint\": {V(jt)} }}{(i < Samples ? "," : "")}\n");
                }
                sb.Append(pose != null ? "    ],\n" : "    ]\n");
                if (pose != null)
                {
                    // 置いた後の各スロットの様子（ExMechTestRecord.StrokePose。初期化が終わった後に書き直す時だけ）
                    sb.Append($"    \"pose\": {pose.Replace("\n", "\n    ")}\n");
                }
            }
            sb.Append("  }\n}\n");
            Directory.CreateDirectory(dir);
            var safe = string.Concat(unit.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(dir, $"swing_{safe}.json");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[揺動機構] 試験の数字を書き出しました：{path}");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[揺動機構] 試験の数字を書き出せません：{ex.Message}");
        }
    }

    internal static string F(float f) => float.IsNaN(f) || float.IsInfinity(f) ? "null" : f.ToString("R", CultureInfo.InvariantCulture);
    internal static string V(Vec3 v) => $"[{F(v.x)}, {F(v.y)}, {F(v.z)}]";
    internal static string Q(Quat q) => $"[{F(q.x)}, {F(q.y)}, {F(q.z)}, {F(q.w)}]";

    internal static string Str(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20) sb.Append($"\\u{(int)ch:x4}");
                    else sb.Append(ch);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
