using System;
using Godot;

namespace Kmx.App
{
    /// <summary>
    /// Unity の Selectable（ColorTint）の写し。状態で色を掛ける：使えない＞押している＞選んでいる＞マウスが乗っている＞普段。
    /// 色は 0.1 秒で移る（ColorBlock.fadeDuration）。選んでいる＝最後に押した部品（他の所を押すと外れる）
    /// </summary>
    public abstract partial class KmxSelectable : Control
    {
        static KmxSelectable _selected;

        bool _interactable = true;
        protected bool PointerInside, PointerDown;
        Color _tint = KmxUiStyle.TintNormal, _from = KmxUiStyle.TintNormal, _to = KmxUiStyle.TintNormal;
        double _fadeT = 1;

        public bool Interactable
        {
            get => _interactable;
            set
            {
                if (_interactable == value) return;
                _interactable = value;
                if (!value) { PointerDown = false; if (_selected == this) _selected = null; }
                UpdateTint(true);
            }
        }

        /// <summary>今の色の掛け具合（描く時に色へ掛ける）</summary>
        protected Color Tint => _tint;

        public override void _Ready()
        {
            MouseFilter = MouseFilterEnum.Stop;
            MouseEntered += () => { PointerInside = true; UpdateTint(false); };
            MouseExited += () => { PointerInside = false; UpdateTint(false); };
            UpdateTint(true);
        }

        /// <summary>ColorBlock の normalColor・highlightedColor（メニューバーのボタンは開いている時に黄色へ変える）</summary>
        protected Color NormalColor = KmxUiStyle.TintNormal, HighlightedColor = KmxUiStyle.TintHighlighted;

        Color TargetTint()
        {
            if (!_interactable) return KmxUiStyle.TintDisabled;
            if (PointerDown) return KmxUiStyle.TintPressed;
            if (_selected == this) return KmxUiStyle.TintSelected;
            if (PointerInside) return HighlightedColor;
            return NormalColor;
        }

        protected void UpdateTint(bool instant)
        {
            var t = TargetTint();
            if (t == _to && !instant) return;
            _from = _tint;
            _to = t;
            _fadeT = instant ? 1 : 0;
            if (instant) _tint = t;
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            // 他の部品が選ばれた時に色を戻す
            if (_to != TargetTint()) UpdateTint(false);
            if (_fadeT < 1)
            {
                _fadeT = Math.Min(1, _fadeT + delta / KmxUiStyle.TintFadeSec);
                _tint = _from.Lerp(_to, (float)_fadeT);
                QueueRedraw();
            }
        }

        public override void _Input(InputEvent e)
        {
            // 他の所を押したら選びを外す（Unity の EventSystem は押した物が変わると選びを外す）
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mb && _selected == this
                && !GetGlobalRect().HasPoint(mb.Position))
            {
                _selected = null;
            }
        }

