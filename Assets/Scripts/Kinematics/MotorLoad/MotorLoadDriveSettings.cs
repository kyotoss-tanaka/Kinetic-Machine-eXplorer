using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Parameters;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// モータ負荷の「割り付けの設定」の窓。軸ごとにモータ・台数・減速機・減速比・リード・送り・対象外を設定し、
/// Datas/DriveOverrides.json に保存して計算し直す。表に出ていない軸（計算できない・型式が分からない）も選べる
/// </summary>
public partial class MotorLoadMonitor
{
    private const float SetWidth = 600f;
    private const float SetLabelWidth = 150f;
    private const float SetRow = 30f;

    private RectTransform setPanel;
    private TextMeshProUGUI setAxisText;
    private TextMeshProUGUI setStatusText;
    private TextMeshProUGUI setResultText;
    private TMP_InputField setSearch;
    private TMP_InputField setMotor;
    private TMP_InputField setCount;
    private TMP_InputField setReducer;
    private TMP_InputField setRatio;
    private TMP_InputField setLead;
    private TMP_InputField setNote;
    private TMP_Text setFeedLabel;
    private TMP_Text setExcludeLabel;
    private string setFeed = "";
    private bool setExclude;
    private UnitSetting setUnit;

    /// <summary>送りの選び方（空＝自動）</summary>
    private static readonly string[] FeedChoices = { "", "belt", "ballscrew", "trapezoid", "direct" };

    private static string FeedChoiceLabel(string f) => f switch
    {
        "belt" => "ベルト・プーリ",
        "ballscrew" => "ボールねじ",
        "trapezoid" => "台形ねじ",
        "direct" => "直結",
        _ => "自動",
    };

    /// <summary>設定できる軸（動作設定のあるユニットで、ロボットとロボットのタイムチャートの軸を除く）</summary>
    private List<UnitSetting> SettingAxes()
    {
        return GlobalScript.unitSettings.Where(u => (u != null) && axisInfo.ContainsKey(u))
            .OrderBy(u => u.mechId, StringComparer.Ordinal).ThenBy(u => u.name, StringComparer.Ordinal).ToList();
    }

    /// <summary>設定の窓を開く（表で行を選んでいればその軸）</summary>
    private void OpenDriveSettings()
    {
        if ((setPanel == null) && !BuildDriveSettings())
        {
            return;
        }
        setPanel.gameObject.SetActive(true);
        setPanel.SetAsLastSibling();
        var axes = SettingAxes();
        var want = ((selected >= 0) && (selected < tracks.Count)) ? tracks[selected].unit : null;
        if ((want == null) || !axes.Contains(want))
        {
            want = axes.Contains(setUnit) ? setUnit : axes.FirstOrDefault(u => axisInfo[u].status != "表に出ている") ?? axes.FirstOrDefault();
        }
        ShowAxis(want);
    }

