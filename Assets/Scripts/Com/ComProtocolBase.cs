using Parameters;
using System.Collections;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using static Parameters.PostgresSetting;
using System;
using static KssBaseScript;
using System.Linq;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;
using Opc.Ua.Server;
using TMPro;
using System.Text.RegularExpressions;
using System.Xml.Linq;

public class ComProtocolBase : ComBaseScript, ITagCom
{
    #region クラス定義
    protected class ConnectionBase
    {
        /// <summary>
        /// ロック用オブジェクト
        /// </summary>
        public object lockObj = new object();
    }

    protected class TcpConnection : ConnectionBase
    {
        /// <summary>
        /// TCPクライアント
        /// </summary>
        public TcpClient _tcpClient;
        /// <summary>
        /// TCP送受信用ストリーム
        /// </summary>
        public NetworkStream _tcpStream;
    }

    protected class UdpConnection : ConnectionBase
    {
        /// <summary>
        /// UDPソケット
        /// </summary>
        public Socket _udpSocket;
        /// <summary>
        /// 宛先
        /// </summary>
        public IPEndPoint RemoteEndPoint;
    }

    protected class OpcUaConnection : ConnectionBase
    {
#nullable enable
        public Opc.Ua.Client.Session? session;
#nullable disable
    }
    #endregion クラス定義

    /// <summary>
    /// サーバー名
    /// </summary>
    public string Name { get { return dbIpAddress + ":" + dbPort.ToString(); } }

    /// <summary>
    /// 動いている外部通信（応答遅れの計測で、タグの通信先を探すため）
    /// </summary>
    private static readonly List<ComProtocolBase> instances = new();

    /// <summary>
    /// エミュレータの接続先が持つタグ（タグ名→その通信）。
    /// エミュレータどうし（PLC エミュレータと MICKS エミュレータ）は共有メモリで CC-Link のデバイスを受け渡すので、
    /// データ交換設定でその間を写す項目は使わない（同じ値を 2 つの経路で書くとばたつき、仮想時間ともずれるため）
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ComProtocolBase> emulatorTags = new();

    /// <summary>
    /// エミュレータの接続先のタグのうち、CC-Link のデバイス（MICKS の RX/RY/RWr/RWw）の物。
    /// エミュレータが共有メモリで受け渡すのはこれだけ（MICKS の X/Y/M と PLC の間をつなぐ配線の写しは今までどおり KMX が行う）
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> emulatorCcLinkTags = new();

    /// <summary>CC-Link のデバイスの種類（MICKS）</summary>
    private static readonly HashSet<string> ccLinkRegisterTypes = new() { "RX", "RY", "RWr", "RWw", "RWrB", "RWwB" };

    /// <summary>エミュレータどうしの写しを使わないことをログに出したか</summary>
    private bool emulatorBridgeLogged;

    /// <summary>前の周に止めた配線の中継の件数（変わった時だけログに出す。最初はエミュレータの配線の写しがある時だけ出るよう 0）</summary>
    private int lastPioSkipped;

    /// <summary>
    /// データ交換の項目が、エミュレータどうしで CC-Link のデバイスを写す物か（このつなぎ先もエミュレータの時だけ）
    /// </summary>
    private bool IsEmulatorBridge(string input, string output)
    {
        if ((directData == null) || !directData.isEmulator || string.IsNullOrEmpty(input))
        {
            return false;
        }
        var inTag = BaseTag(input);
        if (!emulatorTags.TryGetValue(inTag, out var owner) || ReferenceEquals(owner, this))
        {
            return false;
        }
        return emulatorCcLinkTags.ContainsKey(inTag) || emulatorCcLinkTags.ContainsKey(BaseTag(output));
    }

    /// <summary>
    /// データ交換の項目が、エミュレータどうしの配線（パラレル I/O）の写しかを見分けて印を付ける。
    /// MICKS の Y → PLC と、PLC → MICKS の X だけが当たる（SIM の読み替えの M50x などへの写しは当たらない＝残す）
    /// </summary>
    private void ClassifyPio(DataExchange d)
    {
        d.PioKind = 0;
        if ((directData == null) || !directData.isEmulator || (d.Input == null) || (d.Output == null))
        {
            return;
        }
        if (!emulatorTags.TryGetValue(BaseTag(d.InputTag), out var owner) || ReferenceEquals(owner, this))
        {
            return;
        }
        if ((owner is ComMicks) && !(this is ComMicks) && IsBitDevice(d.Input.Device, "Y", out _))
        {
            // MICKS の Y（出力）→ PLC
            d.PioKind = 1;
            d.PioInst = owner.MicksInstance;
        }
        else if ((this is ComMicks) && !(owner is ComMicks) && IsBitDevice(d.Output.Device, "X", out var bit))
        {
            // PLC → MICKS の X（入力）
            d.PioKind = 2;
            d.PioBit = bit;
            d.PioInst = MicksInstance;
        }
    }

    /// <summary>
    /// 配線の写しのうち、今 PLC エミュレータが受け持っている物か
    /// （MICKS の Y → PLC は印に何か立っていれば、PLC → MICKS の X n はビット n が立っている時）
    /// </summary>
    private static bool IsPioHandled(DataExchange d)
    {
        // MICKS ごと（1 台の PLC に MICKS が何台もつながる構成）に、その MICKS の印で決める
        return ((d.PioKind == 1) && EmuTimeLink.IsPioActiveFor(d.PioInst))
            || ((d.PioKind == 2) && EmuTimeLink.IsPioXFor(d.PioInst, d.PioBit));
    }

    /// <summary>
    /// この接続先の MICKS エミュレータのインスタンス番号（ポート 2002＋10×(n−1) から。MICKS のエミュレータでなければ 0）
    /// </summary>
    private int MicksInstance => ((this is ComMicks) && (directData != null) && directData.isEmulator)
        ? EmuTimeLink.InstanceFromMicksPort(directData.PortNo) : 0;

    /// <summary>
    /// デバイス（"X1A" など。MICKS の X・Y は 16 進）が、その種類のビットか
    /// </summary>
    private static bool IsBitDevice(string device, string type, out int no)
    {
        no = 0;
        return !string.IsNullOrEmpty(device) && device.StartsWith(type) && (device.Length > type.Length) &&
               int.TryParse(device.Substring(type.Length), System.Globalization.NumberStyles.HexNumber, null, out no);
    }

    /// <summary>
    /// 交換の項目のタグ名（末尾の :ビット番号 を除く）
    /// </summary>
    private static string BaseTag(string tag)
    {
        // 正規表現を使わない（^(.*?):(\d+)$ と同じ）。ビット指定が無ければそのまま返し、文字列を作らない
        if (string.IsNullOrEmpty(tag))
        {
            return "";
        }
        int colon = tag.LastIndexOf(':');
        if ((colon < 0) || (colon >= tag.Length - 1))
        {
            return tag;
        }
        for (int i = colon + 1; i < tag.Length; i++)
        {
            if ((tag[i] < '0') || (tag[i] > '9'))
            {
                return tag;
            }
        }
        return tag.Substring(0, colon);
    }

    /// <summary>
    /// この通信が覚えさせたエミュレータのタグを消す
    /// </summary>
    private void ForgetEmulatorTags()
    {
        foreach (var key in emulatorTags.Where(d => ReferenceEquals(d.Value, this)).Select(d => d.Key).ToList())
        {
            emulatorTags.TryRemove(key, out _);
            emulatorCcLinkTags.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// 最後に終わった受信を始めた時刻（Stopwatch.GetTimestamp）。この時点の PLC の値を取り込んでいる
    /// </summary>
    public long lastRecvStartTs { get; private set; }

    /// <summary>
    /// 最後に終わった送信を始めた時刻（Stopwatch.GetTimestamp）。この時点のタグの値を送っている
    /// </summary>
    public long lastSendStartTs { get; private set; }

    /// <summary>
    /// 最後に終わった送信の完了時刻（Stopwatch.GetTimestamp）
    /// </summary>
    public long lastSendDoneTs { get; private set; }

    /// <summary>
    /// サーバー名（タグの Database）から外部通信を探す
    /// </summary>
    public static ComProtocolBase FindByName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }
        // 通信スレッドからも呼ぶので、Unity の == null は使わず参照で比べる
        return instances.Find(d => !ReferenceEquals(d, null) && d.Name == name);
    }

    /// <summary>
    /// タグを読み書きする外部通信を探す（直接通信は同じ DB の接続先が全部同じ名前なので、タグを登録した通信を使う。
    /// 登録した通信が分からないタグは名前で探す）
    /// </summary>
    public static ComProtocolBase FindByTag(TagInfo tag)
    {
        if (ReferenceEquals(tag, null))
        {
            return null;
        }
        if (tag.Owner is ComProtocolBase owner)
        {
            return owner;
        }
        return FindByName(tag.Database);
    }

