using System;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// エミュレータの共有の時計（emu_clock.exe）の参加者の側。
/// C:\MICKS EMU\emu\include\emu_clock.h（版 1）の C# の写し。設計は C:\MICKS EMU\docs\clock_design.md。
///
/// 決まりは一つ：各参加者は自分の席に time_us（ここまで済んだ）と next_us（これより前に効く自分の出力は全部出した）を出し、
/// 時刻 X の入力を使って進む前に、ほかの全員の next_us ≥ X を待つ。席 0 は時計で、next_us は実時間×倍率で進む。
///
/// 席を取る CAS（state 0→1）と cmd_seq の +1 に Interlocked を使うため、この部分だけ unsafe を許した
/// アセンブリ（Kss.EmuClock）に分けてある（KMX 本体は unsafe を使わない）。どのスレッドから使うかは呼ぶ側が決める（ロックしない）
/// </summary>
public sealed unsafe class EmuClockConn : IDisposable
{
    #region 決まり（emu_clock.h）
    public const uint Magic = 0x4B4C4345;        // "ECLK"
    /// <summary>受けられる版の最大（1：最初の版、2：epoch＝時計が時刻を動かす知らせ）</summary>
    public const uint MaxVersion = 2;
    public const int Slots = 16;                 // 席 0 = 時計
    public const int Size = 4096;
    public const ulong Inf = 0x7FFFFFFFFFFFFFFFUL;
    public const int HeartbeatTimeoutMs = 3000;

    public const int StateFree = 0;
    public const int StateUsed = 1;
    /// <summary>版 2：取った席を書いている途中（まだ数えない）。中身を書いてから StateUsed にする</summary>
    public const int StateJoining = 2;

    public const int KindClock = 0;
    public const int KindMicks = 1;
    public const int KindPlc = 2;
    public const int KindKmx = 3;
    public const int KindOther = 9;

    public const int RunStateRun = 1;
    public const int RunStatePaused = 2;
    public const int RunStateStopped = 3;

    public const uint CmdSetRate = 1;
    public const uint CmdPause = 2;
    public const uint CmdResume = 3;
    public const uint CmdStep = 4;
    public const uint CmdQuit = 5;

    // ヘッダ（#pragma pack(8)）
    private const int OfsMagic = 0;
    private const int OfsVersion = 4;
    private const int OfsRunState = 8;
    private const int OfsClockPid = 12;
    private const int OfsRate = 16;
    private const int OfsEffRatio = 24;
    private const int OfsCmd = 40;
    private const int OfsCmdSeq = 44;
    private const int OfsCmdAck = 48;
    private const int OfsCmdLock = 52;           // 送り手の pid（0 = 空き）
    private const int OfsCmdRate = 56;
    private const int OfsCmdStep = 64;
    // 版 2
    private const int OfsEpoch = 80;             // 時計が時刻を動かすたびに +1
    private const int OfsShiftUs = 88;           // 新しい時計の時刻 − 前の時計の時刻（i64）
    private const int OfsEpochAck = 112;         // 席 k が当てた epoch（u32 × 16）
    private const int OfsSlot = 256;
    private const int SlotSize = 64;

    // 席
    private const int SlState = 0;
    private const int SlPid = 4;
    private const int SlTime = 8;
    private const int SlNext = 16;
    private const int SlWait = 24;
    private const int SlHeartbeat = 32;
    private const int SlKind = 40;
    private const int SlFlags = 42;              // 版 2：ECL_FIXED（KMX は時刻をずらせるので 0）
    private const int SlRecvMask = 44;
    private const int SlName = 48;
    private const int NameSize = 16;
    #endregion 決まり（emu_clock.h）

#pragma warning disable CS0169, CS0649 // Windows 以外（WebGL など）では時計を開かないので使わない
    private IntPtr map;
    private byte* h;
    private readonly IntPtr[] wake = new IntPtr[Slots];
    private IntPtr clk;
    private IntPtr clockProc;
    private uint clockPid;
    /// <summary>版 2：自分が当て終わった epoch</summary>
    private uint epochSeen;
#pragma warning restore CS0169, CS0649
    private readonly uint myPid;

    /// <summary>インスタンス番号（1〜）</summary>
    public int Instance { get; }

    /// <summary>自分の席（-1 = 無し）</summary>
    public int Me { get; private set; } = -1;

    /// <summary>開いた時計の版（1 か 2）</summary>
    public uint Version { get; private set; }

