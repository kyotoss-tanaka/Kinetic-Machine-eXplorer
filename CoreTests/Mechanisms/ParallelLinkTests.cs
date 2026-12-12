using System;
using System.Collections.Generic;
using Kmx.Core.Math3D;
using Xunit;
using Xunit.Abstractions;
using Mathf = Kmx.Core.Math3D.KMath;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 並行リンク機構の試験（手で解ける形）。
    /// 解く物は ParallelLink（ParallelLinkUnityCopy.cs）を通して呼ぶ。Core に入るまでは Unity の ExMechParallelLinkInfo の写しを指している。
    /// Core に入ったら、ParallelLink を Core の物に向け替え、写しは消す。
    /// Unity が書き出す答え（parallel_*.json）と比べる試験は、書き出しの形が決まってから足す。
    /// </summary>
    public class ParallelLinkTests
    {
        readonly ITestOutputHelper _out;
        public ParallelLinkTests(ITestOutputHelper output) => _out = output;

        // ── 手の形（Unity の座標・m。回る軸は Z） ──
        // 主軸の回転中心 M を原点、アーム1 の回転中心 P0 は M の真上 a（主軸のクランク）。アーム2 の回転中心 C2 は M から +X へ d。
        // リンク1 J1 は C2 の真上 a。M・P0・J1・C2 は平行四辺形（アーム1＝P0→J1 の長さ d、アーム2＝C2→J1 の長さ a）。
        // 主軸が φ 回ると P0(φ) = (−a sinφ, a cosφ)。平行四辺形のままなら、アーム2 も φ 回り、アーム1 は回らず平行に動く。
        // φ = ±90° で 4 点が一直線になる（2 つの組み方が重なる所。R8120 シート吸引L が動作の途中で通る形）。
        const float A = 0.05f, D = 0.2f;
        static readonly Vec3 M = Vec3.zero, P0 = new(0, A, 0), C2 = new(D, 0, 0), J1 = new(D, A, 0), N = Vec3.forward;
        // ダブル：プレートの回転中心 Pp はアーム1 の上（P0 から +X へ u、軸の向きへ z）、アーム3 の回転中心 A3 は C2 から軸の向きへ z、
        // リンク2 J2 は J1 から軸の向きへ z。2 段目も平行四辺形で、プレートは回らず、アーム3 はアーム2 と同じに回る。
        const float U = 0.03f, Z = 0.02f;
        static readonly Vec3 Pp = new(U, A, Z), A3 = new(D, 0, Z), J2 = new(D, A, Z);

        static double Dist(Vec3 a, Vec3 b) => Math.Sqrt((double)(a.x - b.x) * (a.x - b.x) + (double)(a.y - b.y) * (a.y - b.y) + (double)(a.z - b.z) * (a.z - b.z));
        static Vec3 R(float deg, Vec3 v) => Quat.AngleAxis(deg, N) * v;

        const float AngTol = 1e-3f;   // 度
        // 一直線の所（φ = ±90°）の近くでは、2 つの解が重なる（√ の形）ので、float の誤差が角度で 0.03° ほどに広がる。その 2° 以内だけ 0.1°
        static float TolAt(float phi) => Math.Abs(Math.Abs(phi) - 90f) < 2f ? 0.1f : AngTol;
        const double LenTol = 1e-5;   // m（10µm）

        /// <summary>0 から end まで 1° ずつ（Unity の診断の刻み DiagStep と同じ）</summary>
        static IEnumerable<float> Sweep(float end)
        {
            int steps = (int)Math.Ceiling(Math.Abs(end));
            for (int i = 1; i <= steps; i++) yield return end * i / steps;
        }

        [Fact]
        public void 手の形_回すと主軸のクランクの点はMのまわりを回る()
        {
            // 角度の向きの確かめ：Z のまわりに 90° で +Y が −X へ
            var p = R(90f, P0);
            Assert.True(Dist(p, new Vec3(-A, 0, 0)) < 1e-7, $"{p}");
        }

        [Theory]
        [InlineData(150f)]
        [InlineData(-150f)]
        public void 手の形_LinkSim_平行四辺形はアーム2が主軸と同じ角度で一直線の所も越える(float end)
        {
            var sim = new ParallelLink.LinkSim(N, M, P0, C2, J1);
            Assert.True(sim.Valid);
            sim.Reset();
            foreach (var phi in Sweep(end))
            {
                Assert.True(sim.Step(phi), $"φ = {phi}° で解けない");
                Assert.InRange(sim.th, phi - TolAt(phi), phi + TolAt(phi));
                Assert.True(sim.dev1 < LenTol, $"φ = {phi}°：dev1 = {sim.dev1}");
            }
        }

        [Theory]
        [InlineData(150f)]
        [InlineData(-150f)]
        public void 手の形_LinkSim_ダブルの平行四辺形はプレートが回らない(float end)
        {
            var sim = new ParallelLink.LinkSim(N, M, P0, C2, J1, Pp, A3, J2);
            Assert.True(sim.Valid);
            sim.Reset();
            foreach (var phi in Sweep(end))
            {
                Assert.True(sim.Step(phi), $"φ = {phi}° で解けない");
                Assert.InRange(sim.th, phi - TolAt(phi), phi + TolAt(phi));
                Assert.InRange(sim.chi, -TolAt(phi), TolAt(phi));
                Assert.True(sim.dev1 < LenTol && sim.dev2 < LenTol, $"φ = {phi}°：dev1 = {sim.dev1}・dev2 = {sim.dev2}");
            }
        }

        /// <summary>表と SolveCurrent の結果を、手の形の答え（アーム2・アーム3＝φ、アーム1・プレート＝0）と、連結点が合うかで確かめる</summary>
        static void CheckMech(ParallelLink.Mech m, float phi)
        {
            Assert.True(m.solveOk, $"φ = {phi}° で解けない");
            Assert.True(Math.Abs(Mathf.DeltaAngle(phi, m.Arm2Angle)) < AngTol, $"φ = {phi}°：アーム2 {m.Arm2Angle}°");
            Assert.True(Math.Abs(m.Arm1Angle) < AngTol, $"φ = {phi}°：アーム1 {m.Arm1Angle}°");
            Assert.True(Dist(m.ArmCenter1, R(phi, P0)) < LenTol);
            // リンク1：アーム2 に付いた点と、アーム1 に付いた点が同じ所
            Assert.True(Dist(m.Link1OnArm2, m.ArmCenter1 + R(m.Arm1Angle, J1 - P0)) < LenTol, $"φ = {phi}°：リンク1 がずれる");
            Assert.True(Math.Abs(m.PlateAngle) < AngTol, $"φ = {phi}°：プレート {m.PlateAngle}°");
            Assert.True(Math.Abs(Mathf.DeltaAngle(phi, m.Arm3Angle)) < AngTol, $"φ = {phi}°：アーム3 {m.Arm3Angle}°");
            // リンク2：プレートに付いた点と、アーム3 に付いた点が同じ所
            Assert.True(Dist(m.Link2OnPlate, m.Arm3Center + R(m.Arm3Angle, J2 - A3)) < LenTol, $"φ = {phi}°：リンク2 がずれる");
        }

        [Fact]
        public void 手の形_表_一直線の手前までは平行四辺形のまま_刻まずに跳んでも同じ()
        {
            var m = new ParallelLink.Mech(N, M, P0, C2, J1, Pp, A3, J2);
            Assert.True(m.linkSolverReady && m.hasTable);
            // 表があるので、前の答えに頼らない（処理落ちで跳んでも同じ答え）
            foreach (var phi in new[] { 0f, 85f, -85f, 30.25f, -60.7f, 10f, 0f })
            {
                m.Solve(phi);
                CheckMech(m, phi);
            }
        }

        [Fact]
        public void 手の形_表_一直線を越えた所は今の写しの答えを並べる()
        {
            // φ = ±90° で 4 点が一直線になり、2 つの組み方が重なる。表は 0.5° ずつ「前回の連結点に近い方」で作るので、
            // 越えた後に平行四辺形のままか、反対の組み方へ入るかは、写しの計算の答え。Core に移った時に同じかを見るため、答えを並べて残す
            var m = new ParallelLink.Mech(N, M, P0, C2, J1, Pp, A3, J2);
            foreach (var phi in new[] { 89.5f, 90f, 90.5f, 91f, 100f, 135f, 179.5f, -90.5f, -100f, -179.5f })
            {
                m.Solve(phi);
                _out.WriteLine($"φ = {phi}°：アーム2 {m.Arm2Angle:0.###}°・アーム1 {m.Arm1Angle:0.###}°・プレート {m.PlateAngle:0.###}°・アーム3 {m.Arm3Angle:0.###}°・解けた {m.solveOk}");
                // どちらの組み方でも、リンクは外れない
                Assert.True(Dist(m.Link1OnArm2, m.ArmCenter1 + R(m.Arm1Angle, J1 - P0)) < LenTol, $"φ = {phi}°：リンク1 がずれる");
                Assert.True(Dist(m.Link2OnPlate, m.Arm3Center + R(m.Arm3Angle, J2 - A3)) < LenTol, $"φ = {phi}°：リンク2 がずれる");
            }
        }

        // ── 平行四辺形でない四節（アームの長さが違う）：長さが保たれ、LinkSim と表の答えが同じか（Unity の診断「揺動機構の解き方との差」と同じ比べ） ──
        static readonly Vec3 GP0 = new(0, 0.05f, 0), GC2 = new(0.2f, 0, 0), GJ1 = new(0.22f, 0.07f, 0);

        [Theory]
        [InlineData(60f)]
        [InlineData(-60f)]
        public void 手の形_平行四辺形でない四節_長さが保たれLinkSimと表が同じ(float end)
        {
            var sim = new ParallelLink.LinkSim(N, M, GP0, GC2, GJ1);
            var m = new ParallelLink.Mech(N, M, GP0, GC2, GJ1);
            double rod = Dist(GJ1, GP0), arm2 = Dist(GJ1, GC2);
            sim.Reset();
            foreach (var phi in Sweep(end))
            {
                Assert.True(sim.Step(phi));
                var p0 = R(phi, GP0);
                var j1 = GC2 + R(sim.th, GJ1 - GC2);
                Assert.True(Math.Abs(Dist(j1, p0) - rod) < LenTol, $"φ = {phi}°：ロッドの長さ");
                Assert.True(sim.dev1 < LenTol);
                m.Solve(phi);
                Assert.True(m.solveOk);
                Assert.True(Math.Abs(Dist(m.Link1OnArm2, m.ArmCenter1) - rod) < LenTol);
                Assert.True(Math.Abs(Dist(m.Link1OnArm2, GC2) - arm2) < LenTol);
                Assert.True(Math.Abs(Mathf.DeltaAngle(sim.th, m.Arm2Angle)) < 1e-2f, $"φ = {phi}°：LinkSim {sim.th}°・表 {m.Arm2Angle}°");
            }
        }

        // ── SolvePlate だけ：手の式（余弦定理）の答えと ──
        [Theory]
        [InlineData(0.0f, 80f)]     // 軸の向きのずれなし、基準は + 側の解（86.1°）の近く
        [InlineData(0.0f, -10f)]    // 基準は − 側の解（−8.7°）の近く
        [InlineData(0.015f, 80f)]   // リンク2 がプレートの回転中心から軸の向きにずれている（立体の長さから面内の長さを出す）
        public void 手の形_SolvePlate_円と円の交点(float axial, float refAngle)
        {
            // プレートの回転中心 p を原点、リンク2 の点は +X へ r（軸の向きへ axial）。アーム3 の回転中心は (ax, ay, 0)、ロッド3 の面内の長さ L
            const double r = 0.06, ax = 0.05, ay = 0.04, L = 0.05;
            var p = Vec3.zero;
            var r0 = new Vec3((float)r, 0, axial);
            var a = new Vec3((float)ax, (float)ay, 0);
            float rod3 = (float)Math.Sqrt(L * L + axial * axial);
            Assert.True(ParallelLink.SolvePlate(p, N, r0, a, rod3, refAngle, out var th, out var ok));
            Assert.True(ok);
            double dd = Math.Sqrt(ax * ax + ay * ay);
            double alpha = Math.Atan2(ay, ax) * 180 / Math.PI;
            double beta = Math.Acos((r * r + dd * dd - L * L) / (2 * r * dd)) * 180 / Math.PI;
            // 2 つの解 α ± β のうち、基準の角度に近い方
            double expect = Math.Abs(alpha + beta - refAngle) <= Math.Abs(alpha - beta - refAngle) ? alpha + beta : alpha - beta;
            Assert.InRange(th, (float)expect - AngTol, (float)expect + AngTol);
            // 解いた角度でリンク2 の点とアーム3 の回転中心の面内の長さが L
            var j = R(th, r0);
            Assert.True(Math.Abs(Math.Sqrt((double)(j.x - a.x) * (j.x - a.x) + (double)(j.y - a.y) * (j.y - a.y)) - L) < LenTol);
        }

        [Fact]
        public void 手の形_SolvePlate_届かない時は直線状にして解けないと知らせる()
        {
            var r0 = new Vec3(0.06f, 0, 0);
            var a = new Vec3(0.3f, 0, 0);   // 0.3 − 0.06 = 0.24 > 0.05
            Assert.True(ParallelLink.SolvePlate(Vec3.zero, N, r0, a, 0.05f, 0f, out var th, out var ok));
            Assert.False(ok);
            Assert.InRange(th, -AngTol, AngTol);
        }

        [Fact]
        public void 手の形_全体を回しても角度は同じ()
        {
            var rot = Quat.Euler(20f, 35f, 50f);
            var s0 = new ParallelLink.LinkSim(N, M, P0, C2, J1, Pp, A3, J2);
            var s1 = new ParallelLink.LinkSim(rot * N, rot * M, rot * P0, rot * C2, rot * J1, rot * Pp, rot * A3, rot * J2);
            var m1 = new ParallelLink.Mech(rot * N, rot * M, rot * P0, rot * C2, rot * J1, rot * Pp, rot * A3, rot * J2);
            s0.Reset();
            s1.Reset();
            foreach (var phi in Sweep(80f))
            {
                Assert.True(s0.Step(phi) && s1.Step(phi));
                Assert.InRange(s1.th, s0.th - 0.01f, s0.th + 0.01f);
                Assert.InRange(s1.chi, s0.chi - 0.01f, s0.chi + 0.01f);
                m1.Solve(phi);
                Assert.True(Math.Abs(Mathf.DeltaAngle(phi, m1.Arm2Angle)) < 0.01f && Math.Abs(m1.PlateAngle) < 0.01f, $"φ = {phi}°");
            }
        }
    }
}
