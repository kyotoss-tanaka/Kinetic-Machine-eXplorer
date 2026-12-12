using System.Collections.Generic;
using Kmx.Core.Mechanisms;
using UnityEngine;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;

/// <summary>
/// 揺動機構：直動軸（シリンダ/直動モータ）の伸縮で揺動アームを振る機構。
/// 解き方・回る軸の決め方は Core の SwingSolver（エンジンに依らない）。ここは Transform を読み、SwingSolver に渡し、答えで Transform を動かす。
/// スロット: axisInfos[0]=直動軸本体, [1]=揺動アーム, [2]=リンク（連結部品）。主軸(mainAxis)=直動軸の可動側（ロッド）。
/// 駆動: 指令はダミー（commandModel）の localPosition（直動の mm）。
/// 回る軸は手で決めない（2026-12-12）。古いデータの swingAxis は読まない（1〜3 ならログに出すだけ）。
/// </summary>
public class ExMechSwingInfo : ExMechInfo
{
    /// <summary>1 回に解いて進むストローク（m）。SwingSolver と同じ</summary>
    public const float StepStroke = SwingSolver.StepStroke;

    /// <summary>試しの合格：ロッドの先と連結点のずれ（m）</summary>
    public const float TipTolerance = SwingSolver.TipTolerance;

    /// <summary>試しの合格：1 刻みあたりの角度の変化の上限（度）</summary>
    public const float MaxStepAngle = SwingSolver.MaxStepAngle;

    /// <summary>可動範囲が取れない時に試す範囲（初期軸長に対する割合。±）</summary>
    public const float FallbackRangeRatio = SwingSolver.FallbackRangeRatio;

    /// <summary>同じ向き・直交・純軸とみなす角度（度）</summary>
    public const float SameAngle = SwingSolver.SameAngle;

    /// <summary>古いデータの回る軸の設定（ExMechSetting.swingAxis）。使わない（1〜3 が入っていたらログに出すだけ）</summary>
    public int swingAxis;

    /// <summary>可動範囲を決める指令の位置（commandModel の localPosition。動作表の目標・開始、可動範囲の上下限）。ExMechScript が入れる</summary>
    public List<Vector3> rangeLocal = new();

    /// <summary>指令のダミーの動作の軸（ダミーの親のローカル。MotionInternal の moveDir＝X/Y/Z の単位ベクトル）。ExMechScript が入れる。ロッドの動く向きになる</summary>
    public Vector3 driveAxisLocal = Vector3.right;

    /// <summary>rangeLocal をどこから取ったか（ログ用）</summary>
    public string rangeSource = "";

    /// <summary>試験の数字の入力（書き出す所を選んだ時だけ。ExMechTestRecord.Capture）</summary>
    private string recInput;

    /// <summary>
    /// Core の解き方（部品を置く所。2026-12-12 動きを変えずに移した）。
    /// 親ユニットの動きに付いて行くため、幾何はユニットと一緒に動く枠（workSpace）のローカルで持ち、毎フレームワールドへ直す
    /// </summary>
    private SwingSolver solver;
    private StrokeDrive drive;

    /// <summary>
    /// スロットの基準点を取得する。モデル本体があればroot（回転中心指定があればその中心）、
    /// モデル未登録なら回転中心指定部品の「原点」（位置参照のみ＝モデルは動かさない）。
    /// ※位置参照のみの場合、ロッドエンド等の非対称部品ではバウンズ中心が関節中心とずれるため原点を使う。
    /// 　原点が関節中心にあるノードを参照すること（Ctrl+クリック選択で出る軸表示の位置＝原点）。
    /// Core の SlotFrames.TryGetPoint（スロットは ExMechPistonCrankInfo.Slot で渡す）。
    /// </summary>
    private static SlotFrames Slot(ExMechAxisInfo axis) => ExMechPistonCrankInfo.Slot(axis);