    private EmuClockConn(int instance)
    {
        Instance = instance;
        myPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
    }

    #region 読み書き
    private static ulong Rd64(byte* p) => (ulong)Interlocked.Read(ref *(long*)p);

    private static void Wr64(byte* p, ulong v) => Interlocked.Exchange(ref *(long*)p, (long)v);

    private byte* SlotPtr(int k) => h + OfsSlot + SlotSize * k;

    private int SlotState(int k) => Volatile.Read(ref *(int*)(SlotPtr(k) + SlState));
    #endregion 読み書き

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    /// <summary>
    /// インスタンス inst の時計を開く。動いている時計が無ければ null
    /// </summary>
    public static EmuClockConn TryOpen(int inst)
    {
        var name = $"Local\\EMU_CLOCK_{inst}";
        var m = OpenFileMappingW(FileMapAllAccess, false, name);
        if (m == IntPtr.Zero)
        {
            return null;
        }
        var v = MapViewOfFile(m, FileMapAllAccess, 0, 0, (UIntPtr)Size);
        if (v == IntPtr.Zero)
        {
            CloseHandle(m);
            return null;
        }
        var b = (byte*)v;
        var version = *(uint*)(b + OfsVersion);
        if ((*(uint*)(b + OfsMagic) != Magic) || (version < 1) || (version > MaxVersion)
            || (Volatile.Read(ref *(int*)(b + OfsRunState)) == RunStateStopped))
        {
            UnmapViewOfFile(v);
            CloseHandle(m);
            return null;
        }
        var c = new EmuClockConn(inst) { map = m, h = b, Version = version };
        c.epochSeen = (version >= 2) ? Volatile.Read(ref *(uint*)(b + OfsEpoch)) : 0;
        for (var k = 0; k < Slots; k++)
        {
            c.wake[k] = OpenEventW(EventModifyState | Synchronize, false, $"{name}_WAKE{k}");
        }
        c.clk = OpenEventW(EventModifyState, false, $"{name}_CLK");
        c.clockPid = Volatile.Read(ref *(uint*)(b + OfsClockPid));
        c.clockProc = OpenProcess(Synchronize, false, c.clockPid);
        return c;
    }

    /// <summary>
    /// 動いている時計 inst の決まりのバージョン（読むだけで開く。席には入らない）。時計がいない・止まっていれば 0。
    /// TryOpen は MaxVersion より新しい時計を断るので、断った訳（時計のほうが新しい）を知らせるのに使う
    /// （PLC エミュレータの clock_spawn.h の running_clock_version と同じ）
    /// </summary>
    public static uint RunningVersion(int inst)
    {
        var m = OpenFileMappingW(FileMapRead, false, $"Local\\EMU_CLOCK_{inst}");
        if (m == IntPtr.Zero)
        {
            return 0;
        }
        uint version = 0;
        var v = MapViewOfFile(m, FileMapRead, 0, 0, (UIntPtr)Size);
        if (v != IntPtr.Zero)
        {
            var b = (byte*)v;
            if ((*(uint*)(b + OfsMagic) == Magic) && (Volatile.Read(ref *(int*)(b + OfsRunState)) != RunStateStopped))
            {
                version = *(uint*)(b + OfsVersion);
            }
            UnmapViewOfFile(v);
        }
        CloseHandle(m);
        return version;
    }

    /// <summary>
    /// 時計のプロセスがまだいて、止まっていないか（新しい時計が表を引き継いだ時は、そちらを見る）
    /// </summary>
    public bool ClockAlive()
    {
        if ((h == null) || (*(uint*)(h + OfsMagic) != Magic) || (RunState == RunStateStopped))
        {
            return false;
        }
        var pid = Volatile.Read(ref *(uint*)(h + OfsClockPid));
        if (pid != clockPid)
        {
            if (clockProc != IntPtr.Zero)
            {
                CloseHandle(clockProc);
            }
            clockPid = pid;
            clockProc = OpenProcess(Synchronize, false, clockPid);
        }
        return (clockProc != IntPtr.Zero) && (WaitForSingleObject(clockProc, 0) == WaitTimeout);
    }

    /// <summary>時計のプロセスの番号（入れ替わりを見るため）</summary>
    public uint ClockPid => (h == null) ? 0 : Volatile.Read(ref *(uint*)(h + OfsClockPid));

