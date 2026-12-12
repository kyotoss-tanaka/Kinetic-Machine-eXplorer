using System;
using System.Collections.Generic;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 手の形の試験が呼ぶ並行リンク機構の口（Core の ParallelLinkSolver と、試験用の親子 TestParallelLinkRig を組む）。
    /// 部品は回転なし（ワールドと同じ向き）で、点の位置に置く。主軸の軸（mainDir）はワールドの軸そのまま。
    /// </summary>
    internal static class ParallelLink
    {
        public static ParallelLinkSolver.LinkSim Sim(Vec3 axis, Vec3 m, Vec3 p0, Vec3 c2, Vec3 j1) =>
            new(axis, m, p0, c2, j1, false, Vec3.zero, Vec3.zero, Vec3.zero);

        public static ParallelLinkSolver.LinkSim Sim(Vec3 axis, Vec3 m, Vec3 p0, Vec3 c2, Vec3 j1, Vec3 pp, Vec3 a3, Vec3 j2) =>
            new(axis, m, p0, c2, j1, true, pp, a3, j2);

        /// <summary>Core の ParallelLinkSolver を、点だけの手の形で組んで動かす。角度は初めの向きから軸 n のまわり（度。−180〜180）</summary>
        public sealed class Mech
        {
            public readonly TestParallelLinkRig Rig;
            public readonly ParallelLinkSolver Solver;
            readonly Vec3 n;
            readonly bool dbl;

            public Mech(Vec3 axis, Vec3 m, Vec3 p0, Vec3 c2, Vec3 j1) : this(axis, m, new[] { p0, c2, j1 }) { }
            public Mech(Vec3 axis, Vec3 m, Vec3 p0, Vec3 c2, Vec3 j1, Vec3 pp, Vec3 a3, Vec3 j2) : this(axis, m, new[] { p0, c2, j1, a3, pp, j2 }) { }

            Mech(Vec3 axis, Vec3 m, Vec3[] slotPos)
            {
                n = axis.normalized;
                dbl = slotPos.Length == 6;
                var slots = new List<TestParallelLinkRig.SlotDef>();
                foreach (var p in slotPos) slots.Add(TestParallelLinkRig.SlotDef.At(p));
                Rig = new TestParallelLinkRig(TestParallelLinkRig.SlotDef.At(m), slots, n, dbl);
                Solver = new ParallelLinkSolver(Rig, dbl, n, slots.Count);
                Solver.Initialize();
            }

            public bool linkSolverReady => Solver.linkSolverReady;
            public bool hasTable => Solver.hasTable;
            public bool solveOk => Solver.solveOk;

            /// <summary>主軸を初めの姿勢から phi（度）にして置く（Unity の動いた時と同じ計算。表がある時は刻まない）</summary>
            public void Solve(float phi) => Solver.PlaceAt(phi);

            /// <summary>
            /// 初めの向き（回転なし）から軸 n のまわりの角度（度。−180〜180）。倍精度で atan2 から出す
            /// （ParallelLinkSolver.SignedAngleAbout は float の ToAngleAxis（acos）で、0° 近くで 0.003° ほど狂うので、試験の読み取りには使わない）
            /// </summary>
            float Angle(int slot)
            {
                var q = Rig.Rot(slot);
                double s = (double)q.x * n.x + (double)q.y * n.y + (double)q.z * n.z;
                return (float)(2 * Math.Atan2(s, q.w) * 180 / Math.PI + 360 + 180) % 360 - 180;
            }

            public float Arm1Angle => Angle(0);
            public float Arm2Angle => Angle(1);
            public float Arm3Angle => dbl ? Angle(3) : 0f;
            public float PlateAngle => dbl ? Angle(4) : 0f;
            public Vec3 ArmCenter1 => Rig.Pos(0);
            public Vec3 Link1OnArm2 => Rig.Point(ParallelLinkSolver.Pt.P2_1);
            public Vec3 Link1OnArm1 => Rig.Point(ParallelLinkSolver.Pt.P2_0);
            public Vec3 Arm3Center => Rig.Pos(3);
            public Vec3 PlateCenter => Rig.Pos(4);
            public Vec3 Link2OnPlate => Rig.Point(ParallelLinkSolver.Pt.P5_4);
            public Vec3 Link2OnArm3 => Rig.Point(ParallelLinkSolver.Pt.P5_3);
        }
    }
}
