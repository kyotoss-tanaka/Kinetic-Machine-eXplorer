using System.Collections.Generic;
using Kmx.Core.Math3D;
using Mathf = Kmx.Core.Math3D.KMath;
using Quaternion = Kmx.Core.Math3D.Quat;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.Core.Mechanisms
{
    /// <summary>
    /// ピストンクランク機構の解き方（エンジンに依らない所。2026-12-12 Unity の ExMechPistonCrankInfo から移した）。
    /// 固定のシリンダのロッド（主軸・直動）の先からコンロッドを通して、クランクを回す機構。
    /// 部位：0＝コンロッド（ロッド側のピン J）、1＝クランク（クランクの軸 C）、2＝連結ピン（コンロッドとクランクの連結点 K）。
    /// 解き方（揺動機構と同じ考え方。回る軸 n に直交する面に写して解く。P は面に写すこと）：
    ///   J(s) ＝ J0 ＋ s・d（d＝ロッドの動く向き）
    ///   K(θ) ＝ C ＋ R(θ, n)(K0 − C)
    ///   |P(K(θ) − J(s))| ＝ |P(K0 − J0)| → αcosθ ＋ βsinθ ＝ k（w＝P(C − J(s))、v＝P(K0 − C)、α＝w・v、β＝w・(n×v)、k＝(L² − |w|² − |v|²)/2）
    ///   2 つの解のうち、前の 2 刻みから延ばした予測に近い方（AngleBranch。死点を回る向きを保って越える）
    ///   死点（2 つの解が重なる所）の近くでは、ロッドが少し動くだけでクランクが大きく回るので、可動範囲の試しで跳びとみなさない（DeadPointAngle）。
    ///   クランク：C のまわりに n で θ。連結ピン：クランクと一緒に回り K(θ) へ。
    ///   コンロッド：J(s) へ動き、J のまわりに n で、P(K0 − J0) から P(K(θ) − J(s)) への角度だけ回す。
    /// 回る軸 n の決め方は AxisSearch（揺動機構と同じ。半径の向きは C→K）。合格が無ければ d × C→K（平行なら d × C→J）。
    /// 点・向きはすべて同じ 1 つの座標（Unity ではワールド。左手系・m・度）。
    /// </summary>
    public sealed class PistonCrankSolver
    {
        // ==== 部品を動かす所（2026-12-12 Unity の ExMechPistonCrankInfo から、動きを変えずに移した。Godot もこれをつなぐ）

        /// <summary>
        /// 部品（IFrame）。frame＝ユニットと一緒に動く枠（workSpace）。rod＝コンロッド（部位 0）・crank＝クランク（部位 1）・pin＝連結ピン（部位 2）。
        /// drive＝直動の指令
        /// </summary>
        public sealed class Parts
        {
            public IFrame frame;
            public SlotFrames rod;
            public SlotFrames crank;
            public SlotFrames pin;
            public StrokeDrive drive;
        }

        private readonly Parts p;

        /// <summary>Setup が済んだ（RenewPos で動かせる）</summary>
        public bool solverReady;

        // 幾何・初めの姿勢を、ユニットと一緒に動く枠（frame）のローカルで持つ（親のユニットの動きに付いて行くため）
        private Vector3 j0L, cL, k0L, nL, dL;
        private Quaternion rotRodRel, rotCrankRel, rotPinRel;

        public PistonCrankSolver(Parts parts)
        {
            p = parts;
        }

        /// <summary>J から C までの長さ（可動範囲が取れない時の範囲の元）</summary>
        public static float LenJC(Vector3 j0, Vector3 c) => (c - j0).magnitude;

        /// <summary>
        /// 決めた幾何（ワールド）を枠のローカルで覚え、部品の初めの姿勢を枠に対して覚える。
        /// コンロッド・クランクはモデルが要る（呼ぶ側が確かめる）。連結ピンはモデルがあれば動かす
        /// </summary>
        public void Setup(Geom geom)
        {
            var frame = p.frame;
            j0L = frame.InverseTransformPoint(geom.J0);
            cL = frame.InverseTransformPoint(geom.C);
            k0L = frame.InverseTransformPoint(geom.K0);
            nL = frame.InverseTransformDirection(geom.n);
            dL = frame.InverseTransformDirection(geom.dir0);
            var frameRotInv = Quaternion.Inverse(frame.rotation);
            rotRodRel = frameRotInv * p.rod.root.rotation;
            rotCrankRel = frameRotInv * p.crank.root.rotation;
            rotPinRel = p.pin.HasModel ? frameRotInv * p.pin.root.rotation : Quaternion.identity;
            solverReady = true;
        }

        /// <summary>
        /// 部品を置く（毎フレーム）。今の枠から幾何をワールドに直し、指令のストロークでクランク角 θ を解いて、クランク・連結ピン・コンロッドを置く。
        /// 戻り値：解けた（false なら部品は動かさない）。ok＝解けた範囲の中（呼ぶ側の solveOk）。Setup の前は false・ok＝true
        /// </summary>
        public bool Renew(out float stroke, out float th, out bool ok)
        {
            stroke = 0f;
            th = 0f;
            ok = true;
            if (!solverReady)
            {
                return false;
            }
            var frame = p.frame;
            var g = new Geom(frame.TransformPoint(j0L), frame.TransformPoint(cL), frame.TransformPoint(k0L),
                frame.TransformDirection(nL), frame.TransformDirection(dL));
            var n = g.n;
            // ストローク（揺動と同じ取り方：指令のモデルの動き → ワールド → ロッドの向きへの射影）
            if (p.drive?.command != null)
            {
                stroke = p.drive.Stroke(g.dir0);
            }
            th = g.SolveFromStart(stroke, out var thOk);
            if (float.IsNaN(th))
            {
                ok = false;
                return false;
            }
            ok = thOk;
            var rot = Quaternion.AngleAxis(th, n);
            var k = g.Pin(th);

            // クランク：C のまわりに θ（root は C にある）
            p.crank.root.rotation = rot * (frame.rotation * rotCrankRel);
            // 連結ピン：クランクと一緒に回り K(θ) へ（位置を見るだけの指定なら動かさない）
            if (p.pin.HasModel)
            {
                p.pin.root.rotation = rot * (frame.rotation * rotPinRel);
                p.pin.root.position = k;
            }
            // コンロッド：J(s) へ動き、J のまわりに n で回す
            var rodRot = Quaternion.AngleAxis(g.RodAngle(stroke, k), n);
            p.rod.root.rotation = rodRot * (frame.rotation * rotRodRel);
            p.rod.root.position = g.Rod(stroke);
            return true;
        }

        // ==== 解き方（計算だけ）

        /// <summary>1 回に解いて進むストローク（m）。揺動と同じ</summary>
        public const float StepStroke = SwingSolver.StepStroke;

        /// <summary>試しの合格：連結点のずれ（m）</summary>
        public const float TipTolerance = SwingSolver.TipTolerance;

        /// <summary>試しの合格：1 刻みあたりの角度の変化の上限（度）。クランクが短い時はその分広げる</summary>
        public const float MaxStepAngle = SwingSolver.MaxStepAngle;

        /// <summary>可動範囲が取れない時に試す範囲（J0 から C までの長さに対する割合。±）</summary>
        public const float FallbackRangeRatio = 0.1f;

        /// <summary>
        /// 死点の近くとみなす、2 つの解の間の角度の半分（度）。死点ではロッドが少し動くだけでクランクが大きく回る（√ の形）ので、
        /// この内では 1 刻みの角度の跳びを見ない（2 つの解が近いので、枝を取り違えても大きくは跳ばない）
        /// </summary>
        public const float DeadPointAngle = 10f;

        /// <summary>コンロッドの面の中の長さ（J→K）の下限（m）。これより短い時は J がピンの中心でないとみなして警告</summary>
        public const float MinRodLength = 0.001f;

        /// <summary>コンロッドの面の中の長さの下限（クランク半径に対する割合）</summary>
        public const float MinRodToCrank = 1f / 3f;

        /// <summary>ログ・候補の言葉</summary>
        public static readonly AxisWords Words = new AxisWords
        {
            PartNames = new[] { "コンロッド", "クランク", "連結ピン" },
            Radial = "C→K",
            Geo = "ロッドとクランク",
            GeoFirst = "ロッドの向き × C→K",
            GeoSecond = "ロッドの向き × C→J（C→K がロッドと平行）",
            AskCheck = "クランクの回転中心・連結ピン・コンロッドの原点の位置を確認してください",
        };

        /// <summary>解く式（1 つの軸 n についての幾何）</summary>
        public sealed class Geom
        {
            public Vector3 J0, C, K0, n, dir0, dP;
            public float dAx;
            /// <summary>v0＝K0 − C、v＝P(v0)、r0＝P(K0 − J0)（コンロッドの面の中の向き）、L＝|r0|</summary>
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

            /// <summary>
            /// ストロークでクランク角θ（度）を解く（branch の予測に近い方を選んで覚える）。届かない時は端でクランプして ok=false。
            /// half＝2 つの解の間の角度の半分（度。0〜90。0 に近いほど死点）
            /// </summary>
            public float Solve(float stroke, ref AngleBranch branch, out bool ok, out float half)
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
                // 2 つの解（phi ± delta）が重なるのは delta が 0° か 180° の時
                half = Mathf.Min(delta, 180f - delta);
                return branch.Pick(phi + delta, phi - delta);
            }

            /// <summary>初めの姿勢（ストローク 0・θ=0）から stroke まで StepStroke ずつ解く（毎回初めから進むので、前の計算に左右されない）</summary>
            public float SolveFromStart(float stroke, out bool ok)
            {
                var br = new AngleBranch();
                br.Reset();
                var steps = Mathf.Min(Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(stroke) / StepStroke)), 5000);
                for (var s = 1; s < steps; s++)
                {
                    Solve(stroke * s / steps, ref br, out _, out _);
                }
                return Solve(stroke, ref br, out ok, out _);
            }

            /// <summary>2 つの解の連結点の間の長さ（m）</summary>
            public float Gap(float half) => 2f * v.magnitude * Mathf.Sin(Mathf.Abs(half) * Mathf.Deg2Rad);

            /// <summary>クランク角θの時の連結点：K(θ) ＝ C ＋ R(θ)(K0 − C)</summary>
            public Vector3 Pin(float th) => C + Quaternion.AngleAxis(th, n) * v0;

            /// <summary>コンロッドを J のまわりに n で回す角度：P(K0 − J0) から P(K(θ) − J(s)) へ</summary>
            public float RodAngle(float stroke, Vector3 k)
            {
                var p1 = Vector3.ProjectOnPlane(k - Rod(stroke), n);
                if ((L < 1e-6f) || (p1.sqrMagnitude < 1e-12f))
                {
                    return 0f;
                }
                return Vector3.SignedAngle(r0, p1, n);
            }

            /// <summary>連結点のずれ（m）：コンロッドに付いた連結点（J(s)＋R(角度)(K0 − J0)）と K(θ) の差（立体。ロッドが軸の向きに動く分も入る）</summary>
            public float TipError(float stroke, float th)
            {
                var k = Pin(th);
                var onRod = Rod(stroke) + Quaternion.AngleAxis(RodAngle(stroke, k), n) * (K0 - J0);
                return (onRod - k).magnitude;
            }
        }

        /// <summary>試しの結果（1 軸）</summary>
        public struct Trial : IAxisTrial
        {
            public bool pass;
            public string reason;
            public float thLo;
            public float thHi;
            public float maxDev;
            /// <summary>2 つの解の間の角度の半分の最小（度）と、その時の 2 つの解の連結点の間の長さ（m）・ストローク（m）</summary>
            public float minHalf;
            public float minGap;
            public float minGapAt;
            public bool NearDead => minHalf < DeadPointAngle;
            public bool Pass => pass;
            public float MaxDev => maxDev;
            public string Text => TrialText(this);
        }

        /// <summary>回る軸の決め方の答え</summary>
        public sealed class AxisChoice : AxisChoice<Trial>
        {
        }

        /// <summary>軸 n で可動範囲 lo〜hi（ストローク m）を初めの姿勢から両方へ刻んで解き、合格かを見る（計算だけ）</summary>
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
                var br = new AngleBranch();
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
                    // 跳び：2 つの解が離れている所（死点の近くでない所）で、1 刻みに角度が大きく変わる＝枝を取り違えた・軸が違う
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

        /// <summary>
        /// 回る軸を決める（AxisSearch）。j0＝ロッド側のピン、c＝クランクの軸、k0＝連結点、dir0＝ロッドの動く向き（単位）、
        /// lo〜hi＝可動範囲（ストローク m。0 を含む）、frames＝コンロッド・クランク・連結ピンのモデルと回転中心の部品の回転
        /// </summary>
        public static AxisChoice ChooseAxis(Vector3 j0, Vector3 c, Vector3 k0, Vector3 dir0, float lo, float hi, IReadOnlyList<PartFrame> frames) =>
            AxisSearch.Choose<Trial, AxisChoice>(dir0, k0 - c, j0 - c, frames, Words, n => TryAxis(j0, c, k0, n, dir0, lo, hi));

        /// <summary>コンロッドが短すぎる（J がロッド側のピンの中心でない）か</summary>
        public static bool RodTooShort(Geom g) => (g.L < MinRodLength) || (g.L < g.CrankRadius * MinRodToCrank);

        /// <summary>試しの結果の 1 行（死点の近くまで行く時は、その長さとストロークも）</summary>
        public static string TrialText(Trial t)
        {
            var dead = t.NearDead ? $"・死点の近くまで行く（{t.minGap * 1000f:0.00}mm・ストローク {t.minGapAt * 1000f:0.#}mm）" : "";
            return t.pass
                ? $"合格（{t.thLo:0.0}〜{t.thHi:0.0}°・ずれ最大 {t.maxDev * 1000f:0.00}mm{dead}）"
                : $"不合格（{t.reason}{dead}）";
        }

        /// <summary>可動範囲の角度（「0→60.0°」「-10.0←0→20.0°」）</summary>
        public static string RangeText(Trial t, float lo, float hi) => AxisSearch.RangeText(t.thLo, t.thHi, lo, hi);
    }
}
