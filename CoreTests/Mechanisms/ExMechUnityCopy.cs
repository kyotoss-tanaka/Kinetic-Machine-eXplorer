using System.Collections.Generic;
using Mathf = Kmx.Core.Math3D.KMath;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 【仮・Core に移るまで】Unity の ExMechSliderCrankInfo・ExMechLeverInfo・ExMechGenevaInfo（refine-URP 73fdce7 の時点）の、
    /// Transform に頼らない計算だけの写し。中身は直さない（合わない所は知らせる）。Core に入ったら向け替えて消す。
    /// この 3 つは、初期化（モデルの頂点から一番遠い点・向きを探す GetModelFarPoint・GetMechDir、親の付け替え、localEulerAngles）も
    /// 動き（RenewPos）も Transform の上で組まれているので、機構を通す試験は Core の形（並行リンクの IParallelLinkRig のような口）が決まってから足す。
    /// 型だけ Core の Vec3・KMath にした。
    /// </summary>
    internal static class ExMechUnityCopy
    {
        /// <summary>ExMechInfo.SolveResult の写し</summary>
        public struct SolveResult
        {
            public bool valid;
            public List<float> theta;
            public float chosen;
            public string message;
        }

        /// <summary>ExMechInfo.NormalizeAngle の写し</summary>
        public static float NormalizeAngle(float angle)
        {
            var tmp = (angle + 360) % 360;
            return tmp > 180 ? tmp - 360 : tmp;
        }

        /// <summary>ExMechInfo.NormalizeRad の写し（−π &lt; a ≦ π）</summary>
        public static float NormalizeRad(float a)
        {
            a = (a + Mathf.PI) % (2f * Mathf.PI);
            if (a < 0) a += 2f * Mathf.PI;
            a -= Mathf.PI;
            return a;
        }

        // ───────── スライダークランク機構 ─────────

        /// <summary>
        /// SliderCrankInfo.InverseKinematics の写し（armL＝クランクの長さ、armM＝コンロッドの長さ。pos＝スライダーのピンの位置（計算の空間の 2 次元））。
        /// 答えの角度は度
        /// </summary>
        public static SolveResult SliderCrankInverse(float armL, float armM, Vector3 pos)
        {
            SolveResult res = new SolveResult();
            if (armL <= 0f || armM <= 0f)
            {
                res.valid = false;
                res.message = "r または l が正でない";
                return res;
            }

            float A = pos.x;
            float B = pos.y;
            float C = (pos.x * pos.x + pos.y * pos.y + armL * armL - armM * armM) / (2f * armL);

            float R = Mathf.Sqrt(A * A + B * B);
            const float EPS = 1e-6f;

            if (R <= EPS)
            {
                res.valid = false;
                res.message = "R が小さすぎて不安定（x,h が原点近傍）";
                return res;
            }

            float ratio = C / R;
            if (ratio > 1f + 1e-5f || ratio < -1f - 1e-5f)
            {
                res.valid = false;
                res.message = "物理的に解なし (|C| > R)";
                return res;
            }

            ratio = Mathf.Clamp(ratio, -1f, 1f);

            float alpha = Mathf.Atan2(B, A);
            float delta = Mathf.Acos(ratio);

            float theta1 = alpha + delta;
            float theta2 = alpha - delta;

            theta1 = NormalizeRad(theta1);
            theta2 = NormalizeRad(theta2);

            res.valid = true;
            res.theta = new();
            res.theta.Add(theta1 * Mathf.Rad2Deg);
            res.theta.Add(theta2 * Mathf.Rad2Deg);
            res.message = "ok";
            res.chosen = Mathf.Max(theta1, theta2) * Mathf.Rad2Deg;
            return res;
        }

        /// <summary>
        /// SliderCrankInfo.RenewPos の 2 次元の所（exModeChange でない時）の写し：クランクのピンのガイドの座標 pntAGuide から、
        /// スライダーのピンのガイドの座標（pntBGuidePos）と、届くか（solveOk）
        /// </summary>
        public static (float x, float y) SliderCrankPin(float armM, float yOffset, float pntAGuideX, float pntAGuideY, out bool solveOk)
        {
            var y = pntAGuideY - yOffset;
            solveOk = Mathf.Abs(y) <= armM * (1f + 1e-5f);
            var x = System.MathF.Sqrt(armM * armM - y * y);
            return (pntAGuideX + x, yOffset);
        }

        // ───────── レバー機構 ─────────

        /// <summary>
        /// ExMechLeverInfo.RenewPos（exModeChange でない時）の写し：スライダーの位置（ガイドの空間の座標）。
        /// pntAPos＝カムフォロアのガイドの空間の座標、pntAOffset＝その初め、sliderOffset＝スライダーの初め、guideDir＝ガイドの向き（ガイドの空間）
        /// </summary>
        public static Vector3 LeverSlider(Vector3 sliderOffset, Vector3 pntAPos, Vector3 pntAOffset, Vector3 guideDir) =>
            sliderOffset + Vector3.Scale(pntAPos - pntAOffset, guideDir);

        // ───────── ゼネバ機構 ─────────

        /// <summary>
        /// ExMechGenevaInfo.GetDriveAngle の写し：ピン（pntA）と送られる側の回転中心（guide）の計算の空間の座標から、
        /// 回転中心から見たピンの向きの角度（度）。moveMask＝面の 2 軸
        /// </summary>
        public static float GenevaDriveAngle(Vector3 pntAInCalc, Vector3 guideInCalc, Vector3 moveMask)
        {
            var pntA = Vector3.Scale(pntAInCalc, moveMask);
            var pntG = pntA - Vector3.Scale(guideInCalc, moveMask);
            return Mathf.Atan2(pntG.y, pntG.x) * Mathf.Rad2Deg;
        }
    }
}
