using System;
using Godot;
using Kmx.Shared;

namespace Kmx.App
{
    /// <summary>
    /// 文字だけの欄（TMP の文字。縦は真ん中、marginL は端に接する文字の内側の余白）
    /// </summary>
    public partial class KmxLabel : Control
    {
        string _text = "";
        public HorizontalAlignment Align = HorizontalAlignment.Left;
        public float MarginLeft;
        public int FontSize = KmxUiStyle.BodyFontSize;

        public KmxLabel() { MouseFilter = MouseFilterEnum.Ignore; }

        public string Text
        {
            get => _text;
            set { if (_text != value) { _text = value ?? ""; QueueRedraw(); } }
        }

        public override void _Draw() =>
            KmxUiStyle.DrawText(this, KmxUiStyle.BodyFont, FontSize, _text, new Rect2(Vector2.Zero, Size), Align, KmxUiStyle.Text, MarginLeft);
    }

    /// <summary>
    /// 時間のメニュー（KMX の Time Controller：ComInner.prefab と CanvasMenuTimeScript の写し）。
    /// 部品の位置は Prefab の値に、枠の組み立て（CanvasMenuBaseScript.BuildChrome）が端に接する部品を 8 ずつ内側へ寄せた後の値。
    /// 文字は本文のフォント 15（Prefab の 18 を NormalizeFonts が 15 にする）
    /// </summary>
    public partial class TimeMenu : KmxMenuWindow
    {
        readonly TimeController _ctl;
        readonly KmxLabel _cycle, _rate;
        readonly LineEdit _input, _inputStep;
        readonly KmxToggle _toggle;
        readonly KmxSlider _slider;

        /// <summary>KMX のパネルのクラス名（位置を覚えるキーに使う）</summary>
        public const string Key = "CanvasMenuTimeScript";
        /// <summary>タイトル（Prefab の ComInnerTitle。メニューバーのボタンの説明にも使う）</summary>
        public const string TitleText = "Time Controller";

        public TimeMenu(TimeController ctl)
            : base(Key, TitleText, new Vector2(400, 120), new Rect2(0, 30, 400, 90))
        {
            _ctl = ctl;
            T Add<T>(T c, float x, float y, float w, float h) where T : Control
            {
                c.Position = new Vector2(x, y);
                c.Size = new Vector2(w, h);
                Contents.AddChild(c);
                return c;
            }

            // 1 段目：Cycle Time の表示（左端に接するので左に 8 の余白）・サイクルの入力欄（右端に接するので 8 内側へ）
            _cycle = Add(new KmxLabel { Text = "Cycle Time :  0 msec", MarginLeft = KmxUiStyle.PanelPadding }, 0, 0, 300, 30);
            _input = Add(KmxInput.Create(KmxUiStyle.BodyFontSize, "Enter text..."), 290, 3, 102, 24);
            // 2 段目：Stop・速さのスライダー・速さの文字・Reset
            _toggle = Add(new KmxToggle { Label = "Stop" }, 8, 30, 72, 30);
            _slider = Add(new KmxSlider { MinValue = 0, MaxValue = 5 }, 80, 33, 170, 24);
            _rate = Add(new KmxLabel { Text = "1.0" }, 250, 30, 70, 30);
            var reset = Add(new KmxButton { Label = "Reset" }, 320, 33, 72, 24);
            // 3 段目：Prev・コマ送りの幅・Next（Prefab の Next の文字は "Next" の後ろに改行がある）
            var prev = Add(new KmxButton { Label = "Prev" }, 8, 63, 72, 24);
            _inputStep = Add(KmxInput.Create(KmxUiStyle.BodyFontSize, "Enter text..."), 150, 63, 100, 24);
            var next = Add(new KmxButton { Label = "Next\n" }, 320, 63, 72, 24);

            // SetEvents：イベントを付けてから初期値（Unity の部品は値を入れるとイベントが走る。値が同じ時は走らない）
            _toggle.ValueChanged += v => _ctl.SetStop(v);
            _slider.ValueChanged += v => _rate.Text = _ctl.SetRate(v);
            reset.Clicked += () => _slider.Value = 1;
            _input.TextChanged += t =>
            {
                var repl = _ctl.OnCycleText(t);
                if (repl != null) SetTextKeepCaret(_input, repl);
            };
            prev.Clicked += () => { _toggle.IsOn = true; _ctl.Prev(_inputStep.Text); };
            next.Clicked += () => { _toggle.IsOn = true; _ctl.Next(_inputStep.Text); };
            _inputStep.TextChanged += t =>
            {
                var repl = TimeController.OnStepText(t);
                if (repl != null) SetTextKeepCaret(_inputStep, repl);
            };

            _toggle.IsOn = false;
            _slider.Value = 1;   // Prefab の値も 1 なので変化なし（文字は Prefab の "1.0" のまま）
            _input.Text = _ctl.ViewCycle.ToString();
            _inputStep.Text = "10";
        }

        static void SetTextKeepCaret(LineEdit le, string text)
        {
            le.Text = text;
            le.CaretColumn = text.Length;
        }

        public override void _Process(double delta)
        {
            base._Process(delta);
            _cycle.Text = _ctl.CycleText;
        }
    }

    /// <summary>
    /// 下のメニューバー（KMX の InfoMenu.prefab の写し）。画面の左下・1024×48、ボタンは 48×48 を左から隙間なく並べる。
    /// 今はその機能を写した物だけを置く：BtnTime（2 番目＝x 48）。ボタンは白い丸に、アイコンのフォントの字（濃い灰）を
    /// 枠いっぱいの大きさで（TMP の自動の大きさ：18〜72）。開いている時は黄色（SetButtonColor）
    /// </summary>
    public partial class InfoMenuBar : Control
    {
        public InfoMenuBar()
        {
            Name = "InfoMenu";
            MouseFilter = MouseFilterEnum.Ignore;
            AnchorLeft = 0; AnchorRight = 0; AnchorTop = 1; AnchorBottom = 1;
            OffsetLeft = 0; OffsetRight = 1024; OffsetTop = -48; OffsetBottom = 0;
        }

