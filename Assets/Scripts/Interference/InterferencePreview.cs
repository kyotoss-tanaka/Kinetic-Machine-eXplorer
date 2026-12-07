using System;
using UnityEngine;

namespace KMX.Interference
{
    /// <summary>
    /// 結果の表の行から、その姿勢を見せる（全体の時間は止める。履歴の表示と同じく Time.timeScale = 0）。
    /// - 1 周の干渉：その時刻（すき間が一番小さい時刻）の姿勢を、全部の軸に当てる（1 ms ごとの姿勢と同じ作り方）。
    /// - 動作範囲：その組の 2 つの軸を、当たる範囲の端から端まで行き来させる（ほかの軸は止めたまま）。
    /// 凸包の色は表示している姿勢でその場で判定されるので、どこが当たるかがそのまま見える。
    /// やめる時は元の姿勢に戻し、止めていた時間を内部処理の時刻に入れずに続きから動かす
    /// </summary>
    public partial class InterferenceMonitor
    {
        /// <summary>行き来の片道の秒数</summary>
        private const float PreviewSweepSec = 2f;

        /// <summary>0：見せていない 1：1 周の時刻 2：動作範囲</summary>
        private int previewMode;
        private float previewSavedScale = 1f;
        private ValueAxis previewA, previewB;
        private float previewA0, previewA1, previewB0, previewB1;
        private float previewStart;
        private string previewLabel;

        /// <summary>結果の表から姿勢を見せているか</summary>
        public bool IsPreviewing => previewMode != 0;

        /// <summary>見せている物の説明（表の上に出す）</summary>
        public string PreviewText { get; private set; } = "";

        /// <summary>見せている行の鍵（表で選んだ行の色を変えるため）</summary>
        public object PreviewKey { get; private set; }

        /// <summary>1 周の中の時刻 ms の姿勢を見せる</summary>
        public void PreviewTime(long ms, string label, object key)
        {
            if (!IsReady || (drivers.Count == 0) || (CycleMs <= 0))
            {
                return;
            }
            BeginPreview();
            RestoreAll();
            var t = ((ms % CycleMs) + CycleMs) % CycleMs;
            ApplyAll(t);
            Physics.SyncTransforms();
            previewMode = 1;
            PreviewKey = key;
            PreviewText = $"表示中：1 周の {t} ms（{label}）。全体の時間は止めています";
        }

        /// <summary>動作範囲の行の、2 つの軸を当たる範囲の端から端まで行き来させる</summary>
        public void PreviewRange(PotentialPair p, RangeRegion r, object key)
        {
            if (!IsReady || (p == null) || (r == null) || !linkAxis.TryGetValue(p.A, out var a))
            {
                return;
            }
            ValueAxis b = null;
            if (p.HasB)
            {
                linkAxis.TryGetValue(p.B, out b);
            }
            BeginPreview();
            RestoreAll();
            previewA = a;
            previewB = b;
            previewA0 = FromDisplay(a, r.A0);
            previewA1 = FromDisplay(a, r.A1);
            if (b != null)
            {
                previewB0 = FromDisplay(b, r.B0);
                previewB1 = FromDisplay(b, r.B1);
            }
            previewStart = Time.unscaledTime;
            previewMode = 2;
            PreviewKey = key;
            previewLabel = $"{p.A.Name} {RangeText(r.A0, r.A1, p.UnitA)}" + ((b != null) ? $" × {p.B.Name} {RangeText(r.B0, r.B1, p.UnitB)}" : "");
            UpdatePreview();
        }

        /// <summary>見せるのをやめて元の姿勢に戻し、続きから動かす</summary>
        public void EndPreview()
        {
            EndPreview(true);
        }

        private void EndPreview(bool restore)
        {
            if (previewMode == 0)
            {
                return;
            }
            if (restore)
            {
                RestoreAll();
                Physics.SyncTransforms();
            }
            previewMode = 0;
            previewA = null;
            previewB = null;
            PreviewKey = null;
            PreviewText = "";
            Time.timeScale = previewSavedScale;
            // 止めている間の経過時間を内部処理の時刻に入れない
            FindAnyObjectByType<ComInner>()?.ResyncClock();
        }

        private void BeginPreview()
        {
            if (previewMode != 0)
            {
                return;
            }
            // 履歴の表示中ならやめてから（どちらも時間を止めて姿勢を当てるので、重ねない）
            var h = HistoryRecorder.Instance;
            if ((h != null) && h.IsViewing)
            {
                h.ExitView();
            }
            previewSavedScale = (Time.timeScale > 0f) ? Time.timeScale : 1f;
            Time.timeScale = 0f;
        }

        /// <summary>動作範囲を見せている時、毎フレーム 2 つの軸を動かす（時間は止めているので実時間で）</summary>
        private void UpdatePreview()
        {
            if (previewMode != 2)
            {
                return;
            }
            var k = Mathf.PingPong((Time.unscaledTime - previewStart) / PreviewSweepSec, 1f);
            var va = Mathf.Lerp(previewA0, previewA1, k);
            previewA.ApplyValue(va);
            var text = $"{previewA.Name} {previewA.Display(va):0.#} {previewA.Unit}";
            if (previewB != null)
            {
                var vb = Mathf.Lerp(previewB0, previewB1, k);
                previewB.ApplyValue(vb);
                text += $"・{previewB.Name} {previewB.Display(vb):0.#} {previewB.Unit}";
            }
            stamp++;
            Physics.SyncTransforms();
            PreviewText = $"表示中：{previewLabel} を端から端まで（今 {text}）。ほかの軸と全体の時間は止めています";
        }

        /// <summary>表の単位（直動 mm・回転 °）→ 軸の値（直動 m・回転 °）</summary>
        private static float FromDisplay(ValueAxis ax, float v) => ax.Rotary ? v : v / 1000f;
    }
}
