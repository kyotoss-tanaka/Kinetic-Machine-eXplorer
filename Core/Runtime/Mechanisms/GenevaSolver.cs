using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Mathf = Kmx.Core.Math3D.KMath;
using Quaternion = Kmx.Core.Math3D.Quat;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.Core.Mechanisms
{
    /// <summary>
    /// ゼネバ機構の解き方（エンジンに依らない所。2026-12-12 Unity の ExMechGenevaInfo から、動きを変えずに移した）。
    /// 駆動（主軸）にピンの点 PointA を付けて一緒に回し、計算の空間の XY の面で、送られる側（従動）の中心からピンへの向きの角度だけ、
    /// 従動とピンを回す（ピンは PointA の位置へ）。
    /// </summary>
    public sealed class GenevaSolver
    {
        /// <summary>部品（IFrame）。drivenRoot＝従動の回転中心（無ければモデル）、pinRoot＝ピンの回転中心（無ければモデル）</summary>
        public sealed class Parts
        {
            public IFrame mainModel;
            public IFrame drivenRoot;
            public IFrame pinRoot;
            public IFrame workSpace;
        }

        private readonly Parts p;
        private readonly Func<string, IFrame> create;

        // ---- 基（ExMechInfo）の値。mainDir は呼ぶ側が入れ、moveDir・guideDir・sliderDir は Initialize が決める
        public Vector3 mainDir;
        public Vector3 moveDir;
        public Vector3 guideDir;
        public Vector3 sliderDir;
        public Vector3 nowPos;
        public Vector3 nowAngle;

        // ---- 機構の値
        public IFrame pntAObject;
        public IFrame calcSpace;
        public Quaternion mainOffsetRot;
        public float initDrivenOffset;
        public Vector3 initPosition;
        public Vector3 initDirvenAng;
        public Vector3 initSliderAng;

        public GenevaSolver(Parts parts, Func<string, IFrame> createFrame)
        {
            p = parts;
            create = createFrame;
        }

        /// <summary>初期化：ピンの点・計算の空間を作り、従動・ピンの回す軸と初めの角度を取る</summary>
        public void Initialize()
        {
            // 制御対象オブジェクトを作成
            pntAObject = create("PointA");
            pntAObject.parent = p.mainModel;
            pntAObject.position = p.pinRoot.position;

            //　主軸
            mainOffsetRot = p.mainModel.rotation;

            // 計算空間作成
            calcSpace = create("CalcSpace");
            calcSpace.parent = p.workSpace.parent;
            calcSpace.position = p.workSpace.position;
            calcSpace.localRotation = Quaternion.FromToRotation(p.mainModel.localRotation * Vector3.right,
                Vector3.Scale(pntAObject.localPosition - p.mainModel.localPosition, ExMechCommon.Mask(mainDir)).normalized) * p.mainModel.localRotation;
            moveDir = new Vector3(0, 0, 1);
            var forward = calcSpace.rotation * Vector3.forward;

            // 従動軸（回転を適用するroot基準）
            guideDir = p.drivenRoot.InverseTransformDirection(forward);
            initDrivenOffset = GetDriveAngle();
            initDirvenAng = p.drivenRoot.localEulerAngles;

            // スライダ軸（回転を適用するroot基準）
            sliderDir = p.pinRoot.InverseTransformDirection(forward);
            initSliderAng = p.pinRoot.localEulerAngles;

            // 初期位置
            initPosition = calcSpace.InverseTransformPoint(pntAObject.position);
        }

        /// <summary>従動・ピンを置く（主軸の角度から）</summary>
        public void Renew()
        {
            // 角度計算
            var th = GetDriveAngle() - initDrivenOffset;

            // 従動軸の計算（回転中心=root）
            p.drivenRoot.localEulerAngles = th * guideDir + Vector3.Scale(initDirvenAng, ExMechCommon.Mask(guideDir));

            // スライダ軸の計算（回転中心=root）
            p.pinRoot.position = pntAObject.position;
            p.pinRoot.localEulerAngles = th * sliderDir + Vector3.Scale(initSliderAng, ExMechCommon.Mask(sliderDir));

            // 座標更新
            nowPos = Vector3.Scale(calcSpace.InverseTransformPoint(pntAObject.position) - initPosition, new Vector3(-1, 1, 0));
            nowAngle = p.mainModel.localEulerAngles;
        }

        /// <summary>従動軸角度取得（計算の空間の XY の面で、従動の中心からピンへの向き。度）</summary>
        public float GetDriveAngle()
        {
            var moveMask = ExMechCommon.Mask(moveDir);
            var pntA = Vector3.Scale(calcSpace.InverseTransformPoint(pntAObject.position), moveMask);
            var pntG = pntA - Vector3.Scale(calcSpace.InverseTransformPoint(p.drivenRoot.position), moveMask);
            return Mathf.Atan2(pntG.y, pntG.x) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// 診断（2026-12-11。動きは変えない）：
        /// 回る軸：駆動側（主軸）と送られる側（従動軸）の今の軸が同じ向き（2° 以内）か、それぞれ何部位の純軸か。
        /// 試し：駆動側を 0→360° を 1° ずつ回し（setDrive＝主軸を初めから a° 回す）、renew（呼ぶ側の RenewPos）で置いて、
        /// 1 回転あたりの送りの角度・止まっている刻みの数を測る。終わったら初めに戻す（save が返す物を呼ぶ）
        /// </summary>
        public ExMechDiagResult Diagnose(Func<IReadOnlyList<(string part, Quaternion rot, bool pivot)>> frames, Action<float> setDrive, Action renew,
            Func<Action> save, Action<string> detail, Action<string> warn)
        {
            var restore = save();
            var total = 0f;
            var still = 0;
            var maxStep = 0f;
            try
            {
                setDrive(0f);
                var prev = GetDriveAngle();
                for (var i = 1; i <= 360; i++)
                {
                    setDrive(i);
                    renew();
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
                restore();
            }
            detail($"駆動 1 回転（1° ずつ 360 刻み）の試し：送りの角度 {total:0.0}°（溝の数はデータに無いので 360°÷溝の数 とは比べられない）、" +
                $"1° あたりの送り最大 {maxStep:0.0}°、止まっている刻み {still}/360（0 なら止まらずに回り続ける作り）、ピンが溝の中にあるか：溝の形のデータが無いので測れない");

            // 回る軸
            var fr = frames();
            var parts = fr.Select(f => f.part).Distinct().Count();
            var drive = p.mainModel.TransformDirection(mainDir).normalized;
            var driven = p.drivenRoot.TransformDirection(guideDir).normalized;
            var lDrive = AxisSearch.Label(fr, drive, out var cDrive);
            var lDriven = AxisSearch.Label(fr, driven, out var cDriven);
            var ang = Vector3.Angle(drive, driven);
            ang = Mathf.Min(ang, 180f - ang);
            detail($"駆動の軸＝{lDrive}（{cDrive}/{parts} 部位・ワールド {drive.ToString("F2")}）、送られる側の軸＝{lDriven}（{cDriven}/{parts} 部位・ワールド {driven.ToString("F2")}）、" +
                $"2 つの軸の角度 {ang:0.0}°（{(ang <= AxisSearch.SameAngle ? "同じ向き" : "同じ向きでない")}）");
            if (ang > AxisSearch.SameAngle)
            {
                warn($"駆動の軸と送られる側の軸が {ang:0.0}° ずれています（同じ向きのはず）");
            }
            if (Mathf.Abs(total) < 1f)
            {
                warn("駆動を 1 回転しても送られる側が回りません");
            }
            return new ExMechDiagResult { lo = 0f, hi = 360f, result = $"駆動の軸 {AxisSearch.WorldAxis(drive)}（{lDrive}）、1 回転の送り {total:0.0}°" };
        }
    }
}
