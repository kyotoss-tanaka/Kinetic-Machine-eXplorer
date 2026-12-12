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

        // ───────── KMX の内部処理（ComInner）の時計の進め方 ─────────

        /// <summary>
        /// KMX の Fixed Timestep [s]（ProjectSettings/TimeManager.asset の 2822399 / 141120000。Unity は float で持つ）。
        /// ComInner は FixedUpdate ごとに、この時間 × 1000 × 倍率だけ時刻を進める（useVirtualTime の既定 true）
        /// </summary>
        public static readonly float FixedDeltaTime = (float)(2822399.0 / 141120000.0);

        /// <summary>1 フレームで物理を回す時間の上限 [s]（TimeManager.asset の Maximum Allowed Timestep 0.06）</summary>
        public const float MaximumDeltaTime = 0.06f;

        /// <summary>1 ms 刻みで回す時の刻み [s]</summary>
        public const float OneMsStep = 0.001f;

        /// <summary>
        /// 論理の 1 刻みの実時間 [s]。既定は今の KMX と同じ FixedDeltaTime（約 20 ms）。
        /// 1 ms で回す時は OneMsStep を渡す。表示のフレームとは別で、1 フレームの中で刻みの数だけ論理を回す
        /// </summary>
        public float StepSec { get; }

        public TimelineClock() : this(FixedDeltaTime) { }

        public TimelineClock(float stepSec)
        {
            if (!(stepSec > 0)) throw new ArgumentOutOfRangeException(nameof(stepSec));
            StepSec = stepSec;
        }

        /// <summary>
        /// 論理の 1 刻みごとに呼ぶ（時刻を進めた後。引数は通しの時刻 [ms]）。ここではノードに書かず、
        /// ノードへ書くのはフレームの最後に 1 回（Advance から戻った後）にする
        /// </summary>
        public Action<double> LogicStep { get; set; }

        /// <summary>前のフレーム（直近の Advance）で回した論理の刻みの数</summary>
        public int LastSteps { get; private set; }
        /// <summary>前のフレームで論理（LogicStep）に掛かった時間 [ms]。重さを測る用</summary>
        public double LastLogicMs { get; private set; }

        double _fixedAcc;   // 論理の刻みにまだ回していない実時間 [s]
        double _carryMs;    // 1 ms に満たない端数（ComInner の virtualCarryMs）

        /// <summary>
        /// 次の物理のステップで進める・戻す ms（ComInner の step。CanvasMenuTimeScript の Prev / Next が入れる。足さずに置き換える）。
        /// そのステップでは、倍率による進みの代わりにこの分だけ動かす
        /// </summary>
        public int PendingStep { get; set; }

        /// <summary>
        /// 実時間 dtSec だけ経った時、KMX と同じく論理の刻み（StepSec ごと）に分けて時刻を進め、刻みごとに LogicStep を呼ぶ。
        /// 1 フレームの分は MaximumDeltaTime まで（Unity と同じ）。Speed は ComInner の timeRate（float）として使う。
        /// 回した刻みの数を返す
        /// </summary>
        public int Advance(double dtSec)
        {
            LastSteps = 0;
            LastLogicMs = 0;
            if (dtSec <= 0) return 0;
            _fixedAcc += Math.Min(dtSec, MaximumDeltaTime);
            var logic = LogicStep;
            long t0 = logic != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            while (_fixedAcc >= StepSec)
            {
                _fixedAcc -= StepSec;
                FixedStep();
                logic?.Invoke(TimeMs);
                LastSteps++;
            }
            if (logic != null)
                LastLogicMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return LastSteps;
        }

        /// <summary>論理の 1 刻み分（ComInner.RenewData の時刻の作り方の写し。進む量は StepSec × 1000 × 倍率）</summary>
        public void FixedStep()
        {
            if (PendingStep != 0)
            {
                TimeMs += PendingStep;
                PendingStep = 0;
                return;
            }
            _carryMs += Playing ? StepSec * 1000.0 * (float)Speed : 0.0;
            var whole = (long)Math.Floor(_carryMs + 1e-6);
            _carryMs -= whole;
            TimeMs += whole;
        }

        /// <summary>KMX の ComInner.time（通しの時刻を int にした物）</summary>
        public int TimeInt => (int)(long)TimeMs;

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
