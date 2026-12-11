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
/// 回る軸 n の決め方は揺動と同じ（候補を可動範囲で試す。並べる順の「アーム」はクランク）。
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

    /// <summary>回る軸の設定（ExMechSetting.swingAxis。0＝自動・1/2/3＝クランクの回転中心（無ければクランク）のローカルの X/Y/Z）</summary>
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
        public string Label => parts.Count > 0 ? string.Join("・", parts.Values) : "（部品の軸ではない）";
    }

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
            Debug.LogWarning($"{Kind}: コンロッド/クランク/連結ピンの 3 スロットが必要です");
            return;
        }
        if (commandModel == null)
        {
            Debug.LogWarning($"{Kind}: 指令のモデル（ロッド）が未設定です");
            return;
        }
        initExPos = commandModel.transform.localPosition;
        var unitName = DiagUnitName;
        if (!TryGetSlotPoint(axisInfos[0], out var j0, out hasRodModel) || !hasRodModel)
        {
            Debug.LogWarning($"{Kind}: [{unitName}] コンロッドのモデルが必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[1], out var c, out hasCrankModel) || !hasCrankModel)
        {
            Debug.LogWarning($"{Kind}: [{unitName}] クランクのモデルが必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[2], out var k0, out hasPinModel))
        {
            Debug.LogWarning($"{Kind}: [{unitName}] 連結ピンのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!hasPinModel)
        {
            Debug.Log($"{Kind}: [{unitName}] 連結ピンは位置を見るだけ（モデルは動かさない）");
        }
        lenJC = (c - j0).magnitude;
        var cmdParent = commandModel.transform.parent;
        var dWorld = cmdParent != null ? cmdParent.TransformDirection(driveAxisLocal) : driveAxisLocal;
        if (dWorld.sqrMagnitude < 1e-12f)
        {
            Debug.LogWarning($"{Kind}: [{unitName}] ロッドの動作の軸が取れません");
            return;
        }
        var dir0 = dWorld.normalized;
        var (lo, hi, rangeNote) = StrokeRange(dir0);

        // 3 点（J・C・K）の面の向き
        var nPlane = Vector3.Cross(c - j0, k0 - j0);
        var hasPlane = nPlane.sqrMagnitude > 1e-18f;
        if (hasPlane)
        {
            nPlane.Normalize();
        }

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
        var crank = axisInfos[1];

        const string AskSetting = "KMXTool の拡張機構（ピストンクランク機構）で回転の向きを設定してください";
        var lines = new List<string>();
        var chosen = Vector3.zero;
        string chosenName;
        Trial chosenTrial;
        var warn = new List<string>();
        var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);

        if ((swingAxis >= 1) && (swingAxis <= 3))
        {
            // 手で決めた軸：クランクの回転中心（無ければクランク）のローカルの X/Y/Z
            var usePivot = crank.pivotSource != null;
            var rot = usePivot ? crank.pivotSource.transform.rotation : crank.model.transform.rotation;
            var e = rot * PureAxis(swingAxis - 1);
            var t = TryAxis(j0, c, k0, e, dir0, lo, hi);
            chosen = e;
            chosenName = $"設定：クランク{(usePivot ? "の回転中心" : "")} {"XYZ"[swingAxis - 1]}";
            chosenTrial = t;
            lines.Add($"{chosenName}（ワールド {e:F2}）：{TrialText(t)}");
            if (!t.pass)
            {
                warn.Add($"設定の回転の向きが可動範囲で合いません（{t.reason}）。設定のまま使います。違う時は{AskSetting}");
            }
        }
        else
        {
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
            // 3. 純軸の部位を数える（直す前の向きで。モデルを先に見る）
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
            // 2. 直動と直交（2° 以内）とみなした候補は、直動の向きの成分を取り除いて直す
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
            }
            // 4. 直交 → 部位の数 → クランクの回転中心の軸 → クランクの軸 → 3 点の面の向き
            var ordered = cands
                .OrderBy(x => x.ortho ? 0 : 1)
                .ThenByDescending(x => x.parts.Count)
                .ThenByDescending(x => x.crankPivot)
                .ThenByDescending(x => x.crankModel)
                .ThenByDescending(x => hasPlane ? Mathf.Abs(Vector3.Dot(x.dir, nPlane)) : 0f)
                .ThenBy(x => x.cos)
                .ToList();
            // 5. 並べた順に試し、最初に合格した直交の軸を使う
            AxisCand pick = null;
            AxisCand best = null;
            chosenTrial = default;
            var bestTrial = new Trial { maxDev = float.MaxValue };
            foreach (var cand in ordered)
            {
                var t = TryAxis(j0, c, k0, cand.use, dir0, lo, hi);
                lines.Add($"{cand.Label}（{cand.parts.Count} 部位・ワールド {cand.use:F2}・{OrthoText(cand)}）：{TrialText(t)}" +
                    (cand.ortho ? "" : "［直交しないので、ずれ比べだけ］"));
                if (t.pass && cand.ortho && (pick == null))
                {
                    pick = cand;
                    chosenTrial = t;
                }
                else if (t.pass && cand.ortho && (pick != null) && (cand.parts.Count == pick.parts.Count))
                {
                    warn.Add($"{pick.Label} と同じ順位の {cand.Label} も合格しました。違う時は{AskSetting}");
                }
                if (t.maxDev < bestTrial.maxDev)
                {
                    best = cand;
                    bestTrial = t;
                }
            }
            if (pick == null)
            {
                if (best == null)
                {
                    Debug.LogWarning($"{Kind}: [{unitName}] 回る軸を決められません。{AskSetting}");
                    return;
                }
                pick = best;
                chosenTrial = bestTrial;
                warn.Add($"直動と直交する軸がどれも可動範囲で合いません。ずれが一番小さい {best.Label}（{TrialText(bestTrial)}）にしました。{AskSetting}");
            }
            chosen = pick.use;
            chosenName = $"{pick.Label}・{OrthoText(pick)}";
            if (pick.parts.Count < 3)
            {
                warn.Add($"回る軸（{pick.Label}）が、回る部品のローカルの軸と合いません（部品の座標が回る軸に揃っていない部位があります）");
            }
        }
        Debug.Log($"{Kind}: [{unitName}] 回る軸の試し（ロッドの向き {dir0:F2}／可動範囲：{rangeNote}・刻み {StepStroke * 1000f:0.#}mm・合格はずれ {TipTolerance * 1000f:0.#}mm 以内）\n  " + string.Join("\n  ", lines));
        Debug.Log($"{Kind}: [{unitName}] 回る軸＝{chosenName}（ワールド {chosen:F2}）：可動範囲 {RangeText(chosenTrial, lo, hi)} {(chosenTrial.pass ? "合格" : "不合格")}" +
            (chosenTrial.NearDead ? $"・死点の近くまで行く（{chosenTrial.minGap * 1000f:0.00}mm・ストローク {chosenTrial.minGapAt * 1000f:0.#}mm）" : ""));
        foreach (var w in warn)
        {
            Debug.LogWarning($"{Kind}: [{unitName}] {w}");
        }

        var geom = new Geom(j0, c, k0, chosen, dir0);
        if (!geom.Valid)
        {
            Debug.LogWarning($"{Kind}: [{unitName}] 連結ピンがクランクの回転軸の上にあり解けません（クランク・連結ピンの回転中心の指定を確認してください）");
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
        Debug.Log($"{Kind}: [{unitName}] 初期化 回る軸＝{chosenName}（ワールド {geom.n:F3}） ロッドの向き={geom.dir0:F3} コンロッドの面の中の長さ={geom.L * 1000f:F1}mm クランク半径={geom.CrankRadius * 1000f:F1}mm J={j0} C={c} K={k0}");
    }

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
