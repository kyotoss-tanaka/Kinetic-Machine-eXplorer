using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<Kmx.Core.Mechanisms.IFrame>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.Shared
{
    /// <summary>
    /// 選んだユニットの主軸を手で動かす（仮。動作の計算が Core に来たら置き換える）。KMX のマニュアル（GetManualAxes・ApplyManualNow）の写し（refine-URP 5e9ab01）：
    /// - 内部動作（MotionInternal）：値は動作設定の位置（直動 mm・回転 °）。見た目の位置＝moveDir ×（値 × 1 行目の向き ＋ 1 行目のオフセット）、
    ///   直動は ÷ 1000 を localPosition、回転は localEulerAngles に入れる。
    ///   範囲は KMXTool の可動範囲（useStroke）、無ければ回転は ±180°（と位置）、直動はタイムチャートの位置の幅。
    /// - 外部動作（MotionExternal）：値はタグの値（整数）。見た目の位置＝moveDir × 向き × 値 ÷ 倍率 ＋ moveDir × オフセット（直動は ÷ 1000）。範囲なし。
    /// 写していない所：可動範囲の推定（シリンダの型式・LM ガイド・拡張機構が解ける範囲。KMX の AppSettings.UseEstimatedStroke）、チャックの子、
    /// バケット・回り続ける軸（KMX でもマニュアルの外）。動作表・ロボット・リニアなどの種類と、モード変更の軸は動かさない（理由を出す）
    /// </summary>
    public sealed class MainAxisManual
    {
        public KmxUnitBuild.Unit Unit { get; }
        /// <summary>動かせるか（false の時は Reason に理由）</summary>
        public bool CanMove { get; private set; }
        public string Reason { get; private set; } = "";
        /// <summary>値の単位（"mm"・"°"・外部はタグの値で ""）</summary>
        public string UnitText { get; private set; } = "";
        public float Min { get; private set; } = float.NegativeInfinity;
        public float Max { get; private set; } = float.PositiveInfinity;
        /// <summary>範囲の出どころなどの説明（KMX のマニュアルの note と同じ作り）</summary>
        public string Note { get; private set; } = "";
        /// <summary>原点（動かす量 0＝モデルの姿勢のままになる値）</summary>
        public float Origin { get; private set; }
        /// <summary>外部動作の値は整数</summary>
        public bool Integer { get; private set; }
        /// <summary>今の値</summary>
        public float Value { get; private set; }

        readonly IFrame frame;
        readonly Vec3 moveDir;
        readonly bool isRotate;
        readonly UnitActionSetting s;

        MainAxisManual(KmxUnitBuild.Unit u, string reason)
        {
            Unit = u;
            Reason = reason;
        }

        MainAxisManual(KmxUnitBuild.Unit u, IFrame frame, Vec3 moveDir, bool isRotate)
        {
            Unit = u;
            this.frame = frame;
            this.moveDir = moveDir;
            this.isRotate = isRotate;
            s = u.action;
        }

        /// <summary>
        /// このユニットの主軸の手動。mechStatus：機構があるユニットの、つないだ様子（並行リンクは解けた時だけ null。
        /// ほかの機構・解けなかった時は画面に出す理由。動かさない）
        /// </summary>
        public static MainAxisManual For(KmxUnitBuild.Unit u, string mechStatus = null)
        {
            var s = u?.action;
            if (u == null) return null;
            if (s == null) return new MainAxisManual(u, "動作設定が無いので動きません");
            if (u.moveObject == null) return new MainAxisManual(u, "動作モデルが無いので動きません");
            if (u.ex != null && mechStatus != null) return new MainAxisManual(u, mechStatus);
            if (s.exModeChange) return new MainAxisManual(u, "出力側の値で動く設定（モード変更）なので、まだ動きません");
            if (!s.isInternal && !s.isExternal) return new MainAxisManual(u, $"この動作の種類（{KindName(s)}）は、まだ手で動かせません");
            // AxisMotionBase.RenewMoveDir：軸の向き（符号なし）。isRotate：モード 1・3
            var moveDir = s.axis switch { 0 => Vec3.right, 1 => Vec3.up, _ => Vec3.forward };
            var m = new MainAxisManual(u, u.moveObject, moveDir, s.mode == 1 || s.mode == 3);
            return s.isInternal ? m.InitInternal() : m.InitExternal();
        }

        static string KindName(UnitActionSetting s) =>
            s.file ? "動作表" : s.mode switch { 4 => "ロボット", 5 => "リニア", 6 => "平面モータ", 7 => "コンベア", 8 => "段替え", _ => $"モード {s.mode}" };

        // ───────── 内部動作（MotionInternal.GetManualAxes） ─────────

        UnitAction First => s.actions.Count > 0 ? s.actions[0] : null;
        int FirstDir => First == null || First.dir == 0 ? 1 : First.dir;
        float FirstOffset => First?.offset ?? 0f;

        MainAxisManual InitInternal()
        {
            if (s.actions.Count == 0) { Reason = "動作設定に動作の行が無いので動きません"; return this; }
            UnitText = isRotate ? "°" : "mm";
            float pmin = s.actions.Min(d => d.target), pmax = s.actions.Max(d => d.target);
            var names = new List<string>();
            var seen = new HashSet<float>();
            foreach (var d in s.actions)
                if (seen.Add(d.target)) names.Add($"{(string.IsNullOrEmpty(d.endName) ? "" : d.endName + " ")}{d.target:0.#}{UnitText}");
            float lo, hi;
            string range;
            if (TryStrokeRange(s, isRotate, out var a, out var b))
            {
                // 可動範囲（見た目の位置）→ 動作設定の位置
                float Back(float x) => ((isRotate ? x : x * 1000f) - FirstOffset) / FirstDir;
                var va = Back(a);
                var vb = Back(b);
                lo = Math.Min(va, vb);
                hi = Math.Max(va, vb);
                range = $"可動範囲 {lo:0.#}〜{hi:0.#}{UnitText}（KMXTool の値）";
            }
            else if (isRotate)
            {
                lo = Math.Min(-180f, pmin);
                hi = Math.Max(180f, pmax);
                range = $"範囲 {lo:0.#}〜{hi:0.#}{UnitText}（可動範囲なし）";
            }
            else
            {
                lo = pmin;
                hi = pmax;
                range = $"範囲 {lo:0.#}〜{hi:0.#}{UnitText}（タイムチャートの範囲）";
            }
            if (!(hi > lo))
            {
                lo = float.NegativeInfinity;
                hi = float.PositiveInfinity;
            }
            Min = lo;
            Max = hi;
            Note = $"{range}\n位置：{string.Join("・", names)}";
            Origin = PositionToManual(Vec3.zero);
            Value = PositionToManual(Current());
            CanMove = true;
            return this;
        }

        /// <summary>
        /// MotionInternal.TryStrokeRange のうち KMXTool の値（useStroke）の所：可動範囲を見た目の位置（直動は m、回転は °）にする。
        /// 推定（シリンダの型式など）は写していない
        /// </summary>
        public static bool TryStrokeRange(UnitActionSetting s, bool isRotate, out float min, out float max)
        {
            min = max = 0f;
            if (s == null || !s.useStroke || s.exModeChange) return false;
            var first = s.actions.Count > 0 ? s.actions[0] : null;
            var dir = first != null ? first.dir : (s.dir == 0 ? 1 : s.dir);
            var offset = first != null ? first.offset : s.offset;
            float Conv(float v)
            {
                var x = v * dir + offset;
                return isRotate ? x : x / 1000f;
            }
            var a = Conv(s.strokeMin);
            var b = Conv(s.strokeMax);
            min = Math.Min(a, b);
            max = Math.Max(a, b);
            return max > min;
        }

        /// <summary>見た目の位置（innerPosition と同じ表し方）</summary>
        Vec3 Current() => isRotate ? frame.localEulerAngles : frame.localPosition;

        /// <summary>MotionInternal.PositionToManual</summary>
        float PositionToManual(Vec3 p)
        {
            var c = Vec3.Dot(p, moveDir);
            c = isRotate ? DeltaAngle(c) : c * 1000f;
            var v = (c - FirstOffset) / FirstDir;
            return isRotate ? DeltaAngle(v) : v;
        }

        /// <summary>MotionInternal.ManualToPosition</summary>
        Vec3 ManualToPosition(float v)
        {
            var x = v * FirstDir + FirstOffset;
            return moveDir * (isRotate ? x : x / 1000f);
        }

        /// <summary>Unity の Mathf.DeltaAngle(0, a)：−180〜180</summary>
        static float DeltaAngle(float a)
        {
            var n = a - (float)Math.Floor(a / 360f) * 360f;
            return n > 180f ? n - 360f : n;
        }

        // ───────── 外部動作（MotionExternal） ─────────

        float Rate => s.rate == 0 ? 1000f : (float)s.rate;
        int SettingDir => s.dir == 0 ? 1 : s.dir;

        MainAxisManual InitExternal()
        {
            Integer = true;
            UnitText = "";
            Note = $"外部動作のタグの値（倍率 {Rate:0.###}）。範囲なし";
            Origin = (float)Math.Round(-s.offset / (isRotate ? 1f : 1000f) * Rate / SettingDir);
            // 今の見た目の位置から値を戻す（data＝moveDir × 向き × 値 ÷ 倍率 ＋ moveDir × オフセット）
            var c = Vec3.Dot(Current(), moveDir);
            if (isRotate) c = DeltaAngle(c);
            Value = (float)Math.Round((c - s.offset / (isRotate ? 1f : 1000f)) * Rate / SettingDir);
            CanMove = true;
            return this;
        }

        // ───────── 動かす ─────────

        /// <summary>値を入れて、見た目に当てる（範囲の中に収める。外部は整数）</summary>
        public void Set(float v)
        {
            if (!CanMove) return;
            v = Math.Clamp(v, Min, Max);
            if (Integer) v = (float)Math.Round(v);
            Value = v;
            Vec3 position;
            if (s.isInternal) position = ManualToPosition(v);
            else position = moveDir * (SettingDir * v / Rate) + moveDir * (s.offset / (isRotate ? 1f : 1000f));
            if (isRotate) frame.localEulerAngles = position;
            else frame.localPosition = position;
        }

        /// <summary>手で押している間の 1 秒あたりの動き（範囲があれば 4 秒で端から端まで。無ければ直動 50mm・回転 45°・外部は倍率の 50mm 分）</summary>
        public float Speed =>
            !float.IsInfinity(Min) && !float.IsInfinity(Max) ? (Max - Min) / 4f
            : s != null && s.isExternal ? Rate * (isRotate ? 45f : 0.05f)
            : isRotate ? 45f : 50f;
    }
}
