using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// 揺動機構：直動軸（シリンダ/直動モータ）の伸縮で揺動アームを振る機構。
/// 直動軸の根本が固定ピボット（首振り）、先端（リンク=連結点）が固定回転軸を持つアームに連結される。
/// 幾何解: 回る軸 n に直交する面に写して解く（Geom）。ロッドの動く向き d は指令のダミーの動作の軸（A→J ではない）。
/// 本体側から見た連結点 U(s)＝u0＋s・d と、アーム側の連結点 wIn＋R(θ)v⊥ の長さが等しくなる θ を解き、
/// アーム・リンクは軸 n のまわりに θ、本体・ロッドは同じ軸 n のまわりに「U(s) が J を向く角度」だけ回す（3 つとも同じ軸で回す）。
/// スロット: axisInfos[0]=直動軸本体, [1]=揺動アーム, [2]=リンク（連結部品）。主軸(mainAxis)=直動軸の可動側（ロッド）。
/// 駆動: 指令はダミー（commandModel）の localPosition（直動の mm）。
///
/// 回る軸 n の決め方（Initialize。原点の位置だけでは決められないデータがあるため、可動範囲で試して決める）：
///   考え方：回る部品には、動いても向きが変わらない軸が 1 つある（それが回る軸）。CAD の部品の座標はその軸に揃っていることがほとんど。
///   例（7603 シート上側ストッパー）：本体の Y・アームの Z・リンクの Y が、ワールドで同じ向き。ユニットがどう傾いていても、この見方なら左右されない。
///   1. 候補：回る 3 部位（直動軸本体・揺動アーム・リンク）のモデルと、それぞれの回転中心の部品の、ローカルの X/Y/Z を全部集める。
///      ワールドで同じ向き（±は同じとみなす。SameAngle 以内）は 1 つにまとめる
///   2. 直動の向きと直交（SameAngle 以内）とみなした候補は、直動の向きの成分を取り除いて、ちょうど直交する向きに直して使う
///      （n ← normalize(n − (n・d)d)。直した軸ではロッドの線が必ず J を通るので、座標の丸め・わずかな傾きでずれが出ない）
///   3. 候補ごとに「その向きがローカルの純軸（SameAngle 以内）になっている部位」を数える（直す前の向きで。その軸で回しても、その部位の向きは変わらない）
///   4. 並べる順：直交する候補 → B→J（アームの回転中心→連結点）と直角（2° 以内）の物が先 → 部位の数が多い順 → アームの回転中心の軸 → アームの軸 → 3 点（A・C・J）の面の向きに近い軸 → B→J と直角に近い順。
///      直交しない候補は回る軸になれないので、直交の候補が 1 つも合格しなかった時のずれ比べにだけ使う
///   5. 並べた順に、可動範囲の全体で試しに解き（TryAxis。計算だけで Transform は動かさない）、最初に合格した軸を使う。合格の条件：
///     a. 範囲の全部の刻みで解ける（リンクが届く）
///     b. 刻みごとの角度の変化が MaxStepAngle 以下（跳ばない）
///     c. ロッドの先（R(本体の角度)U(s)）と J のずれが TipTolerance（1mm）以下（面の中のずれと、ロッドが軸の向きに動く分 |s・(d・n)|）
///      同じ順位で 2 つ以上合格したら、試しのずれ（maxDev）が小さい方（ログに出すだけ）。
///   6. 部品の軸が 1 つも合格しなければ、d × B→J（平行なら d × A→J）を試す。それも合わなければ、ずれが一番小さい軸を使い、原点・回転中心の確認を勧める警告。
///   回る軸は手で決めない（2026-12-12）。古いデータの swingAxis は読まない（1〜3 ならログに出すだけ）。
/// </summary>
public class ExMechSwingInfo : ExMechInfo
{
    /// <summary>
    /// 解く式（1 つの軸 n についての幾何）。点・向きはワールド（または同じ 1 つの座標）。
    /// 回る軸 n に直交する面に写して解く（本体の回転中心 A がロッドの線の上に無い時・軸の向きにずれている時も解ける。Ｌアームと同じ考え方）
    /// </summary>
    public sealed class Geom
    {
        /// <summary>A＝本体の回転中心、C＝アームの回転中心、n＝回る軸、dir0＝ロッドの動く向き（指令のダミーの動作の軸をワールドに直した物）</summary>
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

