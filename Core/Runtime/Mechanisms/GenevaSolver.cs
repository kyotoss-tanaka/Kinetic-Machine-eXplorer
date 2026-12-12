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
        /// 試し（2026-12-12 直し）：駆動側を可動範囲（動作表の値を初めからの角度にした物。取れない時は 1 回転）で 0 から両端へ 1° ずつ回し
        /// （setDrive＝主軸を初めから a° 回す）、renew（呼ぶ側の RenewPos）で置いて、送られる側が回った角度・1° あたりの送り最大・止まっている刻みを測る。
        /// 前は 1 回転（0→360°）の送りの合計を見ていたが、この作りは従動の角度をピンの向きに結び付けているので、1 回転すると必ず元に戻り（合計 0）、
        /// 正しく動いていても NG になっていた。終わったら初めに戻す（save が返す物を呼ぶ）。
        /// rangeValues＝主軸の値（度）、initValue＝主軸の初めの角度（rangeValues と同じ測り方）
        /// </summary>
        public ExMechDiagResult Diagnose(IReadOnlyList<float> rangeValues, string rangeSource, float initValue,
            Func<IReadOnlyList<(string part, Quaternion rot, bool pivot)>> frames, Action<float> setDrive, Action renew,
            Func<Action> save, Action<string> detail, Action<string> warn)
        {
            // 可動範囲（初めからの角度）
            var lo = 0f;
            var hi = 0f;
            foreach (var v in rangeValues)
            {
                var a = Mathf.DeltaAngle(initValue, v);
                lo = Mathf.Min(lo, a);
                hi = Mathf.Max(hi, a);
            }
            var note = rangeSource;
            if (hi - lo <= 1e-3f)
            {
                lo = 0f;
                hi = 360f;
                note = "取れないので 1 回転" + (string.IsNullOrEmpty(rangeSource) ? "" : $"［{rangeSource}］");
            }

            var restore = save();
            var driven0 = p.drivenRoot.rotation;
            float DrivenAngle() => ExMechCommon.SignedAngleAbout(Quaternion.Inverse(driven0) * p.drivenRoot.rotation, guideDir);
            float feedLo = 0f, feedHi = 0f, maxStep = 0f;
            var still = 0;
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
                    var stepDeg = Mathf.Abs(end) / n;
                    setDrive(0f);
                    renew();
                    var prev = DrivenAngle();
                    var total = 0f;
                    for (var i = 1; i <= n; i++)
                    {
                        setDrive(end * i / n);
                        renew();
                        var now = DrivenAngle();
                        var d = Mathf.DeltaAngle(prev, now);
                        total += d;
                        maxStep = Mathf.Max(maxStep, Mathf.Abs(d) / stepDeg);
                        if (Mathf.Abs(d) < 0.05f * stepDeg)
                        {
                            still++;
                        }
                        steps++;
                        prev = now;
                    }
                    if (end == hi)
                    {
                        feedHi = total;
                    }
                    else
                    {
                        feedLo = total;
                    }
                }
            }
            finally
            {
                restore();
            }
            var feed = feedHi - feedLo;
            detail($"可動範囲 {lo:0.#}〜{hi:0.#}°（{note}）の試し（1° ずつ {steps} 刻み）：送られる側の回る角度 {feed:0.0}°（駆動 {lo:0.#}° で {feedLo:0.0}°・{hi:0.#}° で {feedHi:0.0}°）、" +
                $"1° あたりの送り最大 {maxStep:0.0}°、止まっている刻み {still}/{steps}、ピンが溝の中にあるか：溝の形のデータが無いので測れない");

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
            if (Mathf.Abs(feed) < 1f)
            {
                warn($"駆動を可動範囲 {lo:0.#}〜{hi:0.#}° で回しても送られる側が回りません");
            }
            return new ExMechDiagResult { lo = lo, hi = hi, result = $"駆動の軸 {AxisSearch.WorldAxis(drive)}（{lDrive}）、可動範囲 {lo:0.#}〜{hi:0.#}° の送り {feed:0.0}°" };
        }
    }
}