    /// <summary>
    /// IPアドレス
    /// </summary>
    protected string dbIpAddress;

    /// <summary>
    /// ポート番号
    /// </summary>
    protected int dbPort;

    /// <summary>
    /// エンドポイントURL
    /// </summary>
    protected string endpointUrl { get; set; }

    /// <summary>
    /// ネームスペースインデックス
    /// </summary>
    protected ushort namespaceIndex;

    /// <summary>
    /// データ
    /// </summary>
    protected KmxDirectData directData;

    /// <summary>直接通信の接続先（直接通信でなければ null）</summary>
    public KmxDirectData DirectData => directData;

    /// <summary>
    /// Ping応答
    /// </summary>
    [SerializeField]
    protected bool IsPing;

    /// <summary>
    /// 接続済み
    /// </summary>
    [SerializeField]
    protected bool IsConnected;

    /// <summary>
    /// 接続しているか（リニアのシャトル制御が通信断を見るのに使う）
    /// </summary>
    public bool Connected => IsConnected;

    /// <summary>
    /// 送信カウンタ
    /// </summary>
    [SerializeField]
    protected ProcessStopWatch swRecieve;

    /// <summary>
    /// 送信カウンタ
    /// </summary>
    [SerializeField]
    protected ProcessStopWatch swSend;

    /// <summary>
    /// 交換カウンタ
    /// </summary>
    [SerializeField]
    protected int ExDataNum;

    /// <summary>
    /// 処理中
    /// </summary>
    protected bool IsProcessing;

    /// <summary>
    /// 書き込み処理中
    /// </summary>
    protected bool IsWriteProcessing;

    /// <summary>
    /// OPC UA接続処理中
    /// </summary>
    protected bool IsOpcUaConnecting;

    /// <summary>
    /// TCPコネクション
    /// </summary>
    protected TcpConnection tcp = new();

    /// <summary>
    /// UDPコネクション
    /// </summary>
    protected UdpConnection udp = new();

    /// <summary>
    /// UDPコネクション
    /// </summary>
    protected OpcUaConnection opcua = new();

    /// <summary>
    /// Ping間隔
    /// </summary>
    private float pingInterval = 5f;

    /// <summary>
    /// ロック用オブジェクト
    /// </summary>
    private object m_PingLock = new();

    /// <summary>
    /// ロック用オブジェクト
    /// </summary>
    protected object m_ComLock = new();

    /// <summary>
    /// 受信タイプアウト(msec)
    /// </summary>
    protected const int _RCVTIMEOUT = 3000;

    /// <summary>
    /// 受信データ
    /// </summary>
    protected List<DBSetting> rcvDatas = new();

    /// <summary>
    /// 送信データ
    /// </summary>
    protected List<DBSetting> sndDatas = new();

    /// <summary>
    /// 受信用タグ
    /// </summary>
    protected Dictionary<string, List<KMXDBSetting>> dctReadSortedTags1 = new();

    /// <summary>
    /// 受信用タグ(送信用)
    /// </summary>
    protected Dictionary<string, List<KMXDBSetting>> dctReadSortedTags2 = new();

    /// <summary>
    /// 送信用タグ
    /// </summary>
    protected Dictionary<string, List<KMXDBSetting>> dctWriteSortedTags = new();

    /// <summary>
    /// 登録したタグリスト
    /// </summary>
    private List<string> lstRegTag = new();

    /// <summary>
    /// 登録したタグ（機番とタグ名。1 つの接続先を何個かの機番で使う時に、データ交換をその機番のタグで選ぶため）
    /// </summary>
    private HashSet<string> hsRegMechTag = new();

    /// <summary>
    /// タグを登録する機番（タグに機番が書かれていなければ、接続先の機番）
    /// </summary>
    protected string MechOf(KMXDBSetting dbSetting)
    {
        return string.IsNullOrEmpty(dbSetting?.mechId) ? dataExchange.mechId : dbSetting.mechId;
    }

    /// <summary>
    /// 機番とタグ名の鍵
    /// </summary>
    private static string MechTagKey(string mech, string tag) => mech + "\n" + tag;

    /// <summary>
    /// 別の機番のタグと同じデバイスなので、同じ値の入れ物を使わせた点数（ログ用）
    /// </summary>
    private int sharedTagCount;

    /// <summary>
    /// データ交換の作成でタグが見つからなかったもの（ログ用）
    /// </summary>
    private readonly List<string> exMissing = new();

    /// <summary>
    /// データ交換の作成の結果を出したか
    /// </summary>
    private bool exBuildLogged;

    /// <summary>
    /// データ交換を作り終えたか（つながる物が 0 件でも、毎フレーム作り直さないように）
    /// </summary>
    private bool exBuilt;

    /// <summary>
    /// タグが見つからず作り直しを待っている時の、次に作り直す時刻（実時間）
    /// </summary>
    private float exRetryAt;

    /// <summary>
    /// タグが見つからず作り直した回数
    /// </summary>
    private int exTries;

    /// <summary>
    /// 機番ごとの登録の様子をログに出す（1 つの接続先を何個かの機番で使う時の確認用）
    /// </summary>
    private void LogMechTags()
    {
        var parts = new List<string>();
        foreach (var g in directData.tags.GroupBy(d => MechOf(d)))
        {
            var mech = g.Key;
            var reg = hsRegMechTag.Count(d => d.StartsWith(mech + "\n"));
            var ex = dataExchange.datas.Count(d => (string.IsNullOrEmpty(d.mechId) ? dataExchange.mechId : d.mechId) == mech);
            parts.Add($"{mech}: タグ {g.Count()}（読 {g.Count(d => !d.IsWrite)}・書 {g.Count(d => d.IsWrite)}）登録 {reg} 点・データ交換 {ex} 件");
        }
        // 受信のまとまりの中で、値の入れ物が見つからなかった点（受信しても値が捨てられる）
        var nullValues = new List<string>();
        foreach (var tags in dctReadSortedTags1)
        {
            foreach (var chunk in tags.Value)
            {
                var n = chunk.values.Count(d => d == null);
                if (n > 0)
                {
                    nullValues.Add($"{MechOf(chunk)} {chunk.RegisterType}{chunk.RegisterNo}+{chunk.DataCount} の {n} 点");
                }
            }
        }
        Debug.Log($"[ComMechs] {GetType().Name} {Server}:{Port}（DB {Name}・接続先の機番 {directData.mechId}） " +
            $"{string.Join(" / ", parts)} / 別の機番と共有 {sharedTagCount} 点" +
            (nullValues.Count > 0 ? $" / 入れ物なし {string.Join(", ", nullValues.Take(10))}{(nullValues.Count > 10 ? $" ほか {nullValues.Count - 10} 件" : "")}" : ""));
    }

    /// <summary>
    /// 受信バッファ
    /// </summary>
    protected byte[] readBuff;

    /// <summary>
    /// 直接通信キャンバス
    /// </summary>
    protected GameObject directCanvas;

    /// <summary>
    /// PING
    /// </summary>
    protected TextMeshProUGUI txtPing;

    /// <summary>
    /// 接続状態
    /// </summary>
    protected TextMeshProUGUI txtConnected;

    /// <summary>
    /// 通信サイクル
    /// </summary>
    protected TextMeshProUGUI txtCycle;

    /// <summary>
    /// 直接通信
    /// </summary>
    public bool IsDirect
    {
        get
        {
            return directData != null;
        }
    }