    /// <summary>警告ログの抑制用（1秒ごと）</summary>
    private float lastLogTime = float.MinValue;

    /// <summary>
    /// 可動範囲（ストローク m。0 を含む）。指令の位置（rangeLocal）を、Update と同じ見方（ダミーの動き→ワールド→直動の向きへの射影）でストロークにする。
    /// 取れなければ 初期軸長の ±FallbackRangeRatio
    /// </summary>
    private (float lo, float hi, string note) StrokeRange(Vector3 dir0w)
    {
        if (drive.TryRange(dir0w.ToCore(), out var lo, out var hi))
        {
            return (lo, hi, $"{rangeSource}（ストローク {lo * 1000f:0.#}〜{hi * 1000f:0.#}mm）");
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
        // 試験の数字の入力（書き出す所を選んだ時だけ。何も動かす前に取る）
        recInput = ExMechTestRecord.Capture(this);
        if (axisInfos.Count < 3)
        {
            report.Fail($"揺動機構: [{DiagUnitName}] 直動軸本体/揺動アーム/リンクの3スロットが必要です");
            return;
        }
        if (commandModel == null)
        {
            report.Fail($"揺動機構: [{DiagUnitName}] 指令モデル（ダミー）が未設定です（直動指令が機構に届きません）");
            return;
        }
        // 駆動値（ローカル位置）の基準。
        // 指令はダミー（commandModel）に載る。主軸モデルは下の RenewPos で機構が姿勢を
        // 書き換えるため、指令の入力には使えない（自分の出力を読み返してしまう）
        drive = new StrokeDrive
        {
            command = TransformFrame.Of(commandModel.transform),
            driveAxisLocal = driveAxisLocal.ToCore(),
            rangeLocal = (rangeLocal ?? new List<Vector3>()).ConvertAll(v => v.ToCore()),
        };
        drive.Capture();
        initExPos = drive.initExPos.ToUnity();
        var body = Slot(axisInfos[0]);
        var arm = Slot(axisInfos[1]);
        var link = Slot(axisInfos[2]);
        solver = new SwingSolver(new SwingSolver.Parts
        {
            frame = TransformFrame.Of(workSpace.transform), body = body, arm = arm, link = link,
            rod = TransformFrame.Of(mainAxis.model.transform), drive = drive,
        });

        // 各スロットの基準点（モデル本体のroot、またはモデル未登録なら回転中心指定部品の中心＝位置参照のみ）。
        // 位置参照のみのスロットは、他ユニット・他機構が管理しているモデルの回転中心だけを借り、モデルは一切動かさない
        if (!body.TryGetPoint(out var pntAc))
        {
            report.Fail($"揺動機構: [{DiagUnitName}] 直動軸本体のモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!arm.TryGetPoint(out var pntCc))
        {
            report.Fail($"揺動機構: [{DiagUnitName}] 揺動アームのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!link.TryGetPoint(out var j0c))
        {
            report.Fail($"揺動機構: [{DiagUnitName}] リンクのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!body.HasModel || !arm.HasModel || !link.HasModel)
        {
            report.Detail($"位置参照のみのスロット → 本体={!body.HasModel} アーム={!arm.HasModel} リンク={!link.HasModel}（該当スロットのモデルは動かさない）");
        }
        var pntA = pntAc.ToUnity();
        var pntC = pntCc.ToUnity();
        var j0 = j0c.ToUnity();
        var unitName = workSpace.transform.parent != null ? workSpace.transform.parent.name : workSpace.name;
        len0 = (j0 - pntA).magnitude;
        if (len0 < 1e-6f)
        {
            report.Fail($"揺動機構: [{unitName}] 直動軸本体の回転中心と連結点が同じ所にあり、解けません");
            return;
        }
        // 直動の向き d＝ロッドが本当に動く向き：指令のダミーの動作の軸を、ダミーの親でワールドに直した物。
        // A→J は使わない（本体の回転中心の部品の原点は、ロッドの中心線の上に無いことがある。7603 では 4.3° ずれていた）
        if (!drive.TryDir(out var dir0c))
        {
            report.Fail($"揺動機構: [{unitName}] 指令のダミーの動作の軸が取れません");
            return;
        }
        var dir0 = dir0c.ToUnity();
        var (lo, hi, rangeNote) = StrokeRange(dir0);

        // 回る 3 部位の、モデルと回転中心の部品の座標
        var partFrames = SlotFrames.Frames(body, arm, link);

        // 回る軸は手で決めない（2026-12-12 田中さん）。古いデータの swingAxis は読まない
        if ((swingAxis >= 1) && (swingAxis <= 3))
        {
            report.Note($"回る軸の設定（{"XYZ"[swingAxis - 1]}）は使わず、自動で決めます", false);
        }

        // 回る軸を決める（Core。計算だけで Transform は動かさない）
        var choice = SwingSolver.ChooseAxis(pntAc, pntCc, j0c, dir0c, lo, hi, partFrames);
        SwingTestRecord.Write(unitName, pntA, pntC, j0, dir0, lo, hi, partFrames, choice);
        if (choice.fail != null)
        {
            report.Fail($"揺動機構: [{unitName}] {choice.fail}");
            return;
        }
        report.Detail($"回る軸の試し（ロッドの向き {dir0:F2}・A→J と {choice.ajAngle:0.0}°／可動範囲：{rangeNote}・刻み {StepStroke * 1000f:0.#}mm・合格はずれ {TipTolerance * 1000f:0.#}mm 以内）\n  " + string.Join("\n  ", choice.lines));
        foreach (var note in choice.notes)
        {
            report.Note(note);
        }
        foreach (var w in choice.warns)
        {
            report.Warn(w);
        }

        var geom = new SwingSolver.Geom(pntAc, pntCc, j0c, choice.axis, dir0c);
        if (!geom.Valid)
        {
            report.Fail($"揺動機構: [{unitName}] 連結点がアーム回転軸上にあり解けません（リンク/アーム回転中心の指定を確認してください）");
            return;
        }

        // 幾何・初期姿勢をユニット追従フレーム（workSpace）ローカルで保持する（Core）
        // （親ユニットに載っている場合、ワールド固定だと親の動きを打ち消してしまうため）
        solver.Setup(geom, j0c);
        report.Detail($"初期化 基準＝{choice.ChosenName}（ワールド {geom.n:F3}） ロッドの向き={geom.dir0:F3} 面の中の軸長={geom.u0.magnitude * 1000f:F1}mm アーム半径={geom.ArmRadius * 1000f:F1}mm 本体中心={pntA} アーム中心={pntC}");
        report.Finish($"揺動機構 {unitName}", $"回る軸 {ExMechLog.WorldAxis(geom.n.ToUnity())}（{choice.pick.Label}）、{SwingSolver.RangeText(choice.trial, lo, hi)}", choice.trial.pass);

        // 試験の数字に、置いた後の各スロットの様子を足して書き直す（ログを出した後。ストロークごとに今の RenewPos で置き、初めに戻す）
        if (recInput != null)
        {
            var pose = ExMechTestRecord.StrokePose(this, recInput, geom.dir0.ToUnity(), lo, hi);
            solveOk = true;
            SwingTestRecord.Write(unitName, pntA, pntC, j0, dir0, lo, hi, partFrames, choice, pose);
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
                Debug.LogWarning($"揺動機構: ソルバ未準備のため停止中（初期化ログ/警告を確認してください）");
            }
            return;
        }
        // 解いて部品を置く（Core の SwingSolver.Renew）
        if (!solver.Renew(out var stroke, out var th, out var ok))
        {
            solveOk = ok;
            return;
        }
        solveOk = ok;

        // 表示用
        nowPos = new Vector3(stroke * 1000f, 0, 0);
        nowAngle = new Vector3(0, 0, th);
    }
}
