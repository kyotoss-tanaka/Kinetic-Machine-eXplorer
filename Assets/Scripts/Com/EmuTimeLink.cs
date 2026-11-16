using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// エミュレータと時間を合わせる（PLC・MICKS・KMX を同じ時間軸で動かす）。
///
/// 時刻の元は次の順に探す（2026-11-16 の決まり：エミュレータにつなぐ時は共有の時計を参照する）。
/// 1. 共有の時計 Local\EMU_CLOCK_n（emu_clock.exe・C:\MICKS EMU\emu\include\emu_clock.h）。席を取り、
///    時刻は自分と時計を除いた参加者の time_us の最小。MICKS_PLC_n は配線の印と PLC のつながりを読むだけ（席には入らない）
/// 2. 時計が無ければ、今までの Local\MICKS_PLC_n（micks_plc_link.h）の KMX のスロット（1）
/// 3. それも無ければ Local\PLCSIM_TIME_n（PLC エミュレータの単独運転）
/// 2・3 の間も 1 秒ごとに時計を探し、起動したらそちらへ移る。どの元でも、次のようにする。
/// - KMX の動きの時計（SimClock）を、エミュレータの仮想時間（micks_time_us）で進める
/// - フレームごとに「KMX が処理した時刻＋LeadUs」を next_us に書く。エミュレータはそこより先へ進まない。
///   KMX が重くて遅れると、エミュレータ（と PLC）もそこで待つ
/// - Unity の時間（物理・コンベアなど Time を使う所）は、timeScale を仮想時間の進み方に合わせる
/// データ（軸の位置・I/O）は今までどおり直接通信（MICKS プロトコル・MC プロトコル）でやり取りする。
///
/// つなぐ先のインスタンス番号（1〜4、0 で使わない）は設定の画面（AppSettings.EmuSyncInstance）か、
/// 起動の引数 -micksEmu n で決める。エミュレータが動いていなければ、起動するまで待つ
/// </summary>
[DefaultExecutionOrder(-32000)]
public class EmuTimeLink : MonoBehaviour
{
    #region 決まり（micks_plc_link.h）
    private const uint MplMagic = 0x434C504D;
    /// <summary>PLC エミュレータの単独運転（MICKS がいない機械）の時計 Local\PLCSIM_TIME_n（並びは同じ）</summary>
    private const uint PlcTimeMagic = 0x4D495450;
    private const int MplSlotKmx = 1;
    private const int OfsMagic = 0;
    private const int OfsState = 8;
    private const int OfsMicksTime = 16;
    private const int OfsSlot = 256 + 64 * MplSlotKmx;
    private const int OfsAttached = OfsSlot + 0;
    private const int OfsPid = OfsSlot + 4;
    private const int OfsTimeUs = OfsSlot + 8;
    private const int OfsNextUs = OfsSlot + 16;
    private const int OfsHeartbeat = OfsSlot + 24;
    private const int OfsName = OfsSlot + 32;
    /// <summary>共有メモリのうち使う所（ヘッダ）の大きさ</summary>
    private const int HeaderSize = 4096;
    private const int EmuStateStopping = 2;
    private const int EmuStateRebooting = 3;
    #endregion 決まり（micks_plc_link.h）

    /// <summary>
    /// エミュレータが KMX の処理した時刻より先へ進んでよい長さ（µs）。
    /// 小さいと KMX の通信の周の揺れ（中央 21ms・最大 51ms を測った）でエミュレータが待ち、全体が遅くなる。
    /// 大きいと、KMX が遅れた時に KMX の判定がその分だけ遅れうる。
    /// 2026-11-14 PLC・MICKS のエミュレータと相談して通信 3 周分の 60ms に決めた（MICKS の試験で 40ms 以上は ×1.000、20ms は ×0.954）
    /// </summary>
    public const long LeadUs = 60_000;

    #region 状態（通信スレッドからも読む）
    private static volatile bool synced;
    /// <summary>エミュレータの仮想時間で進んでいるか</summary>
    public static bool IsSynced => synced;

    /// <summary>
    /// つなぐ先のインスタンス番号（0 で使わない）。
    /// 起動の引数 -micksEmu n ＞ 設定の画面で選んだ番号 ＞ 接続先（KMXTool で MICKS をエミュレータにした時）の順
    /// </summary>
    public static int Instance => desiredInstance;
    private static volatile int desiredInstance;
    private static int? commandLineInstance;
    private static int manualInstance;
    private static int autoInstance;

    /// <summary>接続先から決まった番号（画面の表示用）</summary>
    public static bool IsAuto => (commandLineInstance == null) && (manualInstance == 0) && (autoInstance != 0);

    /// <summary>画面に出す状態</summary>
    public static string Status { get; private set; } = "Off";

    /// <summary>共有メモリ（ヘッダ）。clockLock の中で読み書きする</summary>
    private static IntPtr view = IntPtr.Zero;
    private static IntPtr mapHandle = IntPtr.Zero;
    private static IntPtr goEvent = IntPtr.Zero;
    private static readonly object clockLock = new();

