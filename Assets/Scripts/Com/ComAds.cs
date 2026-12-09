using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// Beckhoff ADS（TwinCAT 3）通信クラス
/// AMS/TCP（ポート 48898）で PLC の変数を名前（NodeId に入れた変数名。例 MAIN.bStart・GVL.aPos）で読み書きする。
/// - 接続したら、変数ごとに型（シンボル情報 0xF009）とハンドル（0xF003）を取り直す（ダウンロードで位置が変わってもハンドルで追える）
/// - 毎周の読み書きは Sum コマンド（0xF080 読み・0xF081 書き）で何点もまとめて 1 往復にする
/// - 型は PLC が答えた型名で決める（BOOL・INT・DINT・REAL・LREAL など。配列 ARRAY [..] OF も）
/// - ユニットタグ（x,y,z の組）は 変数名.メンバー名（配列は 変数名[添字].メンバー名）をそれぞれ読む
/// - ビットのタグを WORD・DWORD などの変数につなぐと、ビットに分けて読み書きする（BitNo があればその位置から）
/// PLC 側に、この PC へのルート（AMS NetId と IP アドレス）を登録しておく必要がある（無いと応答が無い）。
/// </summary>
public class ComAds : ComProtocolBase
{
    #region 定数
    /// <summary>ADS コマンド：状態の読み出し</summary>
    private const ushort ADS_CMD_READ_STATE = 4;
    /// <summary>ADS コマンド：読み出し</summary>
    private const ushort ADS_CMD_READ = 2;
    /// <summary>ADS コマンド：書き込み</summary>
    private const ushort ADS_CMD_WRITE = 3;
    /// <summary>ADS コマンド：書いてから読む</summary>
    private const ushort ADS_CMD_READ_WRITE = 9;

    /// <summary>インデックスグループ：名前からハンドルを取る</summary>
    private const uint ADSIGRP_SYM_HNDBYNAME = 0xF003;
    /// <summary>インデックスグループ：ハンドルで値を読み書きする</summary>
    private const uint ADSIGRP_SYM_VALBYHND = 0xF005;
    /// <summary>インデックスグループ：ハンドルを返す</summary>
    private const uint ADSIGRP_SYM_RELEASEHND = 0xF006;
    /// <summary>インデックスグループ：名前からシンボル情報（型・サイズ）を取る</summary>
    private const uint ADSIGRP_SYM_INFOBYNAMEEX = 0xF009;
    /// <summary>インデックスグループ：まとめて読む</summary>
    private const uint ADSIGRP_SUMUP_READ = 0xF080;
    /// <summary>インデックスグループ：まとめて書く</summary>
    private const uint ADSIGRP_SUMUP_WRITE = 0xF081;

    /// <summary>ADS エラー：シンボルが無い</summary>
    private const uint ADSERR_SYMBOL_NOT_FOUND = 0x710;
    /// <summary>ADS エラー：シンボルの版が違う（PLC にダウンロードし直した）</summary>
    private const uint ADSERR_SYMBOL_VERSION_INVALID = 0x711;

    /// <summary>応答が無かった時のエラー番号（ADS のエラー番号とは重ならない）</summary>
    private const uint ERR_NO_RESPONSE = uint.MaxValue;

    /// <summary>AMS/TCP ヘッダの長さ</summary>
    private const int AMS_TCP_HEADER_SIZE = 6;
    /// <summary>AMS ヘッダの長さ</summary>
    private const int AMS_HEADER_SIZE = 32;
    /// <summary>応答の中の AMS ヘッダのエラーコードの位置（ここから先を ExtractPayload で返す）</summary>
    private const int AMS_ERROR_OFFSET = AMS_TCP_HEADER_SIZE + 24;

    /// <summary>まとめて読み書きする点数の上限（TwinCAT は 500 まで）</summary>
    private const int SUM_MAX_COUNT = 400;
    /// <summary>まとめて読み書きするバイト数の上限（受信バッファに収める）</summary>
    private const int SUM_MAX_BYTES = 48000;

    /// <summary>この PC の AMS ポート（ADS クライアントとして名乗る番号。何でもよい）</summary>
    private const ushort SOURCE_PORT = 32905;

    /// <summary>TwinCAT 3 の PLC1 の AMS ポート</summary>
    private const int DEFAULT_AMS_PORT = 851;

    /// <summary>ハンドルを取り直す間隔の下限(ms)（PLC にダウンロードし直した時に取り直す。続けて取り直さない）</summary>
    private const long RESOLVE_INTERVAL_MS = 5000;
    #endregion 定数

    #region 型
    /// <summary>
    /// 要素の種類
    /// </summary>
    private enum ElemKind
    {
        /// <summary>BOOL（1 バイト）</summary>
        Bool,
        /// <summary>符号付き整数</summary>
        Signed,
        /// <summary>符号なし整数・ビット列（BYTE・WORD・DWORD・LWORD・TIME など）</summary>
        Unsigned,
        /// <summary>REAL（単精度）</summary>
        Real,
        /// <summary>LREAL（倍精度）</summary>
        LReal,
        /// <summary>扱えない型（構造体・文字列など）</summary>
        Other,
    }

    /// <summary>
    /// PLC の変数（シンボル）
    /// </summary>
    private class AdsSymbol
    {
        /// <summary>変数名</summary>
        public string name;
        /// <summary>ハンドル（0 は取れていない）</summary>
        public uint handle;
        /// <summary>全体のバイト数</summary>
        public int size;
        /// <summary>ADS のデータ型番号</summary>
        public uint adsType;
        /// <summary>型名（例 ARRAY [0..9] OF INT）</summary>
        public string typeName = "";
        /// <summary>要素の型名（配列なら OF の後）</summary>
        public string elemTypeName = "";
        /// <summary>要素の種類</summary>
        public ElemKind kind;
        /// <summary>要素のバイト数</summary>
        public int elemSize;
        /// <summary>配列の添字の下限（配列でなければ 0）</summary>
        public int lowerBound;
        /// <summary>前に読んだ値（ビットを詰めて書く時、ほかのビットを変えないため。読み用と書き用のタグの写しで共有する）</summary>
        public byte[] lastRaw;
    }

    /// <summary>
    /// 1 回の読み書きの単位（タグ 1 つ、またはユニットタグのメンバー 1 つ）
    /// </summary>
    private class AdsItem
    {
        /// <summary>変数</summary>
        public AdsSymbol sym;
        /// <summary>タグの values の何番目からか</summary>
        public int valueStart;
        /// <summary>values の何個分か</summary>
        public int valueCount;
        /// <summary>ビットのタグを WORD などの変数に詰めて読み書きするか</summary>
        public bool bitPacked;
        /// <summary>詰める時の先頭のビット位置</summary>
        public int bitStart;
        /// <summary>読み書きするバイト数</summary>
        public int length;
    }

