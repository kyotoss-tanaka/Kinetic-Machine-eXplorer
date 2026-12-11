using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Application Settings の設定値（PlayerPrefs に保存し、次の起動でも同じ値で始める）。
/// 保存先はこのPC・このアプリ単位（XR表示の設定と同じ仕組み）。データフォルダの設定ではないので KMXTool の出力で上書きされない
/// </summary>
public static class AppSettings
{
    private const string KeyLines = "kmx.setting.useLines";
    private const string KeyPhysics = "kmx.setting.usePhysics";
    private const string KeyCollision = "kmx.setting.useCollision";
    private const string KeyHistory = "kmx.setting.useHistory";

    /// <summary>
    /// 見るだけの履歴（TimeController の Prev/Next で過去の見た目を表示する）。記録の分だけ処理が重くなるので既定は OFF
    /// </summary>
    public static bool UseHistory
    {
        get
        {
            if (!historyLoaded)
            {
                useHistory = Get(KeyHistory, false);
                historyLoaded = true;
            }
            return useHistory;
        }
        set
        {
            useHistory = value;
            historyLoaded = true;
            Set(KeyHistory, value);
        }
    }
    private static bool useHistory;
    private static bool historyLoaded;

    private const string KeyEstimatedStroke = "kmx.setting.useEstimatedStroke";

    /// <summary>
    /// 推定の可動範囲を使う（KMXTool で可動範囲を入れていないユニットは、CAD から推定した範囲を使う。
    /// 往復のゴーストと干渉チェックの動作範囲に効く）。既定は ON
    /// </summary>
    public static bool UseEstimatedStroke
    {
        get
        {
            if (!estimatedStrokeLoaded)
            {
                useEstimatedStroke = Get(KeyEstimatedStroke, true);
                estimatedStrokeLoaded = true;
            }
            return useEstimatedStroke;
        }
        set
        {
            useEstimatedStroke = value;
            estimatedStrokeLoaded = true;
            Set(KeyEstimatedStroke, value);
        }
    }
    private static bool useEstimatedStroke;
    private static bool estimatedStrokeLoaded;

    private const string KeyExMechDetailLog = "kmx.setting.exMechDetailLog";

    /// <summary>
    /// 拡張機構の詳しいログ（読み込みの時、うまく行った機構にも、設定の読み込み・候補ごとの試し・初期化の値などの細かい行を付ける）。
    /// 既定は OFF（うまく行った機構は 1 行だけ。警告・知らせがある時は OFF でも細かい行を付ける）。効くのは次の読み込みから
    /// </summary>
    public static bool ExMechDetailLog
    {
        get
        {
            if (!exMechDetailLogLoaded)
            {
                exMechDetailLog = Get(KeyExMechDetailLog, false);
                exMechDetailLogLoaded = true;
            }
            return exMechDetailLog;
        }
        set
        {
            exMechDetailLog = value;
            exMechDetailLogLoaded = true;
            Set(KeyExMechDetailLog, value);
        }
    }
    private static bool exMechDetailLog;
    private static bool exMechDetailLogLoaded;

    /// <summary>
    /// 輪郭線の表示（既定は Prefab と同じ ON）
    /// </summary>
    public static bool UseLines
    {
        get => Get(KeyLines, true);
        set
        {
            GlobalScript.isLiens = value;
            Set(KeyLines, value);
        }
    }

    /// <summary>
    /// 物理（既定は Prefab と同じ ON）
    /// </summary>
    public static bool UsePhysics
    {
        get => Get(KeyPhysics, true);
        set
        {
            Physics.simulationMode = value ? SimulationMode.FixedUpdate : SimulationMode.Script;
            Set(KeyPhysics, value);
        }
    }

    /// <summary>
    /// 衝突判定（既定は Prefab と同じ OFF）
    /// </summary>
    public static bool UseCollision
    {
        get => Get(KeyCollision, false);
        set
        {
            GlobalScript.isCollision = value;
            Set(KeyCollision, value);
        }
    }