    /// <summary>
    /// ビットレジスタ定義
    /// </summary>
    protected virtual List<string> regTypeBit
    {
        get
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// 16進ビットレジスタ定義
    /// </summary>
    protected virtual List<string> regTypeBit16
    {
        get
        {
            return new List<string>();
        }
    }


    /// <summary>
    /// 16bitレジスタ定義
    /// </summary>
    protected virtual List<string> regTypeData16
    {
        get
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// 32bitレジスタ定義
    /// </summary>
    protected virtual List<string> regTypeData32
    {
        get
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// 64bitレジスタ定義
    /// </summary>
    protected virtual List<string> regTypeData64
    {
        get
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// プログラム番号が存在するレジスタ定義
    /// </summary>
    protected virtual List<string> regTypeExistPrg
    {
        get
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// 一括受信カウント
    /// </summary>
    public virtual int BULK_RCV_COUNT
    {
        get
        {
            return 900;
        }
    }

    /// <summary>
    /// 一括受信カウント
    /// </summary>
    public virtual int BIT_COUNT
    {
        get
        {
            return 16;
        }
    }

    /// <summary>
    /// バッファ最大サイズ
    /// </summary>
    protected virtual int LAN_BUFF_MAX
    {
        get
        {
            return 4096;
        }
    }

    /// <summary>
    /// MCプロトコルか
    /// </summary>
    protected bool isMcProtocol
    {
        get
        {
            return GetType() == typeof(ComMcProtocol);
        }
    }

    /// <summary>
    /// 通信スレッド（受信・送信・接続を描画のフレームと関係なく回す）
    /// </summary>
    private Thread comThread;

    /// <summary>
    /// 通信スレッドを続けるか
    /// </summary>
    private volatile bool isComThreadRunning;

    /// <summary>
    /// コンポーネントが有効か（enabled は Unity の API でメインスレッドからしか読めないため、コルーチンで写す）
    /// </summary>
    private volatile bool isComEnabled;

    /// <summary>
    /// 時間が止まっているか（Time.timeScale=0。履歴表示など）。
    /// 止まっている間は描画側の動作も止まるので、通信スレッドの判定も止める（以前と同じく完了IOも進めない）
    /// </summary>
    public static volatile bool isTimeStopped;

    /// <summary>
    /// 履歴（Prev/Next）を表示しているか。
    /// 表示中は KMX の判定が止まるので、エミュレータへ「ここまで処理した」を出さない（エミュレータも先行分の先で止まる）。
    /// isTimeStopped で決めないのは、エミュレータが止まった時にも EmuTimeLink が timeScale=0 にするため（それで出さないと互いに待って動かなくなる）
    /// </summary>
    private static volatile bool isHistoryViewing;

    /// <summary>
    /// 通信スレッドで、受信の直後・送信の直前に呼ぶ判定（外部通信のシリンダの開始・完了IO）。引数は呼んだ時刻(Stopwatch.GetTimestamp)
    /// </summary>
    private readonly List<Action<long>> tickers = new();

    /// <summary>
    /// 判定の一覧の写し（通信スレッドはロックせずにこれを回す）
    /// </summary>
    private volatile Action<long>[] tickerArray = new Action<long>[0];

    /// <summary>
    /// 判定で例外が出た回数（ログを絞るため）
    /// </summary>
    private int tickerErrorCount;

    /// <summary>
    /// 判定を登録する
    /// </summary>
    public void AddTicker(Action<long> ticker)
    {
        lock (tickers)
        {
            if (!tickers.Contains(ticker))
            {
                tickers.Add(ticker);
                tickerArray = tickers.ToArray();
            }
        }
    }

    /// <summary>
    /// 判定の登録を外す
    /// </summary>
    public void RemoveTicker(Action<long> ticker)
    {
        lock (tickers)
        {
            if (tickers.Remove(ticker))
            {
                tickerArray = tickers.ToArray();
            }
        }
    }

    /// <summary>
    /// 登録された判定を呼ぶ（通信スレッド）
    /// </summary>
    private void RunTickers()
    {
        if (isTimeStopped)
        {
            return;
        }
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var ticker in tickerArray)
        {
            try
            {
                ticker(now);
            }
            catch (Exception e)
            {
                // 1件の例外で他のユニットの判定まで止めない。ログは最初と一定回数ごとに絞る
                tickerErrorCount++;
                if ((tickerErrorCount == 1) || ((tickerErrorCount % 500) == 0))
                {
                    UnityEngine.Debug.LogError($"[通信スレッド] {GetType().Name} {Name}: 判定で例外（{tickerErrorCount}回目・処理は継続）: {e}");
                }
            }
        }
    }

    protected override void Update()
    {
        base.Update();
        isTimeStopped = Time.timeScale == 0f;
        isHistoryViewing = (HistoryRecorder.Instance != null) && HistoryRecorder.Instance.IsViewing;
    }

    // Start is called before the first frame update
    protected override void Start()
    {
        swRecieve = new();
        swSend = new();
        instances.Add(this);
        StartCoroutine(DataUpdate());
        StartCoroutine(CheckPingLoop());
        StartComThread();
    }

    /// <summary>
    /// 切断
    /// </summary>
    protected override void OnDestroy()
    {
        instances.Remove(this);
        ForgetEmulatorTags();
        EmuTimeLink.RemoveComClient(this);
        isComThreadRunning = false;
        Disconnect();
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        isComEnabled = true;
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        // GameObject ごと無効になるとコルーチンが止まり isComEnabled を写せないので、ここで止める
        isComEnabled = false;
    }

    /// <summary>
    /// 通信スレッド開始。
    /// 以前は受信・送信のきっかけをメインスレッドのコルーチンで作っていたため、PC が重く描画が遅れたり
    /// 止まったりすると、その分 PLC とのやり取りも遅れた（シリンダの完了IOが間に合わず PLC 側で詰まり判定）
    /// </summary>
    private void StartComThread()
    {
        isComEnabled = enabled;
        isComThreadRunning = true;
        comThread = new Thread(ComThreadLoop)
        {
            IsBackground = true,
            Name = $"Com {GetType().Name} {Name}",
            Priority = System.Threading.ThreadPriority.AboveNormal,
        };
        comThread.Start();
    }

    /// <summary>
    /// 通信スレッド本体：受信 → 送信 を Cycle の周期で回す（未接続なら接続）
    /// </summary>
    private void ComThreadLoop()
    {
        long prvLoopStartTs = 0;
        long prvSleepMs = 0;
        while (isComThreadRunning)
        {
            var loopStartTs = System.Diagnostics.Stopwatch.GetTimestamp();
            // 周期の残りだけ待つ（Cycle が 30ms 未満は以前の FixedUpdate ごとと同じ 20ms）
            var period = Cycle < 30 ? 20 : Cycle;
            if (prvLoopStartTs != 0)
            {
                // 通信スレッド自体が止まっていないかの確認（描画が止まっても通信スレッドが動いているか）。
                // 前の周の開始から、この周の開始までが周期より大きく空いたらログに出す
                var gapMs = (loopStartTs - prvLoopStartTs) * 1000 / System.Diagnostics.Stopwatch.Frequency;
                if (gapMs > period + ComGapLogThresholdMs)
                {
                    UnityEngine.Debug.Log($"[通信スレッド] {GetType().Name} {Name}: 周期 {period}ms のところ {gapMs}ms 空きました" +
                        $"（前の周：受信 {swRecieve.laps}ms・送信 {swSend.laps}ms・待ち {prvSleepMs}ms）");
                }
            }
            prvLoopStartTs = loopStartTs;
            if (isComEnabled && GlobalScript.isLoaded && !GlobalScript.isSystemRecorder)
            {
                ExchangeOnce();
            }
            var elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - loopStartTs) * 1000 / System.Diagnostics.Stopwatch.Frequency;
            prvSleepMs = Math.Max(1, period - elapsedMs);
            Thread.Sleep((int)prvSleepMs);
        }
    }

    /// <summary>
    /// 通信スレッドの周期がこれ以上空いたらログに出す(ms)
    /// </summary>
    private const long ComGapLogThresholdMs = 100;

    /// <summary>
    /// 前に出した通信の状態（同じ状態を続けて出さない）
    /// </summary>
    private string prvComState = "";

    /// <summary>
    /// 前に出した通信の例外（同じ例外を続けて出さない）
    /// </summary>
    private string prvComError = "";

    /// <summary>
    /// 通信の状態が変わった時だけログに出す（接続・受信の成否）
    /// </summary>
    private void LogComState(string state)
    {
        if (state == prvComState)
        {
            return;
        }
        prvComState = state;
        Debug.Log($"[ComState] {GetType().Name} {Server}:{Port}（接続先の機番 {directData?.mechId}）{state}");
    }

    /// <summary>
    /// 通信の例外をログに出す（同じものは続けて出さない。場所が分かるようにスタックトレースの先頭も出す）
    /// </summary>
    private void LogComError(string kind, System.Exception e)
    {
        var text = $"{kind}: {e.GetType().Name} {e.Message}";
        if (text == prvComError)
        {
            return;
        }
        prvComError = text;
        var stack = (e.StackTrace ?? "").Split('\n').Take(3).Select(d => d.Trim());
        Debug.LogWarning($"[ComError] {GetType().Name} {Server}:{Port} {text}\n{string.Join("\n", stack)}");
    }

    /// <summary>
    /// 1回分のやり取り（受信 → 判定 → 送信。未接続なら接続 → 判定）
    /// </summary>
    private void ExchangeOnce()
    {
        if (!IsConnected)
        {
            // つながっていない間は、エミュレータの時刻合わせに数えない（エミュレータを待たせない）
            EmuTimeLink.RemoveComClient(this);
            try
            {
                // 接続処理
                IsConnected = Connect();
                LogComState(IsConnected ? "接続しました" : "接続できません");
            }
            catch (System.Exception e)
            {
                CommonFunction.DebugLog($"通信エラー(接続): {e.Message}");
                LogComError("接続", e);
            }
            // 未接続でも動作中のシリンダは時間で進める
            RunTickers();
            return;
        }
        // エミュレータと時間を合わせている時は、この周の始めの仮想時刻まで処理したことを、周の終わりにエミュレータへ書く
        // （描画のフレームではなく通信の周で決めるので、描画が重くてもエミュレータを待たせない）
        // 履歴の表示中は出さない（0 は ComCycleDone が無視する）。処理した時刻がそこで止まり、エミュレータも止まる
        var emuCycleUs = ((directData != null) && directData.isEmulator && !isHistoryViewing) ? EmuTimeLink.ComCycleStart() : 0UL;
        try
        {
            // 受信処理
            swRecieve.cycle = swRecieve.sw.ElapsedMilliseconds;
            swRecieve.sw.Restart();
            var recvStartTs = System.Diagnostics.Stopwatch.GetTimestamp();
            if (Recieve())
            {
                swRecieve.laps = swRecieve.sw.ElapsedMilliseconds;
                lastRecvStartTs = recvStartTs;
                // DB登録済
                isRcvDb = true;
                LogComState("受信できています");
            }
            else
            {
                LogComState("受信に失敗しています");
            }
        }
        catch (System.Exception e)
        {
            CommonFunction.DebugLog($"通信エラー(受信): {e.Message}");
            LogComError("受信", e);
        }
        // 受け取った開始IOで動作を始め、時間が来た完了IOを ON にする（この周の送信で PLC へ届く）
        RunTickers();
        if (!isFirst && IsConnected)
        {
            try
            {
                // 書き込み処理
                swSend.cycle = swSend.sw.ElapsedMilliseconds;
                swSend.sw.Restart();
                var sendStartTs = System.Diagnostics.Stopwatch.GetTimestamp();
                if (Send())
                {
                    swSend.laps = swSend.sw.ElapsedMilliseconds;
                    lastSendStartTs = sendStartTs;
                    lastSendDoneTs = System.Diagnostics.Stopwatch.GetTimestamp();
                }
            }
            catch (System.Exception e)
            {
                CommonFunction.DebugLog($"通信エラー(送信): {e.Message}");
                LogComError("送信", e);
            }
        }
        if (IsConnected)
        {
            EmuTimeLink.ComCycleDone(this, emuCycleUs);
        }
        else
        {
            EmuTimeLink.RemoveComClient(this);
        }
    }

    /// <summary>
    /// データ更新
    /// </summary>
    protected IEnumerator DataUpdate()
    {
        while (true)
        {
            isComEnabled = this.enabled;
            if (this.enabled)
            {
                if (GlobalScript.isLoaded && !GlobalScript.isSystemRecorder)
                {
                    // データ交換処理
                    DataExchangeProcess();

                    // データ更新処理
                    RenewData();
                }
                var sw = new System.Diagnostics.Stopwatch();
                sw.Start();
                if (Cycle < 30)
                {
                    yield return new WaitForFixedUpdate();
                    //yield return null;
                }
                else
                {
                    yield return new WaitForSecondsRealtime(Cycle / 1000f);
                }
                waitTime = sw.ElapsedMilliseconds;
            }
            else
            {
                yield return new WaitForSecondsRealtime(Cycle / 1000f);
            }
            // キャンバス更新
            if (txtPing != null)
            {
                txtPing.text = IsPing.ToString();
            }
            if (txtConnected != null)
            {
                txtConnected.text = IsConnected.ToString();
            }
            if (txtCycle != null)
            {
                txtCycle.text = "R:" + swRecieve.cycle + (isClientMode ? "" : " / S:" + swSend.cycle);
            }
        }
    }

    /// <summary>
    /// データ交換処理
    /// </summary>
    protected override void DataExchangeProcess()
    {
        if ((dataExchange.datas.Count > 0) && (dataExchanges.Count == 0) && !exBuilt && (Time.realtimeSinceStartup >= exRetryAt))
        {
            // 初回データ作成。つながる物が 0 件の時、前は毎フレーム作り直していて重かった。
            // タグが見つからない物があれば 2 秒おきに（30 回まで）作り直し、そうでなければ作り終える
            initDatas.Clear();
            var skipped = 0;
            foreach (var data in dataExchange.datas)
            {
                if (!data.isInit && IsEmulatorBridge(data.input, data.output))
                {
                    // エミュレータどうしの CC-Link の写し（共有メモリで受け渡す）は使わない
                    skipped++;
                    continue;
                }
                DataExchange d = new DataExchange
                {
                    InputTag = data.input,
                    OutputTag = data.output,
                    MechId = string.IsNullOrEmpty(data.mechId) ? dataExchange.mechId : data.mechId
                };
                GetTagValue(Name, d.MechId, d.OutputTag, ref d.Output);
                if (d.Output != null)
                {
                    if (data.isInit)
                    {
                        // 初期化処理
                        d.InitValue = data.initValue;
                        initDatas.Add(d);
                    }
                    else
                    {
                        GetTagValue(Name, d.MechId, d.InputTag, ref d.Input);
                        if (d.Input != null)
                        {
                            ClassifyPio(d);
                            dataExchanges.Add(d);
                        }
                        else
                        {
                            exMissing.Add($"{d.MechId} 入力 {d.InputTag}");
                        }
                    }
                }
                else
                {
                    exMissing.Add($"{d.MechId} 出力 {d.OutputTag}");
                }

                /*
                var find = false;
                Match match = Regex.Match(data.output, @"^(.*?):(\d+)$");
                var tag = match.Success ? match.Groups[1].Value : data.output;
                if (GlobalScript.tagDatas[Name][dataExchange.mechId].ContainsKey(tag))
                {
                    d.Output = GlobalScript.tagDatas[Name][dataExchange.mechId][tag];
                    find = true;
                }
                if (find)
                {
                    if (data.isInit)
                    {
                        // 初期化処理
                        d.InitValue = data.initValue;
                        initDatas.Add(d);
                    }
                    else
                    {
                        // 通常交換
                        match = Regex.Match(data.input, @"^(.*?):(\d+)$");
                        tag = match.Success ? match.Groups[1].Value : data.input;
                        if (GlobalScript.tagDatas[Name][dataExchange.mechId].ContainsKey(tag))
                        {
                            d.Input = GlobalScript.tagDatas[Name][dataExchange.mechId][tag];
                            dataExchanges.Add(d);
                        }
                    }
                }
                */
            }
            if ((skipped > 0) && !emulatorBridgeLogged)
            {
                emulatorBridgeLogged = true;
                Debug.Log($"[DataExchange] {GetType().Name} {Server}:{Port} エミュレータどうしの写し {skipped} 件は使いません（エミュレータが共有メモリで受け渡します）");
            }
            if (!exBuildLogged)
            {
                // 機番ごとに、つながったデータ交換と、タグが見つからなかったものを 1 回だけ出す
                exBuildLogged = true;
                var made = string.Join(", ", dataExchanges.Concat(initDatas).GroupBy(d => d.MechId).Select(g => $"{g.Key} {g.Count()} 件"));
                Debug.Log($"[DataExchange] {GetType().Name} {Server}:{Port} つながった {(made == "" ? "なし" : made)}" +
                    (exMissing.Count > 0 ? $" / タグが見つからない {exMissing.Count} 件: {string.Join(", ", exMissing.Take(20))}{(exMissing.Count > 20 ? " ほか" : "")}" : ""));
            }
            exBuilt = (dataExchanges.Count > 0) || (exMissing.Count == 0) || (++exTries >= 30);
            exRetryAt = Time.realtimeSinceStartup + 2f;
            exMissing.Clear();
        }
        if (isFirst)
        {
            // 初回のみ
            foreach (var data in initDatas)
            {
                SetTagValue(Name, data.MechId ?? dataExchange.mechId, data.OutputTag, ref data.Output, data.InitValue);
            }
        }
        var pioActive = EmuTimeLink.IsPioActive;
        var pioSkipped = 0;
        foreach (var data in dataExchanges)
        {
            if (pioActive && IsPioHandled(data))
            {
                // 配線（パラレル I/O）は PLC エミュレータと MICKS エミュレータが受け渡している（版 3）
                pioSkipped++;
                continue;
            }
            var mech = data.MechId ?? dataExchange.mechId;
            var input = GetTagValue(Name, mech, data.InputTag, ref data.Input);
            SetTagValue(Name, mech, data.OutputTag, ref data.Output, input);
        }
        if (pioSkipped != lastPioSkipped)
        {
            // 配線の中継を止めた・再開したことを出す（エミュレータどうしの受け渡しに任せているか分かるように）
            var pioTotal = dataExchanges.Count(d => d.PioKind != 0);
            Debug.Log(pioSkipped > 0
                ? $"[DataExchange] {GetType().Name} {Server}:{Port} 配線の中継を止めました（{pioSkipped}/{pioTotal} 件。PLC エミュレータと MICKS エミュレータが直接受け渡しています）"
                : $"[DataExchange] {GetType().Name} {Server}:{Port} 配線の中継を KMX が行います（{pioTotal} 件）");
            lastPioSkipped = pioSkipped;
        }
        ExDataNum = dataExchanges.Count;
        // DBのデータ作成完了していないとスルーされる
        isFirst = !isRcvDb;
    }

    /// <summary>
    /// データ更新処理本体
    /// </summary>
    public override void RenewData()
    {
        // サイクルの統計だけ。受信・送信・接続は通信スレッド（ComThreadLoop）で回す
        base.RenewData();
    }

    /// <summary>
    /// 接続
    /// </summary>
    /// <returns></returns>
    protected virtual bool Connect()
    {
        if (IsPing)
        {
            if (directData.isOpcUa)
            {
                if (opcua.session == null)
                {
                    ConnectOpcUA();
                    return opcua.session != null;
                }
                else
                {
                    Disconnect();
                }
            }
            else if (directData.isUdp)
            {
                // UDP
                if (udp.RemoteEndPoint == null)
                {
                    udp.RemoteEndPoint = new IPEndPoint(IPAddress.Parse(Server), Port);
                    udp._udpSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    EndPoint localEP = new IPEndPoint(IPAddress.Any, 5000);
                    udp._udpSocket.Bind(localEP);
                    return true;
                }
                else
                {
                    Disconnect();
                }
            }
            else
            {
                // TCP
                if (tcp._tcpClient == null)
                {
                    tcp._tcpClient = new TcpClient(Server, Port);
                    tcp._tcpClient.ReceiveTimeout = 1000;
                    tcp._tcpClient.NoDelay = false;
                    tcp._tcpStream = tcp._tcpClient.GetStream();
                    return true;
                }
                else
                {
                    if (tcp._tcpClient.Connected)
                    {
                        return true;
                    }
                    Disconnect();
                }
            }
        }
        return false;
    }

    /// <summary>
    /// OPC UAとの接続
    /// </summary>
    /// <param name="endpointUrl"></param>
    public async void ConnectOpcUA()
    {
        try
        {
            await ConnectAsyncOpcUa(endpointUrl);
        }
        catch
        {
            opcua.session = null;
        }
    }

    /// <summary>
    /// OPC UAとの接続
    /// </summary>
    /// <param name="endpointUrl"></param>
    /// <returns></returns>
    public async Task ConnectAsyncOpcUa(string endpointUrl)
    {
        var config = new Opc.Ua.ApplicationConfiguration()
        {
            ApplicationName = "MyTestOPCUAClient",
            ApplicationUri = "urn:localhost:MyTestOPCUAClient",
            ApplicationType = ApplicationType.Client,

            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = "Directory",
                    StorePath = "OPC Foundation/CertificateStores/MachineDefault",
                    SubjectName = "CN=MyTestOPCUAClient"
                },

                // ★テスト用なので StorePath は適当でOK
                TrustedIssuerCertificates = new CertificateTrustList
                {
                    StoreType = "Directory",
                    StorePath = "OPC Foundation/CertificateStores/UA Certificate Authorities"
                },
                TrustedPeerCertificates = new CertificateTrustList
                {
                    StoreType = "Directory",
                    StorePath = "OPC Foundation/CertificateStores/UA Applications"
                },
                RejectedCertificateStore = new CertificateTrustList
                {
                    StoreType = "Directory",
                    StorePath = "OPC Foundation/CertificateStores/RejectedCertificates"
                },

                AutoAcceptUntrustedCertificates = true
            },

            TransportConfigurations = new TransportConfigurationCollection(),
            TransportQuotas = new TransportQuotas { OperationTimeout = 15000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 60000 }
        };

        await config.Validate(ApplicationType.Client);

        var app = new ApplicationInstance
        {
            ApplicationName = "KmxOpcUaClient",
            ApplicationType = ApplicationType.Client,
            ApplicationConfiguration = config
        };

        // 新しい形式の SelectEndpoint
        var endpoint = CoreClientUtils.SelectEndpoint(endpointUrl, false, 1500);
        var endpointConfig = EndpointConfiguration.Create(config);
        var endpointDescription = new ConfiguredEndpoint(null, endpoint, endpointConfig);

        opcua.session = await Opc.Ua.Client.Session.Create(
            config,
            endpointDescription,
            false,
            "KmxSession",
            5000,
            null,
            null
        );
    }

    /// <summary>
    /// 切断
    /// </summary>
    protected virtual void Disconnect()
    {
        IsConnected = false;
        if ((directData != null) && directData.isOpcUa)
        {
            if (opcua.session != null)
            {
                opcua.session.Close();
                opcua.session.Dispose();
            }
            opcua.session = null;
        }
        else if ((directData != null) && directData.isUdp)
        {
            if (udp._udpSocket != null)
            {
                //                udp._udpSocket.Shutdown(SocketShutdown.Both);
                udp._udpSocket.Close();
                udp._udpSocket = null;
            }
            udp.RemoteEndPoint = null;
        }
        else if(tcp != null)
        {
            if (tcp._tcpStream != null)
            {
                if (tcp._tcpClient != null)
                {
                    tcp._tcpClient.Close();
                }
            }
            if (tcp._tcpClient != null)
            {
                tcp._tcpClient = null;
            }
        }
    }

    /// <summary>
    /// 受信処理
    /// </summary>
    protected virtual bool Recieve()
    {
        var ret = true;
        foreach (var tags in dctReadSortedTags1)
        {
            foreach (var tag in tags.Value)
            {
                int commandId = 0;
                ret &= Read(tag, ref commandId);
                if (!IsConnected)
                {
                    return false;
                }
            }
        }
        if (isFirst)
        {
            // 初回のみ書き込みデータ受信
            foreach (var tags in dctReadSortedTags2)
            {
                foreach (var tag in tags.Value)
                {
                    int commandId = 0;
                    ret &= Read(tag, ref commandId);
                    if (!IsConnected)
                    {
                        return false;
                    }
                }
            }
        }
        return ret;
    }

    /// <summary>
    /// 送信処理
    /// </summary>
    /// <returns></returns>
    protected virtual bool Send()
    {
        var ret = true;
        foreach (var tags in dctWriteSortedTags)
        {
            foreach (var tag in tags.Value)
            {
                int commandId = 0;
                ret &= Write(tag, ref commandId);
                if (!IsConnected)
                {
                    return false;
                }
            }
        }
        return ret;
    }

    /// <summary>
    /// データ読込み
    /// </summary>
    /// <param name="data"></param>
    protected virtual bool Read(KMXDBSetting data, ref int commandId)
    {
        // コマンド作成処理
        var message = CreateMessage(data, ref commandId);
        if (message.Count > 0)
        {
            // データ送信処理
            var buff = SendCommand(message);
            if (buff.Count > 2)
            {
                // 受信データ分析処理
                return AnalysysMessage(data, buff);
            }
        }
        return false;
    }

    /// <summary>
    /// データ読込み
    /// </summary>
    /// <param name="data"></param>
    protected virtual bool Write(KMXDBSetting data, ref int commandId)
    {
        return WriteValues(data, GetWriteValues(data), ref commandId);
    }

    /// <summary>
    /// 書き込む値（ブロックの点ごと。タグの無い点は 0）
    /// </summary>
    protected List<ulong> GetWriteValues(KMXDBSetting data)
    {
        var values = new List<ulong>(data.values.Count);
        foreach (var tag in data.values)
        {
            if (tag == null)
            {
                values.Add(0);
            }
            else
            {
                values.Add((ulong)tag.Value);
            }
        }
        return values;
    }

    /// <summary>
    /// 決めた値でブロックを書き込む
    /// </summary>
    protected bool WriteValues(KMXDBSetting data, List<ulong> values, ref int commandId)
    {
        var message = CreateMessage(data, ref commandId, values);
        if (message.Count > 0)
        {
            // データ送信処理
            var buff = SendCommand(message);
            if (buff.Count >= 2)
            {
                // 受信データ分析処理
                return AnalysysMessage(data, buff);
            }
        }
        return false;
    }

    /// <summary>
    /// 電文作成
    /// </summary>
    /// <param name="data"></param>
    /// <param name="read"></param>
    /// <returns></returns>
    protected virtual List<byte> CreateMessage(KMXDBSetting data, ref int commandId, List<ulong> values = null)
    {
        var message = new List<byte>();
        return message;
    }

    /// <summary>
    /// 分析処理
    /// </summary>
    /// <param name="datas"></param>
    /// <returns></returns>
    protected virtual bool AnalysysMessage(KMXDBSetting data, List<byte> datas)
    {
        return false;
    }

    /// <summary>
    /// コマンド送信
    /// </summary>
    /// <param name="command">コマンド</param>
    /// <returns>受信コマンド</returns>
    protected List<byte> SendCommand(List<byte> command)
    {
        // 受信バッファ
        var buff = new List<byte> { 0xFF, 0xFF };
        lock (m_ComLock)
        {
            // 送信
            if (StreamWrite(command))
            {
                int size = 0;
                if (StreamRead(readBuff, ref size))
                {
                    return ExtractPayload(readBuff, size);
                }
                else
                {
                    Disconnect();
                }
            }
            else
            {
                Disconnect();
            }
        }
        return buff;
    }

    /// <summary>
    /// 応答からペイロードを切り出す
    /// </summary>
    /// <param name="buff">受信バッファ</param>
    /// <param name="size">受信サイズ</param>
    /// <returns>ペイロード</returns>
    protected virtual List<byte> ExtractPayload(byte[] buff, int size)
    {
        List<byte> lstTmp = new List<byte>();
        // プロトコルチェック
        if (this is ComMcProtocol)
        {
            if (BitConverter.ToUInt16(buff, 0) != 0x00D0)
            {
                return buff.ToList();
            }
            // データサイズ取得
            ushort readSize = BitConverter.ToUInt16(buff, 7);
            // 終了コード以降を取得
            for (int i = 0; i < readSize; i++)
            {
                lstTmp.Add(buff[9 + i]);
            }
        }
        else if (this is ComMicks)
        {
            for (int i = 0; i < size; i++)
            {
                lstTmp.Add(buff[i]);
            }
        }
        return lstTmp;
    }

    /// <summary>
    /// クライアントデータ受信処理
    /// </summary>
    protected bool StreamRead(byte[] buffer, ref int size)
    {
        try
        {
            if (directData.isOpcUa)
            {
            }
            else if (directData.isUdp)
            {
                var remote = new IPEndPoint(IPAddress.Parse(Server), Port) as EndPoint;
                //var remote = new IPEndPoint(IPAddress.Any, PortNo) as EndPoint;
                udp._udpSocket.ReceiveTimeout = _RCVTIMEOUT;
                size = udp._udpSocket.ReceiveFrom(buffer, ref remote);
            }
            else
            {
                size = tcp._tcpStream.Read(buffer, 0, buffer.Length);
                // 応答長が分かるプロトコル（MC）は、TCPで分割されて届いても1応答分そろうまで読む
                // （1回のReadで切ると残りが次の応答の先頭に混ざる。約1460バイト超の応答で起きうる）
                int expected;
                while ((size > 0) && ((expected = GetFrameLength(buffer, size)) > size) && (expected <= buffer.Length))
                {
                    var n = tcp._tcpStream.Read(buffer, size, expected - size);
                    if (n <= 0)
                    {
                        return false;
                    }
                    size += n;
                }
            }
        }
        catch
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// 受信中の応答の全長（ヘッダ込み）。分からなければ-1（1回の受信で完結とみなす）
    /// </summary>
    /// <param name="buffer">受信バッファ</param>
    /// <param name="size">受信済みサイズ</param>
    protected virtual int GetFrameLength(byte[] buffer, int size)
    {
        return -1;
    }

    /// <summary>
    /// クライアントデータ送信処理
    /// </summary>
    protected bool StreamWrite(List<byte> buffer)
    {
        try
        {
            if (directData.isOpcUa)
            {
            }
            else if (directData.isUdp)
            {
                udp._udpSocket.SendTo(buffer.ToArray(), udp.RemoteEndPoint);
            }
            else
            {
                tcp._tcpStream.Write(buffer.ToArray(), 0, buffer.Count);
            }
        }
        catch
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// PING処理
    /// </summary>
    /// <returns></returns>
    private IEnumerator CheckPingLoop()
    {
        while (true)
        {
            yield return StartCoroutine(SendPing());
            yield return new WaitForSeconds(pingInterval);
        }
    }

    private IEnumerator SendPing()
    {
        // UnityEngine.Ping は WebGL 非対応。ビルドターゲットが WebGL のときは Editor でも
        // 型が参照できず CS0246 になるため、UNITY_EDITOR は含めず WebGL対象では一律スタブにする。
#if !UNITY_WEBGL
        Ping ping = new Ping(Server);
        float startTime = Time.time;
        // 完了かタイムアウトまで待機
        while (!ping.isDone && Time.time - startTime < 5f)
        {
            yield return null;
        }
        if (ping.isDone && ping.time >= 0)
        {
            IsPing = true;
            //            Debug.Log($"[{System.DateTime.Now}] Ping OK: {ping.ip} {ping.time} ms");
        }
        else
        {
            IsPing = false;
            //            Debug.LogWarning($"[{System.DateTime.Now}] Ping NG: {Server}");
        }
#elif UNITY_EDITOR
        // ビルド先が WebGL のエディタでは UnityEngine.Ping が使えないため、.NET の Ping で確かめる。
        // （ここを常に false にすると、Connect() が ping を条件にしているため、WebGL をビルドした後のエディタで直接通信がつながらなくなる）
        var server = Server;
        var task = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                using var p = new System.Net.NetworkInformation.Ping();
                return p.Send(server, 1000).Status == System.Net.NetworkInformation.IPStatus.Success;
            }
            catch
            {
                return false;
            }
        });
        while (!task.IsCompleted)
        {
            yield return null;
        }
        IsPing = task.Result;
#else
        // WebGL: UnityEngine.Ping は非対応。通信クラス自体をWebGLでは生成しないためスタブ。
        IsPing = false;
        yield return null;
#endif
    }

