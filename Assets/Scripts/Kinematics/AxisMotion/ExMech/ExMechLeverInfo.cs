using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// レバー機構
/// </summary>
public class ExMechLeverInfo : ExMechInfo
{
    public override void Initialize()
    {
        // 試験の数字の入力（書き出す所を選んだ時だけ。何も動かす前に取る）
        recInput = ExMechTestRecord.Capture(this);
        base.Initialize();

        if (exModeChange)
        {
            initExPos = sliderAxis.model.transform.localPosition;
        }

        // カムフォロアの親を主軸に
        pntAAxis.root.parent = mainAxis.model.transform;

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
    /// 診断（2026-12-11。動きは変えない）：主軸の角度を 0 から両端へ 1° ずつ刻み、今の RenewPos で置いて、
    /// 連結点（カムフォロア⇔スライダー）のずれ＝カムフォロアの動きとスライダーの動きの差、スライダーがガイドの線から外れる量、跳びを測る。
    /// 終わったら初めに戻す。exModeChange の時はスライダーが動かない（今の動き）ので試しなし
    /// </summary>
    private void Diagnose()
    {
        var name = DiagUnitName;
        var guideW = (guideSpace != null) ? guideSpace.transform.TransformDirection(guideDir).normalized : Vector3.zero;
        var rangeText = "試しなし（exModeChange）";
        // 試験の数字の範囲（試しをしない exModeChange の時は ±90°）
        float recLo = -90f, recHi = 90f;
        if (exModeChange)
        {
            report.Detail("exModeChange のため試しなし");
        }
        else
        {
            var initValue = SignedAngleAbout(mainAxis.root.localRotation, mainDir);
            var lo = 0f;
            var hi = 0f;
            foreach (var v in diagRangeValues)
            {
                var a = Mathf.DeltaAngle(initValue, v);
                lo = Mathf.Min(lo, a);
                hi = Mathf.Max(hi, a);
            }
            var note = diagRangeSource;
            if (hi - lo <= 1e-3f)
            {
                lo = -90f;
                hi = 90f;
                note = "取れないので ±90°" + (string.IsNullOrEmpty(diagRangeSource) ? "" : $"［{diagRangeSource}］");
            }
            recLo = lo;
            recHi = hi;
            var saved = ExMechDiag.Save(this, mainAxis.model.transform);
            var root0 = mainAxis.root.localRotation;
            var follower0 = pntAAxis.root.position;
            var slider0 = sliderAxis.root.position;
            float maxJ = 0f, atJ = 0f, maxG = 0f, atG = 0f, maxSlide = 0f;
            var jumps = new List<string>();
            var steps = 0;
            try
            {
                foreach (var end in new[] { hi, lo })
                {
                    if (Mathf.Abs(end) < 1e-4f)
                    {
                        continue;
                    }
                    var n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(end)));
                    var prev = slider0;
                    for (var i = 1; i <= n; i++)
                    {
                        var a = end * i / n;
                        steps++;
                        mainAxis.root.localRotation = root0 * Quaternion.AngleAxis(a, mainDir.normalized);
                        RenewPos();
                        // カムフォロアとスライダーの動きの差。ガイドの向きの成分は合うはず（ずれ）、
                        // ガイドと直交の成分は、カムフォロアが溝の中を滑る分（ずれではない）
                        var diff = (pntAAxis.root.position - follower0) - (sliderAxis.root.position - slider0);
                        var dJ = guideW != Vector3.zero ? Mathf.Abs(Vector3.Dot(diff, guideW)) : diff.magnitude;
                        if (dJ > maxJ) { maxJ = dJ; atJ = a; }
                        var slide = guideW != Vector3.zero ? Vector3.ProjectOnPlane(diff, guideW).magnitude : 0f;
                        maxSlide = Mathf.Max(maxSlide, slide);
                        if (guideW != Vector3.zero)
                        {
                            var dG = Vector3.ProjectOnPlane(sliderAxis.root.position - slider0, guideW).magnitude;
                            if (dG > maxG) { maxG = dG; atG = a; }
                        }
                        var arm = Vector3.Distance(mainAxis.root.position, follower0);
                        var jS = Vector3.Distance(prev, sliderAxis.root.position);
                        if (jS > 3f * arm * Mathf.Deg2Rad * (Mathf.Abs(end) / n) + 0.001f)
                        {
                            jumps.Add($"スライダー {jS * 1000f:0.#}mm（{a:0.#}°）");
                        }
                        prev = sliderAxis.root.position;
                    }
                }
            }
            finally
            {
                saved.Restore();
                solveOk = true;
            }
            rangeText = $"可動範囲 {lo:0.#}〜{hi:0.#}°・連結点のずれ最大 {maxJ * 1000f:0.00}mm";
            var text = $"可動範囲 {lo:0.#}〜{hi:0.#}° の試し（{note}・{steps} 刻み）：" +
                $"連結点のずれ（カムフォロアとスライダーの、ガイドの向きの動きの差）最大 {maxJ * 1000f:0.00}mm（{atJ:0.#}°）、" +
                $"溝の中を滑る量 最大 {maxSlide * 1000f:0.0}mm、" +
                (guideW != Vector3.zero ? $"ガイドから {maxG * 1000f:0.00}mm（{atG:0.#}°）" : "ガイドなし") +
                $"、跳び {(jumps.Count == 0 ? "なし" : string.Join("・", jumps.Take(5)) + (jumps.Count > 5 ? $" ほか {jumps.Count - 5}" : ""))}、解けない刻み なし（解く式なし）";
            if ((maxJ > 0.001f) || (maxG > 0.001f) || (jumps.Count > 0))
            {
                report.Warn(text);
            }
            else
            {
                report.Detail(text);
            }
        }

        // 回る軸
        var frames = new List<(string part, Quaternion rot, bool pivot)>();
        ExMechDiag.AddFrames(frames, "主軸", mainAxis);
        ExMechDiag.AddFrames(frames, "カムフォロア", pntAAxis);
        var total = frames.Select(f => f.part).Distinct().Count();
        var nowAxis = mainAxis.model.transform.TransformDirection(mainDir).normalized;
        var label = ExMechDiag.Label(frames, nowAxis, out var count);
        var toGuide = guideW != Vector3.zero ? $"・スライダーの向きと {Vector3.Angle(nowAxis, guideW):0.0}°" : "";
        report.Detail($"回る軸＝{label}（{count}/{total} 部位・ワールド {nowAxis:F2}{toGuide}）／候補：" +
            string.Join("、", ExMechDiag.CandidateLines(frames, nowAxis, 4)));
        report.Finish($"レバー機構 {name}", $"回る軸 {ExMechLog.WorldAxis(nowAxis)}（{label}）、{rangeText}", true);

        // 試験の数字を書き出す（ログを出した後。主軸の角度ごとに今の RenewPos で置いた様子を取り、初めに戻す）
        if (recInput != null)
        {
            var mainRoot0 = mainAxis.root.localRotation;
            var samples = ExMechTestRecord.Samples(this, ExMechTestRecord.Range(recLo, recHi),
                a => mainAxis.root.localRotation = mainRoot0 * Quaternion.AngleAxis(a, mainDir.normalized),
                mainAxis.model.transform, mainAxis.root);
            solveOk = true;
            ExMechTestRecord.Write("lever", "レバー機構", name, recInput, this, "angle", recLo, recHi, samples);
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
        if (exModeChange)
        {
        }
        else
        {
            sliderAxis.root.position = guideSpace.transform.TransformPoint(sliderOffset + Vector3.Scale(movePos, guideDir));
        }
    }
}
