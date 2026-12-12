using Kmx.Core.Mechanisms;
using Mathf = Kmx.Core.Math3D.KMath;
using Quaternion = Kmx.Core.Math3D.Quat;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 試験が呼ぶピストンクランク機構の口。Core に PistonCrankSolver が入ったら、中身を Core の物に向け替え（またはこの型ごと消して試験から直に呼び）、
    /// 下の写しは消す。
    /// </summary>
    internal static class PistonCrank
    {
        public const float TipTolerance = PistonCrankUnityCopy.TipTolerance;
        public sealed class Geom : PistonCrankUnityCopy.Geom
        {
            public Geom(Vector3 j0, Vector3 c, Vector3 k0, Vector3 axis, Vector3 rodDir) : base(j0, c, k0, axis, rodDir) { }
        }
        public static PistonCrankUnityCopy.Trial TryAxis(Vector3 j0, Vector3 c, Vector3 k0, Vector3 n, Vector3 rodDir, float lo, float hi)
            => PistonCrankUnityCopy.TryAxis(j0, c, k0, n, rodDir, lo, hi);
    }

    /// <summary>
    /// 【仮・Core に移るまで】Unity の ExMechPistonCrankInfo（refine-URP、2026-12-12 の時点）の Geom・TryAxis と、ExMechInfo.cs の ExMechBranch の写し。
    /// 式は変えず、型だけ Core の Vec3・Quat・KMath にした。手で解ける形の答えが、今の解き方で合うことを先に確かめるため。
    /// </summary>
    internal static class PistonCrankUnityCopy
    {
        public const float StepStroke = SwingSolver.StepStroke;
        public const float TipTolerance = SwingSolver.TipTolerance;
        public const float MaxStepAngle = SwingSolver.MaxStepAngle;
        public const float DeadPointAngle = 10f;

        /// <summary>ExMechBranch の写し：前の 2 つの値から延ばした予測に近い方を選ぶ</summary>
        public struct Branch
        {
            public float last;
            public float prev;
            public int count;

            public void Reset(float start = 0f)
            {
                last = start;
                prev = start;
                count = 1;
            }

            public float Predict => count >= 2 ? (2f * last) - prev : last;

            public float Pick(float t1, float t2)
            {
                var p = Predict;
                var t = Mathf.Abs(Mathf.DeltaAngle(p, t1)) <= Mathf.Abs(Mathf.DeltaAngle(p, t2)) ? t1 : t2;
                var result = p + Mathf.DeltaAngle(p, t);
                prev = last;
                last = result;
                count = Mathf.Min(count + 1, 2);
                return result;
            }
        }

        public class Geom
        {
            public Vector3 J0, C, K0, n, dir0, dP;
            public float dAx;
            public Vector3 v0, v, nCrossV, r0;
            public float L;
            public bool Valid => (v.sqrMagnitude >= 1e-10f) && (L > 1e-6f);
            public float CrankRadius => v.magnitude;

            public Geom(Vector3 j0, Vector3 c, Vector3 k0, Vector3 axis, Vector3 rodDir)
            {
                J0 = j0;
                C = c;
                K0 = k0;
                n = axis.normalized;
                dir0 = rodDir.normalized;
                dAx = Vector3.Dot(dir0, n);
                dP = dir0 - n * dAx;
                v0 = k0 - c;
                v = Vector3.ProjectOnPlane(v0, n);
                nCrossV = Vector3.Cross(n, v);
                r0 = Vector3.ProjectOnPlane(k0 - j0, n);
                L = r0.magnitude;
            }

            public Vector3 Rod(float stroke) => J0 + dir0 * stroke;

            public float Solve(float stroke, ref Branch branch, out bool ok, out float half)
            {
                var w = Vector3.ProjectOnPlane(C - J0, n) - dP * stroke;
                var alpha = Vector3.Dot(w, v);
                var beta = Vector3.Dot(w, nCrossV);
                var k = (L * L - w.sqrMagnitude - v.sqrMagnitude) / 2f;
                var mag = Mathf.Sqrt(alpha * alpha + beta * beta);
                half = 0f;
                if (mag < 1e-9f)
                {
                    ok = false;
                    return float.NaN;
                }
                ok = Mathf.Abs(k / mag) <= 1f + 1e-5f;
                var ratio = Mathf.Clamp(k / mag, -1f, 1f);
                var phi = Mathf.Atan2(beta, alpha) * Mathf.Rad2Deg;
                var delta = Mathf.Acos(ratio) * Mathf.Rad2Deg;
                half = Mathf.Min(delta, 180f - delta);
                return branch.Pick(phi + delta, phi - delta);
            }

            public float SolveFromStart(float stroke, out bool ok)
            {
                var br = new Branch();
                br.Reset();
                var steps = Mathf.Min(Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(stroke) / StepStroke)), 5000);
                for (var s = 1; s < steps; s++)
                {
                    Solve(stroke * s / steps, ref br, out _, out _);
                }
                return Solve(stroke, ref br, out ok, out _);
            }

            public float Gap(float half) => 2f * v.magnitude * Mathf.Sin(Mathf.Abs(half) * Mathf.Deg2Rad);

            public Vector3 Pin(float th) => C + Quaternion.AngleAxis(th, n) * v0;

            public float RodAngle(float stroke, Vector3 k)
            {
                var p1 = Vector3.ProjectOnPlane(k - Rod(stroke), n);
                if ((L < 1e-6f) || (p1.sqrMagnitude < 1e-12f))
                {
                    return 0f;
                }
                return Vector3.SignedAngle(r0, p1, n);
            }

            public float TipError(float stroke, float th)
            {
                var k = Pin(th);
                var onRod = Rod(stroke) + Quaternion.AngleAxis(RodAngle(stroke, k), n) * (K0 - J0);
                return (onRod - k).magnitude;
            }
        }

        public struct Trial
        {
            public bool pass;
            public string reason;
            public float thLo;
            public float thHi;
            public float maxDev;
            public float minHalf;
            public float minGap;
            public float minGapAt;
            public bool NearDead => minHalf < DeadPointAngle;
        }

        public static Trial TryAxis(Vector3 j0, Vector3 c, Vector3 k0, Vector3 n, Vector3 rodDir, float lo, float hi)
        {
            var t = new Trial { pass = true, reason = "", minHalf = float.MaxValue, minGap = float.MaxValue };
            var g = new Geom(j0, c, k0, n, rodDir);
            if (!g.Valid)
            {
                t.pass = false;
                t.reason = "連結ピンがこの軸の上にある";
                t.maxDev = float.MaxValue;
                return t;
            }
            var stepLimit = Mathf.Max(MaxStepAngle, 3f * Mathf.Rad2Deg * StepStroke / g.CrankRadius);
            foreach (var end in new[] { hi, lo })
            {
                if (Mathf.Abs(end) < 1e-6f)
                {
                    continue;
                }
                var steps = Mathf.Min(Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(end) / StepStroke)), 5000);
                var br = new Branch();
                br.Reset();
                var prev = 0f;
                var prevHalf = 90f;
                for (var s = 1; s <= steps; s++)
                {
                    var stroke = end * s / steps;
                    var th = g.Solve(stroke, ref br, out var ok, out var half);
                    if (float.IsNaN(th) || !ok)
                    {
                        if (t.pass)
                        {
                            t.pass = false;
                            t.reason = $"ストローク {stroke * 1000f:0.#}mm で届かない";
                        }
                        t.maxDev = Mathf.Max(t.maxDev, float.IsNaN(th) ? float.MaxValue : g.TipError(stroke, th));
                        break;
                    }
                    if (half < t.minHalf)
                    {
                        t.minHalf = half;
                        t.minGap = g.Gap(half);
                        t.minGapAt = stroke;
                    }
                    var nearDead = (half < DeadPointAngle) || (prevHalf < DeadPointAngle);
                    if (!nearDead && (Mathf.Abs(th - prev) > stepLimit * Mathf.Max(1f, (Mathf.Abs(end) / steps) / StepStroke)) && t.pass)
                    {
                        t.pass = false;
                        t.reason = $"ストローク {stroke * 1000f:0.#}mm で角度が {Mathf.Abs(th - prev):0.#}° 跳ぶ";
                    }
                    prev = th;
                    prevHalf = half;
                    t.maxDev = Mathf.Max(t.maxDev, g.TipError(stroke, th));
                    if (end > 0f)
                    {
                        t.thHi = th;
                    }
                    else
                    {
                        t.thLo = th;
                    }
                }
            }
            if (t.pass && (t.maxDev > TipTolerance))
            {
                t.pass = false;
                t.reason = $"連結点が {t.maxDev * 1000f:0.#}mm 外れる";
            }
            return t;
        }
    }
}