    /// <summary>
    /// DBに登録
    /// </summary>
    /// <param name="tag"></param>
    protected void SetDbData(KMXDBSetting dbSetting)
    {
        if (dbSetting.AllDataCount == 1)
        {
            // データが一つ
            if (dbSetting.unitTag != null)
            {
                // ユニットタグ
                var offset = 0;
                foreach (var unit in dbSetting.unitTag.UnitTags)
                {
                    var j = dbSetting.unitTag.UnitTags.IndexOf(unit);
                    var tag = $"{dbSetting.DataTag}.{unit.DataTag}";
                    var size = 1;
                    if (isMcProtocol)
                    {
                        if (unit.DataType == DBSetting.eDeviceSize.DW)
                        {
                            size = 2;
                        }
                        else if (unit.DataType == DBSetting.eDeviceSize.QW)
                        {
                            size = 4;
                        }
                    }
                    SetDbData(dbSetting, tag, offset, size);
                    offset += size;
                }
            }
            else
            {
                // 通常タグ
                var tag = dbSetting.DataTag;
                SetDbData(dbSetting, tag);
            }
        }
        else
        {
            // 複数データ
            if (dbSetting.unitTag != null)
            {
                // ユニットタグ
                var offset = 0;
                for (var i = 0; i < dbSetting.DataCount; i++)
                {
                    foreach (var unit in dbSetting.unitTag.UnitTags)
                    {
                        var j = dbSetting.unitTag.UnitTags.IndexOf(unit);
                        var tag = $"{dbSetting.DataTag}[{i}].{unit.DataTag}";
                        var size = 1;
                        if (isMcProtocol)
                        {
                            if (unit.DataType == DBSetting.eDeviceSize.DW)
                            {
                                size = 2;
                            }
                            else if (unit.DataType == DBSetting.eDeviceSize.QW)
                            {
                                size = 4;
                            }
                        }
                        SetDbData(dbSetting, tag, offset, size);
                        offset += size;
                    }
                }
            }
            else
            {
                // 通常タグ
                for (var i = 0; i < dbSetting.DataCount; i++)
                {
                    var tag = $"{dbSetting.DataTag}[{i}]";
                    SetDbData(dbSetting, tag, i);
                }
            }
        }
    }