    /// <summary>
    /// 同じ物（参照）かで比べる（KMXDBSetting は読み用と書き用で別の写しなので、物ごとに読み書きの単位を覚える）
    /// </summary>
    private class RefComparer : IEqualityComparer<KMXDBSetting>
    {
        public bool Equals(KMXDBSetting x, KMXDBSetting y) => ReferenceEquals(x, y);
        public int GetHashCode(KMXDBSetting obj) => RuntimeHelpers.GetHashCode(obj);
    }
    #endregion 型

    #region 変数
    /// <summary>相手（PLC）の AMS NetId</summary>
    private byte[] targetNetId = new byte[6];

    /// <summary>この PC の AMS NetId</summary>
    private byte[] sourceNetId = new byte[6];

    /// <summary>相手の AMS ポート</summary>
    private ushort targetPort = DEFAULT_AMS_PORT;

    /// <summary>要求の番号（応答と突き合わせる）</summary>
    private uint invokeId = 0;

    /// <summary>変数名 → 変数（大文字小文字は区別しない。TwinCAT と同じ）</summary>
    private Dictionary<string, AdsSymbol> dctSymbols = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>見つからなかった変数名 → 理由</summary>
    private Dictionary<string, string> dctMissing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>タグ（の写し）→ 読み書きの単位</summary>
    private Dictionary<KMXDBSetting, List<AdsItem>> dctItems = new(new RefComparer());

    /// <summary>ハンドルを取り終えたか（つなぎ直したら取り直す）</summary>
    private bool resolved = false;

    /// <summary>最後にハンドルを取った時刻</summary>
    private System.Diagnostics.Stopwatch swResolve = new();

    /// <summary>この周で失敗したタグと理由</summary>
    private Dictionary<string, string> dctFailReasons = new();

    /// <summary>ビットのレジスタ定義（接続先タグから作る）</summary>
    private List<string> lstRegTypeBit = new();

    /// <summary>前に出した受信の失敗ログ</summary>
    private string prvRecieveFailLog = "";

    /// <summary>前に出した送信の失敗ログ</summary>
    private string prvSendFailLog = "";

    /// <summary>前に出した接続の失敗ログ</summary>
    private string prvConnectFailLog = "";
    #endregion 変数

    /// <summary>
    /// ビットレジスタ定義
    /// </summary>
    protected override List<string> regTypeBit
    {
        get
        {
            return lstRegTypeBit;
        }
    }

    /// <summary>
    /// 受信バッファの大きさ（まとめて読む上限 SUM_MAX_BYTES ＋ヘッダ）
    /// </summary>
    protected override int LAN_BUFF_MAX
    {
        get
        {
            return SUM_MAX_BYTES + SUM_MAX_COUNT * 4 + 1024;
        }
    }

    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Start()
    {
        if (directData != null)
        {
            WriteLog($"開始 タグ {directData.tags.Count} 点（書き込み {directData.tags.Count(d => d.IsWrite)} 点） AMS NetId={TargetNetIdText()} ポート={AmsPortOf()}", false);
        }

        base.Start();

        if (!GlobalScript.adses.ContainsKey(Name))
        {
            GlobalScript.adses.Add(Name, this);
        }
    }

    /// <summary>
    /// パラメータセット
    /// base.SetParameter() の中で CreateSortedData() が呼ばれるため、ビットの定義は base より前に作る
    /// </summary>
    public override void SetParameter(int No, int Cycle, string Server, int Port, string Database, string User, string Password, bool isClientMode, DataExchangeSetting dataExchange, PostgresSetting.KmxDirectData directData)
    {
        lstRegTypeBit.Clear();
        foreach (var tag in directData.tags)
        {
            if (IsBitType(tag) && !string.IsNullOrEmpty(tag.RegisterType) && !lstRegTypeBit.Contains(tag.RegisterType))
            {
                lstRegTypeBit.Add(tag.RegisterType);
            }
        }
        base.SetParameter(No, Cycle, Server, Port, Database, User, Password, isClientMode, dataExchange, directData);
    }

    /// <summary>
    /// ビットのタグか
    /// </summary>
    private static bool IsBitType(KMXDBSetting tag)
    {
        return (tag.DataType == DBSetting.eDeviceSize.Bit) || (tag.DataType == DBSetting.eDeviceSize.Bool);
    }

    /// <summary>
    /// ソートデータ作成
    /// 変数名で読み書きするので、タグ 1 つを 1 つのまとまりにする（EtherNet/IP の NodeId のタグと同じ）
    /// </summary>
    protected override void CreateSortedData()
    {
        if (!GlobalScript.tagDatas.ContainsKey(Name))
        {
            GlobalScript.tagDatas.Add(Name, new Dictionary<string, Dictionary<string, TagInfo>>());
        }
        Dictionary<string, List<KMXDBSetting>> dctReadTags1 = new();
        Dictionary<string, List<KMXDBSetting>> dctReadTags2 = new();
        foreach (var tag in directData.tags)
        {
            // 機番と DataTag（機番の中で一意）をキーにする（1 つの接続先を何個かの機番で使う時、別の機番の同じ名前のタグとまとめない）
            var key = MechOf(tag) + "/" + tag.DataTag;
            if (tag.IsWrite)
            {
                if (!dctReadTags2.ContainsKey(key))
                {
                    dctReadTags2.Add(key, new List<KMXDBSetting>());
                }
                dctReadTags2[key].Add((KMXDBSetting)tag.Clone());
                if (!dctWriteSortedTags.ContainsKey(key))
                {
                    dctWriteSortedTags.Add(key, new List<KMXDBSetting>());
                }
                dctWriteSortedTags[key].Add((KMXDBSetting)tag.Clone());
            }
            else
            {
                if (!dctReadTags1.ContainsKey(key))
                {
                    dctReadTags1.Add(key, new List<KMXDBSetting>());
                }
                dctReadTags1[key].Add((KMXDBSetting)tag.Clone());
            }
            // DB登録
            SetDbData(tag);
        }
        CreateSorted(dctReadTags1, ref dctReadSortedTags1);
        CreateSorted(dctReadTags2, ref dctReadSortedTags2);
        foreach (var tags in dctWriteSortedTags)
        {
            foreach (var tag in tags.Value)
            {
                SetDbPointer(tag);
            }
        }
    }

