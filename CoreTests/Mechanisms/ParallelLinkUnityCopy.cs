using Kmx.Core.Mechanisms;
using Mathf = Kmx.Core.Math3D.KMath;
using Quaternion = Kmx.Core.Math3D.Quat;
using Vector2 = System.Numerics.Vector2;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 試験が呼ぶ並行リンク機構の口。Core に並行リンク機構の解き方が入ったら、中身を Core の物に向け替え（またはこの型ごと消して試験から直に呼び）、
    /// 下の写しは消す。
    /// </summary>
    internal static class ParallelLink
    {
        public sealed class LinkSim : ParallelLinkUnityCopy.LinkSim
        {
            public LinkSim(Vector3 axis, Vector3 m, Vector3 p0, Vector3 c2, Vector3 j1) : base(axis, m, p0, c2, j1, false, default, default, default) { }
            public LinkSim(Vector3 axis, Vector3 m, Vector3 p0, Vector3 c2, Vector3 j1, Vector3 pp, Vector3 a3, Vector3 j2) : base(axis, m, p0, c2, j1, true, pp, a3, j2) { }
        }

        public static bool SolvePlate(Vector3 p, Vector3 n, Vector3 r0, Vector3 a, float rod3Len, float refPlateAngle, out float th, out bool solveOk)
            => ParallelLinkUnityCopy.SolvePlate(p, n, r0, a, rod3Len, refPlateAngle, out th, out solveOk);

        public sealed class Mech : ParallelLinkUnityCopy.Mech
        {
            public Mech(Vector3 axis, Vector3 m, Vector3 p0, Vector3 c2, Vector3 j1) : base(axis, m, p0, c2, j1, false, default, default, default) { }
            public Mech(Vector3 axis, Vector3 m, Vector3 p0, Vector3 c2, Vector3 j1, Vector3 pp, Vector3 a3, Vector3 j2) : base(axis, m, p0, c2, j1, true, pp, a3, j2) { }
        }
    }

    /// <summary>
    /// 【仮・Core に移るまで】Unity の ExMechParallelLinkInfo（refine-URP 822349f の時点）の並行リンク機構の計算の写し。
    /// 中身は直さない（合わない所は知らせる）。Core に入ったら向け替えて消す。
    /// - LinkSim：診断の解き方。Transform を使わないので、ほぼそのまま（点を ExMechParallelLinkInfo から取る所だけ、引数で受ける）。
    /// - SolvePlate：プレートの円と円の交点。計算はそのまま。Transform から取っていた値（プレートの回転中心 p・回る軸 n・
    ///   角度 0 のリンク2 の点 r0・アーム3 の回転中心 a・基準の角度）を引数で受け、プレートの角度を返す。
    /// - Mech：表（BuildTable・TryTable）と SolveCurrent の四節の計算。計算はそのまま。
    ///   Transform の親子（pntObj など）は、この写しが次の決まりで置き換えた（ここだけは写しでなく、Unity の親子を読んでこちらで組んだ物）：
    ///   ・回る軸はどの部品もワールドの同じ n（主軸の mainDir をワールドに直した物。dirs[i] は主軸の軸を各部品のローカルに直した物なので）
    ///   ・主軸のモデルは原点 M のまわりに φ 回る。アーム1 の回転中心 P0（pntObj0）は主軸に付いて回る
    ///   ・アーム2 は回転中心 C2 のまわり。アーム2 に付いた点（リンク1 の pntObj2_1・アーム3 の回転中心 pntObj3）はアーム2 と一緒に回る
    ///   ・アーム1 は P0 のまわりに TurnAboutMainAxis で回る。アーム1 に付いた点（プレートの回転中心 pntObj4）はアーム1 と一緒に回る
    ///   ・プレートの親は動かない（SolvePlate の初めで initRotA4 に戻すと、ワールドの向きも初めの向き）。プレートに付いた点（リンク2 の pntObj5_4）は一緒に回る
    ///   従来の動かし方（legacyMotion）・リンク1 が無い時・解けない時の「主軸と同じ角度の ±」は写していない。
    /// 型だけ Core の Vec3・Quat・KMath にした。Vector2 は System.Numerics の物（Unity の Vector2 と同じ float の計算）。
    /// </summary>
    internal static class ParallelLinkUnityCopy
    {
        // ───────── LinkSim（写し） ─────────

        public class LinkSim
        {
            private readonly Vector3 n, M, P0, C2, J1, Pp, A3, J2;
            private readonly bool dbl;
            private readonly float rodIn, rod3In;
            public float th, chi, dev1, dev2;
            private AngleBranch brTh, brChi;
            public bool Valid;

            private Vector3 P(Vector3 v) => Vector3.ProjectOnPlane(v, n);
            private Vector3 R(float deg, Vector3 v) => Quaternion.AngleAxis(deg, n) * v;

            public LinkSim(Vector3 axis, Vector3 m, Vector3 p0, Vector3 c2, Vector3 j1, bool isDouble, Vector3 pp, Vector3 a3, Vector3 j2)
            {
                n = axis.normalized;
                M = m;
                P0 = p0;
                C2 = c2;
                J1 = j1;
                rodIn = P(J1 - P0).magnitude;
                dbl = isDouble;
                Valid = (n != Vector3.zero) && (rodIn > 1e-6f) && (P(J1 - C2).sqrMagnitude > 1e-10f);
                if (dbl)
                {
                    Pp = pp;
                    A3 = a3;
                    J2 = j2;
                    rod3In = P(J2 - A3).magnitude;
                    Valid &= (rod3In > 1e-6f) && (P(J2 - Pp).sqrMagnitude > 1e-10f);
                }
            }

            public void Reset()
            {
                brTh.Reset();
                brChi.Reset();
            }

            private bool SolveRot(Vector3 center, Vector3 v, Vector3 fixedPnt, float L, ref AngleBranch br, out float result)
            {
                var w = P(center - fixedPnt);
                var vp = P(v);
                var alpha = Vector3.Dot(w, vp);
                var beta = Vector3.Dot(w, Vector3.Cross(n, vp));
                var k = (L * L - w.sqrMagnitude - vp.sqrMagnitude) / 2f;
                var mag = Mathf.Sqrt(alpha * alpha + beta * beta);
                result = br.last;
                if ((mag < 1e-9f) || (Mathf.Abs(k / mag) > 1f + 1e-5f))
                {
                    return false;
                }
                var phi = Mathf.Atan2(beta, alpha) * Mathf.Rad2Deg;
                var delta = Mathf.Acos(Mathf.Clamp(k / mag, -1f, 1f)) * Mathf.Rad2Deg;
                var t1 = phi + delta;
                var t2 = phi - delta;
                result = br.Pick(t1, t2);
                return true;
            }

            public bool Step(float phiDeg)
            {
                var p0 = M + R(phiDeg, P0 - M);
                if (!SolveRot(C2, J1 - C2, p0, rodIn, ref brTh, out th))
                {
                    return false;
                }
                var j1 = C2 + R(th, J1 - C2);
                var psi1 = Vector3.SignedAngle(P(J1 - P0), P(j1 - p0), n);
                dev1 = ((j1 - p0) - R(psi1, J1 - P0)).magnitude;
                if (!dbl)
                {
                    return true;
                }
                var pp = p0 + R(psi1, Pp - P0);
                var a3 = C2 + R(th, A3 - C2);
                if (!SolveRot(pp, J2 - Pp, a3, rod3In, ref brChi, out chi))
                {
                    return false;
                }
                var j2 = pp + R(chi, J2 - Pp);
                var psi3 = Vector3.SignedAngle(P(J2 - A3), P(j2 - a3), n);
                dev2 = ((j2 - a3) - R(psi3, J2 - A3)).magnitude;
                return true;
            }
        }

        // ───────── SolvePlate（計算は写し。Transform から取っていた値を引数で受ける） ─────────

        /// <summary>
        /// p＝プレートの回転中心（今）、n＝プレートの回る軸（ワールド）、r0＝角度 0 のリンク2 の点 − p、a＝アーム3 の回転中心 − p（どちらも今）、
        /// rod3Len＝ロッド3 の立体の長さ、refPlateAngle＝選ぶ基準の角度。th＝プレートの角度（初めの向きから n のまわり。度）
        /// </summary>
        public static bool SolvePlate(Vector3 p, Vector3 n, Vector3 r0, Vector3 a, float rod3Len, float refPlateAngle, out float th, out bool solveOk)
        {
            th = 0f;
            solveOk = true;
            n = n.normalized;
            if (n == Vector3.zero)
            {
                return false;
            }
            var r0In = Vector3.ProjectOnPlane(r0, n);
            var radius = r0In.magnitude;
            if (radius < 1e-6f)
            {
                return false;
            }
            // ロッド3の面内の長さ（軸の方向のずれの分を引く）
            var axial = Vector3.Dot(r0, n) - Vector3.Dot(a, n);
            var rodIn2 = rod3Len * rod3Len - axial * axial;
            var rodIn = rodIn2 > 0f ? Mathf.Sqrt(rodIn2) : 0f;
            // 面内の座標（u＝初めのリンク2の向き）
            var u = r0In / radius;
            var v = Vector3.Cross(n, u);
            var a2 = new Vector2(Vector3.Dot(a, u), Vector3.Dot(a, v));
            var d = a2.Length();
            if (d < 1e-6f)
            {
                return false;
            }
            // 円（中心 0・半径 radius）と円（中心 a2・半径 rodIn）の交点
            var k = (d * d + radius * radius - rodIn * rodIn) / (2f * d);
            var h2 = radius * radius - k * k;
            var h = h2 > 0f ? Mathf.Sqrt(h2) : 0f;   // 交点なし（伸び切り）は直線状とみなす
            if (h2 < -1e-7f)
            {
                solveOk = false;
            }
            var basePnt = a2 * (k / d);
            var perp = new Vector2(-a2.Y, a2.X) / d;
            var j1 = basePnt + perp * h;
            var j2 = basePnt - perp * h;
            var th1 = Mathf.Atan2(j1.Y, j1.X) * Mathf.Rad2Deg;
            var th2 = Mathf.Atan2(j2.Y, j2.X) * Mathf.Rad2Deg;
            // 表の値（無ければ前回の角度）に近い方
            th = Mathf.Abs(Mathf.DeltaAngle(th1, refPlateAngle)) <= Mathf.Abs(Mathf.DeltaAngle(th2, refPlateAngle)) ? th1 : th2;
            return true;
        }

        // ───────── 表と SolveCurrent の四節（計算は写し。Transform の親子はクラスの説明の決まりで置き換えた） ─────────

        public class Mech
        {
            public const float TableStep = 0.5f;
            public const int TableHalf = 360;

            // 初めの点（ワールド）
            readonly Vector3 n, M, P0, C2, J1, Pp0, A30, J20;
            readonly bool isDouble;

            // Initialize の四節リンク解析の準備（写し）
            readonly Vector3 linkN, linkU, linkV, initDir1, initDir3;
            readonly float linkR, rodLenInPlane;
            readonly Vector2 initJ2;
            public readonly bool linkSolverReady;

            // 計算の状態（写し）
            Vector2 lastJ2;
            float lastPlateAngle, refPlateAngle;
            public bool solveOk = true;
            Vector2[] tableJ;
            float[] tablePlate;
            public bool hasTable;

            // 今の姿勢（Transform の代わり）：アーム2・アーム1・プレート・アーム3 の、初めからの n のまわりの角度（度）と点
            public float Arm2Angle, Arm1Angle, PlateAngle, Arm3Angle;
            public Vector3 ArmCenter1, Link1OnArm2, PlateCenter, Arm3Center, Link2OnPlate;

            public Mech(Vector3 axis, Vector3 m, Vector3 p0, Vector3 c2, Vector3 j1, bool dbl, Vector3 pp, Vector3 a3, Vector3 j2)
            {
                n = axis.normalized;
                M = m;
                P0 = p0;
                C2 = c2;
                J1 = j1;
                isDouble = dbl;
                Pp0 = pp;
                A30 = a3;
                J20 = j2;
                initDir1 = J1 - P0;
                initDir3 = J20 - A30;
                // Initialize の写し（c＝アーム2 の回転中心、j0＝リンク1 − c、linkN＝アーム2 の回る軸＝n）
                var c = C2;
                var j0 = J1 - c;
                linkN = n;
                linkU = Vector3.ProjectOnPlane(j0, linkN).normalized;
                linkV = Vector3.Cross(linkN, linkU);
                linkR = Vector3.ProjectOnPlane(j0, linkN).magnitude;
                lastJ2 = new Vector2(Vector3.Dot(j0, linkU), Vector3.Dot(j0, linkV));
                initJ2 = lastJ2;
                rodLenInPlane = Vector3.ProjectOnPlane(initDir1, linkN).magnitude;
                linkSolverReady = (linkR > 1e-6f) && (initDir1.magnitude > 1e-6f);
                if (linkSolverReady)
                {
                    BuildTable();
                }
                Place(0f);
            }

            Vector3 R(float deg, Vector3 v) => Quaternion.AngleAxis(deg, n) * v;

            /// <summary>TurnAboutMainAxis の写し（返すのは n のまわりの角度）</summary>
            float TurnAboutMainAxis(Vector3 from, Vector3 to)
            {
                var p0 = Vector3.ProjectOnPlane(from, n);
                var p1 = Vector3.ProjectOnPlane(to, n);
                if ((n == Vector3.zero) || (p0.sqrMagnitude < 1e-12f) || (p1.sqrMagnitude < 1e-12f))
                {
                    return 0f;
                }
                return Vector3.SignedAngle(p0, p1, n);
            }

            /// <summary>主軸を初めの姿勢から ang（度）にして解く（RenewPos で表がある時と同じ：刻まずに 1 回）</summary>
            public void Solve(float ang)
            {
                solveOk = true;
                SolveCurrent(ang);
            }

            void Place(float ang)
            {
                SolveCurrent(ang);
                solveOk = true;
            }

            /// <summary>BuildTable の写し</summary>
            void BuildTable()
            {
                var cnt = (TableHalf * 2) + 1;
                tableJ = new Vector2[cnt];
                tablePlate = new float[cnt];
                hasTable = false;
                foreach (var dir in new[] { 1, -1 })
                {
                    lastJ2 = initJ2;
                    lastPlateAngle = 0f;
                    SolveCurrent(0f);
                    tableJ[TableHalf] = lastJ2;
                    tablePlate[TableHalf] = lastPlateAngle;
                    for (var i = 1; i <= TableHalf; i++)
                    {
                        SolveCurrent(dir * i * TableStep);
                        tableJ[TableHalf + (dir * i)] = lastJ2;
                        tablePlate[TableHalf + (dir * i)] = lastPlateAngle;
                    }
                }
                lastJ2 = initJ2;
                lastPlateAngle = 0f;
                hasTable = true;
            }

            /// <summary>TryTable の写し</summary>
            public bool TryTable(float ang, out Vector2 j, out float plate)
            {
                j = Vector2.Zero;
                plate = 0f;
                if (!hasTable)
                {
                    return false;
                }
                var f = (ang / TableStep) + TableHalf;
                if ((f < 0f) || (f > TableHalf * 2))
                {
                    return false;
                }
                var i0 = Mathf.Min(Mathf.FloorToInt(f), TableHalf * 2);
                var i1 = Mathf.Min(i0 + 1, TableHalf * 2);
                var t = f - i0;
                j = Vector2.Lerp(tableJ[i0], tableJ[i1], Mathf.Clamp01(t));
                plate = tablePlate[i0] + (Mathf.DeltaAngle(tablePlate[i0], tablePlate[i1]) * t);
                return true;
            }

            /// <summary>SolveCurrent の写し（四節リンク解析の所と、ダブルで SolvePlate が解けた所）。ang＝主軸の初めからの角度</summary>
            void SolveCurrent(float ang)
            {
                var useTable = TryTable(ang, out var tableJNow, out var tablePlateNow);
                var refJ = useTable ? tableJNow : lastJ2;
                refPlateAngle = useTable ? tablePlateNow : lastPlateAngle;

                // アーム1の位置（pntObj0：主軸に付いて回る）
                ArmCenter1 = M + R(ang, P0 - M);
                var rodLen = rodLenInPlane;
                if (linkSolverReady)
                {
                    var c = C2;
                    var pv = ArmCenter1 - c;
                    var p2 = new Vector2(Vector3.Dot(pv, linkU), Vector3.Dot(pv, linkV));
                    var d = p2.Length();
                    if (d > 1e-6f)
                    {
                        var a = (d * d + linkR * linkR - rodLen * rodLen) / (2f * d);
                        var h2 = linkR * linkR - a * a;
                        var h = h2 > 0f ? Mathf.Sqrt(h2) : 0f;
                        if (h2 < -1e-7f)
                        {
                            solveOk = false;
                        }
                        var basePnt = p2 * (a / d);
                        var perp = new Vector2(-p2.Y, p2.X) / d;
                        var j1 = basePnt + perp * h;
                        var j2 = basePnt - perp * h;
                        var J = (Vector2.Distance(j1, refJ) <= Vector2.Distance(j2, refJ)) ? j1 : j2;
                        lastJ2 = J;
                        Arm2Angle = Mathf.Atan2(J.Y, J.X) * Mathf.Rad2Deg;
                    }
                }
                // アーム2 に付いた点（pntObj2_1・pntObj3）
                Link1OnArm2 = C2 + R(Arm2Angle, J1 - C2);
                // アーム1の向き（TurnAboutMainAxis）
                Arm1Angle = TurnAboutMainAxis(initDir1, Link1OnArm2 - ArmCenter1);
                if (!isDouble)
                {
                    return;
                }
                Arm3Center = C2 + R(Arm2Angle, A30 - C2);
                // プレートの位置（pntObj4：アーム1 に付いて回る）
                PlateCenter = ArmCenter1 + R(Arm1Angle, Pp0 - P0);
                var rod3Len = initDir3.magnitude;
                // SolvePlate：角度 0 のプレートの向きは初めの向き（親は動かない）なので、r0 は初めのリンク2 の点 − 初めのプレートの回転中心
                if ((rod3Len > 0f) && SolvePlate(PlateCenter, n, J20 - Pp0, Arm3Center - PlateCenter, rod3Len, refPlateAngle, out var th, out var ok))
                {
                    if (!ok)
                    {
                        solveOk = false;
                    }
                    lastPlateAngle = th;
                    PlateAngle = th;
                }
                Link2OnPlate = PlateCenter + R(PlateAngle, J20 - Pp0);
                Arm3Angle = TurnAboutMainAxis(initDir3, Link2OnPlate - Arm3Center);
            }
        }
    }
}
