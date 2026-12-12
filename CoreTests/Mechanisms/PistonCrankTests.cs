using System;
using Kmx.Core.Math3D;
using Xunit;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// ピストンクランク機構の試験（手で解ける形）。
    /// 解く物は PistonCrank（下）を通して呼ぶ。Core に PistonCrankSolver が入るまでは、Unity の ExMechPistonCrankInfo の写し
    /// （PistonCrankUnityCopy）を指している。Core に入ったら、PistonCrank を Core の物に向け替え、写しは消す。
    /// Unity が書き出す答え（piston_*.json）と比べる試験は、書き出しの形が決まってから足す。
    /// </summary>
    public class PistonCrankTests
    {
        // ── 手の形（Unity の座標・m） ──
        // クランクの軸 C を原点、回る軸は Z。クランクの長さ r、コンロッドの長さ l。ロッドの先 J は X 軸の上を +X へ動く。
        // 初め：クランクは真上（連結ピン K0 = (0, r, 0)）、J0 = (x0, 0, 0)、x0 = √(l² − r²)。
        // クランクが θ 回ると K(θ) = (−r sinθ, r cosθ, 0)。|K − J| = l から、J の x は K.x + √(l² − K.y²)。
        const double Rr = 0.05, Ll = 0.2;
        static readonly double X0 = Math.Sqrt(Ll * Ll - Rr * Rr);
        static readonly Vec3 J0 = new((float)X0, 0, 0), C = new(0, 0, 0), K0 = new(0, (float)Rr, 0), D = new(1, 0, 0);

        /// <summary>クランク角 θ（度）にするストローク</summary>
        static double StrokeFor(double thDeg)
        {
            double t = thDeg * Math.PI / 180;
            double kx = -Rr * Math.Sin(t), ky = Rr * Math.Cos(t);
            return kx + Math.Sqrt(Ll * Ll - ky * ky) - X0;
        }

        /// <summary>J から K への向きの、初めからの角度（度。Z のまわり）</summary>
        static double RodAngleFor(double thDeg)
        {
            double t = thDeg * Math.PI / 180;
            double kx = -Rr * Math.Sin(t), ky = Rr * Math.Cos(t);
            double jx = X0 + StrokeFor(thDeg);
            double a0 = Math.Atan2(Rr, -X0), a1 = Math.Atan2(ky, kx - jx);
            return (a1 - a0) * 180 / Math.PI;
        }

        static double Dist(Vec3 a, Vec3 b) => Math.Sqrt((double)(a.x - b.x) * (a.x - b.x) + (double)(a.y - b.y) * (a.y - b.y) + (double)(a.z - b.z) * (a.z - b.z));

        [Theory]
        [InlineData(-30.0)]   // J を引き出す（+X）とクランクは −側へ回る
        [InlineData(30.0)]    // 押し込むと +側へ
        [InlineData(-60.0)]
        [InlineData(45.0)]
        public void 手の形_ストロークからクランク角を解く(double thDeg)
        {
            float s = (float)StrokeFor(thDeg);
            var g = new PistonCrank.Geom(J0, C, K0, Vec3.forward, D);
            float th = g.SolveFromStart(s, out bool ok);
            Assert.True(ok);
            Assert.InRange(th, (float)thDeg - 0.01f, (float)thDeg + 0.01f);
            var k = g.Pin(th);
            double t = thDeg * Math.PI / 180;
            Assert.True(Dist(k, new Vec3((float)(-Rr * Math.Sin(t)), (float)(Rr * Math.Cos(t)), 0)) < 1e-5, $"K = {k}");
            // コンロッドの長さは変わらない
            Assert.True(Math.Abs(Dist(k, g.Rod(s)) - Ll) < 1e-5);
            Assert.InRange(g.RodAngle(s, k), (float)RodAngleFor(thDeg) - 0.01f, (float)RodAngleFor(thDeg) + 0.01f);
            Assert.True(g.TipError(s, th) < 1e-5f);
        }

        [Fact]
        public void 手の形_届く範囲は死点まで()
        {
            // J が一番遠いのは K が +X の上（θ = −90°。外の死点）：x = r + l。一番近いのは θ = +90°（内の死点）：x = l − r
            double sOut = Rr + Ll - X0, sIn = Ll - Rr - X0;
            var t = PistonCrank.TryAxis(J0, C, K0, Vec3.forward, D, (float)(sIn * 0.9), (float)(sOut * 0.9));
            Assert.True(t.pass, t.reason);
            Assert.True(t.thHi < 0 && t.thLo > 0, $"thLo = {t.thLo}・thHi = {t.thHi}");
            Assert.True(t.maxDev < PistonCrank.TipTolerance);

            var far = PistonCrank.TryAxis(J0, C, K0, Vec3.forward, D, (float)(sIn * 0.9), (float)(sOut + 0.01));
            Assert.False(far.pass);
            Assert.Contains("届かない", far.reason);
        }

        [Fact]
        public void 手の形_死点の近くでは2つの解が近い()
        {
            // 外の死点（θ = −90°）の手前まで引くと、2 つの解の間の半分（half）が小さくなる
            double sOut = Rr + Ll - X0;
            var t = PistonCrank.TryAxis(J0, C, K0, Vec3.forward, D, 0f, (float)(sOut * 0.999));
            Assert.True(t.pass, t.reason);
            Assert.True(t.NearDead, $"minHalf = {t.minHalf}");
            Assert.InRange(t.thHi, -90f, -80f);
        }

        [Fact]
        public void 手の形_全体を回しても角度は同じ()
        {
            var rot = Quat.Euler(20f, 35f, 50f);
            var g0 = new PistonCrank.Geom(J0, C, K0, Vec3.forward, D);
            var g1 = new PistonCrank.Geom(rot * J0, rot * C, rot * K0, rot * Vec3.forward, rot * D);
            foreach (var thDeg in new[] { -60.0, -30.0, 0.0, 30.0, 45.0 })
            {
                float s = (float)StrokeFor(thDeg);
                float th0 = g0.SolveFromStart(s, out _), th1 = g1.SolveFromStart(s, out _);
                Assert.InRange(th1, th0 - 0.01f, th0 + 0.01f);
                Assert.True(Dist(g1.Pin(th1), rot * g0.Pin(th0)) < 1e-5);
                Assert.InRange(g1.RodAngle(s, g1.Pin(th1)), g0.RodAngle(s, g0.Pin(th0)) - 0.01f, g0.RodAngle(s, g0.Pin(th0)) + 0.01f);
            }
        }
    }
}