        /// <summary>並びの番号（InfoMenu.prefab の子の順。表示中の物だけで数える）のボタンを置く</summary>
        public InfoMenuButton AddButton(int index, string glyph, Func<string> tooltip)
        {
            var b = new InfoMenuButton { Glyph = glyph, Position = new Vector2(48 * index, 0), Size = new Vector2(48, 48) };
            AddChild(b);
            KmxTooltip.Attach(b, tooltip);
            return b;
        }
    }

    public partial class InfoMenuButton : KmxSelectable
    {
        public string Glyph = "";
        public event Action Clicked;
        Color _base = Colors.White;
        int _fontSize = -1;

        /// <summary>開いている時は黄色（Color.yellow を色にも色の変化にも入れる）</summary>
        public void SetOpen(bool open)
        {
            _base = open ? new Color(1f, 0.92156863f, 0.015686275f, 1f) : Colors.White;
            NormalColor = _base;
            HighlightedColor = _base;
            UpdateTint(false);
            QueueRedraw();
        }

        protected override void OnClick() => Clicked?.Invoke();

        public override void _Draw()
        {
            // 色 × 色の変化（黄色の時は普段・乗った時の色の変化も黄色なので、黄色 × 黄色になる）
            DrawCircle(Size / 2f, Size.X / 2f, _base * Tint, true, -1, true);
            var font = KmxUiStyle.IconFont;
            if (_fontSize < 0) _fontSize = AutoSize(font, Glyph, Size);
            KmxUiStyle.DrawText(this, font, _fontSize, Glyph, new Rect2(Vector2.Zero, Size), HorizontalAlignment.Center,
                new Color(0.19607843f, 0.19607843f, 0.19607843f, 1f));
        }

        /// <summary>TMP の自動の大きさ（18〜72）：枠に収まる一番大きな大きさ</summary>
        static int AutoSize(Font font, string text, Vector2 box)
        {
            for (int s = 72; s > 18; s--)
            {
                var sz = font.GetStringSize(text, HorizontalAlignment.Left, -1, s);
                if (sz.X <= box.X && font.GetHeight(s) <= box.Y) return s;
            }
            return 18;
        }
    }

    /// <summary>
    /// マウスを乗せて 0.5 秒で出る説明（KMX の KmxTooltip の写し）。マウスの右下（右へ 14・下へ 20）に、紺の箱に白の 13 の文字。
    /// 画面の外に出る時は反対側へ。押したら消す
    /// </summary>
    public partial class KmxTooltip : Control
    {
        static KmxTooltip _box;
        static Control _hovered;
        static Func<string> _text;
        static double _enterTime;
        string _shown = "";

        const double Delay = 0.5;
        const float MaxWidth = 360f;

        public static void Attach(Control target, Func<string> text)
        {
            target.MouseEntered += () => { _hovered = target; _text = text; _enterTime = Time.GetTicksMsec() / 1000.0; };
            target.MouseExited += () => { if (_hovered == target) { _hovered = null; HideBox(); } };
            target.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true }) { _hovered = null; HideBox(); } };
            target.VisibilityChanged += () => { if (!target.IsVisibleInTree() && _hovered == target) { _hovered = null; HideBox(); } };
        }

        /// <summary>出す所（読み込み中の画面より下・窓より上の層）に置く</summary>
        public static void Install(Node layerParent)
        {
            var layer = new CanvasLayer { Layer = 90 };
            layerParent.AddChild(layer);
            _box = new KmxTooltip { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
            layer.AddChild(_box);
        }

        static void HideBox()
        {
            if (_box != null) _box.Visible = false;
        }

        public override void _Process(double delta)
        {
            if (_hovered == null || Time.GetTicksMsec() / 1000.0 - _enterTime < Delay) return;
            var s = _text?.Invoke();
            if (string.IsNullOrEmpty(s)) return;
            Show(s);
        }

        void Show(string s)
        {
            var font = KmxUiStyle.BodyFont;
            var size = KmxUiStyle.SmallFontSize;
            var text = font.GetMultilineStringSize(s, HorizontalAlignment.Left, MaxWidth, size);
            text.X = Mathf.Min(text.X, MaxWidth);
            var box = text + new Vector2(16f, 8f);
            var p = GetViewport().GetMousePosition();
            var screen = GetViewport().GetVisibleRect().Size;
            // Unity は y 上向き。マウスの 20 下を箱の上端に、下にはみ出す時は上へ
            var x = p.X + 14f;
            var y = p.Y + 20f;
            if (x + box.X > screen.X) x = Mathf.Max(0f, p.X - box.X - 4f);
            if (y + box.Y > screen.Y) y = p.Y - box.Y - 8f;
            Position = new Vector2(x, y);
            Size = box;
            if (_shown != s) { _shown = s; QueueRedraw(); }
            Visible = true;
        }

        public override void _Draw()
        {
            DrawRect(new Rect2(Vector2.Zero, Size), KmxUiStyle.DropdownList);
            DrawMultilineString(KmxUiStyle.BodyFont, new Vector2(8f, 4f + KmxUiStyle.BodyFont.GetAscent(KmxUiStyle.SmallFontSize)), _shown,
                HorizontalAlignment.Left, MaxWidth, KmxUiStyle.SmallFontSize, -1, KmxUiStyle.Text);
        }
    }
}