    /// <summary>仮想時間と時計の対応（同期を始めた時の値）</summary>
    private static long baseTs;
    private static ulong baseUs;
    /// <summary>最後に返した時刻（戻らないようにする）</summary>
    private static long lastTs;
    /// <summary>同期していない時に実時間へ足す値（同期をやめた時に時計が飛ばないように。ふだんは 0）</summary>
    private static long realOffset;

    /// <summary>
    /// PLC が受け持つ MICKS の X（版 3 の pio_x_mask。配線の PLC Y → MICKS X）。同期していない時は空。
    /// 丸ごと差し替えるので、読む側は配列をそのまま使ってよい
    /// </summary>
    private static uint[] pioXMask = new uint[PioWords];
    private const int PioWords = 8;
    private const int OfsPioXMask = 40;

    /// <summary>
    /// PLC エミュレータが配線（パラレル I/O）を受け持っているか（版 3。印に何か立っていれば両方向とも PLC とエミュレータが受け渡す）
    /// </summary>
    public static bool IsPioActive
    {
        get
        {
            if (!synced)
            {
                return false;
            }
            foreach (var w in pioXMask)
            {
                if (w != 0)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// MICKS の X の番号 n を PLC が受け持っているか
    /// </summary>
    public static bool IsPioX(int n)
    {
        var mask = pioXMask;
        return synced && (n >= 0) && (n < PioWords * 32) && ((mask[n / 32] >> (n % 32)) & 1) != 0;
    }

    /// <summary>開いている時計の magic（MICKS か PLC か）</summary>
    private static uint expectedMagic = MplMagic;
    /// <summary>PLC エミュレータの単独運転の時計を開いているか</summary>
    private static volatile bool isPlcMaster;

    /// <summary>PLC のスロット（0）の位置</summary>
    private const int OfsPlcSlot = 256;
    /// <summary>
    /// PLC エミュレータが MICKS エミュレータにつながっているか（-1＝分からない：MICKS と時間を合わせていない、0＝つながっていない、1＝つながっている）。
    /// エミュレータと同じ決め方：PLC のスロットの attached が 1 で、heartbeat が 3 秒以内に変わっている
    /// </summary>
    public static int PlcLinked => plcLinked;
    private static volatile int plcLinked = -1;
    private static ulong plcHbSeen;
    private static int plcHbTick;
    /// <summary>PLC が主の間に、MICKS エミュレータが起動したかを最後に見た時刻</summary>
    private static int lastMicksCheck;
    /// <summary>ログに出す時間の主の名前</summary>
    private static string MasterName => isPlcMaster ? "PLC エミュレータ" : "MICKS エミュレータ";

    /// <summary>KMX が処理した仮想時刻（µs）</summary>
    private static ulong consumedUs;
    private static ulong lastNextUs;
    #endregion 状態（通信スレッドからも読む）

    private Thread thread;
    private volatile bool running;

    // Unity の時間の合わせ方（メインスレッドだけ）
    private bool scaleControlled;
    private double gameAtSync;
    private ulong usAtSync;
    private double rateRealPrev;
    private ulong rateUsPrev;
    private float rate = 1f;
    /// <summary>画面に出す倍率（RateAverageSec 秒の平均）</summary>
    private float rateAverage = 1f;
    private const double RateAverageSec = 10.0;
    private readonly System.Collections.Generic.Queue<(double real, ulong us)> rateSamples = new();

    #region 起動
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        synced = false;
        realOffset = 0;
        var go = new GameObject(nameof(EmuTimeLink));
        DontDestroyOnLoad(go);
        go.AddComponent<EmuTimeLink>();
        commandLineInstance = CommandLineInstance();
        manualInstance = AppSettings.EmuSyncInstance;
        manualClockId = AppSettings.EmuClockId;
        autoInstance = 0;
        RenewInstance();
    }

    /// <summary>
    /// 設定の画面で選んだ番号（0 なら接続先の決まりに任せる）
    /// </summary>
    public static void SetInstance(int instance)
    {
        manualInstance = Math.Clamp(instance, 0, 4);
        RenewInstance();
    }

    /// <summary>
    /// 接続先から決まる番号（ParameterLoader がロードのたびに入れる。0 は無し）
    /// </summary>
    public static void SetAutoInstance(int instance)
    {
        autoInstance = Math.Clamp(instance, 0, 4);
        RenewInstance();
    }

    /// <summary>
    /// 接続先から決まる番号を、まだ決まっていない時だけ入れる（PLC エミュレータの接続先から。MICKS の方を優先するため）
    /// </summary>
    public static void SetAutoInstanceIfNone(int instance)
    {
        if (autoInstance == 0)
        {
            SetAutoInstance(instance);
        }
    }

    /// <summary>
    /// MICKS エミュレータのポートからインスタンス番号を求める（2002＋10×(n−1)。当てはまらなければ 1）
    /// </summary>
    public static int InstanceFromMicksPort(int port) => InstanceFromPort(port, 2002);

    /// <summary>
    /// PLC エミュレータの MC のポートからインスタンス番号を求める（5010＋10×(n−1)。当てはまらなければ 1）
    /// </summary>
    public static int InstanceFromMcPort(int port) => InstanceFromPort(port, 5010);

    private static int InstanceFromPort(int port, int basePort)
    {
        var n = (port - basePort) / 10 + 1;
        return ((port >= basePort) && ((port - basePort) % 10 == 0) && (n <= 4)) ? n : 1;
    }

    private static void RenewInstance()
    {
        desiredInstance = Math.Clamp(commandLineInstance ?? (manualInstance != 0 ? manualInstance : autoInstance), 0, 4);
    }

    #region 時計の番号
    /// <summary>
    /// 入る共有の時計の番号（Local\EMU_CLOCK_G の G、1〜9）。MICKS を何台もまとめた時計に入るため、インスタンス番号と分けて決められる。
    /// 決め方（MICKS の --clock-id と同じ考え方）：起動の引数 -emuClock G ＞ 設定の画面 ＞ 環境変数 MICKS_EMU_CLOCK_ID ＞ インスタンス番号
    /// </summary>
    public static int ClockId => ClockIdFor(desiredInstance);

    /// <summary>時計の番号を、設定・環境変数から決めず、インスタンス番号のままにしているか（画面の表示用）</summary>
    public static bool IsClockIdAuto => (commandLineClockId == null) && (manualClockId == 0) && (envClockId == null);

    private static int? commandLineClockId = CommandLineInt("-emuClock");
    private static volatile int manualClockId;
    private static readonly int? envClockId = EnvClockId();
    /// <summary>今つないでいる時計の番号（変わったら入り直す）</summary>
    private static int currentClockId;

    private static int ClockIdFor(int inst)
    {
        if (inst == 0)
        {
            return 0;
        }
        var id = commandLineClockId ?? (manualClockId != 0 ? manualClockId : (envClockId ?? inst));
        return Math.Clamp(id, 1, 9);
    }

    /// <summary>
    /// 設定の画面で選んだ時計の番号（0 ならインスタンス番号と同じ）
    /// </summary>
    public static void SetClockId(int id)
    {
        manualClockId = Math.Clamp(id, 0, 9);
    }

    private static int? EnvClockId()
    {
        var s = Environment.GetEnvironmentVariable("MICKS_EMU_CLOCK_ID");
        return (int.TryParse(s, out var n) && (n >= 1) && (n <= 9)) ? n : (int?)null;
    }

    private static int? CommandLineInt(string name)
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if ((args[i] == name) && int.TryParse(args[i + 1], out var n))
            {
                return n;
            }
        }
        return null;
    }
    #endregion 時計の番号

