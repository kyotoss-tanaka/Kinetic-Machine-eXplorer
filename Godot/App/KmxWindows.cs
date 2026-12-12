using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;

namespace Kmx.App
{
    /// <summary>
    /// 画面上のパネル（窓）の共通の振る舞い（KMX の KmxWindows・KmxWindowsDriver・KmxPanelLayout の写し）。
    /// - 押した所の窓を前面に出す
    /// - Esc で前面の窓を閉じる（文字を打っている時は除く）
    /// - 窓の位置を覚える（キーは KMX と同じ "kmx.window." + 窓の名前、値は "x,y"＝左上基準の anchoredPosition。
    ///   KMX は PlayerPrefs、ここは Godot の user:// の設定ファイル）
    /// - Tab / Shift+Tab で、窓の中の入力欄を移る
    /// - 開いた時に、表示中の他のパネルと重なっていれば重ならない所へ移す（KmxPanelLayout）
    /// 座標は KMX の左上基準の anchoredPosition（x 右向き・y 上向きで 0 以下）と、Godot の位置（y 下向き）を y の符号で行き来する
    /// </summary>
    public static class KmxWindows
    {
        public sealed class Window
        {
            public Control root;
            public string key;
            public Action close;
            public int order;
        }

        const int OrderMin = 2000, OrderMax = 2900;
        static readonly List<Window> windows = new();
        static int counter = OrderMin;

        public static IReadOnlyList<Window> All => windows;

        public static Window Register(Control root, string key, Action close)
        {
            windows.RemoveAll(d => !GodotObject.IsInstanceValid(d.root) || d.root == root);
            var w = new Window { root = root, key = key, close = close, order = NextOrder() };
            windows.Add(w);
            Apply(w);
            return w;
        }

        public static void Unregister(Control root) => windows.RemoveAll(d => !GodotObject.IsInstanceValid(d.root) || d.root == root);

        /// <summary>その物を含む窓（入れ子なら内側。無ければ null）</summary>
        public static Window Find(Node n)
        {
            Window best = null;
            foreach (var w in windows)
            {
                if (GodotObject.IsInstanceValid(w.root) && (n == w.root || w.root.IsAncestorOf(n))
                    && (best == null || best.root.IsAncestorOf(w.root)))
                {
                    best = w;
                }
            }
            return best;
        }

        public static void BringToFront(Window w)
        {
            if (w == null || !GodotObject.IsInstanceValid(w.root)) return;
            if (windows.Count > 0 && w.order == windows.Max(d => d.order)) return;
            w.order = NextOrder();
            Apply(w);
        }

        public static Window Topmost()
        {
            Window best = null;
            foreach (var w in windows)
            {
                if (GodotObject.IsInstanceValid(w.root) && w.root.IsVisibleInTree() && (best == null || w.order > best.order)) best = w;
            }
            return best;
        }

        static int NextOrder()
        {
            counter++;
            if (counter > OrderMax)
            {
                counter = OrderMin;
                foreach (var w in windows.Where(d => GodotObject.IsInstanceValid(d.root)).OrderBy(d => d.order))
                {
                    w.order = ++counter;
                    Apply(w);
                }
                counter++;
            }
            return counter;
        }

        /// <summary>重なり順を当てる（KMX は入れ子の Canvas の sortingOrder。ここは同じ親の中の描く順）</summary>
        static void Apply(Window w)
        {
            if (!GodotObject.IsInstanceValid(w.root)) return;
            w.root.ZIndex = 0;
            // 同じ親の中で order の順に並べ直す（後ろほど前に描く）
            var parent = w.root.GetParent();
            if (parent == null) return;
            foreach (var x in windows.Where(d => GodotObject.IsInstanceValid(d.root) && d.root.GetParent() == parent).OrderBy(d => d.order))
            {
                parent.MoveChild(x.root, parent.GetChildCount() - 1);
            }
        }

        // ───────── 位置 ─────────

        const string PrefsFile = "user://kmx_prefs.cfg";
        const string PrefsSection = "PlayerPrefs";
        static ConfigFile _prefs;

