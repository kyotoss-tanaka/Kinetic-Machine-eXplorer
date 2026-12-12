using System.Collections.Generic;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// ピストンクランク機構（type 5。2026-12-12）：固定のシリンダのロッド（主軸・直動）の先からコンロッドを通して、クランクを回す機構。
/// 原動がスライダ（ロッド）なので、スライダークランク機構（原動がクランク）とは別の種別にした。例：7603 下流ジョーゴ（反基準側）・基準側上流ジョーゴ。
/// スロット: axisInfos[0]＝コンロッド（原点か回転中心＝ロッド側のピン J）、[1]＝クランク（原点か回転中心＝クランクの軸 C）、
///           [2]＝連結ピン（原点か回転中心＝コンロッドとクランクの連結点 K。位置を見るだけの指定も可）。
/// 主軸(mainAxis)＝ロッド。ふつうの直動で MotionInternal が動かす。機構はロッドを書き換えないので、指令はロッドそのもの（commandModel）から読む。
/// 解き方・回る軸の決め方は Core の PistonCrankSolver（エンジンに依らない。揺動機構と共通の所は AxisSearch）。
/// ここは Transform から点を読み、PistonCrankSolver に渡し、答えで Transform を動かす。
/// exModeChange は使わない（AxisMotionBase で OFF にして警告する）。
/// </summary>
public class ExMechPistonCrankInfo : ExMechInfo
{
    /// <summary>ログの頭</summary>
    private const string Kind = "ピストンクランク機構";

    /// <summary>1 回に解いて進むストローク（m）。PistonCrankSolver と同じ</summary>
    public const float StepStroke = PistonCrankSolver.StepStroke;

    /// <summary>試しの合格：連結点のずれ（m）</summary>
    public const float TipTolerance = PistonCrankSolver.TipTolerance;

    /// <summary>可動範囲が取れない時に試す範囲（J0 から C までの長さに対する割合。±）</summary>
    public const float FallbackRangeRatio = PistonCrankSolver.FallbackRangeRatio;

    /// <summary>古いデータの回る軸の設定（ExMechSetting.swingAxis）。使わない（1〜3 が入っていたらログに出すだけ）</summary>
    public int swingAxis;

    /// <summary>可動範囲を決める指令の位置（commandModel の localPosition）。ExMechScript が入れる</summary>
    public List<Vector3> rangeLocal = new();

    /// <summary>指令の動作の軸（commandModel の親のローカル）。ロッドの動く向きになる</summary>
    public Vector3 driveAxisLocal = Vector3.right;

    /// <summary>rangeLocal をどこから取ったか（ログ用）</summary>
    public string rangeSource = "";

    /// <summary>試験の数字の入力（書き出す所を選んだ時だけ。ExMechTestRecord.Capture）</summary>
    private string recInput;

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
        // 試験の数字の入力（書き出す所を選んだ時だけ。何も動かす前に取る）
        recInput = ExMechTestRecord.Capture(this);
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

        // 回る部位（0＝コンロッド・1＝クランク・2＝連結ピン）のモデルと回転中心の部品の座標
        var partFrames = new List<PartFrame>();
        for (var p = 0; p < 3; p++)
        {
            var ax = axisInfos[p];
            if (ax.model != null)
            {
                partFrames.Add(new PartFrame(p, ax.model.transform.rotation.ToCore(), false));
            }
            if (ax.pivotSource != null)
            {
                partFrames.Add(new PartFrame(p, ax.pivotSource.transform.rotation.ToCore(), true));
            }
        }

        // 回る軸は手で決めない（2026-12-12 田中さん）。古いデータの swingAxis は読まない
        if ((swingAxis >= 1) && (swingAxis <= 3))
        {
            report.Note($"回る軸の設定（{"XYZ"[swingAxis - 1]}）は使わず、自動で決めます", false);
        }

        // 回る軸を決める（Core。計算だけで Transform は動かさない）
        var choice = PistonCrankSolver.ChooseAxis(j0.ToCore(), c.ToCore(), k0.ToCore(), dir0.ToCore(), lo, hi, partFrames);
        if (choice.fail != null)
        {
            report.Fail($"{Kind}: [{unitName}] {choice.fail}");
            Record(null, null);
            return;
        }
        report.Detail($"回る軸の試し（ロッドの向き {dir0:F2}／可動範囲：{rangeNote}・刻み {StepStroke * 1000f:0.#}mm・合格はずれ {TipTolerance * 1000f:0.#}mm 以内）\n  " + string.Join("\n  ", choice.lines));
        foreach (var note in choice.notes)
        {
            report.Note(note);
        }
        foreach (var w in choice.warns)
        {
            report.Warn(w);
        }

        var geom = new PistonCrankSolver.Geom(j0.ToCore(), c.ToCore(), k0.ToCore(), choice.axis, dir0.ToCore());
        if (!geom.Valid)
        {
            report.Fail($"{Kind}: [{unitName}] 連結ピンがクランクの回転軸の上にあり解けません（クランク・連結ピンの回転中心の指定を確認してください）");
            Record(null, null);
            return;
        }

