using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Mathf = Kmx.Core.Math3D.KMath;
using Quaternion = Kmx.Core.Math3D.Quat;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.Core.Mechanisms
{
    /// <summary>
    /// 揺動機構の解き方（エンジンに依らない所）。Unity の ExMechSwingInfo から移した。
    /// 直動軸（シリンダ/直動モータ）の伸縮で揺動アームを振る機構。直動軸の根本が固定ピボット（首振り）、先端（リンク=連結点）が固定回転軸を持つアームに連結される。
    /// 幾何解: 回る軸 n に直交する面に写して解く（Geom）。ロッドの動く向き d は指令のダミーの動作の軸（A→J ではない）。
    /// 本体側から見た連結点 U(s)＝u0＋s・d と、アーム側の連結点 wIn＋R(θ)v⊥ の長さが等しくなる θ を解き、
    /// アーム・リンクは軸 n のまわりに θ、本体・ロッドは同じ軸 n のまわりに「U(s) が J を向く角度」だけ回す（3 つとも同じ軸で回す）。
    ///
    /// 回る軸 n の決め方（ChooseAxis。原点の位置だけでは決められないデータがあるため、可動範囲で試して決める。
    /// 共通の所はピストンクランク機構と同じ AxisSearch。ここに書いたのは揺動機構の時の見方）：
    ///   考え方：回る部品には、動いても向きが変わらない軸が 1 つある（それが回る軸）。CAD の部品の座標はその軸に揃っていることがほとんど。
    ///   例（シート上側ストッパー）：本体の Y・アームの Z・リンクの Y が、ワールドで同じ向き。ユニットがどう傾いていても、この見方なら左右されない。
    ///   1. 候補：回る 3 部位（直動軸本体・揺動アーム・リンク）のモデルと、それぞれの回転中心の部品の、ローカルの X/Y/Z を全部集める。
    ///      ワールドで同じ向き（±は同じとみなす。SameAngle 以内）は 1 つにまとめる
    ///   2. 直動の向きと直交（SameAngle 以内）とみなした候補は、直動の向きの成分を取り除いて、ちょうど直交する向きに直して使う
    ///      （n ← normalize(n − (n・d)d)。直した軸ではロッドの線が必ず J を通るので、座標の丸め・わずかな傾きでずれが出ない）
    ///   3. 候補ごとに「その向きがローカルの純軸（SameAngle 以内）になっている部位」を数える（直す前の向きで。その軸で回しても、その部位の向きは変わらない）
    ///   4. 並べる順：直交する候補 → B→J（アームの回転中心→連結点）と直角（2° 以内）の物が先 → 部位の数が多い順 → アームの回転中心の軸 → アームの軸 → 3 点（A・C・J）の面の向きに近い軸 → B→J と直角に近い順。
    ///      直交しない候補は回る軸になれないので、直交の候補が 1 つも合格しなかった時のずれ比べにだけ使う
    ///   5. 並べた順に、可動範囲の全体で試しに解き（TryAxis。計算だけ）、最初に合格した軸を使う。合格の条件：
    ///     a. 範囲の全部の刻みで解ける（リンクが届く）
    ///     b. 刻みごとの角度の変化が MaxStepAngle 以下（跳ばない）
    ///     c. ロッドの先（R(本体の角度)U(s)）と J のずれが TipTolerance（1mm）以下（面の中のずれと、ロッドが軸の向きに動く分 |s・(d・n)|）
    ///      同じ順位で 2 つ以上合格したら、試しのずれ（maxDev）が小さい方。
    ///   6. 部品の軸が 1 つも合格しなければ、d × B→J（平行なら d × A→J）を試す。それも合わなければ、ずれが一番小さい軸を使い、原点・回転中心の確認を勧める警告。
    ///   回る軸は手で決めない（2026-12-12）。
    /// 点・向きはすべて同じ 1 つの座標（Unity ではワールド。左手系・m・度）。
    /// </summary>
    public sealed class SwingSolver
    {
        // ==== 部品を動かす所（2026-12-12 Unity の ExMechSwingInfo から、動きを変えずに移した。Godot もこれをつなぐ）

        /// <summary>
        /// 部品（IFrame）。frame＝ユニットと一緒に動く枠（workSpace）。body＝直動軸本体（部位 0）・arm＝揺動アーム（部位 1）・link＝リンク（部位 2）。
        /// rod＝ロッド（主軸のモデル。本体と同じ軸で回り、ロッドの向きへストローク分動く）。drive＝直動の指令
        /// </summary>
        public sealed class Parts
        {
            public IFrame frame;
            public SlotFrames body;
            public SlotFrames arm;
            public SlotFrames link;
            public IFrame rod;
            public StrokeDrive drive;
        }

        private readonly Parts p;

        /// <summary>Setup が済んだ（RenewPos で動かせる）</summary>
        public bool solverReady;

        // 幾何・初めの姿勢を、ユニットと一緒に動く枠（frame）のローカルで持つ（親のユニットの動きに付いて行くため。ワールドで持つと親の動きを打ち消す）
        private Vector3 aL;              // 本体の回転中心
        private Vector3 cL;              // アームの回転中心
        private Vector3 j0L;             // 初めの連結点
        private Vector3 nL;              // 回る軸
        private Vector3 dL;              // ロッドの動く向き
        private Vector3 rodPosL;         // ロッドの初めの位置
        private Quaternion rotBodyRel;   // 枠に対する初めの姿勢（本体・アーム・ロッド・リンク）
        private Quaternion rotArmRel;
        private Quaternion rotRodRel;
        private Quaternion rotLinkRel;

        public SwingSolver(Parts parts)
        {
            p = parts;
        }

        /// <summary>決めた幾何（ワールド。j0＝初めの連結点）を枠のローカルで覚え、部品の初めの姿勢を枠に対して覚える（モデルの無いスロットは動かさない）</summary>
        public void Setup(Geom geom, Vector3 j0)
        {
            var frame = p.frame;
            aL = frame.InverseTransformPoint(geom.A);
            cL = frame.InverseTransformPoint(geom.C);
            j0L = frame.InverseTransformPoint(j0);
            nL = frame.InverseTransformDirection(geom.n);
            dL = frame.InverseTransformDirection(geom.dir0);
            rodPosL = frame.InverseTransformPoint(p.rod.position);
            var frameRotInv = Quaternion.Inverse(frame.rotation);
            rotBodyRel = p.body.HasModel ? frameRotInv * p.body.root.rotation : Quaternion.identity;
            rotArmRel = p.arm.HasModel ? frameRotInv * p.arm.root.rotation : Quaternion.identity;
            rotLinkRel = p.link.HasModel ? frameRotInv * p.link.root.rotation : Quaternion.identity;
            rotRodRel = frameRotInv * p.rod.rotation;
            solverReady = true;
        }

        /// <summary>
        /// 部品を置く（毎フレーム）。今の枠から幾何をワールドに直し、指令のストロークでアームの角度 θ を解いて、アーム・本体・ロッド・リンクを置く。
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
            var g = new Geom(frame.TransformPoint(aL), frame.TransformPoint(cL), frame.TransformPoint(j0L),
                frame.TransformDirection(nL), frame.TransformDirection(dL));
            var A = g.A;
            var n = g.n;
            var dir0 = g.dir0;

            // ストローク（初めの位置からの直動の量・ワールド m。初めの軸の向きへの射影なので符号も決まる）
            if (p.drive?.command != null)
            {
                stroke = p.drive.Stroke(dir0);
            }
            th = g.SolveFromStart(stroke, out var thOk);
            if (float.IsNaN(th))
            {
                ok = false;
                return false;
            }
            ok = thOk;
            var rot = Quaternion.AngleAxis(th, n);
            var J = g.Joint(th);

            // アーム：回る軸のまわりに θ（初めの姿勢＝角度 0）。位置を見るだけのスロットは動かさない
            if (p.arm.HasModel)
            {
                p.arm.root.rotation = rot * (frame.rotation * rotArmRel);
            }

            // 本体・ロッド：アームと同じ軸 n のまわりに、ロッドの線が J を通る角度だけ回す（FromToRotation は使わない＝ほかの軸へ倒れない）。
            // ロッドはさらにロッドの線の向きへストローク分動く
            var q = Quaternion.AngleAxis(g.BodyAngle(stroke, J), n);
            if (p.body.HasModel)
            {
                p.body.root.rotation = q * (frame.rotation * rotBodyRel);
            }
            p.rod.rotation = q * (frame.rotation * rotRodRel);
            p.rod.position = A + q * (frame.TransformPoint(rodPosL) - A) + (q * dir0) * stroke;

            // リンク（連結部品）：連結点へ（姿勢はアームと一緒に回る。アームの先に付いて一緒に振れる部品）。位置を見るだけなら動かさない
            if (p.link.HasModel)
            {
                p.link.root.rotation = rot * (frame.rotation * rotLinkRel);
                p.link.root.position = J;
            }
            return true;
        }

        // ==== 解き方（計算だけ）

        /// <summary>
        /// 1 回に解いて進むストローク（m）。毎回、初めの姿勢（ストローク 0・θ=0）から今のストロークまでこの刻みで、前回角に近い組み方を選びながら解く。
        /// 前の計算に左右されないので、処理落ちで大きく動いても・途中でおかしくなっても次の計算で戻る
        /// </summary>
        public const float StepStroke = 0.002f;

        /// <summary>試しの合格：ロッドの先と連結点のずれ（m）。並行リンクの 1mm と同じ考え方</summary>
        public const float TipTolerance = 0.001f;

        /// <summary>試しの合格：1 刻み（StepStroke）あたりの角度の変化の上限（度）。アームが短い時は、その分だけ広げる</summary>
        public const float MaxStepAngle = 10f;

        /// <summary>可動範囲が取れない時に試す範囲（初期軸長に対する割合。±）</summary>
        public const float FallbackRangeRatio = 0.1f;

        /// <summary>同じ向き・直交・純軸とみなす角度（度）。AxisSearch と同じ</summary>
        public const float SameAngle = AxisSearch.SameAngle;

        /// <summary>ログ・候補の言葉（部位：0=本体・1=アーム・2=リンク）</summary>
        public static readonly AxisWords Words = new AxisWords
        {
            PartNames = new[] { "本体", "アーム", "リンク" },
            Radial = "B→J",
            Geo = "ロッドとアーム",
            GeoFirst = "ロッドの向き × B→J",
            GeoSecond = "ロッドの向き × A→J（B→J がロッドと平行）",
            AskCheck = "揺動アーム・リンク・直動軸本体の原点と回転中心の位置を確認してください",
        };

        /// <summary>
        /// 解く式（1 つの軸 n についての幾何）。
        /// 回る軸 n に直交する面に写して解く（本体の回転中心 A がロッドの線の上に無い時・軸の向きにずれている時も解ける。Ｌアームと同じ考え方）
        /// </summary>
        public sealed class Geom
        {
            /// <summary>A＝本体の回転中心、C＝アームの回転中心、n＝回る軸、dir0＝ロッドの動く向き（指令のダミーの動作の軸を同じ座標に直した物）</summary>
            public Vector3 A, C, n, dir0;
            /// <summary>dP＝ロッドの動く向きを面に写した物、dAx＝ロッドの動く向きの軸成分（直交なら 0）</summary>
            public Vector3 dP;
            public float dAx;
            /// <summary>u0＝本体の回転中心から連結点まで（面の中・初め）、wIn＝本体の回転中心からアームの回転中心まで（面の中）</summary>
            public Vector3 u0, wIn;
            /// <summary>v0＝アームの回転中心から連結点まで、vPerp＝その面の中の成分</summary>
            public Vector3 v0, vPerp, nCrossVPerp;
            public bool Valid => (vPerp.sqrMagnitude >= 1e-10f) && (u0.sqrMagnitude > 1e-12f);
            public float ArmRadius => vPerp.magnitude;

            public Geom(Vector3 a, Vector3 c, Vector3 j0, Vector3 axis, Vector3 rodDir)
            {
                A = a;
                C = c;
                n = axis.normalized;
                dir0 = rodDir.normalized;
                dAx = Vector3.Dot(dir0, n);
                dP = dir0 - n * dAx;
                u0 = Vector3.ProjectOnPlane(j0 - a, n);
                wIn = Vector3.ProjectOnPlane(c - a, n);
                v0 = j0 - c;
                vPerp = Vector3.ProjectOnPlane(v0, n);
                nCrossVPerp = Vector3.Cross(n, vPerp);
            }

            /// <summary>本体側から見た連結点（面の中）：U(s) ＝ u0 ＋ s・dP</summary>
            public Vector3 U(float stroke) => u0 + dP * stroke;

            /// <summary>
            /// ストロークからアーム角θ（度）を解く。前回角 last に近い組み方を選び、last を進める。
            /// 面の中で |wIn ＋ R(θ)v⊥|² ＝ |U(s)|² → αcosθ ＋ βsinθ ＝ k（α＝wIn・v⊥、β＝wIn・(n×v⊥)、k＝(|U|² − |wIn|² − |v⊥|²)/2）
            /// 届かない（伸び切り・縮み切り）時は端でクランプして ok=false
            /// </summary>
            public float Solve(float stroke, ref float last, out bool ok)
            {
                var l2 = U(stroke).sqrMagnitude;
                var alpha = Vector3.Dot(wIn, vPerp);
                var beta = Vector3.Dot(wIn, nCrossVPerp);
                var k = (l2 - wIn.sqrMagnitude - vPerp.sqrMagnitude) / 2f;
                var mag = Mathf.Sqrt(alpha * alpha + beta * beta);
                if (mag < 1e-9f)
                {
                    ok = false;
                    return float.NaN;
                }
                ok = Mathf.Abs(k / mag) <= 1f + 1e-5f;
                var ratio = Mathf.Clamp(k / mag, -1f, 1f);
                var phi = Mathf.Atan2(beta, alpha) * Mathf.Rad2Deg;
                var delta = Mathf.Acos(ratio) * Mathf.Rad2Deg;
                var th1 = phi + delta;
                var th2 = phi - delta;
                var th = (Mathf.Abs(Mathf.DeltaAngle(last, th1)) <= Mathf.Abs(Mathf.DeltaAngle(last, th2))) ? th1 : th2;
                th = last + Mathf.DeltaAngle(last, th);
                last = th;
                return th;
            }

            /// <summary>
            /// 初めの姿勢（ストローク 0・θ=0）から stroke まで StepStroke ずつ解く（毎回初めから進むので、前の計算に左右されない）
            /// </summary>
            public float SolveFromStart(float stroke, out bool ok)
            {
                var last = 0f;
                var steps = Mathf.Min(Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(stroke) / StepStroke)), 5000);
                for (var s = 1; s < steps; s++)
                {
                    Solve(stroke * s / steps, ref last, out _);
                }
                return Solve(stroke, ref last, out ok);
            }

            /// <summary>アーム角θの時の連結点：J(θ) ＝ C ＋ R(θ)(J0 − C)</summary>
            public Vector3 Joint(float th) => C + Quaternion.AngleAxis(th, n) * v0;

            /// <summary>
            /// 本体・ロッドを軸 n のまわりに回す角度（度）：U(s) から、面に写した A→J への符号付きの角度
            /// </summary>
            public float BodyAngle(float stroke, Vector3 j)
            {
                var p0 = U(stroke);
                var p1 = Vector3.ProjectOnPlane(j - A, n);
                if ((p0.sqrMagnitude < 1e-12f) || (p1.sqrMagnitude < 1e-12f))
                {
                    return 0f;
                }
                return Vector3.SignedAngle(p0, p1, n);
            }

            /// <summary>
            /// ロッドの先と J のずれ（m）：面の中のずれ |R(本体の角度)U(s) − 面に写した A→J| と、
            /// ロッドが軸の向きに動く分 |s・dAx|（直交なら 0）を合わせた物。初めからある軸の向きのずれは一定なので見ない
            /// </summary>
            public float TipError(float stroke, float th)
            {
                var j = Joint(th);
                var inPlane = (Quaternion.AngleAxis(BodyAngle(stroke, j), n) * U(stroke) - Vector3.ProjectOnPlane(j - A, n)).magnitude;
                var axial = stroke * dAx;
                return Mathf.Sqrt(inPlane * inPlane + axial * axial);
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
            public bool Pass => pass;
            public float MaxDev => maxDev;
            public string Text => TrialText(this);
        }

        /// <summary>
        /// 軸 n で、可動範囲 lo〜hi（ストローク m）を初めの姿勢から両方へ刻んで解き、合格かを見る（計算だけ）
        /// </summary>
        public static Trial TryAxis(Vector3 a, Vector3 c, Vector3 j0, Vector3 n, Vector3 rodDir, float lo, float hi)
        {
            var t = new Trial { pass = true, reason = "" };
            var g = new Geom(a, c, j0, n, rodDir);
            if (!g.Valid)
            {
                t.pass = false;
                t.reason = "連結点がこの軸の上にある";
                t.maxDev = float.MaxValue;
                return t;
            }
            // アームが短いと、同じ刻みでも角度は大きく変わる（半径 R で 2mm なら 2/R rad）。その 3 倍までは跳びとみなさない
            var stepLimit = Mathf.Max(MaxStepAngle, 3f * Mathf.Rad2Deg * StepStroke / g.ArmRadius);
            foreach (var end in new[] { hi, lo })
            {
                if (Mathf.Abs(end) < 1e-6f)
                {
                    continue;
                }
                var steps = Mathf.Min(Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(end) / StepStroke)), 5000);
                var last = 0f;
                var prev = 0f;
                for (var s = 1; s <= steps; s++)
                {
                    var stroke = end * s / steps;
                    var th = g.Solve(stroke, ref last, out var ok);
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
                    if (Mathf.Abs(th - prev) > stepLimit * Mathf.Max(1f, (Mathf.Abs(end) / steps) / StepStroke))
                    {
                        if (t.pass)
                        {
                            t.pass = false;
                            t.reason = $"ストローク {stroke * 1000f:0.#}mm で角度が {Mathf.Abs(th - prev):0.#}° 跳ぶ";
                        }
                    }
                    prev = th;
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

        /// <summary>回る軸の決め方の答え</summary>
        public sealed class AxisChoice : AxisChoice<Trial>
        {
            /// <summary>ロッドの向きと A→J の角度（度。ログ用）</summary>
            public float ajAngle;
        }

        /// <summary>
        /// 回る軸を決める（AxisSearch。半径の向きは B→J）。a＝本体の回転中心、c＝アームの回転中心、j0＝連結点、dir0＝ロッドの動く向き（単位）、
        /// lo〜hi＝可動範囲（ストローク m。0 を含む）、frames＝回る部位（0=本体・1=アーム・2=リンク）のモデル・回転中心の部品の回転。
        /// 同じ数の時は、アームの軸の次に、3 点（A・C・J）の面の向きに近い軸を先にする
        /// </summary>
        public static AxisChoice ChooseAxis(Vector3 a, Vector3 c, Vector3 j0, Vector3 dir0, float lo, float hi, IReadOnlyList<PartFrame> frames)
        {
            var nPlane = Vector3.Cross(c - a, j0 - a);
            var hasPlane = nPlane.sqrMagnitude > 1e-18f;
            if (hasPlane)
            {
                nPlane.Normalize();
            }
            var r = AxisSearch.Choose<Trial, AxisChoice>(dir0, j0 - c, j0 - a, frames, Words, n => TryAxis(a, c, j0, n, dir0, lo, hi),
                k => hasPlane ? Mathf.Abs(Vector3.Dot(k.dir, nPlane)) : 0f);
            r.ajAngle = Vector3.Angle(dir0, j0 - a);
            return r;
        }

        /// <summary>試しの結果の 1 行</summary>
        public static string TrialText(Trial t) => t.pass
            ? $"合格（{t.thLo:0.0}〜{t.thHi:0.0}°・ずれ最大 {t.maxDev * 1000f:0.00}mm）"
            : $"不合格（{t.reason}）";

        /// <summary>可動範囲の角度（「0→60.0°」。ストロークが両側にある時は「-10.0←0→20.0°」）</summary>
        public static string RangeText(Trial t, float lo, float hi) => AxisSearch.RangeText(t.thLo, t.thHi, lo, hi);
    }
}
