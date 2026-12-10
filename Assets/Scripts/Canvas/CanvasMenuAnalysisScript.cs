using System;
using System.Collections.Generic;
using System.Linq;
using KMX.Interference;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 機械を調べる道具のパネル（Analysis）。
/// - Interference Check：干渉チェック（ON の間、凸包を描き、下に設定・計算・結果の行を出す。値は AppSettings.UseCollision に保存）
/// - Motor Load：モータの負荷の表
/// - HMX Export：HMX 用の書き出し
/// 枠は Application Settings と同じ Prefab（SettingInfo）を使い、中身は Use Collision Detection のチェックだけ残して作り直す
/// </summary>
public class CanvasMenuAnalysisScript : CanvasMenuBaseScript
{
    /// <summary>1 行の高さ（Prefab のチェックの行と同じ）</summary>
    private float rowH = 30f;
    /// <summary>ボタン・入力欄の幅</summary>
    private const float CtrlW = 152f;
    /// <summary>ボタン・入力欄の左の位置（ラベルはその左。「Clearance Margin mm」などが切れない幅）</summary>
    private const float CtrlX = 170f;
    /// <summary>ラベルの幅</summary>
    private const float LabelW = CtrlX - 12f;
    /// <summary>タイトルの帯の高さ（Prefab の中身の入れ物の位置）</summary>
    private float titleH = 30f;

    private RectTransform contents;
    private Toggle checkToggle;

    #region 初期化処理
    protected override void Awake()
    {
        BuildRows();
        base.Awake();

        if (recalcText != null)
        {
            // 「Recalc  Hit 2 / Warn 1」のように長くなるので、幅に収まるよう縮める
            recalcText.enableAutoSizing = true;
            recalcText.fontSizeMin = 9f;
            recalcText.fontSizeMax = KmxUiStyle.BodyFontSize;
        }
        if (checkToggle != null)
        {
            checkToggle.SetIsOnWithoutNotify(AppSettings.UseCollision);
        }
        SetInterferenceGroupVisible(AppSettings.UseCollision);
        RenewRecalcButton();
        RenewMotorLoadButton();
    }

    /// <summary>
    /// 中身を作る（枠の組み立て＝base.Awake より前に作り、色・フォント・余白を他のパネルとそろえる）
    /// </summary>
    private void BuildRows()
    {
        var src = GetComponentsInChildren<Toggle>(true).FirstOrDefault(d => d.name == "UseColliderToggle");
        if (src == null)
        {
            return;
        }
        checkToggle = src;
        var srcRt = (RectTransform)src.transform;
        contents = srcRt.parent as RectTransform;
        if (contents == null)
        {
            return;
        }
        rowH = srcRt.sizeDelta.y;
        titleH = -contents.anchoredPosition.y;

        // タイトル
        var expand = GetComponentsInChildren<Button>(true).FirstOrDefault(d => d.name.Contains("Expand"));
        var title = (expand != null) ? expand.GetComponentInChildren<TextMeshProUGUI>(true) : null;
        if (title != null)
        {
            title.text = "Analysis";
        }

        // 設定のパネルの行（フレームレート・線・物理）は使わない。干渉チェックのチェックだけ残して一番上に置く
        foreach (Transform c in contents.Cast<Transform>().ToList())
        {
            if (c != srcRt)
            {
                c.gameObject.SetActive(false);
                Destroy(c.gameObject);
            }
        }
        srcRt.anchoredPosition = Vector2.zero;
        SetToggleLabel(src, "Interference Check");

        AddInterferenceRows(rowH);
        AddToolRows();
        LayoutRows(true);
    }

    private static void SetToggleLabel(Toggle toggle, string label)
    {
        var legacy = toggle.GetComponentInChildren<UnityEngine.UI.Text>(true);
        if (legacy != null)
        {
            legacy.text = label;
            return;
        }
        var tmp = toggle.GetComponentInChildren<TMP_Text>(true);
        if (tmp != null)
        {
            tmp.text = label;
        }
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        checkToggle?.onValueChanged.AddListener(checkToggle_onValueChanged);
        // 他の窓（表の × など）で変わった状態に合わせる
        if (checkToggle != null)
        {
            checkToggle.SetIsOnWithoutNotify(AppSettings.UseCollision);
            SetInterferenceGroupVisible(AppSettings.UseCollision);
        }
        RenewRecalcButton();
        RenewMotorLoadButton();
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        checkToggle?.onValueChanged.RemoveAllListeners();
    }
    #endregion