    /// <summary>
    /// DBにタグを登録する
    /// </summary>
    /// <param name="tag"></param>
    protected void SetDbData(KMXDBSetting dbSetting, string tag, int offset = 0, int size = 1)
    {
        var mech = MechOf(dbSetting);
        if (!GlobalScript.tagDatas[Name].ContainsKey(mech))
        {
            // 機番作成
            GlobalScript.tagDatas[Name].Add(mech, new Dictionary<string, TagInfo>());
        }
        if (!GlobalScript.tagDatas[Name][mech].ContainsKey(tag))
        {
            GlobalScript.tagDatas[Name][mech].Add(tag, ScriptableObject.CreateInstance<TagInfo>());
        }
        else if (GlobalScript.tagDatas[Name][mech][tag] == null)
        {
            GlobalScript.tagDatas[Name][mech].Remove(tag);
            GlobalScript.tagDatas[Name][mech].Add(tag, ScriptableObject.CreateInstance<TagInfo>());
        }
        var dct = GlobalScript.tagDatas[Name][mech][tag];
        dct.name = tag;
        dct.Database = Name;
        dct.MechId = mech;
        dct.Tag = tag;
        dct.Device = dbSetting.RegisterType;
        dct.Size = size;
        dct.Owner = this;
        if ((directData != null) && directData.isEmulator && ccLinkRegisterTypes.Contains(dbSetting.RegisterType))
        {
            // エミュレータの CC-Link のデバイス（エミュレータどうしが共有メモリで受け渡す）
            emulatorCcLinkTags[tag] = 0;
        }
        dct.Value = 0;
        offset *= (dbSetting.DataType == DBSetting.eDeviceSize.DW) ? 2 : 1;
        if (regTypeBit16.Contains(dbSetting.RegisterType))
        {
            // 16進数
            dct.Device += (dbSetting.RegisterNo + offset).ToString("X");
        }
        else
        {
            dct.Device += (dbSetting.RegisterNo + offset).ToString();
        }
        // タグ名登録
        lstRegTag.Add(tag);
        hsRegMechTag.Add(MechTagKey(mech, tag));
    }

