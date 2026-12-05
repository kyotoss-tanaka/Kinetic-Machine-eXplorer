using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 画面上のパネル（窓）の共通の振る舞いを、一般的なデスクトップアプリケーションに合わせる。
/// - クリックした窓を前面に出す（窓ごとに入れ子の Canvas を持たせ、sortingOrder を上げる）
/// - Esc で前面の窓を閉じる
/// - 窓の位置を覚える（次に開いた時・次に起動した時も同じ位置）
/// - Tab / Shift+Tab で、窓の中の入力欄を移る
/// 窓は Register で登録する（メニューのパネル・ROS の計画・モータ負荷・マニュアル操作・ワーク位置調整）。
/// 毎フレームの処理は KmxWindowsDriver が行う
/// </summary>
public static class KmxWindows
{
    /// <summary>登録した窓</summary>
    public class Window
    {
        public RectTransform root;
        /// <summary>位置を覚える時の名前（空なら覚えない）</summary>
        public string key;
        /// <summary>閉じる処理（Esc で呼ぶ）</summary>
        public Action close;
        public Canvas canvas;
        public int order;
    }

    /// <summary>
    /// 窓の重なり順の範囲。タッチの JOG 表示（1000）より上、ドロップダウンの一覧（30000）・ツールチップ・
    /// 読み込み中の画面（32000）より下
    /// </summary>
    private const int OrderMin = 2000;
    private const int OrderMax = 2900;

    private static readonly List<Window> windows = new();
    private static int counter = OrderMin;

    /// <summary>登録した窓（閉じている窓も含む）</summary>
    public static IReadOnlyList<Window> All => windows;

    /// <summary>
    /// 窓を登録する（入れ子の Canvas と、クリックを受ける GraphicRaycaster を付ける）
    /// </summary>
    public static Window Register(RectTransform root, string key, Action close)
    {
        if (root == null)
        {
            return null;
        }
        windows.RemoveAll(d => (d.root == null) || (d.root == root));
        var canvas = root.GetComponent<Canvas>();
        if (canvas == null)
        {
            canvas = root.gameObject.AddComponent<Canvas>();
        }
        if (root.GetComponent<GraphicRaycaster>() == null)
        {
            root.gameObject.AddComponent<GraphicRaycaster>();
        }
        var w = new Window { root = root, key = key, close = close, canvas = canvas, order = NextOrder() };
        windows.Add(w);
        Apply(w);
        KmxWindowsDriver.Ensure();
        return w;
    }

    /// <summary>登録を外す</summary>
    public static void Unregister(RectTransform root)
    {
        windows.RemoveAll(d => (d.root == null) || (d.root == root));
    }

    /// <summary>その物を含む窓（無ければ null）</summary>
    public static Window Find(Transform t)
    {
        if (t == null)
        {
            return null;
        }
        Window best = null;
        foreach (var w in windows)
        {
            // 窓の中に窓がある時（入れ子）は内側の窓
            if ((w.root != null) && t.IsChildOf(w.root) && ((best == null) || w.root.IsChildOf(best.root)))
            {
                best = w;
            }
        }
        return best;
    }

    /// <summary>窓を前面に出す</summary>
    public static void BringToFront(Window w)
    {
        if ((w == null) || (w.root == null))
        {
            return;
        }
        if ((windows.Count > 0) && (w.order == windows.Max(d => d.order)))
        {
            return;
        }
        w.order = NextOrder();
        Apply(w);
    }

    public static void BringToFront(RectTransform root)
    {
        BringToFront(windows.Find(d => d.root == root));
    }

    /// <summary>開いている窓のうち一番前の物（無ければ null）</summary>
    public static Window Topmost()
    {
        Window best = null;
        foreach (var w in windows)
        {
            if ((w.root != null) && w.root.gameObject.activeInHierarchy && ((best == null) || (w.order > best.order)))
            {
                best = w;
            }
        }
        return best;
    }

