using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;

namespace Kmx.Core.Motion
{
    /// <summary>動作表の点 1 つ（時刻 ms・値。値は倍率を掛けた物。Datas の ActionTableInfo.json の time・value）</summary>
    public struct TablePoint
    {
        public decimal time;
        public decimal value;

        public TablePoint(decimal time, decimal value)
        {
            this.time = time;
            this.value = value;
        }
    }

    /// <summary>
    /// 動作表で動かす軸の計算（エンジンに依らない所。2026-12-12 Unity の MotionActionTable から、動きを変えずに移した）。
    /// 1 サイクルの中の時刻で表の点の間を直線でつなぎ、位置＝(値 ÷ 倍率 ＋ オフセット) × 向き を、動かす物のローカルの
    /// moveDir の向きに置く（直動はローカルの位置 m、回転はローカルのオイラー角 °）。
    /// 動かす物に書くのは呼ぶ側（Unity は moveObject の localPosition／localEulerAngles）
    /// </summary>
    public sealed class ActionTable
    {
        /// <summary>表の点（時刻の順。同じ時刻は元の順のまま）</summary>
        public readonly List<TablePoint> points;

        /// <summary>倍率（設定の rate。0 の時は 1000 とみなす）</summary>
        public readonly float rate;

        /// <summary>オフセット（直動は m、回転は °。設定の offset は直動 mm）</summary>
        public readonly float offset;

        /// <summary>向き（設定の dir。±1）</summary>
        public readonly int dir;

        /// <summary>動かす向き（ローカル。X/Y/Z の単位ベクトル）</summary>
        public readonly Vec3 moveDir;

        /// <summary>回転か（false は直動）</summary>
        public readonly bool isRotate;

        /// <summary>設定の 1 サイクルの長さ [ms]（0 なら 1000 とみなす）</summary>
        public readonly int cycleSetting;

        /// <param name="points">表の点（並べ替える前でよい。時刻の順に並べ替える）</param>
        /// <param name="rate">設定の rate</param>
        /// <param name="offset">設定の offset（直動 mm・回転 °）</param>
        public ActionTable(IEnumerable<TablePoint> points, int rate, int offset, int dir, Vec3 moveDir, bool isRotate, int cycle)
        {
            this.points = (points ?? Enumerable.Empty<TablePoint>()).OrderBy(d => d.time).ToList();
            this.rate = rate;
            this.offset = isRotate ? offset : offset / 1000f;
            this.dir = dir;
            this.moveDir = moveDir;
            this.isRotate = isRotate;
            cycleSetting = cycle;
        }

        /// <summary>表を持っているか</summary>
        public bool HasTable => points.Count > 0;

        /// <summary>1 サイクルの長さ [ms]（0 の時は 1000）</summary>
        public int Cycle => cycleSetting == 0 ? 1000 : cycleSetting;

        /// <summary>
        /// 表の点の間隔 [ms]（間隔の中央値。同じ時刻の点は除く）。
        /// 点の間を直線でつなぐので、速度は点ごとに折れる（加速度を出す時は、この幅でならす）
        /// </summary>
        public int StepMs
        {
            get
            {
                if (points.Count < 2)
                {
                    return 1;
                }
                var gaps = new List<decimal>();
                for (var i = 1; i < points.Count; i++)
                {
                    var g = points[i].time - points[i - 1].time;
                    if (g > 0)
                    {
                        gaps.Add(g);
                    }
                }
                if (gaps.Count == 0)
                {
                    return 1;
                }
                gaps.Sort();
                return System.Math.Max(1, (int)System.Math.Round(gaps[gaps.Count / 2]));
            }
        }

        /// <summary>
        /// 時刻 t を挟む点を探す（Unity の CommonFunction.FindActionSpan と同じ）。index＝前回の探索位置（呼ぶごとに進める・戻す）。
        /// before＝time ≦ t の最後の点、after＝time ≧ t の最初の点（同じ時刻が並ぶ時は先頭）。無ければ −1
        /// </summary>
        public static void FindSpan(IReadOnlyList<TablePoint> datas, decimal t, ref int index, out int before, out int after)
        {
            before = -1;
            after = -1;
            var count = datas.Count;
            if (count == 0)
            {
                return;
            }
            if (index >= count)
            {
                index = count - 1;
            }
            while ((index + 1 < count) && (datas[index + 1].time <= t))
            {
                index++;
            }
            while ((index >= 0) && (datas[index].time > t))
            {
                index--;
            }
            before = index;
            var next = index + 1;
            if ((index >= 0) && (datas[index].time == t))
            {
                next = index;
                while ((next > 0) && (datas[next - 1].time == t))
                {
                    next--;
                }
            }
            after = (next < count) ? next : -1;
        }

        /// <summary>サイクルの中の時刻 t [ms] の表の値（点の間は直線。端の外は端の値。表が空なら 0）</summary>
        public decimal ValueAt(decimal t, ref int index)
        {
            decimal v = 0;
            FindSpan(points, t, ref index, out var bi, out var ai);
            if ((bi >= 0) && (ai >= 0) && (points[bi].time != points[ai].time))
            {
                var before = points[bi];
                var after = points[ai];
                v = before.value + (after.value - before.value) * (t - before.time) / (after.time - before.time);
            }
            else
            {
                v = (bi >= 0) ? points[bi].value : ((ai >= 0) ? points[ai].value : v);
            }
            return v;
        }

        /// <summary>表の値 → 位置（(値 ÷ 倍率 ＋ オフセット) × 向き。直動 m・回転 °）</summary>
        public float PositionOf(decimal value) => ((float)value / (rate == 0 ? 1000f : rate) + offset) * dir;

        /// <summary>表の値 → 動かす物のローカル（直動は位置 m、回転はオイラー角 °）</summary>
        public Vec3 LocalOf(decimal value) => moveDir * PositionOf(value);

        /// <summary>サイクルの中の時刻 t [ms] の、動かす物のローカル（直動は位置 m、回転はオイラー角 °）</summary>
        public Vec3 LocalAt(int t, ref int index) => LocalOf(ValueAt(t, ref index));

        /// <summary>時刻 time [ms]（サイクルの外も可）→ サイクルの中の時刻</summary>
        public int CycleTime(int time) => time % Cycle;

        /// <summary>表の値 → 位置の表示（直動 mm・回転 °。表の値を倍率で割った物。オフセット・向きは掛けない）</summary>
        public float ValueToShow(decimal v) => (float)v / (rate == 0 ? 1000f : rate) * (isRotate ? 1f : 1000f);

        /// <summary>位置の表示 → 表の値</summary>
        public decimal ShowToValue(float p) => (decimal)(p / (isRotate ? 1f : 1000f) * (rate == 0 ? 1000f : rate));

        /// <summary>表の位置の範囲（表示の単位。lo &gt; hi なら点が無い）</summary>
        public void ShowRange(out float lo, out float hi)
        {
            lo = float.PositiveInfinity;
            hi = float.NegativeInfinity;
            foreach (var d in points)
            {
                var p = ValueToShow(d.value);
                lo = KMath.Min(lo, p);
                hi = KMath.Max(hi, p);
            }
        }
    }
}
