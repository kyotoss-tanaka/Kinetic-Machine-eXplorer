using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// ピストンクランク機構（type 5。2026-12-12）：固定のシリンダのロッド（主軸・直動）の先からコンロッドを通して、クランクを回す機構。
/// 原動がスライダ（ロッド）なので、スライダークランク機構（原動がクランク）とは別の種別にした。例：7603 下流ジョーゴ（反基準側）・基準側上流ジョーゴ。
/// スロット: axisInfos[0]＝コンロッド（原点か回転中心＝ロッド側のピン J）、[1]＝クランク（原点か回転中心＝クランクの軸 C）、
///           [2]＝連結ピン（原点か回転中心＝コンロッドとクランクの連結点 K。位置を見るだけの指定も可）。
/// 主軸(mainAxis)＝ロッド。ふつうの直動で MotionInternal が動かす。機構はロッドを書き換えないので、指令はロッドそのもの（commandModel）から読む。
/// 解き方（揺動 ExMechSwingInfo と同じ考え方。回る軸 n に直交する面に写して解く。P は面に写すこと）：
///   J(s) ＝ J0 ＋ s・d（d＝ロッドの動く向き：指令の動作の軸をワールドに直した物）
///   K(θ) ＝ C ＋ R(θ, n)(K0 − C)
///   |P(K(θ) − J(s))| ＝ |P(K0 − J0)| → αcosθ ＋ βsinθ ＝ k（w＝P(C − J(s))、v＝P(K0 − C)、α＝w・v、β＝w・(n×v)、k＝(L² − |w|² − |v|²)/2）
///   2 つの解のうち、前の 2 刻みから延ばした予測に近い方（ExMechBranch。死点を回る向きを保って越える）
///   死点（2 つの解が重なる所）の近くでは、ロッドが少し動くだけでクランクが大きく回るので、可動範囲の試しで跳びとみなさない（DeadPointAngle）。
///   クランク：C のまわりに n で θ。連結ピン：クランクと一緒に回り K(θ) へ。
///   コンロッド：J(s) へ動き、J のまわりに n で、P(K0 − J0) から P(K(θ) − J(s)) への角度だけ回す。
/// 回る軸 n は自動だけで決める（手で決める設定は使わない）。候補（部品のローカルの軸）を、ロッドの向き d と直交 → C→K と直角（2° 以内）の物が先 → 部位の数 → クランクの回転中心 → クランク → C→K と直角に近い順 に並べて可動範囲で試す。
/// 合格が無ければ d × C→K（平行なら d × C→J）を試す。
/// exModeChange は使わない（AxisMotionBase で OFF にして警告する）。
/// </summary>
public class ExMechPistonCrankInfo : ExMechInfo
{
    /// <summary>ログの頭</summary>
    private const string Kind = "ピストンクランク機構";

    /// <summary>1 回に解いて進むストローク（m）。揺動と同じ</summary>
    public const float StepStroke = ExMechSwingInfo.StepStroke;

    /// <summary>試しの合格：連結点のずれ（m）</summary>
    public const float TipTolerance = ExMechSwingInfo.TipTolerance;

    /// <summary>試しの合格：1 刻みあたりの角度の変化の上限（度）。クランクが短い時はその分広げる</summary>
    public const float MaxStepAngle = ExMechSwingInfo.MaxStepAngle;

    /// <summary>同じ向き・直交・純軸とみなす角度（度）</summary>
    public const float SameAngle = ExMechSwingInfo.SameAngle;

    /// <summary>可動範囲が取れない時に試す範囲（J0 から C までの長さに対する割合。±）</summary>
    public const float FallbackRangeRatio = 0.1f;

    /// <summary>
    /// 死点の近くとみなす、2 つの解の間の角度の半分（度）。死点ではロッドが少し動くだけでクランクが大きく回る（√ の形）ので、
    /// この内では 1 刻みの角度の跳びを見ない（2 つの解が近いので、枝を取り違えても大きくは跳ばない）
    /// </summary>
    public const float DeadPointAngle = 10f;

