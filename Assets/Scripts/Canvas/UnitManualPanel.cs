using Parameters;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// ユニットのマニュアル操作の画面（ActUnitInfo でユニットを選ぶと右に出る）。
/// 「マニュアル」を ON にすると上位の指令（タグ）を無視し、ここで入れた値で動かす（Inspector で manual にして値を変えるのと同じ）。
/// 値は数値欄に入れるか、軸の名前を左右にドラッグして変える（Shift で10倍、Ctrl で1/10）。
/// 動かせる軸はユニットが KssBaseScript.GetManualAxes で返す（ロボット・外部入力・段取り替え・動作テーブル）
/// </summary>
public class UnitManualPanel : MonoBehaviour
{
    private const float Width = 360f;
    private const float RowHeight = 28f;
    private const float TitleTextX = 28f;
    /// <summary>位置を覚える時の名前</summary>
    private const string WindowKey = "UnitManualPanel";
    /// <summary>本文（マニュアルのチェック・注記・軸の行）の始まり</summary>
    private const float BodyTop = -KmxUiStyle.MenuTitleHeight - 6f;
    /// <summary>「このユニットだけ表示」の行の下（マニュアルのチェック・注記・軸の行の始まり）</summary>
    private const float ContentTop = BodyTop - 78f;

    /// <summary>
    /// 名前をドラッグした時の変化量の倍率（軸ごとの刻み × この倍率 が 1ピクセルあたりの変化量）
    /// </summary>
    private const float DragGain = 10f;

    private RectTransform panel;
    private RectTransform body;
    private RectTransform collapseIcon;
    private bool collapsed;
    private float expandedHeight = 120f;
    private RectTransform anchorPanel;
    private TMP_Text titleText;
    private Toggle manualToggle;
    /// <summary>原点位置（モデルの姿勢のまま＝動かす量 0）にする。マニュアルの時だけ</summary>
    private Toggle originToggle;
    /// <summary>原点位置にする前の値（外した時に戻す）</summary>
    private List<float> beforeOrigin;
    private Toggle isolateToggle;
    private Toggle sweepToggle;
    private TMP_Text sweepText;
    private TMP_Text noteText;
    private readonly List<Row> rows = new();
    private readonly List<GameObject> rowObjects = new();

    private KssBaseScript script;
    private UnitSetting unit;
    private bool userMoved;

    private class Row
    {
        public KssBaseScript.ManualAxis axis;
        public TMP_InputField input;
        public TMP_Text label;
    }