    /// <summary>
    /// 1 回に解いて進むストローク（m）。毎回、初めの姿勢（ストローク 0・θ=0）から今のストロークまでこの刻みで、前回角に近い組み方を選びながら解く。
    /// 前の計算に左右されないので、処理落ちで大きく動いても・途中でおかしくなっても次の計算で戻る（2026-12-09。
    /// 以前は前回角に近い方を一度で選んでいて、大きく動くともう一方の組み方へ入れ替わって戻らなかった）
    /// </summary>
    public const float StepStroke = 0.002f;

    /// <summary>試しの合格：ロッドの先と連結点のずれ（m）。並行リンクの 1mm と同じ考え方</summary>
    public const float TipTolerance = 0.001f;

    /// <summary>試しの合格：1 刻み（StepStroke）あたりの角度の変化の上限（度）。アームが短い時は、その分だけ広げる（ArmStepLimit）</summary>
    public const float MaxStepAngle = 10f;

    /// <summary>可動範囲が取れない時に試す範囲（初期軸長に対する割合。±）</summary>
    public const float FallbackRangeRatio = 0.1f;

    /// <summary>古いデータの回る軸の設定（ExMechSetting.swingAxis）。使わない（1〜3 が入っていたらログに出すだけ）</summary>
    public int swingAxis;

    /// <summary>可動範囲を決める指令の位置（commandModel の localPosition。動作表の目標・開始、可動範囲の上下限）。ExMechScript が入れる</summary>
    public List<Vector3> rangeLocal = new();

    /// <summary>指令のダミーの動作の軸（ダミーの親のローカル。MotionInternal の moveDir＝X/Y/Z の単位ベクトル）。ExMechScript が入れる。ロッドの動く向きになる</summary>
    public Vector3 driveAxisLocal = Vector3.right;

    /// <summary>rangeLocal をどこから取ったか（ログ用）</summary>
    public string rangeSource = "";

    private bool solverReady;

    // 親ユニットの動きに追従するため、幾何はユニット追従フレーム（workSpace）ローカルで保持し、毎フレームワールドへ変換する
    private Transform frame;         // 基準フレーム（workSpace。ユニットと一緒に動く）
    private Vector3 aL;              // 本体回転中心（フレームローカル）
    private Vector3 cL;              // アーム回転中心（フレームローカル）
    private Vector3 j0L;             // 初期連結点（フレームローカル）
    private Vector3 nL;              // 回転軸（フレームローカル）
    private Vector3 dL;              // ロッドの動く向き（フレームローカル）
    private Vector3 rodPosL;         // ロッド初期位置（フレームローカル）
    private Quaternion rotBodyRel;   // フレーム基準の初期姿勢（本体/アーム/ロッド/リンク）
    private Quaternion rotArmRel;
    private Quaternion rotRodRel;
    private Quaternion rotLinkRel;

    /// <summary>各スロットにモデル本体が登録されているか（falseなら回転中心指定の位置参照のみで、モデルは動かさない）</summary>
    private bool hasBodyModel;
    private bool hasArmModel;
    private bool hasLinkModel;

    /// <summary>
    /// スロットの基準点を取得する。モデル本体があればroot（回転中心指定があればその中心）、
    /// モデル未登録なら回転中心指定部品の「原点」（位置参照のみ＝モデルは動かさない）。
    /// ※位置参照のみの場合、ロッドエンド等の非対称部品ではバウンズ中心が関節中心とずれるため原点を使う。
    /// 　原点が関節中心にあるノードを参照すること（Ctrl+クリック選択で出る軸表示の位置＝原点）。
    /// </summary>
    private static bool TryGetSlotPoint(ExMechAxisInfo axis, out Vector3 point, out bool hasModel)
    {
        if ((axis != null) && (axis.model != null))
        {
            point = axis.root.position;
            hasModel = true;
            return true;
        }
        if ((axis != null) && (axis.pivotSource != null))
        {
            point = axis.pivotSource.transform.position;
            hasModel = false;
            return true;
        }
        point = Vector3.zero;
        hasModel = false;
        return false;
    }