    /// <summary>
    /// 空いている席を取る。time_us = start、next_us = startNext。取れた席（無ければ -1）。
    /// 席は StateJoining（版 1 の時計にも空きでない印として効く）で取り、中身を全部書いてから最後に StateUsed にする
    /// （先に StateUsed にすると、時計が書く前の time_us（0）を読んで、遅れた参加者として時刻を戻すことがある。2026-11-16）。
    /// 版 2 では epoch_ack[自分] に今の epoch も書く。flags は 0（KMX は時刻をずらせる。FIXED にしない）
    /// </summary>
    public int Join(int kind, string name, ulong start, ulong startNext)
    {
        for (var k = 1; k < Slots; k++)
        {
            var s = SlotPtr(k);
            if (Interlocked.CompareExchange(ref *(int*)(s + SlState), StateJoining, StateFree) != StateFree)
            {
                continue;
            }
            *(uint*)(s + SlPid) = myPid;
            *(ushort*)(s + SlKind) = (ushort)kind;
            *(ushort*)(s + SlFlags) = 0;
            *(uint*)(s + SlRecvMask) = 0;
            var bytes = System.Text.Encoding.ASCII.GetBytes(name ?? "");
            for (var i = 0; i < NameSize; i++)
            {
                s[SlName + i] = (i < Math.Min(bytes.Length, NameSize - 1)) ? bytes[i] : (byte)0;
            }
            Wr64(s + SlWait, 0);
            Wr64(s + SlTime, start);
            Wr64(s + SlNext, startNext);
            Wr64(s + SlHeartbeat, GetTickCount64());
            if (Version >= 2)
            {
                epochSeen = Volatile.Read(ref *(uint*)(h + OfsEpoch));
                Interlocked.Exchange(ref *(int*)(h + OfsEpochAck + 4 * k), (int)epochSeen);
            }
            Interlocked.MemoryBarrier();
            Interlocked.Exchange(ref *(int*)(s + SlState), StateUsed);
            Me = k;
            return k;
        }
        return -1;
    }

    /// <summary>
    /// 版 2：前に当てた後で、時計が時刻を動かしたか。動かしていれば true と shiftUs（新しい時計の時刻 − 前の時計の時刻）。
    /// 当てたら（自分の時計への差を shiftUs ずらし、time・next を出し直したら）EpochAck を呼ぶ。1 秒呼ばないと席を外される
    /// </summary>
    public bool EpochChanged(out long shiftUs)
    {
        shiftUs = 0;
        if ((Version < 2) || (h == null))
        {
            return false;
        }
        var e = Volatile.Read(ref *(uint*)(h + OfsEpoch));
        if (e == epochSeen)
        {
            return false;
        }
        Interlocked.MemoryBarrier();
        shiftUs = Interlocked.Read(ref *(long*)(h + OfsShiftUs));
        return true;
    }

    /// <summary>
    /// 版 2：今の epoch を当て終わったと知らせ、時計を起こす
    /// </summary>
    public void EpochAck()
    {
        if ((Version < 2) || (h == null))
        {
            return;
        }
        epochSeen = Volatile.Read(ref *(uint*)(h + OfsEpoch));
        Interlocked.MemoryBarrier();
        // 席を外された後は、その席はもう他の参加者の物かもしれないので書かない（入り直す時に Join が書く）
        if ((Me > 0) && !SeatLost())
        {
            Interlocked.Exchange(ref *(int*)(h + OfsEpochAck + 4 * Me), (int)epochSeen);
        }
        if (clk != IntPtr.Zero)
        {
            SetEvent(clk);
        }
    }

    /// <summary>生きている印（1 秒に 1 回以上）</summary>
    public void Heartbeat()
    {
        if (Me > 0)
        {
            Wr64(SlotPtr(Me) + SlHeartbeat, GetTickCount64());
        }
    }

    /// <summary>
    /// 自分の席を外されたか（デバッガで長く止まった時など。心拍が 3 秒切れると時計が外す）
    /// </summary>
    public bool SeatLost()
    {
        if (Me <= 0)
        {
            return true;
        }
        var s = SlotPtr(Me);
        return (SlotState(Me) != StateUsed) || (*(uint*)(s + SlPid) != myPid);
    }

