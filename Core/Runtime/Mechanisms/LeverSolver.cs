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
    /// レバー機構の解き方（エンジンに依らない所。2026-12-12 Unity の ExMechLeverInfo から、動きを変えずに移した）。
    /// 主軸（レバー）にカムフォロアを付けて一緒に回し、スライダーはカムフォロアの動きのうちガイドの向きの分だけ動く（ガイドと直交の分は溝の中を滑る）。
    /// exModeChange の時はスライダーを動かさない（今の動き）。
    /// ExMechInfo の基の初期化（ガイドの空間・向き・pntAOffset・sliderOffset）は呼ぶ側が済ませて渡す。主軸の角度（nowAngle）は呼ぶ側の基の RenewPos が出す
    /// </summary>
    public sealed class LeverSolver
    {
        /// <summary>部品（IFrame）。followerRoot＝カムフォロアの回転中心（無ければモデル）</summary>
        public sealed class Parts
        {
            public IFrame mainRoot;
            public IFrame mainModel;
            public IFrame followerRoot;
            public IFrame sliderRoot;
            public IFrame sliderModel;
            public IFrame guideSpace;
        }

        private readonly Parts p;

        // ---- 基（ExMechInfo）の値
        public bool exModeChange;
        public Vector3 mainDir;
        public Vector3 guideDir;
        public Vector3 pntAOffset;
        public Vector3 sliderOffset;
        public Vector3 initExPos;

        public LeverSolver(Parts parts)
        {
            p = parts;
        }

        /// <summary>カムフォロアの、ガイドの空間の位置（ExMechInfo の pntAPos）</summary>
        public Vector3 PntAPos => p.guideSpace.InverseTransformPoint(p.followerRoot.position);

        /// <summary>カムフォロアの初めからの動き（ExMechInfo の movePos）</summary>
        public Vector3 movePos => PntAPos - pntAOffset;

        /// <summary>初期化（ExMechInfo の基の初期化の後）：カムフォロアの親を主軸に</summary>
        public void Initialize()
        {
            if (exModeChange)
            {
                initExPos = p.sliderModel.localPosition;
            }
            p.followerRoot.parent = p.mainModel;
        }

        /// <summary>スライダーを置く（基の RenewPos の後に呼ぶ）</summary>
        public void Renew()
        {
            if (!exModeChange)
            {
                p.sliderRoot.position = p.guideSpace.TransformPoint(sliderOffset + Vector3.Scale(movePos, guideDir));
            }
        }

        /// <summary>
        /// 診断（2026-12-11。動きは変えない）：主軸の角度を 0 から両端へ 1° ずつ刻み、renew（呼ぶ側の RenewPos）で置いて、
        /// 連結点（カムフォロア⇔スライダー）のずれ＝カムフォロアの動きとスライダーの動きの差、スライダーがガイドの線から外れる量、跳びを測る。
        /// 終わったら初めに戻す（save が返す物を呼ぶ）。exModeChange の時はスライダーが動かない（今の動き）ので試しなし（範囲は ±90° を返す）
        /// </summary>
        public ExMechDiagResult Diagnose(IReadOnlyList<float> rangeValues, string rangeSource, Func<IReadOnlyList<(string part, Quaternion rot, bool pivot)>> frames,
            Action renew, Func<Action> save, Action<string> detail, Action<string> warn)
        {
            var guideW = (p.guideSpace != null) ? p.guideSpace.TransformDirection(guideDir).normalized : Vector3.zero;
            var rangeText = "試しなし（exModeChange）";
            float recLo = -90f, recHi = 90f;
            if (exModeChange)
            {
                detail("exModeChange のため試しなし");
            }
            else
            {
                var initValue = ExMechCommon.SignedAngleAbout(p.mainRoot.localRotation, mainDir);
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
                    lo = -90f;
                    hi = 90f;
                    note = "取れないので ±90°" + (string.IsNullOrEmpty(rangeSource) ? "" : $"［{rangeSource}］");
                }
                recLo = lo;
                recHi = hi;
                var restore = save();
                var root0 = p.mainRoot.localRotation;
                var follower0 = p.followerRoot.position;
                var slider0 = p.sliderRoot.position;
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
                            p.mainRoot.localRotation = root0 * Quaternion.AngleAxis(a, mainDir.normalized);
                            renew();
                            // カムフォロアとスライダーの動きの差。ガイドの向きの成分は合うはず（ずれ）、
                            // ガイドと直交の成分は、カムフォロアが溝の中を滑る分（ずれではない）
                            var diff = (p.followerRoot.position - follower0) - (p.sliderRoot.position - slider0);
                            var dJ = guideW != Vector3.zero ? Mathf.Abs(Vector3.Dot(diff, guideW)) : diff.magnitude;
                            if (dJ > maxJ) { maxJ = dJ; atJ = a; }
                            var slide = guideW != Vector3.zero ? Vector3.ProjectOnPlane(diff, guideW).magnitude : 0f;
                            maxSlide = Mathf.Max(maxSlide, slide);
                            if (guideW != Vector3.zero)
                            {
                                var dG = Vector3.ProjectOnPlane(p.sliderRoot.position - slider0, guideW).magnitude;
                                if (dG > maxG) { maxG = dG; atG = a; }
                            }
                            var arm = Vector3.Distance(p.mainRoot.position, follower0);
                            var jS = Vector3.Distance(prev, p.sliderRoot.position);
                            if (jS > 3f * arm * Mathf.Deg2Rad * (Mathf.Abs(end) / n) + 0.001f)
                            {
                                jumps.Add($"スライダー {jS * 1000f:0.#}mm（{a:0.#}°）");
                            }
                            prev = p.sliderRoot.position;
                        }
                    }
                }
                finally
                {
                    restore();
                }
                rangeText = $"可動範囲 {lo:0.#}〜{hi:0.#}°・連結点のずれ最大 {maxJ * 1000f:0.00}mm";
                var text = $"可動範囲 {lo:0.#}〜{hi:0.#}° の試し（{note}・{steps} 刻み）：" +
                    $"連結点のずれ（カムフォロアとスライダーの、ガイドの向きの動きの差）最大 {maxJ * 1000f:0.00}mm（{atJ:0.#}°）、" +
                    $"溝の中を滑る量 最大 {maxSlide * 1000f:0.0}mm、" +
                    (guideW != Vector3.zero ? $"ガイドから {maxG * 1000f:0.00}mm（{atG:0.#}°）" : "ガイドなし") +
                    $"、跳び {ExMechCommon.JumpsText(jumps)}、解けない刻み なし（解く式なし）";
                if ((maxJ > 0.001f) || (maxG > 0.001f) || (jumps.Count > 0))
                {
                    warn(text);
                }
                else
                {
                    detail(text);
                }
            }

            // 回る軸
            var fr = frames();
            var total = fr.Select(f => f.part).Distinct().Count();
            var nowAxis = p.mainModel.TransformDirection(mainDir).normalized;
            var label = AxisSearch.Label(fr, nowAxis, out var count);
            var toGuide = guideW != Vector3.zero ? $"・スライダーの向きと {Vector3.Angle(nowAxis, guideW):0.0}°" : "";
            detail($"回る軸＝{label}（{count}/{total} 部位・ワールド {nowAxis.ToString("F2")}{toGuide}）／候補：" +
                string.Join("、", AxisSearch.CandidateLines(fr, nowAxis, 4)));
            return new ExMechDiagResult { lo = recLo, hi = recHi, result = $"回る軸 {AxisSearch.WorldAxis(nowAxis)}（{label}）、{rangeText}" };
        }
    }
}
