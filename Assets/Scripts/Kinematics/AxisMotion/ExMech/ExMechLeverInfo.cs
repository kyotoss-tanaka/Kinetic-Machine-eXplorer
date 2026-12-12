using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// レバー機構。
/// 解き方・診断は Core の LeverSolver（エンジンに依らない。2026-12-12 動きを変えずに移した）。
/// ここは ExMechInfo の基の初期化と主軸の角度（基の RenewPos）をして、部品の Transform を TransformFrame で渡す
/// </summary>
public class ExMechLeverInfo : ExMechInfo
{
    /// <summary>Core の解き方</summary>
    private LeverSolver solver;

    public override void Initialize()
    {
        // 試験の数字の入力（書き出す所を選んだ時だけ。何も動かす前に取る）
        recInput = ExMechTestRecord.Capture(this);
        base.Initialize();

        solver = new LeverSolver(new LeverSolver.Parts
        {
            mainRoot = TransformFrame.Of(mainAxis.root),
            mainModel = TransformFrame.Of(mainAxis.model.transform),
            followerRoot = TransformFrame.Of(pntAAxis.root),
            sliderRoot = TransformFrame.Of(sliderAxis.root),
            sliderModel = TransformFrame.Of(sliderAxis.model.transform),
            guideSpace = TransformFrame.Of(guideSpace != null ? guideSpace.transform : null),
        })
        {
            exModeChange = exModeChange,
            mainDir = mainDir.ToCore(),
            guideDir = guideDir.ToCore(),
            pntAOffset = pntAOffset.ToCore(),
            sliderOffset = sliderOffset.ToCore(),
            initExPos = initExPos.ToCore(),
        };
        // カムフォロアの親を主軸に
        solver.Initialize();
        initExPos = solver.initExPos.ToUnity();

        // 診断だけ（動きは変えない）
        try
        {
            Diagnose();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"レバー機構: [{DiagUnitName}] 診断で例外（動きには関係なし）：{e.Message}");
        }
    }

    /// <summary>
    /// 診断（2026-12-11。動きは変えない）：LeverSolver.Diagnose。終わったらログの 1 行を出し、試験の数字を書き出す
    /// </summary>
    private void Diagnose()
    {
        var name = DiagUnitName;
        var d = solver.Diagnose(diagRangeValues, diagRangeSource, () =>
        {
            var frames = new List<(string part, Quaternion rot, bool pivot)>();
            ExMechDiag.AddFrames(frames, "主軸", mainAxis);
            ExMechDiag.AddFrames(frames, "カムフォロア", pntAAxis);
            return frames.Select(f => (f.part, f.rot.ToCore(), f.pivot)).ToList();
        }, RenewPos, () => ExMechDiag.Save(this, mainAxis.model.transform).Restore, report.Detail, report.Warn);
        solveOk = true;
        report.Finish($"レバー機構 {name}", d.result, true);

        // 試験の数字を書き出す（ログを出した後。主軸の角度ごとに今の RenewPos で置いた様子を取り、初めに戻す）
        if (recInput != null)
        {
            var mainRoot0 = mainAxis.root.localRotation;
            var samples = ExMechTestRecord.Samples(this, ExMechTestRecord.Range(d.lo, d.hi),
                a => mainAxis.root.localRotation = mainRoot0 * Quaternion.AngleAxis(a, mainDir.normalized),
                mainAxis.model.transform, mainAxis.root);
            solveOk = true;
            ExMechTestRecord.Write("lever", "レバー機構", name, recInput, this, "angle", d.lo, d.hi, samples);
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
    }
}
