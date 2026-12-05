using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// マウスを乗せて少し待つと出る説明（ツールチップ）。ボタンなどに付けて使う。
/// 表示は 1 つの共通の Canvas（読み込み中の画面より下・窓より上）にまとめて出す
/// </summary>
public class KmxTooltip : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler
{
    /// <summary>出す文字（言語の切り替えに合わせて、出す時に取り直す）</summary>
    public Func<string> text;

    private const float Delay = 0.5f;
    private const int SortingOrder = 31000;

    private static Canvas canvas;
    private static RectTransform box;
    private static TextMeshProUGUI label;
    private static KmxTooltip hovered;
    private static float enterTime;

    /// <summary>付ける（付け直したら文字だけ変える）</summary>
    public static KmxTooltip Attach(GameObject target, Func<string> text)
    {
        if (target == null)
        {
            return null;
        }
        var t = target.GetComponent<KmxTooltip>();
        if (t == null)
        {
            t = target.AddComponent<KmxTooltip>();
        }
        t.text = text;
        return t;
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        hovered = this;
        enterTime = Time.unscaledTime;
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (hovered == this)
        {
            hovered = null;
            Hide();
        }
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        // 押したら消す（押した後の画面の変化を隠さないように）
        hovered = null;
        Hide();
    }

    private void OnDisable()
    {
        if (hovered == this)
        {
            hovered = null;
            Hide();
        }
    }

    private void Update()
    {
        if ((hovered != this) || (Time.unscaledTime - enterTime < Delay))
        {
            return;
        }
        var s = text?.Invoke();
        if (string.IsNullOrEmpty(s))
        {
            return;
        }
        Show(s);
    }

    private static void Show(string s)
    {
        if (canvas == null)
        {
            Build();
        }
        if (label.text != s)
        {
            label.text = s;
        }
        var text = label.GetPreferredValues(s, 360f, 0f);
        text.x = Mathf.Min(text.x, 360f);
        label.rectTransform.sizeDelta = text;
        var size = text + new Vector2(16f, 8f);
        box.sizeDelta = size;
        var mouse = Mouse.current;
        var p = (mouse != null) ? mouse.position.ReadValue() : Vector2.zero;
        // マウスの右下に出す。画面の外に出る時は反対側へ
        var x = p.x + 14f;
        var y = p.y - 20f;
        if (x + size.x > Screen.width)
        {
            x = Mathf.Max(0f, p.x - size.x - 4f);
        }
        if (y - size.y < 0f)
        {
            y = p.y + size.y + 8f;
        }
        box.anchoredPosition = new Vector2(x, y);
        if (!box.gameObject.activeSelf)
        {
            box.gameObject.SetActive(true);
        }
    }

    private static void Hide()
    {
        if ((box != null) && box.gameObject.activeSelf)
        {
            box.gameObject.SetActive(false);
        }
    }

    private static void Build()
    {
        var go = new GameObject("KmxTooltipCanvas", typeof(Canvas), typeof(CanvasScaler));
        DontDestroyOnLoad(go);
        canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = SortingOrder;
        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.scaleFactor = 1f;
        box = new GameObject("Box", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        box.SetParent(go.transform, false);
        box.anchorMin = Vector2.zero;
        box.anchorMax = Vector2.zero;
        box.pivot = new Vector2(0f, 1f);
        var img = box.GetComponent<Image>();
        img.color = KmxUiStyle.DropdownList;
        img.raycastTarget = false;
        label = KmxUiStyle.AddText(box, "Text", new Vector2(8f, -4f), new Vector2(360f, 20f), "", TextAlignmentOptions.TopLeft);
        label.fontSize = KmxUiStyle.SmallFontSize;
        label.textWrappingMode = TextWrappingModes.Normal;
        label.overflowMode = TextOverflowModes.Overflow;
        label.rectTransform.anchorMin = new Vector2(0f, 1f);
        label.rectTransform.anchorMax = new Vector2(0f, 1f);
        box.gameObject.SetActive(false);
    }
}