    #region 並べ方
    /// <summary>干渉チェックの行（チェックが ON の時だけ出す）</summary>
    private RectTransform interferenceGroup;
    private float interferenceGroupHeight;
    private bool interferenceGroupShown = true;
    /// <summary>干渉チェックの下の道具の行（Motor Load・HMX Export）</summary>
    private RectTransform toolGroup;
    private float toolGroupHeight;

    private RectTransform NewGroup(string name)
    {
        var rt = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rt.SetParent(contents, false);
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        return rt;
    }

    /// <summary>
    /// 行を上から並べ、中身の入れ物とパネルの高さを合わせる
    /// （firstTime：枠の組み立て前。パネルの大きさを直接決める。後は SetPanelSize で余白込みにする）
    /// </summary>
    private void LayoutRows(bool firstTime)
    {
        var y = -rowH;
        if (interferenceGroup != null)
        {
            interferenceGroup.anchoredPosition = new Vector2(0f, y);
            interferenceGroup.gameObject.SetActive(interferenceGroupShown);
            if (interferenceGroupShown)
            {
                y -= interferenceGroupHeight;
            }
        }
        if (toolGroup != null)
        {
            toolGroup.anchoredPosition = new Vector2(0f, y);
            y -= toolGroupHeight;
        }
        // 幅はラベル・ボタンが収まる分まで広げる（Prefab の幅が足りない時）
        var w = Mathf.Max(contents.sizeDelta.x, CtrlX + CtrlW + KmxUiStyle.PanelPadding);
        contents.sizeDelta = new Vector2(w, -y);
        if (firstTime)
        {
            var panelW = Mathf.Max(((RectTransform)transform).sizeDelta.x, CtrlX + CtrlW + 2f * KmxUiStyle.PanelPadding);
            ((RectTransform)transform).sizeDelta = new Vector2(panelW, titleH - y);
        }
        else
        {
            SetPanelSize(new Vector2(PanelSize.x, titleH - y));
        }
    }

    private void SetInterferenceGroupVisible(bool show)
    {
        if ((interferenceGroup == null) || (show == interferenceGroupShown))
        {
            return;
        }
        interferenceGroupShown = show;
        LayoutRows(false);
    }
    #endregion

    #region 干渉チェック
    /// <summary>画面で変える干渉チェックの設定（保存してある値から始める。計算に使うのは Calculate・F5 の時）</summary>
    private InterferenceSetting interferenceEdit;
    private TMP_InputField marginInput;
    private TMP_InputField minPartInput;
    private TMP_InputField maxPiecesInput;
    private TMP_InputField minPieceInput;
    private Button gizmoButton;
    private Button hullStyleButton;
    private Button recalcButton;
    private TMP_Text recalcText;
    /// <summary>Calculate を押せない理由（ユニット・部品を読み込んでいる間。押せる時は空）</summary>
    private string recalcWaitReason = "";
    private const string RecalcTip = "1 周分の動きで、部品どうしの干渉とすき間を計算します。\n前と変わっていない所は前の結果を使います。";
    private Button reportButton;
    private Button cacheButton;
    private int summaryVersion = -1;
    private int summaryHit;
    private int summaryWarn;

    private static readonly string[] GizmoLabels = { "Off", "Hit / Warn", "Near pairs", "All" };
    private static readonly string[] HullStyleLabels = { "Line", "Fill", "Fill + Line" };
    private static readonly string[] HullSizeLabels = { "Exact", "+Margin/2" };
    private Button hullSizeButton;

