using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kmx.Core.Math3D;
using Xunit;
using Xunit.Abstractions;
using Mathf = Kmx.Core.Math3D.KMath;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// スライダークランク・レバー・ゼネバ機構の試験（用意）。
    /// - 手の形：Transform に頼らない計算だけ（ExMechUnityCopy。Unity の写し）。機構を通す試験は Core の形が決まってから足す。
    /// - Unity の書き出し（slider_／lever_／geneva_*.json。ExMechTestRecord）を読めるかと、形が揃っているか。置き場は KMX_TEST_WORK_DIR の下の
    ///   CAD/Test と d974_before_core。Core に移った後は、この入力で解き直して答えと比べる試験にする
    /// </summary>
    public class ExMechTests
    {
        readonly ITestOutputHelper _out;
        public ExMechTests(ITestOutputHelper output) => _out = output;

        static bool Verbose => Environment.GetEnvironmentVariable("KMX_TEST_VERBOSE") == "1";
        const float AngTol = 1e-3f;
        const double LenTol = 1e-6;

        // ───────── スライダークランク：逆解 ─────────
        // クランクの軸を原点、クランクの長さ r、コンロッドの長さ l。スライダーのピンは高さ h の線の上。
        // クランク角 θ のピン P = r(cosθ, sinθ)。スライダーのピンが P より +X 側なら x = r cosθ + √(l² − (h − r sinθ)²)
        const double Rr = 0.05, Ll = 0.2, Hh = 0.01;

        [Theory]
        [InlineData(-150.0)]
        [InlineData(-60.0)]
        [InlineData(0.0)]
        [InlineData(45.0)]
        [InlineData(120.0)]
        public void 手の形_スライダークランクの逆解はクランク角を2つの解の一方に含む(double thDeg)
        {
            double t = thDeg * Math.PI / 180;
            double x = Rr * Math.Cos(t) + Math.Sqrt(Ll * Ll - Math.Pow(Hh - Rr * Math.Sin(t), 2));
            var res = ExMechUnityCopy.SliderCrankInverse((float)Rr, (float)Ll, new Vec3((float)x, (float)Hh, 0));
            Assert.True(res.valid, res.message);
            Assert.Equal(2, res.theta.Count);
            Assert.Contains(res.theta, th => Math.Abs(Mathf.DeltaAngle(th, (float)thDeg)) < AngTol);
            // どちらの解もコンロッドの長さ l
            foreach (var th in res.theta)
            {
                double a = th * Math.PI / 180;
                double d = Math.Sqrt(Math.Pow(x - Rr * Math.Cos(a), 2) + Math.Pow(Hh - Rr * Math.Sin(a), 2));
                Assert.True(Math.Abs(d - Ll) < 1e-5, $"θ = {th}：{d}");
            }
            // 選ぶのは大きい方の角度（今の動き）
            Assert.Equal(res.theta.Max(), res.chosen, 3);
        }

        [Fact]
        public void 手の形_スライダークランクの逆解_届かない時は解なし()
        {
            var res = ExMechUnityCopy.SliderCrankInverse((float)Rr, (float)Ll, new Vec3(1f, (float)Hh, 0));
            Assert.False(res.valid);
            Assert.Contains("解なし", res.message);
            Assert.False(ExMechUnityCopy.SliderCrankInverse(0f, (float)Ll, new Vec3(0.2f, 0, 0)).valid);
        }

        [Fact]
        public void 手の形_スライダークランクのピンの位置()
        {
            // クランクのピンが (0.03, 0.04)、スライダーの線の高さ 0.01：x = 0.03 + √(l² − 0.03²)
            var p = ExMechUnityCopy.SliderCrankPin((float)Ll, 0.01f, 0.03f, 0.04f, out var ok);
            Assert.True(ok);
            Assert.InRange(p.x, 0.03f + MathF.Sqrt(0.04f - 0.0009f) - 1e-6f, 0.03f + MathF.Sqrt(0.04f - 0.0009f) + 1e-6f);
            Assert.Equal(0.01f, p.y);
            // 届かない時：solveOk＝false。x は今の写しでは NaN（√ の中が負。Unity ではこの値でスライダーを置いている）
            var far = ExMechUnityCopy.SliderCrankPin((float)Ll, 0.01f, 0.03f, 0.5f, out var ok2);
            Assert.False(ok2);
            _out.WriteLine($"届かない時の x = {far.x}（今の動きの答え。直す前提ではない）");
        }

        [Fact]
        public void 手の形_角度の正規化()
        {
            Assert.Equal(-170f, ExMechUnityCopy.NormalizeAngle(190f));
            Assert.Equal(180f, ExMechUnityCopy.NormalizeAngle(180f));
            Assert.Equal(-90f, ExMechUnityCopy.NormalizeAngle(-90f));
            // NormalizeRad は説明（−π ＜ a ≦ π）と違い、π を −π にする（今の動きの答え）
            Assert.Equal(-Mathf.PI, ExMechUnityCopy.NormalizeRad(Mathf.PI), 5);
            Assert.Equal(0.5f, ExMechUnityCopy.NormalizeRad(0.5f + 2 * Mathf.PI), 4);
        }

        // ───────── レバー：スライダーはカムフォロアの動きのガイドの向きの成分だけ動く ─────────
        [Theory]
        [InlineData(0.0)]
        [InlineData(30.0)]
        [InlineData(-45.0)]
        [InlineData(90.0)]
        public void 手の形_レバーのスライダーはカムフォロアのガイドの向きの動き(double thDeg)
        {
            // 主軸の回転中心を原点、カムフォロアは半径 R の円の上（初め 30°）。ガイドは X
            const double R = 0.1, a0 = 30;
            Vec3 F(double deg) => new((float)(R * Math.Cos(deg * Math.PI / 180)), (float)(R * Math.Sin(deg * Math.PI / 180)), 0);
            var sliderOffset = new Vec3(0.3f, -0.05f, 0);
            var s = ExMechUnityCopy.LeverSlider(sliderOffset, F(a0 + thDeg), F(a0), Vec3.right);
            double expect = R * (Math.Cos((a0 + thDeg) * Math.PI / 180) - Math.Cos(a0 * Math.PI / 180));
            Assert.True(Math.Abs(s.x - (sliderOffset.x + expect)) < LenTol);
            Assert.Equal(sliderOffset.y, s.y);
            Assert.Equal(sliderOffset.z, s.z);
        }

        // ───────── ゼネバ：送られる側の角度は、その回転中心から見たピンの向き ─────────
        [Theory]
        [InlineData(0.0)]
        [InlineData(20.0)]
        [InlineData(-35.0)]
        [InlineData(180.0)]
        public void 手の形_ゼネバの送られる側の角度は回転中心から見たピンの向き(double phiDeg)
        {
            // 駆動の軸を原点、ピンは半径 a の円の上。送られる側の回転中心は (d, 0)
            const double A = 0.05, D = 0.12;
            double p = phiDeg * Math.PI / 180;
            var pin = new Vec3((float)(A * Math.Cos(p)), (float)(A * Math.Sin(p)), 0.3f);
            var g = new Vec3((float)D, 0, -0.2f);
            float th = ExMechUnityCopy.GenevaDriveAngle(pin, g, new Vec3(1, 1, 0));
            double expect = Math.Atan2(A * Math.Sin(p), A * Math.Cos(p) - D) * 180 / Math.PI;
            Assert.True(Math.Abs(Mathf.DeltaAngle(th, (float)expect)) < AngTol, $"{th} と {expect}");
        }

        // ───────── Unity の書き出しを読む ─────────

        /// <summary>書き出しの値の並び（ExMechTestRecord.Range と、スライダークランクの角度の時に足す値）</summary>
        static List<float> ExpectedValues(ExMechRecord r)
        {
            var list = new List<float>();
            for (var i = 0; i <= 20; i++) list.Add(r.Lo + ((r.Hi - r.Lo) * i / 20));
            if (r.Kind == "スライダークランク機構" && r.InputKind == "angle")
                list.AddRange(new[] { -180f, -150f, -120f, -90f, -60f, -30f, 0f, 30f, 60f, 90f, 120f, 150f, 180f });
            return list;
        }

        /// <summary>形の違いを並べる（無ければ空）</summary>
        public static List<string> CheckShape(ExMechRecord r, string prefix)
        {
            var d = new List<string>();
            var kind = prefix switch { "slider" => "スライダークランク機構", "lever" => "レバー機構", "geneva" => "ゼネバ機構", _ => "?" };
            if (r.Kind != kind) d.Add($"機構の名前が違う（{r.Kind}）");
            if (r.InputSlots.Count < 4 || r.InputSlots[0].Name != "main" || r.InputSlots[1].Name != "guide" || r.InputSlots[2].Name != "pntA" || r.InputSlots[3].Name != "slider")
                d.Add("スロットの並びが main・guide・pntA・slider でない");
            if (!r.WorkSpace.Has) d.Add("workSpace が無い");
            if (r.InputKind != "angle" && r.InputKind != "stroke") d.Add($"入力の種類が違う（{r.InputKind}）");
            var values = ExpectedValues(r);
            if (values.Count != r.Samples.Count) d.Add($"値の数が違う（{values.Count} のはず・{r.Samples.Count}）");
            else
                for (int i = 0; i < values.Count; i++)
                    // 等分の float の丸めは書き出し側の計算の順で 1 刻み（26.67 と 26.670002 など）違うので、範囲の大きさの 1e-6 の割合まで同じとみなす
                    if (!(Math.Abs(values[i] - r.Samples[i].Value) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(r.Lo), Math.Abs(r.Hi))))) d.Add($"{i} 番目の値が違う（{values[i]:R} のはず・{r.Samples[i].Value:R}）");
            var keys = r.Fields.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            foreach (var s in r.Samples)
            {
                if (!s.Fields.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(keys)) { d.Add($"値 {s.Value} の機構の値の名前が答えと揃っていない"); break; }
                if (s.Slots.Count != r.InputSlots.Count) { d.Add($"値 {s.Value} のスロットの数が違う"); break; }
            }
            if (string.IsNullOrEmpty(r.LogLine)) d.Add("ログの 1 行が無い");
            return d;
        }

        [Theory]
        [InlineData("slider", "")]
        [InlineData("lever", "")]
        [InlineData("geneva", "")]
        [InlineData("slider", TestRecords.D974BeforeCore)]
        [InlineData("lever", TestRecords.D974BeforeCore)]
        [InlineData("geneva", TestRecords.D974BeforeCore)]
        public void Unityの書き出しを読める(string prefix, string sub)
        {
            var files = TestRecords.Find(prefix + "_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            int bad = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var r = ExMechRecord.Load(files[i]);
                var diffs = CheckShape(r, prefix);
                string name = Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                int ng = r.Samples.Count(s => !s.Ok);
                _out.WriteLine($"{name}: {r.InputKind} {r.Lo:0.###}〜{r.Hi:0.###}・値 {r.Samples.Count}（解けない {ng}）・機構の値 {r.Fields.Count}・形の違い {diffs.Count}");
                if (diffs.Count > 0)
                {
                    bad++;
                    foreach (var x in diffs.Take(10)) _out.WriteLine("  " + x);
                }
            }
            Assert.Equal(0, bad);
        }
    }
}