    /// <summary>古いデータの回る軸の設定（ExMechSetting.swingAxis）。使わない（1〜3 が入っていたらログに出すだけ）</summary>
    public int swingAxis;

    /// <summary>可動範囲を決める指令の位置（commandModel の localPosition）。ExMechScript が入れる</summary>
    public List<Vector3> rangeLocal = new();

    /// <summary>指令の動作の軸（commandModel の親のローカル）。ロッドの動く向きになる</summary>
    public Vector3 driveAxisLocal = Vector3.right;

    /// <summary>rangeLocal をどこから取ったか（ログ用）</summary>
    public string rangeSource = "";

    /// <summary>
    /// 解く式（1 つの軸 n についての幾何）。点・向きはワールド（または同じ 1 つの座標）
    /// </summary>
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
        public float Solve(float stroke, ref ExMechBranch branch, out bool ok, out float half)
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
            var br = new ExMechBranch();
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
    public struct Trial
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
            var br = new ExMechBranch();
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

    private bool solverReady;
    private Transform frame;
    private Vector3 j0L, cL, k0L, nL, dL;
    private Quaternion rotRodRel, rotCrankRel, rotPinRel;
    private bool hasRodModel, hasCrankModel, hasPinModel;
    private float lenJC;
    private float lastLogTime = float.MinValue;

    /// <summary>スロットの基準点（モデルがあれば root、無ければ回転中心の部品の原点＝位置を見るだけ）。揺動と同じ</summary>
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