    /// <summary>
    /// 干渉チェックの行を、チェックのすぐ下に字下げしてまとめて作る
    /// （計算・結果の表・余裕代・小さい部品・凹んだ部品の分け方・凸包の表示）
    /// </summary>
    private void AddInterferenceRows(float rowHeight)
    {
        interferenceGroup = NewGroup("InterferenceGroup");
        interferenceEdit = InterferenceSetting.Load();
        var s = interferenceEdit;
        var row = 0;
        const float indent = 14f;
        float RowY() => -rowHeight * row;
        // 説明（マウスを乗せると出る。ラベルと入力欄・ボタンの両方に付ける）
        string tip = null;
        void Label(string name, string label)
        {
            var t = KmxUiStyle.AddText(interferenceGroup, name + "Label", new Vector2(KmxUiStyle.PanelPadding + indent, RowY()), new Vector2(LabelW - indent, rowHeight), label, TextAlignmentOptions.MidlineLeft);
            if (tip != null)
            {
                var text = tip;
                t.raycastTarget = true;
                KmxTooltip.Attach(t.gameObject, () => text);
            }
        }
        TMP_InputField Input(string name, string label, string text, bool integer, UnityEngine.Events.UnityAction<string> onEnd)
        {
            Label(name, label);
            var input = KmxUiStyle.AddInputField(interferenceGroup, "Input" + name, new Vector2(CtrlX, RowY() - 3f), new Vector2(CtrlW, rowHeight - 6f), text);
            input.contentType = integer ? TMP_InputField.ContentType.IntegerNumber : TMP_InputField.ContentType.DecimalNumber;
            input.onEndEdit.AddListener(onEnd);
            if (tip != null)
            {
                var t = tip;
                KmxTooltip.Attach(input.gameObject, () => t);
            }
            tip = null;
            row++;
            return input;
        }
        Button Btn(string name, string label, string text, UnityEngine.Events.UnityAction onClick)
        {
            Label(name, label);
            var btn = KmxUiStyle.AddButton(interferenceGroup, "Btn" + name, new Vector2(CtrlX, RowY() - 3f), new Vector2(CtrlW, rowHeight - 6f), text, onClick);
            if (tip != null)
            {
                var t = tip;
                KmxTooltip.Attach(btn.gameObject, () => t);
            }
            tip = null;
            row++;
            return btn;
        }

        // 計算は押した時だけ（チェックを入れても計算しない。結果は F5 まで残り、ON/OFF で表示だけ切り替える）
        tip = RecalcTip;
        recalcButton = Btn("Interference", "Result", "Calculate", () =>
        {
            InterferenceMonitor.Instance?.Recalculate();
            RenewRecalcButton();
        });
        // 揃っていない間は、待っている理由も出す（RenewRecalcButton が 0.25 秒おきに入れ直す）
        KmxTooltip.Attach(recalcButton.gameObject, () => string.IsNullOrEmpty(recalcWaitReason) ? RecalcTip : $"{RecalcTip}\n\nユニットと部品が揃うまで押せません（{recalcWaitReason}）。");
        recalcText = recalcButton.GetComponentInChildren<TMP_Text>(true);
        tip = "結果の表（1 周の干渉・動作範囲で当たる可能性）を出します。";
        reportButton = Btn("InterferenceReport", "Report", "Show", () =>
        {
            InterferencePanel.Visible = !InterferencePanel.Visible;
            RenewRecalcButton();
        });
        // 前の計算の結果（変わっていない所は使い回す）。おかしい時に捨てて初めから計算する
        tip = "残してある前の計算の結果を捨てます。\n次の Calculate は初めから計算します（結果がおかしい時に）。";
        cacheButton = Btn("InterferenceCache", "Cache", "Clear", () =>
        {
            InterferenceMonitor.Instance?.ClearCache();
            RenewRecalcButton();
        });
        tip = "警告にするすき間 [mm]。\n部品どうしのすき間がこれより小さいと警告（オレンジ）、0 未満（重なり）は干渉（赤）。";
        marginInput = Input("ClearanceMargin", "Clearance Margin mm", Num(s.marginMm), false, v => SetInterferenceValue(v, x => s.marginMm = x, () => s.marginMm, marginInput));
        tip = "調べない小さい部品 [mm]。\n一番長い辺がこれより短い部品（ねじ・ワッシャなど）は調べません。\n大きくすると速くなりますが、小さい部品の干渉は見落とします。";
        minPartInput = Input("MinPart", "Skip Parts Under mm", Num(s.minPartMm), false, v => SetInterferenceValue(v, x => s.minPartMm = x, () => s.minPartMm, minPartInput));
        tip = "凹んだ部品を分ける数の上限。\n部品は凸包（へこみを埋めた形）で近似するので、L 字・コの字などはへこみまで埋まります。\nそういう部品を平面で切って、この数までの凸包に分けます（1 なら分けない）。\n大きくすると形が正確になりますが、計算は遅くなります。";
        maxPiecesInput = Input("MaxPieces", "Max Splits per Part", Num(s.maxPiecesPerPart), true, v => SetInterferenceValue(v, x => s.maxPiecesPerPart = Mathf.RoundToInt(x), () => s.maxPiecesPerPart, maxPiecesInput));
        tip = "分けた形の大きさの下限 [mm]。\n凹んだ部品を分ける時、分けた後の 1 つがこれより小さくなる切り方はしません。\n小さくすると細かいへこみまで分けますが、計算は遅くなります。";
        minPieceInput = Input("MinPiece", "Min Split Size mm", Num(s.minPieceMm), false, v => SetInterferenceValue(v, x => s.minPieceMm = x, () => s.minPieceMm, minPieceInput));
        tip = "凸包を描く物：Off（描かない）・Hit / Warn（干渉・警告の部品）・Near pairs（近づく組の部品）・All（全部）。";
        gizmoButton = Btn("HullView", "Hull View", GizmoLabels[s.gizmoMode], () =>
        {
            // 描く物は計算し直さなくても変わる
            s.gizmoMode = (s.gizmoMode + 1) % GizmoLabels.Length;
            s.Save();
            if (InterferenceMonitor.Instance != null)
            {
                InterferenceMonitor.Instance.Setting.gizmoMode = s.gizmoMode;
            }
            SetButtonText(gizmoButton, GizmoLabels[s.gizmoMode]);
        });
        tip = "凸包の描き方：Line（線）・Fill（半透明の塗り）・Fill + Line（両方）。";
        hullStyleButton = Btn("HullStyle", "Hull Style", HullStyleLabels[s.hullStyle], () =>
        {
            // 線・半透明の塗り・両方（計算し直さなくても変わる）
            s.hullStyle = (s.hullStyle + 1) % HullStyleLabels.Length;
            s.Save();
            if (InterferenceMonitor.Instance != null)
            {
                InterferenceMonitor.Instance.Setting.hullStyle = s.hullStyle;
            }
            SetButtonText(hullStyleButton, HullStyleLabels[s.hullStyle]);
        });
        tip = "凸包を描く大きさ：Exact（形のまま）・+Margin/2（すき間の警告の値の半分だけ太らせる）。\n+Margin/2 では、太らせた形どうしが重なる所が警告の所です（表示だけで計算は変わりません）。";
        hullSizeButton = Btn("HullSize", "Hull Size", HullSizeLabels[s.hullSize], () =>
        {
            // 形のまま・余裕代の半分だけ太らせる（表示だけ。太らせた形どうしが重なる所＝すき間が余裕代未満）
            s.hullSize = (s.hullSize + 1) % HullSizeLabels.Length;
            s.Save();
            if (InterferenceMonitor.Instance != null)
            {
                InterferenceMonitor.Instance.Setting.hullSize = s.hullSize;
            }
            SetButtonText(hullSizeButton, HullSizeLabels[s.hullSize]);
        });

        interferenceGroupHeight = rowHeight * row;
        interferenceGroup.sizeDelta = new Vector2(CtrlX + CtrlW, interferenceGroupHeight);
    }

