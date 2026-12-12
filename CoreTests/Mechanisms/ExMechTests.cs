using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.CoreTests.Frames;
using Xunit;
using Xunit.Abstractions;
using Mathf = Kmx.Core.Math3D.KMath;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// スライダークランク・レバー・ゼネバ機構の試験（Core の SliderCrankSolver・LeverSolver・GenevaSolver）。
    /// - 手の形：逆解・角度の正規化と、部品を TestFrame で組んで機構を丸ごと通す形（答えは手で出した物）。
    ///   部品の組み方は Unity と同じ（基の初期化 ExMechInfo.Initialize の式は ExMechTests.BaseInit に写した）。
    /// - Unity の書き出し（slider_／lever_／geneva_*.json）を読めるかと、形が揃っているか。答えとの比べは ExMechRecordTests
    /// </summary>
    public class ExMechTests
    {
        readonly ITestOutputHelper _out;
        public ExMechTests(ITestOutputHelper output) => _out = output;

        const float AngTol = 1e-3f;
        const double LenTol = 1e-6;

        static void Near(Vec3 e, Vec3 a, string what, double tol = LenTol) =>
            Assert.True(Vec3.Distance(e, a) <= tol, $"{what}：答え {e.ToString("F6")}・こちら {a.ToString("F6")}（差 {Vec3.Distance(e, a):G3}）");

        static Vec3 P(double x, double y, double z = 0) => new((float)x, (float)y, (float)z);

        static double Rad(double deg) => deg * Math.PI / 180;

        // ───────── スライダークランク：逆解 ─────────
        // クランクの軸を原点、クランクの長さ r、コンロッドの長さ l。スライダーのピンは高さ h の線の上。
        // クランク角 θ のピン P = r(cosθ, sinθ)。スライダーのピンが P より +X 側なら x = r cosθ + √(l² − (h − r sinθ)²)
        const double Rr = 0.05, Ll = 0.2, Hh = 0.01;

        static SliderCrankSolver.SolveResult Inverse(float r, float l, Vec3 pos) =>
            new SliderCrankSolver(new SliderCrankSolver.Parts(), null) { armL = r, armM = l }.InverseKinematics(pos);

        [Theory]
        [InlineData(-150.0)]
        [InlineData(-60.0)]
        [InlineData(0.0)]
        [InlineData(45.0)]
        [InlineData(120.0)]
        public void 手の形_スライダークランクの逆解はクランク角を2つの解の一方に含む(double thDeg)
        {
            double t = Rad(thDeg);
            double x = Rr * Math.Cos(t) + Math.Sqrt(Ll * Ll - Math.Pow(Hh - Rr * Math.Sin(t), 2));
            var res = Inverse((float)Rr, (float)Ll, P(x, Hh));
            Assert.True(res.valid, res.message);
            var thetas = new[] { res.theta0, res.theta1 };
            Assert.Contains(thetas, th => Math.Abs(Mathf.DeltaAngle(th, (float)thDeg)) < AngTol);
            // どちらの解もコンロッドの長さ l
            foreach (var th in thetas)
            {
                double a = Rad(th);
                double d = Math.Sqrt(Math.Pow(x - Rr * Math.Cos(a), 2) + Math.Pow(Hh - Rr * Math.Sin(a), 2));
                Assert.True(Math.Abs(d - Ll) < 1e-5, $"θ = {th}：{d}");
            }
            // 選ぶのは大きい方の角度（今の動き）
            Assert.Equal(thetas.Max(), res.chosen, 3);
        }

        [Fact]
        public void 手の形_スライダークランクの逆解_届かない時は解なし()
        {
            var res = Inverse((float)Rr, (float)Ll, new Vec3(1f, (float)Hh, 0));
            Assert.False(res.valid);
            Assert.Contains("解なし", res.message);
            Assert.False(Inverse(0f, (float)Ll, new Vec3(0.2f, 0, 0)).valid);
        }

        [Fact]
        public void 手の形_角度の正規化()
        {
            Assert.Equal(-170f, ExMechCommon.NormalizeAngle(190f));
            Assert.Equal(180f, ExMechCommon.NormalizeAngle(180f));
            Assert.Equal(-90f, ExMechCommon.NormalizeAngle(-90f));
            // NormalizeRad は説明（−π ＜ a ≦ π）と違い、π を −π にする（今の動きの答え）
            Assert.Equal(-Mathf.PI, ExMechCommon.NormalizeRad(Mathf.PI), 5);
            Assert.Equal(0.5f, ExMechCommon.NormalizeRad(0.5f + 2 * Mathf.PI), 4);
        }

        // ───────── 部品を組む（手の形） ─────────

        /// <summary>手の形の部品：ユニット（親）・workSpace・スロット（root＝モデル）</summary>
        sealed class Hand
        {
            public readonly TestFrame Unit = new("Unit"), WorkSpace;
            public readonly Dictionary<string, TestFrame> Slot = new();
            public TestFrame GuideSpace;
            public Vec3 MoveDir, PntAOffset, SliderOffset;
            public float ArmL;

            public Hand() => WorkSpace = new TestFrame("WorkSpace", Unit);

            public TestFrame Add(string slot, Vec3 pos, Quat rot)
            {
                var f = new TestFrame(slot, Unit) { position = pos, rotation = rot };
                Slot[slot] = f;
                return f;
            }

            /// <summary>ExMechInfo.Initialize の写し（ガイドの向き guideDir はメッシュから出すので渡す）</summary>
            public void BaseInit(Vec3 mainDir)
            {
                var main = Slot["main"];
                if (Slot.TryGetValue("guide", out var guide))
                {
                    GuideSpace = new TestFrame("GuideSpace");
                    GuideSpace.parent = WorkSpace.parent;
                    GuideSpace.position = main.position;
                    GuideSpace.eulerAngles = guide.eulerAngles;
                    GuideSpace.localScale = Vec3.one;
                    MoveDir = guide.InverseTransformVector(main.TransformVector(mainDir));
                }
                else
                {
                    MoveDir = mainDir;
                }
                PntAOffset = GuideSpace.InverseTransformPoint(Slot["pntA"].position);
                SliderOffset = GuideSpace.InverseTransformPoint(Slot["slider"].position);
                ArmL = Vec3.Distance(Vec3.zero, Vec3.Scale(PntAOffset, ExMechCommon.Mask(MoveDir)));
            }
        }

        static IFrame Create(string name) => new TestFrame(name);

        // ───────── スライダークランク：機構を通す ─────────
        // クランクは原点で Z のまわりに回る（主軸のモデル）。クランクのピン A は初め (0, r)。
        // スライダーのピン B は高さ h の線の上 (x0, h)、x0 = √(l² − (r − h)²)。ガイドは X。
        // コンロッドの root は A、ローカルの +Y が A→B を向き、子（一番遠い点）がローカルの (0, l, 0)＝B

        static readonly double X0 = Math.Sqrt(Ll * Ll - (Rr - Hh) * (Rr - Hh));

        (Hand h, SliderCrankSolver s) SliderCrank(bool exModeChange)
        {
            var h = new Hand();
            var a = P(0, Rr);
            var b = P(X0, Hh);
            h.Add("main", Vec3.zero, Quat.identity);
            h.Add("guide", P(0.1, Hh - 0.02), Quat.identity);
            var rod = h.Add("pntA", a, Quat.FromToRotation(Vec3.up, (b - a).normalized));
            new TestFrame("Far", rod) { localPosition = P(0, Ll) };
            h.Add("slider", b, Quat.identity);
            h.BaseInit(Vec3.forward);
            var s = new SliderCrankSolver(new SliderCrankSolver.Parts
            {
                mainRoot = h.Slot["main"], mainModel = h.Slot["main"], rodRoot = rod, rodModel = rod,
                sliderRoot = h.Slot["slider"], sliderModel = h.Slot["slider"], guideSpace = h.GuideSpace, workSpace = h.WorkSpace,
            }, Create)
            {
                exModeChange = exModeChange, mainDir = Vec3.forward, moveDir = h.MoveDir, guideDir = Vec3.right,
                armL = h.ArmL, pntAOffset = h.PntAOffset, sliderOffset = h.SliderOffset,
            };
            s.Initialize();
            return (h, s);
        }

        [Fact]
        public void 手の形_スライダークランクの初期化()
        {
            var (h, s) = SliderCrank(false);
            Assert.False(s.modeB);
            Assert.Equal((float)Ll, s.armM, 5);
            Assert.Equal((float)Rr, s.armL, 5);
            Near(Vec3.down, s.rodDir, "rodDir（コンロッドの向き。ローカルの +Y が A→B の時は down）");
            Assert.Equal("Far", s.pntFarObject.name);
            Near(P(X0, Hh), s.pntBObject.position, "PointB＝スライダーのピン");
            Assert.Same(h.Slot["slider"], s.pntBObject.parent);
            Assert.Same(h.Slot["main"], s.pntAObject.parent);
            Assert.Same(h.GuideSpace, h.Slot["pntA"].parent);
            Assert.Equal((float)X0, s.initSliderZeroX, 5);
            // 初めのクランク角は逆解の大きい方の解（90°）
            Assert.Equal(90f, s.initMainAngleOffset, 2);
        }

        [Theory]
        [InlineData(-150.0)]
        [InlineData(-60.0)]
        [InlineData(0.0)]
        [InlineData(45.0)]
        [InlineData(120.0)]
        public void 手の形_スライダークランクはクランクを回すとスライダーがガイドの上を動く(double phiDeg)
        {
            var (h, s) = SliderCrank(false);
            h.Slot["main"].localRotation = Quat.AngleAxis((float)phiDeg, Vec3.forward);
            s.Renew();
            Assert.True(s.solveOk);
            double t = Rad(90 + phiDeg);
            var a = P(Rr * Math.Cos(t), Rr * Math.Sin(t));
            var b = P(a.x + Math.Sqrt(Ll * Ll - Math.Pow(Hh - a.y, 2)), Hh);
            Near(a, s.pntAObject.position, "クランクのピン");
            Near(b, h.Slot["slider"].position, "スライダー（ピンと同じ所に置いた）");
            Near(a, h.Slot["pntA"].position, "コンロッドの root");
            Near(b, s.pntFarObject.position, "コンロッドの先（一番遠い点）がスライダーのピン");
            // nowAngle.z は −φ（今の動き：クランク角の向きと逆）
            Assert.True(Math.Abs(Mathf.DeltaAngle(s.nowAngle.z, (float)-phiDeg)) < AngTol, $"nowAngle {s.nowAngle}");
        }

        [Theory]
        [InlineData(-0.03)]
        [InlineData(0.0)]
        [InlineData(0.02)]
        public void 手の形_スライダークランクのexModeChangeはスライダーの位置からクランクを解く(double m)
        {
            var (h, s) = SliderCrank(true);
            Assert.NotNull(h.Slot["main"].parent);
            Assert.Same(s.calcSpace, h.Slot["main"].parent);
            s.moveExPos = P(m, 0);
            s.Renew();
            Assert.True(s.solveOk);
            var b = P(X0 + m, Hh);
            Near(b, h.Slot["slider"].position, "スライダー");
            var a = s.pntAObject.position;
            Assert.True(Math.Abs(Vec3.Distance(a, Vector3Zero) - Rr) < 1e-6, "クランクのピンは半径 r の上");
            Assert.True(Math.Abs(Vec3.Distance(a, b) - Ll) < 1e-5, $"コンロッドの長さ {Vec3.Distance(a, b)}");
            Near(b, s.pntFarObject.position, "コンロッドの先がスライダーのピン", 1e-5);
            Assert.Equal((float)m, s.nowPos.x, 6);
            // 解は大きい方の角度（初めは 90°）
            double th = Math.Atan2(a.y, a.x) * 180 / Math.PI;
            var ik = s.InverseKinematics(P(X0 + m, Hh));
            Assert.True(Math.Abs(Mathf.DeltaAngle((float)th, ik.chosen)) < AngTol, $"{th} と {ik.chosen}");
        }

        static readonly Vec3 Vector3Zero = Vec3.zero;

        /// <summary>
        /// コンロッドの長さの向き（ローカル）ごとの今の動き。Initialize の rodDir は「armM（成分の絶対値の最大）＝conAB.x／conAB.y」で選ぶので、
        /// 負の成分は z の枝に落ちる。また X の時は rodDir＝A→B の向きのまま、Renew は FromToRotation(rodDir, A−B) で B→A に向ける
        /// </summary>
        [Theory]
        [InlineData("+Y")]
        [InlineData("-Y")]
        [InlineData("+X")]
        [InlineData("-X")]
        [InlineData("+Z")]
        [InlineData("-Z")]
        public void 観察_コンロッドの長さの向きごとの置き方(string axis)
        {
            var local = axis switch { "+Y" => Vec3.up, "-Y" => Vec3.down, "+X" => Vec3.right, "-X" => Vec3.left, "+Z" => Vec3.forward, _ => Vec3.back };
            var h = new Hand();
            var a = P(0, Rr);
            var b = P(X0, Hh);
            h.Add("main", Vec3.zero, Quat.identity);
            h.Add("guide", P(0.1, Hh - 0.02), Quat.identity);
            var rod = h.Add("pntA", a, Quat.FromToRotation(local, (b - a).normalized));
            new TestFrame("Far", rod) { localPosition = local * (float)Ll };
            h.Add("slider", b, Quat.identity);
            h.BaseInit(Vec3.forward);
            var s = new SliderCrankSolver(new SliderCrankSolver.Parts
            {
                mainRoot = h.Slot["main"], mainModel = h.Slot["main"], rodRoot = rod, rodModel = rod,
                sliderRoot = h.Slot["slider"], sliderModel = h.Slot["slider"], guideSpace = h.GuideSpace, workSpace = h.WorkSpace,
            }, Create)
            { mainDir = Vec3.forward, moveDir = h.MoveDir, guideDir = Vec3.right, armL = h.ArmL, pntAOffset = h.PntAOffset, sliderOffset = h.SliderOffset };
            s.Initialize();
            h.Slot["main"].localRotation = Quat.AngleAxis(30, Vec3.forward);
            s.Renew();
            var off = Vec3.Distance(s.pntFarObject.position, s.pntBObject.position);
            _out.WriteLine($"{axis}：rodDir {s.rodDir}・armM {s.armM:0.####}・30° 回した時のコンロッドの先とスライダーのピンのずれ {off * 1000:0.###}mm");
            // 今の動きの答え：+Y・±Z は合う。+X は反対向き（2l ずれる）、−X・−Y は 90° 回った向き（√2·l ずれる）
            double expect = axis switch { "+X" => 2 * Ll, "-X" or "-Y" => Math.Sqrt(2) * Ll, _ => 0 };
            Assert.True(Math.Abs(off - expect) < 1e-5, $"ずれ {off}・今の動きの答え {expect}");
        }

        [Fact]
        public void 手の形_スライダークランクのexModeChangeで届かない時は解けない()
        {
            var (h, s) = SliderCrank(true);
            var crank0 = h.Slot["main"].localRotation;
            s.moveExPos = P(0.1, 0);   // ピンまで r + l より遠い
            s.Renew();
            Assert.False(s.solveOk);
            // 解けない時はクランクを動かさない（今の動き）。スライダーは置く
            Assert.True(FrameSpec.RotDiff(crank0, h.Slot["main"].localRotation) < 1e-6);
            Near(P(X0 + 0.1, Hh), h.Slot["slider"].position, "スライダー");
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
            Vec3 F(double deg) => P(R * Math.Cos(Rad(deg)), R * Math.Sin(Rad(deg)));
            var h = new Hand();
            h.Add("main", Vec3.zero, Quat.identity);
            h.Add("guide", P(0.2, -0.05), Quat.identity);
            var follower = h.Add("pntA", F(a0), Quat.identity);
            var slider = h.Add("slider", P(0.3, -0.05), Quat.identity);
            h.BaseInit(Vec3.forward);
            var l = new LeverSolver(new LeverSolver.Parts
            {
                mainRoot = h.Slot["main"], mainModel = h.Slot["main"], followerRoot = follower,
                sliderRoot = slider, sliderModel = slider, guideSpace = h.GuideSpace,
            })
            { mainDir = Vec3.forward, guideDir = Vec3.right, pntAOffset = h.PntAOffset, sliderOffset = h.SliderOffset };
            l.Initialize();
            Assert.Same(h.Slot["main"], follower.parent);
            h.Slot["main"].localRotation = Quat.AngleAxis((float)thDeg, Vec3.forward);
            l.Renew();
            Near(F(a0 + thDeg), follower.position, "カムフォロアは主軸と一緒に回る");
            double dx = R * (Math.Cos(Rad(a0 + thDeg)) - Math.Cos(Rad(a0)));
            Near(P(0.3 + dx, -0.05), slider.position, "スライダー");
        }

        // ───────── ゼネバ：送られる側の角度は、その回転中心から見たピンの向き ─────────
        [Theory]
        [InlineData(0.0)]
        [InlineData(20.0)]
        [InlineData(-35.0)]
        [InlineData(180.0)]
        public void 手の形_ゼネバの送られる側は回転中心から見たピンの向きだけ回る(double phiDeg)
        {
            // 駆動の軸を原点（Z のまわりに回る）、ピンは半径 a の円の上（初め +X）。送られる側の回転中心は (d, 0)
            const double A = 0.05, D = 0.12;
            var h = new Hand();
            var main = h.Add("main", Vec3.zero, Quat.identity);
            var driven = h.Add("guide", P(D, 0), Quat.identity);
            var pin = h.Add("slider", P(A, 0), Quat.identity);
            var g = new GenevaSolver(new GenevaSolver.Parts { mainModel = main, drivenRoot = driven, pinRoot = pin, workSpace = h.WorkSpace }, Create)
            { mainDir = Vec3.forward };
            g.Initialize();
            Near(Vec3.forward, g.guideDir, "従動の回す軸");
            Near(Vec3.forward, g.sliderDir, "ピンの回す軸");
            Assert.Equal(180f, Math.Abs(g.initDrivenOffset), 3);
            main.localRotation = Quat.AngleAxis((float)phiDeg, Vec3.forward);
            g.Renew();
            double p = Rad(phiDeg);
            var pinAt = P(A * Math.Cos(p), A * Math.Sin(p));
            Near(pinAt, pin.position, "ピンは駆動と一緒に回った所");
            double th = Math.Atan2(A * Math.Sin(p), A * Math.Cos(p) - D) * 180 / Math.PI - g.initDrivenOffset;
            var expect = Quat.AngleAxis((float)th, Vec3.forward);
            Assert.True(FrameSpec.RotDiff(expect, driven.rotation) < 1e-5, $"従動 {driven.rotation}・答え {expect}（{th}°）");
            Assert.True(FrameSpec.RotDiff(expect, pin.rotation) < 1e-5, "ピンも同じ角度");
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
                string name = TestRecords.Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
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
