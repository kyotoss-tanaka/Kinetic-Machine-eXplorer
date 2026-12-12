using System;

namespace Kmx.Shared
{
    /// <summary>
    /// 時刻で動かす時の時計（ms）。再生中だけ進み、止める・時刻 0 へ戻すができる。
    /// サイクルはユニットごと（KMX の GlobalScript.UnitCycle：ユニットのサイクルが 0 以下ならマスターサイクル）なので、
    /// 時計は通しの時刻だけを持ち、サイクルの中の時刻と何サイクル目かは Split で出す
    /// </summary>
    public sealed class TimelineClock
    {
        /// <summary>通しの時刻 [ms]（再生の初めから）</summary>
        public double TimeMs { get; private set; }
        public bool Playing { get; private set; }
        /// <summary>速さ（1＝実時間）</summary>
        public double Speed { get; set; } = 1;

        public void Play() => Playing = true;
        public void Stop() => Playing = false;
        public void Toggle() => Playing = !Playing;

        /// <summary>時刻 0 へ（止めはしない）</summary>
        public void Reset() => TimeMs = 0;

        /// <summary>時刻を決める（記録と同じ時刻で比べる時など）</summary>
        public void Seek(double ms) => TimeMs = Math.Max(0, ms);

        /// <summary>1 フレーム分進める（dtSec＝前のフレームからの秒）。再生中でなければ進めない。進めた ms を返す</summary>
        public double Tick(double dtSec)
        {
            if (!Playing || dtSec <= 0) return 0;
            var d = dtSec * 1000.0 * Speed;
            TimeMs += d;
            return d;
        }

        /// <summary>通しの時刻を、何サイクル目（0 から）とサイクルの中の時刻 [ms] に分ける。cycleMs が 0 以下ならサイクル 0・通しの時刻のまま</summary>
        public static (long cycle, double inCycle) Split(double timeMs, int cycleMs)
        {
            if (cycleMs <= 0) return (0, timeMs);
            var c = (long)Math.Floor(timeMs / cycleMs);
            var t = timeMs - (double)c * cycleMs;
            if (t < 0) t = 0;
            return (c, t);
        }
    }
}