    private static void SetButtonText(Button button, string text)
    {
        var tmp = button != null ? button.GetComponentInChildren<TMP_Text>(true) : null;
        if (tmp != null)
        {
            tmp.text = text;
        }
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
        input?.SetTextWithoutNotify(Num(get()));
        RenewRecalcButton();
    }

    /// <summary>
    /// 計算のボタンの文字と色を今の状態にする（計算中の進み・結果・設定を変えたか）。結果の表のボタンも合わせる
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
        // ユニットと部品が揃うまでは押せない（読み込みの直後に押すと空の結果になる）
        var waitReason = "";
        var ready = (mon != null) && mon.IsSceneReady(out waitReason);
        if (mon == null)
        {
            text = "-";
        }
        else if (!ready && !mon.IsRunning)
        {
            // 「…」は TMP の静的なフォントに無いかもしれないので使わない
            text = "Waiting...";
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
            SetButtonText(reportButton, InterferencePanel.Visible ? "Hide" : "Show");
            if (reportButton.targetGraphic is Image rimg)
            {
                rimg.color = InterferencePanel.Visible ? KmxUiStyle.ButtonActive : KmxUiStyle.Button;
            }
        }
        if (recalcText != null)
        {
            recalcText.text = text;
        }
        recalcButton.interactable = (mon != null) && GlobalScript.isLoaded && !GlobalScript.isLoading && ready;
        recalcWaitReason = ready ? "" : waitReason;
        if (cacheButton != null)
        {
            cacheButton.interactable = (mon != null) && !mon.IsRunning;
        }
        if (recalcButton.targetGraphic is Image img)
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