    /// <summary>
    /// 3D表示の描画解像度の倍率（URP の Render Scale。1=画面と同じ）。
    /// 塗り（画素数）が律速の内蔵GPU機で下げると軽くなる。外部GPU機もあるので機械ごとに選べるようにする。UI は等倍のまま
    /// </summary>
    public static float RenderScale
    {
        get => Mathf.Clamp(PlayerPrefs.GetFloat(KeyRenderScale, 1f), MinRenderScale, 1f);
        set
        {
            value = Mathf.Clamp(value, MinRenderScale, 1f);
            ApplyRenderScale(value);
            PlayerPrefs.SetFloat(KeyRenderScale, value);
            PlayerPrefs.Save();
        }
    }
    private const string KeyRenderScale = "kmx.setting.renderScale";

    /// <summary>
    /// 時間を合わせる MICKS エミュレータのインスタンス番号（1〜4。0 で使わない）。
    /// 合わせている間は PLC・MICKS・KMX が同じ仮想時間で動く（EmuTimeLink）。起動の引数 -micksEmu n が優先
    /// </summary>
    public static int EmuSyncInstance
    {
        get => Mathf.Clamp(PlayerPrefs.GetInt(KeyEmuSync, 0), 0, 4);
        set
        {
            value = Mathf.Clamp(value, 0, 4);
            EmuTimeLink.SetInstance(value);
            PlayerPrefs.SetInt(KeyEmuSync, value);
            PlayerPrefs.Save();
        }
    }
    private const string KeyEmuSync = "kmx.setting.emuSync";

    /// <summary>
    /// 入る共有の時計の番号（Local\EMU_CLOCK_G の G、1〜9。0 でインスタンス番号と同じ）。
    /// MICKS を何台もまとめた時計（例：インスタンス 1 と 2 が時計 1）に入る時に選ぶ。起動の引数 -emuClock G が優先
    /// </summary>
    public static int EmuClockId
    {
        get => Mathf.Clamp(PlayerPrefs.GetInt(KeyEmuClock, 0), 0, 9);
        set
        {
            value = Mathf.Clamp(value, 0, 9);
            EmuTimeLink.SetClockId(value);
            PlayerPrefs.SetInt(KeyEmuClock, value);
            PlayerPrefs.Save();
        }
    }
    private const string KeyEmuClock = "kmx.setting.emuClock";
    private const float MinRenderScale = 0.5f;

    /// <summary>
    /// 起動時の Render Scale（エディタでは終了時にこの値へ戻す。URP の設定はアセットなので、変えたままだとファイルに残る）
    /// </summary>
    private static float orgRenderScale = -1f;

    /// <summary>
    /// 使っている URP の設定に Render Scale を入れる
    /// </summary>
    private static void ApplyRenderScale(float scale)
    {
        if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp))
        {
            return;
        }
        if (orgRenderScale < 0f)
        {
            orgRenderScale = urp.renderScale;
#if UNITY_EDITOR
            Application.quitting += () =>
            {
                if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset)
                {
                    asset.renderScale = orgRenderScale;
                }
                orgRenderScale = -1f;
            };
#endif
        }
        if (!Mathf.Approximately(urp.renderScale, scale))
        {
            urp.renderScale = scale;
            Debug.Log($"[RenderScale] 3D表示の描画解像度 {scale * 100f:0}%");
        }
    }

    /// <summary>
    /// 起動時に保存してある値を反映する（GlobalScript の初期化の後。メニューを開かなくても効くように）
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void ApplySaved()
    {
        historyLoaded = false;
        estimatedStrokeLoaded = false;
        GlobalScript.isLiens = UseLines;
        Physics.simulationMode = UsePhysics ? SimulationMode.FixedUpdate : SimulationMode.Script;
        GlobalScript.isCollision = UseCollision;
        ApplyRenderScale(RenderScale);
    }

    private static bool Get(string key, bool defaultValue)
    {
        return PlayerPrefs.GetInt(key, defaultValue ? 1 : 0) == 1;
    }

    private static void Set(string key, bool value)
    {
        PlayerPrefs.SetInt(key, value ? 1 : 0);
        PlayerPrefs.Save();
    }
}
