using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Burst.Intrinsics;
using UnityEngine;

/// <summary>
/// ゼネバ機構
/// </summary>
public class ExMechGenevaInfo : ExMechInfo
{
    public GameObject pntAObject;
    private Quaternion mainOffsetRot;
    private float initDrivenOffset;
    private Vector3 initPosition;
    private Vector3 initDirvenAng;
    private Vector3 initSliderAng;

    /// <summary>
    /// 初期化処理
    /// </summary>
    public override void Initialize()
    {
        // 試験の数字の入力（書き出す所を選んだ時だけ。何も動かす前に取る）
        recInput = ExMechTestRecord.Capture(this);

        // 制御対象オブジェクトを作成
        pntAObject = new GameObject("PointA");
        pntAObject.transform.parent = mainAxis.model.transform;
        pntAObject.transform.position = sliderAxis.root.position;

        //　主軸
        mainOffsetRot = mainAxis.model.transform.rotation;

        // 計算空間作成
        calcSpace = new GameObject("CalcSpace");
        calcSpace.transform.parent = workSpace.transform.parent;
        calcSpace.transform.position = workSpace.transform.position;
        calcSpace.transform.localRotation = Quaternion.FromToRotation(mainAxis.model.transform.localRotation * Vector3.right, Vector3.Scale((pntAObject.transform.localPosition - mainAxis.model.transform.localPosition), mainMask).normalized) * mainAxis.model.transform.localRotation;
        moveDir = new Vector3(0, 0, 1);

        // 従動軸（回転を適用するroot基準）
        guideDir = guideAxis.root.InverseTransformDirection(calcSpace.transform.forward);
        initDrivenOffset = GetDriveAngle();
        initDirvenAng = guideAxis.root.localEulerAngles;

        // スライダ軸（回転を適用するroot基準）
        sliderDir = sliderAxis.root.InverseTransformDirection(calcSpace.transform.forward);
        initSliderAng = sliderAxis.root.localEulerAngles;

        // 初期位置
        initPosition = calcSpace.transform.InverseTransformPoint(pntAObject.transform.position);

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
    /// 診断（2026-12-11。動きは変えない）：
    /// 回る軸：駆動側（主軸）と送られる側（従動軸）の今の軸が同じ向き（2° 以内）か、それぞれ何部位の純軸か。
    /// 試し：駆動側を 0→360° を 1° ずつ回し、今の RenewPos で、1 回転あたりの送りの角度・止まっている刻みの数を測る。終わったら初めに戻す
    /// </summary>
    private void Diagnose()
    {
        var name = DiagUnitName;
        var saved = ExMechDiag.Save(this, mainAxis.model.transform);
        var root0 = mainAxis.root.localRotation;
        var total = 0f;
        var still = 0;
        var maxStep = 0f;
        try
        {
            mainAxis.root.localRotation = root0;
            var prev = GetDriveAngle();
            for (var i = 1; i <= 360; i++)
            {
                mainAxis.root.localRotation = root0 * Quaternion.AngleAxis(i, mainDir.normalized);
                RenewPos();
                var now = GetDriveAngle();
                var d = Mathf.DeltaAngle(prev, now);
                total += d;
                maxStep = Mathf.Max(maxStep, Mathf.Abs(d));
                if (Mathf.Abs(d) < 0.05f)
                {
                    still++;
                }
                prev = now;
            }
        }
        finally
        {
            saved.Restore();
            solveOk = true;
        }
        report.Detail($"駆動 1 回転（1° ずつ 360 刻み）の試し：送りの角度 {total:0.0}°（溝の数はデータに無いので 360°÷溝の数 とは比べられない）、" +
            $"1° あたりの送り最大 {maxStep:0.0}°、止まっている刻み {still}/360（0 なら止まらずに回り続ける作り）、ピンが溝の中にあるか：溝の形のデータが無いので測れない");

        // 回る軸
        var frames = new List<(string part, Quaternion rot, bool pivot)>();
        ExMechDiag.AddFrames(frames, "駆動", mainAxis);
        ExMechDiag.AddFrames(frames, "従動", guideAxis);
        ExMechDiag.AddFrames(frames, "ピン", sliderAxis);
        var parts = frames.Select(f => f.part).Distinct().Count();
        var drive = mainAxis.model.transform.TransformDirection(mainDir).normalized;
        var driven = guideAxis.root.TransformDirection(guideDir).normalized;
        var lDrive = ExMechDiag.Label(frames, drive, out var cDrive);
        var lDriven = ExMechDiag.Label(frames, driven, out var cDriven);
        var ang = Vector3.Angle(drive, driven);
        ang = Mathf.Min(ang, 180f - ang);
        report.Detail($"駆動の軸＝{lDrive}（{cDrive}/{parts} 部位・ワールド {drive:F2}）、送られる側の軸＝{lDriven}（{cDriven}/{parts} 部位・ワールド {driven:F2}）、" +
            $"2 つの軸の角度 {ang:0.0}°（{(ang <= ExMechDiag.SameAngle ? "同じ向き" : "同じ向きでない")}）");
        if (ang > ExMechDiag.SameAngle)
        {
            report.Warn($"駆動の軸と送られる側の軸が {ang:0.0}° ずれています（同じ向きのはず）");
        }
        if (Mathf.Abs(total) < 1f)
        {
            report.Warn("駆動を 1 回転しても送られる側が回りません");
        }
        report.Finish($"ゼネバ機構 {name}", $"駆動の軸 {ExMechLog.WorldAxis(drive)}（{lDrive}）、1 回転の送り {total:0.0}°", true);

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

        // 角度計算
        var th = (GetDriveAngle() - initDrivenOffset);

        // 従動軸の計算（回転中心=root）
        guideAxis.root.localEulerAngles = th * guideDir + Vector3.Scale(initDirvenAng, guideMask);

        // スライダ軸の計算（回転中心=root）
        Quaternion deltaMain = mainAxis.model.transform.rotation * Quaternion.Inverse(mainOffsetRot);
        sliderAxis.root.position = pntAObject.transform.position;
        sliderAxis.root.localEulerAngles = th * sliderDir + Vector3.Scale(initSliderAng, sliderMask);

        // 座標更新
        nowPos = Vector3.Scale(calcSpace.transform.InverseTransformPoint(pntAObject.transform.position) - initPosition, new Vector3(-1, 1, 0));
        nowAngle = mainAxis.model.transform.localEulerAngles;
    }

    /// <summary>
    /// 従動軸角度取得
    /// </summary>
    /// <returns></returns>
    private float GetDriveAngle()
    {
        var pntA = Vector3.Scale(calcSpace.transform.InverseTransformPoint(pntAObject.transform.position), moveMask);
        var pntG = pntA - Vector3.Scale(calcSpace.transform.InverseTransformPoint(guideAxis.root.position), moveMask);
        return Mathf.Atan2(pntG.y, pntG.x) * Mathf.Rad2Deg;
    }
}
