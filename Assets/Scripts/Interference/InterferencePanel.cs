using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KMX.Interference
{
    /// <summary>
    /// 干渉チェックの結果の表（Application Settings の「Report」で出す・隠す）。
    /// - 1 周の干渉：時刻どおりに動かして干渉・警告になったユニットの組
    /// - 動作範囲：タイミングがずれると当たる・近づく可能性のあるユニットの組（PLC のインターロック用）
    /// CSV のボタンで、両方を StreamingAssets/Datas に書き出す
    /// </summary>
    public class InterferencePanel : MonoBehaviour
    {
        private static bool show;

        /// <summary>表を出しているか</summary>
        public static bool Visible
        {
            get => show;
            set => show = value;
        }

        private const string CanvasName = "InterferencePanelCanvas";
        private const string WindowKey = "InterferencePanel";
        private const float Pad = 8f;
        private const float RowHeight = 24f;
        private const float HeaderHeight = 28f;
        private const float ButtonHeight = 26f;
        private const float TitleTextX = 28f;
        private const int PageRows = 20;

        private struct Col
        {
            public string Head;
            public float Width;
            public bool Right;
            public Col(string head, float width, bool right = false)
            {
                Head = head;
                Width = width;
                Right = right;
            }
        }

        private static readonly Col[] CycleCols =
        {
            new("種類", 48), new("ユニット A", 230), new("ユニット B", 230), new("区間", 44, true), new("合計 ms", 70, true),
            new("始まり ms", 76, true), new("最小 mm", 80, true), new("時刻 ms", 70, true),
        };

        private static readonly Col[] PotentialCols =
        {
            new("動作範囲", 64), new("ユニット A", 200), new("A が この範囲", 140), new("ユニット B", 200), new("B が この範囲", 140),
            new("載っている先の軸（当たった時）", 260), new("最小 mm", 74, true), new("1 周では", 64),
        };

        private static float Width(Col[] cols) => Pad * 2f + cols.Sum(c => c.Width);
        private float PanelWidth => Mathf.Max(Width(CycleCols), Width(PotentialCols));

        private GameObject canvasGo;
        private RectTransform panel;
        private RectTransform body;
        private RectTransform tableRoot;
        private RectTransform collapseIcon;
        private TMP_Text titleText;
        private Button cycleTab;
        private Button potentialTab;
        private TMP_Text csvLabel;
        private Button stopPreviewButton;
        private TMP_Text previewLabel;
        /// <summary>表を作った時に見せていた行（変わったら選んだ行の色を付け直す）</summary>
        private object shownPreviewKey;
        private bool collapsed;
        private float expandedHeight = 200f;

        /// <summary>0：1 周の干渉 1：動作範囲</summary>
        private int tab;
        private int page;
        private bool dirty = true;
        /// <summary>表を作った時の結果の番号（変わったら作り直す）</summary>
        private int shownVersion = -2;

        private void Update()
        {
            if (!show)
            {
                // 表を閉じたら、見せている姿勢もやめる
                if ((InterferenceMonitor.Instance != null) && InterferenceMonitor.Instance.IsPreviewing)
                {
                    InterferenceMonitor.Instance.EndPreview();
                }
                if ((panel != null) && panel.gameObject.activeSelf)
                {
                    KmxWindows.SavePosition(panel, WindowKey);
                    panel.gameObject.SetActive(false);
                }
                return;
            }
            if (canvasGo == null)
            {
                BuildPanel();
            }
            var mon = InterferenceMonitor.Instance;
            // 計算し直した・ロードで捨てた時は作り直す
            var version = (mon != null) ? mon.ResultVersion : -1;
            if (version != shownVersion)
            {
                dirty = true;
            }
            var key = (mon != null) ? mon.PreviewKey : null;
            if (!Equals(key, shownPreviewKey))
            {
                dirty = true;
            }
            if (previewLabel != null)
            {
                var on = (mon != null) && mon.IsPreviewing;
                stopPreviewButton.gameObject.SetActive(on);
                previewLabel.gameObject.SetActive(on);
                if (on)
                {
                    previewLabel.text = mon.PreviewText;
                }
            }
            if (dirty)
            {
                shownVersion = version;
                shownPreviewKey = key;
                BuildRows();
                dirty = false;
            }
            if (!panel.gameObject.activeSelf)
            {
                panel.gameObject.SetActive(true);
                if (!KmxWindows.RestorePosition(panel, WindowKey))
                {
                    KmxPanelLayout.PlaceWithoutOverlap(panel);
                }
                KmxWindows.BringToFront(panel);
            }
        }

        /// <summary>計算し直した時に表を作り直す（Application Settings から）</summary>
        public static void MarkDirty()
        {
            var p = FindAnyObjectByType<InterferencePanel>();
            if (p != null)
            {
                p.dirty = true;
            }
        }

        private void BuildPanel()
        {
            canvasGo = new GameObject(CanvasName);
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 4990;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = 1f;
            scaler.dynamicPixelsPerUnit = 1f;
            canvasGo.AddComponent<GraphicRaycaster>();

            panel = new GameObject("Panel", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            panel.SetParent(canvasGo.transform, false);
            panel.anchorMin = new Vector2(0f, 1f);
            panel.anchorMax = new Vector2(0f, 1f);
            panel.pivot = new Vector2(0f, 1f);
            panel.anchoredPosition = new Vector2(16f, -16f);
            panel.sizeDelta = new Vector2(PanelWidth, 200f);
            panel.GetComponent<Image>().color = KmxUiStyle.PanelBackground;

            // タイトルバー（ドラッグで移動・右端に閉じるボタン）
            var title = new GameObject("TitleBar", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            title.SetParent(panel, false);
            title.anchorMin = new Vector2(0f, 1f);
            title.anchorMax = new Vector2(1f, 1f);
            title.pivot = new Vector2(0f, 1f);
            title.anchoredPosition = Vector2.zero;
            title.sizeDelta = new Vector2(0f, KmxUiStyle.MenuTitleHeight);
            title.GetComponent<Image>().color = KmxUiStyle.TitleBar;
            var drag = title.gameObject.AddComponent<Ros2PanelDrag>();
            drag.target = panel;
            drag.onDragEnd = () => KmxWindows.SavePosition(panel, WindowKey);
            drag.onDoubleClick = ToggleCollapsed;
            var collapse = KmxUiStyle.AddButton(title, "CollapseButton", new Vector2(2f, 0f), new Vector2(24f, KmxUiStyle.MenuTitleHeight), KmxUiStyle.CollapseGlyph, ToggleCollapsed);
            collapse.transition = Selectable.Transition.None;
            if (collapse.targetGraphic is Image collapseImg)
            {
                collapseImg.color = new Color(1f, 1f, 1f, 0f);
            }
            var collapseLabel = collapse.GetComponentInChildren<TMP_Text>(true);
            if (collapseLabel != null)
            {
                collapseLabel.fontSize = 16;
                collapseIcon = collapseLabel.rectTransform;
                collapseIcon.anchorMin = new Vector2(0.5f, 0.5f);
                collapseIcon.anchorMax = new Vector2(0.5f, 0.5f);
                collapseIcon.pivot = new Vector2(0.5f, 0.5f);
                collapseIcon.anchoredPosition = Vector2.zero;
            }
            titleText = KmxUiStyle.AddText(title, "TitleText", new Vector2(TitleTextX, 0f), new Vector2(400f, KmxUiStyle.MenuTitleHeight), "干渉チェックの結果", TextAlignmentOptions.MidlineLeft);
            titleText.fontSize = KmxUiStyle.TitleFontSize;
            var close = KmxUiStyle.AddButton(title, "CloseButton", Vector2.zero,
                new Vector2(KmxUiStyle.CloseButtonWidth, KmxUiStyle.MenuTitleHeight), KmxUiStyle.CloseGlyph, () => show = false);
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
            var closeLabel = close.GetComponentInChildren<TMP_Text>(true);
            if (closeLabel != null)
            {
                closeLabel.fontSize = 22;
            }

            body = new GameObject("Body", typeof(RectTransform)).GetComponent<RectTransform>();
            body.SetParent(panel, false);
            body.anchorMin = new Vector2(0f, 1f);
            body.anchorMax = new Vector2(0f, 1f);
            body.pivot = new Vector2(0f, 1f);
            body.anchoredPosition = Vector2.zero;
            body.sizeDelta = new Vector2(PanelWidth, 0f);

            // 表の切り替えと CSV
            var y = -KmxUiStyle.MenuTitleHeight - 6f;
            cycleTab = KmxUiStyle.AddButton(body, "BtnCycle", new Vector2(Pad, y), new Vector2(170f, ButtonHeight), "1 周の干渉", () => { tab = 0; page = 0; dirty = true; });
            potentialTab = KmxUiStyle.AddButton(body, "BtnPotential", new Vector2(Pad + 176f, y), new Vector2(230f, ButtonHeight), "動作範囲で当たる可能性", () => { tab = 1; page = 0; dirty = true; });
            var csvBtn = KmxUiStyle.AddButton(body, "BtnCsv", new Vector2(Pad + 412f, y), new Vector2(200f, ButtonHeight), "CSV に書き出す", () =>
            {
                var mon = InterferenceMonitor.Instance;
                var dir = mon?.ExportCsv();
                if (csvLabel != null)
                {
                    csvLabel.text = (dir != null) ? $"書き出しました {System.DateTime.Now:HH:mm:ss}" : "結果がありません";
                }
            });
            csvLabel = csvBtn.GetComponentInChildren<TMP_Text>(true);
            stopPreviewButton = KmxUiStyle.AddButton(body, "BtnStopPreview", new Vector2(Pad + 618f, y), new Vector2(200f, ButtonHeight), "表示をやめて動かす", () =>
            {
                InterferenceMonitor.Instance?.EndPreview();
            });
            stopPreviewButton.gameObject.SetActive(false);
            y -= ButtonHeight + 4f;
            previewLabel = KmxUiStyle.AddText(body, "PreviewText", new Vector2(Pad, y), new Vector2(PanelWidth - Pad * 2f, RowHeight), "", TextAlignmentOptions.MidlineLeft);
            previewLabel.fontSize = KmxUiStyle.SmallFontSize;
            previewLabel.color = KmxUiStyle.ButtonActive;
            previewLabel.textWrappingMode = TextWrappingModes.NoWrap;
            previewLabel.overflowMode = TextOverflowModes.Ellipsis;
            previewLabel.gameObject.SetActive(false);

            tableRoot = new GameObject("Table", typeof(RectTransform)).GetComponent<RectTransform>();
            tableRoot.SetParent(body, false);
            tableRoot.anchorMin = new Vector2(0f, 1f);
            tableRoot.anchorMax = new Vector2(0f, 1f);
            tableRoot.pivot = new Vector2(0f, 1f);
            tableRoot.anchoredPosition = new Vector2(0f, y - RowHeight - 4f);
            tableRoot.sizeDelta = new Vector2(PanelWidth, 0f);

            KmxPanelLayout.Register(panel);
            KmxWindows.Register(panel, WindowKey, () => show = false);
            panel.gameObject.SetActive(false);
            dirty = true;
        }

        private void ToggleCollapsed()
        {
            collapsed = !collapsed;
            ApplyCollapsed();
        }

        private void ApplyCollapsed()
        {
            if ((panel == null) || (body == null))
            {
                return;
            }
            body.gameObject.SetActive(!collapsed);
            KmxUiStyle.SetCollapseIcon(collapseIcon, collapsed);
            panel.sizeDelta = collapsed
                ? new Vector2(Mathf.Ceil(TitleTextX + ((titleText != null) ? titleText.preferredWidth : 100f) + 10f + KmxUiStyle.CloseButtonWidth), KmxUiStyle.MenuTitleHeight)
                : new Vector2(PanelWidth, expandedHeight);
        }

        private static string Mm(float v) => float.IsPositiveInfinity(v) ? "-" : (v < 0f) ? "めり込み" : (v * 1000f).ToString("0.00");

        /// <summary>表を作り直す（タブ・ページ・結果が変わった時）</summary>
        private void BuildRows()
        {
            if (tableRoot == null)
            {
                return;
            }
            foreach (Transform c in tableRoot)
            {
                Destroy(c.gameObject);
            }
            SetTabColor(cycleTab, tab == 0);
            SetTabColor(potentialTab, tab == 1);

            var mon = InterferenceMonitor.Instance;
            var cols = (tab == 0) ? CycleCols : PotentialCols;
            var rows = new List<string[]>();
            var colors = new List<Color>();
            var keys = new List<object>();
            var clicks = new List<System.Action>();
            string note;
            if ((mon == null) || !mon.HasResult)
            {
                note = "結果がありません。Application Settings の Use Collision Detection の下の Calculate で計算してください。";
            }
            else if (tab == 0)
            {
                foreach (var s in mon.SummarizeCycle())
                {
                    rows.Add(new[]
                    {
                        s.Kind == Severity.Interference ? "干渉" : "警告", s.A.Name, s.B.Name, s.Count.ToString(), s.TotalMs.ToString("0"),
                        s.FirstStart.ToString("0"), Mm(s.MinClearance), s.TimeOfMin.ToString("0"),
                    });
                    colors.Add(s.Kind == Severity.Interference ? new Color(1f, 0.45f, 0.45f) : new Color(1f, 0.75f, 0.3f));
                    // 行の鍵（表を作り直しても同じ行とわかるように文字で）
                    var k = $"C|{s.Kind}|{s.A.Name}|{s.B.Name}";
                    var label = $"{s.A.Name} ↔ {s.B.Name}";
                    var at = (long)Mathf.Round(s.TimeOfMin);
                    keys.Add(k);
                    clicks.Add(() => mon.PreviewTime(at, label, k));
                }
                note = $"1 周 {mon.CycleMs} ms を、時刻どおりに動かした結果です（余裕代 {mon.Setting.marginMm} mm 未満を警告）。同じユニットの組は 1 行にまとめ、部品の組はログと CSV にあります。"
                    + "行を押すと、全体の時間を止めて「時刻 ms」（すき間が一番小さい時刻）の姿勢を表示します。もう一度押すか「表示をやめて動かす」で続きから動きます。";
            }
            else
            {
                foreach (var p in mon.Potentials)
                {
                    foreach (var r in p.Regions)
                    {
                        rows.Add(new[]
                        {
                            r.Kind == Severity.Interference ? "当たる" : "近づく",
                            p.A.Name, InterferenceMonitor.RangeText(r.A0, r.A1, p.UnitA),
                            p.B.Name, p.HasB ? InterferenceMonitor.RangeText(r.B0, r.B1, p.UnitB) : "（動かない）",
                            r.AncestorText,
                            Mm(p.MinClearance), p.HitInCycle ? "干渉" : p.WarnInCycle ? "警告" : "なし",
                        });
                        colors.Add(r.Kind == Severity.Interference ? new Color(1f, 0.45f, 0.45f) : new Color(1f, 0.75f, 0.3f));
                        var pp = p;
                        var rr = r;
                        keys.Add(rr);
                        clicks.Add(() => mon.PreviewRange(pp, rr, rr));
                    }
                }
                note = "各軸を端から端まで動かし、2 つのユニットの位置を全部組み合わせて調べた結果です。端は、KMXTool で可動範囲を入れた軸はその可動範囲、入れていない軸はタイムチャートの範囲（1 周で通る位置の最小〜最大）です。"
                    + "A が「A が この範囲」にいる間に B が「B が この範囲」に入ると当たります（範囲は刻みの半分だけ広げた安全側。直動 5 mm・回転 2° ごと）。"
                    + "どちらか片方を範囲の外に保てば当たらないので、カムポジ・インターロックの範囲に使えます。B が（動かない）の行は、A がその範囲に入るだけで当たります。"
                    + "「1 周では なし」の組は、今のタイミングで避けている組です。位置は KMX の値（動作設定の位置）で、PLC の座標とずれる時はオフセットを足してください。"
                    + "時間割の軸で動くロボットは、一番大きく動く X・Y・Z を軸に、残りの 2 つを「載っている先の軸」の列に出します（残りの軸は端・真ん中・端で調べます）。6 軸の多関節ロボットと、載っている先の軸どうしの組は含みません。"
                    + "行を押すと、全体の時間を止めて、その組の 2 つの軸を「この範囲」の端から端まで行き来させます。もう一度押すか「表示をやめて動かす」で続きから動きます。"
                    + "「載っている先の軸」は、A・B が載って動く軸（横送りなど）の、当たった時の位置です（1 周で取る位置の代表で調べています）。行を押すと、その軸は一番深く当たった時の位置に置きます。";
            }

            var width = Width(cols);
            var y = 0f;
            // 見出し
            var header = NewRow("Header", y, width, HeaderHeight);
            KmxUiStyle.AddBand(header, "Band", 0f, HeaderHeight, KmxUiStyle.HeaderBand);
            var x = Pad;
            foreach (var col in cols)
            {
                var t = KmxUiStyle.AddText(header, "H", new Vector2(x, 0f), new Vector2(col.Width - 6f, HeaderHeight), col.Head,
                    col.Right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft);
                t.color = KmxUiStyle.HeaderText;
                t.fontSize = KmxUiStyle.SmallFontSize;
                x += col.Width;
            }
            y -= HeaderHeight;

            var pages = Mathf.Max(1, (rows.Count + PageRows - 1) / PageRows);
            page = Mathf.Clamp(page, 0, pages - 1);
            for (var r = page * PageRows; r < Mathf.Min(rows.Count, (page + 1) * PageRows); r++)
            {
                var row = NewRow("Row" + r, y, width, RowHeight);
                var selected = (mon != null) && mon.IsPreviewing && Equals(mon.PreviewKey, keys[r]);
                if (selected)
                {
                    KmxUiStyle.AddBand(row, "Selected", 0f, RowHeight, new Color(KmxUiStyle.ButtonActive.r, KmxUiStyle.ButtonActive.g, KmxUiStyle.ButtonActive.b, 0.35f));
                }
                else if (r % 2 == 1)
                {
                    KmxUiStyle.AddBand(row, "Stripe", 0f, RowHeight, KmxUiStyle.RowStripe);
                }
                // 行を押すとその姿勢を見せる（もう一度押すとやめる）
                var hit = row.gameObject.AddComponent<Image>();
                hit.color = new Color(1f, 1f, 1f, 0f);
                var rowBtn = row.gameObject.AddComponent<Button>();
                rowBtn.transition = Selectable.Transition.None;
                var click = clicks[r];
                var rowKey = keys[r];
                rowBtn.onClick.AddListener(() =>
                {
                    if ((mon != null) && mon.IsPreviewing && Equals(mon.PreviewKey, rowKey))
                    {
                        mon.EndPreview();
                    }
                    else
                    {
                        click();
                    }
                    dirty = true;
                });
                x = Pad;
                for (var c = 0; c < cols.Length; c++)
                {
                    var t = KmxUiStyle.AddText(row, "C" + c, new Vector2(x, 0f), new Vector2(cols[c].Width - 6f, RowHeight), rows[r][c],
                        cols[c].Right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft);
                    if (c == 0)
                    {
                        t.color = colors[r];
                    }
                    x += cols[c].Width;
                }
                y -= RowHeight;
            }
            if ((rows.Count == 0) && (mon != null) && mon.HasResult)
            {
                KmxUiStyle.AddText(tableRoot, "Empty", new Vector2(Pad, y - 4f), new Vector2(width - Pad * 2f, RowHeight),
                    (tab == 0) ? "干渉・警告はありません。" : "当たる・近づく可能性のある組はありません。", TextAlignmentOptions.MidlineLeft);
                y -= RowHeight + 4f;
            }
            // ページ
            if (pages > 1)
            {
                y -= 4f;
                KmxUiStyle.AddButton(tableRoot, "BtnPrev", new Vector2(Pad, y), new Vector2(60f, ButtonHeight), "◀", () => { page--; dirty = true; });
                KmxUiStyle.AddText(tableRoot, "Page", new Vector2(Pad + 66f, y), new Vector2(200f, ButtonHeight), $"{page + 1} / {pages}（{rows.Count} 件）", TextAlignmentOptions.MidlineLeft);
                KmxUiStyle.AddButton(tableRoot, "BtnNext", new Vector2(Pad + 270f, y), new Vector2(60f, ButtonHeight), "▶", () => { page++; dirty = true; });
                y -= ButtonHeight + 4f;
            }
            // 注記
            y -= 4f;
            var noteText = KmxUiStyle.AddText(tableRoot, "Note", new Vector2(Pad, y), new Vector2(PanelWidth - Pad * 2f, 10f), note, TextAlignmentOptions.TopLeft);
            noteText.textWrappingMode = TextWrappingModes.Normal;
            noteText.fontSize = KmxUiStyle.BodyFontSize - 2;
            noteText.color = KmxUiStyle.Placeholder;
            var nh = noteText.GetPreferredValues(noteText.text, PanelWidth - Pad * 2f, 0f).y;
            noteText.rectTransform.sizeDelta = new Vector2(PanelWidth - Pad * 2f, nh);
            y -= nh + Pad;

            expandedHeight = -tableRoot.anchoredPosition.y - y;
            ApplyCollapsed();
        }

        private RectTransform NewRow(string name, float y, float width, float height)
        {
            var row = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            row.SetParent(tableRoot, false);
            row.anchorMin = new Vector2(0f, 1f);
            row.anchorMax = new Vector2(0f, 1f);
            row.pivot = new Vector2(0f, 1f);
            row.anchoredPosition = new Vector2(0f, y);
            row.sizeDelta = new Vector2(width, height);
            return row;
        }

        private static void SetTabColor(Button b, bool active)
        {
            if ((b != null) && (b.targetGraphic is Image img))
            {
                img.color = active ? KmxUiStyle.ButtonActive : KmxUiStyle.Button;
            }
        }
    }
}