    private static int NextOrder()
    {
        counter++;
        if (counter > OrderMax)
        {
            // 番号が範囲を超えたら、今の順番のまま詰め直す
            counter = OrderMin;
            foreach (var w in windows.Where(d => d.root != null).OrderBy(d => d.order))
            {
                w.order = ++counter;
                Apply(w);
            }
            counter++;
        }
        return counter;
    }

    /// <summary>
    /// 入れ子の Canvas の重なり順を当てる（窓を開いた時に Unity が外すことがあるので、毎フレームでも呼ぶ）
    /// </summary>
    public static void Apply(Window w)
    {
        if ((w?.canvas == null) || !w.canvas.isActiveAndEnabled)
        {
            return;
        }
        if (!w.canvas.overrideSorting)
        {
            w.canvas.overrideSorting = true;
        }
        if (w.canvas.sortingOrder != w.order)
        {
            w.canvas.sortingOrder = w.order;
        }
    }

    #region 位置
    private static string PrefKey(string key) => "kmx.window." + key;

    /// <summary>
    /// 覚えている位置に置く（覚えていなければ false。画面の外に出る時は内側へ寄せる）。
    /// 窓は左上基準（アンカー・ピボットとも左上）、親は画面と同じ大きさの Canvas であること
    /// </summary>
    public static bool RestorePosition(RectTransform root, string key)
    {
        if ((root == null) || string.IsNullOrEmpty(key))
        {
            return false;
        }
        string s;
        try
        {
            s = PlayerPrefs.GetString(PrefKey(key), "");
        }
        catch
        {
            return false;
        }
        var parts = s.Split(',');
        if ((parts.Length != 2)
            || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            || !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
        {
            return false;
        }
        root.anchoredPosition = ClampToScreen(root, new Vector2(x, y));
        return true;
    }

    /// <summary>今の位置を覚える</summary>
    public static void SavePosition(RectTransform root, string key)
    {
        if ((root == null) || string.IsNullOrEmpty(key))
        {
            return;
        }
        var p = root.anchoredPosition;
        try
        {
            PlayerPrefs.SetString(PrefKey(key), p.x.ToString("0.#", CultureInfo.InvariantCulture) + "," + p.y.ToString("0.#", CultureInfo.InvariantCulture));
            PlayerPrefs.Save();
        }
        catch
        {
        }
    }

    /// <summary>窓が画面の外に出ないよう寄せた位置（左上基準）</summary>
    public static Vector2 ClampToScreen(RectTransform root, Vector2 p)
    {
        var area = root.parent as RectTransform;
        var w = (area != null) ? area.rect.width : Screen.width;
        var h = (area != null) ? area.rect.height : Screen.height;
        var size = root.rect.size;
        p.x = Mathf.Clamp(p.x, 0f, Mathf.Max(0f, w - size.x));
        p.y = Mathf.Clamp(p.y, -Mathf.Max(0f, h - size.y), 0f);
        return p;
    }
    #endregion

    #region 入力
    /// <summary>
    /// 入力欄（TMP_InputField / InputField / IMGUI のテキスト欄）に文字を打っているか。
    /// 打っている間はショートカット（R・F・Esc・F9 等）を動かさない
    /// </summary>
    public static bool IsTyping()
    {
        if (GUIUtility.keyboardControl != 0)
        {
            return true;
        }
        var es = EventSystem.current;
        var go = (es != null) ? es.currentSelectedGameObject : null;
        if (go == null)
        {
            return false;
        }
        var tmp = go.GetComponent<TMP_InputField>();
        if ((tmp != null) && tmp.isFocused)
        {
            return true;
        }
        var legacy = go.GetComponent<InputField>();
        return (legacy != null) && legacy.isFocused;
    }

    /// <summary>マウスがパネル・ボタンなどの UI の上にあるか（その時は 3D の操作をしない）</summary>
    public static bool IsPointerOverUI()
    {
        var es = EventSystem.current;
        return (es != null) && es.IsPointerOverGameObject();
    }
    #endregion
}
