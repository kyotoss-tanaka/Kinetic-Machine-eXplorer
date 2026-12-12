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
    /// 揺動機構の解き方（Core の SwingSolver）の試験。
    /// - 手で解ける簡単な形（下の「手の形」）で、角度・連結点・本体の角度・軸の選び方を確かめる
    /// - Unity が書き出した答え（swing_*.json。SwingTestRecord）と比べる。置き場は、座標の試験と同じ環境変数 KMX_TEST_WORK_DIR（作業フォルダ）の
    ///   下の CAD/Test。無い時は飛ばす
    ///   （客先のデータなので、ファイルは試験に入れない。名前は KMX_TEST_VERBOSE=1 の時だけ出す）
    /// </summary>
    public class SwingSolverTests
    {
        readonly ITestOutputHelper _out;
        public SwingSolverTests(ITestOutputHelper output) => _out = output;

        static bool Verbose => Environment.GetEnvironmentVariable("KMX_TEST_VERBOSE") == "1";

        // ── Unity の答えと比べる時の許し（同じ式を同じ float で解くので、ほぼ同じになるはず） ──
        const float AngleTolDeg = 1e-3f;
        const float LengthTol = 1e-6f;   // 1µm
        // maxDev（試しの連結点のずれの最大）は float の誤差の大きさなので、値は合わない。
        // 本体の角度（Vec3.SignedAngle）は acos で出すので、ほぼ 0° の所では float で 0.02° ほどの刻みになり、ロッドの長さ（約 0.25m）を掛けて 0.1mm 近くになる。
        // 実機のデータでも、本当のずれ（倍精度）は 0.04µm なのに、Core は 84.7µm、Unity は 5.1µm だった（どの刻みで出るかが実行環境で違う）。
        // そこで、合否（TipTolerance 1mm より下か）が同じことと、差が 0.1mm 以内であることだけを見る
        const float MaxDevTol = 1e-4f;

        // ── 手の形（Unity の座標・m） ──
        // アームの回転中心 C を原点、連結点 J0 を C から +X へ r。直動軸本体の回転中心 A は J0 の真下 L。ロッドは +Y へ伸びる。
        // 回る軸は Z。アームが θ 回ると J(θ) = (r cosθ, r sinθ, 0)。ロッドの長さ（A→J）は L + s。
        const double R = 0.1, L = 0.2;
        static readonly Vec3 HA = new((float)R, (float)-L, 0), HC = new(0, 0, 0), HJ0 = new((float)R, 0, 0), HDir = new(0, 1, 0);
        // 届く範囲：|A→J| は |C−A| − r 〜 |C−A| + r（|C−A| = √(r² + L²)）。その中で
        const float HLo = -0.05f, HHi = 0.1f;

        static List<SwingSolver.PartFrame> AlignedFrames(Quat rot)
        {
            var f = new List<SwingSolver.PartFrame>();
            for (int part = 0; part < 3; part++)
            {
                f.Add(new SwingSolver.PartFrame(part, rot, false));
                f.Add(new SwingSolver.PartFrame(part, rot, true));
            }
            return f;
        }

        static double Dist(Vec3 a, Vec3 b) => Math.Sqrt((double)(a.x - b.x) * (a.x - b.x) + (double)(a.y - b.y) * (a.y - b.y) + (double)(a.z - b.z) * (a.z - b.z));

        static double Deg(double rad) => rad * 180 / Math.PI;

        [Fact]
        public void 手の形_アームが90度回るストローク()
        {
            // θ = 90° の時 J = (0, r, 0)。|A→J|² = r² + (r + L)² → s = √(r² + (r + L)²) − L
            float s = (float)(Math.Sqrt(R * R + (R + L) * (R + L)) - L);
            var g = new SwingSolver.Geom(HA, HC, HJ0, Vec3.forward, HDir);
            float th = g.SolveFromStart(s, out bool ok);
            Assert.True(ok);
            Assert.InRange(th, 90f - 0.01f, 90f + 0.01f);
            var j = g.Joint(th);
            Assert.True(Dist(j, new Vec3(0, (float)R, 0)) < 1e-5, $"J = {j}");
            // 本体（ロッド）は +Y から A→J = (−r, r + L) へ。Z のまわりに atan(r / (r + L))
            Assert.InRange(g.BodyAngle(s, j), (float)Deg(Math.Atan(R / (R + L))) - 0.01f, (float)Deg(Math.Atan(R / (R + L))) + 0.01f);
            Assert.True(g.TipError(s, th) < 1e-6f);
        }

        [Fact]
        public void 手の形_縮めると折り返しの手前の側で解く()
        {
            // |A→J|² = 2r² − 2r² cosθ + 2rL sinθ + L²。縮めるとアームは −側へ回り、tanθ = −L/r（θ ≈ −63.4°）でロッドが一番短くなる（折り返し）。
            // s = √(2r²) − L（|A→J|² = 0.02）には θ = −90° と θ = −36.87°（cos 0.8・sin −0.6）の 2 つの組み方があるが、
            // 0 から続けて縮めて届くのは、折り返しの手前の −36.87° の方
            float s = (float)(Math.Sqrt(2 * R * R) - L);
            var g = new SwingSolver.Geom(HA, HC, HJ0, Vec3.forward, HDir);
            float th = g.SolveFromStart(s, out bool ok);
            Assert.True(ok);
            float expected = (float)-Deg(Math.Atan2(0.6, 0.8));
            Assert.InRange(th, expected - 0.01f, expected + 0.01f);
            var j = g.Joint(th);
            Assert.True(Dist(j, new Vec3(0.08f, -0.06f, 0)) < 1e-5, $"J = {j}");
            // A→J = (−0.02, 0.14)：+Y から atan(0.02 / 0.14)
            float body = (float)Deg(Math.Atan2(0.02, 0.14));
            Assert.InRange(g.BodyAngle(s, j), body - 0.01f, body + 0.01f);
        }

        [Fact]
        public void 手の形_どのストロークでもロッドの長さとAからJまでが同じ()
        {
            var g = new SwingSolver.Geom(HA, HC, HJ0, Vec3.forward, HDir);
            for (int i = 0; i <= 30; i++)
            {
                float s = HLo + (HHi - HLo) * i / 30;
                float th = g.SolveFromStart(s, out bool ok);
                Assert.True(ok, $"s = {s}");
                var j = g.Joint(th);
                Assert.True(Math.Abs(Dist(j, HA) - (L + s)) < 1e-5, $"s = {s}: |A→J| = {Dist(j, HA)}・L + s = {L + s}");
                // アームの長さは変わらない・J は回る面（z = 0）から出ない
                Assert.True(Math.Abs(Dist(j, HC) - R) < 1e-6);
                Assert.True(Math.Abs(j.z) < 1e-6);
                // 伸びると +側（上）へ、縮むと −側へ回る
                if (s > 1e-4f) Assert.True(th > 0, $"s = {s}: θ = {th}");
                if (s < -1e-4f) Assert.True(th < 0, $"s = {s}: θ = {th}");
            }
        }

        [Fact]
        public void 手の形_届く範囲なら試しは合格_届かないと不合格()
        {
            var t = SwingSolver.TryAxis(HA, HC, HJ0, Vec3.forward, HDir, HLo, HHi);
            Assert.True(t.pass, t.reason);
            Assert.True(t.maxDev < SwingSolver.TipTolerance);
            Assert.True(t.thHi > 0 && t.thLo < 0, $"thLo = {t.thLo}・thHi = {t.thHi}");

            // 伸ばせるのは |C−A| + r − L ≈ 0.124 まで。0.5 は届かない
            var far = SwingSolver.TryAxis(HA, HC, HJ0, Vec3.forward, HDir, HLo, 0.5f);
            Assert.False(far.pass);
            Assert.Contains("届かない", far.reason);
        }

        [Fact]
        public void 手の形_軸はZが選ばれる()
        {
            // 部位の座標がワールドと同じ向き：候補は X・Y・Z。Y はロッドと平行で回る軸になれない。
            // X は C→J0 と同じ向き（直角からのずれ 90°）なので後回し。Z が選ばれる
            var choice = SwingSolver.ChooseAxis(HA, HC, HJ0, HDir, HLo, HHi, AlignedFrames(Quat.identity));
            Assert.Null(choice.fail);
            Assert.True(Math.Abs(Vec3.Dot(choice.axis, Vec3.forward)) > 0.99999f, $"軸 = {choice.axis}");
            Assert.True(choice.trial.pass, choice.trial.reason);
            Assert.Equal(3, choice.pick.parts.Count);
        }

        [Fact]
        public void 手の形_全体を回しても角度は同じ()
        {
            // 置き方（ユニットの傾き）に左右されない：点・ロッドの向き・部位の座標を同じ回転で回しても、答えの角度は同じ
            var rot = Quat.Euler(20f, 35f, 50f);
            var choice0 = SwingSolver.ChooseAxis(HA, HC, HJ0, HDir, HLo, HHi, AlignedFrames(Quat.identity));
            var choice1 = SwingSolver.ChooseAxis(rot * HA, rot * HC, rot * HJ0, rot * HDir, HLo, HHi, AlignedFrames(rot));
            Assert.Null(choice1.fail);
            Assert.True(Vec3.Dot(choice1.axis, rot * Vec3.forward) > 0.99999f, $"軸 = {choice1.axis}");
            var g0 = new SwingSolver.Geom(HA, HC, HJ0, choice0.axis, HDir);
            var g1 = new SwingSolver.Geom(rot * HA, rot * HC, rot * HJ0, choice1.axis, rot * HDir);
            for (int i = 0; i <= 10; i++)
            {
                float s = HLo + (HHi - HLo) * i / 10;
                float th0 = g0.SolveFromStart(s, out _), th1 = g1.SolveFromStart(s, out _);
                Assert.InRange(th1, th0 - 0.01f, th0 + 0.01f);
                Assert.InRange(g1.BodyAngle(s, g1.Joint(th1)), g0.BodyAngle(s, g0.Joint(th0)) - 0.01f, g0.BodyAngle(s, g0.Joint(th0)) + 0.01f);
                Assert.True(Dist(g1.Joint(th1), rot * g0.Joint(th0)) < 1e-5);
            }
        }

        // ───────── Unity の答えと比べる ─────────

        /// <summary>記録の入力で解き直し、答えとの違いを並べる（無ければ空）</summary>
        public static List<string> Compare(SwingRecord rec)
        {
            var d = new List<string>();
            var choice = SwingSolver.ChooseAxis(rec.A, rec.C, rec.J0, rec.Dir0, rec.Lo, rec.Hi, rec.Frames);
            if (rec.Fail != null)
            {
                if (choice.fail != rec.Fail) d.Add($"答えは解けない（{rec.Fail}）・こちらは {(choice.fail ?? "解けた")}");
                return d;
            }
            if (choice.fail != null) { d.Add($"答えは解けた・こちらは解けない（{choice.fail}）"); return d; }

            double axisDeg = Deg(Math.Acos(Math.Clamp(Vec3.Dot(choice.axis.normalized, rec.Axis.normalized), -1f, 1f)));
            if (axisDeg > AngleTolDeg) d.Add($"軸が {axisDeg:0.####}° 違う（答え {rec.Axis}・こちら {choice.axis}）");
            if (choice.pick.Label != rec.Label) d.Add($"軸の名前が違う（答え {rec.Label}・こちら {choice.pick.Label}）");
            if (choice.trial.pass != rec.Pass) d.Add($"合格が違う（答え {rec.Pass}・こちら {choice.trial.pass}）");
            Near(d, "thLo", rec.ThLo, choice.trial.thLo, AngleTolDeg);
            Near(d, "thHi", rec.ThHi, choice.trial.thHi, AngleTolDeg);
            Near(d, "maxDev", rec.MaxDev, choice.trial.maxDev, MaxDevTol);
            if ((rec.MaxDev <= SwingSolver.TipTolerance) != (choice.trial.maxDev <= SwingSolver.TipTolerance))
                d.Add($"maxDev が TipTolerance のどちら側かが違う（答え {rec.MaxDev:R}・こちら {choice.trial.maxDev:R}）");
            Near(d, "radial", rec.Radial, choice.pick.radial, AngleTolDeg);

            // 刻みごと：答えの軸で解く（Unity の書き出しと同じ。軸の違いは上で見ている）
            var g = new SwingSolver.Geom(rec.A, rec.C, rec.J0, rec.Axis, rec.Dir0);
            foreach (var s in rec.Samples)
            {
                float th = g.SolveFromStart(s.Stroke, out bool ok);
                var j = g.Joint(th);
                float body = g.BodyAngle(s.Stroke, j);
                string at = $"ストローク {s.Stroke * 1000:0.###}mm";
                if (ok != s.Ok) d.Add($"{at}: 解けたかが違う（答え {s.Ok}・こちら {ok}）");
                Near(d, at + " θ", s.Th, th, AngleTolDeg);
                Near(d, at + " 本体の角度", s.Body, body, AngleTolDeg);
                if (!(Dist(j, s.Joint) <= LengthTol)) d.Add($"{at}: 連結点が {Dist(j, s.Joint) * 1000:0.######}mm 違う");
            }
            return d;
        }

        static void Near(List<string> d, string what, float expected, float actual, float tol)
        {
            if (float.IsNaN(expected) && float.IsNaN(actual)) return;
            if (!(Math.Abs(expected - actual) <= tol)) d.Add($"{what}: 答え {expected:R}・こちら {actual:R}");
        }

        [Fact]
        public void Unityの答えと同じ()
        {
            var work = Environment.GetEnvironmentVariable("KMX_TEST_WORK_DIR");
            if (string.IsNullOrEmpty(work) || !Directory.Exists(work))
            {
                _out.WriteLine("KMX_TEST_WORK_DIR が無いので飛ばす（作業フォルダ。下の CAD/Test の swing_*.json を読む）");
                return;
            }
            var dir = Path.Combine(work, "CAD", "Test");
            var files = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "swing_*.json").OrderBy(f => f, StringComparer.Ordinal).ToList()
                : new List<string>();
            if (files.Count == 0)
            {
                _out.WriteLine("CAD/Test に swing_*.json が無いので飛ばす");
                return;
            }
            int bad = 0, samples = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var rec = SwingRecord.Load(files[i]);
                samples += rec.Samples.Count;
                var diffs = Compare(rec);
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

        [Fact]
        public void 書き出しの形を読んで比べられる()
        {
            // Unity の SwingTestRecord と同じ形で手の形の答えを書き、読んで比べる（読む所と比べる所の試験。客先のデータは使わない）
            var frames = AlignedFrames(Quat.identity);
            var choice = SwingSolver.ChooseAxis(HA, HC, HJ0, HDir, HLo, HHi, frames);
            var json = WriteLikeUnity("手の形", HA, HC, HJ0, HDir, HLo, HHi, frames, choice);
            var rec = SwingRecord.Parse(json);
            Assert.Equal("手の形", rec.Unit);
            Assert.Equal(6, rec.Frames.Count);
            Assert.Equal(11, rec.Samples.Count);
            Assert.Empty(Compare(rec));

            // 答えをずらすと、違いとして出る
            var wrong = SwingRecord.Parse(json);
            var s = wrong.Samples[5];
            s.Th += 0.1f;
            wrong.Samples[5] = s;
            Assert.Contains(Compare(wrong), x => x.Contains(" θ"));

            // 解けない答えも読める
            var failRec = SwingRecord.Parse(WriteLikeUnity("x", HA, HC, HJ0, HDir, HLo, HHi, frames, new SwingSolver.AxisChoice { fail = "決められない" }));
            Assert.Equal("決められない", failRec.Fail);
        }

        // SwingTestRecord.Write の写し（数の書き方も同じ "R"・null）
        static string WriteLikeUnity(string unit, Vec3 a, Vec3 c, Vec3 j0, Vec3 dir0, float lo, float hi, List<SwingSolver.PartFrame> frames, SwingSolver.AxisChoice choice)
        {
            static string F(float f) => float.IsNaN(f) || float.IsInfinity(f) ? "null" : f.ToString("R", CultureInfo.InvariantCulture);
            static string V(Vec3 v) => $"[{F(v.x)}, {F(v.y)}, {F(v.z)}]";
            static string Q(Quat q) => $"[{F(q.x)}, {F(q.y)}, {F(q.z)}, {F(q.w)}]";
            static string Str(string s) => System.Text.Json.JsonSerializer.Serialize(s);
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"unit\": {Str(unit)},\n");
            sb.Append("  \"input\": {\n");
            sb.Append($"    \"a\": {V(a)},\n    \"c\": {V(c)},\n    \"j0\": {V(j0)},\n    \"dir0\": {V(dir0)},\n");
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
                var g = new SwingSolver.Geom(a, c, j0, choice.axis, dir0);
                sb.Append($"    \"axis\": {V(choice.axis)},\n");
                sb.Append($"    \"label\": {Str(choice.pick.Label)},\n");
                sb.Append($"    \"pass\": {(choice.trial.pass ? "true" : "false")},\n");
                sb.Append($"    \"thLo\": {F(choice.trial.thLo)},\n    \"thHi\": {F(choice.trial.thHi)},\n    \"maxDev\": {F(choice.trial.maxDev)},\n");
                sb.Append($"    \"radial\": {F(choice.pick.radial)},\n");
                sb.Append("    \"samples\": [\n");
                for (var i = 0; i <= 10; i++)
                {
                    var s = lo + (hi - lo) * i / 10;
                    var th = g.SolveFromStart(s, out var ok);
                    var jt = g.Joint(th);
                    var body = g.BodyAngle(s, jt);
                    sb.Append($"      {{ \"stroke\": {F(s)}, \"ok\": {(ok ? "true" : "false")}, \"th\": {F(th)}, \"body\": {F(body)}, \"joint\": {V(jt)} }}{(i < 10 ? "," : "")}\n");
                }
                sb.Append("    ]\n");
            }
            sb.Append("  }\n}\n");
            return sb.ToString();
        }
    }
}
