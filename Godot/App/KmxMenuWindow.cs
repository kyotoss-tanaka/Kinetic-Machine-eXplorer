using System;
using Godot;

namespace Kmx.App
{
    /// <summary>
    /// メニューのパネルの枠（KMX の CanvasMenuBaseScript の写し）。
    /// - 左上基準。タイトルバー（高さ 30・パネルの幅）、左に最小化の ▼（最小化中は右向き）、タイトルは左から 40、右端に閉じる ×
    /// - 背景はパネル本体と中身を覆う黒 60%、中身の下に余白 8
    /// - タイトルバーで押し始めた時だけドラッグで動かす（画面の外へは出さない）。タイトルバーのダブルクリックで最小化・展開
    /// - 開いた時は前に置いた位置へ（初めての時は他のパネルと重ならない所へ）、閉じた時・動かした時に位置を覚える
    /// 中身は Contents の下に、Prefab の Contents の左上を原点にして置く
    /// </summary>
    public partial class KmxMenuWindow : Control, IVisualBounds
    {
        /// <summary>位置を覚える名前（KMX は窓のスクリプトのクラス名）</summary>
        public readonly string WindowKey;
        public readonly string Title;
        /// <summary>中身の入れ物（Prefab の ...Contents。最小化で隠す）</summary>
        public readonly Control Contents;

        /// <summary>閉じた時（下のメニューのボタンの押下の色を戻す）</summary>
        public event Action Closed;

        KmxWindows.Window _window;
        bool _collapsed;
        Vector2 _expandedSize;
        Vector2 _lastScreen;

        // 押した物（0＝無し、1＝タイトルバー、2＝▼、3＝×）とドラッグ
        int _pressOn;
        bool _dragging;
        Vector2 _pressPos;
        double _lastClickTime = -1;
        const float DragThreshold = 10f;   // Unity の EventSystem の pixelDragThreshold の既定

        /// <param name="prefabSize">Prefab のパネルの大きさ（タイトルの帯 30 を含む）</param>
        /// <param name="contentsRect">Prefab の Contents の位置と大きさ（パネルの左上から。y は下向き）</param>
        public KmxMenuWindow(string windowKey, string title, Vector2 prefabSize, Rect2 contentsRect)
        {
            WindowKey = windowKey;
            Title = title;
            Name = windowKey;
            MouseFilter = MouseFilterEnum.Stop;
            Contents = new Control { Name = "Contents", Position = contentsRect.Position, Size = contentsRect.Size, MouseFilter = MouseFilterEnum.Ignore };
            AddChild(Contents);
            Size = ToActualSize(prefabSize);
        }

        /// <summary>タイトル（▼・文字・×）が収まる最小の幅</summary>
        float TitleMinWidth => 40f + KmxUiStyle.BodyFont.GetStringSize(Title, HorizontalAlignment.Left, -1, KmxUiStyle.TitleFontSize).X + 12f + KmxUiStyle.CloseButtonWidth;

        Vector2 ToActualSize(Vector2 contents) => new(Mathf.Max(contents.X, TitleMinWidth), contents.Y + KmxUiStyle.PanelPadding);

        /// <summary>
        /// 画面に置いた後に呼ぶ（Awake・初めの OnEnable・OnDisable の写し）。KMX はパネルを作った時に一度開いてすぐ閉じるので、
        /// その時に覚えた位置か、無ければ重ならない所に決めて、その位置を覚える
        /// </summary>
        public void Init()
        {
            Position = Vector2.Zero;
            KmxPanelLayout.Register(this);
            _window = KmxWindows.Register(this, WindowKey, Close);
            _lastScreen = KmxWindows.ScreenSize(this);
            if (!KmxWindows.RestorePosition(this, WindowKey)) KmxPanelLayout.PlaceWithoutOverlap(this);
            RenewPosition();
            KmxWindows.SavePosition(this, WindowKey);
            Visible = false;
        }

        public void Open()
        {
            if (Visible) return;
            Visible = true;
            if (!KmxWindows.RestorePosition(this, WindowKey)) KmxPanelLayout.PlaceWithoutOverlap(this);
            RenewPosition();
            KmxWindows.BringToFront(_window);
        }

        public void Close()
        {
            if (!Visible) return;
            KmxWindows.SavePosition(this, WindowKey);
            Visible = false;
            _pressOn = 0;
            _dragging = false;
            Closed?.Invoke();
        }

        public override void _ExitTree()
        {
            KmxPanelLayout.Unregister(this);
            KmxWindows.Unregister(this);
        }

        /// <summary>見た目の範囲：パネル本体と、表示中の中身（下に余白）を覆う範囲（UpdateBackground）</summary>
        public Rect2 VisualBounds
        {
            get
            {
                var r = BackgroundLocal();
                return new Rect2(GlobalPosition + r.Position, r.Size);
            }
        }

