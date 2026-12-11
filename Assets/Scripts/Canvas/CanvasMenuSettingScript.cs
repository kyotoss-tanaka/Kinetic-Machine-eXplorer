using NUnit.Framework;
using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;
using UnityEngine.Windows;
using static System.Net.Mime.MediaTypeNames;

public class CanvasMenuSettingScript : CanvasMenuBaseScript
{
    private TextMeshProUGUI fpsText;
    private TextMeshProUGUI timeText;
    private Toggle useLiensToggle;
    private Toggle usePhysicsToggle;
    private Toggle useHistoryToggle;
    private Toggle useEstimatedStrokeToggle;
    private Toggle exMechDetailLogToggle;
    private List<float> times = new();
    private List<float> fpss = new();
    private float fpsRefreshTimer;   // FPS表示の更新間引き用

    /// <summary>
    /// 3D表示の描画解像度の選択肢（URP の Render Scale）
    /// </summary>
    private static readonly float[] RenderScales = { 1f, 0.75f, 0.5f };
    private readonly List<Button> renderScaleButtons = new();

    /// <summary>
    /// MICKS エミュレータとの時間合わせのボタン（押すたびに Off→#1→…→#4→Off）
    /// </summary>
    private Button emuSyncButton;
    private TMP_Text emuSyncText;

    /// <summary>
    /// 入る共有の時計の番号のボタン（押すたびに Auto→#1→…→#4→Auto。Auto はインスタンス番号と同じ）
    /// </summary>
    private Button emuClockButton;
    private TMP_Text emuClockText;

