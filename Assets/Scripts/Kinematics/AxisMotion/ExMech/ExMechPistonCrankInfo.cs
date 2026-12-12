using System.Collections.Generic;
using Kmx.Core.Mechanisms;
using UnityEngine;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;

/// <summary>
/// ピストンクランク機構（type 5。2026-12-12）：固定のシリンダのロッド（主軸・直動）の先からコンロッドを通して、クランクを回す機構。
/// 原動がスライダ（ロッド）なので、スライダークランク機構（原動がクランク）とは別の種別にした。例：7603 下流ジョーゴ（反基準側）・基準側上流ジョーゴ。
/// スロット: axisInfos[0]＝コンロッド（原点か回転中心＝ロッド側のピン J）、[1]＝クランク（原点か回転中心＝クランクの軸 C）、
///           [2]＝連結ピン（原点か回転中心＝コンロッドとクランクの連結点 K。位置を見るだけの指定も可）。
/// 主軸(mainAxis)＝ロッド。ふつうの直動で MotionInternal が動かす。機構はロッドを書き換えないので、指令はロッドそのもの（commandModel）から読む。
/// 解き方・回る軸の決め方は Core の PistonCrankSolver（エンジンに依らない。揺動機構と共通の所は AxisSearch）。
/// 部品を置く所（Setup・Renew）も Core の PistonCrankSolver（IFrame。2026-12-12 動きを変えずに移した）。
/// ここはスロットを TransformFrame で渡し、回る軸を決めてログを出す。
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

    /// <summary>Core の解き方（部品を置く所）</summary>
    private PistonCrankSolver solver;
    private StrokeDrive drive;
    private float lenJC;
    private float lastLogTime = float.MinValue;

    /// <summary>スロットを Core に渡す形にする（root・モデル・回転中心の部品。無い物は null）</summary>
    public static SlotFrames Slot(ExMechAxisInfo axis) => new SlotFrames
    {
        root = TransformFrame.Of(axis?.root),
        model = TransformFrame.Of(axis?.model != null ? axis.model.transform : null),
        pivot = TransformFrame.Of(axis?.pivotSource != null ? axis.pivotSource.transform : null),
    };

    /// <summary>可動範囲（ストローク m。0 を含む）。揺動の StrokeRange と同じ見方。取れなければ |C − J0| の ±FallbackRangeRatio</summary>
    private (float lo, float hi, string note) StrokeRange(Vector3 dir0w)
    {
        if (drive.TryRange(dir0w.ToCore(), out var lo, out var hi))
        {
            return (lo, hi, $"{rangeSource}（ストローク {lo * 1000f:0.#}〜{hi * 1000f:0.#}mm）");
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
        drive = new StrokeDrive
        {
            command = TransformFrame.Of(commandModel.transform),
            driveAxisLocal = driveAxisLocal.ToCore(),
            rangeLocal = (rangeLocal ?? new List<Vector3>()).ConvertAll(v => v.ToCore()),
        };
        drive.Capture();
        initExPos = drive.initExPos.ToUnity();
        var rod = Slot(axisInfos[0]);
        var crank = Slot(axisInfos[1]);
        var pin = Slot(axisInfos[2]);
        solver = new PistonCrankSolver(new PistonCrankSolver.Parts { frame = TransformFrame.Of(workSpace.transform), rod = rod, crank = crank, pin = pin, drive = drive });
        var unitName = DiagUnitName;
        if (!rod.TryGetPoint(out var j0c) || !rod.HasModel)
        {
            report.Fail($"{Kind}: [{unitName}] コンロッドのモデルが必要です");
            return;
        }
        if (!crank.TryGetPoint(out var cc) || !crank.HasModel)
        {
            report.Fail($"{Kind}: [{unitName}] クランクのモデルが必要です");
            return;
        }
        if (!pin.TryGetPoint(out var k0c))
        {
            report.Fail($"{Kind}: [{unitName}] 連結ピンのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!pin.HasModel)
        {
            report.Detail($"連結ピンは位置を見るだけ（モデルは動かさない）");
        }
        var j0 = j0c.ToUnity();
        var c = cc.ToUnity();
        var k0 = k0c.ToUnity();
        lenJC = PistonCrankSolver.LenJC(j0c, cc);
        if (!drive.TryDir(out var dir0c))
        {
            report.Fail($"{Kind}: [{unitName}] ロッドの動作の軸が取れません");
            return;
        }
        var dir0 = dir0c.ToUnity();
        var (lo, hi, rangeNote) = StrokeRange(dir0);

        // 回る部位（0＝コンロッド・1＝クランク・2＝連結ピン）のモデルと回転中心の部品の座標
        var partFrames = SlotFrames.Frames(rod, crank, pin);

        // 回る軸は手で決めない（2026-12-12 田中さん）。古いデータの swingAxis は読まない
        if ((swingAxis >= 1) && (swingAxis <= 3))
        {
            report.Note($"回る軸の設定（{"XYZ"[swingAxis - 1]}）は使わず、自動で決めます", false);
        }

        // 回る軸を決める（Core。計算だけで Transform は動かさない）
        var choice = PistonCrankSolver.ChooseAxis(j0c, cc, k0c, dir0c, lo, hi, partFrames);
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

        var geom = new PistonCrankSolver.Geom(j0c, cc, k0c, choice.axis, dir0c);
        if (!geom.Valid)
        {
            report.Fail($"{Kind}: [{unitName}] 連結ピンがクランクの回転軸の上にあり解けません（クランク・連結ピンの回転中心の指定を確認してください）");
            Record(null, null);
            return;
        }

        // 幾何・初期姿勢をユニットと一緒に動く枠（workSpace）のローカルで持つ（Core。揺動と同じ）
        var n = geom.n.ToUnity();
        solver.Setup(geom);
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
            var pose = (g != null) && solver.solverReady ? ExMechTestRecord.StrokePose(this, recInput, g.dir0.ToUnity(), lo, hi) : null;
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
        if ((solver == null) || !solver.solverReady)
        {
            if (Time.unscaledTime - lastLogTime > 1f)
            {
                lastLogTime = Time.unscaledTime;
                Debug.LogWarning($"{Kind}: ソルバ未準備のため停止中（初期化ログ/警告を確認してください）");
            }
            return;
        }
        // 解いて部品を置く（Core の PistonCrankSolver.Renew）
        if (!solver.Renew(out var stroke, out var th, out var ok))
        {
            solveOk = ok;
            return;
        }
        solveOk = ok;
        nowPos = new Vector3(stroke * 1000f, 0, 0);
        nowAngle = new Vector3(0, 0, th);
    }
}
