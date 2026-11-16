using System.Diagnostics;

/// <summary>
/// 動きの判定に使う時計（Stopwatch.GetTimestamp と同じ単位）。
/// ふだんは実時間（Stopwatch）。MICKS エミュレータと時間を合わせている間は、エミュレータの仮想時間で進む
/// （PLC・MICKS・KMX を同じ時間軸で動かすため。EmuTimeLink）。
/// 通信スレッドからも呼ぶので Unity の機能は使わない
/// </summary>
public static class SimClock
{
    /// <summary>1 秒あたりの値（Stopwatch.Frequency と同じ）</summary>
    public static long Frequency => Stopwatch.Frequency;

    /// <summary>エミュレータの仮想時間で進んでいるか</summary>
    public static bool IsVirtual => EmuTimeLink.IsSynced;

    /// <summary>今の時刻（同期をやめた時も飛ばずに続く。一度も同期しなければ Stopwatch.GetTimestamp と同じ）</summary>
    public static long Now => EmuTimeLink.Now();
}

/// <summary>
/// SimClock で測るストップウォッチ（System.Diagnostics.Stopwatch の使う所だけ同じ形）。
/// エミュレータと時間を合わせている間は仮想時間で経過する
/// </summary>
public class SimStopwatch
{
    private long startTs;
    private long elapsedTicks;
    private bool running;

    public bool IsRunning => running;

    public long ElapsedTicks => running ? elapsedTicks + (SimClock.Now - startTs) : elapsedTicks;

    public long ElapsedMilliseconds => ElapsedTicks * 1000 / SimClock.Frequency;

    public void Start()
    {
        if (!running)
        {
            startTs = SimClock.Now;
            running = true;
        }
    }

    public void Stop()
    {
        if (running)
        {
            elapsedTicks += SimClock.Now - startTs;
            running = false;
        }
    }

    public void Reset()
    {
        elapsedTicks = 0;
        running = false;
    }

    public void Restart()
    {
        elapsedTicks = 0;
        startTs = SimClock.Now;
        running = true;
    }
}