        static ConfigFile Prefs
        {
            get
            {
                if (_prefs != null) return _prefs;
                _prefs = new ConfigFile();
                _prefs.Load(PrefsFile);   // 無ければ空のまま
                return _prefs;
            }
        }

        static string PrefKey(string key) => "kmx.window." + key;

        /// <summary>覚えている位置に置く（覚えていなければ false。画面の外に出る時は内側へ寄せる）</summary>
        public static bool RestorePosition(Control root, string key)
        {
            if (root == null || string.IsNullOrEmpty(key)) return false;
            var s = (string)Prefs.GetValue(PrefsSection, PrefKey(key), "");
            var parts = s.Split(',');
            if (parts.Length != 2
                || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                return false;
            }
            SetAnchored(root, ClampToScreen(root, new Vector2(x, y)));
            return true;
        }

        public static void SavePosition(Control root, string key)
        {
            if (root == null || string.IsNullOrEmpty(key)) return;
            var p = Anchored(root);
            Prefs.SetValue(PrefsSection, PrefKey(key),
                p.X.ToString("0.#", CultureInfo.InvariantCulture) + "," + p.Y.ToString("0.#", CultureInfo.InvariantCulture));
            Prefs.Save(PrefsFile);
        }

        /// <summary>窓が画面の外に出ないよう寄せた位置（左上基準の anchoredPosition）</summary>
        public static Vector2 ClampToScreen(Control root, Vector2 p)
        {
            var area = ScreenSize(root);
            var size = root.Size;
            p.X = Mathf.Clamp(p.X, 0f, Mathf.Max(0f, area.X - size.X));
            p.Y = Mathf.Clamp(p.Y, -Mathf.Max(0f, area.Y - size.Y), 0f);
            return p;
        }

        /// <summary>KMX の anchoredPosition（左上基準・y は上向き）</summary>
        public static Vector2 Anchored(Control c) => new(c.Position.X, -c.Position.Y);
        public static void SetAnchored(Control c, Vector2 p) => c.Position = new Vector2(p.X, -p.Y);

        public static Vector2 ScreenSize(Node n) => n.GetViewport()?.GetVisibleRect().Size ?? Vector2.Zero;

        // ───────── 入力（KmxWindowsDriver） ─────────

        /// <summary>入力欄に文字を打っているか</summary>
        public static bool IsTyping(Viewport vp) => vp?.GuiGetFocusOwner() is LineEdit { Editable: true };

        /// <summary>
        /// 毎回の入力（AppMain の _Input から呼ぶ）。押した所の窓を前面へ・Esc で前面の窓を閉じる・Tab で入力欄を移る。
        /// 扱った時は true（Tab だけ。押した所の窓を前へ出すのは、押した物の処理を止めない）
        /// </summary>
        public static bool HandleInput(InputEvent e, Viewport vp)
        {
            if (e is InputEventMouseButton { Pressed: true } mb
                && (mb.ButtonIndex == MouseButton.Left || mb.ButtonIndex == MouseButton.Right || mb.ButtonIndex == MouseButton.Middle))
            {
                FocusWindowUnder(mb.Position);
                return false;
            }
            if (e is InputEventKey { Pressed: true, Echo: false } k)
            {
                if (k.Keycode == Key.Escape)
                {
                    CloseTopmost(vp);
                    return false;
                }
                if (k.Keycode == Key.Tab)
                {
                    return MoveFocus(vp, k.ShiftPressed ? -1 : 1);
                }
            }
            return false;
        }

        static void FocusWindowUnder(Vector2 position)
        {
            // 一番前に描いている窓のうち、押した所を含む物
            Window hit = null;
            foreach (var w in windows)
            {
                if (GodotObject.IsInstanceValid(w.root) && w.root.IsVisibleInTree() && KmxPanelLayout.VisualRect(w.root).HasPoint(position)
                    && (hit == null || w.order > hit.order))
                {
                    hit = w;
                }
            }
            if (hit != null) BringToFront(hit);
        }