    /// <summary>
    /// 起動の引数 -micksEmu n
    /// </summary>
    private static int? CommandLineInstance()
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if ((args[i] == "-micksEmu") && int.TryParse(args[i + 1], out var n))
            {
                return n;
            }
        }
        return null;
    }

    private void OnEnable()
    {
        running = true;
        thread = new Thread(LinkLoop) { IsBackground = true, Name = "EmuTimeLink" };
        thread.Start();
    }

    private void OnDisable()
    {
        running = false;
        thread?.Join(1000);
        thread = null;
        Close();
        RestoreTimeScale();
    }
    #endregion 起動

    #region 時計
    /// <summary>
    /// 今の時刻（Stopwatch.GetTimestamp と同じ単位）。同期中は仮想時間。どのスレッドからも呼べる
    /// </summary>
    public static long Now()
    {
        if (!synced)
        {
            return Stopwatch.GetTimestamp() + Interlocked.Read(ref realOffset);
        }
        lock (clockLock)
        {
            if (!synced || !SourceOpen)
            {
                return Stopwatch.GetTimestamp() + Interlocked.Read(ref realOffset);
            }
            var us = ReadNowUs();
            if (us < baseUs)
            {
                // エミュレータが起動し直した（仮想時間が 0 から）：今の時刻から続ける
                baseTs = lastTs;
                baseUs = us;
            }
            var ts = baseTs + (long)((us - baseUs) * (double)Stopwatch.Frequency / 1_000_000.0);
            if (ts < lastTs)
            {
                ts = lastTs;
            }
            lastTs = ts;
            return ts;
        }
    }

    /// <summary>
    /// 同期を始める（clockLock の中で呼ぶ）。時計は今の値から続ける
    /// </summary>
    private static void BeginSync(ulong us)
    {
        baseTs = Stopwatch.GetTimestamp() + Interlocked.Read(ref realOffset);
        if (baseTs < lastTs)
        {
            baseTs = lastTs;
        }
        baseUs = us;
        lastTs = baseTs;
        synced = true;
    }

    /// <summary>
    /// 同期をやめる（clockLock の中で呼ぶ）。時計は実時間で、今の値から続ける
    /// </summary>
    private static void EndSync()
    {
        if (!synced)
        {
            return;
        }
        synced = false;
        pioXMask = new uint[PioWords];
        plcLinked = -1;
        Interlocked.Exchange(ref realOffset, lastTs - Stopwatch.GetTimestamp());
    }
    #endregion 時計

    #region メインスレッド
    private void Update()
    {
        var viewing = (HistoryRecorder.Instance != null) && HistoryRecorder.Instance.IsViewing;
        if (!synced)
        {
            RestoreTimeScale();
            return;
        }
        ulong us;
        lock (clockLock)
        {
            if (!synced || !SourceOpen)
            {
                return;
            }
            us = ReadNowUs();
            if (!viewing)
            {
                // このフレームの FixedUpdate までで、KMX はこの時刻まで処理した
                // （エミュレータとの通信スレッドが回っている間は、そちらの時刻を使う。描画の遅れでエミュレータを待たせない）
                mainConsumedUs = us;
                RenewConsumed();
                PublishNext();
            }
            consumedSource = GetConsumedSource();
        }
        if (!viewing)
        {
            ControlTimeScale(us);
        }
    }

    /// <summary>
    /// Unity の時間（物理・コンベアなど）を仮想時間の進み方に合わせる
    /// </summary>
    private void ControlTimeScale(ulong us)
    {
        var real = Time.realtimeSinceStartupAsDouble;
        if (!scaleControlled)
        {
            scaleControlled = true;
            gameAtSync = Time.timeAsDouble;
            usAtSync = us;
            rateRealPrev = real;
            rateUsPrev = us;
            rate = 1f;
            rateSamples.Clear();
        }
        if (us < usAtSync)
        {
            // エミュレータが起動し直した
            gameAtSync = Time.timeAsDouble;
            usAtSync = us;
            rateUsPrev = us;
            rateRealPrev = real;
            rateSamples.Clear();
        }
        // 進み方（仮想 ÷ 実時間）は 0.25 秒ごとに測り直す（Unity の時間の合わせ方に使う）
        var dReal = real - rateRealPrev;
        if (dReal >= 0.25)
        {
            rate = (float)((us - rateUsPrev) / 1_000_000.0 / dReal);
            rateRealPrev = real;
            rateUsPrev = us;
            // 画面に出す倍率は 10 秒の平均（0.25 秒ごとでは揺れて読みにくい）
            rateSamples.Enqueue((real, us));
            while ((rateSamples.Count > 1) && (real - rateSamples.Peek().real > RateAverageSec))
            {
                rateSamples.Dequeue();
            }
            var oldest = rateSamples.Peek();
            var span = real - oldest.real;
            rateAverage = span > 0.2 ? (float)((us - oldest.us) / 1_000_000.0 / span) : rate;
        }
        // Unity の時間が仮想時間からずれた分は少しずつ戻す
        var err = (us - usAtSync) / 1_000_000.0 - (Time.timeAsDouble - gameAtSync);
        var scale = rate + (float)Math.Clamp(err * 2.0, -0.5, 0.5);
        if (rate < 0.01f && err <= 0)
        {
            // エミュレータが止まっている（一時停止・待ち）
            scale = 0f;
        }
        Time.timeScale = Mathf.Clamp(scale, 0f, 10f);
        // 倍率は 10 秒の平均
        Status = $"#{desiredInstance}{SourceLabel} x{rateAverage:0.00}{consumedSource}{PlcLinkText}";
    }

    private void RestoreTimeScale()
    {
        if (scaleControlled)
        {
            scaleControlled = false;
            Time.timeScale = 1f;
        }
    }
    #endregion メインスレッド

    #region つなぐスレッド
    /// <summary>
    /// 共有メモリを開いて KMX のスロットに入り、生きている印（heartbeat）を書き続ける
    /// </summary>
    private void LinkLoop()
    {
        var current = 0;
        var lastLog = "";
        while (running)
        {
            try
            {
                var inst = desiredInstance;
                var clockId = ClockIdFor(inst);
                if ((inst != current) || (clockId != currentClockId))
                {
                    Close();
                    current = inst;
                    currentClockId = clockId;
                }
                if (inst == 0)
                {
                    Status = "Off";
                    Thread.Sleep(200);
                    continue;
                }
                if (!SourceOpen && !OpenClock(clockId) && !Open(inst))
                {
                    Status = $"#{inst} waiting";
                    Thread.Sleep(500);
                    continue;
                }
                if ((clock == null) && (Environment.TickCount - lastClockCheck > 1000))
                {
                    // 共有の時計が後から起動したら、そちらへ移る（エミュレータにつなぐ時は時計を参照する決まり）
                    lastClockCheck = Environment.TickCount;
                    if (ClockExists(clockId))
                    {
                        Log(ref lastLog, $"[EmuTimeLink] 共有の時計 #{clockId} が起動したので、そちらと時間を合わせ直します");
                        Close();
                        continue;
                    }
                }
                if (clock != null)
                {
                    if (!ClockStep(inst, clockId, ref lastLog))
                    {
                        Close();
                        Thread.Sleep(200);
                        continue;
                    }
                    Thread.Sleep(5);
                    continue;
                }
                if (isPlcMaster && (Environment.TickCount - lastMicksCheck > 1000))
                {
                    // PLC が主の間に MICKS エミュレータが起動したら、そちらへ入り直す（MICKS が主の方を先にする）
                    lastMicksCheck = Environment.TickCount;
                    if (MicksExists(inst))
                    {
                        Log(ref lastLog, $"[EmuTimeLink] MICKS エミュレータ #{inst} が起動したので、そちらと時間を合わせ直します");
                        Close();
                        continue;
                    }
                }
                var stopped = false;
                lock (clockLock)
                {
                    var magic = (uint)Marshal.ReadInt32(view, OfsMagic);
                    var state = Marshal.ReadInt32(view, OfsState);
                    if ((magic != expectedMagic) || (state == EmuStateStopping) || (state == EmuStateRebooting))
                    {
                        // 止まる・起動し直す途中：待たせないよう抜けて、また入る
                        if (synced)
                        {
                            EndSync();
                            Marshal.WriteInt32(view, OfsAttached, 0);
                            Log(ref lastLog, $"[EmuTimeLink] {MasterName} #{inst} が止まったので、時間合わせをやめます（実時間で続けます）");
                        }
                        Status = $"#{inst} waiting";
                        // 止まった時は開き直す（MICKS と PLC のどちらが主かを決め直すため。起動し直しの途中は待つ）
                        stopped = (magic == expectedMagic) && (state == EmuStateStopping);
                    }
                    else
                    {
                        if (!synced || (Marshal.ReadInt32(view, OfsAttached) == 0))
                        {
                            // 入る（エミュレータが起動し直してスロットが消えた時も）
                            Attach();
                            Log(ref lastLog, $"[EmuTimeLink] {MasterName} #{inst} と時間を合わせます（仮想時間 {ReadU64(OfsMicksTime) / 1000.0:0.0}ms から）");
                        }
                        WriteU64(OfsHeartbeat, GetTickCount64());
                        PublishNext();
                        ReadPioMask(view);
                        ReadPlcLink(inst, view);
                    }
                }
                if (stopped)
                {
                    Close();
                    Thread.Sleep(200);
                    continue;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[EmuTimeLink] {e.Message}");
                Close();
                Thread.Sleep(1000);
            }
            Thread.Sleep(5);
        }
    }

    /// <summary>
    /// KMX のスロットに入る（clockLock の中で呼ぶ）。決まりの順：時刻・next・heartbeat を書いてから attached
    /// </summary>
    private static void Attach()
    {
        var us = ReadU64(OfsMicksTime);
        consumedUs = us;
        // 入り直した時（エミュレータが起動し直した時も）は、前の時刻を捨てる
        mainConsumedUs = us;
        comClients.Clear();
        lastNextUs = us + (ulong)LeadUs;
        Marshal.WriteInt32(view, OfsPid, Process.GetCurrentProcess().Id);
        var name = new byte[32];
        var src = System.Text.Encoding.ASCII.GetBytes("KMX");
        Array.Copy(src, name, src.Length);
        Marshal.Copy(name, 0, view + OfsName, name.Length);
        WriteU64(OfsTimeUs, us);
        WriteU64(OfsNextUs, lastNextUs);
        WriteU64(OfsHeartbeat, GetTickCount64());
        Thread.MemoryBarrier();
        Marshal.WriteInt32(view, OfsAttached, 1);
        if (!synced)
        {
            BeginSync(us);
        }
        SignalGo();
    }

    #region 通信スレッドの処理した時刻
    /// <summary>
    /// エミュレータとの通信スレッドが、最後に 1 周（受信 → 判定 → 送信）を終えた時の仮想時刻（µs）と、その実時刻（TickCount）。
    /// KMX が時間を守るべきなのは通信（開始・完了 IO の判定）なので、回っている間はこれで「処理した時刻」を決める。clockLock の中で触る
    /// </summary>
    private static readonly System.Collections.Generic.Dictionary<object, (ulong us, int tick)> comClients = new();

    /// <summary>描画のフレーム（Update）で処理した時刻（通信スレッドが回っていない時に使う）</summary>
    private static ulong mainConsumedUs;

    /// <summary>この時間（ms）、1 周を終えていない通信スレッドは数えない（つながらない・止まった通信でエミュレータを待たせない）</summary>
    private const int ComClientStaleMs = 1000;

    /// <summary>
    /// 通信スレッドの 1 周の始め：今の仮想時刻（µs）。時間を合わせていない時は 0
    /// </summary>
    public static ulong ComCycleStart()
    {
        if (!synced)
        {
            return 0;
        }
        lock (clockLock)
        {
            return (synced && SourceOpen) ? ReadNowUs() : 0;
        }
    }

    /// <summary>
    /// 通信スレッドの 1 周の終わり：始めの仮想時刻まで処理した。すぐにエミュレータへ書く
    /// </summary>
    public static void ComCycleDone(object client, ulong us)
    {
        if ((us == 0) || !synced)
        {
            return;
        }
        lock (clockLock)
        {
            if (!synced || !SourceOpen)
            {
                return;
            }
            comClients[client] = (us, Environment.TickCount);
            RenewConsumed();
            PublishNext();
        }
    }

    /// <summary>
    /// 通信スレッドを数えない（切断・終了の時）
    /// </summary>
    public static void RemoveComClient(object client)
    {
        lock (clockLock)
        {
            comClients.Remove(client);
        }
    }

    /// <summary>
    /// 処理した時刻を決め直す（clockLock の中で呼ぶ）。回っている通信スレッドのうち一番遅れている時刻、無ければ描画のフレームの時刻
    /// </summary>
    private static void RenewConsumed()
    {
        var now = Environment.TickCount;
        ulong min = ulong.MaxValue;
        foreach (var c in comClients.Values)
        {
            if ((now - c.tick < ComClientStaleMs) && (c.us < min))
            {
                min = c.us;
            }
        }
        consumedUs = (min != ulong.MaxValue) ? min : mainConsumedUs;
    }

    /// <summary>画面に出す、時刻を決めている物（com＝通信スレッド、frame＝描画のフレーム）。Update で決める</summary>
    private static string consumedSource = "";

    /// <summary>
    /// 時刻を決めている物（clockLock の中で呼ぶ）
    /// </summary>
    private static string GetConsumedSource()
    {
        var now = Environment.TickCount;
        foreach (var c in comClients.Values)
        {
            if (now - c.tick < ComClientStaleMs)
            {
                return " com";
            }
        }
        return " frame";
    }
    #endregion 通信スレッドの処理した時刻

    /// <summary>
    /// 処理した時刻と、エミュレータが進んでよい時刻を書く（clockLock の中で呼ぶ）
    /// </summary>
    private static void PublishNext()
    {
        if (!synced || !SourceOpen)
        {
            return;
        }
        var next = consumedUs + (ulong)LeadUs;
        if (next != lastNextUs)
        {
            lastNextUs = next;
            if (clock != null)
            {
                // 共有の時計：KMX の席だけ、next_us は「許容の先行」（clock_design.md の 4 章の例外）
                clock.Publish(consumedUs, next);
            }
            else
            {
                WriteU64(OfsTimeUs, consumedUs);
                WriteU64(OfsNextUs, next);
                SignalGo();
            }
        }
    }

    /// <summary>
    /// PLC が受け持つ MICKS の X を読む（clockLock の中で呼ぶ。版 2 まで・PLC の単独運転の時計では 0 のまま）
    /// </summary>
    private static void ReadPioMask(IntPtr src)
    {
        var mask = new uint[PioWords];
        var changed = false;
        var old = pioXMask;
        for (var i = 0; i < PioWords; i++)
        {
            mask[i] = (src != IntPtr.Zero) ? (uint)Marshal.ReadInt32(src, OfsPioXMask + 4 * i) : 0;
            changed |= mask[i] != old[i];
        }
        if (changed)
        {
            pioXMask = mask;
            Debug.Log($"[EmuTimeLink] PLC が受け持つ MICKS の X（配線）: {string.Join(" ", Array.ConvertAll(mask, d => d.ToString("X8")))}");
        }
    }

    /// <summary>
    /// PLC エミュレータが MICKS エミュレータにつながっているかを見る（clockLock の中で呼ぶ。MICKS が主の時だけ）
    /// </summary>
    private static void ReadPlcLink(int inst, IntPtr src)
    {
        if (isPlcMaster || (src == IntPtr.Zero))
        {
            plcLinked = -1;
            return;
        }
        var now = Environment.TickCount;
        var attached = Marshal.ReadInt32(src, OfsPlcSlot) != 0;
        var hb = (ulong)Marshal.ReadInt64(src, OfsPlcSlot + 24);
        if (hb != plcHbSeen)
        {
            plcHbSeen = hb;
            plcHbTick = now;
        }
        var linked = (attached && (now - plcHbTick < 3000)) ? 1 : 0;
        if (linked != plcLinked)
        {
            var first = plcLinked < 0;
            plcLinked = linked;
            if (!first || (linked == 1))
            {
                Debug.Log(linked == 1
                    ? $"[EmuTimeLink] PLC エミュレータが MICKS エミュレータ #{inst} につながっています"
                    : $"[EmuTimeLink] PLC エミュレータが MICKS エミュレータ #{inst} につながっていません（CC-Link・配線の受け渡しが止まっています）");
            }
        }
    }

    /// <summary>
    /// 画面に出す配線の受け渡しの状態（MICKS と時間を合わせている時だけ）。
    /// direct＝PLC エミュレータと MICKS エミュレータが直接受け渡し、KMX は配線の中継を止めている／relay＝KMX が中継している
    /// </summary>
    private static string PlcLinkText => plcLinked < 0 ? "" : ((plcLinked == 1) && IsPioActive ? " direct" : " relay");

    private static void Log(ref string last, string message)
    {
        if (message != last)
        {
            last = message;
            Debug.Log(message);
        }
    }
    #endregion つなぐスレッド

    #region 共有の時計（emu_clock）
    /// <summary>
    /// 共有の時計（Local\EMU_CLOCK_n、C:\MICKS EMU\emu\include\emu_clock.h）。入っている間は null でない。
    /// 2026-11-16 の決まり：KMX はエミュレータにつなぐ時、この時計を参照する。時計が無い時だけ、今までの
    /// MICKS_PLC_n の slot 1（MICKS が主）／PLCSIM_TIME_n（PLC が主）に入る。clockLock の中で触る
    /// </summary>
    private static EmuClockConn clock;

    /// <summary>時計に入っている間、配線の印（pio_x_mask）と PLC のつながりを読むだけ開く MICKS_PLC_n（席には入らない）</summary>
    private static IntPtr linkView = IntPtr.Zero;
    private static IntPtr linkMap = IntPtr.Zero;
    private static int lastLinkTry;

    /// <summary>今までのやり方でつないでいる間に、時計が起動したかを最後に見た時刻</summary>
    private static int lastClockCheck;

    /// <summary>時刻の元を開いているか（時計か、MICKS_PLC_n／PLCSIM_TIME_n）</summary>
    private static bool SourceOpen => (clock != null) || (view != IntPtr.Zero);

    /// <summary>画面に出す時刻の元（clock＝共有の時計、PLC＝PLC エミュレータの単独運転、無し＝MICKS エミュレータ）</summary>
    private static string SourceLabel => (clock != null)
        ? ((clock.Instance != desiredInstance) ? $" clock{clock.Instance}" : " clock")
        : (isPlcMaster ? " PLC" : "");

    /// <summary>
    /// 仮想時刻（µs）を読む（clockLock の中で呼ぶ）。
    /// 時計：自分と時計を除いた参加者の time_us の最小（誰もいなければ時計の time_us）。今までは micks_time_us
    /// </summary>
    private static ulong ReadNowUs() => (clock != null) ? clock.ParticipantsTime(out _) : ReadU64(OfsMicksTime);

    private static bool OpenClock(int inst)
    {
        var c = EmuClockConn.TryOpen(inst);
        if (c == null)
        {
            return false;
        }
        lock (clockLock)
        {
            clock = c;
            isPlcMaster = false;
            expectedMagic = MplMagic;
        }
        return true;
    }

    private static bool ClockExists(int inst)
    {
        using var c = EmuClockConn.TryOpen(inst);
        return c != null;
    }

    /// <summary>
    /// 時計に入っている間の 1 回分（つなぐスレッドから 5ms ごと）。時計が止まったら false（呼ぶ側が閉じる）。
    /// inst は MICKS_PLC_n（配線の印・PLC のつながり）の番号、clockId は時計の番号
    /// </summary>
    private static bool ClockStep(int inst, int clockId, ref string lastLog)
    {
        lock (clockLock)
        {
            if (clock == null)
            {
                return false;
            }
            if (!clock.ClockAlive())
            {
                if (synced)
                {
                    Log(ref lastLog, $"[EmuTimeLink] 共有の時計 #{clockId} が止まったので、時間合わせをやめます（実時間で続けます）");
                }
                Status = $"#{inst} waiting";
                return false;
            }
            if (!synced || clock.SeatLost())
            {
                // 入る（心拍が 3 秒切れて時計に席を外された時も、入り直す。時刻は続けたまま）
                var rejoin = synced;
                if (!JoinClock())
                {
                    Status = $"#{inst} clock full";
                    return true;
                }
                Log(ref lastLog, rejoin
                    ? $"[EmuTimeLink] 共有の時計 #{clockId} に席を外されたので、入り直しました（席 {clock.Me}）"
                    : $"[EmuTimeLink] 共有の時計 #{clockId} と時間を合わせます（仮想時間 {ReadNowUs() / 1000.0:0.0}ms から・席 {clock.Seats()}）");
            }
            clock.Heartbeat();
            PublishNext();
            RenewLinkView(inst);
            ReadPioMask(linkView);
            ReadPlcLink(inst, linkView);
        }
        return true;
    }

    /// <summary>
    /// 時計の席を取る（clockLock の中で呼ぶ）。time_us＝今の参加者の時刻、next_us＝それ＋LeadUs
    /// </summary>
    private static bool JoinClock()
    {
        var us = clock.ParticipantsTime(out _);
        var next = us + (ulong)LeadUs;
        if (clock.Join(EmuClockConn.KindKmx, "KMX", us, next) < 0)
        {
            return false;
        }
        consumedUs = us;
        mainConsumedUs = us;
        comClients.Clear();
        lastNextUs = next;
        if (!synced)
        {
            BeginSync(us);
        }
        return true;
    }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    /// <summary>
    /// MICKS_PLC_n を読むだけ開く・閉じる（clockLock の中で呼ぶ。開けない間は 1 秒ごとに試す）
    /// </summary>
    private static void RenewLinkView(int inst)
    {
        if (linkView != IntPtr.Zero)
        {
            var magic = (uint)Marshal.ReadInt32(linkView, OfsMagic);
            var state = Marshal.ReadInt32(linkView, OfsState);
            if ((magic == MplMagic) && (state != EmuStateStopping) && (state != EmuStateRebooting))
            {
                return;
            }
            CloseLinkView();
        }
        if (Environment.TickCount - lastLinkTry < 1000)
        {
            return;
        }
        lastLinkTry = Environment.TickCount;
        var map = OpenFileMappingW(FileMapRead, false, $"Local\\MICKS_PLC_{inst}");
        if (map == IntPtr.Zero)
        {
            return;
        }
        var v = MapViewOfFile(map, FileMapRead, 0, 0, (UIntPtr)HeaderSize);
        if ((v == IntPtr.Zero) || ((uint)Marshal.ReadInt32(v, OfsMagic) != MplMagic))
        {
            if (v != IntPtr.Zero)
            {
                UnmapViewOfFile(v);
            }
            CloseHandle(map);
            return;
        }
        linkMap = map;
        linkView = v;
    }

    private static void CloseLinkView()
    {
        if (linkView != IntPtr.Zero)
        {
            UnmapViewOfFile(linkView);
            linkView = IntPtr.Zero;
        }
        if (linkMap != IntPtr.Zero)
        {
            CloseHandle(linkMap);
            linkMap = IntPtr.Zero;
        }
    }
#else
    private static void RenewLinkView(int inst) { }
    private static void CloseLinkView() { }
#endif
    #endregion 共有の時計（emu_clock）

    #region 共有メモリ
    private static ulong ReadU64(int ofs) => (ulong)Marshal.ReadInt64(view, ofs);

    private static void WriteU64(int ofs, ulong value) => Marshal.WriteInt64(view, ofs, (long)value);

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    private const uint FileMapRead = 0x0004;
    private const uint FileMapWrite = 0x0002;
    private const uint EventModifyState = 0x0002;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenFileMappingW(uint access, bool inherit, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(IntPtr handle, uint access, uint offsetHigh, uint offsetLow, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UnmapViewOfFile(IntPtr address);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenEventW(uint access, bool inherit, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetEvent(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern ulong GetTickCount64();

    /// <summary>
    /// 共有メモリと GO のイベントを開く（無ければ false。エミュレータが作る）
    /// </summary>
    private static bool Open(int inst)
    {
        // MICKS エミュレータが主の方を先に。無ければ PLC エミュレータの単独運転（MICKS がいない機械）
        return Open($"Local\\MICKS_PLC_{inst}", MplMagic, false) || Open($"Local\\PLCSIM_TIME_{inst}", PlcTimeMagic, true);
    }

    private static bool Open(string name, uint magic, bool plcMaster)
    {
        var map = OpenFileMappingW(FileMapRead | FileMapWrite, false, name);
        if (map == IntPtr.Zero)
        {
            return false;
        }
        var v = MapViewOfFile(map, FileMapRead | FileMapWrite, 0, 0, (UIntPtr)HeaderSize);
        if (v == IntPtr.Zero)
        {
            CloseHandle(map);
            return false;
        }
        lock (clockLock)
        {
            mapHandle = map;
            view = v;
            goEvent = OpenEventW(EventModifyState, false, name + "_GO");
            expectedMagic = magic;
            isPlcMaster = plcMaster;
        }
        return true;
    }

    /// <summary>
    /// MICKS エミュレータの共有メモリがあるか
    /// </summary>
    private static bool MicksExists(int inst)
    {
        var map = OpenFileMappingW(FileMapRead, false, $"Local\\MICKS_PLC_{inst}");
        if (map == IntPtr.Zero)
        {
            return false;
        }
        CloseHandle(map);
        return true;
    }

    private static void SignalGo()
    {
        if (goEvent != IntPtr.Zero)
        {
            SetEvent(goEvent);
        }
    }

    /// <summary>
    /// スロットから抜けて閉じる（時計は実時間で続ける）
    /// </summary>
    private static void Close()
    {
        lock (clockLock)
        {
            EndSync();
            if (clock != null)
            {
                // 席を返して、待っている参加者を起こす
                clock.Dispose();
                clock = null;
            }
            CloseLinkView();
            if (view != IntPtr.Zero)
            {
                try
                {
                    Marshal.WriteInt32(view, OfsAttached, 0);
                }
                catch (Exception)
                {
                }
                UnmapViewOfFile(view);
                view = IntPtr.Zero;
            }
            if (mapHandle != IntPtr.Zero)
            {
                CloseHandle(mapHandle);
                mapHandle = IntPtr.Zero;
            }
            if (goEvent != IntPtr.Zero)
            {
                CloseHandle(goEvent);
                goEvent = IntPtr.Zero;
            }
        }
    }
#else
    private static bool Open(int inst) => false;
    private static bool MicksExists(int inst) => false;
    private static void SignalGo() { }
    private static void Close()
    {
        synced = false;
        clock?.Dispose();
        clock = null;
    }
    private static ulong GetTickCount64() => (ulong)Environment.TickCount;
#endif
    #endregion 共有メモリ
}