    /// <summary>
    /// まとめた受信の中のタグの、index 番目の登録名（1 点のタグは添字なしで登録している。SetDbData）
    /// </summary>
    private static string SortedTagName(KMXDBSetting sort, int index)
    {
        return ((sort.AllDataCount == 1) && (sort.unitTag == null)) ? sort.DataTag : $"{sort.DataTag}[{index}]";
    }

    /// <summary>
    /// DBに登録
    /// </summary>
    /// <param name="tag"></param>
    protected void SetDbPointer(KMXDBSetting dbSetting)
    {
        var mech = MechOf(dbSetting);
        if (dbSetting.AllDataCount == 1)
        {
            // データが一つ
            if (dbSetting.unitTag != null)
            {
                // ユニットタグ
                foreach (var unit in dbSetting.unitTag.UnitTags)
                {
                    var tag = $"{dbSetting.DataTag}.{unit.DataTag}";
                    dbSetting.values.Add(GlobalScript.tagDatas[Name][mech].ContainsKey(tag) ? GlobalScript.tagDatas[Name][mech][tag] : null);
                }
            }
            else
            {
                // 通常タグ
                var tag = dbSetting.DataTag;
                var info = GlobalScript.tagDatas[Name][mech].ContainsKey(tag) ? GlobalScript.tagDatas[Name][mech][tag] : null;
                dbSetting.values.Add(info);
                if (info != null)
                {
                    // 同じデバイスの 1 点のタグが別の機番にもある時は、同じ値の入れ物を使わせる
                    foreach (var sort in dbSetting.sortedDatas)
                    {
                        var otherMech = MechOf(sort);
                        if ((otherMech == mech) || (sort.DataType != dbSetting.DataType) || (sort.unitTag != null))
                        {
                            continue;
                        }
                        var otherTag = SortedTagName(sort, 0);
                        if (GlobalScript.tagDatas[Name].TryGetValue(otherMech, out var otherDct) && otherDct.ContainsKey(otherTag))
                        {
                            otherDct[otherTag] = info;
                            sharedTagCount++;
                        }
                    }
                }
            }
        }
        else
        {
            // 複数データ
            if (dbSetting.unitTag != null)
            {
                // ユニットタグ
                for (var i = 0; i < dbSetting.DataCount; i++)
                {
                    foreach (var unit in dbSetting.unitTag.UnitTags)
                    {
                        var tag = $"{dbSetting.DataTag}[{i}].{unit.DataTag}";
                        dbSetting.values.Add(GlobalScript.tagDatas[Name][mech].ContainsKey(tag) ? GlobalScript.tagDatas[Name][mech][tag] : null);
                    }
                }
            }
            else
            {
                // 通常タグ
                for (var i = 0; i < dbSetting.DataCount; i++)
                {
                    var tag = $"{dbSetting.DataTag}[{i}]";
                    var tagMech = mech;
                    List<KMXDBSetting> sorts = null;
                    if (dbSetting.sortedDatas.Count > 0)
                    {
                        sorts = dbSetting.sortedDatas.FindAll(d => (i >= d.RegisterNo) && (i < d.RegisterNo + d.DataCount));
                        if (sorts.Count > 0)
                        {
                            tag = SortedTagName(sorts[0], i - sorts[0].RegisterNo);
                            tagMech = MechOf(sorts[0]);
                        }
                    }
                    var dct = GlobalScript.tagDatas[Name].TryGetValue(tagMech, out var tags) ? tags : null;
                    var info = ((dct != null) && dct.ContainsKey(tag)) ? dct[tag] : null;
                    dbSetting.values.Add(info);
                    if ((info != null) && (sorts != null))
                    {
                        // 同じデバイスを別の機番のタグも指している時（1 つの接続先を何個かの機番で使う時）は、
                        // 同じ値の入れ物を使わせる（受信の値は 1 つの入れ物にしか入らないので）
                        for (var k = 1; k < sorts.Count; k++)
                        {
                            var otherMech = MechOf(sorts[k]);
                            if ((otherMech == tagMech) || (sorts[k].DataType != sorts[0].DataType))
                            {
                                continue;
                            }
                            var otherTag = SortedTagName(sorts[k], i - sorts[k].RegisterNo);
                            if (GlobalScript.tagDatas[Name].TryGetValue(otherMech, out var otherDct) && otherDct.ContainsKey(otherTag))
                            {
                                otherDct[otherTag] = info;
                                sharedTagCount++;
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// ソートデータ作成
    /// </summary>
    protected virtual void CreateSortedData()
    {
        if (!GlobalScript.tagDatas.ContainsKey(Name))
        {
            GlobalScript.tagDatas.Add(Name, new Dictionary<string, Dictionary<string, TagInfo>>());
        }
        Dictionary<string, List<KMXDBSetting>> dctReadTags1 = new();
        Dictionary<string, List<KMXDBSetting>> dctReadTags2 = new();
        foreach (var tag in directData.tags)
        {
            if (tag.IsWrite)
            {
                if (!dctReadTags2.ContainsKey(tag.RegisterType))
                {
                    dctReadTags2.Add(tag.RegisterType, new List<KMXDBSetting>());
                }
                dctReadTags2[tag.RegisterType].Add((KMXDBSetting)tag.Clone());
                if (!dctWriteSortedTags.ContainsKey(tag.RegisterType))
                {
                    dctWriteSortedTags.Add(tag.RegisterType, new List<KMXDBSetting>());
                }
                dctWriteSortedTags[tag.RegisterType].Add((KMXDBSetting)tag.Clone());
            }
            else
            {
                if (!dctReadTags1.ContainsKey(tag.RegisterType))
                {
                    dctReadTags1.Add(tag.RegisterType, new List<KMXDBSetting>());
                }
                dctReadTags1[tag.RegisterType].Add((KMXDBSetting)tag.Clone());
            }
            // DB登録
            SetDbData(tag);
        }
        CreateSorted(dctReadTags1, ref dctReadSortedTags1);
        CreateSorted(dctReadTags2, ref dctReadSortedTags2);
        // 起動時に1回、1往復になる単位（ブロック）の構成を出す（通信の組み方の確認用）
        Debug.Log($"[ComBlocks] {GetType().Name} {Server}:{Port} 読込={DescribeBlocks(dctReadSortedTags1)} / " +
                  $"書込={DescribeBlocks(dctWriteSortedTags)} / 初回読込(書込タグ)={DescribeBlocks(dctReadSortedTags2)}");
        // ソートされたタグにDBデータをセット
        foreach (var tags in dctWriteSortedTags)
        {
            foreach (var tag in tags.Value)
            {
                SetDbPointer(tag);
            }
        }
    }

    /// <summary>
    /// ブロック構成の文字列（種類 先頭番号 点数、ビットはワード換算も）
    /// </summary>
    private string DescribeBlocks(Dictionary<string, List<KMXDBSetting>> dct)
    {
        if ((dct == null) || (dct.Count == 0))
        {
            return "なし";
        }
        var items = new List<string>();
        var totalWords = 0;
        foreach (var kv in dct)
        {
            foreach (var block in kv.Value)
            {
                var count = block.AllDataCount;
                var isBit = regTypeBit.Contains(kv.Key);
                var words = isBit ? (count + BIT_COUNT - 1) / BIT_COUNT : count;
                totalWords += words;
                items.Add(isBit
                    ? $"{kv.Key}{block.RegisterNo} {count}点({words}W) タグ{block.sortedDatas.Count}"
                    : $"{kv.Key}{block.RegisterNo} {count}W タグ{block.sortedDatas.Count}");
            }
        }
        return $"{items.Count}ブロック 計{totalWords}W [{string.Join(", ", items)}]";
    }

    /// <summary>
    /// ソートデータ作成
    /// </summary>
    /// <param name="dctTags"></param>
    /// <param name="dctSortedTags"></param>
    protected void CreateSorted(Dictionary<string, List<KMXDBSetting>> dctTags, ref Dictionary<string, List<KMXDBSetting>> dctSortedTags)
    {
        dctSortedTags = new();
        foreach (var tags in dctTags)
        {
            dctSortedTags.Add(tags.Key, new());
            tags.Value.Sort((a, b) => a.RegisterNo - b.RegisterNo);
            foreach (var tag in tags.Value)
            {
                if (dctSortedTags[tags.Key].Count == 0)
                {
                    /*
                     * 大きいデータを想定してないので分割は未対応
                    if (regTypeBit.Contains(tags.Key))
                    {
                        // ビットデータ
                        if (tag.AllDataCount > BULK_RCV_COUNT * BIT_COUNT)
                        {
                            // 分割
                        }
                    }
                    else
                    {
                        // ワードデータ
                        if (tag.AllDataCount > BULK_RCV_COUNT)
                        {
                            // 分割
                        }
                    }
                    */
                    var clone = (KMXDBSetting)tag.Clone();
                    dctSortedTags[tags.Key].Add(clone);
                    var sort = (KMXDBSetting)tag.Clone();
                    sort.RegisterNo = 0;
                    clone.sortedDatas.Add(sort);
                }
                else
                {
                    var prv = dctSortedTags[tags.Key][dctSortedTags[tags.Key].Count - 1];
                    var rcvMax = BULK_RCV_COUNT * (regTypeBit.Contains(tags.Key) ? BIT_COUNT : 1);
                    var start = prv.RegisterNo;
                    var end = tag.RegisterNo + tag.AllDataCount;
                    var count = end - start;
                    // ユニットタグ（x,y,z の組）はほかのタグとまとめない
                    // （DataCount が組の数で count と単位が違う。SetDbPointer はまとまりの先頭のタグにしか入れ物を割り当てない）
                    var hasUnit = (prv.unitTag != null) || (tag.unitTag != null);
                    if (hasUnit || (count > rcvMax))
                    {
                        // 一括受信できない・ユニットタグ
                        var clone = (KMXDBSetting)tag.Clone();
                        dctSortedTags[tags.Key].Add(clone);
                        var sort = (KMXDBSetting)tag.Clone();
                        sort.RegisterNo = 0;
                        clone.sortedDatas.Add(sort);
                    }
                    else
                    {
                        // 一括受信可能（前のまとまりの中に収まるタグで、まとまりを縮めない）
                        prv.DataCount = Math.Max(prv.DataCount, count);
                        var clone = (KMXDBSetting)tag.Clone();
                        clone.RegisterNo -= prv.RegisterNo;
                        prv.sortedDatas.Add(clone);
                    }
                }
            }
        }
        // ソートされたタグにDBデータをセット
        foreach (var tags in dctSortedTags)
        {
            foreach (var tag in tags.Value)
            {
                SetDbPointer(tag);
            }
        }
    }

    /// <summary>
    /// タグに値をセットする
    /// </summary>
    /// <param name="tag"></param>
    /// <param name=""></param>
    public void SetDatas(List<TagInfo> tags)
    {
        if ((Application.platform != RuntimePlatform.Android) && (Application.platform != RuntimePlatform.IPhonePlayer))
        {
            // 送信データ作成
            lock (objLock)
            {
                foreach (var tag in tags)
                {
                    if (GlobalScript.tagDatas[Name].ContainsKey(tag.MechId) && GlobalScript.tagDatas[Name][tag.MechId].ContainsKey(tag.Tag))
                    {
                        if (isFirst || (GlobalScript.tagDatas[Name][tag.MechId][tag.Tag].Value != tag.Value))
                        {
                            GlobalScript.tagDatas[Name][tag.MechId][tag.Tag].Value = tag.Value;
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// 直接通信設定
    /// </summary>
    /// <param name="directCanvas"></param>
    public void SetDirectCanvas(GameObject directCanvas)
    {
        this.directCanvas = directCanvas;
        var txtProtocol = directCanvas.GetComponentsInChildren<TextMeshProUGUI>().ToList().Find(d => d.name == "TxtProtocol");
        var txtIpAddress = directCanvas.GetComponentsInChildren<TextMeshProUGUI>().ToList().Find(d => d.name == "TxtIpAddress");
        txtPing = directCanvas.GetComponentsInChildren<TextMeshProUGUI>().ToList().Find(d => d.name == "TxtPing");
        txtConnected = directCanvas.GetComponentsInChildren<TextMeshProUGUI>().ToList().Find(d => d.name == "TxtConnection");
        txtCycle = directCanvas.GetComponentsInChildren<TextMeshProUGUI>().ToList().Find(d => d.name == "TxtCycle");
        txtProtocol.text = directData.protocol.ToString();
        txtIpAddress.text = $"{directData.IpAddress}:{directData.PortNo}";
        txtPing.text = "False";
        txtConnected.text = "False";
        txtCycle.text = "";
    }

    /// <summary>
    /// パラメータセット
    /// </summary>
    /// <param name="No"></param>
    /// <param name="Cycle"></param>
    /// <param name="Server"></param>
    /// <param name="Port"></param>
    /// <param name="Database"></param>
    /// <param name="User"></param>
    /// <param name="Password"></param>
    /// <param name="isClientMode"></param>
    public virtual void SetParameter(int No, int Cycle, string Server, int Port, string Database, string User, string Password, bool isClientMode, DataExchangeSetting dataExchange, KmxDirectData directData)
    {
        dbIpAddress = Server;
        dbPort = Port;
        SetParameter(No, Cycle, directData.IpAddress, directData.PortNo, Database, User, Password, isClientMode, new DataExchangeSetting { dbNo = dataExchange.dbNo, mechId = dataExchange.mechId, datas = new()});
        this.directData = directData;
        dataExchanges.Clear();
        lstRegTag.Clear();
        hsRegMechTag.Clear();
        sharedTagCount = 0;
        exBuildLogged = false;
        exBuilt = false;
        exRetryAt = 0f;
        exTries = 0;

        // 前に覚えさせたエミュレータのタグを消す（受信タグソート処理で CC-Link のタグを覚え直すので、その前に）
        ForgetEmulatorTags();

        // 受信タグソート処理
        CreateSortedData();

        // エミュレータの接続先のタグを覚える（エミュレータどうしの写しを使わないため。DataExchangeProcess）
        if (directData.isEmulator)
        {
            foreach (var tag in lstRegTag)
            {
                emulatorTags[tag] = this;
            }
        }

        // 交換タグ（出力のタグがこの接続先にあるものだけ。機番はデータ交換の機番で見る）
        foreach (var data in dataExchange.datas)
        {
            Match match = Regex.Match(data.output, @"^(.*?):(\d+)$");
            var tag = match.Success ? match.Groups[1].Value : data.output;
            var mech = string.IsNullOrEmpty(data.mechId) ? dataExchange.mechId : data.mechId;
            if (hsRegMechTag.Contains(MechTagKey(mech, tag)))
            {
                this.dataExchange.datas.Add(data);
            }
        }
        LogMechTags();

        // LANの受信バッファ作成
        if (readBuff == null)
        {
            readBuff = new byte[LAN_BUFF_MAX];
        }
        IsProcessing = false;
        isFirst = true;
        isRcvDb = false;
    }
}
