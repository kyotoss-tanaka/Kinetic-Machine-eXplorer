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
    /// 回る軸 n の決め方（ChooseAxis。原点の位置だけでは決められないデータがあるため、可動範囲で試して決める）：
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
    public static class SwingSolver
    {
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

        /// <summary>同じ向き・直交・純軸とみなす角度（度）</summary>
        public const float SameAngle = 2f;

        /// <summary>ロッドとアームの向きから軸を作る時、2 つの向きを平行とみなす sin</summary>
        public const float GeoParallel = 0.05f;

        /// <summary>部位の名前（0=本体・1=アーム・2=リンク）</summary>
        public static readonly string[] PartNames = { "本体", "アーム", "リンク" };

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
        public struct Trial
        {
            public bool pass;
            public string reason;
            public float thLo;
            public float thHi;
            public float maxDev;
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

        /// <summary>回る部位の座標 1 つ（part：0=本体・1=アーム・2=リンク。isPivot：回転中心の部品か＝false ならモデル）</summary>
        public struct PartFrame
        {
            public int part;
            public Quaternion rot;
            public bool isPivot;

            public PartFrame(int part, Quaternion rot, bool isPivot)
            {
                this.part = part;
                this.rot = rot;
                this.isPivot = isPivot;
            }
        }

        /// <summary>回る軸の候補 1 つ</summary>
        public sealed class AxisCand
        {
            /// <summary>同じ座標の向き（単位）</summary>
            public Vector3 dir;
            /// <summary>この向きがローカルの純軸になっている部位（本体・アーム・リンク）と、その軸の名前（「本体 Y」）。部位ごとに 1 つ</summary>
            public Dictionary<string, string> parts = new Dictionary<string, string>();
            /// <summary>アームの回転中心のローカルの軸か・アームのローカルの軸か（同じ数の時の順）</summary>
            public bool armPivot;
            public bool armModel;
            /// <summary>直動の向きとの |cos|</summary>
            public float cos;
            /// <summary>直動と直交とみなしたか（SameAngle 以内）</summary>
            public bool ortho;
            /// <summary>試し・回すのに使う向き（直交とみなした時は、直動の向きの成分を取り除いた向き。ほかは dir のまま）</summary>
            public Vector3 use;
            /// <summary>B→J（アームの回転中心→連結点）と直角からのずれ（度）</summary>
            public float radial;
            /// <summary>ロッドとアームの向きから作った軸の時の、作り方（部品の軸なら null）</summary>
            public string geoFrom;
            public string Label => geoFrom != null ? $"ロッドとアームの向きから決めた軸（{geoFrom}）" : (parts.Count > 0 ? string.Join("・", parts.Values) : "（部品の軸ではない）");
        }

        /// <summary>回る軸の決め方の答え</summary>
        public sealed class AxisChoice
        {
            /// <summary>決められなかった時の理由（決められた時は null）</summary>
            public string fail;
            /// <summary>選んだ候補・その試し</summary>
            public AxisCand pick;
            public Trial trial;
            /// <summary>回る軸（単位）</summary>
            public Vector3 axis;
            /// <summary>ロッドの向きと A→J の角度（度。ログ用）</summary>
            public float ajAngle;
            /// <summary>候補ごとの試しの行・知らせ・警告（ログ用。並べた順）</summary>
            public List<string> lines = new List<string>();
            public List<string> notes = new List<string>();
            public List<string> warns = new List<string>();
            public string ChosenName => $"{pick.Label}・{OrthoText(pick)}";
        }

        /// <summary>原点・回転中心の確認を勧める言葉</summary>
        public const string AskCheck = "揺動アーム・リンク・直動軸本体の原点と回転中心の位置を確認してください";

        /// <summary>
        /// 回る軸を決める（上の 1〜6）。a＝本体の回転中心、c＝アームの回転中心、j0＝連結点、dir0＝ロッドの動く向き（単位）、
        /// lo〜hi＝可動範囲（ストローク m。0 を含む）、frames＝回る部位のモデル・回転中心の部品の回転
        /// </summary>
        public static AxisChoice ChooseAxis(Vector3 a, Vector3 c, Vector3 j0, Vector3 dir0, float lo, float hi, IReadOnlyList<PartFrame> frames)
        {
            var r = new AxisChoice();
            var pntA = a;
            var pntC = c;
            r.ajAngle = Vector3.Angle(dir0, j0 - pntA);

            // 3 点の面の向き（同じ数の時の順に使う）
            var nPlane = Vector3.Cross(pntC - pntA, j0 - pntA);
            var hasPlane = nPlane.sqrMagnitude > 1e-18f;
            if (hasPlane)
            {
                nPlane.Normalize();
            }
            // アームの半径の向き（アームの回転中心 B → 連結点 J）。平面の機構なので、回る軸はロッドの向き d とも、これとも直角になる
            var bj = j0 - pntC;
            var bjLen = bj.magnitude;
            var bjDir = bjLen > 1e-9f ? bj / bjLen : Vector3.zero;

            // 1. 候補：各部位のローカルの X/Y/Z。同じ向き（±）は 1 つにまとめる。
            //    まとめた候補の向きは最初に見た物なので、アームの回転中心 → アーム → 本体・リンク の順に見る（基準はアームの軸）
            var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
            var cands = new List<AxisCand>();
            foreach (var pf in frames.OrderBy(f => f.part == 1 ? 0 : 1).ThenBy(f => f.isPivot ? 0 : 1))
            {
                for (var i = 0; i < 3; i++)
                {
                    var e = pf.rot * PureAxis(i);
                    var cand = cands.FirstOrDefault(k => Mathf.Abs(Vector3.Dot(k.dir, e)) >= cosSame);
                    if (cand == null)
                    {
                        cand = new AxisCand { dir = e, cos = Mathf.Abs(Vector3.Dot(e, dir0)) };
                        cands.Add(cand);
                    }
                    if ((pf.part == 1) && pf.isPivot)
                    {
                        cand.armPivot = true;
                    }
                    if ((pf.part == 1) && !pf.isPivot)
                    {
                        cand.armModel = true;
                    }
                }
            }
            // 2. その向きがローカルの純軸になっている部位を数える（モデルを先に見て、無ければ回転中心の部品）
            foreach (var cand in cands)
            {
                foreach (var pf in frames.OrderBy(f => f.isPivot ? 1 : 0))
                {
                    var name = PartNames[pf.part];
                    if (cand.parts.ContainsKey(name))
                    {
                        continue;
                    }
                    var i = PureAxisOf(pf.rot, cand.dir);
                    if (i >= 0)
                    {
                        cand.parts[name] = $"{name}{(pf.isPivot ? "の回転中心" : "")} {"XYZ"[i]}";
                    }
                }
                // 表示は 本体・アーム・リンク の順
                var cp = cand.parts;
                cand.parts = PartNames.Where(cp.ContainsKey).ToDictionary(k => k, k => cp[k]);
            }
            // 3. 直動と直交（SameAngle 以内）とみなした候補は、直動の向きの成分を取り除いて、ちょうど直交する向きに直す。
            //    B→J と直角からのずれ（度。直した向きで）を測る
            var cosOrtho = Mathf.Sin(SameAngle * Mathf.Deg2Rad);
            foreach (var cand in cands)
            {
                cand.ortho = cand.cos <= cosOrtho;
                cand.use = cand.dir;
                if (cand.ortho)
                {
                    var fixedDir = cand.dir - dir0 * Vector3.Dot(cand.dir, dir0);
                    if (fixedDir.sqrMagnitude > 1e-12f)
                    {
                        cand.use = fixedDir.normalized;
                    }
                }
                cand.radial = RadialDev(cand.use, bjDir);
            }
            // 4. 直交 → B→J と直角（2° 以内）の物が先 → 部位の数 → アームの回転中心の軸 → アームの軸 → 3 点の面の向きに近い順 → B→J と直角に近い順。
            //    直交しない軸は本来回る軸になれない（ストロークが短いと、ずれが 1mm に収まって合格してしまう）ので、
            //    直交の候補が 1 つも合格しなかった時のずれ比べにだけ使う
            var ordered = cands
                .OrderBy(k => k.ortho ? 0 : 1)
                .ThenBy(k => RadialRank(k.radial))
                .ThenByDescending(k => k.parts.Count)
                .ThenByDescending(k => k.armPivot)
                .ThenByDescending(k => k.armModel)
                .ThenByDescending(k => hasPlane ? Mathf.Abs(Vector3.Dot(k.dir, nPlane)) : 0f)
                .ThenBy(k => k.radial)
                .ThenBy(k => k.cos)
                .ToList();

            // 5. 並べた順に試す。最初に合格した直交の軸と同じ順位（アームの軸まで同じ）で合格した物があれば、試しのずれが小さい方
            AxisCand pick = null;
            Trial chosenTrial = default;
            AxisCand best = null;
            var bestTrial = new Trial { maxDev = float.MaxValue };
            var tied = new List<(AxisCand cand, Trial t)>();
            foreach (var cand in ordered)
            {
                var t = TryAxis(pntA, pntC, j0, cand.use, dir0, lo, hi);
                r.lines.Add($"{CandText(cand)}：{TrialText(t)}" + (cand.ortho ? "" : "［直交しないので、ずれ比べだけ］"));
                if (t.pass && cand.ortho)
                {
                    if (pick == null)
                    {
                        pick = cand;
                        chosenTrial = t;
                        tied.Add((cand, t));
                    }
                    else if (SameRank(cand, pick))
                    {
                        tied.Add((cand, t));
                    }
                }
                if (t.maxDev < bestTrial.maxDev)
                {
                    best = cand;
                    bestTrial = t;
                }
            }
            if (tied.Count > 1)
            {
                var win = tied.OrderBy(x => x.t.maxDev).First();
                r.notes.Add($"同じ順位で {tied.Count} つ合格したので、試しのずれが小さい方にしました（" +
                    string.Join("・", tied.Select(x => $"{x.cand.Label} {x.t.maxDev * 1000f:0.000}mm")) + "）");
                pick = win.cand;
                chosenTrial = win.t;
            }
            // 6. どの部品の軸も合格しない時は、ロッドとアームの向きから作った軸（d × B→J。平行なら d × A→J）を試す
            if (pick == null)
            {
                var geo = Vector3.Cross(dir0, bj);
                var geoFrom = "ロッドの向き × B→J";
                if (geo.magnitude < GeoParallel * bjLen)
                {
                    var aj = j0 - pntA;
                    geo = Vector3.Cross(dir0, aj);
                    geoFrom = "ロッドの向き × A→J（B→J がロッドと平行）";
                    if (geo.magnitude < GeoParallel * aj.magnitude)
                    {
                        geo = Vector3.zero;
                    }
                }
                if (geo.sqrMagnitude > 1e-18f)
                {
                    var g = new AxisCand { dir = geo.normalized, cos = 0f, ortho = true, use = geo.normalized, geoFrom = geoFrom };
                    g.radial = RadialDev(g.use, bjDir);
                    var t = TryAxis(pntA, pntC, j0, g.use, dir0, lo, hi);
                    r.lines.Add($"{CandText(g)}：{TrialText(t)}");
                    if (t.pass)
                    {
                        pick = g;
                        chosenTrial = t;
                        r.notes.Add($"部品の座標の軸ではなく、ロッドとアームの向きから決めました（{geoFrom}）");
                    }
                    else if (t.maxDev < bestTrial.maxDev)
                    {
                        best = g;
                        bestTrial = t;
                    }
                }
            }
            if (pick == null)
            {
                if (best == null)
                {
                    r.fail = $"回る軸を決められません。{AskCheck}";
                    return r;
                }
                // 直交の候補が 1 つも合格しない：直交しない候補も入れて、ずれが一番小さい軸
                pick = best;
                chosenTrial = bestTrial;
                r.warns.Add($"回る軸がどれも可動範囲で合いません。ずれが一番小さい {best.Label}（{TrialText(bestTrial)}）にしました。{AskCheck}");
            }
            if ((pick.geoFrom == null) && (pick.parts.Count < 3))
            {
                r.notes.Add($"回る軸（{pick.Label}）と、ローカルの軸が揃っていない部位があります");
            }
            r.pick = pick;
            r.trial = chosenTrial;
            r.axis = pick.use;
            return r;
        }

        /// <summary>軸 n の、B→J（単位）と直角からのずれ（度）</summary>
        public static float RadialDev(Vector3 n, Vector3 bjDir) => bjDir == Vector3.zero ? 0f : Mathf.Asin(Mathf.Clamp01(Mathf.Abs(Vector3.Dot(n.normalized, bjDir)))) * Mathf.Rad2Deg;

        /// <summary>並べる時の B→J のずれの組（2° 以内＝0 が先、ほかは 1 で同じ扱い。ピンが軸の向きにずれた形では、正しい軸でも直角から大きくずれるので、ずれの大きさでは並べない）</summary>
        public static int RadialRank(float radial) => radial <= SameAngle ? 0 : 1;

        /// <summary>並べ方で同じ順位（直交・B→J のずれの組・部位の数・アームの回転中心・アーム）</summary>
        public static bool SameRank(AxisCand a, AxisCand b) =>
            (a.ortho == b.ortho) && (RadialRank(a.radial) == RadialRank(b.radial)) && (a.parts.Count == b.parts.Count) &&
            (a.armPivot == b.armPivot) && (a.armModel == b.armModel);

        public static string CandText(AxisCand c) =>
            $"{c.Label}（{c.parts.Count} 部位・ワールド {c.use.ToString("F2")}・{OrthoText(c)}・B→J と直角から {c.radial:0.0}°）";

        /// <summary>向き v が、回転 rot の座標のどの純軸に近いか（SameAngle 以内。無ければ -1）</summary>
        public static int PureAxisOf(Quaternion rot, Vector3 v)
        {
            var cosTol = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
            for (var i = 0; i < 3; i++)
            {
                if (Mathf.Abs(Vector3.Dot(rot * PureAxis(i), v)) >= cosTol)
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>試しの結果の 1 行</summary>
        public static string TrialText(Trial t) => t.pass
            ? $"合格（{t.thLo:0.0}〜{t.thHi:0.0}°・ずれ最大 {t.maxDev * 1000f:0.00}mm）"
            : $"不合格（{t.reason}）";

        /// <summary>可動範囲の角度（「0→60.0°」。ストロークが両側にある時は「-10.0←0→20.0°」）</summary>
        public static string RangeText(Trial t, float lo, float hi)
        {
            if ((lo < -1e-6f) && (hi > 1e-6f))
            {
                return $"{t.thLo:0.0}←0→{t.thHi:0.0}°";
            }
            return $"0→{(hi > 1e-6f ? t.thHi : t.thLo):0.0}°";
        }

        /// <summary>直動との角度（「直動と 88.1° → 90° に直した」「直動と 90.0°」「直動と 10.0°（直交しない）」）</summary>
        public static string OrthoText(AxisCand c)
        {
            var angle = Mathf.Acos(Mathf.Clamp01(c.cos)) * Mathf.Rad2Deg;
            if (!c.ortho)
            {
                return $"直動と {angle:0.0}°（直交しない）";
            }
            return c.cos > 1e-4f ? $"直動と {angle:0.0}° → 90° に直した" : $"直動と {angle:0.0}°";
        }

        /// <summary>0=X・1=Y・2=Z の純軸</summary>
        public static Vector3 PureAxis(int i) => i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward);

        /// <summary>軸の名前（座標の X/Y/Z に 2° 以内なら「ワールド Z」、ほかは「ワールド (0.12, 0.34, 0.93)」。±は同じ）</summary>
        public static string WorldAxis(Vector3 v)
        {
            var n = v.normalized;
            var cos = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
            if (Mathf.Abs(n.x) >= cos)
            {
                return "ワールド X";
            }
            if (Mathf.Abs(n.y) >= cos)
            {
                return "ワールド Y";
            }
            if (Mathf.Abs(n.z) >= cos)
            {
                return "ワールド Z";
            }
            return $"ワールド {n.ToString("F2")}";
        }
    }
}
