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
    /// スライダークランク機構の解き方（エンジンに依らない所。2026-12-12 Unity の SliderCrankInfo から、動きを変えずに移した）。
    /// クランク（主軸）を回すと、コンロッドを通してスライダーがガイドの上を動く。exModeChange の時は逆に、スライダーの位置からクランクの角度を解く。
    /// 部品の親子（主軸のモデルに付けた点 PointA・スライダーに付けた点 PointB・ガイドの空間・計算の空間）で動くので、部品は IFrame で持つ。
    /// ExMechInfo の基の初期化（ガイドの空間・向き・pntAOffset・sliderOffset・armL）は呼ぶ側が済ませて渡す
    /// </summary>
    public sealed class SliderCrankSolver
    {
        /// <summary>部品（IFrame）。mainRoot／rodRoot／sliderRoot は回転中心（無ければモデル）</summary>
        public sealed class Parts
        {
            public IFrame mainRoot;
            public IFrame mainModel;
            public IFrame rodRoot;
            public IFrame rodModel;
            public IFrame sliderRoot;
            public IFrame sliderModel;
            public IFrame guideSpace;
            public IFrame workSpace;
        }

        /// <summary>逆解の答え</summary>
        public struct SolveResult
        {
            /// <summary>実解が存在するか</summary>
            public bool valid;
            /// <summary>2 つの解（度）</summary>
            public float theta0;
            public float theta1;
            /// <summary>選んだ角度（度。大きい方）</summary>
            public float chosen;
            public string message;
        }

        private readonly Parts p;
        private readonly Func<string, IFrame> create;

        // ---- 基（ExMechInfo）の値。呼ぶ側が入れ、Initialize が書き換えた物は読み返す
        public bool exModeChange;
        public Vector3 mainDir;
        public Vector3 moveDir;
        public Vector3 guideDir;
        public float armL;
        public Vector3 pntAOffset;
        public Vector3 sliderOffset;
        public Vector3 initExPos;
        /// <summary>exModeChange の時のスライダーの動き（m。x+y+z を使う）</summary>
        public Vector3 moveExPos;
        public Vector3 nowPos;
        public Vector3 nowAngle;
        public bool solveOk = true;

        // ---- 機構の値
        public bool modeB = false;
        public float armM;
        public Vector3 rodDir;
        public IFrame pntAObject;
        public IFrame pntBObject;
        public IFrame pntFarObject;
        public IFrame calcSpace;
        public Vector3 pntBOffset;
        public Quaternion rotation = new Quaternion();
        public float yOffset;
        /// <summary>ガイドの面の 2 次元（x・y。z は 0）</summary>
        public Vector3 pntBGuidePos;
        public Vector3 pntBGuideOffset;
        public Quaternion initRotRotation;
        public float initMainAngleOffset;
        public float initSliderOffset;
        public float initSliderZeroX;

        private Vector3 MainMask => ExMechCommon.Mask(mainDir);
        private Vector3 MoveMask => ExMechCommon.Mask(moveDir);

        public SliderCrankSolver(Parts parts, Func<string, IFrame> createFrame)
        {
            p = parts;
            create = createFrame;
        }

        /// <summary>スライダーの動き（ガイドの空間）</summary>
        public Vector3 movePos => Quaternion.Inverse(rotation) * new Vector3((pntBGuidePos - pntBGuideOffset).x, 0, 0);

        private Vector3 PntAGuidePos
        {
            get
            {
                var pos = rotation * p.guideSpace.InverseTransformPoint(pntAObject.position);
                return new Vector3(pos.x, pos.y, 0);
            }
        }

        /// <summary>初期化（ExMechInfo の基の初期化の後）。点・計算の空間を作り、コンロッドの親をガイドの空間にする</summary>
        public void Initialize()
        {
            if (exModeChange)
            {
                initExPos = p.sliderModel.localPosition;
            }

            // 一旦コンロッドの一番遠いオブジェクト取得
            var farPnt = ExMechCommon.FarPoint(p.rodModel, ref pntFarObject, new Vector3(1, 1, 0));
            var rodMax = Mathf.Max(Mathf.Abs(farPnt.x), Mathf.Abs(farPnt.y));
            rodDir = new Vector3(
                rodMax == Mathf.Abs(farPnt.x) ? 1 : 0,
                rodMax == Mathf.Abs(farPnt.y) ? 1 : 0,
                rodMax == Mathf.Abs(farPnt.z) ? 1 : 0);
            // 伸びてる方向がわかったので再度取得
            farPnt = ExMechCommon.FarPoint(p.rodModel, ref pntFarObject, rodDir);
            var pos = p.rodModel.TransformPoint(farPnt);
            pntBOffset = p.guideSpace.InverseTransformPoint(pos);

            // コンロッドの主軸側判定
            var tmpA = Vector3.Scale(p.mainModel.InverseTransformPoint(p.rodRoot.position), MainMask);
            var tmpB = Vector3.Scale(p.mainModel.InverseTransformPoint(pntFarObject.position), MainMask);

            // 制御対象オブジェクトを作成
            pntAObject = create("PointA");
            pntBObject = create("PointB");

            // コンロッドの根元がどちら側かチェック(主軸の軸上にいるか)
            if (CheckRod(tmpA, tmpB))
            {
                // AとB入れ替え
                armL = Vector3.Distance(Vector3.zero, tmpB);
                modeB = true;
                pntBOffset = pntAOffset;
                pntAOffset = p.guideSpace.InverseTransformPoint(pos);
                pntAObject.position = pntFarObject.position;
                pntAObject.eulerAngles = pntFarObject.eulerAngles;
                pntBObject.position = p.rodRoot.position;
            }
            else
            {
                pntAObject.position = p.rodRoot.position;
                pntAObject.eulerAngles = p.rodModel.eulerAngles;
                pntBObject.position = pntFarObject.position;
            }
            pntAObject.parent = p.mainModel;
            pntBObject.parent = p.sliderModel;

            // コンロッドの親設定
            p.rodRoot.parent = p.guideSpace;

            // コンロッドの方向取得（回転を適用するroot基準の座標系で取る）
            var moveMask = MoveMask;
            var conA = p.rodRoot.InverseTransformPoint(p.guideSpace.TransformPoint(Vector3.Scale(pntAOffset, moveMask)));
            var conB = p.rodRoot.InverseTransformPoint(p.guideSpace.TransformPoint(Vector3.Scale(pntBOffset, moveMask)));
            var conAB = conB - conA;
            armM = Mathf.Max(Mathf.Abs(conAB.x), Mathf.Max(Mathf.Abs(conAB.y), Mathf.Abs(conAB.z)));
            if (armM == conAB.x)
            {
                rodDir = conAB.x < 0 ? Vector3.left : Vector3.right;
            }
            else if (armM == conAB.y)
            {
                rodDir = conAB.y < 0 ? Vector3.up : Vector3.down;
            }
            else
            {
                rodDir = conAB.z < 0 ? Vector3.forward : Vector3.back;
            }
            // 初期姿勢（回転を適用するroot基準）
            initRotRotation = Quaternion.Euler(Vector3.Scale(p.rodRoot.localEulerAngles, rodDir));

            // ガイド基準に変更
            var pntA = Vector3.Scale(pntAOffset, moveMask);
            var pntB = Vector3.Scale(pntBOffset, moveMask);

            // ガイドの方向別処理
            if ((guideDir == Vector3.right) || (guideDir == Vector3.left))
            {
                // ガイドがX方向
                // マイナス方向判定
                var xminus = (pntB - pntA).x < 0 ? 1 : 0;
                if ((moveDir == Vector3.forward) || (moveDir == Vector3.back))
                {
                    // 回転軸がZ
                    var yminus = pntA.y < 0 ? 1 : 0;
                    rotation = Quaternion.Euler(xminus != yminus ? 180 : 0, 0, xminus * 180);
                }
                else if ((moveDir == Vector3.up) || (moveDir == Vector3.down))
                {
                    // 回転軸がY
                    var yminus = pntA.z < 0 ? 1 : 0;
                    rotation = Quaternion.Euler((xminus != yminus ? 180 : 0) + 90, xminus * 180, 0);
                }
            }
            else if ((guideDir == Vector3.up) || (guideDir == Vector3.down))
            {
                // ガイドがY方向
                var xminus = (pntB - pntA).y < 0 ? 1 : 0;
                if ((moveDir == Vector3.forward) || (moveDir == Vector3.back))
                {
                    // 回転軸がZ（回転は入れていない。もとのまま）
                }
                else if ((moveDir == Vector3.right) || (moveDir == Vector3.left))
                {
                    // 回転軸がX
                    var yminus = pntA.z < 0 ? 1 : 0;
                    rotation = Quaternion.Euler(xminus * 180 + 90, xminus != yminus ? 180 : 0, -90);
                }
            }
            else
            {
                // ガイドがZ方向（回転は入れていない。もとのまま）
            }
            var tmp = rotation * pntB;
            yOffset = tmp.y;
            pntBGuideOffset = new Vector3(tmp.x, tmp.y, 0);
            // 計算空間（原点=主軸の回転中心）
            calcSpace = create("CalcSpace");
            calcSpace.parent = p.workSpace.parent;
            calcSpace.position = p.mainRoot.position;
            calcSpace.localRotation = p.guideSpace.localRotation * rotation;
            calcSpace.localScale = new Vector3(1, 1, 1);
            if (exModeChange)
            {
                // 計算空間へ移動
                p.mainRoot.parent = calcSpace;
                sliderOffset = calcSpace.InverseTransformPoint(p.sliderRoot.position);
            }
            // スライダ初期位置
            initSliderZeroX = Mathf.Sqrt(armM * armM - (armL - yOffset) * (armL - yOffset));
            initSliderOffset = initSliderZeroX - pntBGuideOffset.x;
            // 主軸の初期角度（回転を適用するroot基準）
            var initMainAngle = (Quaternion.Inverse(calcSpace.rotation) * p.mainRoot.rotation).eulerAngles.z;
            // 初回の逆解
            var result = InverseKinematics(new Vector3(pntBGuideOffset.x, yOffset, 0));
            var th = result.theta0 > result.theta1 ? result.theta0 : result.theta1;
            initMainAngleOffset = th - initMainAngle;
            // 初期値
            nowPos.y = yOffset;
            nowPos.z = 0;
            nowAngle.x = 0;
            nowAngle.y = 0;
        }

        /// <summary>位置更新（クランクの角度、exModeChange の時は moveExPos から、スライダー・コンロッド（と exModeChange の時はクランク）を置く）</summary>
        public void Renew()
        {
            solveOk = true;
            if (exModeChange)
            {
                // スライダ位置計算
                var m = moveExPos.x + moveExPos.y + moveExPos.z;
                var move = new Vector3(m + initSliderOffset, 0, 0);
                p.sliderRoot.position = calcSpace.TransformPoint(sliderOffset + move);
                // 逆解
                var result = InverseKinematics(new Vector3(initSliderZeroX + m, yOffset, 0));
                solveOk = result.valid;
                if (result.valid)
                {
                    var th = result.theta0 > result.theta1 ? result.theta0 : result.theta1;
                    p.mainRoot.localEulerAngles = new Vector3(0, 0, th - initMainAngleOffset);
                }
                // スライダ位置
                nowPos.x = m;
            }
            else
            {
                // 2次元で計算
                var y = PntAGuidePos.y - yOffset;
                // コンロッドがガイドに届かない（|y| > コンロッド長）と解が無い
                solveOk = Mathf.Abs(y) <= armM * (1f + 1e-5f);
                var x = Mathf.Sqrt(armM * armM - y * y);
                pntBGuidePos = new Vector3(PntAGuidePos.x + x, yOffset, 0);
                // スライダの位置
                p.sliderRoot.position = p.guideSpace.TransformPoint(sliderOffset + Vector3.Scale(movePos, guideDir));
                nowPos.x = x - initSliderOffset;
            }
            // コンロッド端の取得
            var moveMask = MoveMask;
            var posA = Vector3.Scale(p.guideSpace.InverseTransformPoint(pntAObject.position), moveMask);
            var posB = Vector3.Scale(p.guideSpace.InverseTransformPoint(pntBObject.position), moveMask);
            // コンロッドの根元（modeB の時は B 側）と向き
            p.rodRoot.position = modeB ? pntBObject.position : pntAObject.position;
            p.rodRoot.localRotation = Quaternion.FromToRotation(rodDir, posA - posB) * Quaternion.Inverse(initRotRotation);
            // 角度と座標取得
            nowAngle.z = ExMechCommon.NormalizeAngle(90 - (Quaternion.Inverse(calcSpace.rotation) * p.mainRoot.rotation).eulerAngles.z - initMainAngleOffset);
        }

        /// <summary>逆解を解く（pos＝計算空間の x・y）</summary>
        public SolveResult InverseKinematics(Vector3 pos)
        {
            var res = new SolveResult();
            // 基本検査
            if (armL <= 0f || armM <= 0f)
            {
                res.valid = false;
                res.message = "r または l が正でない";
                return res;
            }

            var A = pos.x;
            var B = pos.y;
            var C = (pos.x * pos.x + pos.y * pos.y + armL * armL - armM * armM) / (2f * armL);

            var R = Mathf.Sqrt(A * A + B * B);
            const float EPS = 1e-6f;

            if (R <= EPS)
            {
                // R が0に近い = (x,h) が (0,0) に非常に近い（稀）。A と B が小さく解の安定性が悪い
                res.valid = false;
                res.message = "R が小さすぎて不安定（x,h が原点近傍）";
                return res;
            }

            var ratio = C / R;
            // 数値誤差で +-1 を少し超える可能性があるためクランプ
            if (ratio > 1f + 1e-5f || ratio < -1f - 1e-5f)
            {
                res.valid = false;
                res.message = "物理的に解なし (|C| > R)";
                return res;
            }

            ratio = Mathf.Clamp(ratio, -1f, 1f);

            var alpha = Mathf.Atan2(B, A); // 基準角
            var delta = Mathf.Acos(ratio); // 0..π

            // 二つの解（-π..π に正規化）
            var theta1 = ExMechCommon.NormalizeRad(alpha + delta);
            var theta2 = ExMechCommon.NormalizeRad(alpha - delta);

            res.valid = true;
            res.theta0 = theta1 * Mathf.Rad2Deg;
            res.theta1 = theta2 * Mathf.Rad2Deg;
            res.message = "ok";
            // chosen：Initialize・Renew と同じく大きい方の角度（前回の角度は使わない。
            // 前回に近い方を選ぶと、処理落ちで大きく動いた時にもう一方の組み方へ入れ替わって戻らない）
            res.chosen = Mathf.Max(theta1, theta2) * Mathf.Rad2Deg;
            return res;
        }

        /// <summary>根元がBかチェック</summary>
        public static bool CheckRod(Vector3 a, Vector3 b)
        {
            var minA = new[] { Math.Abs(a.x + a.y), Math.Abs(a.x + a.z), Math.Abs(a.y + a.z) }.Min();
            var minB = new[] { Math.Abs(b.x + b.y), Math.Abs(b.x + b.z), Math.Abs(b.y + b.z) }.Min();
            return minA > minB;
        }

        /// <summary>
        /// 診断（2026-12-11。動きは変えない）：入力（クランクの角度、exModeChange の時はスライダーの位置）を 0 から両端へ刻み、今の Renew で各部を置いて、
        /// クランク側・スライダー側の連結点のずれ、スライダーがガイドの線から外れる量、跳び、解けない刻みを測る。終わったら初めに戻す（save が返す物を呼ぶ）。
        /// あわせて回る軸の候補（クランク・コンロッド）と、スライダーの動く向きとの角度を出す。
        /// rangeValues＝主軸の値（度 または m）、frames＝クランク・コンロッドのモデルと回転中心の部品の回転（試しの後に読む）
        /// </summary>
        public ExMechDiagResult Diagnose(IReadOnlyList<float> rangeValues, string rangeSource, Func<IReadOnlyList<(string part, Quaternion rot, bool pivot)>> frames,
            Func<Action> save, Action<string> detail, Action<string> warn)
        {
            var mm = exModeChange;
            // 入力の範囲（初めからの量。度 または m）
            var initValue = mm ? (initExPos.x + initExPos.y + initExPos.z) : ExMechCommon.SignedAngleAbout(p.mainRoot.localRotation, mainDir);
            var lo = 0f;
            var hi = 0f;
            foreach (var v in rangeValues)
            {
                var a = mm ? v - initValue : Mathf.DeltaAngle(initValue, v);
                lo = Mathf.Min(lo, a);
                hi = Mathf.Max(hi, a);
            }
            string note;
            if (hi - lo > (mm ? 1e-5f : 1e-3f))
            {
                note = rangeSource;
            }
            else
            {
                var r = mm ? armL : 180f;
                lo = -r;
                hi = r;
                note = (mm ? $"取れないのでクランク半径の ±{r * 1000f:0.#}mm" : "取れないので ±180°") + (string.IsNullOrEmpty(rangeSource) ? "" : $"［{rangeSource}］");
            }
            var step = mm ? 0.001f : 1f;
            var unit = mm ? "mm" : "°";
            float Show(float x) => mm ? x * 1000f : x;

            var guideW = (p.guideSpace != null) ? p.guideSpace.TransformDirection(guideDir).normalized : Vector3.zero;
            var restore = save();
            var mainRoot0 = p.mainRoot.localRotation;
            var slider0 = p.sliderRoot.position;
            IFrame EndA() => modeB ? pntFarObject : p.rodRoot;
            IFrame EndB() => modeB ? p.rodRoot : pntFarObject;
            float maxA = 0f, atA = 0f, maxB = 0f, atB = 0f, maxG = 0f, atG = 0f;
            var jumps = new List<string>();
            var unsolved = new List<float>();
            var steps = 0;
            try
            {
                foreach (var end in new[] { hi, lo })
                {
                    if (Mathf.Abs(end) < 1e-6f)
                    {
                        continue;
                    }
                    var n = Mathf.Min(Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(end) / step)), 2000);
                    Quaternion? prevRod = null;
                    Quaternion? prevCrank = null;
                    Vector3? prevSlider = null;
                    for (var i = 0; i <= n; i++)
                    {
                        var a = end * i / n;
                        if (mm)
                        {
                            moveExPos = new Vector3(a, 0, 0);
                        }
                        else
                        {
                            p.mainRoot.localRotation = mainRoot0 * Quaternion.AngleAxis(a, mainDir.normalized);
                        }
                        solveOk = true;
                        Renew();
                        if (i == 0)
                        {
                            prevRod = p.rodRoot.rotation;
                            prevCrank = p.mainRoot.rotation;
                            prevSlider = p.sliderRoot.position;
                            continue;
                        }
                        steps++;
                        if (!solveOk)
                        {
                            unsolved.Add(Show(a));
                        }
                        var dA = Vector3.Distance(pntAObject.position, EndA().position);
                        if (dA > maxA) { maxA = dA; atA = a; }
                        var dB = Vector3.Distance(pntBObject.position, EndB().position);
                        if (dB > maxB) { maxB = dB; atB = a; }
                        if (guideW != Vector3.zero)
                        {
                            var dG = Vector3.ProjectOnPlane(p.sliderRoot.position - slider0, guideW).magnitude;
                            if (dG > maxG) { maxG = dG; atG = a; }
                        }
                        var jRod = Quaternion.Angle(prevRod.Value, p.rodRoot.rotation);
                        if (jRod > 10f)
                        {
                            jumps.Add($"コンロッド {jRod:0.#}°（{Show(a):0.#}{unit}）");
                        }
                        if (mm)
                        {
                            var jCrank = Quaternion.Angle(prevCrank.Value, p.mainRoot.rotation);
                            if (jCrank > 10f)
                            {
                                jumps.Add($"クランク {jCrank:0.#}°（{Show(a):0.#}{unit}）");
                            }
                        }
                        else
                        {
                            // 1° でスライダーが動くのは、多くてもクランク半径×(1° を rad) の 3 倍
                            var jS = Vector3.Distance(prevSlider.Value, p.sliderRoot.position);
                            if (jS > 3f * armL * step * Mathf.Deg2Rad + 0.001f)
                            {
                                jumps.Add($"スライダー {jS * 1000f:0.#}mm（{a:0.#}°）");
                            }
                        }
                        prevRod = p.rodRoot.rotation;
                        prevCrank = p.mainRoot.rotation;
                        prevSlider = p.sliderRoot.position;
                    }
                }
            }
            finally
            {
                restore();
                solveOk = true;
            }
            var rangeText = $"可動範囲 {Show(lo):0.#}〜{Show(hi):0.#}{unit}・ずれ最大 {Mathf.Max(maxA, maxB) * 1000f:0.00}mm";
            var text = $"可動範囲 {Show(lo):0.#}〜{Show(hi):0.#}{unit} の試し（{note}・{steps} 刻み）：" +
                $"クランク側のずれ最大 {maxA * 1000f:0.00}mm（{Show(atA):0.#}{unit}）、スライダー側 {maxB * 1000f:0.00}mm（{Show(atB):0.#}{unit}）、" +
                (guideW != Vector3.zero ? $"ガイドから {maxG * 1000f:0.00}mm（{Show(atG):0.#}{unit}）" : "ガイドなし") +
                $"、跳び {ExMechCommon.JumpsText(jumps)}" +
                $"、解けない刻み {(unsolved.Count == 0 ? "なし" : $"{unsolved.Count}（{unsolved.Min():0.#}〜{unsolved.Max():0.#}{unit}）")}";
            if ((maxA > 0.001f) || (maxB > 0.001f) || (maxG > 0.001f) || (jumps.Count > 0) || (unsolved.Count > 0))
            {
                warn(text);
            }
            else
            {
                detail(text);
            }

            // 回る軸
            var fr = frames();
            var total = fr.Select(f => f.part).Distinct().Count();
            var nowAxis = p.mainModel.TransformDirection(mainDir).normalized;
            var label = AxisSearch.Label(fr, nowAxis, out var count);
            var toGuide = guideW != Vector3.zero ? $"・スライダーの向きと {Vector3.Angle(nowAxis, guideW):0.0}°" : "";
            detail($"回る軸＝{label}（{count}/{total} 部位・ワールド {nowAxis.ToString("F2")}{toGuide}）／候補：" +
                string.Join("、", AxisSearch.CandidateLines(fr, nowAxis, 4)));
            return new ExMechDiagResult { lo = lo, hi = hi, result = $"回る軸 {AxisSearch.WorldAxis(nowAxis)}（{label}）、{rangeText}" };
        }
    }
}