    /// <summary>
    /// 画面を作る（ActUnitInfo の Awake から1回）
    /// </summary>
    /// <param name="parent">置く先（ActUnitInfo と同じ親）</param>
    /// <param name="anchor">横に並べる ActUnitInfo の画面</param>
    public static UnitManualPanel Create(RectTransform parent, RectTransform anchor)
    {
        var go = new GameObject("UnitManualPanel", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var p = go.AddComponent<UnitManualPanel>();
        p.Build((RectTransform)go.transform, anchor);
        go.SetActive(false);
        return p;
    }

    private void Build(RectTransform root, RectTransform anchor)
    {
        panel = root;
        anchorPanel = anchor;
        // 親の左上を基準に置く（タイトルバーのドラッグ（Ros2PanelDrag）が左上基準で画面内に収めるため）
        panel.anchorMin = new Vector2(0f, 1f);
        panel.anchorMax = new Vector2(0f, 1f);
        panel.pivot = new Vector2(0f, 1f);
        panel.sizeDelta = new Vector2(Width, 120f);
        var bg = panel.gameObject.AddComponent<Image>();
        bg.color = KmxUiStyle.PanelBackground;

        // タイトルバー（ドラッグで移動）
        var title = MakeRect("TitleBar", panel);
        title.anchorMin = new Vector2(0f, 1f);
        title.anchorMax = new Vector2(1f, 1f);
        title.pivot = new Vector2(0f, 1f);
        title.anchoredPosition = Vector2.zero;
        title.sizeDelta = new Vector2(0f, KmxUiStyle.MenuTitleHeight);
        title.gameObject.AddComponent<Image>().color = KmxUiStyle.TitleBar;
        var drag = title.gameObject.AddComponent<Ros2PanelDrag>();
        drag.target = panel;
        drag.onDragEnd = () => KmxWindows.SavePosition(panel, WindowKey);
        drag.onDoubleClick = ToggleCollapsed;
        title.gameObject.AddComponent<MovedFlag>().owner = this;
        // 最小化（▼）・タイトル・閉じる（×）。ほかのパネルと同じ並び
        var collapse = KmxUiStyle.AddButton(title, "CollapseButton", new Vector2(2f, 0f), new Vector2(24f, KmxUiStyle.MenuTitleHeight), KmxUiStyle.CollapseGlyph, ToggleCollapsed);
        collapse.transition = Selectable.Transition.None;
        collapse.targetGraphic.color = new Color(1f, 1f, 1f, 0f);
        var collapseLabel = collapse.GetComponentInChildren<TMP_Text>(true);
        collapseLabel.fontSize = 16;
        collapseIcon = collapseLabel.rectTransform;
        collapseIcon.anchorMin = new Vector2(0.5f, 0.5f);
        collapseIcon.anchorMax = new Vector2(0.5f, 0.5f);
        collapseIcon.pivot = new Vector2(0.5f, 0.5f);
        collapseIcon.anchoredPosition = Vector2.zero;
        titleText = MakeLabel(title, "Title", "マニュアル操作", (int)KmxUiStyle.TitleFontSize, new Vector2(TitleTextX, 0f), Width - TitleTextX - KmxUiStyle.CloseButtonWidth - 8f, KmxUiStyle.MenuTitleHeight);
        titleText.raycastTarget = false;
        var close = KmxUiStyle.AddButton(title, "CloseButton", Vector2.zero, new Vector2(KmxUiStyle.CloseButtonWidth, KmxUiStyle.MenuTitleHeight), KmxUiStyle.CloseGlyph, Hide);
        var closeRt = (RectTransform)close.transform;
        closeRt.anchorMin = new Vector2(1f, 0.5f);
        closeRt.anchorMax = new Vector2(1f, 0.5f);
        closeRt.pivot = new Vector2(1f, 0.5f);
        closeRt.anchoredPosition = new Vector2(-2f, 0f);
        close.transition = Selectable.Transition.None;
        close.targetGraphic.color = new Color(1f, 1f, 1f, 0f);
        close.GetComponentInChildren<TMP_Text>(true).fontSize = 22;

        // 本文（最小化で丸ごと隠す）
        body = MakeRect("Body", panel);
        body.anchorMin = new Vector2(0f, 1f);
        body.anchorMax = new Vector2(0f, 1f);
        body.pivot = new Vector2(0f, 1f);
        body.anchoredPosition = Vector2.zero;
        body.sizeDelta = new Vector2(Width, 0f);
        isolateToggle = MakeToggle(body, "TogIsolate", "このユニットだけ表示", new Vector2(8f, BodyTop), OnIsolateChanged);
        KmxTooltip.Attach(isolateToggle.gameObject, () => "ほかの部品を隠して、このユニットだけを表示します");
        sweepToggle = MakeToggle(body, "TogSweep", "可動範囲を往復", new Vector2(8f, BodyTop - 26f), OnSweepChanged);
        KmxTooltip.Attach(sweepToggle.gameObject, () => "ほかのユニットは止めて、可動範囲（無ければタイムチャートの範囲）を往復します。\n赤＝可動範囲の端、水色＝タイムチャートの端");
        sweepText = MakeLabel(body, "SweepText", "", (int)KmxUiStyle.SmallFontSize, new Vector2(8f, BodyTop - 50f), Width - 16f, 24f);
        sweepText.color = KmxUiStyle.ButtonActive;
        sweepText.textWrappingMode = TextWrappingModes.NoWrap;
        sweepText.overflowMode = TextOverflowModes.Ellipsis;
        sweepText.raycastTarget = false;
        manualToggle = MakeToggle(body, "TogManual", "マニュアル", new Vector2(8f, ContentTop), OnManualChanged);
        KmxTooltip.Attach(manualToggle.gameObject, () => "タグを無視して、ここの値で動かします。入れた時の位置で止まり、外すとタグに戻ります");
        originToggle = MakeToggle(body, "TogOrigin", "原点位置", new Vector2(20f, ContentTop - 26f), OnOriginChanged);
        KmxTooltip.Attach(originToggle.gameObject, () => "モデルの姿勢のまま（動かす量 0）にします。外すと前の値に戻ります");
        noteText = MakeLabel(body, "Note", "", (int)KmxUiStyle.SmallFontSize, new Vector2(8f, ContentTop - 26f), Width - 16f, 36f);
        noteText.color = KmxUiStyle.Placeholder;
        noteText.textWrappingMode = TextWrappingModes.Normal;
        noteText.alignment = TextAlignmentOptions.TopLeft;
        noteText.raycastTarget = false;

        // 窓として登録する（クリックで前面に・Esc で閉じる）
        KmxWindows.Register(panel, WindowKey, Hide);
    }

    /// <summary>最小化・展開を切り替える（▼・タイトルバーのダブルクリック）</summary>
    private void ToggleCollapsed()
    {
        collapsed = !collapsed;
        ApplyCollapsed();
    }

    private void ApplyCollapsed()
    {
        body.gameObject.SetActive(!collapsed);
        KmxUiStyle.SetCollapseIcon(collapseIcon, collapsed);
        panel.sizeDelta = collapsed
            ? new Vector2(Mathf.Ceil(TitleTextX + titleText.preferredWidth + 10f + KmxUiStyle.CloseButtonWidth), KmxUiStyle.MenuTitleHeight)
            : new Vector2(Width, expandedHeight);
    }

    /// <summary>
    /// ユニットを表示する（マニュアルに対応していなければその旨を出す。null なら閉じる）
    /// </summary>
    public void Show(UnitSetting unitSetting)
    {
        if ((unitSetting == null) || (unitSetting.unitObject == null))
        {
            Hide();
            return;
        }
        if ((unitSetting == unit) && gameObject.activeSelf)
        {
            return;
        }
        unit = unitSetting;
        script = FindScript(unitSetting, out var axes);
        foreach (var o in rowObjects)
        {
            Destroy(o);
        }
        rowObjects.Clear();
        rows.Clear();
        // 原点位置はユニットを選び直したらやめる（前のユニットは元の値に戻さない。マニュアルのままなら原点の姿勢のまま）
        originToggle.SetIsOnWithoutNotify(false);
        beforeOrigin = null;

        titleText.text = $"マニュアル操作：{unitSetting.name}";
        // だけ表示の途中でほかのユニットを選んだら、そのユニットだけの表示に切り替える
        // （F5 で読み直した後は前のユニットが無くなっているので、全部表示に戻す）
        if ((UnitIsolateView.Current != null) && (UnitIsolateView.Current.unitObject != null))
        {
            UnitIsolateView.Show(unitSetting);
        }
        else
        {
            UnitIsolateView.Clear();
        }
        isolateToggle.SetIsOnWithoutNotify(UnitIsolateView.Current == unitSetting);
        // 往復はほかのユニットを選んだらやめる
        if ((UnitRangeSweep.Current != null) && (UnitRangeSweep.Current != unitSetting))
        {
            UnitRangeSweep.Stop();
        }
        sweepToggle.SetIsOnWithoutNotify(UnitRangeSweep.Current == unitSetting);
        sweepText.text = "";
        float y;
        if (axes == null)
        {
            manualToggle.gameObject.SetActive(false);
            originToggle.gameObject.SetActive(false);
            noteText.text = (script == null ? "動かすユニットではありません" : "マニュアルに対応していません") + Info(script);
            noteText.rectTransform.anchoredPosition = new Vector2(8f, ContentTop);
            y = ContentTop - NoteHeight();
        }
        else
        {
            manualToggle.gameObject.SetActive(true);
            manualToggle.SetIsOnWithoutNotify(script.ManualMode);
            // 原点位置の値が分かる軸がある時だけ「原点位置」を出す
            var hasOrigin = axes.Any(a => a.origin.HasValue);
            originToggle.gameObject.SetActive(hasOrigin);
            var top = ContentTop - 26f - (hasOrigin ? 26f : 0f);
            noteText.text = "名前を左右にドラッグで変更（Shift ×10・Ctrl ×1/10）" + Info(script);
            noteText.rectTransform.anchoredPosition = new Vector2(8f, top);
            y = top - NoteHeight() - 4f;
            for (var i = 0; i < axes.Count; i++)
            {
                rows.Add(MakeRow(axes[i], i, y));
                y -= RowHeight;
            }
            // 軸の説明（可動範囲・動作設定の位置など）
            var notes = string.Join("\n", axes.Where(a => !string.IsNullOrEmpty(a.note)).Select(a => a.note));
            if (notes.Length > 0)
            {
                var lbl = MakeLabel(body, "AxisNote", notes, (int)KmxUiStyle.SmallFontSize, new Vector2(8f, y), Width - 16f, 24f);
                lbl.raycastTarget = false;
                lbl.textWrappingMode = TextWrappingModes.Normal;
                var h = lbl.GetPreferredValues(notes, Width - 16f, 0f).y;
                lbl.rectTransform.sizeDelta = new Vector2(Width - 16f, h);
                rowObjects.Add(lbl.gameObject);
                y -= h + 4f;
            }
        }
        expandedHeight = -y + 8f;
        gameObject.SetActive(true);
        ApplyCollapsed();
        if (!userMoved)
        {
            // 前に置いた位置があればそこへ（無ければ ActUnitInfo の横）
            if (KmxWindows.RestorePosition(panel, WindowKey))
            {
                userMoved = true;
            }
            else
            {
                PlaceNextToAnchor();
            }
        }
        KmxWindows.BringToFront(panel);
        Refresh(true);
    }

    /// <summary>
    /// 閉じる
    /// </summary>
    public void Hide()
    {
        // 閉じたら全部表示に戻し、往復もやめる
        UnitIsolateView.Clear();
        UnitRangeSweep.Stop();
        if (sweepToggle != null)
        {
            sweepToggle.SetIsOnWithoutNotify(false);
        }
        if (isolateToggle != null)
        {
            isolateToggle.SetIsOnWithoutNotify(false);
        }
        unit = null;
        script = null;
        if (gameObject.activeSelf)
        {
            if (userMoved)
            {
                KmxWindows.SavePosition(panel, WindowKey);
            }
            gameObject.SetActive(false);
        }
    }

    /// <summary>「可動範囲を往復」の切り替え</summary>
    private void OnSweepChanged(bool on)
    {
        if (on && (unit != null))
        {
            if (!UnitRangeSweep.Start(unit, out var reason))
            {
                sweepToggle.SetIsOnWithoutNotify(false);
                sweepText.text = reason;
            }
        }
        else
        {
            UnitRangeSweep.Stop();
            sweepText.text = "";
        }
    }

    /// <summary>「このユニットだけ表示」の切り替え</summary>
    private void OnIsolateChanged(bool on)
    {
        if (on && (unit != null))
        {
            UnitIsolateView.Show(unit);
        }
        else
        {
            UnitIsolateView.Clear();
        }
    }

    /// <summary>注記の高さ（折り返した行数で変わる）</summary>
    private float NoteHeight()
    {
        var h = noteText.GetPreferredValues(noteText.text, Width - 16f, 0f).y;
        noteText.rectTransform.sizeDelta = new Vector2(Width - 16f, h);
        return h;
    }

    /// <summary>
    /// ユニットのマニュアルに対応したスクリプトを探す（ロボットはモデル側、軸ユニットはユニット側に付いている）
    /// </summary>
    private static KssBaseScript FindScript(UnitSetting unitSetting, out List<KssBaseScript.ManualAxis> axes)
    {
        axes = null;
        KssBaseScript first = null;
        foreach (var owner in new[] { unitSetting.moveObject, unitSetting.unitObject })
        {
            if (owner == null)
            {
                continue;
            }
            foreach (var s in owner.GetComponents<KssBaseScript>())
            {
                first ??= s;
                var a = s.GetManualAxes();
                if ((a != null) && (a.Count > 0))
                {
                    axes = a;
                    return s;
                }
            }
        }
        return first;
    }

    private void Update()
    {
        if ((script == null) || (unit == null))
        {
            if (gameObject.activeSelf && (unit != null))
            {
                Hide();
            }
            return;
        }
        Refresh(false);
        // 往復の今の値
        if ((sweepToggle != null) && sweepToggle.isOn)
        {
            if (UnitRangeSweep.Current == unit)
            {
                sweepText.text = UnitRangeSweep.Text;
            }
            else
            {
                sweepToggle.SetIsOnWithoutNotify(false);
            }
        }
    }

    /// <summary>
    /// 今の値とマニュアルの状態を画面に合わせる（入力中の欄は書き換えない）
    /// </summary>
    private void Refresh(bool force)
    {
        if (script == null)
        {
            return;
        }
        var manual = script.ManualMode;
        if (manualToggle.isOn != manual)
        {
            manualToggle.SetIsOnWithoutNotify(manual);
        }
        // 原点位置はマニュアルの時だけ。マニュアルが外れたら（Inspector など）原点位置もやめる
        if (originToggle.interactable != manual)
        {
            originToggle.interactable = manual;
        }
        if (!manual && originToggle.isOn)
        {
            originToggle.SetIsOnWithoutNotify(false);
            beforeOrigin = null;
        }
        var editable = manual && !originToggle.isOn;
        foreach (var r in rows)
        {
            if (r.input.interactable != editable)
            {
                r.input.interactable = editable;
            }
            r.label.color = editable ? Color.white : new Color(1f, 1f, 1f, 0.5f);
            if (force || !r.input.isFocused)
            {
                var text = Format(r.axis, r.axis.get());
                if (r.input.text != text)
                {
                    r.input.SetTextWithoutNotify(text);
                }
            }
        }
    }

    /// <summary>ユニットの種類の説明（ロボットの種別など）を注記の後ろに付ける形にする。無ければ空</summary>
    private static string Info(KssBaseScript s)
    {
        var info = s != null ? s.ManualInfo : null;
        return string.IsNullOrEmpty(info) ? "" : "\n" + info;
    }

    private static string Format(KssBaseScript.ManualAxis axis, float v)
    {
        return axis.integer ? Mathf.RoundToInt(v).ToString(CultureInfo.InvariantCulture) : v.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private void OnManualChanged(bool on)
    {
        if (script != null)
        {
            script.ManualMode = on;
        }
        Refresh(true);
    }

    /// <summary>
    /// 「原点位置」の切り替え。ON で原点の値が分かる軸を原点位置（モデルの姿勢のまま）にし、OFF で前の値に戻す。
    /// 可動範囲の外でも原点位置へは動かす（モデルの原点を確かめるため）
    /// </summary>
    private void OnOriginChanged(bool on)
    {
        if ((script == null) || !script.ManualMode)
        {
            originToggle.SetIsOnWithoutNotify(false);
            return;
        }
        if (on)
        {
            beforeOrigin = rows.Select(r => r.axis.get()).ToList();
            foreach (var r in rows)
            {
                if (r.axis.origin.HasValue)
                {
                    r.axis.set(r.axis.origin.Value);
                }
            }
        }
        else if ((beforeOrigin != null) && (beforeOrigin.Count == rows.Count))
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].axis.origin.HasValue)
                {
                    rows[i].axis.set(beforeOrigin[i]);
                }
            }
            beforeOrigin = null;
        }
        // Stop 中でもすぐ姿勢に当てる
        script.ApplyManualNow();
        Refresh(true);
    }

    /// <summary>
    /// 値を入れる（範囲と整数に合わせる）。マニュアルの時だけ
    /// </summary>
    private void SetValue(Row r, float v)
    {
        if ((script == null) || !script.ManualMode)
        {
            return;
        }
        v = Mathf.Clamp(v, r.axis.min, r.axis.max);
        if (r.axis.integer)
        {
            v = Mathf.Round(v);
        }
        r.axis.set(v);
        // Stop 中でもすぐ姿勢に当てる
        script.ApplyManualNow();
        if (!r.input.isFocused)
        {
            r.input.SetTextWithoutNotify(Format(r.axis, v));
        }
    }

    private Row MakeRow(KssBaseScript.ManualAxis axis, int index, float y)
    {
        var row = new Row { axis = axis };
        var label = MakeLabel(body, $"Lbl{index}", "↔ " + axis.name, (int)KmxUiStyle.BodyFontSize, new Vector2(8f, y), 100f, 24f);
        rowObjects.Add(label.gameObject);
        row.label = label;
        var drag = label.gameObject.AddComponent<DragLabel>();
        drag.owner = this;
        drag.row = row;

        var input = MakeInput(body, $"Inp{index}", new Vector2(114f, y), 170f, 24f);
        input.contentType = axis.integer ? TMP_InputField.ContentType.IntegerNumber : TMP_InputField.ContentType.DecimalNumber;
        input.onEndEdit.AddListener(text =>
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                SetValue(row, v);
            }
            input.SetTextWithoutNotify(Format(axis, axis.get()));
        });
        rowObjects.Add(input.gameObject);
        row.input = input;

        var unitLabel = MakeLabel(body, $"Unit{index}", axis.unit, (int)KmxUiStyle.SmallFontSize, new Vector2(292f, y), 60f, 24f);
        unitLabel.raycastTarget = false;
        rowObjects.Add(unitLabel.gameObject);
        return row;
    }

    /// <summary>
    /// ActUnitInfo の右に置く（画面からはみ出す時は左）
    /// </summary>
    private void PlaceNextToAnchor()
    {
        var parent = panel.parent as RectTransform;
        if ((parent == null) || (anchorPanel == null))
        {
            return;
        }
        var corners = new Vector3[4];
        anchorPanel.GetWorldCorners(corners);   // 0=左下 1=左上 2=右上 3=右下
        var topRight = (Vector2)parent.InverseTransformPoint(corners[2]);
        var topLeft = (Vector2)parent.InverseTransformPoint(corners[1]);
        var pos = topRight + new Vector2(8f, 0f);
        if (pos.x + Width > parent.rect.xMax)
        {
            pos = topLeft - new Vector2(8f + Width, 0f);
        }
        panel.anchoredPosition = pos - new Vector2(parent.rect.xMin, parent.rect.yMax);
    }

    // ---- 部品 ----

    private static RectTransform MakeRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    private static TMP_Text MakeLabel(RectTransform parent, string name, string text, int size, Vector2 pos, float w, float h)
    {
        var rt = MakeRect(name, parent);
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = new Vector2(w, h);
        var t = rt.gameObject.AddComponent<TextMeshProUGUI>();
        t.font = KmxUiStyle.BodyFont;
        t.fontSize = size;
        t.color = Color.white;
        t.alignment = TextAlignmentOptions.MidlineLeft;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Ellipsis;
        t.text = text;
        return t;
    }

    private static TMP_InputField MakeInput(RectTransform parent, string name, Vector2 pos, float w, float h)
    {
        var rt = MakeRect(name, parent);
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = new Vector2(w, h);
        var img = rt.gameObject.AddComponent<Image>();
        img.color = KmxUiStyle.InputBackground;
        // 部品をそろえてから入力欄を付ける（付けた時点で有効化の処理が走るため、いったん無効にしておく）
        rt.gameObject.SetActive(false);
        var area = MakeRect("Text Area", rt);
        area.anchorMin = Vector2.zero;
        area.anchorMax = Vector2.one;
        area.offsetMin = new Vector2(4f, 0f);
        area.offsetMax = new Vector2(-4f, 0f);
        area.gameObject.AddComponent<RectMask2D>();
        var textRt = MakeRect("Text", area);
        textRt.anchorMin = Vector2.zero;
        textRt.anchorMax = Vector2.one;
        textRt.offsetMin = Vector2.zero;
        textRt.offsetMax = Vector2.zero;
        var text = textRt.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = KmxUiStyle.BodyFont;
        text.fontSize = KmxUiStyle.BodyFontSize;
        text.color = Color.white;
        text.alignment = TextAlignmentOptions.MidlineRight;
        text.richText = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        var input = rt.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = area;
        input.textComponent = text;
        input.targetGraphic = img;
        input.text = "0";
        rt.gameObject.SetActive(true);
        return input;
    }

    private static Toggle MakeToggle(RectTransform parent, string name, string label, Vector2 pos, UnityEngine.Events.UnityAction<bool> onChange)
    {
        var rt = MakeRect(name, parent);
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = new Vector2(Width - 16f, 22f);
        rt.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);   // 行全体をクリック領域に

        var boxRt = MakeRect("Box", rt);
        boxRt.anchorMin = new Vector2(0f, 0.5f);
        boxRt.anchorMax = new Vector2(0f, 0.5f);
        boxRt.pivot = new Vector2(0f, 0.5f);
        boxRt.anchoredPosition = new Vector2(2f, 0f);
        boxRt.sizeDelta = new Vector2(18f, 18f);
        var boxImg = boxRt.gameObject.AddComponent<Image>();
        boxImg.color = KmxUiStyle.CheckBox;

        var ckRt = MakeRect("Check", boxRt);
        ckRt.anchorMin = new Vector2(0.15f, 0.15f);
        ckRt.anchorMax = new Vector2(0.85f, 0.85f);
        ckRt.offsetMin = Vector2.zero;
        ckRt.offsetMax = Vector2.zero;
        var ckImg = ckRt.gameObject.AddComponent<Image>();
        ckImg.color = KmxUiStyle.CheckMark;

        var toggle = rt.gameObject.AddComponent<Toggle>();
        toggle.targetGraphic = boxImg;
        toggle.graphic = ckImg;
        toggle.isOn = false;
        toggle.onValueChanged.AddListener(onChange);

        var lbl = MakeLabel(rt, "Label", label, (int)KmxUiStyle.BodyFontSize, new Vector2(26f, 0f), Width - 50f, 22f);
        lbl.raycastTarget = false;
        return toggle;
    }

    /// <summary>
    /// タイトルバーをドラッグしたら、以後は ActUnitInfo の横へ戻さない
    /// </summary>
    private class MovedFlag : MonoBehaviour, IBeginDragHandler
    {
        public UnitManualPanel owner;

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (owner != null)
            {
                owner.userMoved = true;
            }
        }
    }

    /// <summary>
    /// 軸の名前を左右にドラッグして値を変える（Inspector と同じ操作）
    /// </summary>
    private class DragLabel : MonoBehaviour, IBeginDragHandler, IDragHandler
    {
        public UnitManualPanel owner;
        public Row row;
        private float start;
        private float moved;

        public void OnBeginDrag(PointerEventData e)
        {
            start = row.axis.get();
            moved = 0f;
        }

        public void OnDrag(PointerEventData e)
        {
            if ((owner == null) || (owner.script == null) || !owner.script.ManualMode)
            {
                return;
            }
            var kb = UnityEngine.InputSystem.Keyboard.current;
            var scale = 1f;
            if ((kb != null) && kb.shiftKey.isPressed)
            {
                scale = 10f;
            }
            else if ((kb != null) && kb.ctrlKey.isPressed)
            {
                scale = 0.1f;
            }
            moved += e.delta.x * row.axis.dragStep * DragGain * scale;
            owner.SetValue(row, start + moved);
        }
    }
}