    private bool BuildDriveSettings()
    {
        if (canvasGo == null)
        {
            return false;
        }
        setPanel = new GameObject("DriveSettingPanel", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        setPanel.SetParent(canvasGo.transform, false);
        setPanel.anchorMin = new Vector2(0f, 1f);
        setPanel.anchorMax = new Vector2(0f, 1f);
        setPanel.pivot = new Vector2(0f, 1f);
        setPanel.anchoredPosition = new Vector2(PanelWidth + 32f, -16f);
        setPanel.GetComponent<Image>().color = new Color(0.05f, 0.07f, 0.11f, 0.95f);

        // タイトルバー（ドラッグで移動・右端に閉じる）
        var title = new GameObject("TitleBar", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        title.SetParent(setPanel, false);
        title.anchorMin = new Vector2(0f, 1f);
        title.anchorMax = new Vector2(1f, 1f);
        title.pivot = new Vector2(0f, 1f);
        title.anchoredPosition = Vector2.zero;
        title.sizeDelta = new Vector2(0f, KmxUiStyle.MenuTitleHeight);
        title.GetComponent<Image>().color = KmxUiStyle.TitleBar;
        var drag = title.gameObject.AddComponent<Ros2PanelDrag>();
        drag.target = setPanel;
        var titleText = KmxUiStyle.AddText(title, "TitleText", new Vector2(10f, 0f), new Vector2(400f, KmxUiStyle.MenuTitleHeight), "割り付けの設定", TextAlignmentOptions.MidlineLeft);
        titleText.fontSize = KmxUiStyle.TitleFontSize;
        var close = KmxUiStyle.AddButton(title, "CloseButton", Vector2.zero, new Vector2(KmxUiStyle.CloseButtonWidth, KmxUiStyle.MenuTitleHeight), KmxUiStyle.CloseGlyph,
            () => setPanel.gameObject.SetActive(false));
        var closeRt = (RectTransform)close.transform;
        closeRt.anchorMin = new Vector2(1f, 0.5f);
        closeRt.anchorMax = new Vector2(1f, 0.5f);
        closeRt.pivot = new Vector2(1f, 0.5f);
        closeRt.anchoredPosition = new Vector2(-2f, 0f);
        close.transition = Selectable.Transition.None;
        if (close.targetGraphic is Image closeImg)
        {
            closeImg.color = new Color(1f, 1f, 1f, 0f);
        }

        var y = -KmxUiStyle.MenuTitleHeight - 8f;
        // 軸を選ぶ（◀ ▶・名前で探す・表で選んだ軸）
        KmxUiStyle.AddButton(setPanel, "Prev", new Vector2(Pad, y), new Vector2(32f, ButtonHeight), "◀", () => StepAxis(-1));
        setAxisText = KmxUiStyle.AddText(setPanel, "Axis", new Vector2(Pad + 38f, y), new Vector2(SetWidth - Pad * 2 - 38f - 38f - 130f, ButtonHeight), "", TextAlignmentOptions.MidlineLeft);
        setAxisText.overflowMode = TextOverflowModes.Ellipsis;
        KmxUiStyle.AddButton(setPanel, "Next", new Vector2(SetWidth - Pad - 130f - 38f, y), new Vector2(32f, ButtonHeight), "▶", () => StepAxis(1));
        KmxUiStyle.AddButton(setPanel, "FromTable", new Vector2(SetWidth - Pad - 126f, y), new Vector2(126f, ButtonHeight), "表で選んだ軸", () =>
        {
            if ((selected >= 0) && (selected < tracks.Count))
            {
                ShowAxis(tracks[selected].unit);
            }
        });
        y -= SetRow + 2f;
        KmxUiStyle.AddText(setPanel, "SearchLabel", new Vector2(Pad, y), new Vector2(SetLabelWidth, ButtonHeight), "名前で探す", TextAlignmentOptions.MidlineLeft);
        setSearch = KmxUiStyle.AddInputField(setPanel, "Search", new Vector2(Pad + SetLabelWidth, y), new Vector2(SetWidth - Pad * 2 - SetLabelWidth, ButtonHeight), "");
        setSearch.onEndEdit.AddListener(FindAxis);
        y -= SetRow + 2f;

        // 今の状態（自動で割り付けた部品・計算できない理由）
        setStatusText = KmxUiStyle.AddText(setPanel, "Status", new Vector2(Pad, y), new Vector2(SetWidth - Pad * 2, 132f), "", TextAlignmentOptions.TopLeft);
        setStatusText.fontSize = 13;
        setStatusText.textWrappingMode = TextWrappingModes.Normal;
        setStatusText.overflowMode = TextOverflowModes.Truncate;
        y -= 138f;

        TMP_InputField Field(string label, string hint)
        {
            KmxUiStyle.AddText(setPanel, label + "Label", new Vector2(Pad, y), new Vector2(SetLabelWidth, ButtonHeight), label, TextAlignmentOptions.MidlineLeft);
            var f = KmxUiStyle.AddInputField(setPanel, label, new Vector2(Pad + SetLabelWidth, y), new Vector2(200f, ButtonHeight), "");
            var h = KmxUiStyle.AddText(setPanel, label + "Hint", new Vector2(Pad + SetLabelWidth + 208f, y), new Vector2(SetWidth - Pad * 2 - SetLabelWidth - 208f, ButtonHeight), hint, TextAlignmentOptions.MidlineLeft);
            h.fontSize = 12;
            h.color = new Color(1f, 1f, 1f, 0.6f);
            y -= SetRow;
            return f;
        }
        setMotor = Field("モータの型式", "入れると自動の割り付けをしない");
        setCount = Field("台数", "同じ軸を一緒に回す台数");
        setReducer = Field("減速機の型式", "無ければ空");
        setRatio = Field("全体の減速比 1/", "ベルトの減速も含む。空＝減速機から");
        setLead = Field("送り mm/rev", "直動：出力軸 1 回転の送り");
        KmxUiStyle.AddText(setPanel, "FeedLabel", new Vector2(Pad, y), new Vector2(SetLabelWidth, ButtonHeight), "送りの種類", TextAlignmentOptions.MidlineLeft);
        var feedBtn = KmxUiStyle.AddButton(setPanel, "Feed", new Vector2(Pad + SetLabelWidth, y), new Vector2(200f, ButtonHeight), "自動", () =>
        {
            var i = Array.IndexOf(FeedChoices, setFeed);
            setFeed = FeedChoices[(i + 1) % FeedChoices.Length];
            setFeedLabel.text = FeedChoiceLabel(setFeed);
        });
        setFeedLabel = feedBtn.GetComponentInChildren<TMP_Text>(true);
        y -= SetRow;
        KmxUiStyle.AddText(setPanel, "ExcludeLabel", new Vector2(Pad, y), new Vector2(SetLabelWidth, ButtonHeight), "表に出すか", TextAlignmentOptions.MidlineLeft);
        var exBtn = KmxUiStyle.AddButton(setPanel, "Exclude", new Vector2(Pad + SetLabelWidth, y), new Vector2(200f, ButtonHeight), "出す", () =>
        {
            setExclude = !setExclude;
            setExcludeLabel.text = setExclude ? "出さない（対象外）" : "出す";
        });
        setExcludeLabel = exBtn.GetComponentInChildren<TMP_Text>(true);
        y -= SetRow;
        KmxUiStyle.AddText(setPanel, "NoteLabel", new Vector2(Pad, y), new Vector2(SetLabelWidth, ButtonHeight), "メモ", TextAlignmentOptions.MidlineLeft);
        setNote = KmxUiStyle.AddInputField(setPanel, "Note", new Vector2(Pad + SetLabelWidth, y), new Vector2(SetWidth - Pad * 2 - SetLabelWidth, ButtonHeight), "");
        y -= SetRow + 2f;

        var hintAll = KmxUiStyle.AddText(setPanel, "Hint", new Vector2(Pad, y), new Vector2(SetWidth - Pad * 2, 36f),
            "空の欄は自動で見つけた値を使います。モータの型式を入れると、自動の割り付けをせず、この窓の値だけで軸を作ります。", TextAlignmentOptions.TopLeft);
        hintAll.fontSize = 12;
        hintAll.color = new Color(1f, 1f, 1f, 0.6f);
        hintAll.textWrappingMode = TextWrappingModes.Normal;
        y -= 40f;

        KmxUiStyle.AddButton(setPanel, "Save", new Vector2(Pad, y), new Vector2(220f, ButtonHeight), "保存して計算し直す", SaveAxisSetting);
        KmxUiStyle.AddButton(setPanel, "Clear", new Vector2(Pad + 226f, y), new Vector2(200f, ButtonHeight), "この軸の設定を消す", ClearAxisSetting);
        y -= SetRow + 2f;
        setResultText = KmxUiStyle.AddText(setPanel, "Result", new Vector2(Pad, y), new Vector2(SetWidth - Pad * 2, ButtonHeight), "", TextAlignmentOptions.MidlineLeft);
        setResultText.fontSize = 13;
        y -= SetRow;

        setPanel.sizeDelta = new Vector2(SetWidth, -y + Pad);
        return true;
    }

    private void StepAxis(int d)
    {
        var axes = SettingAxes();
        if (axes.Count == 0)
        {
            return;
        }
        var i = axes.IndexOf(setUnit);
        i = (i < 0) ? 0 : (((i + d) % axes.Count) + axes.Count) % axes.Count;
        ShowAxis(axes[i]);
    }

    private void FindAxis(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        var axes = SettingAxes();
        var start = Math.Max(0, axes.IndexOf(setUnit) + 1);
        for (var k = 0; k < axes.Count; k++)
        {
            var u = axes[(start + k) % axes.Count];
            if ((u.name ?? "").IndexOf(text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ShowAxis(u);
                return;
            }
        }
        setResultText.text = $"「{text}」を含む軸はありません";
    }

    /// <summary>軸の今の状態と、保存している設定を窓に出す</summary>
    private void ShowAxis(UnitSetting u)
    {
        setUnit = u;
        if (setPanel == null)
        {
            return;
        }
        if (u == null)
        {
            setAxisText.text = "設定できる軸がありません";
            setStatusText.text = "";
            return;
        }
        var info = axisInfo.TryGetValue(u, out var a) ? a : ("—", "");
        setAxisText.text = $"{u.mechId} {u.name}　<color=#9AA4B2>[{info.Item1}]</color>";
        setStatusText.text = string.IsNullOrEmpty(info.Item2) ? "" : info.Item2.Trim();
        overrides.TryGetValue(OverrideKey(u.mechId ?? "", u.name ?? ""), out var ov);
        string F(float v) => (v > 0) ? v.ToString("0.####", CultureInfo.InvariantCulture) : "";
        setMotor.SetTextWithoutNotify(ov?.motor ?? "");
        setCount.SetTextWithoutNotify((ov != null) && (ov.motorCount > 0) ? ov.motorCount.ToString(CultureInfo.InvariantCulture) : "");
        setReducer.SetTextWithoutNotify(ov?.reducer ?? "");
        setRatio.SetTextWithoutNotify(F(ov?.ratio ?? 0f));
        setLead.SetTextWithoutNotify(F(ov?.leadMm ?? 0f));
        setNote.SetTextWithoutNotify(ov?.note ?? "");
        setFeed = Array.IndexOf(FeedChoices, (ov?.feed ?? "").ToLowerInvariant()) >= 0 ? (ov?.feed ?? "").ToLowerInvariant() : "";
        setFeedLabel.text = FeedChoiceLabel(setFeed);
        setExclude = ov?.exclude ?? false;
        setExcludeLabel.text = setExclude ? "出さない（対象外）" : "出す";
        setResultText.text = (ov != null) ? "この軸は設定を保存しています" : "この軸は自動の割り付けです";
    }

    private void SaveAxisSetting()
    {
        var u = setUnit;
        if (u == null)
        {
            return;
        }
        float Num(TMP_InputField f) => float.TryParse((f.text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && (v > 0) ? v : 0f;
        var ov = new DriveOverride
        {
            mechId = u.mechId ?? "",
            name = u.name ?? "",
            exclude = setExclude,
            motor = (setMotor.text ?? "").Trim(),
            motorCount = (int)Math.Round(Num(setCount)),
            reducer = (setReducer.text ?? "").Trim(),
            ratio = Num(setRatio),
            leadMm = Num(setLead),
            feed = setFeed,
            note = (setNote.text ?? "").Trim(),
        };
        if (!string.IsNullOrEmpty(ov.motor) && (DriveCatalog.FindMotor(ov.motor) == null))
        {
            setResultText.text = $"<color=#FF8080>モータ {ov.motor} の値が表に無い（Datas/MotorSpecs.json に足す）</color>";
            return;
        }
        var empty = !ov.exclude && string.IsNullOrEmpty(ov.motor) && (ov.motorCount <= 0) && string.IsNullOrEmpty(ov.reducer)
            && (ov.ratio <= 0) && (ov.leadMm <= 0) && string.IsNullOrEmpty(ov.feed) && string.IsNullOrEmpty(ov.note);
        var key = OverrideKey(ov.mechId, ov.name);
        if (empty)
        {
            overrides.Remove(key);
        }
        else
        {
            overrides[key] = ov;
        }
        ApplyAndRecalc(u, empty ? "設定が空なので、自動の割り付けに戻しました" : "保存して計算し直しました");
    }

    private void ClearAxisSetting()
    {
        var u = setUnit;
        if (u == null)
        {
            return;
        }
        overrides.Remove(OverrideKey(u.mechId ?? "", u.name ?? ""));
        ApplyAndRecalc(u, "この軸の設定を消して、自動の割り付けに戻しました");
    }

    /// <summary>設定を書いて、表を作り直す（1 ms 刻みの計算もし直す）</summary>
    private void ApplyAndRecalc(UnitSetting u, string message)
    {
        try
        {
            SaveOverrides();
        }
        catch (Exception ex)
        {
            setResultText.text = $"<color=#FF8080>保存できませんでした：{ex.Message}</color>";
            return;
        }
        try
        {
            Rebuild();
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        ShowAxis(u);
        // 表に出たら、その行を選ぶ（3D の色と波形ですぐ確かめられるように）
        var row = tracks.FindIndex(t => t.unit == u);
        if (row >= 0)
        {
            selected = row;
            tableDirty = true;
        }
        setResultText.text = message + ((row >= 0) ? "（表のその行を選んでいます）" : "");
    }
}