    /// <summary>
    /// 干渉チェックの ON/OFF（保存し、凸包の表示と下の行を切り替える。計算はしない）
    /// </summary>
    public void checkToggle_onValueChanged(bool value)
    {
        AppSettings.UseCollision = value;
        SetInterferenceGroupVisible(value);
    }
    #endregion

    #region モータの負荷・HMX の書き出し
    private Button motorLoadButton;
    private TMP_Text motorLoadText;
    private Button hmxExportButton;

    /// <summary>
    /// 干渉チェックの下の行（モータの負荷の表を出す・隠す、HMX 用の書き出し）
    /// </summary>
    private void AddToolRows()
    {
        toolGroup = NewGroup("ToolGroup");
        var row = 0;
        Button Row(string name, string label, string text, UnityEngine.Events.UnityAction onClick)
        {
            var y = -rowH * row;
            KmxUiStyle.AddText(toolGroup, name + "Label", new Vector2(KmxUiStyle.PanelPadding, y), new Vector2(LabelW, rowH), label, TextAlignmentOptions.MidlineLeft);
            var btn = KmxUiStyle.AddButton(toolGroup, "Btn" + name, new Vector2(CtrlX, y - 3f), new Vector2(CtrlW, rowH - 6f), text, onClick);
            row++;
            return btn;
        }
        // モータの負荷の表（サーボの回転数・トルク・推定負荷率）
        motorLoadButton = Row("MotorLoad", "Motor Load", MotorLoadLabel(), () =>
        {
            MotorLoadMonitor.TableVisible = !MotorLoadMonitor.TableVisible;
            RenewMotorLoadButton();
        });
        motorLoadText = motorLoadButton.GetComponentInChildren<TMP_Text>(true);
        // HMX 用の書き出し（ロボットの組み立ての値を Datas/RobotAssembly.json に、拡張機構の動きの表を Datas/ExMechTable.json に）
        hmxExportButton = Row("HmxExport", "HMX Export", "Export", () =>
        {
            RobotAssemblyExport.Export();
            ExMechTableExport.Export();
            // 書き出したことが分かるよう、時刻を出す（中身は Player.log と Datas の 2 つのファイル）
            SetButtonText(hmxExportButton, $"Exported {DateTime.Now:HH:mm:ss}");
        });
        toolGroupHeight = rowH * row;
        toolGroup.sizeDelta = new Vector2(CtrlX + CtrlW, toolGroupHeight);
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
        if (motorLoadButton.targetGraphic is Image img)
        {
            img.color = MotorLoadMonitor.TableVisible ? KmxUiStyle.ButtonActive : KmxUiStyle.Button;
        }
    }
    #endregion

    #region イベント
    private float refreshTimer;

    protected override void Update()
    {
        base.Update();
        refreshTimer += Time.unscaledDeltaTime;
        if (refreshTimer >= 0.25f)
        {
            refreshTimer = 0f;
            RenewMotorLoadButton();
            RenewRecalcButton();
        }
    }
    #endregion
}