    /// <summary>
    /// 進み具合を出し、それで進めるようになった席を起こす
    /// </summary>
    public void Publish(ulong timeUs, ulong nextUs)
    {
        if (Me <= 0)
        {
            return;
        }
        var me = SlotPtr(Me);
        Wr64(me + SlTime, timeUs);
        Wr64(me + SlNext, nextUs);
        Interlocked.MemoryBarrier();
        for (var k = 1; k < Slots; k++)
        {
            if ((k == Me) || (SlotState(k) != StateUsed))
            {
                continue;
            }
            var w = Rd64(SlotPtr(k) + SlWait);
            if ((w != 0) && (w <= nextUs) && (wake[k] != IntPtr.Zero))
            {
                SetEvent(wake[k]);
            }
        }
    }

    /// <summary>
    /// 席を返し、待っている全員を起こす（その人たちが自分を待っていたかもしれないので）
    /// </summary>
    public void Leave()
    {
        if ((Me > 0) && (h != null))
        {
            var s = SlotPtr(Me);
            Wr64(s + SlWait, 0);
            if (*(uint*)(s + SlPid) == myPid)
            {
                Interlocked.CompareExchange(ref *(int*)(s + SlState), StateFree, StateUsed);
            }
            Interlocked.MemoryBarrier();
            for (var k = 1; k < Slots; k++)
            {
                if ((k != Me) && (SlotState(k) == StateUsed) && (Rd64(SlotPtr(k) + SlWait) != 0) && (wake[k] != IntPtr.Zero))
                {
                    SetEvent(wake[k]);
                }
            }
            if (clk != IntPtr.Zero)
            {
                SetEvent(clk);
            }
        }
        Me = -1;
    }

    /// <summary>
    /// 時計へ命令を送る（倍率・一時停止・再開・コマ送り）。命令の口は全員で一つなので、
    /// cmd_lock を取る → 前の命令が済む（cmd_ack == cmd_seq）のを待つ → 書く → cmd_seq +1 → cmd_lock を返す → CLK の順。
    /// ロックと前の命令は合わせて 0.5〜1 秒まで待つ（ロックを持ったまま落ちた送り手は 0.5 秒で上書きする）。
    /// 待つので、描画のスレッドからは呼ばない
    /// </summary>
    public bool Command(uint cmd, double rate = 0, ulong stepUs = 0)
    {
        if (h == null)
        {
            return false;
        }
        var t0 = GetTickCount64();
        while (Interlocked.CompareExchange(ref *(int*)(h + OfsCmdLock), (int)myPid, 0) != 0)
        {
            if (GetTickCount64() - t0 > 500)
            {
                Interlocked.Exchange(ref *(int*)(h + OfsCmdLock), (int)myPid);
                break;
            }
            Thread.Sleep(1);
        }
        while ((Volatile.Read(ref *(uint*)(h + OfsCmdAck)) != Volatile.Read(ref *(uint*)(h + OfsCmdSeq)))
            && (GetTickCount64() - t0 < 1000))
        {
            if (clk != IntPtr.Zero)
            {
                SetEvent(clk);
            }
            Thread.Sleep(1);
        }
        Volatile.Write(ref *(uint*)(h + OfsCmd), cmd);
        Volatile.Write(ref *(double*)(h + OfsCmdRate), rate);
        Wr64(h + OfsCmdStep, stepUs);
        Interlocked.MemoryBarrier();
        Interlocked.Increment(ref *(int*)(h + OfsCmdSeq));
        Interlocked.Exchange(ref *(int*)(h + OfsCmdLock), 0);
        if (clk != IntPtr.Zero)
        {
            SetEvent(clk);
        }
        return true;
    }

    public void Dispose()
    {
        Leave();
        for (var k = 0; k < Slots; k++)
        {
            if (wake[k] != IntPtr.Zero)
            {
                CloseHandle(wake[k]);
                wake[k] = IntPtr.Zero;
            }
        }
        if (clk != IntPtr.Zero)
        {
            CloseHandle(clk);
            clk = IntPtr.Zero;
        }
        if (clockProc != IntPtr.Zero)
        {
            CloseHandle(clockProc);
            clockProc = IntPtr.Zero;
        }
        if (h != null)
        {
            UnmapViewOfFile((IntPtr)h);
            h = null;
        }
        if (map != IntPtr.Zero)
        {
            CloseHandle(map);
            map = IntPtr.Zero;
        }
    }

