using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// スライダクランク機構。
/// 解き方・診断は Core の SliderCrankSolver（エンジンに依らない。2026-12-12 動きを変えずに移した）。
/// ここは ExMechInfo の基の初期化をして、部品の Transform を TransformFrame で渡し、答えの値を読み返す
/// </summary>
public class SliderCrankInfo : ExMechInfo
{
    /// <summary>Core の解き方（機構の値もここにある）</summary>
    private SliderCrankSolver solver;

    /// <summary>
    /// 初期化処理
    /// </summary>
    public override void Initialize()
    {
        // 試験の数字の入力（書き出す所を選んだ時だけ。何も動かす前に取る）
        recInput = ExMechTestRecord.Capture(this);
        base.Initialize();

        solver = new SliderCrankSolver(new SliderCrankSolver.Parts
        {
            mainRoot = TransformFrame.Of(mainAxis.root),
            mainModel = TransformFrame.Of(mainAxis.model.transform),
            rodRoot = TransformFrame.Of(pntAAxis.root),
            rodModel = TransformFrame.Of(pntAAxis.model.transform),
            sliderRoot = TransformFrame.Of(sliderAxis.root),
            sliderModel = TransformFrame.Of(sliderAxis.model.transform),
            guideSpace = TransformFrame.Of(guideSpace != null ? guideSpace.transform : null),
            workSpace = TransformFrame.Of(workSpace.transform),
            // スライダーに回転中心が選ばれていれば、その原点をコンロッドとスライダーの接続部にする
            sliderPivot = sliderAxis.pivot != null,
        }, TransformFrame.Create)
        {
            exModeChange = exModeChange,
            mainDir = mainDir.ToCore(),
            moveDir = moveDir.ToCore(),
            guideDir = guideDir.ToCore(),
            armL = armL,
            pntAOffset = pntAOffset.ToCore(),
            sliderOffset = sliderOffset.ToCore(),
            initExPos = initExPos.ToCore(),
            moveExPos = moveExPos.ToCore(),
            nowPos = nowPos.ToCore(),
            nowAngle = nowAngle.ToCore(),
        };
        solver.Initialize();
        // 初期化で書き換えた基の値を読み返す
        armL = solver.armL;
        pntAOffset = solver.pntAOffset.ToUnity();
        sliderOffset = solver.sliderOffset.ToUnity();
        initExPos = solver.initExPos.ToUnity();
        calcSpace = TransformFrame.GameObjectOf(solver.calcSpace);
        nowPos = solver.nowPos.ToUnity();
        nowAngle = solver.nowAngle.ToUnity();

        // 診断だけ（動きは変えない）
        try
        {
            Diagnose();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"スライダークランク機構: [{DiagUnitName}] 診断で例外（動きには関係なし）：{e.Message}");
        }
    }

    /// <summary>
    /// 診断（2026-12-11。揺動と同じ作り方にするかを決めるため。動きは変えない）：SliderCrankSolver.Diagnose。
    /// 終わったらログの 1 行を出し、試験の数字を書き出す
    /// </summary>
    private void Diagnose()
    {
        var name = DiagUnitName;
        var mm = exModeChange;
        var mainRoot0 = mainAxis.root.localRotation;
        var d = solver.Diagnose(diagRangeValues, diagRangeSource, () =>
        {
            var frames = new List<(string part, Quaternion rot, bool pivot)>();
            ExMechDiag.AddFrames(frames, "クランク", mainAxis);
            ExMechDiag.AddFrames(frames, "コンロッド", pntAAxis);
            return frames.Select(f => (f.part, f.rot.ToCore(), f.pivot)).ToList();
        }, () => ExMechDiag.Save(this, mainAxis.model.transform).Restore, report.Detail, report.Warn);
        solveOk = true;
        report.Finish($"スライダークランク機構 {name}", d.result, true);

        // 試験の数字を書き出す（ログを出した後。入力の値ごとに今の RenewPos で置いた様子を取り、初めに戻す）
        if (recInput != null)
        {
            var values = mm ? ExMechTestRecord.Range(d.lo, d.hi) : ExMechTestRecord.Range(d.lo, d.hi, -180f, -150f, -120f, -90f, -60f, -30f, 0f, 30f, 60f, 90f, 120f, 150f, 180f);
            var samples = ExMechTestRecord.Samples(this, values, a =>
            {
                if (mm)
                {
                    moveExPos = new Vector3(a, 0, 0);
                }
                else
                {
                    mainAxis.root.localRotation = mainRoot0 * Quaternion.AngleAxis(a, mainDir.normalized);
                }
            }, mainAxis.model.transform, mainAxis.root);
            solveOk = true;
            ExMechTestRecord.Write("slider", "スライダークランク機構", name, recInput, this, mm ? "stroke" : "angle", d.lo, d.hi, samples);
        }
    }

    /// <summary>試験の数字の入力（書き出す所を選んだ時だけ）</summary>
    private string recInput;

    /// <summary>
    /// スライダー位置セット
    /// </summary>
    public override void RenewPos()
    {
        solver.moveExPos = moveExPos.ToCore();
        solver.Renew();
        solveOk = solver.solveOk;
        nowPos = solver.nowPos.ToUnity();
        nowAngle = solver.nowAngle.ToUnity();
    }
}
