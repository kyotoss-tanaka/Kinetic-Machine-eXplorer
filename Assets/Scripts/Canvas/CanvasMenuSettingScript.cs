using NUnit.Framework;
using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using KMX.Interference;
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
    private Toggle useColliderToggle;
    private Toggle useHistoryToggle;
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
        // HMX 用の書き出し（RobotAssembly.json・ExMechTable.json）と、モータの負荷の表の行を足す
        AddHmxExportRow();
        AddMotorLoadRow();
        // 干渉チェック（Use Collision Detection）の設定と、計算し直すボタンの行を足す
        AddInterferenceRows();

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
        if (recalcText != null)
        {
            // 「Recalc  Hit 2 / Warn 1」のように長くなるので、幅に収まるよう縮める
            recalcText.enableAutoSizing = true;
            recalcText.fontSizeMin = 9f;
            recalcText.fontSizeMax = KmxUiStyle.BodyFontSize;
        }
        RenewRecalcButton();
        // 干渉チェックの行は Use Collision Detection が ON の時だけ出す
        SetInterferenceGroupVisible(AppSettings.UseCollision);

        fpsText = GetComponentsInChildren<TextMeshProUGUI>().Where(d => d.name == "FpsText").ToList()[0];
        timeText = GetComponentsInChildren<TextMeshProUGUI>().Where(d => d.name == "TimeText").ToList()[0];
        useLiensToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "UseLinesToggle");
        usePhysicsToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "UsePhysicsToggle");
        useColliderToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "UseColliderToggle");
        useHistoryToggle = GetComponentsInChildren<Toggle>().ToList().Find(d => d.name == "UseHistoryToggle");

        // 保存してある値でチェックを始める（Prefab の初期値ではなく前回の値。値そのものは起動時に AppSettings が反映済み）
        useLiensToggle.SetIsOnWithoutNotify(AppSettings.UseLines);
        usePhysicsToggle.SetIsOnWithoutNotify(AppSettings.UsePhysics);
        useColliderToggle.SetIsOnWithoutNotify(AppSettings.UseCollision);
        if (useHistoryToggle != null)
        {
            useHistoryToggle.SetIsOnWithoutNotify(AppSettings.UseHistory);
        }
    }

    /// <summary>
    /// 履歴のチェックを足す（Prefab は変えず、衝突のチェックを複製して下に1行足す）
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
        rt.anchoredPosition = srcRt.anchoredPosition - new Vector2(0f, srcRt.sizeDelta.y);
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
        // 1行分、中身の入れ物とパネルを伸ばす
        var contents = srcRt.parent as RectTransform;
        if (contents != null)
        {
            contents.sizeDelta += new Vector2(0f, srcRt.sizeDelta.y);
        }
        ((RectTransform)transform).sizeDelta += new Vector2(0f, srcRt.sizeDelta.y);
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
    /// HMX 用の書き出しのボタン
    /// </summary>
    private Button hmxExportButton;

    /// <summary>
    /// モータの負荷の表を出す・隠すボタン
    /// </summary>
    private Button motorLoadButton;
    private TMP_Text motorLoadText;

    /// <summary>
    /// 行を 1 つ足す（直前のボタンの下。ラベル＋ボタン）
    /// </summary>
    private Button AddButtonRow(Button above, string name, string label, string text, UnityEngine.Events.UnityAction onClick)
    {
        return (above == null) ? null : AddButtonRow((RectTransform)above.transform, name, label, text, onClick);
    }

    private Button AddButtonRow(RectTransform above, string name, string label, string text, UnityEngine.Events.UnityAction onClick)
    {
        var y = NextRow(above, name, label, out var contents, out var rowHeight);
        if (contents == null)
        {
            return null;
        }
        return KmxUiStyle.AddButton(contents, "Btn" + name, new Vector2(115f, y - 3f), new Vector2(above.sizeDelta.x, rowHeight - 6f), text, onClick);
    }

    /// <summary>
    /// 直前の行の下に 1 行分の場所を取ってラベルを置き、中身の入れ物とパネルを伸ばす（戻り値は行の上端の y）
    /// </summary>
    private float NextRow(RectTransform above, string name, string label, out RectTransform contents, out float rowHeight)
    {
        contents = above?.parent as RectTransform;
        rowHeight = (above != null) ? above.sizeDelta.y + 6f : 0f;
        if (contents == null)
        {
            return 0f;
        }
        var y = above.anchoredPosition.y + 3f - rowHeight;
        KmxUiStyle.AddText(contents, name + "Label", new Vector2(KmxUiStyle.PanelPadding, y), new Vector2(105f, rowHeight), label, TextAlignmentOptions.MidlineLeft);
        contents.sizeDelta += new Vector2(0f, rowHeight);
        ((RectTransform)transform).sizeDelta += new Vector2(0f, rowHeight);
        return y;
    }

    #region 干渉チェック（Use Collision Detection）
    /// <summary>画面で変える干渉チェックの設定（保存してある値から始める。計算に使うのは Recalc・F5 の時）</summary>
    private InterferenceSetting interferenceEdit;
    private TMP_InputField marginInput;
    private TMP_InputField minPartInput;
    private TMP_InputField maxPiecesInput;
    private TMP_InputField minPieceInput;
    private Button gizmoButton;
    private Button recalcButton;
    private TMP_Text recalcText;
    private Button reportButton;
    private int summaryVersion = -1;
    private int summaryHit;
    private int summaryWarn;

    /// <summary>Use Collision Detection の下にまとめた干渉チェックの行（ON の時だけ出す）</summary>
    private RectTransform interferenceGroup;
    private float interferenceGroupHeight;
    private bool interferenceGroupShown;
    /// <summary>まとめの下にある行（まとめを出す・隠す時に上下へずらす）</summary>
    private readonly List<RectTransform> belowInterferenceGroup = new();

    private static readonly string[] GizmoLabels = { "Off", "Hit / Warn", "Near pairs", "All" };

    /// <summary>
    /// 干渉チェックの行を、Use Collision Detection のすぐ下に、字下げしてまとめて足す
    /// （余裕代・小さい部品・凹んだ部品の分け方・凸包の表示・計算し直すボタン）。下にある行はその分ずらす
    /// </summary>
    private void AddInterferenceRows()
    {
        var col = GetComponentsInChildren<Toggle>(true).FirstOrDefault(d => d.name == "UseColliderToggle");
        var refBtn = motorLoadButton ?? hmxExportButton ?? emuClockButton;
        if ((col == null) || (refBtn == null))
        {
            return;
        }
        var colRt = (RectTransform)col.transform;
        var contents = colRt.parent as RectTransform;
        if (contents == null)
        {
            return;
        }
        var refRt = (RectTransform)refBtn.transform;
        var rowH = refRt.sizeDelta.y + 6f;
        var ctrlW = refRt.sizeDelta.x;
        // まとめより下にある行（この時点で足し終えている行を含む）
        foreach (Transform c in contents)
        {
            if ((c != colRt) && (c is RectTransform rt) && (rt.localPosition.y < colRt.localPosition.y - 0.5f))
            {
                belowInterferenceGroup.Add(rt);
            }
        }
        interferenceGroup = new GameObject("InterferenceGroup", typeof(RectTransform)).GetComponent<RectTransform>();
        interferenceGroup.SetParent(contents, false);
        interferenceGroup.anchorMin = new Vector2(0f, 1f);
        interferenceGroup.anchorMax = new Vector2(0f, 1f);
        interferenceGroup.pivot = new Vector2(0f, 1f);
        interferenceGroup.anchoredPosition = new Vector2(0f, colRt.anchoredPosition.y - colRt.sizeDelta.y);

        interferenceEdit = InterferenceSetting.Load();
        var s = interferenceEdit;
        var row = 0;
        // 字下げした行の、ラベルと入れる部品の位置
        const float indent = 14f;
        float RowY() => -rowH * row;
        void Label(string name, string label)
        {
            KmxUiStyle.AddText(interferenceGroup, name + "Label", new Vector2(KmxUiStyle.PanelPadding + indent, RowY()), new Vector2(105f - indent, rowH), label, TextAlignmentOptions.MidlineLeft);
        }
        TMP_InputField Input(string name, string label, string text, bool integer, UnityEngine.Events.UnityAction<string> onEnd)
        {
            Label(name, label);
            var input = KmxUiStyle.AddInputField(interferenceGroup, "Input" + name, new Vector2(115f, RowY() - 3f), new Vector2(ctrlW, rowH - 6f), text);
            input.contentType = integer ? TMP_InputField.ContentType.IntegerNumber : TMP_InputField.ContentType.DecimalNumber;
            input.onEndEdit.AddListener(onEnd);
            row++;
            return input;
        }
        Button Btn(string name, string label, string text, UnityEngine.Events.UnityAction onClick)
        {
            Label(name, label);
            var btn = KmxUiStyle.AddButton(interferenceGroup, "Btn" + name, new Vector2(115f, RowY() - 3f), new Vector2(ctrlW, rowH - 6f), text, onClick);
            row++;
            return btn;
        }

        // 計算は押した時だけ（Use Collision Detection を入れても計算しない。結果は F5 まで残り、ON/OFF で表示だけ切り替える）
        recalcButton = Btn("Interference", "Result", "Calculate", () =>
        {
            InterferenceMonitor.Instance?.Recalculate();
            RenewRecalcButton();
        });
        recalcText = recalcButton.GetComponentInChildren<TMP_Text>(true);
        reportButton = Btn("InterferenceReport", "Report", "Show", () =>
        {
            InterferencePanel.Visible = !InterferencePanel.Visible;
            RenewRecalcButton();
        });
        marginInput = Input("ClearanceMargin", "Margin mm", Num(s.marginMm), false, v => SetInterferenceValue(v, x => s.marginMm = x, () => s.marginMm, marginInput));
        minPartInput = Input("MinPart", "Min Part mm", Num(s.minPartMm), false, v => SetInterferenceValue(v, x => s.minPartMm = x, () => s.minPartMm, minPartInput));
        maxPiecesInput = Input("MaxPieces", "Max Pieces", Num(s.maxPiecesPerPart), true, v => SetInterferenceValue(v, x => s.maxPiecesPerPart = Mathf.RoundToInt(x), () => s.maxPiecesPerPart, maxPiecesInput));
        minPieceInput = Input("MinPiece", "Min Piece mm", Num(s.minPieceMm), false, v => SetInterferenceValue(v, x => s.minPieceMm = x, () => s.minPieceMm, minPieceInput));
        gizmoButton = Btn("HullView", "Hull View", GizmoLabels[s.gizmoMode], () =>
        {
            // 描く物は計算し直さなくても変わる（Use Collision Detection が ON の間、画面に線で描く）
            s.gizmoMode = (s.gizmoMode + 1) % GizmoLabels.Length;
            s.Save();
            if (InterferenceMonitor.Instance != null)
            {
                InterferenceMonitor.Instance.Setting.gizmoMode = s.gizmoMode;
            }
            var text = gizmoButton.GetComponentInChildren<TMP_Text>(true);
            if (text != null)
            {
                text.text = GizmoLabels[s.gizmoMode];
            }
        });

        // 出している状態で作る（枠の組み立てで色・フォントをそろえるため）。隠すのは枠の組み立ての後
        interferenceGroupHeight = rowH * row;
        interferenceGroup.sizeDelta = new Vector2(115f + ctrlW, interferenceGroupHeight);
        foreach (var rt in belowInterferenceGroup)
        {
            rt.anchoredPosition -= new Vector2(0f, interferenceGroupHeight);
        }
        contents.sizeDelta += new Vector2(0f, interferenceGroupHeight);
        ((RectTransform)transform).sizeDelta += new Vector2(0f, interferenceGroupHeight);
        interferenceGroupShown = true;
    }

    /// <summary>
    /// 干渉チェックのまとめを出す・隠す（下の行をずらし、パネルの高さを変える）
    /// </summary>
    private void SetInterferenceGroupVisible(bool show)
    {
        if ((interferenceGroup == null) || (show == interferenceGroupShown))
        {
            return;
        }
        var dh = show ? interferenceGroupHeight : -interferenceGroupHeight;
        foreach (var rt in belowInterferenceGroup)
        {
            if (rt != null)
            {
                rt.anchoredPosition -= new Vector2(0f, dh);
            }
        }
        if (interferenceGroup.parent is RectTransform contents)
        {
            contents.sizeDelta += new Vector2(0f, dh);
        }
        SetPanelSize(PanelSize + new Vector2(0f, dh));
        interferenceGroup.gameObject.SetActive(show);
        interferenceGroupShown = show;
    }

    private static string Num(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// 入力を設定に入れて保存し、範囲に収めた値を欄に戻す（読めない時は元の値に戻す）
    /// </summary>
    private void SetInterferenceValue(string text, Action<float> set, Func<float> get, TMP_InputField input)
    {
        if (float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
        {
            set(v);
            interferenceEdit.Save();
        }
        // Save で範囲に収めた値
        input?.SetTextWithoutNotify(Num(get()));
        RenewRecalcButton();
    }

    /// <summary>
    /// 計算し直すボタンの文字と色を今の状態にする（OFF・計算中の進み・結果・設定を変えたか）
    /// </summary>
    private void RenewRecalcButton()
    {
        if (recalcButton == null)
        {
            return;
        }
        var mon = InterferenceMonitor.Instance;
        string text;
        var active = false;
        if (mon == null)
        {
            text = "-";
        }
        else if (mon.IsRunning)
        {
            text = $"Calculating {mon.Progress * 100f:0}%";
            active = true;
        }
        else if (mon.IsReady && InterferenceChanged(mon.Setting))
        {
            text = "Recalc (changed)";
            active = true;
        }
        else if (mon.IsReady)
        {
            // ユニットの組の数（表と同じ数え方）
            if (summaryVersion != mon.ResultVersion)
            {
                var sum = mon.SummarizeCycle();
                summaryHit = sum.Count(d => d.Kind == Severity.Interference);
                summaryWarn = sum.Count - summaryHit;
                summaryVersion = mon.ResultVersion;
            }
            text = $"Recalc  Hit {summaryHit} / Warn {summaryWarn}";
        }
        else
        {
            text = "Calculate";
        }
        if (reportButton != null)
        {
            var rt = reportButton.GetComponentInChildren<TMP_Text>(true);
            if (rt != null)
            {
                rt.text = InterferencePanel.Visible ? "Hide" : "Show";
            }
            if (reportButton.targetGraphic is UnityEngine.UI.Image rimg)
            {
                rimg.color = InterferencePanel.Visible ? KmxUiStyle.ButtonActive : KmxUiStyle.Button;
            }
        }
        if (recalcText != null)
        {
            recalcText.text = text;
        }
        recalcButton.interactable = (mon != null) && GlobalScript.isLoaded && !GlobalScript.isLoading;
        if (recalcButton.targetGraphic is UnityEngine.UI.Image img)
        {
            img.color = active ? KmxUiStyle.ButtonActive : KmxUiStyle.Button;
        }
    }

    /// <summary>画面の値が、最後に計算した時の値と違うか</summary>
    private bool InterferenceChanged(InterferenceSetting used)
    {
        var s = interferenceEdit;
        return (s != null) && (used != null)
            && (!Mathf.Approximately(s.marginMm, used.marginMm) || !Mathf.Approximately(s.minPartMm, used.minPartMm)
                || (s.maxPiecesPerPart != used.maxPiecesPerPart) || !Mathf.Approximately(s.minPieceMm, used.minPieceMm));
    }
    #endregion

    /// <summary>
    /// HMX 用の書き出しの行を足す（ロボットの組み立ての値を Datas/RobotAssembly.json に、拡張機構の動きの表を Datas/ExMechTable.json に）
    /// </summary>
    private void AddHmxExportRow()
    {
        hmxExportButton = AddButtonRow(emuClockButton, "HmxExport", "HMX Export", "Export", () =>
        {
            RobotAssemblyExport.Export();
            ExMechTableExport.Export();
            // 書き出したことが分かるよう、時刻を出す（中身は Player.log と Datas の 2 つのファイル）
            var text = hmxExportButton?.GetComponentInChildren<TMP_Text>(true);
            if (text != null)
            {
                text.text = $"Exported {DateTime.Now:HH:mm:ss}";
            }
        });
    }

    /// <summary>
    /// モータの負荷の表（サーボの回転数・トルク・推定負荷率）を出す・隠す行を足す
    /// </summary>
    private void AddMotorLoadRow()
    {
        motorLoadButton = AddButtonRow(hmxExportButton ?? emuClockButton, "MotorLoad", "Motor Load", MotorLoadLabel(), () =>
        {
            MotorLoadMonitor.TableVisible = !MotorLoadMonitor.TableVisible;
            RenewMotorLoadButton();
            RenewRecalcButton();
        });
        motorLoadText = motorLoadButton?.GetComponentInChildren<TMP_Text>(true);
    }

    private static string MotorLoadLabel() => MotorLoadMonitor.TableVisible ? "Hide" : "Show";

    /// <summary>
    /// モータの負荷の表のボタンの文字と色を今の状態にする（表の側で閉じた時も合わせる）
    /// </summary>
    private void RenewMotorLoadButton()
    {
        if (motorLoadButton == null)
        {
            return;
        }
        if (motorLoadText != null)
        {
            motorLoadText.text = MotorLoadLabel();
        }
        if (motorLoadButton.targetGraphic is UnityEngine.UI.Image img)
        {
            img.color = MotorLoadMonitor.TableVisible ? KmxUiStyle.ButtonActive : KmxUiStyle.Button;
        }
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
        useColliderToggle.onValueChanged.AddListener(useColliderToggle_onValueChanged);
        useHistoryToggle?.onValueChanged.AddListener(useHistoryToggle_onValueChanged);
    }

    /// <summary>
    /// 無効時
    /// </summary>
    protected override void OnDisable()
    {
        base.OnDisable();
        useLiensToggle.onValueChanged.RemoveAllListeners();
        usePhysicsToggle.onValueChanged.RemoveAllListeners();
        useColliderToggle.onValueChanged.RemoveAllListeners();
        useHistoryToggle?.onValueChanged.RemoveAllListeners();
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
            RenewMotorLoadButton();
            RenewRecalcButton();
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
    /// 衝突使用トグル変更イベント
    /// </summary>
    /// <param name="value"></param>
    public void useColliderToggle_onValueChanged(bool value)
    {
        AppSettings.UseCollision = value;
        SetInterferenceGroupVisible(value);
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