    private const uint FileMapAllAccess = 0x000F001F;
    private const uint FileMapRead = 0x0004;
    private const uint EventModifyState = 0x0002;
    private const uint Synchronize = 0x00100000;
    private const uint WaitTimeout = 0x00000102;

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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    [DllImport("kernel32.dll")]
    private static extern ulong GetTickCount64();
#else
    public static EmuClockConn TryOpen(int inst) => null;
    public static uint RunningVersion(int inst) => 0;
    public bool ClockAlive() => false;
    public uint ClockPid => 0;
    public int Join(int kind, string name, ulong start, ulong startNext) => -1;
    public void Heartbeat() { }
    public bool SeatLost() => true;
    public void Publish(ulong timeUs, ulong nextUs) { }
    public void Leave() { Me = -1; }
    public bool Command(uint cmd, double rate = 0, ulong stepUs = 0) => false;
    public bool EpochChanged(out long shiftUs) { shiftUs = 0; return false; }
    public void EpochAck() { }
    public void Dispose() { }
#endif

    #region 読むだけ
    /// <summary>時計の状態（RunStateRun / Paused / Stopped）</summary>
    public int RunState => (h == null) ? RunStateStopped : Volatile.Read(ref *(int*)(h + OfsRunState));

    /// <summary>時計の倍率（0 以下は最速）</summary>
    public double Rate => (h == null) ? 0 : Volatile.Read(ref *(double*)(h + OfsRate));

    /// <summary>時計が測った進み方（直近 1 秒の 仮想 ÷ 実時間）</summary>
    public double EffRatio => (h == null) ? 0 : Volatile.Read(ref *(double*)(h + OfsEffRatio));

    /// <summary>時計の今の仮想時刻（席 0 の time_us。新しく入る参加者はここから始める）</summary>
    public ulong ClockTime => (h == null) ? 0 : Rd64(SlotPtr(0) + SlTime);

    /// <summary>
    /// 版 2：席 k が時計の最新の epoch を当て終わっているか（版 1 はいつも true）。
    /// 当て終わっていない席の time_us・next_us は前の時計の時刻のままなので使わない
    /// </summary>
    private bool SeatAcked(int k)
    {
        return (Version < 2) || (k == 0)
            || (Volatile.Read(ref *(uint*)(h + OfsEpochAck + 4 * k)) == Volatile.Read(ref *(uint*)(h + OfsEpoch)));
    }

    /// <summary>
    /// 参加者の時刻：自分と時計（席 0）を除いた、入っている参加者の time_us の最小。
    /// ほかに誰もいなければ席 0 の time_us（MICKS_PLC_n の micks_time_us と同じ意味）。
    /// 版 2 で時計が時刻を動かした直後、まだ当て終わっていない参加者は数えない（前の時刻のままなので）。
    /// count は数えた参加者の数
    /// </summary>
    public ulong ParticipantsTime(out int count)
    {
        count = 0;
        if (h == null)
        {
            return 0;
        }
        var min = ulong.MaxValue;
        for (var k = 1; k < Slots; k++)
        {
            if ((k == Me) || (SlotState(k) != StateUsed) || !SeatAcked(k))
            {
                continue;
            }
            var t = Rd64(SlotPtr(k) + SlTime);
            count++;
            if (t < min)
            {
                min = t;
            }
        }
        return (count > 0) ? min : ClockTime;
    }

    /// <summary>
    /// ほかの席（時計を含む）の next_us の最小：自分がこの時刻までの入力を使ってよい
    /// </summary>
    public ulong Allowed()
    {
        var min = Inf;
        if (h == null)
        {
            return 0;
        }
        for (var k = 0; k < Slots; k++)
        {
            if ((k == Me) || (SlotState(k) != StateUsed))
            {
                continue;
            }
            // 版 2：まだ最新の epoch を当てていない席は、next_us を 0 とみなす（待つ）
            var n = SeatAcked(k) ? Rd64(SlotPtr(k) + SlNext) : 0;
            if (n < min)
            {
                min = n;
            }
        }
        return min;
    }

    /// <summary>ログに出す、入っている参加者の一覧（例 "1:MICKS 2:PLC1"）</summary>
    public string Seats()
    {
        if (h == null)
        {
            return "";
        }
        var sb = new System.Text.StringBuilder();
        for (var k = 1; k < Slots; k++)
        {
            if (SlotState(k) != StateUsed)
            {
                continue;
            }
            var s = SlotPtr(k);
            var len = 0;
            while ((len < NameSize) && (s[SlName + len] != 0))
            {
                len++;
            }
            var name = System.Text.Encoding.ASCII.GetString(s + SlName, len);
            sb.Append(sb.Length > 0 ? " " : "").Append(k).Append(':').Append(name).Append(k == Me ? "(me)" : "");
        }
        return sb.ToString();
    }
    #endregion 読むだけ
}