    /// <summary>警告ログの抑制用（1秒ごと）</summary>
    private float lastLogTime = float.MinValue;

    /// <summary>同じ向き・直交・純軸とみなす角度（度）</summary>
    public const float SameAngle = 2f;

    /// <summary>回る軸の候補 1 つ</summary>
    private sealed class AxisCand
    {
        /// <summary>ワールドの向き（単位）</summary>
        public Vector3 dir;
        /// <summary>この向きがローカルの純軸になっている部位（本体・アーム・リンク）と、その軸の名前（「本体 Y」）。部位ごとに 1 つ</summary>
        public Dictionary<string, string> parts = new();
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

    /// <summary>ロッドとアームの向きから軸を作る時、2 つの向きを平行とみなす sin</summary>
    public const float GeoParallel = 0.05f;

    /// <summary>軸 n の、B→J（単位）と直角からのずれ（度）</summary>
    private static float RadialDev(Vector3 n, Vector3 bjDir) => bjDir == Vector3.zero ? 0f : Mathf.Asin(Mathf.Clamp01(Mathf.Abs(Vector3.Dot(n.normalized, bjDir)))) * Mathf.Rad2Deg;

    /// <summary>並べる時の B→J のずれの組（2° 以内＝0 が先、ほかは 1 で同じ扱い。ピンが軸の向きにずれた形では、正しい軸でも直角から大きくずれるので、ずれの大きさでは並べない）</summary>
    private static int RadialRank(float radial) => radial <= SameAngle ? 0 : 1;

    /// <summary>並べ方で同じ順位（直交・B→J のずれの組・部位の数・アームの回転中心・アーム）</summary>
    private static bool SameRank(AxisCand a, AxisCand b) =>
        (a.ortho == b.ortho) && (RadialRank(a.radial) == RadialRank(b.radial)) && (a.parts.Count == b.parts.Count) &&
        (a.armPivot == b.armPivot) && (a.armModel == b.armModel);

    private static string CandText(AxisCand c) =>
        $"{c.Label}（{c.parts.Count} 部位・ワールド {c.use:F2}・{OrthoText(c)}・B→J と直角から {c.radial:0.0}°）";

    /// <summary>向き v が、回転 rot の座標のどの純軸に近いか（SameAngle 以内。無ければ -1）</summary>
    private static int PureAxisOf(Quaternion rot, Vector3 v)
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
    /// 軸 n で、可動範囲 lo〜hi（ストローク m）を初めの姿勢から両方へ刻んで解き、合格かを見る（計算だけ。Transform は動かさない）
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

    /// <summary>
    /// 可動範囲（ストローク m。0 を含む）。指令の位置（rangeLocal）を、Update と同じ見方（ダミーの動き→ワールド→直動の向きへの射影）でストロークにする。
    /// 取れなければ 初期軸長の ±FallbackRangeRatio
    /// </summary>
    private (float lo, float hi, string note) StrokeRange(Vector3 dir0w)
    {
        var lo = 0f;
        var hi = 0f;
        if ((commandModel != null) && (rangeLocal != null) && (rangeLocal.Count > 0))
        {
            var parent = commandModel.transform.parent;
            foreach (var p in rangeLocal)
            {
                var deltaLocal = p - initExPos;
                var world = parent != null ? parent.TransformVector(deltaLocal) : deltaLocal;
                var s = Vector3.Dot(world, dir0w);
                lo = Mathf.Min(lo, s);
                hi = Mathf.Max(hi, s);
            }
            if (hi - lo > 1e-5f)
            {
                return (lo, hi, $"{rangeSource}（ストローク {lo * 1000f:0.#}〜{hi * 1000f:0.#}mm）");
            }
        }
        var r = len0 * FallbackRangeRatio;
        return (-r, r, $"動作表・可動範囲から取れないので、軸長の ±{FallbackRangeRatio * 100f:0}%（±{r * 1000f:0.#}mm）" +
            (string.IsNullOrEmpty(rangeSource) ? "" : $"［{rangeSource}］"));
    }

    private float len0;

