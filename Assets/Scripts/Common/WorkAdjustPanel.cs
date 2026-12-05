using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// ワーク生成位置／変換オフセットを KMX 上で調整するパネル（F9 で表示切替）。
/// 「ツールで入力→出力→F5→確認」の往復を無くすため、実行中に数値を変えて即座に見た目へ反映し、
/// 決まった値をクリップボード経由で KMXTool へ戻す運用を想定している。
/// 自己生成（シーン編集不要）。対象は MultiObjectFactoryScript がロード時に登録する。
/// 見た目と操作はほかのパネルと同じ（UGUI・KmxUiStyle・タイトルバーでドラッグ・▼で最小化・×／Esc で閉じる・位置を覚える）
/// </summary>
public class WorkAdjustPanel : MonoBehaviour
{
    /// <summary>調整対象1件。設定への読み書きは呼び出し側のデリゲートに委ねる（設定クラスが非公開のため）</summary>
    public class Target
    {
        /// <summary>一覧に出す表示名</summary>
        public string label;
        /// <summary>位置(m)の取得／設定</summary>
        public Func<Vector3> getPos;
        public Action<Vector3> setPos;
        /// <summary>角度(度)の取得／設定</summary>
        public Func<Vector3> getRot;
        public Action<Vector3> setRot;
        /// <summary>値変更後にゴーストを再配置する</summary>
        public Action apply;
        /// <summary>
        /// 画面クリックで対象を切り替えるための当たり判定用オブジェクト（ゴースト／削除範囲の球）。
        /// これらはコライダを持たないため、パネル側でレンダラ境界にレイを当てて判定する
        /// </summary>
        public GameObject hitObject;
        /// <summary>原点軸マーカー（hitObject配下の"OriginAxes"）。選択中の目印として表示を切り替える</summary>
        public GameObject axes;
        /// <summary>軸マーカーの探索済みフラグ（毎フレームFindしないため）</summary>
        public bool axesResolved;
        /// <summary>この対象を駆動するタグ名（表示用。設定値の文字列をそのまま持つ）</summary>
        public string tagName;
        /// <summary>タグの現在値を返す（表示用。nullならタグ行を出さない）</summary>
        public Func<int> getTagValue;
    }

    private static readonly List<Target> targets = new();
    private static bool isOpen;

    /// <summary>位置の刻み(mm)。細かい値はテキスト欄へ直接入力する</summary>
    private const float STEP_MM = 10f;
    /// <summary>角度の刻み(度)</summary>
    private const float STEP_DEG = 1f;
    /// <summary>ドラッグ感度（1ピクセルあたり mm または 度）</summary>
    private const float DRAG_PER_PIXEL_MM = 1f;
    private const float DRAG_PER_PIXEL_DEG = 0.5f;

    /// <summary>選択中の対象。Fキーのフォーカスから参照するためstatic</summary>
    private static int index;

    private static readonly string[] AxisNames = { "X", "Y", "Z", "RX", "RY", "RZ" };
    private static readonly string[] Units = { "mm", "mm", "mm", "°", "°", "°" };

