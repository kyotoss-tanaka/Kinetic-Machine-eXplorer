using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// ピストンクランク機構の試験に使う数字（入力と答え）を書き出す。揺動機構と同じく、Editor のメニュー
/// 「Kyotoss/機構の試験の数字を書き出す…」で出す所を選んだ時だけ（SwingTestRecord.PrefDir を使う）。
/// 1 ユニット 1 ファイル（piston_&lt;ユニット&gt;.json）。Core の試験（CoreTests）がこの入力で解き、答えと比べる。
/// 答えにはログ（1 行と、警告・知らせ・細かい行の全部）も入れる。計算を Core に移す前と後で同じかを並べて見るため
/// </summary>
public static class PistonTestRecord
{
    /// <summary>答えに残すストロークの刻みの数（lo〜hi を等分）</summary>
    public const int Samples = 10;

    /// <summary>刻み 1 つの答え（ストローク・解けたか・クランク角・コンロッドの角度・連結点・ロッドの先）</summary>
    public struct Sample
    {
        public float stroke;
        public bool ok;
        public float th;
        public float rod;
        public Vector3 pin;
        public Vector3 rodPos;
    }

    /// <summary>答え（決められなかった時は fail だけ）</summary>
    public sealed class Answer
    {
        public string fail;
        public Vector3 axis;
        public string label;
        public bool pass;
        public float thLo, thHi, maxDev, radial;
        /// <summary>2 つの解の間の角度の半分の最小（度）・その時の 2 つの解の連結点の間の長さ（m）・ストローク（m）</summary>
        public float minHalf, minGap, minGapAt;
        /// <summary>コンロッドの面の中の長さ・クランク半径（m）</summary>
        public float rodLength, crankRadius;
        public List<Sample> samples = new();
        /// <summary>ログの 1 行と、全部（ExMechReport.LastLine・LastFull）</summary>
        public string logLine = "";
        public string logFull = "";
    }

    public static void Write(string unit, Vector3 j0, Vector3 c, Vector3 k0, Vector3 dir0, float lo, float hi,
        List<PartFrame> frames, Answer ans, string pose = null)
    {
        var dir = SwingTestRecord.Dir;
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }
        try
        {
            string F(float f) => SwingTestRecord.F(f);
            string V(Vector3 v) => SwingTestRecord.V(v.ToCore());
            string S(string s) => SwingTestRecord.Str(s ?? "");
            string B(bool b) => b ? "true" : "false";
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"unit\": {S(unit)},\n");
            sb.Append("  \"input\": {\n");
            sb.Append($"    \"j0\": {V(j0)},\n    \"c\": {V(c)},\n    \"k0\": {V(k0)},\n    \"dir0\": {V(dir0)},\n");
            sb.Append($"    \"lo\": {F(lo)},\n    \"hi\": {F(hi)},\n");
            sb.Append("    \"frames\": [\n");
            for (var i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                sb.Append($"      {{ \"part\": {f.part}, \"isPivot\": {B(f.isPivot)}, \"rot\": {SwingTestRecord.Q(f.rot)} }}{(i + 1 < frames.Count ? "," : "")}\n");
            }
            sb.Append("    ]\n  },\n");
            sb.Append("  \"answer\": {\n");
            if (ans.fail != null)
            {
                sb.Append($"    \"fail\": {S(ans.fail)},\n");
            }
            else
            {
                sb.Append($"    \"axis\": {V(ans.axis)},\n");
                sb.Append($"    \"label\": {S(ans.label)},\n");
                sb.Append($"    \"pass\": {B(ans.pass)},\n");
                sb.Append($"    \"thLo\": {F(ans.thLo)},\n    \"thHi\": {F(ans.thHi)},\n    \"maxDev\": {F(ans.maxDev)},\n");
                sb.Append($"    \"radial\": {F(ans.radial)},\n");
                sb.Append($"    \"minHalf\": {F(ans.minHalf)},\n    \"minGap\": {F(ans.minGap)},\n    \"minGapAt\": {F(ans.minGapAt)},\n");
                sb.Append($"    \"rodLength\": {F(ans.rodLength)},\n    \"crankRadius\": {F(ans.crankRadius)},\n");
                sb.Append("    \"samples\": [\n");
                for (var i = 0; i < ans.samples.Count; i++)
                {
                    var s = ans.samples[i];
                    sb.Append($"      {{ \"stroke\": {F(s.stroke)}, \"ok\": {B(s.ok)}, \"th\": {F(s.th)}, \"rod\": {F(s.rod)}, \"pin\": {V(s.pin)}, \"rodPos\": {V(s.rodPos)} }}{(i + 1 < ans.samples.Count ? "," : "")}\n");
                }
                sb.Append("    ],\n");
            }
            if (pose != null)
            {
                // 置いた後の各スロットの様子（ExMechTestRecord.StrokePose）
                sb.Append($"    \"pose\": {pose.Replace("\n", "\n    ")},\n");
            }
            sb.Append($"    \"logLine\": {S(ans.logLine)},\n");
            sb.Append($"    \"logFull\": {S(ans.logFull)}\n");
            sb.Append("  }\n}\n");
            Directory.CreateDirectory(dir);
            var safe = string.Concat(unit.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(dir, $"piston_{safe}.json");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[ピストンクランク機構] 試験の数字を書き出しました：{path}");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[ピストンクランク機構] 試験の数字を書き出せません：{ex.Message}");
        }
    }
}