    #region 接続
    /// <summary>
    /// 接続処理
    /// TCP でつないだら、PLC の状態を読み（ルートの確認を兼ねる）、変数ごとに型とハンドルを取る
    /// </summary>
    protected override bool Connect()
    {
        if (!base.Connect())
        {
            return false;
        }
        if (resolved)
        {
            return true;
        }
        if (!PrepareNetIds(out var netIdError))
        {
            LogConnectFail(netIdError);
            Disconnect();
            return false;
        }
        // PLC の状態（RUN か）。応答が無い時はルートが無いことが多い
        if (!ReadState(out var adsState, out var err))
        {
            if (err == ERR_NO_RESPONSE)
            {
                LogConnectFail($"応答がありません。PLC 側（TwinCAT のルート）に、この PC（AMS NetId {NetIdText(sourceNetId)}・IP {LocalIp()}）が登録されているか、相手の AMS NetId（{NetIdText(targetNetId)}）が合っているか確認してください");
            }
            else
            {
                LogConnectFail($"PLC の状態が読めません {DescribeAdsError(err)}（AMS ポート {targetPort} の PLC が動いているか確認してください）");
            }
            Disconnect();
            return false;
        }
        if (!ResolveAll())
        {
            Disconnect();
            return false;
        }
        resolved = true;
        swResolve.Restart();
        prvConnectFailLog = "";
        var itemCount = dctItems.Values.Sum(d => d.Count);
        WriteLog($"接続しました PLC の状態={DescribeAdsState(adsState)} この PC={NetIdText(sourceNetId)} 変数 {dctSymbols.Count} 個（読み書きの単位 {itemCount}）", false);
        if (dctMissing.Count > 0)
        {
            WriteLog($"PLC に無い・扱えない変数 {dctMissing.Count} 個（このタグは読み書きしません）", true, dctMissing.Select(d => $"{d.Key}: {d.Value}").ToList());
        }
        return true;
    }

    /// <summary>
    /// 切断処理
    /// 取ったハンドルを返してから TCP を閉じる（応答は待たない）
    /// </summary>
    protected override void Disconnect()
    {
        var handles = dctSymbols.Values.Where(d => d.handle != 0).Select(d => d.handle).ToList();
        if ((handles.Count > 0) && (tcp._tcpClient != null) && (tcp._tcpStream != null))
        {
            for (var top = 0; top < handles.Count; top += SUM_MAX_COUNT)
            {
                var part = handles.Skip(top).Take(SUM_MAX_COUNT).ToList();
                var data = new List<byte>();
                foreach (var h in part)
                {
                    data.AddRange(BitConverter.GetBytes(ADSIGRP_SYM_RELEASEHND));
                    data.AddRange(BitConverter.GetBytes((uint)0));
                    data.AddRange(BitConverter.GetBytes((uint)4));
                }
                foreach (var h in part)
                {
                    data.AddRange(BitConverter.GetBytes(h));
                }
                var body = new List<byte>();
                body.AddRange(BitConverter.GetBytes(ADSIGRP_SUMUP_WRITE));
                body.AddRange(BitConverter.GetBytes((uint)part.Count));
                body.AddRange(BitConverter.GetBytes((uint)(part.Count * 4)));
                body.AddRange(BitConverter.GetBytes((uint)data.Count));
                body.AddRange(data);
                lock (m_ComLock)
                {
                    StreamWrite(BuildPacket(ADS_CMD_READ_WRITE, body, out _));
                }
            }
        }
        dctSymbols.Clear();
        dctItems.Clear();
        resolved = false;
        base.Disconnect();
    }

    /// <summary>
    /// 相手とこの PC の AMS NetId を決める
    /// 相手：設定（adsNetId）、無ければ IP アドレス＋.1.1（TwinCAT の既定）
    /// この PC：設定（adsLocalNetId）、無ければつないだ IP アドレス＋.1.1
    /// </summary>
    private bool PrepareNetIds(out string error)
    {
        error = "";
        targetPort = (ushort)AmsPortOf();
        if (!TryParseNetId(TargetNetIdText(), out targetNetId))
        {
            error = $"相手の AMS NetId「{TargetNetIdText()}」が読めません（例 192.168.0.10.1.1）";
            return false;
        }
        var local = (directData != null) && !string.IsNullOrWhiteSpace(directData.adsLocalNetId) ? directData.adsLocalNetId.Trim() : LocalIp() + ".1.1";
        if (!TryParseNetId(local, out sourceNetId))
        {
            error = $"この PC の AMS NetId「{local}」が読めません（例 192.168.0.20.1.1）";
            return false;
        }
        return true;
    }

    /// <summary>
    /// 相手の AMS NetId（文字）
    /// </summary>
    private string TargetNetIdText()
    {
        if ((directData != null) && !string.IsNullOrWhiteSpace(directData.adsNetId))
        {
            return directData.adsNetId.Trim();
        }
        return $"{Server}.1.1";
    }

    /// <summary>
    /// 相手の AMS ポート（設定が無ければ TwinCAT 3 の PLC1 の 851）
    /// </summary>
    private int AmsPortOf()
    {
        return ((directData != null) && (directData.adsPort > 0)) ? directData.adsPort : DEFAULT_AMS_PORT;
    }

    /// <summary>
    /// つないだ時のこの PC の IP アドレス
    /// </summary>
    private string LocalIp()
    {
        try
        {
            if ((tcp._tcpClient?.Client?.LocalEndPoint is IPEndPoint ep))
            {
                return ep.Address.MapToIPv4().ToString();
            }
        }
        catch
        {
        }
        return "127.0.0.1";
    }