        public override void _GuiInput(InputEvent e)
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb)
            {
                if (mb.Pressed)
                {
                    // 使えない部品も押した所の物を受け止める（Unity は使えないボタンの上でも 3D の操作をしない）
                    if (!_interactable) { AcceptEvent(); return; }
                    PointerDown = true;
                    _selected = this;
                    UpdateTint(false);
                    OnPress(mb.Position);
                    AcceptEvent();
                }
                else if (PointerDown)
                {
                    PointerDown = false;
                    UpdateTint(false);
                    var inside = new Rect2(Vector2.Zero, Size).HasPoint(mb.Position);
                    OnRelease(mb.Position);
                    if (inside && _interactable) OnClick();
                    AcceptEvent();
                }
            }
            else if (e is InputEventMouseButton)
            {
                // 右・中・ホイールも 3D の操作に渡さない
                AcceptEvent();
            }
            else if (e is InputEventMouseMotion mm && PointerDown)
            {
                OnDrag(mm.Position);
                AcceptEvent();
            }
        }

        protected virtual void OnPress(Vector2 local) { }
        protected virtual void OnDrag(Vector2 local) { }
        protected virtual void OnRelease(Vector2 local) { }
        protected virtual void OnClick() { }
    }

    /// <summary>
    /// ボタン（KmxUiStyle.ApplyToParts の後の見た目：画像なしの平らな塗り・文字は白）
    /// </summary>
    public partial class KmxButton : KmxSelectable
    {
        public Color Fill = KmxUiStyle.Button;
        public string Label = "";
        public int FontSize = KmxUiStyle.BodyFontSize;
        public event Action Clicked;

        protected override void OnClick() => Clicked?.Invoke();

        public override void _Draw()
        {
            DrawRect(new Rect2(Vector2.Zero, Size), Fill * Tint);
            KmxUiStyle.DrawText(this, KmxUiStyle.BodyFont, FontSize, Label, new Rect2(Vector2.Zero, Size), HorizontalAlignment.Center, KmxUiStyle.Text);
        }
    }

    /// <summary>
    /// チェック（Unity の Toggle。四角は部品の左端・縦の真ん中に 24×24、印は 30×30 を四角の真ん中に。
    /// 文字は部品の横幅から 35 引いた幅で、真ん中から右へ 12.5 ずらした所。印は 0.1 秒で出る・消える）
    /// </summary>
    public partial class KmxToggle : KmxSelectable
    {
        bool _isOn;
        float _markAlpha;
        public string Label = "";
        public event Action<bool> ValueChanged;

        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (_isOn == value) return;
                _isOn = value;
                ValueChanged?.Invoke(value);
                QueueRedraw();
            }
        }

        protected override void OnClick() => IsOn = !IsOn;

        public override void _Process(double delta)
        {
            base._Process(delta);
            var target = _isOn ? 1f : 0f;
            if (_markAlpha != target)
            {
                _markAlpha = Mathf.MoveToward(_markAlpha, target, (float)(delta / KmxUiStyle.TintFadeSec));
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            var box = new Rect2(0, Size.Y / 2f - 12f, 24, 24);
            DrawRect(box, KmxUiStyle.CheckBox * Tint);
            if (_markAlpha > 0)
            {
                // Unity の組み込みの Checkmark の形（30×30 の中のレ点）
                var c = box.GetCenter();
                var o = c - new Vector2(15, 15);
                var col = KmxUiStyle.CheckMark;
                col.A *= _markAlpha;
                DrawPolyline(new[] { o + new Vector2(7.5f, 15.5f), o + new Vector2(12.5f, 20.5f), o + new Vector2(22.5f, 9.5f) }, col, 3.5f, true);
            }
            var w = Size.X - 35f;
            var cx = Size.X / 2f + 12.5f;
            KmxUiStyle.DrawText(this, KmxUiStyle.BodyFont, KmxUiStyle.BodyFontSize, Label,
                new Rect2(cx - w / 2f, 0, w, Size.Y), HorizontalAlignment.Center, KmxUiStyle.Text);
        }
    }

    /// <summary>
    /// スライダー（Unity の Slider：左→右。帯は高さの 25〜75%、塗りは左端から値の所まで、つまみは直径＝高さの白い丸。
    /// つまみが動く範囲は左右 10 ずつ内側。つまみを押した時はずれを保ち、他の所を押した時はそこへ飛ぶ）
    /// </summary>
    public partial class KmxSlider : KmxSelectable
    {
        float _value = 1;
        public float MinValue = 0, MaxValue = 5;
        float _grabOffset;
        public event Action<float> ValueChanged;

        public float Value
        {
            get => _value;
            set
            {
                var v = Mathf.Clamp(value, MinValue, MaxValue);
                if (_value == v) return;
                _value = v;
                ValueChanged?.Invoke(v);
                QueueRedraw();
            }
        }

        float Normalized => MaxValue > MinValue ? (_value - MinValue) / (MaxValue - MinValue) : 0f;
        float SlideLeft => 10f;
        float SlideWidth => Size.X - 20f;
        float HandleX => SlideLeft + SlideWidth * Normalized;

        protected override void OnPress(Vector2 local)
        {
            var r = Size.Y / 2f;
            _grabOffset = Mathf.Abs(local.X - HandleX) <= r ? local.X - HandleX : 0f;
            SetFrom(local);
        }

        protected override void OnDrag(Vector2 local) => SetFrom(local);

        void SetFrom(Vector2 local)
        {
            if (SlideWidth <= 0) return;
            var t = Mathf.Clamp((local.X - _grabOffset - SlideLeft) / SlideWidth, 0f, 1f);
            Value = MinValue + (MaxValue - MinValue) * t;
        }

        public override void _Draw()
        {
            var trackY = Size.Y * 0.25f;
            var trackH = Size.Y * 0.5f;
            DrawRect(new Rect2(0, trackY, Size.X, trackH), KmxUiStyle.SliderTrack);
            // 塗り：塗りの範囲（左右 5・10 内側）の左端から値の所まで、両側に 5 ずつ広げた物
            var fillAreaLeft = 5f;
            var fillAreaW = Size.X - 20f;
            DrawRect(new Rect2(fillAreaLeft - 5f, trackY, fillAreaW * Normalized + 10f, trackH), KmxUiStyle.SliderFill);
            DrawCircle(new Vector2(HandleX, Size.Y / 2f), Size.Y / 2f, Colors.White * Tint, true, -1, true);
        }
    }

    /// <summary>
    /// 1 行の入力欄（TMP_InputField の写し。ApplyToParts の後の見た目：背景は薄い白の平らな塗り、文字は白）。
    /// 押すと全部を選ぶ（onFocusSelectAll）。Esc は打つ前の文字に戻して入力をやめる
    /// </summary>
    public static class KmxInput
    {
        public static LineEdit Create(int fontSize, string placeholder)
        {
            var le = new LineEdit
            {
                SelectAllOnFocus = true,
                PlaceholderText = placeholder,
                CaretBlink = true,
                // TMP の caretBlinkRate 0.85（1 秒に 0.85 回。点いている・消えているが半分ずつ）
                CaretBlinkInterval = 0.5f / 0.85f,
                ContextMenuEnabled = false,
                FocusMode = Control.FocusModeEnum.Click,
            };
            foreach (var name in new[] { "normal", "focus", "read_only" })
            {
                var sb = new StyleBoxFlat { BgColor = name == "focus" ? new Color(0, 0, 0, 0) : KmxUiStyle.InputBackground };
                // 文字の範囲は左右 10 ずつ内側（Text Area の sizeDelta -20）
                sb.ContentMarginLeft = 10;
                sb.ContentMarginRight = 10;
                sb.ContentMarginTop = 0;
                sb.ContentMarginBottom = 0;
                le.AddThemeStyleboxOverride(name, sb);
            }
            le.AddThemeFontOverride("font", KmxUiStyle.BodyFont);
            le.AddThemeFontSizeOverride("font_size", fontSize);
            le.AddThemeColorOverride("font_color", KmxUiStyle.Text);
            le.AddThemeColorOverride("font_placeholder_color", KmxUiStyle.Placeholder);
            le.AddThemeColorOverride("caret_color", KmxUiStyle.Text);
            le.AddThemeColorOverride("selection_color", new Color(0.65882355f, 0.80784315f, 1f, 0.7529412f));
            le.AddThemeConstantOverride("caret_width", 1);

            string original = "";
            le.FocusEntered += () => original = le.Text;
            le.GuiInput += e =>
            {
                if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
                {
                    if (le.Text != original)
                    {
                        le.Text = original;
                        le.EmitSignal(LineEdit.SignalName.TextChanged, original);
                    }
                    le.ReleaseFocus();
                    le.AcceptEvent();
                }
                else if (e is InputEventKey { Pressed: true } k && (k.Keycode == Key.Enter || k.Keycode == Key.KpEnter))
                {
                    le.ReleaseFocus();
                    le.AcceptEvent();
                }
            };
            return le;
        }
    }
}
