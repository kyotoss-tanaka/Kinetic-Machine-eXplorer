using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// KmxWindows の毎フレームの処理（自分で起動する）。
/// - マウスのボタンを押した所の窓を前面に出す
/// - Esc で前面の窓を閉じる（文字を打っている時・ドロップダウンの一覧を開いている時は除く）
/// - Tab / Shift+Tab で、同じ窓の中の入力欄を上から順に移る
/// </summary>
public class KmxWindowsDriver : MonoBehaviour
{
    private static KmxWindowsDriver instance;
    private readonly List<RaycastResult> hits = new();

    public static void Ensure()
    {
        if (instance != null)
        {
            return;
        }
        var go = new GameObject(nameof(KmxWindowsDriver));
        DontDestroyOnLoad(go);
        instance = go.AddComponent<KmxWindowsDriver>();
    }

    private void Update()
    {
        foreach (var w in KmxWindows.All)
        {
            KmxWindows.Apply(w);
        }
        var mouse = Mouse.current;
        if ((mouse != null) && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame || mouse.middleButton.wasPressedThisFrame))
        {
            FocusWindowUnder(mouse.position.ReadValue());
        }
        var kb = Keyboard.current;
        if (kb == null)
        {
            return;
        }
        if (kb.escapeKey.wasPressedThisFrame)
        {
            CloseTopmost();
        }
        if (kb.tabKey.wasPressedThisFrame)
        {
            MoveFocus(kb.shiftKey.isPressed ? -1 : 1);
        }
    }

    /// <summary>
    /// 押した所の窓を前面に出す
    /// </summary>
    private void FocusWindowUnder(Vector2 position)
    {
        var es = EventSystem.current;
        if (es == null)
        {
            return;
        }
        hits.Clear();
        es.RaycastAll(new PointerEventData(es) { position = position }, hits);
        if (hits.Count == 0)
        {
            return;
        }
        var w = KmxWindows.Find(hits[0].gameObject.transform);
        if (w != null)
        {
            KmxWindows.BringToFront(w);
        }
    }

    /// <summary>
    /// 前面の窓を閉じる
    /// </summary>
    private void CloseTopmost()
    {
        if (KmxWindows.IsTyping())
        {
            // 入力欄の Esc は入力の取り消し（入力欄の側で処理する）
            return;
        }
        // ドロップダウンの一覧を開いている時は、一覧だけ閉じる（一覧の側で処理する）
        foreach (var d in FindObjectsByType<TMP_Dropdown>(FindObjectsSortMode.None))
        {
            if ((d != null) && d.IsExpanded)
            {
                return;
            }
        }
        var top = KmxWindows.Topmost();
        top?.close?.Invoke();
    }

    /// <summary>
    /// 同じ窓の中の、次（前）の入力欄へ移る（上から下・左から右の順）
    /// </summary>
    private void MoveFocus(int dir)
    {
        var es = EventSystem.current;
        var current = (es != null) ? es.currentSelectedGameObject : null;
        if (current == null)
        {
            return;
        }
        var w = KmxWindows.Find(current.transform);
        if (w == null)
        {
            return;
        }
        var fields = w.root.GetComponentsInChildren<Selectable>(false)
            .Where(d => d.IsInteractable() && ((d is TMP_InputField) || (d is InputField)))
            .OrderByDescending(d => Mathf.Round(d.transform.position.y))
            .ThenBy(d => d.transform.position.x)
            .ToList();
        var i = fields.FindIndex(d => d.gameObject == current);
        if ((i < 0) || (fields.Count < 2))
        {
            return;
        }
        var next = fields[(i + dir + fields.Count) % fields.Count];
        es.SetSelectedGameObject(next.gameObject);
        if (next is TMP_InputField tmp)
        {
            tmp.ActivateInputField();
        }
        else if (next is InputField legacy)
        {
            legacy.ActivateInputField();
        }
    }
}