        static void CloseTopmost(Viewport vp)
        {
            // 入力欄の Esc は入力の取り消し（入力欄の側で処理する）
            if (IsTyping(vp)) return;
            Topmost()?.close?.Invoke();
        }

        static bool MoveFocus(Viewport vp, int dir)
        {
            var current = vp?.GuiGetFocusOwner();
            if (current == null) return false;
            var w = Find(current);
            if (w == null) return false;
            var fields = new List<LineEdit>();
            Collect(w.root, fields);
            fields = fields.Where(f => f.Editable && f.IsVisibleInTree())
                .OrderBy(f => Mathf.Round(f.GlobalPosition.Y)).ThenBy(f => f.GlobalPosition.X).ToList();
            var i = fields.IndexOf(current as LineEdit);
            if (i < 0 || fields.Count < 2) return false;
            fields[(i + dir + fields.Count) % fields.Count].GrabFocus();
            return true;
        }

        static void Collect(Node n, List<LineEdit> list)
        {
            foreach (var c in n.GetChildren())
            {
                if (c is LineEdit le) list.Add(le);
                Collect(c, list);
            }
        }
    }

    /// <summary>
    /// パネルの自動配置（KMX の KmxPanelLayout の写し）。開いた時に表示中の他のパネルと重なっていれば、重ならない位置へ移す。
    /// 画面座標（左上原点・y 下向き）で、中身がパネル本体の外へはみ出す分も含めた見た目の範囲で比べる
    /// </summary>
    public static class KmxPanelLayout
    {
        const float Gap = 4f;
        static readonly List<Control> panels = new();

        public static void Register(Control panel)
        {
            if (panel != null && !panels.Contains(panel)) panels.Add(panel);
        }

        public static void Unregister(Control panel) => panels.Remove(panel);

        public static void PlaceWithoutOverlap(Control panel)
        {
            if (panel == null) return;
            panels.RemoveAll(d => !GodotObject.IsInstanceValid(d));
            var others = panels.Where(d => d != panel && d.IsVisibleInTree()).Select(VisualRect).ToList();
            var self = VisualRect(panel);
            if (!others.Any(d => Overlaps(d, self))) return;
            var candidates = new List<Vector2> { Vector2.Zero };
            foreach (var o in others)
            {
                candidates.Add(new Vector2(o.End.X + Gap, o.Position.Y));
                candidates.Add(new Vector2(o.Position.X, o.End.Y + Gap));
                candidates.Add(new Vector2(0f, o.End.Y + Gap));
            }
            var screen = KmxWindows.ScreenSize(panel);
            foreach (var c in candidates.OrderBy(d => d.Y).ThenBy(d => d.X))
            {
                var r = new Rect2(c, self.Size);
                if (r.End.X > screen.X || r.End.Y > screen.Y) continue;
                if (others.Any(d => Overlaps(d, r))) continue;
                MoveTo(panel, self, c);
                return;
            }
            MoveTo(panel, self, new Vector2(30f * others.Count, 30f * others.Count));
        }

        /// <summary>Unity の Rect.Overlaps（端が接するだけなら重ならない）</summary>
        static bool Overlaps(Rect2 a, Rect2 b) =>
            b.End.X > a.Position.X && b.Position.X < a.End.X && b.End.Y > a.Position.Y && b.Position.Y < a.End.Y;

        /// <summary>見た目の範囲（画面座標）。パネル本体と、その中の見えている物（本体の外へはみ出す分も）を合わせる</summary>
        public static Rect2 VisualRect(Control panel)
        {
            var r = panel.GetGlobalRect();
            if (panel is IVisualBounds vb) r = vb.VisualBounds;
            return r;
        }

        static void MoveTo(Control panel, Rect2 self, Vector2 topLeft)
        {
            panel.Position += topLeft - self.Position;
        }
    }

    /// <summary>見た目の範囲が本体の矩形と違うパネル（背景が中身に合わせて広がる物）</summary>
    public interface IVisualBounds
    {
        Rect2 VisualBounds { get; }
    }
}