    /// <summary>
    /// AMS NetId（6 つの数字を . でつないだもの）を読む
    /// </summary>
    private static bool TryParseNetId(string text, out byte[] netId)
    {
        netId = new byte[6];
        var parts = (text ?? "").Trim().Split('.');
        if (parts.Length != 6)
        {
            return false;
        }
        for (var i = 0; i < 6; i++)
        {
            if (!byte.TryParse(parts[i], out netId[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// AMS NetId を文字にする
    /// </summary>
    private static string NetIdText(byte[] netId)
    {
        return string.Join(".", netId.Select(d => d.ToString()));
    }

    /// <summary>
    /// 接続の失敗をログに出す（接続は周期ごとにやり直すので、同じ内容は続けて出さない）
    /// </summary>
    private void LogConnectFail(string message)
    {
        if (message == prvConnectFailLog)
        {
            return;
        }
        prvConnectFailLog = message;
        WriteLog(message, true);
    }

    /// <summary>
    /// 全部のタグの変数の型とハンドルを取り、読み書きの単位を作る
    /// </summary>
    /// <returns>通信が切れた時 false</returns>
    private bool ResolveAll()
    {
        dctSymbols.Clear();
        dctMissing.Clear();
        dctItems.Clear();
        var chunks = new List<KMXDBSetting>();
        foreach (var dct in new[] { dctReadSortedTags1, dctReadSortedTags2, dctWriteSortedTags })
        {
            foreach (var tags in dct)
            {
                chunks.AddRange(tags.Value);
            }
        }
        foreach (var data in chunks)
        {
            var items = BuildItems(data);
            if (tcp._tcpClient == null)
            {
                // 通信が切れた
                return false;
            }
            if (items.Count > 0)
            {
                dctItems[data] = items;
            }
        }
        return true;
    }

    /// <summary>
    /// タグの読み書きの単位を作る
    /// </summary>
    private List<AdsItem> BuildItems(KMXDBSetting data)
    {
        var items = new List<AdsItem>();
        var name = (data.NodeId ?? "").Trim();
        if (name == "")
        {
            dctMissing[$"{MechOf(data)}/{data.DataTag}"] = "変数名（NodeId）が空です";
            return items;
        }
        if (data.unitTag == null)
        {
            var sym = GetSymbol(name, true);
            if (sym == null)
            {
                return items;
            }
            var count = data.values.Count;
            var item = new AdsItem { sym = sym, valueStart = 0, valueCount = count };
            if (IsBitType(data) && (sym.kind != ElemKind.Bool) && (sym.kind != ElemKind.Other))
            {
                // ビットのタグを WORD などに詰める
                item.bitPacked = true;
                item.bitStart = Math.Max(0, data.BitNo);
                var bits = item.bitStart + count;
                var elems = (bits + sym.elemSize * 8 - 1) / (sym.elemSize * 8);
                item.length = Math.Min(sym.size, elems * sym.elemSize);
            }
            else if (sym.kind == ElemKind.Other)
            {
                dctMissing[name] = $"型 {sym.typeName} は読み書きできません（BOOL・整数・REAL・LREAL と、その配列が使えます。構造体はユニットタグにしてください）";
                return items;
            }
            else
            {
                item.length = Math.Min(sym.size, count * sym.elemSize);
            }
            if (item.length <= 0)
            {
                dctMissing[name] = $"大きさが 0 です（型 {sym.typeName}）";
                return items;
            }
            items.Add(item);
        }
        else
        {
            // ユニットタグ：変数名.メンバー名（配列は 変数名[添字].メンバー名）をそれぞれ読む
            var lowerBound = 0;
            if (data.DataCount > 1)
            {
                var parent = GetSymbol(name, false);
                if (parent == null)
                {
                    return items;
                }
                lowerBound = parent.lowerBound;
            }
            var members = data.unitTag.UnitTags;
            for (var i = 0; i < data.DataCount; i++)
            {
                for (var j = 0; j < members.Count; j++)
                {
                    var member = (data.DataCount > 1) ? $"{name}[{lowerBound + i}].{members[j].DataTag}" : $"{name}.{members[j].DataTag}";
                    var sym = GetSymbol(member, true);
                    if (tcp._tcpClient == null)
                    {
                        return items;
                    }
                    if ((sym == null) || (sym.kind == ElemKind.Other))
                    {
                        if (sym != null)
                        {
                            dctMissing[member] = $"型 {sym.typeName} は読み書きできません";
                        }
                        continue;
                    }
                    items.Add(new AdsItem { sym = sym, valueStart = i * members.Count + j, valueCount = 1, length = Math.Min(sym.size, sym.elemSize) });
                }
            }
        }
        return items;
    }

    /// <summary>
    /// 変数の型（とハンドル）を取る。取れなければ dctMissing に理由を入れて null
    /// </summary>
    /// <param name="name">変数名</param>
    /// <param name="needHandle">読み書きに使うか（ハンドルも取る）</param>
    private AdsSymbol GetSymbol(string name, bool needHandle)
    {
        if (dctMissing.ContainsKey(name))
        {
            return null;
        }
        if (!dctSymbols.TryGetValue(name, out var sym))
        {
            var nameBytes = Encoding.ASCII.GetBytes(name).Concat(new byte[] { 0 }).ToList();
            if (!AdsReadWrite(ADSIGRP_SYM_INFOBYNAMEEX, 0, 0xFFFF, nameBytes, out var info, out var err))
            {
                if (err != ERR_NO_RESPONSE)
                {
                    dctMissing[name] = (err == ADSERR_SYMBOL_NOT_FOUND) ? "PLC にこの変数がありません（名前・スコープ（MAIN. や GVL.）を確認してください）" : DescribeAdsError(err);
                }
                return null;
            }
            sym = ParseSymbol(name, info);
            if (sym == null)
            {
                dctMissing[name] = $"シンボル情報が読めません（{info.Length} バイト）";
                return null;
            }
            dctSymbols[name] = sym;
        }
        if (needHandle && (sym.handle == 0))
        {
            var nameBytes = Encoding.ASCII.GetBytes(name).Concat(new byte[] { 0 }).ToList();
            if (!AdsReadWrite(ADSIGRP_SYM_HNDBYNAME, 0, 4, nameBytes, out var h, out var err) || (h.Length < 4))
            {
                if (err != ERR_NO_RESPONSE)
                {
                    dctMissing[name] = $"ハンドルが取れません {DescribeAdsError(err)}";
                }
                return null;
            }
            sym.handle = BitConverter.ToUInt32(h, 0);
        }
        return sym;
    }

    /// <summary>
    /// シンボル情報（AdsSymbolEntry）を読む
    /// entryLength(4) iGroup(4) iOffs(4) size(4) dataType(4) flags(4) nameLength(2) typeLength(2) commentLength(2) name\0 type\0 comment\0
    /// </summary>
    private AdsSymbol ParseSymbol(string name, byte[] info)
    {
        if (info.Length < 30)
        {
            return null;
        }
        var sym = new AdsSymbol
        {
            name = name,
            size = (int)BitConverter.ToUInt32(info, 12),
            adsType = BitConverter.ToUInt32(info, 16),
        };
        var nameLength = BitConverter.ToUInt16(info, 24);
        var typeLength = BitConverter.ToUInt16(info, 26);
        var typeTop = 30 + nameLength + 1;
        if (typeTop + typeLength <= info.Length)
        {
            sym.typeName = Encoding.ASCII.GetString(info, typeTop, typeLength).Trim();
        }
        // 配列なら要素の型と添字の下限（多次元・配列の配列は一番外の下限、要素は一番内の型）
        var elem = sym.typeName;
        var first = true;
        while (true)
        {
            var m = Regex.Match(elem, @"^ARRAY\s*\[\s*(-?\d+)\s*\.\.[^\]]*\]\s*OF\s+(.+)$", RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                break;
            }
            if (first)
            {
                sym.lowerBound = int.Parse(m.Groups[1].Value);
                first = false;
            }
            elem = m.Groups[2].Value.Trim();
        }
        sym.elemTypeName = elem;
        if (!TryKindOfName(elem, out sym.kind, out sym.elemSize) && !TryKindOfAdsType(sym.adsType, out sym.kind, out sym.elemSize))
        {
            sym.kind = ElemKind.Other;
            sym.elemSize = Math.Max(1, sym.size);
        }
        return sym;
    }

    /// <summary>
    /// 型名から要素の種類と大きさ
    /// </summary>
    private static bool TryKindOfName(string typeName, out ElemKind kind, out int size)
    {
        // 別名（T_MaxString など）や範囲付きの型（INT(0..100)）は、括弧の前の名前で見る
        var name = Regex.Replace(typeName ?? "", @"\(.*\)$", "").Trim().ToUpperInvariant();
        switch (name)
        {
            case "BOOL":
            case "BIT":
                kind = ElemKind.Bool; size = 1; return true;
            case "SINT":
                kind = ElemKind.Signed; size = 1; return true;
            case "BYTE":
            case "USINT":
                kind = ElemKind.Unsigned; size = 1; return true;
            case "INT":
                kind = ElemKind.Signed; size = 2; return true;
            case "WORD":
            case "UINT":
                kind = ElemKind.Unsigned; size = 2; return true;
            case "DINT":
                kind = ElemKind.Signed; size = 4; return true;
            case "DWORD":
            case "UDINT":
            case "TIME":
            case "TOD":
            case "TIME_OF_DAY":
            case "DATE":
            case "DT":
            case "DATE_AND_TIME":
                kind = ElemKind.Unsigned; size = 4; return true;
            case "LINT":
                kind = ElemKind.Signed; size = 8; return true;
            case "LWORD":
            case "ULINT":
            case "LTIME":
                kind = ElemKind.Unsigned; size = 8; return true;
            case "REAL":
                kind = ElemKind.Real; size = 4; return true;
            case "LREAL":
                kind = ElemKind.LReal; size = 8; return true;
        }
        kind = ElemKind.Other;
        size = 0;
        return false;
    }

    /// <summary>
    /// ADS のデータ型番号から要素の種類と大きさ（型名で分からない時。列挙型・別名など）
    /// </summary>
    private static bool TryKindOfAdsType(uint adsType, out ElemKind kind, out int size)
    {
        switch (adsType)
        {
            case 2: kind = ElemKind.Signed; size = 2; return true;     // INT16
            case 3: kind = ElemKind.Signed; size = 4; return true;     // INT32
            case 4: kind = ElemKind.Real; size = 4; return true;       // REAL32
            case 5: kind = ElemKind.LReal; size = 8; return true;      // REAL64
            case 16: kind = ElemKind.Signed; size = 1; return true;    // INT8
            case 17: kind = ElemKind.Unsigned; size = 1; return true;  // UINT8
            case 18: kind = ElemKind.Unsigned; size = 2; return true;  // UINT16
            case 19: kind = ElemKind.Unsigned; size = 4; return true;  // UINT32
            case 20: kind = ElemKind.Signed; size = 8; return true;    // INT64
            case 21: kind = ElemKind.Unsigned; size = 8; return true;  // UINT64
            case 33: kind = ElemKind.Bool; size = 1; return true;      // BIT
        }
        kind = ElemKind.Other;
        size = 0;
        return false;
    }

    /// <summary>
    /// PLC の状態を読む
    /// </summary>
    private bool ReadState(out ushort adsState, out uint err)
    {
        adsState = 0;
        if (!Request(ADS_CMD_READ_STATE, new List<byte>(), out var body, out err))
        {
            return false;
        }
        if (body.Length < 8)
        {
            err = ERR_NO_RESPONSE;
            return false;
        }
        err = BitConverter.ToUInt32(body, 0);
        adsState = BitConverter.ToUInt16(body, 4);
        return err == 0;
    }
    #endregion 接続

    #region 受信・送信
    /// <summary>
    /// 受信処理
    /// 全部のタグの変数を Sum Read でまとめて読む。読めないタグがあっても、ほかのタグが読めれば成功とする
    /// </summary>
    protected override bool Recieve()
    {
        var chunks = new List<KMXDBSetting>();
        foreach (var tags in dctReadSortedTags1)
        {
            chunks.AddRange(tags.Value);
        }
        if (isFirst)
        {
            // 初回のみ書き込みデータも読む（PLC の今の値から始める・ビットを詰める変数のほかのビットを覚える）
            foreach (var tags in dctReadSortedTags2)
            {
                chunks.AddRange(tags.Value);
            }
        }
        if (chunks.Count == 0)
        {
            return true;
        }
        dctFailReasons.Clear();
        var entries = new List<(KMXDBSetting data, AdsItem item)>();
        foreach (var data in chunks)
        {
            if (dctItems.TryGetValue(data, out var items))
            {
                foreach (var item in items)
                {
                    entries.Add((data, item));
                }
            }
        }
        var ok = false;
        var needResolve = false;
        foreach (var group in SplitEntries(entries, true))
        {
            ok |= SumRead(group, ref needResolve);
            if (!IsConnected)
            {
                LogFails("受信", ref prvRecieveFailLog);
                return false;
            }
        }
        LogFails("受信", ref prvRecieveFailLog);
        CheckResolve(needResolve);
        return ok;
    }

    /// <summary>
    /// 送信処理
    /// 書き込みタグの変数を Sum Write でまとめて書く
    /// </summary>
    protected override bool Send()
    {
        var entries = new List<(KMXDBSetting data, AdsItem item)>();
        foreach (var tags in dctWriteSortedTags)
        {
            foreach (var data in tags.Value)
            {
                if (dctItems.TryGetValue(data, out var items))
                {
                    foreach (var item in items)
                    {
                        entries.Add((data, item));
                    }
                }
            }
        }
        if (entries.Count == 0)
        {
            return true;
        }
        dctFailReasons.Clear();
        var ret = true;
        var needResolve = false;
        foreach (var group in SplitEntries(entries, false))
        {
            ret &= SumWrite(group, ref needResolve);
            if (!IsConnected)
            {
                LogFails("送信", ref prvSendFailLog);
                return false;
            }
        }
        LogFails("送信", ref prvSendFailLog);
        CheckResolve(needResolve);
        return ret;
    }

    /// <summary>
    /// PLC にダウンロードし直してハンドルが使えなくなった時、つなぎ直して取り直す（続けては取り直さない）
    /// </summary>
    private void CheckResolve(bool needResolve)
    {
        if (needResolve && (swResolve.ElapsedMilliseconds > RESOLVE_INTERVAL_MS))
        {
            WriteLog("変数のハンドルが使えなくなりました（PLC にダウンロードし直した？）。つなぎ直して取り直します", true);
            Disconnect();
        }
    }

    /// <summary>
    /// 点数とバイト数の上限で分ける
    /// </summary>
    private List<List<(KMXDBSetting data, AdsItem item)>> SplitEntries(List<(KMXDBSetting data, AdsItem item)> entries, bool isRead)
    {
        var groups = new List<List<(KMXDBSetting data, AdsItem item)>>();
        var current = new List<(KMXDBSetting data, AdsItem item)>();
        var bytes = 0;
        foreach (var e in entries)
        {
            // 読み：応答にエラー(4)＋データ　書き：要求に IG/IO/長さ(12)＋データ
            var size = e.item.length + (isRead ? 4 : 12);
            if ((current.Count > 0) && ((current.Count >= SUM_MAX_COUNT) || (bytes + size > SUM_MAX_BYTES)))
            {
                groups.Add(current);
                current = new();
                bytes = 0;
            }
            current.Add(e);
            bytes += size;
        }
        if (current.Count > 0)
        {
            groups.Add(current);
        }
        return groups;
    }

    /// <summary>
    /// まとめて読む（Sum Read：0xF080。要求は IG/IO/長さ の並び、応答は エラーの並び＋データの並び）
    /// </summary>
    /// <returns>1 つでも読めたら true</returns>
    private bool SumRead(List<(KMXDBSetting data, AdsItem item)> group, ref bool needResolve)
    {
        var req = new List<byte>();
        var total = group.Count * 4;
        foreach (var (data, item) in group)
        {
            req.AddRange(BitConverter.GetBytes(ADSIGRP_SYM_VALBYHND));
            req.AddRange(BitConverter.GetBytes(item.sym.handle));
            req.AddRange(BitConverter.GetBytes((uint)item.length));
            total += item.length;
        }
        if (!AdsReadWrite(ADSIGRP_SUMUP_READ, (uint)group.Count, total, req, out var res, out var err))
        {
            var reason = (err == ERR_NO_RESPONSE) ? "応答なし（切断など）" : $"まとめて読む要求が失敗 {DescribeAdsError(err)}";
            foreach (var (data, item) in group)
            {
                RecordFail(data, item, reason);
            }
            return false;
        }
        var ok = false;
        var offset = group.Count * 4;
        for (var i = 0; i < group.Count; i++)
        {
            var (data, item) = group[i];
            var subErr = (i * 4 + 4 <= res.Length) ? BitConverter.ToUInt32(res, i * 4) : ERR_NO_RESPONSE;
            if (subErr != 0)
            {
                RecordFail(data, item, DescribeAdsError(subErr));
                needResolve |= (subErr == ADSERR_SYMBOL_NOT_FOUND) || (subErr == ADSERR_SYMBOL_VERSION_INVALID);
            }
            else if (offset + item.length > res.Length)
            {
                RecordFail(data, item, $"応答が短い（{res.Length} バイト）");
            }
            else
            {
                SetValues(data, item, res, offset);
                ok = true;
            }
            offset += item.length;
        }
        return ok;
    }

    /// <summary>
    /// まとめて書く（Sum Write：0xF081。要求は IG/IO/長さ の並び＋データの並び、応答は エラーの並び）
    /// </summary>
    private bool SumWrite(List<(KMXDBSetting data, AdsItem item)> group, ref bool needResolve)
    {
        var head = new List<byte>();
        var body = new List<byte>();
        foreach (var (data, item) in group)
        {
            var bytes = GetValues(data, item);
            head.AddRange(BitConverter.GetBytes(ADSIGRP_SYM_VALBYHND));
            head.AddRange(BitConverter.GetBytes(item.sym.handle));
            head.AddRange(BitConverter.GetBytes((uint)bytes.Length));
            body.AddRange(bytes);
        }
        head.AddRange(body);
        if (!AdsReadWrite(ADSIGRP_SUMUP_WRITE, (uint)group.Count, group.Count * 4, head, out var res, out var err))
        {
            var reason = (err == ERR_NO_RESPONSE) ? "応答なし（切断など）" : $"まとめて書く要求が失敗 {DescribeAdsError(err)}";
            foreach (var (data, item) in group)
            {
                RecordFail(data, item, reason);
            }
            return false;
        }
        var ret = true;
        for (var i = 0; i < group.Count; i++)
        {
            var subErr = (i * 4 + 4 <= res.Length) ? BitConverter.ToUInt32(res, i * 4) : ERR_NO_RESPONSE;
            if (subErr != 0)
            {
                RecordFail(group[i].data, group[i].item, DescribeAdsError(subErr));
                needResolve |= (subErr == ADSERR_SYMBOL_NOT_FOUND) || (subErr == ADSERR_SYMBOL_VERSION_INVALID);
                ret = false;
            }
        }
        return ret;
    }

    /// <summary>
    /// 読んだバイト列をタグの値に入れる
    /// float は Value(切り捨て) / fValue / isFloat の 3 つを入れる（ComEthernetIP と同じ）
    /// </summary>
    private void SetValues(KMXDBSetting data, AdsItem item, byte[] buff, int offset)
    {
        if (item.bitPacked)
        {
            if ((item.sym.lastRaw == null) || (item.sym.lastRaw.Length < item.length))
            {
                item.sym.lastRaw = new byte[item.length];
            }
            Array.Copy(buff, offset, item.sym.lastRaw, 0, item.length);
        }
        if (item.bitPacked)
        {
            for (var k = 0; k < item.valueCount; k++)
            {
                var bit = item.bitStart + k;
                if (bit / 8 >= item.length)
                {
                    break;
                }
                var tag = ValueAt(data, item.valueStart + k);
                if (tag != null)
                {
                    tag.Value = (buff[offset + bit / 8] >> (bit % 8)) & 1;
                    tag.isFloat = false;
                }
            }
            return;
        }
        var sym = item.sym;
        for (var k = 0; k < item.valueCount; k++)
        {
            var pos = offset + k * sym.elemSize;
            if (pos + sym.elemSize > offset + item.length)
            {
                break;
            }
            var tag = ValueAt(data, item.valueStart + k);
            if (tag == null)
            {
                continue;
            }
            switch (sym.kind)
            {
                case ElemKind.Real:
                    {
                        var f = BitConverter.ToSingle(buff, pos);
                        tag.Value = (int)f;
                        tag.fValue = f;
                        tag.isFloat = true;
                        break;
                    }
                case ElemKind.LReal:
                    {
                        // LREAL は単精度に丸めて入れる（ComOpcUa・ComEthernetIP と同じ）
                        var d = BitConverter.ToDouble(buff, pos);
                        tag.Value = (int)d;
                        tag.fValue = (float)d;
                        tag.isFloat = true;
                        break;
                    }
                case ElemKind.Bool:
                    tag.Value = (buff[pos] != 0) ? 1 : 0;
                    tag.isFloat = false;
                    break;
                default:
                    tag.Value = ReadInt(buff, pos, sym.elemSize, sym.kind == ElemKind.Signed);
                    tag.isFloat = false;
                    break;
            }
        }
    }

    /// <summary>
    /// タグの値を書き込むバイト列にする（PLC の型に合わせて変換する。REAL の変数に整数のタグを書いても値で入る）
    /// </summary>
    private byte[] GetValues(KMXDBSetting data, AdsItem item)
    {
        var bytes = new byte[item.length];
        if (item.bitPacked)
        {
            // ほかのビットは前に読んだ値のまま
            if (item.sym.lastRaw != null)
            {
                Array.Copy(item.sym.lastRaw, bytes, Math.Min(bytes.Length, item.sym.lastRaw.Length));
            }
            for (var k = 0; k < item.valueCount; k++)
            {
                var bit = item.bitStart + k;
                if (bit / 8 >= bytes.Length)
                {
                    break;
                }
                var tag = ValueAt(data, item.valueStart + k);
                var on = (tag != null) && (tag.isFloat ? (tag.fValue != 0) : (tag.Value != 0));
                if (on)
                {
                    bytes[bit / 8] |= (byte)(1 << (bit % 8));
                }
                else
                {
                    bytes[bit / 8] &= (byte)~(1 << (bit % 8));
                }
            }
            return bytes;
        }
        var sym = item.sym;
        for (var k = 0; k < item.valueCount; k++)
        {
            var pos = k * sym.elemSize;
            if (pos + sym.elemSize > bytes.Length)
            {
                break;
            }
            var tag = ValueAt(data, item.valueStart + k);
            double value = (tag == null) ? 0 : (tag.isFloat ? tag.fValue : tag.Value);
            byte[] b;
            switch (sym.kind)
            {
                case ElemKind.Real:
                    b = BitConverter.GetBytes((float)value);
                    break;
                case ElemKind.LReal:
                    b = BitConverter.GetBytes(value);
                    break;
                case ElemKind.Bool:
                    b = new byte[] { (byte)((value != 0) ? 1 : 0) };
                    break;
                default:
                    b = BitConverter.GetBytes((long)Math.Round(value));
                    break;
            }
            Array.Copy(b, 0, bytes, pos, Math.Min(b.Length, sym.elemSize));
        }
        return bytes;
    }

    /// <summary>
    /// タグの index 番目の値の入れ物（無ければ null）
    /// </summary>
    private static TagInfo ValueAt(KMXDBSetting data, int index)
    {
        return ((index >= 0) && (index < data.values.Count)) ? data.values[index] : null;
    }

    /// <summary>
    /// 整数を読む（リトルエンディアン）
    /// </summary>
    private static int ReadInt(byte[] buff, int pos, int size, bool signed)
    {
        switch (size)
        {
            case 1:
                return signed ? (sbyte)buff[pos] : buff[pos];
            case 2:
                return signed ? BitConverter.ToInt16(buff, pos) : BitConverter.ToUInt16(buff, pos);
            case 8:
                return unchecked((int)BitConverter.ToInt64(buff, pos));
            default:
                return BitConverter.ToInt32(buff, pos);
        }
    }
    #endregion 受信・送信

    #region ADS の電文
    /// <summary>
    /// ReadWrite（コマンド 9）
    /// </summary>
    /// <param name="indexGroup">インデックスグループ</param>
    /// <param name="indexOffset">インデックスオフセット</param>
    /// <param name="readLength">読む長さ</param>
    /// <param name="writeData">書くデータ</param>
    /// <param name="readData">読んだデータ</param>
    /// <param name="err">エラー（応答が無ければ ERR_NO_RESPONSE）</param>
    private bool AdsReadWrite(uint indexGroup, uint indexOffset, int readLength, List<byte> writeData, out byte[] readData, out uint err)
    {
        readData = Array.Empty<byte>();
        var req = new List<byte>();
        req.AddRange(BitConverter.GetBytes(indexGroup));
        req.AddRange(BitConverter.GetBytes(indexOffset));
        req.AddRange(BitConverter.GetBytes((uint)readLength));
        req.AddRange(BitConverter.GetBytes((uint)writeData.Count));
        req.AddRange(writeData);
        if (!Request(ADS_CMD_READ_WRITE, req, out var body, out err))
        {
            return false;
        }
        // result(4) length(4) data
        if (body.Length < 8)
        {
            err = (body.Length >= 4) ? BitConverter.ToUInt32(body, 0) : ERR_NO_RESPONSE;
            return false;
        }
        err = BitConverter.ToUInt32(body, 0);
        if (err != 0)
        {
            return false;
        }
        var length = (int)Math.Min(BitConverter.ToUInt32(body, 4), (uint)(body.Length - 8));
        readData = new byte[length];
        Array.Copy(body, 8, readData, 0, length);
        return true;
    }

    /// <summary>
    /// 要求を送って応答のデータ部を受け取る（AMS ヘッダのエラーと要求の番号を確かめる）
    /// </summary>
    private bool Request(ushort command, List<byte> data, out byte[] body, out uint err)
    {
        body = Array.Empty<byte>();
        if (tcp._tcpClient == null)
        {
            err = ERR_NO_RESPONSE;
            return false;
        }
        var packet = BuildPacket(command, data, out var id);
        var res = SendCommand(packet);
        // ExtractPayload の形：errorCode(4) invokeId(4) data
        if (res.Count < 8)
        {
            // 応答が無い・相手が閉じた（ルートが無い時、TwinCAT は接続を閉じる）。次の周でつなぎ直す
            err = ERR_NO_RESPONSE;
            if (tcp._tcpClient != null)
            {
                Disconnect();
            }
            return false;
        }
        var arr = res.ToArray();
        err = BitConverter.ToUInt32(arr, 0);
        if (err != 0)
        {
            return false;
        }
        if (BitConverter.ToUInt32(arr, 4) != id)
        {
            // 前の要求の遅れた応答など。ずれたまま続けないよう、つなぎ直す
            WriteLog($"応答の番号が違います（送った {id}・来た {BitConverter.ToUInt32(arr, 4)}）。つなぎ直します", true);
            Disconnect();
            err = ERR_NO_RESPONSE;
            return false;
        }
        body = new byte[arr.Length - 8];
        Array.Copy(arr, 8, body, 0, body.Length);
        return true;
    }

    /// <summary>
    /// AMS/TCP ヘッダ(6)＋AMS ヘッダ(32)＋データ を組み立てる
    /// </summary>
    private List<byte> BuildPacket(ushort command, List<byte> data, out uint id)
    {
        id = unchecked(++invokeId);
        var pkt = new List<byte>(AMS_TCP_HEADER_SIZE + AMS_HEADER_SIZE + data.Count);
        // AMS/TCP ヘッダ
        pkt.AddRange(BitConverter.GetBytes((ushort)0));
        pkt.AddRange(BitConverter.GetBytes((uint)(AMS_HEADER_SIZE + data.Count)));
        // AMS ヘッダ
        pkt.AddRange(targetNetId);
        pkt.AddRange(BitConverter.GetBytes(targetPort));
        pkt.AddRange(sourceNetId);
        pkt.AddRange(BitConverter.GetBytes(SOURCE_PORT));
        pkt.AddRange(BitConverter.GetBytes(command));
        pkt.AddRange(BitConverter.GetBytes((ushort)0x0004));    // 要求・ADS コマンド
        pkt.AddRange(BitConverter.GetBytes((uint)data.Count));
        pkt.AddRange(BitConverter.GetBytes((uint)0));           // エラーコード
        pkt.AddRange(BitConverter.GetBytes(id));
        pkt.AddRange(data);
        return pkt;
    }

    /// <summary>
    /// 応答から AMS ヘッダのエラーコード以降（errorCode(4) invokeId(4) data）を切り出す
    /// </summary>
    protected override List<byte> ExtractPayload(byte[] buff, int size)
    {
        var lstTmp = new List<byte>();
        if (size < AMS_TCP_HEADER_SIZE + AMS_HEADER_SIZE)
        {
            return lstTmp;
        }
        for (var i = AMS_ERROR_OFFSET; i < size; i++)
        {
            lstTmp.Add(buff[i]);
        }
        return lstTmp;
    }

    /// <summary>
    /// 応答の全長（AMS/TCP ヘッダ 6 バイト＋ヘッダのオフセット 2 にある長さ）
    /// </summary>
    protected override int GetFrameLength(byte[] buffer, int size)
    {
        if ((size >= 2) && (BitConverter.ToUInt16(buffer, 0) != 0))
        {
            // AMS/TCP の応答でなければ長さを信じない
            return -1;
        }
        if (size < AMS_TCP_HEADER_SIZE)
        {
            return AMS_TCP_HEADER_SIZE;
        }
        return AMS_TCP_HEADER_SIZE + (int)BitConverter.ToUInt32(buffer, 2);
    }
    #endregion ADS の電文

    #region ログ
    /// <summary>
    /// 失敗したタグを理由付きで覚える（同じ周で先に覚えた理由を優先する）
    /// </summary>
    private void RecordFail(KMXDBSetting data, AdsItem item, string reason)
    {
        var name = item?.sym?.name ?? data.NodeId ?? data.DataTag;
        if (!dctFailReasons.ContainsKey(name))
        {
            dctFailReasons.Add(name, reason);
        }
    }

    /// <summary>
    /// この周で失敗したタグをログに出す（失敗したタグと理由の並びが前と変わった時だけ）
    /// </summary>
    private void LogFails(string kind, ref string prvLog)
    {
        var items = dctFailReasons.Select(d => $"{d.Key}: {d.Value}").ToList();
        var log = string.Join(" / ", items);
        if (log == prvLog)
        {
            return;
        }
        if (items.Count == 0)
        {
            WriteLog($"{kind}の失敗はなくなりました", false);
        }
        else
        {
            var note = (kind == "受信") ? "（このタグは無視して、ほかのタグで続けます）" : "";
            WriteLog($"{kind}に失敗した変数 {items.Count} 個{note}", true, items);
        }
        prvLog = log;
    }

    /// <summary>
    /// ログを出す（ビルドでは Player.log、エディタでは Editor.log。Ctrl+Shift+L で開ける）
    /// </summary>
    private void WriteLog(string message, bool isWarning, List<string> details = null)
    {
        var sb = new StringBuilder();
        sb.Append($"[ADS] {Server}:{Port} {DateTime.Now:HH:mm:ss.fff} {message}");
        if (details != null)
        {
            foreach (var d in details)
            {
                sb.Append($"\n    {d}");
            }
        }
        if (isWarning)
        {
            Debug.LogWarning(sb.ToString());
        }
        else
        {
            Debug.Log(sb.ToString());
        }
    }

    /// <summary>
    /// ADS のエラー番号を名前付きの文字列にする
    /// </summary>
    private static string DescribeAdsError(uint err)
    {
        string name;
        switch (err)
        {
            case ERR_NO_RESPONSE: return "応答なし";
            case 0x6: name = "相手の AMS ポートが無い（PLC が動いていない・ポート番号違い）"; break;
            case 0x7: name = "相手のマシンが見つからない（AMS ルートが無い・NetId 違い）"; break;
            case 0x701: name = "サービスが使えない"; break;
            case 0x702: name = "インデックスグループが違う"; break;
            case 0x703: name = "インデックスオフセットが違う"; break;
            case 0x704: name = "読み書きできない"; break;
            case 0x705: name = "大きさが違う"; break;
            case 0x706: name = "値が不正"; break;
            case 0x707: name = "PLC が準備できていない（RUN でない）"; break;
            case 0x710: name = "変数が無い"; break;
            case 0x711: name = "シンボルの版が違う（PLC にダウンロードし直した）"; break;
            case 0x745: name = "タイムアウト"; break;
            default: name = "エラー"; break;
        }
        return $"0x{err:X}（{name}）";
    }

    /// <summary>
    /// ADS の状態を文字にする
    /// </summary>
    private static string DescribeAdsState(ushort state)
    {
        switch (state)
        {
            case 5: return "RUN";
            case 6: return "STOP";
            case 15: return "CONFIG";
            case 16: return "RECONFIG";
            default: return state.ToString();
        }
    }
    #endregion ログ
}