    // 画面
    private const string CanvasName = "WorkAdjustPanelCanvas";
    private const string WindowKey = "WorkAdjustPanel";
    private const float Width = 440f;
    private const float Pad = 8f;
    private const float RowH = 28f;
    private const float TitleTextX = 28f;
    private GameObject canvasGo;
    private RectTransform panel;
    private RectTransform body;
    private RectTransform collapseIcon;
    private TMP_Text titleText;
    private TMP_Text countText;
    private TMP_Text targetText;
    private TMP_Text tagText;
    private TMP_Text tagValueText;
    private TMP_Text emptyText;
    private TMP_Text noteText;
    private RectTransform contents;
    private readonly TMP_InputField[] inputs = new TMP_InputField[6];
    private readonly GameObject[] axisRows = new GameObject[6];
    private bool collapsed;
    private float expandedHeight = 300f;
    private int shownIndex = -1;
    private int shownCount = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        var go = new GameObject("WorkAdjustPanel");
        DontDestroyOnLoad(go);
        go.AddComponent<WorkAdjustPanel>();
    }

    /// <summary>調整対象を登録する（ロード時に呼ぶ）</summary>
    public static void Register(Target target)
    {
        if ((target == null) || (target.getPos == null) || (target.setPos == null))
        {
            return;
        }
        targets.Add(target);
    }

    /// <summary>再ロード時に登録を消す（機番構成が変わっても古い対象が残らないように）</summary>
    public static void Clear()
    {
        targets.Clear();
        index = 0;
    }

    /// <summary>
    /// 調整パネルで選択中の対象の位置を返す（Fキーのフォーカス用）。
    /// 通常オブジェクトが未選択のときに、調整中の対象へ寄れるようにする。
    /// パネルを閉じているときや対象が無いときは false。
    /// </summary>
    /// <param name="pos">選択中の対象の位置（ワールド）</param>
    /// <returns>取得できたか</returns>
    public static bool TryGetSelectedPosition(out Vector3 pos)
    {
        pos = Vector3.zero;
        if (!isOpen || (targets.Count == 0))
        {
            return false;
        }
        var obj = targets[Mathf.Clamp(index, 0, targets.Count - 1)].hitObject;
        if (obj == null)
        {
            return false;
        }
        pos = obj.transform.position;
        return true;
    }

    private void Update()
    {
        var kb = UnityEngine.InputSystem.Keyboard.current;
        // 入力欄に文字を打っている間は F9 で開閉しない（ほかのショートカットと同じ）
        if ((kb != null) && kb.f9Key.wasPressedThisFrame && !KmxWindows.IsTyping())
        {
            isOpen = !isOpen;
        }
        // パネル操作中はキーを押しっぱなしにできないため、確認表示（Ctrl+Shift相当）を維持する
        BacketPathOverlay.ForceShow = isOpen;
        UpdatePanel();
        if (isOpen)
        {
            PickTargetByClick();
        }
        UpdateAxesVisibility();
    }

    /// <summary>
    /// 原点軸マーカーの表示を切り替える。
    /// パネルを開いている間は「選択中の対象だけ」に出して選択状態が分かるようにし、
    /// 閉じているとき（Ctrl+Shiftの確認表示）は全対象に出して原点位置を見比べられるようにする。
    /// </summary>
    private void UpdateAxesVisibility()
    {
        for (var i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (!t.axesResolved)
            {
                t.axesResolved = true;
                if (t.hitObject != null)
                {
                    var found = t.hitObject.transform.Find("OriginAxes");
                    t.axes = (found != null) ? found.gameObject : null;
                }
            }
            if (t.axes == null)
            {
                continue;
            }
            var show = !isOpen || (i == index);
            if (t.axes.activeSelf != show)
            {
                t.axes.SetActive(show);
            }
        }
    }

    /// <summary>
    /// 画面クリックで調整対象を切り替える。表示中のゴースト／削除範囲の球にレイを当て、
    /// 最も近いものを選ぶ。表示オブジェクトはコライダを持たないためレンダラ境界で判定する。
    /// </summary>
    private void PickTargetByClick()
    {
        var mouse = UnityEngine.InputSystem.Mouse.current;
        if ((mouse == null) || !mouse.leftButton.wasPressedThisFrame)
        {
            return;
        }
        // パネル（ほかのメニューも含む）の上のクリックは操作なので対象を切り替えない
        if (KmxWindows.IsPointerOverUI())
        {
            return;
        }
        var cam = Camera.main;
        if (cam == null)
        {
            return;
        }
        var ray = cam.ScreenPointToRay(mouse.position.ReadValue());
        var best = -1;
        var bestDist = float.MaxValue;
        for (var i = 0; i < targets.Count; i++)
        {
            var obj = targets[i].hitObject;
            if ((obj == null) || !obj.activeInHierarchy)
            {
                continue;
            }
            foreach (var rend in obj.GetComponentsInChildren<Renderer>())
            {
                if ((rend is LineRenderer) || !rend.enabled)
                {
                    // 原点マーカーの軸線は当たり判定に含めない
                    continue;
                }
                if (rend.bounds.IntersectRay(ray, out var dist) && (dist < bestDist))
                {
                    bestDist = dist;
                    best = i;
                }
            }
        }
        if (best >= 0)
        {
            index = best;
        }
    }

    private void OnDisable()
    {
        BacketPathOverlay.ForceShow = false;
    }

    #region 値の読み書き
    /// <summary>選んでいる対象の値（位置 mm・角度 度）</summary>
    private static float[] Values(Target t)
    {
        var pos = t.getPos();
        var rot = (t.getRot != null) ? t.getRot() : Vector3.zero;
        return new[] { pos.x * 1000f, pos.y * 1000f, pos.z * 1000f, rot.x, rot.y, rot.z };
    }

    /// <summary>値を 1 つ変えて、ゴーストを置き直す</summary>
    private static void SetValue(int axis, float v)
    {
        if ((targets.Count == 0) || (axis < 0) || (axis >= 6))
        {
            return;
        }
        var t = targets[Mathf.Clamp(index, 0, targets.Count - 1)];
        var values = Values(t);
        values[axis] = v;
        t.setPos(new Vector3(values[0] / 1000f, values[1] / 1000f, values[2] / 1000f));
        t.setRot?.Invoke(new Vector3(values[3], values[4], values[5]));
        t.apply?.Invoke();
    }

    private static float GetValue(int axis)
    {
        if (targets.Count == 0)
        {
            return 0f;
        }
        return Values(targets[Mathf.Clamp(index, 0, targets.Count - 1)])[axis];
    }

    private static string Format(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    #endregion

    #region 画面
    /// <summary>
    /// 開閉と中身を合わせる（毎フレーム）
    /// </summary>
    private void UpdatePanel()
    {
        if (!isOpen)
        {
            if ((panel != null) && panel.gameObject.activeSelf)
            {
                KmxWindows.SavePosition(panel, WindowKey);
                panel.gameObject.SetActive(false);
            }
            return;
        }
        if (canvasGo == null)
        {
            Build();
        }
        if (!panel.gameObject.activeSelf)
        {
            panel.gameObject.SetActive(true);
            if (!KmxWindows.RestorePosition(panel, WindowKey))
            {
                KmxPanelLayout.PlaceWithoutOverlap(panel);
            }
            KmxWindows.BringToFront(panel);
            shownIndex = -1;
        }
        Refresh();
    }

    /// <summary>
    /// 表示を今の対象・値に合わせる（入力中の欄は書き換えない）
    /// </summary>
    private void Refresh()
    {
        var hasTargets = targets.Count > 0;
        emptyText.gameObject.SetActive(!hasTargets);
        contents.gameObject.SetActive(hasTargets);
        if (!hasTargets)
        {
            if (shownCount != 0)
            {
                shownCount = 0;
                Layout();
            }
            return;
        }
        index = Mathf.Clamp(index, 0, targets.Count - 1);
        var t = targets[index];
        if ((shownIndex != index) || (shownCount != targets.Count))
        {
            shownIndex = index;
            shownCount = targets.Count;
            countText.text = $"{index + 1} / {targets.Count}";
            targetText.text = t.label;
            var hasTag = !string.IsNullOrEmpty(t.tagName);
            tagText.gameObject.SetActive(hasTag);
            tagValueText.gameObject.SetActive(hasTag && (t.getTagValue != null));
            tagText.text = hasTag ? $"{Lang.T("タグ")}  {t.tagName}" : "";
            for (var i = 3; i < 6; i++)
            {
                axisRows[i].SetActive(t.getRot != null);
            }
            Layout();
        }
        if (tagValueText.gameObject.activeSelf)
        {
            // どのタグで動く設定なのかと、その現在値を出す（「位置は合っているのに動かない」ときにタグ側の問題かを切り分ける）
            var on = t.getTagValue() != 0;
            tagValueText.text = on ? "ON" : "OFF";
            tagValueText.color = on ? new Color(0.35f, 0.7f, 1f) : new Color(1f, 0.45f, 0.45f);
        }
        var values = Values(t);
        for (var i = 0; i < 6; i++)
        {
            if ((inputs[i] != null) && !inputs[i].isFocused)
            {
                var s = Format(values[i]);
                if (inputs[i].text != s)
                {
                    inputs[i].SetTextWithoutNotify(s);
                }
            }
        }
    }

    /// <summary>
    /// 行を上から詰めて並べ、パネルの高さを決める（タグの行・角度の行は対象によって出し入れする）
    /// </summary>
    private void Layout()
    {
        var y = -KmxUiStyle.MenuTitleHeight - 6f;
        if (targets.Count == 0)
        {
            emptyText.rectTransform.anchoredPosition = new Vector2(Pad, y);
            var h = emptyText.GetPreferredValues(emptyText.text, Width - Pad * 2, 0f).y;
            emptyText.rectTransform.sizeDelta = new Vector2(Width - Pad * 2, h);
            y -= h + Pad;
        }
        else
        {
            // 対象の切り替えの行・対象の名前は contents の中で固定。タグの行から下を詰める
            var cy = -RowH * 2f;
            if (tagText.gameObject.activeSelf)
            {
                tagText.rectTransform.anchoredPosition = new Vector2(Pad, cy);
                tagValueText.rectTransform.anchoredPosition = new Vector2(Width - Pad - 50f, cy);
                cy -= RowH;
            }
            cy -= 4f;
            for (var i = 0; i < 6; i++)
            {
                if (!axisRows[i].activeSelf)
                {
                    continue;
                }
                ((RectTransform)axisRows[i].transform).anchoredPosition = new Vector2(0f, cy);
                cy -= RowH;
            }
            cy -= 6f;
            var buttons = contents.Find("Buttons") as RectTransform;
            buttons.anchoredPosition = new Vector2(0f, cy);
            cy -= RowH + 4f;
            noteText.rectTransform.anchoredPosition = new Vector2(Pad, cy);
            var nh = noteText.GetPreferredValues(noteText.text, Width - Pad * 2, 0f).y;
            noteText.rectTransform.sizeDelta = new Vector2(Width - Pad * 2, nh);
            cy -= nh;
            contents.anchoredPosition = new Vector2(0f, y);
            y += cy - Pad;
        }
        expandedHeight = -y;
        ApplyCollapsed();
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
            ? new Vector2(Mathf.Ceil(TitleTextX + titleText.preferredWidth + 10f + KmxUiStyle.CloseButtonWidth), KmxUiStyle.MenuTitleHeight)
            : new Vector2(Width, expandedHeight);
    }

    private void Build()
    {
        foreach (var c in FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if ((c != null) && (c.gameObject.name == CanvasName))
            {
                Destroy(c.gameObject);
            }
        }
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
        panel.anchoredPosition = new Vector2(20f, -60f);
        panel.sizeDelta = new Vector2(Width, 300f);
        panel.GetComponent<Image>().color = KmxUiStyle.PanelBackground;

        // タイトルバー（ドラッグで移動・▼で最小化・×で閉じる）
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
        collapse.targetGraphic.color = new Color(1f, 1f, 1f, 0f);
        var collapseLabel = collapse.GetComponentInChildren<TMP_Text>(true);
        collapseLabel.fontSize = 16;
        collapseIcon = collapseLabel.rectTransform;
        collapseIcon.anchorMin = new Vector2(0.5f, 0.5f);
        collapseIcon.anchorMax = new Vector2(0.5f, 0.5f);
        collapseIcon.pivot = new Vector2(0.5f, 0.5f);
        collapseIcon.anchoredPosition = Vector2.zero;
        titleText = KmxUiStyle.AddText(title, "TitleText", new Vector2(TitleTextX, 0f), new Vector2(Width - TitleTextX - KmxUiStyle.CloseButtonWidth - 8f, KmxUiStyle.MenuTitleHeight),
            Lang.T("ワーク位置調整 (F9)"), TextAlignmentOptions.MidlineLeft);
        titleText.fontSize = KmxUiStyle.TitleFontSize;
        var close = KmxUiStyle.AddButton(title, "CloseButton", Vector2.zero, new Vector2(KmxUiStyle.CloseButtonWidth, KmxUiStyle.MenuTitleHeight), KmxUiStyle.CloseGlyph, () => isOpen = false);
        var closeRt = (RectTransform)close.transform;
        closeRt.anchorMin = new Vector2(1f, 0.5f);
        closeRt.anchorMax = new Vector2(1f, 0.5f);
        closeRt.pivot = new Vector2(1f, 0.5f);
        closeRt.anchoredPosition = new Vector2(-2f, 0f);
        close.transition = Selectable.Transition.None;
        close.targetGraphic.color = new Color(1f, 1f, 1f, 0f);
        close.GetComponentInChildren<TMP_Text>(true).fontSize = 22;

        // 本文
        body = NewRect("Body", panel, Vector2.zero, new Vector2(Width, 0f));
        emptyText = KmxUiStyle.AddText(body, "Empty", new Vector2(Pad, -KmxUiStyle.MenuTitleHeight - 6f), new Vector2(Width - Pad * 2, 40f),
            Lang.T("調整できる対象がありません。\n生成位置は「設計位置を使用」がOFFの設定のみ対象です。"), TextAlignmentOptions.TopLeft);
        emptyText.textWrappingMode = TextWrappingModes.Normal;
        contents = NewRect("Contents", body, new Vector2(0f, -KmxUiStyle.MenuTitleHeight - 6f), new Vector2(Width, 0f));

        // 対象の切り替え（＜ n/m ＞）と対象の名前
        KmxUiStyle.AddButton(contents, "Prev", new Vector2(Pad, 0f), new Vector2(34f, RowH - 4f), "＜", () => Step(-1));
        countText = KmxUiStyle.AddText(contents, "Count", new Vector2(Pad + 38f, 0f), new Vector2(70f, RowH - 4f), "", TextAlignmentOptions.Center);
        KmxUiStyle.AddButton(contents, "Next", new Vector2(Pad + 112f, 0f), new Vector2(34f, RowH - 4f), "＞", () => Step(1));
        targetText = KmxUiStyle.AddText(contents, "Target", new Vector2(Pad, -RowH), new Vector2(Width - Pad * 2, RowH - 4f), "", TextAlignmentOptions.MidlineLeft);
        targetText.fontStyle = FontStyles.Bold;
        tagText = KmxUiStyle.AddText(contents, "Tag", new Vector2(Pad, -RowH * 2f), new Vector2(Width - Pad * 2 - 60f, RowH - 4f), "", TextAlignmentOptions.MidlineLeft);
        tagValueText = KmxUiStyle.AddText(contents, "TagValue", new Vector2(Width - Pad - 50f, -RowH * 2f), new Vector2(50f, RowH - 4f), "", TextAlignmentOptions.MidlineRight);
        tagValueText.fontStyle = FontStyles.Bold;

        // X〜RZ の行（名前を左右にドラッグ・＜＞で刻み・欄へ直接入力）
        for (var i = 0; i < 6; i++)
        {
            var axis = i;
            var row = NewRect("Row" + AxisNames[i], contents, Vector2.zero, new Vector2(Width, RowH));
            axisRows[i] = row.gameObject;
            var label = KmxUiStyle.AddText(row, "Name", new Vector2(Pad, 0f), new Vector2(44f, RowH - 4f), "↔ " + AxisNames[i], TextAlignmentOptions.MidlineLeft);
            label.color = new Color(0.45f, 0.65f, 0.95f);
            label.raycastTarget = true;
            var scrub = label.gameObject.AddComponent<ScrubLabel>();
            scrub.axis = axis;
            var step = (i < 3) ? STEP_MM : STEP_DEG;
            KmxUiStyle.AddButton(row, "Minus", new Vector2(Pad + 56f, 0f), new Vector2(34f, RowH - 4f), "＜", () => SetValue(axis, GetValue(axis) - step));
            var input = KmxUiStyle.AddInputField(row, "Input", new Vector2(Pad + 94f, 0f), new Vector2(150f, RowH - 4f), "0");
            input.contentType = TMP_InputField.ContentType.DecimalNumber;
            input.onValueChanged.AddListener(text =>
            {
                // 入力の途中（「-」「1.」）は値にしない。数として読めた時だけ、すぐ見た目へ反映する
                if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                {
                    SetValue(axis, v);
                }
            });
            input.onEndEdit.AddListener(_ => input.SetTextWithoutNotify(Format(GetValue(axis))));
            inputs[i] = input;
            KmxUiStyle.AddButton(row, "Plus", new Vector2(Pad + 248f, 0f), new Vector2(34f, RowH - 4f), "＞", () => SetValue(axis, GetValue(axis) + step));
            var unit = KmxUiStyle.AddText(row, "Unit", new Vector2(Pad + 288f, 0f), new Vector2(40f, RowH - 4f), Units[i], TextAlignmentOptions.MidlineLeft);
            unit.fontSize = KmxUiStyle.SmallFontSize;
        }

        // 値をコピー・0 に戻す
        var buttons = NewRect("Buttons", contents, Vector2.zero, new Vector2(Width, RowH));
        KmxUiStyle.AddButton(buttons, "Copy", new Vector2(Pad, 0f), new Vector2(150f, RowH - 4f), Lang.T("値をコピー"), CopyValues);
        KmxUiStyle.AddButton(buttons, "Reset", new Vector2(Pad + 156f, 0f), new Vector2(150f, RowH - 4f), Lang.T("0 に戻す"), ResetValues);
        noteText = KmxUiStyle.AddText(contents, "Note", Vector2.zero, new Vector2(Width - Pad * 2, 20f),
            Lang.T("軸名(青)を左右ドラッグで連続調整（Shift=×10 / Ctrl=×0.1）。＜＞は10mm・1°刻み。"
                + "欄へ直接入力も可。値はKMXTool側へ転記してください（KMXの変更は保存されません）"),
            TextAlignmentOptions.TopLeft);
        noteText.fontSize = KmxUiStyle.SmallFontSize;
        noteText.color = KmxUiStyle.Placeholder;
        noteText.textWrappingMode = TextWrappingModes.Normal;

        KmxPanelLayout.Register(panel);
        // 窓として登録する（クリックで前面に・Esc で閉じる）
        KmxWindows.Register(panel, WindowKey, () => isOpen = false);
        panel.gameObject.SetActive(false);
        shownCount = -1;
    }

    private static RectTransform NewRect(string name, RectTransform parent, Vector2 pos, Vector2 size)
    {
        var rt = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        return rt;
    }

    private void Step(int dir)
    {
        if (targets.Count == 0)
        {
            return;
        }
        index = (index + dir + targets.Count) % targets.Count;
    }

    private static void CopyValues()
    {
        if (targets.Count == 0)
        {
            return;
        }
        // KMXTool の入力欄へ貼る用。位置mm・角度度の順
        var values = Values(targets[Mathf.Clamp(index, 0, targets.Count - 1)]);
        GUIUtility.systemCopyBuffer = string.Join(", ", Array.ConvertAll(values, Format));
    }

    private static void ResetValues()
    {
        if (targets.Count == 0)
        {
            return;
        }
        var t = targets[Mathf.Clamp(index, 0, targets.Count - 1)];
        t.setPos(Vector3.zero);
        t.setRot?.Invoke(Vector3.zero);
        t.apply?.Invoke();
    }

    /// <summary>
    /// 軸の名前を左右にドラッグして値を変える（Unity Inspector と同じ操作。Shift=×10・Ctrl=×0.1）
    /// </summary>
    private class ScrubLabel : MonoBehaviour, IBeginDragHandler, IDragHandler
    {
        public int axis;
        private float start;
        private float moved;

        public void OnBeginDrag(PointerEventData e)
        {
            start = GetValue(axis);
            moved = 0f;
        }

        public void OnDrag(PointerEventData e)
        {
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
            moved += e.delta.x * ((axis < 3) ? DRAG_PER_PIXEL_MM : DRAG_PER_PIXEL_DEG) * scale;
            SetValue(axis, start + moved);
        }
    }
    #endregion
}