    #region 初期化処理
    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Awake()
    {
        // 履歴のチェックを足す。枠の組み立て（base.Awake）より前に足し、色・フォント・余白を他のチェックとそろえる
        AddHistoryToggle();
        // 描画解像度の行を履歴の下に足す（同じく枠の組み立て前）
        AddRenderScaleRow();
        // エミュレータとの時間合わせの行を描画解像度の下に足す
        AddEmuSyncRow();
        // 共有の時計の番号の行を時間合わせの下に足す
        AddEmuClockRow();
        // 推定の可動範囲のチェックを時計の番号の下に足す
        AddEstimatedStrokeToggle();
        // 拡張機構の詳しいログのチェックを推定の可動範囲の下に足す
        AddExMechDetailLogToggle();
        // 干渉チェック（Use Collision Detection）・モータの負荷・HMX の書き出しは Analysis のパネル（CanvasMenuAnalysisScript）

        base.Awake();

        // 枠の組み立てでボタンの色が通常の色にそろうので、選択中の色はその後に付ける
        RenewRenderScaleButtons();
        if (emuSyncText != null)
        {
            // 時間合わせのボタンは「Auto #1 x1.00 direct」のように長くなるので、幅に収まるよう縮める
            emuSyncText.enableAutoSizing = true;
            emuSyncText.fontSizeMin = 9f;
            emuSyncText.fontSizeMax = KmxUiStyle.BodyFontSize;
        }

        fpsText = GetComponentsInChildren<TextMeshProUGUI>().Where(d => d.name == "FpsText").ToList()[0];
        timeText = GetComponentsInChildren<TextMeshProUGUI>().Where(d => d.name == "TimeText").ToList()[0];
        useLiensToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "UseLinesToggle");
        usePhysicsToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "UsePhysicsToggle");
        useHistoryToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "UseHistoryToggle");
        useEstimatedStrokeToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "UseEstimatedStrokeToggle");
        exMechDetailLogToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "ExMechDetailLogToggle");

        // 保存してある値でチェックを始める（Prefab の初期値ではなく前回の値。値そのものは起動時に AppSettings が反映済み）
        useLiensToggle.SetIsOnWithoutNotify(AppSettings.UseLines);
        usePhysicsToggle.SetIsOnWithoutNotify(AppSettings.UsePhysics);
        if (useHistoryToggle != null)
        {
            useHistoryToggle.SetIsOnWithoutNotify(AppSettings.UseHistory);
        }
        if (useEstimatedStrokeToggle != null)
        {
            useEstimatedStrokeToggle.SetIsOnWithoutNotify(AppSettings.UseEstimatedStroke);
        }
        if (exMechDetailLogToggle != null)
        {
            exMechDetailLogToggle.SetIsOnWithoutNotify(AppSettings.ExMechDetailLog);
        }
    }

    /// <summary>
    /// 履歴のチェックを足す（Prefab は変えず、衝突のチェックを複製して、その場所に置き換える。
    /// 衝突のチェック＝干渉チェックは Analysis のパネルに移したので、ここでは消す）
    /// </summary>
    private void AddHistoryToggle()
    {
        var src = GetComponentsInChildren<Toggle>(true).FirstOrDefault(d => d.name == "UseColliderToggle");
        if (src == null)
        {
            return;
        }
        var srcRt = (RectTransform)src.transform;
        var clone = Instantiate(src.gameObject, srcRt.parent);
        clone.name = "UseHistoryToggle";
        var rt = (RectTransform)clone.transform;
        rt.anchoredPosition = srcRt.anchoredPosition;
        // 消す方は名前も変え、後で名前から探す処理に引っかからないようにする（Destroy はフレームの終わり）
        src.name = "RemovedColliderToggle";
        src.gameObject.SetActive(false);
        Destroy(src.gameObject);
        clone.GetComponent<Toggle>().onValueChanged.RemoveAllListeners();
        const string label = "Use History (Prev / Next)";
        var legacy = clone.GetComponentInChildren<UnityEngine.UI.Text>(true);
        if (legacy != null)
        {
            legacy.text = label;
        }
        else
        {
            var tmp = clone.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null)
            {
                tmp.text = label;
            }
        }
        // 置き換えなので、中身の入れ物とパネルの高さは変わらない
    }

    /// <summary>
    /// 描画解像度（Render Scale）の行を足す（Prefab は変えず、最後の行の下に「ラベル＋選択肢のボタン」を1行足す）
    /// </summary>
    private void AddRenderScaleRow()
    {
        var last = GetComponentsInChildren<Toggle>(true).FirstOrDefault(d => d.name == "UseHistoryToggle")
            ?? GetComponentsInChildren<Toggle>(true).FirstOrDefault(d => d.name == "UseColliderToggle");
        if (last == null)
        {
            return;
        }
        var lastRt = (RectTransform)last.transform;
        var contents = lastRt.parent as RectTransform;
        var rowHeight = lastRt.sizeDelta.y;
        var y = lastRt.anchoredPosition.y - rowHeight;
        KmxUiStyle.AddText(contents, "RenderScaleLabel", new Vector2(KmxUiStyle.PanelPadding, y), new Vector2(105f, rowHeight), "Render Scale", TextAlignmentOptions.MidlineLeft);
        const float buttonWidth = 48f;
        const float gap = 4f;
        for (int i = 0; i < RenderScales.Length; i++)
        {
            var scale = RenderScales[i];
            var btn = KmxUiStyle.AddButton(contents, "BtnRenderScale" + i, new Vector2(115f + (buttonWidth + gap) * i, y - 3f), new Vector2(buttonWidth, rowHeight - 6f),
                $"{scale * 100f:0}%", () =>
                {
                    AppSettings.RenderScale = scale;
                    RenewRenderScaleButtons();
                });
            renderScaleButtons.Add(btn);
        }
        // 1行分、中身の入れ物とパネルを伸ばす
        if (contents != null)
        {
            contents.sizeDelta += new Vector2(0f, rowHeight);
        }
        ((RectTransform)transform).sizeDelta += new Vector2(0f, rowHeight);
    }

    /// <summary>
    /// MICKS エミュレータとの時間合わせの行を足す（描画解像度の行の下。ラベル＋押すたびに切り替わるボタン）
    /// </summary>
    private void AddEmuSyncRow()
    {
        if (renderScaleButtons.Count == 0)
        {
            return;
        }
        var lastRt = (RectTransform)renderScaleButtons[0].transform;
        var contents = lastRt.parent as RectTransform;
        var rowHeight = lastRt.sizeDelta.y + 6f;
        var y = lastRt.anchoredPosition.y + 3f - rowHeight;
        KmxUiStyle.AddText(contents, "EmuSyncLabel", new Vector2(KmxUiStyle.PanelPadding, y), new Vector2(105f, rowHeight), "Emu Sync", TextAlignmentOptions.MidlineLeft);
        // 幅は描画解像度のボタン 3 つ分
        var width = 48f * RenderScales.Length + 4f * (RenderScales.Length - 1);
        emuSyncButton = KmxUiStyle.AddButton(contents, "BtnEmuSync", new Vector2(115f, y - 3f), new Vector2(width, rowHeight - 6f),
            EmuSyncLabel(), () =>
            {
                // 設定の画面で選ぶ番号（Auto＝接続先の決まりに任せる）
                AppSettings.EmuSyncInstance = (AppSettings.EmuSyncInstance + 1) % 5;
                RenewEmuSyncButton();
            });
        emuSyncText = emuSyncButton.GetComponentInChildren<TMP_Text>(true);
        if (contents != null)
        {
            contents.sizeDelta += new Vector2(0f, rowHeight);
        }
        ((RectTransform)transform).sizeDelta += new Vector2(0f, rowHeight);
    }

    /// <summary>
    /// 共有の時計の番号の行を足す（時間合わせの行の下。ラベル＋押すたびに切り替わるボタン）
    /// </summary>
    private void AddEmuClockRow()
    {
        if (emuSyncButton == null)
        {
            return;
        }
        var lastRt = (RectTransform)emuSyncButton.transform;
        var contents = lastRt.parent as RectTransform;
        var rowHeight = lastRt.sizeDelta.y + 6f;
        var y = lastRt.anchoredPosition.y + 3f - rowHeight;
        KmxUiStyle.AddText(contents, "EmuClockLabel", new Vector2(KmxUiStyle.PanelPadding, y), new Vector2(105f, rowHeight), "Emu Clock", TextAlignmentOptions.MidlineLeft);
        emuClockButton = KmxUiStyle.AddButton(contents, "BtnEmuClock", new Vector2(115f, y - 3f), new Vector2(lastRt.sizeDelta.x, rowHeight - 6f),
            EmuClockLabel(), () =>
            {
                // MICKS を何台もまとめた時計に入る時に選ぶ（Auto＝インスタンス番号と同じ番号の時計）
                AppSettings.EmuClockId = (AppSettings.EmuClockId + 1) % 5;
                RenewEmuClockButton();
            });
        emuClockText = emuClockButton.GetComponentInChildren<TMP_Text>(true);
        if (contents != null)
        {
            contents.sizeDelta += new Vector2(0f, rowHeight);
        }
        ((RectTransform)transform).sizeDelta += new Vector2(0f, rowHeight);
    }

    /// <summary>
    /// 推定の可動範囲のチェックを足す（履歴のチェックを複製して、時計の番号の行の下に置く）。
    /// ON の時、KMXTool で可動範囲を入れていないユニットは CAD から推定した範囲を使う
    /// </summary>
    private void AddEstimatedStrokeToggle()
    {
        var src = GetComponentsInChildren<Toggle>(true).FirstOrDefault(d => d.name == "UseHistoryToggle");
        if ((src == null) || (emuClockButton == null))
        {
            return;
        }
        var srcRt = (RectTransform)src.transform;
        var clone = Instantiate(src.gameObject, srcRt.parent);
        clone.name = "UseEstimatedStrokeToggle";
        var rowHeight = srcRt.sizeDelta.y;
        var below = (RectTransform)emuClockButton.transform;
        var rt = (RectTransform)clone.transform;
        rt.anchoredPosition = new Vector2(srcRt.anchoredPosition.x, below.anchoredPosition.y + 3f - (below.sizeDelta.y + 6f));
        clone.GetComponent<Toggle>().onValueChanged.RemoveAllListeners();
        const string label = "Use Estimated Stroke (CAD)";
        var legacy = clone.GetComponentInChildren<UnityEngine.UI.Text>(true);
        if (legacy != null)
        {
            legacy.text = label;
        }
        else
        {
            var tmp = clone.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null)
            {
                tmp.text = label;
            }
        }
        var contents = srcRt.parent as RectTransform;
        if (contents != null)
        {
            contents.sizeDelta += new Vector2(0f, rowHeight);
        }
        ((RectTransform)transform).sizeDelta += new Vector2(0f, rowHeight);
    }

    /// <summary>
    /// 拡張機構の詳しいログのチェックを足す（推定の可動範囲のチェックを複製して、その下に置く）。
    /// ON の時、読み込みでうまく行った拡張機構にも細かい行（設定の読み込み・候補ごとの試し・初期化の値）を付ける。効くのは次の読み込み（F5）から
    /// </summary>
    private void AddExMechDetailLogToggle()
    {
        var src = GetComponentsInChildren<Toggle>(true).FirstOrDefault(d => d.name == "UseEstimatedStrokeToggle");
        if (src == null)
        {
            return;
        }
        var srcRt = (RectTransform)src.transform;
        var clone = Instantiate(src.gameObject, srcRt.parent);
        clone.name = "ExMechDetailLogToggle";
        var rowHeight = srcRt.sizeDelta.y;
        var rt = (RectTransform)clone.transform;
        rt.anchoredPosition = new Vector2(srcRt.anchoredPosition.x, srcRt.anchoredPosition.y - rowHeight);
        clone.GetComponent<Toggle>().onValueChanged.RemoveAllListeners();
        const string label = "Detailed ExMech Log";
        var legacy = clone.GetComponentInChildren<UnityEngine.UI.Text>(true);
        if (legacy != null)
        {
            legacy.text = label;
        }
        else
        {
            var tmp = clone.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null)
            {
                tmp.text = label;
            }
        }
        var contents = srcRt.parent as RectTransform;
        if (contents != null)
        {
            contents.sizeDelta += new Vector2(0f, rowHeight);
        }
        ((RectTransform)transform).sizeDelta += new Vector2(0f, rowHeight);
    }

    /// <summary>
    /// 時計の番号のボタンの文字（Auto は今の番号を括弧で。例「Auto (#1)」「#2」）
    /// </summary>
    private static string EmuClockLabel()
    {
        var id = EmuTimeLink.ClockId;
        if (AppSettings.EmuClockId == 0)
        {
            return id == 0 ? "Auto" : $"Auto (#{id})";
        }
        return $"#{id}";
    }

    private void RenewEmuClockButton()
    {
        if (emuClockText != null)
        {
            emuClockText.text = EmuClockLabel();
        }
    }

    /// <summary>
    /// 時間合わせのボタンの文字（Auto・#n waiting・#n x1.00。接続先から決まった時は先頭に Auto）
    /// </summary>
    private static string EmuSyncLabel()
    {
        if (EmuTimeLink.Instance == 0)
        {
            return "Auto";
        }
        return (EmuTimeLink.IsAuto ? "Auto " : "") + EmuTimeLink.Status;
    }

    /// <summary>
    /// 時間合わせのボタンの文字と色を今の状態にする
    /// </summary>
    private void RenewEmuSyncButton()
    {
        if (emuSyncButton == null)
        {
            return;
        }
        if (emuSyncText != null)
        {
            emuSyncText.text = EmuSyncLabel();
        }
        if (emuSyncButton.targetGraphic is UnityEngine.UI.Image img)
        {
            img.color = EmuTimeLink.IsSynced ? KmxUiStyle.ButtonActive : KmxUiStyle.Button;
        }
    }

    /// <summary>
    /// 選択中の描画解像度のボタンだけ強調色にする
    /// </summary>
    private void RenewRenderScaleButtons()
    {
        var now = AppSettings.RenderScale;
        for (int i = 0; i < renderScaleButtons.Count; i++)
        {
            // Image は using static MediaTypeNames の Image と重なるので名前空間を付ける
            var img = renderScaleButtons[i].targetGraphic as UnityEngine.UI.Image;
            if (img != null)
            {
                img.color = Mathf.Approximately(RenderScales[i], now) ? KmxUiStyle.ButtonActive : KmxUiStyle.Button;
            }
        }
    }

    /// <summary>
    /// 初期化処理
    /// </summary>
    private void Initialize()
    {
    }

    /// <summary>
    /// 有効時
    /// </summary>
    protected override void OnEnable()
    {
        base.OnEnable();
        useLiensToggle.onValueChanged.AddListener(useLiensToggle_onValueChanged);
        usePhysicsToggle.onValueChanged.AddListener(usePhysicsToggle_onValueChanged);
        useHistoryToggle?.onValueChanged.AddListener(useHistoryToggle_onValueChanged);
        useEstimatedStrokeToggle?.onValueChanged.AddListener(v => AppSettings.UseEstimatedStroke = v);
        exMechDetailLogToggle?.onValueChanged.AddListener(v => AppSettings.ExMechDetailLog = v);
    }

    /// <summary>
    /// 無効時
    /// </summary>
    protected override void OnDisable()
    {
        base.OnDisable();
        useLiensToggle.onValueChanged.RemoveAllListeners();
        usePhysicsToggle.onValueChanged.RemoveAllListeners();
        useHistoryToggle?.onValueChanged.RemoveAllListeners();
        useEstimatedStrokeToggle?.onValueChanged.RemoveAllListeners();
        exMechDetailLogToggle?.onValueChanged.RemoveAllListeners();
    }
    #endregion 初期化処理

    #region イベント
    /// <summary>
    /// 更新処理
    /// </summary>
    protected override void Update()
    {
        base.Update();
        // 実時間で測る。Time.deltaTime は Maximum Allowed Timestep(0.06秒)で頭打ちになり、
        // 1フレームが60msを超えると常に「17fps(60msec)」と表示されて実際の遅さが分からないため。
        // （履歴の表示中は timeScale=0 で Time.deltaTime が0になり、表示が無限大になるのも防ぐ）
        float dt = Time.unscaledDeltaTime;
        fpss.Add(1f / dt);
        times.Add(dt * 1000f);
        if (fpss.Count > 100)
        {
            fpss.RemoveAt(0);
            times.RemoveAt(0);
        }
        // 表示更新は間引き（毎フレームのTMP再生成＋LINQ Average を避ける。平均は手動合計）
        fpsRefreshTimer += dt;
        if (fpsRefreshTimer >= 0.25f)
        {
            fpsRefreshTimer = 0f;
            fpsText.text = Avg(fpss).ToString("0");
            timeText.text = "(" + Avg(times).ToString("0") + "msec)";
            RenewEmuSyncButton();
            RenewEmuClockButton();
        }
    }

    /// <summary>List の平均（LINQ Average を使わずアロケーション回避）。</summary>
    private static float Avg(List<float> v)
    {
        if (v.Count == 0)
        {
            return 0f;
        }
        float s = 0f;
        for (int i = 0; i < v.Count; i++)
        {
            s += v[i];
        }
        return s / v.Count;
    }

    /// <summary>
    /// 物理使用トグル変更イベント
    /// </summary>
    /// <param name="value"></param>
    public void useLiensToggle_onValueChanged(bool value)
    {
        // 次の起動でも同じ値で始めるよう保存する（以下同じ）
        AppSettings.UseLines = value;
    }

    /// <summary>
    /// 物理使用トグル変更イベント
    /// </summary>
    /// <param name="value"></param>
    public void usePhysicsToggle_onValueChanged(bool value)
    {
        AppSettings.UsePhysics = value;
    }

    /// <summary>
    /// 履歴使用トグル変更イベント（記録の分だけ処理が重くなるので既定は OFF）
    /// </summary>
    /// <param name="value"></param>
    public void useHistoryToggle_onValueChanged(bool value)
    {
        AppSettings.UseHistory = value;
    }
    #endregion イベント

    #region メソッド
    #endregion メソッド
}