    private static Vector3 PureAxis(int i) => i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward);

    /// <summary>回る軸の候補 1 つ</summary>
    private sealed class AxisCand
    {
        public Vector3 dir;
        public Dictionary<string, string> parts = new();
        public bool crankPivot;
        public bool crankModel;
        public float cos;
        public bool ortho;
        public Vector3 use;
        /// <summary>C→K と直角からのずれ（度）</summary>
        public float radial;
        /// <summary>ロッドとクランクの向きから作った軸の時の、作り方（部品の軸なら null）</summary>
        public string geoFrom;
        public string Label => geoFrom != null ? $"ロッドとクランクの向きから決めた軸（{geoFrom}）" : (parts.Count > 0 ? string.Join("・", parts.Values) : "（部品の軸ではない）");
    }

    /// <summary>ロッドとクランクの向きから軸を作る時、2 つの向きを平行とみなす sin</summary>
    public const float GeoParallel = 0.05f;

    /// <summary>軸 n の、C→K（単位）と直角からのずれ（度）</summary>
    private static float RadialDev(Vector3 n, Vector3 ckDir) => ckDir == Vector3.zero ? 0f : Mathf.Asin(Mathf.Clamp01(Mathf.Abs(Vector3.Dot(n.normalized, ckDir)))) * Mathf.Rad2Deg;

    /// <summary>並べる時の C→K のずれの組（2° 以内＝0 が先、ほかは 1 で同じ扱い。ピンが軸の向きにずれた形では、正しい軸でも直角から大きくずれるので、ずれの大きさでは並べない）</summary>
    private static int RadialRank(float radial) => radial <= SameAngle ? 0 : 1;

    /// <summary>並べ方で同じ順位（直交・C→K のずれの組・部位の数・クランクの回転中心・クランク）</summary>
    private static bool SameRank(AxisCand a, AxisCand b) =>
        (a.ortho == b.ortho) && (RadialRank(a.radial) == RadialRank(b.radial)) && (a.parts.Count == b.parts.Count) &&
        (a.crankPivot == b.crankPivot) && (a.crankModel == b.crankModel);

    private static string CandText(AxisCand c) =>
        $"{c.Label}（{c.parts.Count} 部位・ワールド {c.use:F2}・{OrthoText(c)}・C→K と直角から {c.radial:0.0}°）";

    private static string TrialText(Trial t)
    {
        var dead = t.NearDead ? $"・死点の近くまで行く（{t.minGap * 1000f:0.00}mm・ストローク {t.minGapAt * 1000f:0.#}mm）" : "";
        return t.pass
            ? $"合格（{t.thLo:0.0}〜{t.thHi:0.0}°・ずれ最大 {t.maxDev * 1000f:0.00}mm{dead}）"
            : $"不合格（{t.reason}{dead}）";
    }

    private static string RangeText(Trial t, float lo, float hi)
    {
        if ((lo < -1e-6f) && (hi > 1e-6f))
        {
            return $"{t.thLo:0.0}←0→{t.thHi:0.0}°";
        }
        return $"0→{(hi > 1e-6f ? t.thHi : t.thLo):0.0}°";
    }

    private static string OrthoText(AxisCand c)
    {
        var angle = Mathf.Acos(Mathf.Clamp01(c.cos)) * Mathf.Rad2Deg;
        if (!c.ortho)
        {
            return $"直動と {angle:0.0}°（直交しない）";
        }
        return c.cos > 1e-4f ? $"直動と {angle:0.0}° → 90° に直した" : $"直動と {angle:0.0}°";
    }

    /// <summary>可動範囲（ストローク m。0 を含む）。揺動の StrokeRange と同じ見方。取れなければ |C − J0| の ±FallbackRangeRatio</summary>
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
        var r = lenJC * FallbackRangeRatio;
        return (-r, r, $"動作表・可動範囲から取れないので、J から C までの長さの ±{FallbackRangeRatio * 100f:0}%（±{r * 1000f:0.#}mm）" +
            (string.IsNullOrEmpty(rangeSource) ? "" : $"［{rangeSource}］"));
    }

    /// <summary>
    /// 初期化処理
    /// </summary>
    public override void Initialize()
    {
        if (axisInfos.Count < 3)
        {
            report.Fail($"{Kind}: [{DiagUnitName}] コンロッド/クランク/連結ピンの 3 スロットが必要です");
            return;
        }
        if (commandModel == null)
        {
            report.Fail($"{Kind}: [{DiagUnitName}] 指令のモデル（ロッド）が未設定です");
            return;
        }
        initExPos = commandModel.transform.localPosition;
        var unitName = DiagUnitName;
        if (!TryGetSlotPoint(axisInfos[0], out var j0, out hasRodModel) || !hasRodModel)
        {
            report.Fail($"{Kind}: [{unitName}] コンロッドのモデルが必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[1], out var c, out hasCrankModel) || !hasCrankModel)
        {
            report.Fail($"{Kind}: [{unitName}] クランクのモデルが必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[2], out var k0, out hasPinModel))
        {
            report.Fail($"{Kind}: [{unitName}] 連結ピンのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!hasPinModel)
        {
            report.Detail($"連結ピンは位置を見るだけ（モデルは動かさない）");
        }
        lenJC = (c - j0).magnitude;
        var cmdParent = commandModel.transform.parent;
        var dWorld = cmdParent != null ? cmdParent.TransformDirection(driveAxisLocal) : driveAxisLocal;
        if (dWorld.sqrMagnitude < 1e-12f)
        {
            report.Fail($"{Kind}: [{unitName}] ロッドの動作の軸が取れません");
            return;
        }
        var dir0 = dWorld.normalized;
        var (lo, hi, rangeNote) = StrokeRange(dir0);

        // クランクの半径の向き（C→K）。平面の機構なので、回る軸はロッドの向き d とも、これとも直角になる
        var ck = k0 - c;
        var ckLen = ck.magnitude;
        var ckDir = ckLen > 1e-9f ? ck / ckLen : Vector3.zero;

        var partNames = new[] { "コンロッド", "クランク", "連結ピン" };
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
            report.Note($"回る軸の設定（{"XYZ"[swingAxis - 1]}）は使わず、自動で決めます", false);
        }

        const string AskCheck = "クランクの回転中心・連結ピン・コンロッドの原点の位置を確認してください";
        var lines = new List<string>();
        var notes = new List<string>();
        var warn = new List<string>();
        var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
        var sinSame = Mathf.Sin(SameAngle * Mathf.Deg2Rad);

        // 1. 候補：各部位のローカルの X/Y/Z（ワールドで 2° 以内は 1 つ。クランクの回転中心 → クランク → ほか の順に見る）
        var cands = new List<AxisCand>();
        foreach (var pf in partFrames.OrderBy(f => f.part == 1 ? 0 : 1).ThenBy(f => f.isPivot ? 0 : 1))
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
                if (pf.part == 1)
                {
                    if (pf.isPivot)
                    {
                        cand.crankPivot = true;
                    }
                    else
                    {
                        cand.crankModel = true;
                    }
                }
            }
        }
        // 2. 純軸の部位を数える（直す前の向きで。モデルを先に見る）
        foreach (var cand in cands)
        {
            foreach (var pf in partFrames.OrderBy(f => f.isPivot ? 1 : 0))
            {
                var name = partNames[pf.part];
                if (cand.parts.ContainsKey(name))
                {
                    continue;
                }
                var i = Enumerable.Range(0, 3).Where(x => Mathf.Abs(Vector3.Dot(pf.rot * PureAxis(x), cand.dir)) >= cosSame).DefaultIfEmpty(-1).First();
                if (i >= 0)
                {
                    cand.parts[name] = $"{name}{(pf.isPivot ? "の回転中心" : "")} {"XYZ"[i]}";
                }
            }
            cand.parts = partNames.Where(cand.parts.ContainsKey).ToDictionary(k => k, k => cand.parts[k]);
        }
        // 3. 直動と直交（2° 以内）とみなした候補は、直動の向きの成分を取り除いて直す。
        //    C→K との直角からのずれ（度。直した向きで）を測る
        foreach (var cand in cands)
        {
            cand.ortho = cand.cos <= sinSame;
            cand.use = cand.dir;
            if (cand.ortho)
            {
                var fixedDir = cand.dir - dir0 * Vector3.Dot(cand.dir, dir0);
                if (fixedDir.sqrMagnitude > 1e-12f)
                {
                    cand.use = fixedDir.normalized;
                }
            }
            cand.radial = RadialDev(cand.use, ckDir);
        }
        // 4. 直交 → C→K と直角（2° 以内）の物が先 → 部位の数 → クランクの回転中心の軸 → クランクの軸 → C→K と直角に近い順 → 直動との cos
        var ordered = cands
            .OrderBy(x => x.ortho ? 0 : 1)
            .ThenBy(x => RadialRank(x.radial))
            .ThenByDescending(x => x.parts.Count)
            .ThenByDescending(x => x.crankPivot)
            .ThenByDescending(x => x.crankModel)
            .ThenBy(x => x.radial)
            .ThenBy(x => x.cos)
            .ToList();
        // 5. 並べた順に試す。最初に合格した直交の軸と同じ順位（4 の部位の数まで同じ）で合格した物があれば、試しのずれが小さい方
        AxisCand pick = null;
        var pickTrial = default(Trial);
        AxisCand best = null;
        var bestTrial = new Trial { maxDev = float.MaxValue };
        var tied = new List<(AxisCand cand, Trial t)>();
        foreach (var cand in ordered)
        {
            var t = TryAxis(j0, c, k0, cand.use, dir0, lo, hi);
            lines.Add($"{CandText(cand)}：{TrialText(t)}" + (cand.ortho ? "" : "［直交しないので、ずれ比べだけ］"));
            if (t.pass && cand.ortho)
            {
                if (pick == null)
                {
                    pick = cand;
                    pickTrial = t;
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
            notes.Add($"同じ順位で {tied.Count} つ合格したので、試しのずれが小さい方にしました（" +
                string.Join("・", tied.Select(x => $"{x.cand.Label} {x.t.maxDev * 1000f:0.000}mm")) + "）");
            pick = win.cand;
            pickTrial = win.t;
        }
        // 6. どの部品の軸も合格しない時は、ロッドとクランクの向きから作った軸（d × C→K。平行なら d × C→J）を試す
        if (pick == null)
        {
            var geo = Vector3.Cross(dir0, ck);
            var geoFrom = "ロッドの向き × C→K";
            if (geo.magnitude < GeoParallel * ckLen)
            {
                var cj = j0 - c;
                geo = Vector3.Cross(dir0, cj);
                geoFrom = "ロッドの向き × C→J（C→K がロッドと平行）";
                if (geo.magnitude < GeoParallel * cj.magnitude)
                {
                    geo = Vector3.zero;
                }
            }
            if (geo.sqrMagnitude > 1e-18f)
            {
                var g = new AxisCand { dir = geo.normalized, cos = 0f, ortho = true, use = geo.normalized, geoFrom = geoFrom };
                g.radial = RadialDev(g.use, ckDir);
                var t = TryAxis(j0, c, k0, g.use, dir0, lo, hi);
                lines.Add($"{CandText(g)}：{TrialText(t)}");
                if (t.pass)
                {
                    pick = g;
                    pickTrial = t;
                    notes.Add($"部品の座標の軸ではなく、ロッドとクランクの向きから決めました（{geoFrom}）");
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
                report.Fail($"{Kind}: [{unitName}] 回る軸を決められません。{AskCheck}");
                Record(null, null, default);
                return;
            }
            pick = best;
            pickTrial = bestTrial;
            warn.Add($"回る軸がどれも可動範囲で合いません。ずれが一番小さい {best.Label}（{TrialText(bestTrial)}）にしました。{AskCheck}");
        }
        var chosen = pick.use;
        var chosenName = $"{pick.Label}・{OrthoText(pick)}";
        var chosenTrial = pickTrial;
        if ((pick.geoFrom == null) && (pick.parts.Count < 3))
        {
            notes.Add($"回る軸（{pick.Label}）と、ローカルの軸が揃っていない部位があります");
        }
        report.Detail($"回る軸の試し（ロッドの向き {dir0:F2}／可動範囲：{rangeNote}・刻み {StepStroke * 1000f:0.#}mm・合格はずれ {TipTolerance * 1000f:0.#}mm 以内）\n  " + string.Join("\n  ", lines));
        foreach (var note in notes)
        {
            report.Note(note);
        }
        foreach (var w in warn)
        {
            report.Warn(w);
        }

        var geom = new Geom(j0, c, k0, chosen, dir0);
        if (!geom.Valid)
        {
            report.Fail($"{Kind}: [{unitName}] 連結ピンがクランクの回転軸の上にあり解けません（クランク・連結ピンの回転中心の指定を確認してください）");
            Record(null, null, default);
            return;
        }

        // 幾何・初期姿勢をユニットと一緒に動く枠（workSpace）のローカルで持つ（揺動と同じ）
        frame = workSpace.transform;
        j0L = frame.InverseTransformPoint(j0);
        cL = frame.InverseTransformPoint(c);
        k0L = frame.InverseTransformPoint(k0);
        nL = frame.InverseTransformDirection(geom.n);
        dL = frame.InverseTransformDirection(geom.dir0);
        var frameRotInv = Quaternion.Inverse(frame.rotation);
        rotRodRel = frameRotInv * axisInfos[0].root.rotation;
        rotCrankRel = frameRotInv * axisInfos[1].root.rotation;
        rotPinRel = hasPinModel ? frameRotInv * axisInfos[2].root.rotation : Quaternion.identity;
        solverReady = true;
        report.Detail($"初期化 回る軸＝{chosenName}（ワールド {geom.n:F3}） ロッドの向き={geom.dir0:F3} コンロッドの面の中の長さ={geom.L * 1000f:F1}mm クランク半径={geom.CrankRadius * 1000f:F1}mm J={j0} C={c} K={k0}");
        // J（ロッド側のピンの中心）の確かめ：コンロッドの面の中の長さ（J→K）が短すぎる時は、J がピンの中心でない
        // （コンロッドの回転中心が無く、モデルの原点を使っている時など。7603 下流ジョーゴで 6mm になっていた）
        if ((geom.L < MinRodLength) || (geom.L < geom.CrankRadius * MinRodToCrank))
        {
            var rodPivot = axisInfos[0].pivotSource;
            report.Warn($"コンロッドの面の中の長さが {geom.L * 1000f:0.0}mm（クランク半径 {geom.CrankRadius * 1000f:0.0}mm）で、J がロッド側のピンの中心になっていません" +
                $"（今の J＝{(rodPivot != null ? $"回転中心 {rodPivot.name} の原点" : "コンロッドのモデルの原点")}）。コンロッドのロッド側のピン（回転中心）を選んでください");
        }
        report.Finish($"{Kind} {unitName}",
            $"回る軸 {ExMechLog.WorldAxis(geom.n)}（{pick.Label}）、{RangeText(chosenTrial, lo, hi)}、コンロッド {geom.L * 1000f:0.0}mm・クランク半径 {geom.CrankRadius * 1000f:0.0}mm",
            chosenTrial.pass);
        Record(geom, pick, chosenTrial);

        // 試験の数字を書き出す（Editor で書き出す所を選んだ時だけ。ログを出した後に呼ぶ）
        void Record(Geom g, AxisCand p, Trial t)
        {
            if (string.IsNullOrEmpty(SwingTestRecord.Dir))
            {
                return;
            }
            var ans = new PistonTestRecord.Answer { logLine = report.LastLine, logFull = report.LastFull };
            if (g == null)
            {
                ans.fail = report.LastLine;
            }
            else
            {
                ans.axis = g.n;
                ans.label = p.Label;
                ans.pass = t.pass;
                ans.thLo = t.thLo;
                ans.thHi = t.thHi;
                ans.maxDev = t.maxDev;
                ans.radial = p.radial;
                ans.minHalf = t.minHalf;
                ans.minGap = t.minGap;
                ans.minGapAt = t.minGapAt;
                ans.rodLength = g.L;
                ans.crankRadius = g.CrankRadius;
                for (var i = 0; i <= PistonTestRecord.Samples; i++)
                {
                    var s = lo + (hi - lo) * i / PistonTestRecord.Samples;
                    var th = g.SolveFromStart(s, out var ok);
                    var k = g.Pin(th);
                    ans.samples.Add(new PistonTestRecord.Sample { stroke = s, ok = ok, th = th, rod = g.RodAngle(s, k), pin = k, rodPos = g.Rod(s) });
                }
            }
            PistonTestRecord.Write(unitName, j0, c, k0, dir0, lo, hi, partFrames, ans);
        }
    }

    /// <summary>コンロッドの面の中の長さ（J→K）の下限（m）。これより短い時は J がピンの中心でないとみなして警告</summary>
    public const float MinRodLength = 0.001f;

    /// <summary>コンロッドの面の中の長さの下限（クランク半径に対する割合）</summary>
    public const float MinRodToCrank = 1f / 3f;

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
                Debug.LogWarning($"{Kind}: ソルバ未準備のため停止中（初期化ログ/警告を確認してください）");
            }
            return;
        }
        var g = new Geom(frame.TransformPoint(j0L), frame.TransformPoint(cL), frame.TransformPoint(k0L), frame.TransformDirection(nL), frame.TransformDirection(dL));
        // ストローク（揺動と同じ取り方：指令のモデルの動き → ワールド → ロッドの向きへの射影）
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
        var rot = Quaternion.AngleAxis(th, g.n);
        var k = g.Pin(th);

        // クランク：C のまわりに θ（root は C にある）
        axisInfos[1].root.rotation = rot * (frame.rotation * rotCrankRel);
        // 連結ピン：クランクと一緒に回り K(θ) へ（位置を見るだけの指定なら動かさない）
        if (hasPinModel)
        {
            axisInfos[2].root.rotation = rot * (frame.rotation * rotPinRel);
            axisInfos[2].root.position = k;
        }
        // コンロッド：J(s) へ動き、J のまわりに n で回す
        var rodRot = Quaternion.AngleAxis(g.RodAngle(stroke, k), g.n);
        axisInfos[0].root.rotation = rodRot * (frame.rotation * rotRodRel);
        axisInfos[0].root.position = g.Rod(stroke);

        nowPos = new Vector3(stroke * 1000f, 0, 0);
        nowAngle = new Vector3(0, 0, th);
    }
}
