using UnityEngine;
using static Parameters.PostgresSetting;

/// <summary>
/// 直接通信の接続先を、KMX の画面（Direct Com Info の Emu の欄）で実機とエミュレータに切り替える。
/// 選んだ値はこの PC に保存し（PlayerPrefs）、次のロード（F5）で接続先に当てる。
/// KMXTool の出力と同じ値を選んだら保存を消す（KMXTool の設定に戻る）。
/// 切り替えられるのは MC プロトコル・EtherNet/IP（PLC エミュレータ）と MICKS（MICKS エミュレータ）だけ
/// </summary>
public static class DirectEmuSwitch
{
    /// <summary>エミュレータの IP アドレス（この PC の中だけで待つ）</summary>
    public const string EmulatorIpAddress = "127.0.0.1";

    private const string KeyPrefix = "kmx.directEmu.";

    /// <summary>
    /// エミュレータのポート（KMXTool の出力 ＞ エミュレータにつないでいればそのポート ＞ プロトコルの初期値）。エミュレータの無いプロトコルは 0
    /// </summary>
    public static int EmulatorPort(KmxDirectData d)
    {
        if (d.emulatorPortNo > 0)
        {
            return d.emulatorPortNo;
        }
        if (d.exportedIsEmulator)
        {
            return d.PortNo;
        }
        return DefaultEmulatorPort(d);
    }

    private static int DefaultEmulatorPort(KmxDirectData d)
    {
        if (d.isMcProtocol)
        {
            return 5010;
        }
        if (d.isMicks)
        {
            return 2002;
        }
        if (d.isEtherNetIP)
        {
            // PLC エミュレータの AB の PLC（EtherNet/IP の標準ポート）
            return 44818;
        }
        return 0;
    }

    /// <summary>
    /// 実機の接続先（分からなければ false。古い KMXTool の出力でエミュレータにつないでいる時）
    /// </summary>
    public static bool TryGetReal(KmxDirectData d, out string ip, out int port)
    {
        if (d.realPortNo > 0)
        {
            ip = d.realIpAddress;
            port = d.realPortNo;
            return true;
        }
        if (!d.exportedIsEmulator)
        {
            ip = d.IpAddress;
            port = d.PortNo;
            return true;
        }
        ip = "";
        port = 0;
        return false;
    }

    /// <summary>
    /// 切り替えられるか（エミュレータの有るプロトコルで、実機の接続先が分かる）
    /// </summary>
    public static bool CanSwitch(KmxDirectData d)
    {
        return (DefaultEmulatorPort(d) > 0) && (EmulatorPort(d) > 0) && TryGetReal(d, out _, out _);
    }

    /// <summary>
    /// 保存の鍵（機番と実機の接続先。プロジェクトが変わっても同じ機械なら同じ選択になる）
    /// </summary>
    private static string Key(KmxDirectData d)
    {
        TryGetReal(d, out var ip, out var port);
        return $"{KeyPrefix}{d.mechId}.{ip}:{port}";
    }

    /// <summary>
    /// 次のロードでエミュレータにつなぐか（保存が無ければ KMXTool の出力のまま）
    /// </summary>
    public static bool Wanted(KmxDirectData d)
    {
        if (!CanSwitch(d))
        {
            return d.isEmulator;
        }
        var key = Key(d);
        return PlayerPrefs.HasKey(key) ? PlayerPrefs.GetInt(key) == 1 : d.exportedIsEmulator;
    }

    /// <summary>
    /// 次のロードでエミュレータにつなぐかを保存する（KMXTool の出力と同じなら保存を消す）
    /// </summary>
    public static void SetWanted(KmxDirectData d, bool emulator)
    {
        if (!CanSwitch(d))
        {
            return;
        }
        var key = Key(d);
        if (emulator == d.exportedIsEmulator)
        {
            PlayerPrefs.DeleteKey(key);
        }
        else
        {
            PlayerPrefs.SetInt(key, emulator ? 1 : 0);
        }
        PlayerPrefs.Save();
    }

    /// <summary>
    /// 選んだ方の接続先（画面の表示用）
    /// </summary>
    public static string Address(KmxDirectData d, bool emulator)
    {
        if (emulator)
        {
            return $"{EmulatorIpAddress}:{EmulatorPort(d)}";
        }
        return TryGetReal(d, out var ip, out var port) ? $"{ip}:{port}" : $"{d.IpAddress}:{d.PortNo}";
    }

    /// <summary>
    /// ロードした接続先に、保存してある選択を当てる（通信のコンポーネントを作る前に呼ぶ）
    /// </summary>
    public static void Apply(KmxDirectData d)
    {
        d.exportedIsEmulator = d.isEmulator;
        if (!CanSwitch(d))
        {
            return;
        }
        var emulator = Wanted(d);
        if (emulator == d.isEmulator)
        {
            return;
        }
        if (emulator)
        {
            d.IpAddress = EmulatorIpAddress;
            d.PortNo = EmulatorPort(d);
        }
        else
        {
            TryGetReal(d, out var ip, out var port);
            d.IpAddress = ip;
            d.PortNo = port;
        }
        d.isEmulator = emulator;
        Debug.Log($"[DirectEmuSwitch] {d.mechId} {d.protocol}: KMX の画面の選択で{(emulator ? "エミュレータ" : "実機")}につなぎます（{d.IpAddress}:{d.PortNo}）");
    }
}
