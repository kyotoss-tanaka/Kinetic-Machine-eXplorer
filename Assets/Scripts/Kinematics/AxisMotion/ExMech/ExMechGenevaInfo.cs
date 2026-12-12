using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// ゼネバ機構。
/// 解き方・診断は Core の GenevaSolver（エンジンに依らない。2026-12-12 動きを変えずに移した）。
/// ここは部品の Transform を TransformFrame で渡し、答えの値を読み返す
/// </summary>
public class ExMechGenevaInfo : ExMechInfo
{
    /// <summary>Core の解き方（機構の値もここにある）</summary>
    private GenevaSolver solver;

    /// <summary>
    /// 初期化処理
    /// </summary>
    public override void Initialize()
    {
        // 試験の数字の入力（書き出す所を選んだ時だけ。何も動かす前に取る）
        recInput = ExMechTestRecord.Capture(this);

        solver = new GenevaSolver(new GenevaSolver.Parts
        {
            mainModel = TransformFrame.Of(mainAxis.model.transform),
            drivenRoot = TransformFrame.Of(guideAxis.root),
            pinRoot = TransformFrame.Of(sliderAxis.root),
            workSpace = TransformFrame.Of(workSpace.transform),
        }, TransformFrame.Create)
        {
            mainDir = mainDir.ToCore(),
            nowPos = nowPos.ToCore(),
            nowAngle = nowAngle.ToCore(),
        };
        solver.Initialize();
        // 初期化で決めた基の値を読み返す
        moveDir = solver.moveDir.ToUnity();
        guideDir = solver.guideDir.ToUnity();
        sliderDir = solver.sliderDir.ToUnity();
        calcSpace = TransformFrame.GameObjectOf(solver.calcSpace);

        // 診断だけ（動きは変えない）
        try
        {
            Diagnose();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"ゼネバ機構: [{DiagUnitName}] 診断で例外（動きには関係なし）：{e.Message}");
        }
    }

    /// <summary>
    /// 診断（2026-12-11。動きは変えない。2026-12-12 可動範囲で測る形に）：GenevaSolver.Diagnose。終わったらログの 1 行を出し、試験の数字を書き出す
    /// </summary>
    private void Diagnose()
    {
        var name = DiagUnitName;
        var root0 = mainAxis.root.localRotation;
        // 可動範囲は動作表の値（主軸の角度）を、初めの角度からの角度にして使う
        var initValue = ExMechCommon.SignedAngleAbout(root0.ToCore(), mainDir.ToCore());
        var d = solver.Diagnose(diagRangeValues, diagRangeSource, initValue, () =>
        {
            var frames = new List<(string part, Quaternion rot, bool pivot)>();
            ExMechDiag.AddFrames(frames, "駆動", mainAxis);
            ExMechDiag.AddFrames(frames, "従動", guideAxis);
            ExMechDiag.AddFrames(frames, "ピン", sliderAxis);
            return frames.Select(f => (f.part, f.rot.ToCore(), f.pivot)).ToList();
        }, a => mainAxis.root.localRotation = a == 0f ? root0 : root0 * Quaternion.AngleAxis(a, mainDir.normalized),
            RenewPos, () => ExMechDiag.Save(this, mainAxis.model.transform).Restore, report.Detail, report.Warn);
        solveOk = true;
        report.Finish($"ゼネバ機構 {name}", d.result, true);

        // 試験の数字を書き出す（ログを出した後。駆動の角度 0〜360° ごとに今の RenewPos で置いた様子を取り、初めに戻す）
        if (recInput != null)
        {
            var samples = ExMechTestRecord.Samples(this, ExMechTestRecord.Range(0f, 360f),
                a => mainAxis.root.localRotation = root0 * Quaternion.AngleAxis(a, mainDir.normalized),
                mainAxis.model.transform, mainAxis.root);
            solveOk = true;
            ExMechTestRecord.Write("geneva", "ゼネバ機構", name, recInput, this, "angle", 0f, 360f, samples);
        }
    }

    /// <summary>試験の数字の入力（書き出す所を選んだ時だけ）</summary>
    private string recInput;

    /// <summary>
    /// スライダー位置セット
    /// </summary>
    public override void RenewPos()
    {
        base.RenewPos();
        solver.Renew();
        nowPos = solver.nowPos.ToUnity();
        nowAngle = solver.nowAngle.ToUnity();
    }
}
