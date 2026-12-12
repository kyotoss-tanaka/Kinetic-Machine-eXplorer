using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// ピストンクランク機構（Core の PistonCrankSolver）を、Unity が書き出した答え（piston_*.json。PistonTestRecord）と比べる。
    /// 揺動機構（SwingSolverTests）と同じ形・同じ許し。置き場は KMX_TEST_WORK_DIR（作業フォルダ）の下の CAD/Test。無い時は飛ばす
    /// （客先のデータなので、ファイルは試験に入れない。名前は KMX_TEST_VERBOSE=1 の時だけ出す）。
    /// ログは、回る軸の試しの行・知らせ・警告が Unity のログの全部に入っているか、1 行の中ほど（軸・範囲・長さ）が同じかを見る
    /// （頭の「機構の名前 ユニット：」と終わりの OK/NG、部品の名前の行は Unity 側で作るので見ない）。
    /// </summary>
    public class PistonCrankRecordTests
    {
        readonly ITestOutputHelper _out;
        public PistonCrankRecordTests(ITestOutputHelper output) => _out = output;

        static bool Verbose => Environment.GetEnvironmentVariable("KMX_TEST_VERBOSE") == "1";

        // 揺動機構と同じ許し（SwingSolverTests）
        const float AngleTolDeg = 1e-4f;
        const float LengthTol = 1e-6f;   // 1µm
        const float MaxDevTol = 1e-8f;   // 0.01µm

        static double Dist(Vec3 a, Vec3 b) => Math.Sqrt((double)(a.x - b.x) * (a.x - b.x) + (double)(a.y - b.y) * (a.y - b.y) + (double)(a.z - b.z) * (a.z - b.z));

        static void Near(List<string> d, string what, float expected, float actual, float tol)
        {
            if (float.IsNaN(expected) && float.IsNaN(actual)) return;
            if (expected == actual) return;   // float.MaxValue 同士など
            if (!(Math.Abs(expected - actual) <= tol)) d.Add($"{what}: 答え {expected:R}・こちら {actual:R}");
        }

        /// <summary>記録の入力で解き直し、数の答えとの違いを並べる（無ければ空）</summary>
        public static List<string> Compare(PistonRecord rec)
        {
            var d = new List<string>();
            var choice = PistonCrankSolver.ChooseAxis(rec.J0, rec.C, rec.K0, rec.Dir0, rec.Lo, rec.Hi, rec.Frames);
            if (rec.Fail != null)
            {
                // Unity の fail はログの 1 行（Core の fail の言葉を含む）
                if (choice.fail == null || !rec.Fail.Contains(choice.fail)) d.Add($"答えは解けない（{rec.Fail}）・こちらは {(choice.fail ?? "解けた")}");
                return d;
            }
            if (choice.fail != null) { d.Add($"答えは解けた・こちらは解けない（{choice.fail}）"); return d; }

            var g = new PistonCrankSolver.Geom(rec.J0, rec.C, rec.K0, choice.axis, rec.Dir0);
            double axisDeg = Math.Acos(Math.Clamp(Vec3.Dot(g.n, rec.Axis.normalized), -1f, 1f)) * 180 / Math.PI;
            if (axisDeg > AngleTolDeg) d.Add($"軸が {axisDeg:0.####}° 違う（答え {rec.Axis}・こちら {g.n}）");
            if (choice.pick.Label != rec.Label) d.Add($"軸の名前が違う（答え {rec.Label}・こちら {choice.pick.Label}）");
            var t = choice.trial;
            if (t.pass != rec.Pass) d.Add($"合格が違う（答え {rec.Pass}・こちら {t.pass}）");
            Near(d, "thLo", rec.ThLo, t.thLo, AngleTolDeg);
            Near(d, "thHi", rec.ThHi, t.thHi, AngleTolDeg);
            Near(d, "maxDev", rec.MaxDev, t.maxDev, MaxDevTol);
            Near(d, "radial", rec.Radial, choice.pick.radial, AngleTolDeg);
            Near(d, "minHalf", rec.MinHalf, t.minHalf, AngleTolDeg);
            Near(d, "minGap", rec.MinGap, t.minGap, LengthTol);
            Near(d, "minGapAt", rec.MinGapAt, t.minGapAt, LengthTol);
            Near(d, "コンロッドの長さ", rec.RodLength, g.L, LengthTol);
            Near(d, "クランク半径", rec.CrankRadius, g.CrankRadius, LengthTol);

            // 刻みごと：答えの軸で解く（Unity の書き出しと同じ。軸の違いは上で見ている）
            var ga = new PistonCrankSolver.Geom(rec.J0, rec.C, rec.K0, rec.Axis, rec.Dir0);
            foreach (var s in rec.Samples)
            {
                float th = ga.SolveFromStart(s.Stroke, out bool ok);
                var k = ga.Pin(th);
                float rod = ga.RodAngle(s.Stroke, k);
                string at = $"ストローク {s.Stroke * 1000:0.###}mm";
                if (ok != s.Ok) d.Add($"{at}: 解けたかが違う（答え {s.Ok}・こちら {ok}）");
                Near(d, at + " θ", s.Th, th, AngleTolDeg);
                Near(d, at + " コンロッドの角度", s.Rod, rod, AngleTolDeg);
                if (!(Dist(k, s.Pin) <= LengthTol)) d.Add($"{at}: 連結点が {Dist(k, s.Pin) * 1000:0.######}mm 違う");
                var rp = ga.Rod(s.Stroke);
                if (!(Dist(rp, s.RodPos) <= LengthTol)) d.Add($"{at}: ロッドの先が {Dist(rp, s.RodPos) * 1000:0.######}mm 違う");
            }
            return d;
        }

        /// <summary>ログの違い：Core が作る行（試し・知らせ・警告）が Unity のログの全部にあるか、1 行の中ほどが同じか</summary>
        public static List<string> CompareLog(PistonRecord rec)
        {
            var d = new List<string>();
            var choice = PistonCrankSolver.ChooseAxis(rec.J0, rec.C, rec.K0, rec.Dir0, rec.Lo, rec.Hi, rec.Frames);
            var full = rec.LogFull.Replace("\r\n", "\n").Split('\n').Select(x => x.Trim()).ToHashSet();
            foreach (var line in choice.lines.Concat(choice.notes).Concat(choice.warns))
            {
                if (!full.Contains(line.Trim())) d.Add($"ログに無い行：{line}");
            }
            if (choice.fail != null) return d;

            var g = new PistonCrankSolver.Geom(rec.J0, rec.C, rec.K0, choice.axis, rec.Dir0);
            // ExMechPistonCrankInfo の report.Finish の 2 つ目の引数と同じ作り
            var mid = $"回る軸 {AxisSearch.WorldAxis(g.n)}（{choice.pick.Label}）、{PistonCrankSolver.RangeText(choice.trial, rec.Lo, rec.Hi)}、" +
                $"コンロッド {g.L * 1000f:0.0}mm・クランク半径 {g.CrankRadius * 1000f:0.0}mm";
            if (!rec.LogLine.Contains(mid)) d.Add($"ログの 1 行が違う（答え {rec.LogLine}・こちら …{mid}…）");
            // コンロッドが短すぎる時の警告（Unity 側の言葉。あるかないかだけ）
            bool warnShort = rec.LogFull.Contains("コンロッドの面の中の長さが ");
            if (warnShort != PistonCrankSolver.RodTooShort(g)) d.Add($"コンロッドが短すぎる警告が違う（答え {warnShort}・こちら {!warnShort}）");
            return d;
        }

        [Fact]
        public void Unityの答えと同じ()
        {
            var work = Environment.GetEnvironmentVariable("KMX_TEST_WORK_DIR");
            if (string.IsNullOrEmpty(work) || !Directory.Exists(work))
            {
                _out.WriteLine("KMX_TEST_WORK_DIR が無いので飛ばす（作業フォルダ。下の CAD/Test の piston_*.json を読む）");
                return;
            }
            var dir = Path.Combine(work, "CAD", "Test");
            var files = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "piston_*.json").OrderBy(f => f, StringComparer.Ordinal).ToList()
                : new List<string>();
            if (files.Count == 0)
            {
                _out.WriteLine("CAD/Test に piston_*.json が無いので飛ばす");
                return;
            }
            int bad = 0, samples = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var rec = PistonRecord.Load(files[i]);
                samples += rec.Samples.Count;
                var diffs = Compare(rec).Concat(CompareLog(rec)).ToList();
                string name = Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                _out.WriteLine($"{name}: {(rec.Fail != null ? "解けない答え" : $"刻み {rec.Samples.Count}")}・違い {diffs.Count}");
                if (diffs.Count > 0)
                {
                    bad++;
                    foreach (var x in diffs.Take(Verbose ? 50 : 5)) _out.WriteLine("  " + x);
                }
            }
            _out.WriteLine($"ファイル {files.Count}・刻み {samples}・違いのあるファイル {bad}");
            Assert.Equal(0, bad);
        }

        // ── 手の形（PistonCrankTests と同じ。クランク r、コンロッド l、C 原点、K0 真上、J は +X へ） ──
        const double Rr = 0.05, Ll = 0.2;
        static readonly double X0 = Math.Sqrt(Ll * Ll - Rr * Rr);
        static readonly Vec3 HJ0 = new((float)X0, 0, 0), HC = new(0, 0, 0), HK0 = new(0, (float)Rr, 0), HDir = new(1, 0, 0);
        const float HLo = -0.02f, HHi = 0.03f;

        static List<PartFrame> AlignedFrames(Quat rot)
        {
            var f = new List<PartFrame>();
            for (int part = 0; part < 3; part++)
            {
                f.Add(new PartFrame(part, rot, false));
                f.Add(new PartFrame(part, rot, true));
            }
            return f;
        }

        [Fact]
        public void 書き出しの形を読んで比べられる()
        {
            // Unity の PistonTestRecord と同じ形で手の形の答えを書き、読んで比べる（読む所と比べる所の試験。客先のデータは使わない）
            var frames = AlignedFrames(Quat.identity);
            var choice = PistonCrankSolver.ChooseAxis(HJ0, HC, HK0, HDir, HLo, HHi, frames);
            Assert.Null(choice.fail);
            Assert.True(choice.trial.pass, choice.trial.reason);
            var json = WriteLikeUnity("手の形", HJ0, HC, HK0, HDir, HLo, HHi, frames, choice);
            var rec = PistonRecord.Parse(json);
            Assert.Equal("手の形", rec.Unit);
            Assert.Equal(6, rec.Frames.Count);
            Assert.Equal(11, rec.Samples.Count);
            Assert.Empty(Compare(rec));
            Assert.Empty(CompareLog(rec));

            // 答えをずらすと、違いとして出る
            var wrong = PistonRecord.Parse(json);
            var s = wrong.Samples[5];
            s.Rod += 0.1f;
            wrong.Samples[5] = s;
            Assert.Contains(Compare(wrong), x => x.Contains("コンロッドの角度"));
            wrong.LogFull = "";
            Assert.Contains(CompareLog(wrong), x => x.StartsWith("ログに無い行"));

            // 解けない答えも読める
            var failRec = PistonRecord.Parse(WriteLikeUnity("x", HJ0, HC, HK0, HDir, HLo, HHi, frames, new PistonCrankSolver.AxisChoice { fail = "決められない" }));
            Assert.Equal("決められない", failRec.Fail);
        }

        // PistonTestRecord.Write と ExMechPistonCrankInfo の Record の写し（数の書き方も同じ "R"・null）。ログは Core が作る行だけで組む
        static string WriteLikeUnity(string unit, Vec3 j0, Vec3 c, Vec3 k0, Vec3 dir0, float lo, float hi, List<PartFrame> frames, PistonCrankSolver.AxisChoice choice)
        {
            static string F(float f) => float.IsNaN(f) || float.IsInfinity(f) ? "null" : f.ToString("R", CultureInfo.InvariantCulture);
            static string V(Vec3 v) => $"[{F(v.x)}, {F(v.y)}, {F(v.z)}]";
            static string Q(Quat q) => $"[{F(q.x)}, {F(q.y)}, {F(q.z)}, {F(q.w)}]";
            static string Str(string s) => System.Text.Json.JsonSerializer.Serialize(s);
            static string B(bool b) => b ? "true" : "false";
            var g = choice.fail == null ? new PistonCrankSolver.Geom(j0, c, k0, choice.axis, dir0) : null;
            var logLine = g == null ? choice.fail
                : $"ピストンクランク機構 {unit}：回る軸 {AxisSearch.WorldAxis(g.n)}（{choice.pick.Label}）、{PistonCrankSolver.RangeText(choice.trial, lo, hi)}、" +
                  $"コンロッド {g.L * 1000f:0.0}mm・クランク半径 {g.CrankRadius * 1000f:0.0}mm OK";
            var logFull = logLine + "\n  詳しく：\n" + string.Concat(choice.lines.Concat(choice.notes).Concat(choice.warns).Select(x => "    " + x + "\n"));
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"unit\": {Str(unit)},\n");
            sb.Append("  \"input\": {\n");
            sb.Append($"    \"j0\": {V(j0)},\n    \"c\": {V(c)},\n    \"k0\": {V(k0)},\n    \"dir0\": {V(dir0)},\n");
            sb.Append($"    \"lo\": {F(lo)},\n    \"hi\": {F(hi)},\n");
            sb.Append("    \"frames\": [\n");
            for (var i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                sb.Append($"      {{ \"part\": {f.part}, \"isPivot\": {B(f.isPivot)}, \"rot\": {Q(f.rot)} }}{(i + 1 < frames.Count ? "," : "")}\n");
            }
            sb.Append("    ]\n  },\n");
            sb.Append("  \"answer\": {\n");
            if (g == null)
            {
                sb.Append($"    \"fail\": {Str(logLine)},\n");
            }
            else
            {
                var t = choice.trial;
                sb.Append($"    \"axis\": {V(g.n)},\n");
                sb.Append($"    \"label\": {Str(choice.pick.Label)},\n");
                sb.Append($"    \"pass\": {B(t.pass)},\n");
                sb.Append($"    \"thLo\": {F(t.thLo)},\n    \"thHi\": {F(t.thHi)},\n    \"maxDev\": {F(t.maxDev)},\n");
                sb.Append($"    \"radial\": {F(choice.pick.radial)},\n");
                sb.Append($"    \"minHalf\": {F(t.minHalf)},\n    \"minGap\": {F(t.minGap)},\n    \"minGapAt\": {F(t.minGapAt)},\n");
                sb.Append($"    \"rodLength\": {F(g.L)},\n    \"crankRadius\": {F(g.CrankRadius)},\n");
                sb.Append("    \"samples\": [\n");
                for (var i = 0; i <= 10; i++)
                {
                    var s = lo + (hi - lo) * i / 10;
                    var th = g.SolveFromStart(s, out var ok);
                    var k = g.Pin(th);
                    sb.Append($"      {{ \"stroke\": {F(s)}, \"ok\": {B(ok)}, \"th\": {F(th)}, \"rod\": {F(g.RodAngle(s, k))}, \"pin\": {V(k)}, \"rodPos\": {V(g.Rod(s))} }}{(i < 10 ? "," : "")}\n");
                }
                sb.Append("    ],\n");
            }
            sb.Append($"    \"logLine\": {Str(logLine)},\n");
            sb.Append($"    \"logFull\": {Str(logFull)}\n");
            sb.Append("  }\n}\n");
            return sb.ToString();
        }
    }
}