        Rect2 BackgroundLocal()
        {
            float xMin = 0, xMax = Size.X, yMin = 0, yMax = Size.Y;
            if (Contents.Visible)
            {
                xMin = Mathf.Min(xMin, Contents.Position.X);
                xMax = Mathf.Max(xMax, Contents.Position.X + Contents.Size.X);
                yMin = Mathf.Min(yMin, Contents.Position.Y);
                yMax = Mathf.Max(yMax, Contents.Position.Y + Contents.Size.Y + KmxUiStyle.PanelPadding);
            }
            return new Rect2(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        Rect2 TitleBarRect => new(0, 0, Size.X, KmxUiStyle.MenuTitleHeight);
        static Rect2 ExpandRect => new(0, 0, 30, 30);
        Rect2 CloseRect => new(Size.X - 2f - KmxUiStyle.CloseButtonWidth, 0, KmxUiStyle.CloseButtonWidth, KmxUiStyle.MenuTitleHeight);

        public override void _Draw()
        {
            DrawRect(BackgroundLocal(), KmxUiStyle.PanelBackground);
            DrawRect(TitleBarRect, KmxUiStyle.TitleBar);
            var font = KmxUiStyle.BodyFont;
            // ▼（24×24 を ▼ のボタンの真ん中に。最小化中は Z を +90°＝画面で反時計回りに回して右向き）
            var c = ExpandRect.GetCenter();
            DrawSetTransform(c, _collapsed ? -Mathf.Pi / 2f : 0f, Vector2.One);
            KmxUiStyle.DrawText(this, font, 16, KmxUiStyle.CollapseGlyph, new Rect2(-12, -12, 24, 24), HorizontalAlignment.Center, KmxUiStyle.Text);
            DrawSetTransform(Vector2.Zero, 0, Vector2.One);
            // タイトル（Prefab の ...Title：▼ のボタンの左上から右へ 40、幅 145・高さ 30）
            KmxUiStyle.DrawText(this, font, KmxUiStyle.TitleFontSize, Title, new Rect2(40, 0, 145, 30), HorizontalAlignment.Left, KmxUiStyle.Text);
            KmxUiStyle.DrawText(this, font, 22, KmxUiStyle.CloseGlyph, CloseRect, HorizontalAlignment.Center, KmxUiStyle.Text);
        }

        public override void _Process(double delta)
        {
            var screen = KmxWindows.ScreenSize(this);
            if (screen != _lastScreen)
            {
                RenewPosition();
                _lastScreen = screen;
            }
        }

        public override void _GuiInput(InputEvent e)
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb)
            {
                if (mb.Pressed)
                {
                    _pressPos = mb.GlobalPosition;
                    _dragging = false;
                    _pressOn = ExpandRect.HasPoint(mb.Position) ? 2 : CloseRect.HasPoint(mb.Position) ? 3 : TitleBarRect.HasPoint(mb.Position) ? 1 : 0;
                    AcceptEvent();
                }
                else
                {
                    if (_dragging)
                    {
                        if (_pressOn != 0) KmxWindows.SavePosition(this, WindowKey);
                    }
                    else
                    {
                        // ボタンは離した時に同じボタンの上ならクリック。タイトルバーは 0.3 秒以内の 2 回目で最小化・展開
                        var on = ExpandRect.HasPoint(mb.Position) ? 2 : CloseRect.HasPoint(mb.Position) ? 3 : TitleBarRect.HasPoint(mb.Position) ? 1 : 0;
                        if (on == _pressOn && on == 2) ToggleCollapse();
                        else if (on == _pressOn && on == 3) Close();
                        else if (on == _pressOn && on == 1)
                        {
                            var now = Time.GetTicksMsec() / 1000.0;
                            if (_lastClickTime >= 0 && now - _lastClickTime < 0.3)
                            {
                                ToggleCollapse();
                                _lastClickTime = -1;
                            }
                            else _lastClickTime = now;
                        }
                    }
                    _pressOn = 0;
                    _dragging = false;
                    AcceptEvent();
                }
            }
            else if (e is InputEventMouseButton)
            {
                // 右・中・ホイールも、窓の上では 3D の操作に渡さない（KMX のカメラは UI の上では動かない）
                AcceptEvent();
            }
            else if (e is InputEventMouseMotion mm && (mm.ButtonMask & MouseButtonMask.Left) != 0)
            {
                if (!_dragging && (mm.GlobalPosition - _pressPos).Length() >= DragThreshold) _dragging = true;
                // タイトルバー（▼・× を含む）で押し始めた時だけ動かす。Unity と同じく、動かし始めの閾値までの分は入れない
                if (_dragging && _pressOn != 0)
                {
                    var p = KmxWindows.Anchored(this);
                    RenewPosition(p.X + mm.Relative.X, p.Y - mm.Relative.Y);
                }
                AcceptEvent();
            }
        }

        void ToggleCollapse()
        {
            if (_collapsed)
            {
                Contents.Visible = true;
                Size = _expandedSize;
                _collapsed = false;
            }
            else
            {
                _expandedSize = Size;
                Contents.Visible = false;
                Size = new Vector2(TitleMinWidth, KmxUiStyle.MenuTitleHeight);
                _collapsed = true;
            }
            RenewPosition();
            QueueRedraw();
        }

        void RenewPosition()
        {
            var p = KmxWindows.Anchored(this);
            RenewPosition(p.X, p.Y);
        }

        /// <summary>位置を更新（左上基準の anchoredPosition。画面の外へは出さない）</summary>
        void RenewPosition(float x, float y)
        {
            var screen = KmxWindows.ScreenSize(this);
            if (x < 0) x = 0;
            else if (x > screen.X - Size.X) x = screen.X - Size.X;
            if (y > 0) y = 0;
            else if (y < -screen.Y + Size.Y) y = -screen.Y + Size.Y;
            KmxWindows.SetAnchored(this, new Vector2(x, y));
        }
    }
}