    /// <summary>
    /// 初期化処理
    /// </summary>
    public override void Initialize()
    {
        if (axisInfos.Count < 3)
        {
            Debug.LogWarning($"揺動機構: 直動軸本体/揺動アーム/リンクの3スロットが必要です");
            return;
        }
        if (commandModel == null)
        {
            Debug.LogWarning($"揺動機構: 指令モデル（ダミー）が未設定です（直動指令が機構に届きません）");
            return;
        }
        // 駆動値（ローカル位置）の基準。
        // 指令はダミー（commandModel）に載る。主軸モデルは下の RenewPos で機構が姿勢を
        // 書き換えるため、指令の入力には使えない（自分の出力を読み返してしまう）
        initExPos = commandModel.transform.localPosition;

        // 各スロットの基準点（モデル本体のroot、またはモデル未登録なら回転中心指定部品の中心＝位置参照のみ）。
        // 位置参照のみのスロットは、他ユニット・他機構が管理しているモデルの回転中心だけを借り、モデルは一切動かさない
        if (!TryGetSlotPoint(axisInfos[0], out var pntA, out hasBodyModel))
        {
            Debug.LogWarning($"揺動機構: 直動軸本体のモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[1], out var pntC, out hasArmModel))
        {
            Debug.LogWarning($"揺動機構: 揺動アームのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[2], out var j0, out hasLinkModel))
        {
            Debug.LogWarning($"揺動機構: リンクのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!hasBodyModel || !hasArmModel || !hasLinkModel)
        {
            Debug.Log($"揺動機構: 位置参照のみのスロット → 本体={!hasBodyModel} アーム={!hasArmModel} リンク={!hasLinkModel}（該当スロットのモデルは動かさない）");
        }
        var unitName = workSpace.transform.parent != null ? workSpace.transform.parent.name : workSpace.name;
        len0 = (j0 - pntA).magnitude;
        if (len0 < 1e-6f)
        {
            Debug.LogWarning($"揺動機構: [{unitName}] 直動軸本体の回転中心と連結点が同じ所にあり、解けません");
            return;
        }
        // 直動の向き d＝ロッドが本当に動く向き：指令のダミーの動作の軸を、ダミーの親でワールドに直した物。
        // A→J は使わない（本体の回転中心の部品の原点は、ロッドの中心線の上に無いことがある。7603 では 4.3° ずれていた）
        var cmdParent = commandModel.transform.parent;
        var dWorld = cmdParent != null ? cmdParent.TransformDirection(driveAxisLocal) : driveAxisLocal;
        if (dWorld.sqrMagnitude < 1e-12f)
        {
            Debug.LogWarning($"揺動機構: [{unitName}] 指令のダミーの動作の軸が取れません");
            return;
        }
        var dir0 = dWorld.normalized;
        var ajAngle = Vector3.Angle(dir0, j0 - pntA);
        var (lo, hi, rangeNote) = StrokeRange(dir0);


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

        // 回る 3 部位の、モデルと回転中心の部品の座標
        var partNames = new[] { "本体", "アーム", "リンク" };
        var partFrames = new List<(int part, Quaternion rot, bool isPivot)>();
        for (var p = 0; p < 3; p++)
        {
            var ax = axisInfos[p];
            if (ax.model != null)
            {
                partFrames.Add((p, ax.model.transform.rotation, false));
            }
            if (ax.pivotSource != null)
            {
                partFrames.Add((p, ax.pivotSource.transform.rotation, true));
            }
        }

        // 回る軸は手で決めない（2026-12-12 田中さん）。古いデータの swingAxis は読まない
        if ((swingAxis >= 1) && (swingAxis <= 3))
        {
            Debug.Log($"揺動機構: [{unitName}] 回る軸の設定（{"XYZ"[swingAxis - 1]}）は使わず、自動で決めます");
        }

        const string AskCheck = "揺動アーム・リンク・直動軸本体の原点と回転中心の位置を確認してください";
        var lines = new List<string>();
        var notes = new List<string>();
        var warn = new List<string>();

        // 1. 候補：各部位のローカルの X/Y/Z。ワールドで同じ向き（±）は 1 つにまとめる。
        //    まとめた候補の向きは最初に見た物なので、アームの回転中心 → アーム → 本体・リンク の順に見る（基準はアームの軸）
        var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
        var cands = new List<AxisCand>();
        foreach (var pf in partFrames.OrderBy(f => f.part == 1 ? 0 : 1).ThenBy(f => f.isPivot ? 0 : 1))
        {
            for (var i = 0; i < 3; i++)
            {
                var e = pf.rot * PureAxis(i);
                var c = cands.FirstOrDefault(k => Mathf.Abs(Vector3.Dot(k.dir, e)) >= cosSame);
                if (c == null)
                {
                    c = new AxisCand { dir = e, cos = Mathf.Abs(Vector3.Dot(e, dir0)) };
                    cands.Add(c);
                }
                if ((pf.part == 1) && pf.isPivot)
                {
                    c.armPivot = true;
                }
                if ((pf.part == 1) && !pf.isPivot)
                {
                    c.armModel = true;
                }
            }
        }
        // 2. その向きがローカルの純軸になっている部位を数える（モデルを先に見て、無ければ回転中心の部品）
        foreach (var c in cands)
        {
            foreach (var pf in partFrames.OrderBy(f => f.isPivot ? 1 : 0))
            {
                var name = partNames[pf.part];
                if (c.parts.ContainsKey(name))
                {
                    continue;
                }
                var i = PureAxisOf(pf.rot, c.dir);
                if (i >= 0)
                {
                    c.parts[name] = $"{name}{(pf.isPivot ? "の回転中心" : "")} {"XYZ"[i]}";
                }
            }
            // 表示は 本体・アーム・リンク の順
            c.parts = partNames.Where(c.parts.ContainsKey).ToDictionary(k => k, k => c.parts[k]);
        }
        // 3. 直動と直交（SameAngle 以内）とみなした候補は、直動の向きの成分を取り除いて、ちょうど直交する向きに直す。
        //    B→J と直角からのずれ（度。直した向きで）を測る
        var cosOrtho = Mathf.Sin(SameAngle * Mathf.Deg2Rad);
        foreach (var c in cands)
        {
            c.ortho = c.cos <= cosOrtho;
            c.use = c.dir;
            if (c.ortho)
            {
                var fixedDir = c.dir - dir0 * Vector3.Dot(c.dir, dir0);
                if (fixedDir.sqrMagnitude > 1e-12f)
                {
                    c.use = fixedDir.normalized;
                }
            }
            c.radial = RadialDev(c.use, bjDir);
        }
        // 4. 直交 → B→J と直角（2° 以内）の物が先 → 部位の数 → アームの回転中心の軸 → アームの軸 → 3 点の面の向きに近い順 → B→J と直角に近い順。
        //    直交しない軸は本来回る軸になれない（ストロークが短いと、ずれが 1mm に収まって合格してしまう）ので、
        //    直交の候補が 1 つも合格しなかった時のずれ比べにだけ使う
        var ordered = cands
            .OrderBy(c => c.ortho ? 0 : 1)
            .ThenBy(c => RadialRank(c.radial))
            .ThenByDescending(c => c.parts.Count)
            .ThenByDescending(c => c.armPivot)
            .ThenByDescending(c => c.armModel)
            .ThenByDescending(c => hasPlane ? Mathf.Abs(Vector3.Dot(c.dir, nPlane)) : 0f)
            .ThenBy(c => c.radial)
            .ThenBy(c => c.cos)
            .ToList();

        // 5. 並べた順に試す。最初に合格した直交の軸と同じ順位（アームの軸まで同じ）で合格した物があれば、試しのずれが小さい方
        AxisCand pick = null;
        Trial chosenTrial = default;
        AxisCand best = null;
        var bestTrial = new Trial { maxDev = float.MaxValue };
        var tied = new List<(AxisCand cand, Trial t)>();
        foreach (var c in ordered)
        {
            var t = TryAxis(pntA, pntC, j0, c.use, dir0, lo, hi);
            lines.Add($"{CandText(c)}：{TrialText(t)}" + (c.ortho ? "" : "［直交しないので、ずれ比べだけ］"));
            if (t.pass && c.ortho)
            {
                if (pick == null)
                {
                    pick = c;
                    chosenTrial = t;
                    tied.Add((c, t));
                }
                else if (SameRank(c, pick))
                {
                    tied.Add((c, t));
                }
            }
            if (t.maxDev < bestTrial.maxDev)
            {
                best = c;
                bestTrial = t;
            }
        }
        if (tied.Count > 1)
        {
            var win = tied.OrderBy(x => x.t.maxDev).First();
            notes.Add($"同じ順位で {tied.Count} つ合格したので、試しのずれが小さい方にしました（" +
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
                lines.Add($"{CandText(g)}：{TrialText(t)}");
                if (t.pass)
                {
                    pick = g;
                    chosenTrial = t;
                    notes.Add($"部品の座標の軸ではなく、ロッドとアームの向きから決めました（{geoFrom}）");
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
                Debug.LogWarning($"揺動機構: [{unitName}] 回る軸を決められません。{AskCheck}");
                return;
            }
            // 直交の候補が 1 つも合格しない：直交しない候補も入れて、ずれが一番小さい軸
            pick = best;
            chosenTrial = bestTrial;
            warn.Add($"回る軸がどれも可動範囲で合いません。ずれが一番小さい {best.Label}（{TrialText(bestTrial)}）にしました。{AskCheck}");
        }
        var chosen = pick.use;
        var chosenName = $"{pick.Label}・{OrthoText(pick)}";
        if ((pick.geoFrom == null) && (pick.parts.Count < 3))
        {
            notes.Add($"回る軸（{pick.Label}）と、ローカルの軸が揃っていない部位があります");
        }
        Debug.Log($"揺動機構: [{unitName}] 回る軸の試し（ロッドの向き {dir0:F2}・A→J と {ajAngle:0.0}°／可動範囲：{rangeNote}・刻み {StepStroke * 1000f:0.#}mm・合格はずれ {TipTolerance * 1000f:0.#}mm 以内）\n  " + string.Join("\n  ", lines));
        Debug.Log($"揺動機構: [{unitName}] 回る軸＝{chosenName}（ワールド {chosen:F2}）：可動範囲 {RangeText(chosenTrial, lo, hi)} {(chosenTrial.pass ? "合格" : "不合格")}");
        foreach (var note in notes)
        {
            Debug.Log($"揺動機構: [{unitName}] {note}");
        }
        foreach (var w in warn)
        {
            Debug.LogWarning($"揺動機構: [{unitName}] {w}");
        }

        var geom = new Geom(pntA, pntC, j0, chosen, dir0);
        if (!geom.Valid)
        {
            Debug.LogWarning($"揺動機構: [{unitName}] 連結点がアーム回転軸上にあり解けません（リンク/アーム回転中心の指定を確認してください）");
            return;
        }

        // 幾何・初期姿勢をユニット追従フレーム（workSpace）ローカルで保持する
        // （親ユニットに載っている場合、ワールド固定だと親の動きを打ち消してしまうため）
        frame = workSpace.transform;
        aL = frame.InverseTransformPoint(pntA);
        cL = frame.InverseTransformPoint(pntC);
        j0L = frame.InverseTransformPoint(j0);
        nL = frame.InverseTransformDirection(geom.n);
        dL = frame.InverseTransformDirection(geom.dir0);
        rodPosL = frame.InverseTransformPoint(mainAxis.model.transform.position);
        var frameRotInv = Quaternion.Inverse(frame.rotation);
        rotBodyRel = hasBodyModel ? frameRotInv * axisInfos[0].root.rotation : Quaternion.identity;
        rotArmRel = hasArmModel ? frameRotInv * axisInfos[1].root.rotation : Quaternion.identity;
        rotLinkRel = hasLinkModel ? frameRotInv * axisInfos[2].root.rotation : Quaternion.identity;
        rotRodRel = frameRotInv * mainAxis.model.transform.rotation;

        solverReady = true;
        Debug.Log($"揺動機構: [{unitName}] 初期化 基準＝{chosenName}（ワールド {geom.n:F3}） ロッドの向き={geom.dir0:F3} 面の中の軸長={geom.u0.magnitude * 1000f:F1}mm アーム半径={geom.ArmRadius * 1000f:F1}mm 本体中心={pntA} アーム中心={pntC}");
    }

    /// <summary>試しの結果の 1 行</summary>
    private static string TrialText(Trial t) => t.pass
        ? $"合格（{t.thLo:0.0}〜{t.thHi:0.0}°・ずれ最大 {t.maxDev * 1000f:0.00}mm）"
        : $"不合格（{t.reason}）";

    /// <summary>可動範囲の角度（「0→60.0°」。ストロークが両側にある時は「-10.0←0→20.0°」）</summary>
    private static string RangeText(Trial t, float lo, float hi)
    {
        if ((lo < -1e-6f) && (hi > 1e-6f))
        {
            return $"{t.thLo:0.0}←0→{t.thHi:0.0}°";
        }
        return $"0→{(hi > 1e-6f ? t.thHi : t.thLo):0.0}°";
    }


    /// <summary>直動との角度（「直動と 88.1° → 90° に直した」「直動と 90.0°」「直動と 10.0°（直交しない）」）</summary>
    private static string OrthoText(AxisCand c)
    {
        var angle = Mathf.Acos(Mathf.Clamp01(c.cos)) * Mathf.Rad2Deg;
        if (!c.ortho)
        {
            return $"直動と {angle:0.0}°（直交しない）";
        }
        return c.cos > 1e-4f ? $"直動と {angle:0.0}° → 90° に直した" : $"直動と {angle:0.0}°";
    }

    /// <summary>0=X・1=Y・2=Z の純軸</summary>
    private static Vector3 PureAxis(int i) => i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward);

    /// <summary>
    /// 位置更新処理
    /// </summary>
    public override void RenewPos()
    {
        solveOk = true;
        if (!solverReady)
        {
            if (Time.unscaledTime - lastLogTime > 1f)
            {
                lastLogTime = Time.unscaledTime;
                Debug.LogWarning($"揺動機構: ソルバ未準備のため停止中（初期化ログ/警告を確認してください）");
            }
            return;
        }
        // 現在のフレーム姿勢からワールドの基準点・軸を再構成する（親ユニットの動きに追従）
        var g = new Geom(frame.TransformPoint(aL), frame.TransformPoint(cL), frame.TransformPoint(j0L), frame.TransformDirection(nL), frame.TransformDirection(dL));
        var A = g.A;
        var n = g.n;

        // ストローク（初期位置からの直動量・ワールドm。初期軸方向への射影なので符号も自動で決まる）
        // 指令は MotionInternal / MotionExternal がダミー（commandModel）の localPosition に書く。
        // ダミーは機構が一切書き換えないので、読み返しても指令値そのものが得られる
        var stroke = 0f;
        if (commandModel != null)
        {
            var parent = commandModel.transform.parent;
            var deltaLocal = commandModel.transform.localPosition - initExPos;
            var world = parent != null ? parent.TransformVector(deltaLocal) : deltaLocal;
            stroke = Vector3.Dot(world, g.dir0);
        }
        var th = g.SolveFromStart(stroke, out var thOk);
        if (float.IsNaN(th))
        {
            solveOk = false;
            return;
        }
        solveOk = thOk;
        var rot = Quaternion.AngleAxis(th, n);
        var J = g.Joint(th);

        // アーム：回転軸まわりの回転（初期姿勢=角度0）※位置参照のみのスロットは動かさない
        if (hasArmModel)
        {
            axisInfos[1].root.rotation = rot * (frame.rotation * rotArmRel);
        }

        // 本体・ロッド：アームと同じ軸 n のまわりに、ロッドの線が J を通る角度だけ回す（FromToRotation は使わない＝ほかの軸へ倒れない）。
        // ロッドはさらにロッドの線の向きへストローク分並進
        var q = Quaternion.AngleAxis(g.BodyAngle(stroke, J), n);
        if (hasBodyModel)
        {
            axisInfos[0].root.rotation = q * (frame.rotation * rotBodyRel);
        }
        mainAxis.model.transform.rotation = q * (frame.rotation * rotRodRel);
        mainAxis.model.transform.position = A + q * (frame.TransformPoint(rodPosL) - A) + (q * g.dir0) * stroke;

        // リンク（連結部品）：連結点に配置（姿勢はアームと共回り。アーム先端に付いて一緒に振れる部品）
        // ※位置参照のみ（モデル未登録・回転中心指定だけ）の場合は動かさない
        if (hasLinkModel)
        {
            axisInfos[2].root.rotation = rot * (frame.rotation * rotLinkRel);
            axisInfos[2].root.position = J;
        }

        // 表示用
        nowPos = new Vector3(stroke * 1000f, 0, 0);
        nowAngle = new Vector3(0, 0, th);
    }
}