        // 幾何・初期姿勢をユニットと一緒に動く枠（workSpace）のローカルで持つ（揺動と同じ）
        var n = geom.n.ToUnity();
        frame = workSpace.transform;
        j0L = frame.InverseTransformPoint(j0);
        cL = frame.InverseTransformPoint(c);
        k0L = frame.InverseTransformPoint(k0);
        nL = frame.InverseTransformDirection(n);
        dL = frame.InverseTransformDirection(geom.dir0.ToUnity());
        var frameRotInv = Quaternion.Inverse(frame.rotation);
        rotRodRel = frameRotInv * axisInfos[0].root.rotation;
        rotCrankRel = frameRotInv * axisInfos[1].root.rotation;
        rotPinRel = hasPinModel ? frameRotInv * axisInfos[2].root.rotation : Quaternion.identity;
        solverReady = true;
        report.Detail($"初期化 回る軸＝{choice.ChosenName}（ワールド {n:F3}） ロッドの向き={geom.dir0.ToUnity():F3} コンロッドの面の中の長さ={geom.L * 1000f:F1}mm クランク半径={geom.CrankRadius * 1000f:F1}mm J={j0} C={c} K={k0}");
        // J（ロッド側のピンの中心）の確かめ：コンロッドの面の中の長さ（J→K）が短すぎる時は、J がピンの中心でない
        // （コンロッドの回転中心が無く、モデルの原点を使っている時など。7603 下流ジョーゴで 6mm になっていた）
        if (PistonCrankSolver.RodTooShort(geom))
        {
            var rodPivot = axisInfos[0].pivotSource;
            report.Warn($"コンロッドの面の中の長さが {geom.L * 1000f:0.0}mm（クランク半径 {geom.CrankRadius * 1000f:0.0}mm）で、J がロッド側のピンの中心になっていません" +
                $"（今の J＝{(rodPivot != null ? $"回転中心 {rodPivot.name} の原点" : "コンロッドのモデルの原点")}）。コンロッドのロッド側のピン（回転中心）を選んでください");
        }
        report.Finish($"{Kind} {unitName}",
            $"回る軸 {ExMechLog.WorldAxis(n)}（{choice.pick.Label}）、{PistonCrankSolver.RangeText(choice.trial, lo, hi)}、コンロッド {geom.L * 1000f:0.0}mm・クランク半径 {geom.CrankRadius * 1000f:0.0}mm",
            choice.trial.pass);
        Record(geom, choice);

        // 試験の数字を書き出す（Editor で書き出す所を選んだ時だけ。ログを出した後に呼ぶ）
        void Record(PistonCrankSolver.Geom g, PistonCrankSolver.AxisChoice ch)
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
                var t = ch.trial;
                ans.axis = g.n.ToUnity();
                ans.label = ch.pick.Label;
                ans.pass = t.pass;
                ans.thLo = t.thLo;
                ans.thHi = t.thHi;
                ans.maxDev = t.maxDev;
                ans.radial = ch.pick.radial;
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
                    ans.samples.Add(new PistonTestRecord.Sample { stroke = s, ok = ok, th = th, rod = g.RodAngle(s, k), pin = k.ToUnity(), rodPos = g.Rod(s).ToUnity() });
                }
            }
            // 置いた後の各スロットの様子（解けた時だけ。ストロークごとに今の RenewPos で置き、初めに戻す）
            var pose = (g != null) && solverReady ? ExMechTestRecord.StrokePose(this, recInput, g.dir0.ToUnity(), lo, hi) : null;
            solveOk = true;
            PistonTestRecord.Write(unitName, j0, c, k0, dir0, lo, hi, partFrames, ans, pose);
        }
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
        var g = new PistonCrankSolver.Geom(frame.TransformPoint(j0L).ToCore(), frame.TransformPoint(cL).ToCore(), frame.TransformPoint(k0L).ToCore(),
            frame.TransformDirection(nL).ToCore(), frame.TransformDirection(dL).ToCore());
        var n = g.n.ToUnity();
        // ストローク（揺動と同じ取り方：指令のモデルの動き → ワールド → ロッドの向きへの射影）
        var stroke = 0f;
        if (commandModel != null)
        {
            var parent = commandModel.transform.parent;
            var deltaLocal = commandModel.transform.localPosition - initExPos;
            var world = parent != null ? parent.TransformVector(deltaLocal) : deltaLocal;
            stroke = Vector3.Dot(world, g.dir0.ToUnity());
        }
        var th = g.SolveFromStart(stroke, out var thOk);
        if (float.IsNaN(th))
        {
            solveOk = false;
            return;
        }
        solveOk = thOk;
        var rot = Quaternion.AngleAxis(th, n);
        var k = g.Pin(th).ToUnity();

        // クランク：C のまわりに θ（root は C にある）
        axisInfos[1].root.rotation = rot * (frame.rotation * rotCrankRel);
        // 連結ピン：クランクと一緒に回り K(θ) へ（位置を見るだけの指定なら動かさない）
        if (hasPinModel)
        {
            axisInfos[2].root.rotation = rot * (frame.rotation * rotPinRel);
            axisInfos[2].root.position = k;
        }
        // コンロッド：J(s) へ動き、J のまわりに n で回す
        var rodRot = Quaternion.AngleAxis(g.RodAngle(stroke, k.ToCore()), n);
        axisInfos[0].root.rotation = rodRot * (frame.rotation * rotRodRel);
        axisInfos[0].root.position = g.Rod(stroke).ToUnity();

        nowPos = new Vector3(stroke * 1000f, 0, 0);
        nowAngle = new Vector3(0, 0, th);
    }
}
