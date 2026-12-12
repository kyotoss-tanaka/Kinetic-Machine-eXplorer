using System;
using Godot;

namespace Kmx.App
{
    /// <summary>
    /// 読み込みの様子（KMX の GlobalScript の isLoading・isLoaded・loadProgress・loadLabel と、ParameterLoader の SetProgress・SetProgressLabel の写し）。
    /// 読み込み画面（KmxLoadingScreen）はこれを毎フレーム見る。読み直し（F5・動作設定）を作る時も、Begin から同じに使う
    /// </summary>
    public static class KmxLoad
    {
        public static bool IsLoading, IsLoaded;
        /// <summary>進み具合（0〜1）</summary>
        public static float Progress;
        /// <summary>今している事の一言（KMX と同じ英語）</summary>
        public static string Label = "";

        /// <summary>前に棒を進めた値（KMX の prgSlider.value。3% 以上変わった時だけ進めて 1 フレーム返す）</summary>
        static float shown;

        /// <summary>読み込みを始める（KMX の LoadParameter の始め・ReloadParameter）</summary>
        public static void Begin()
        {
            IsLoading = true;
            IsLoaded = false;
            shown = 0f;
            Progress = 0f;
        }

        /// <summary>読み込みが済んだ（KMX の LoadParameter の終わり：isLoading＝false・isLoaded＝true）</summary>
        public static void End()
        {
            IsLoading = false;
            IsLoaded = true;
        }

        /// <summary>
        /// KMX の ParameterLoader.SetProgress：段 index（max 段のうち）の中の割合 value。index＝max なら 1。
        /// 棒が 3% 以上変わった時だけ true（呼ぶ側はその時 1 フレーム返す。KMX の yield return null）
        /// </summary>
        public static bool SetProgress(int index, int max, float value)
        {
            value = index == max ? 1f : (index + value) / max;
            Progress = value;
            if (Math.Abs(shown - value) * 100 > 3)
            {
                shown = value;
                return true;
            }
            return false;
        }

        /// <summary>KMX の SetProgressLabel</summary>
        public static void SetLabel(string text) => Label = text ?? "";
    }

    /// <summary>
    /// KMX の読み込み画面（refine-URP の Assets/Scripts/Common/KmxLoadingScreen.cs の写し。仕様は refine-URP の docs/KMXロゴ仕様.md）。
    /// 場面が始まった時から出し、KmxLoad.IsLoaded になって 1 秒以上たったら「カーテン分割」で退場する。読み直しで IsLoading になれば出し直す。
    /// 見え方：暗い背景（上下 2 枚）・「K M X」（M だけ朱）・鼓動する点と区切り線・サブタイトル・進み具合の棒・%・一言。
    /// 大きさは KMX の CanvasScaler（基準 1920×1080・幅と高さを半々）と同じに、画面の大きさで掛ける。座標は Unity の UI と同じ（中央が原点・上が +）で持ち、置く時に直す
    /// </summary>
    public partial class KmxLoadingScreen : CanvasLayer
    {
        // 配色（KMX ロゴ仕様 §1）
        static readonly Color Bg = new(0.043f, 0.055f, 0.082f);
        static readonly Color Fg = new(0.914f, 0.933f, 0.965f);
        static readonly Color Accent = new(0.910f, 0.271f, 0.118f);
        static readonly Color Accent2 = new(1f, 0.478f, 0.271f);
        static readonly Color Muted = new(0.420f, 0.396f, 0.439f);
        static readonly Color TrackCol = new(0.086f, 0.114f, 0.161f);
        static readonly Color CommentCol = new(0.60f, 0.64f, 0.70f);
        static readonly Color SeamCol = new(0.90f, 0.96f, 1f);
        static readonly Color SeamGlow = new(0.50f, 0.78f, 1f);

        // 鼓動（仕様 §3.1）
        const float Cycle = 1.1f, Onset = 0.20f, Peak = 0.50f, Fall = 0.70f;
        const float MaxScale = 1.20f, RestOp = 0.50f, PeakOp = 1.00f;

        // カーテン分割（仕様 §3.2）
        const float ContentFade = 0.35f, SeamFlash = 0.9f, SlideDur = 0.8f, ExitTotal = 1.0f;
        const float MinShow = 1.0f;
        const float BarWidth = 320f, BarH = 4f;

        Control _root, _content;
        ColorRect _top, _bot;
        TextureRect _seam, _dot, _divider, _track, _fill;
        TextureRect[] _seamGlow, _divGlow, _fillGlow;
        RichTextLabel _logo;
        Label _sub, _pct, _comment;
        FontVariation _logoFont, _subFont, _pctFont;
        SystemFont _jpFont;

        float _time, _showTime, _dispProg, _exitElapsed, _curtainSlide, _scale = 1f;
        bool _visible = true, _exiting;
        Vector2 _dotPos;

        /// <summary>出ている（退場の途中も含む）</summary>
        public bool Showing => _visible || _exiting;

        /// <summary>退場を始めてからの秒（退場していない時は −1）</summary>
        public float ExitElapsed => _exiting ? _exitElapsed : -1f;

        public override void _Ready()
        {
            Layer = 120;   // KMX の sortingOrder 32000（いちばん上）
            Build();
        }

        void Build()
        {
            _root = new Control { MouseFilter = Control.MouseFilterEnum.Stop };
            _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            AddChild(_root);

            _top = new ColorRect { Color = Bg, MouseFilter = Control.MouseFilterEnum.Ignore };
            _bot = new ColorRect { Color = Bg, MouseFilter = Control.MouseFilterEnum.Ignore };
            _root.AddChild(_top);
            _root.AddChild(_bot);

            var bar = Tex(MakeBar(160));
            _seamGlow = Glow(_root, bar);
            _seam = Rect(_root, bar);
            _seam.Modulate = new Color(SeamCol, 0f);

            _content = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
            _content.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _root.AddChild(_content);

            // 「K M X」：KMX は TextMeshPro の既定の字体（LiberationSans。Arial と同じ字幅）
            var arial = new SystemFont { FontNames = ["Arial", "Liberation Sans", "Segoe UI"] };
            _logoFont = new FontVariation { BaseFont = arial };
            _logo = new RichTextLabel
            {
                BbcodeEnabled = true, ScrollActive = false, FitContent = false, AutowrapMode = TextServer.AutowrapMode.Off,
                MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = false,
                Text = "[center]K[color=#e8451e]M[/color]X[/center]",
            };
            _logo.AddThemeFontOverride("normal_font", _logoFont);
            _logo.AddThemeColorOverride("default_color", Fg);
            _content.AddChild(_logo);

            _dot = Rect(_content, Tex(MakeDisc(48)));
            _divGlow = Glow(_content, bar);
            _divider = Rect(_content, bar);

            _subFont = new FontVariation { BaseFont = arial };
            _sub = Text(_content, _subFont, Muted, "kinetic   machine   explorer");

            _track = Rect(_content, Tex(Solid()));
            _track.Modulate = TrackCol;
            _fillGlow = Glow(_content, Tex(Solid()));
            _fill = Rect(_content, Tex(Solid()));
            _fill.Modulate = Accent2;

            _pctFont = new FontVariation { BaseFont = arial };
            _pct = Text(_content, _pctFont, Muted, "0%");
            // 一言は日本語も入る（KMX は NotoSansJP）。Windows の日本語の字体
            _jpFont = new SystemFont { FontNames = ["Noto Sans JP", "Yu Gothic UI", "Meiryo UI", "Arial"] };
            _comment = Text(_content, _jpFont, CommentCol, "");
        }

        public override void _Process(double delta)
        {
            float dt = (float)delta;
            _time += dt;
            var view = GetViewport().GetVisibleRect().Size;
            // KMX の CanvasScaler：ScaleWithScreenSize・基準 1920×1080・matchWidthOrHeight 0.5（対数で半々）
            _scale = MathF.Pow(2f, (MathF.Log2(view.X / 1920f) + MathF.Log2(view.Y / 1080f)) * 0.5f);

            // 鼓動（区切り線・点は同じ位相）
            float prog = Beat(Repeat(_time, Cycle) / Cycle);
            float op = RestOp + prog * (PeakOp - RestOp);
            float sc = 1f + prog * (MaxScale - 1f);

            // 進み具合（loadProgress になめらかに付いて行く）
            float p = Math.Clamp(KmxLoad.Progress, 0f, 1f);
            _dispProg = Lerp(_dispProg, p, Math.Clamp(dt * 8f, 0f, 1f));
            _pct.Text = (int)MathF.Round(_dispProg * 100f, MidpointRounding.ToEven) + "%";
            if (_comment.Text != KmxLoad.Label) _comment.Text = KmxLoad.Label;

            // 出す・退場
            bool loading = KmxLoad.IsLoading && !KmxLoad.IsLoaded;
            if (loading && !_visible) ReShow();
            if (_visible && !_exiting && KmxLoad.IsLoaded && (_time - _showTime) >= MinShow)
            {
                _exiting = true;
                _exitElapsed = 0f;
            }
            float contentAlpha, seamAlpha;
            float canvasH = view.Y / _scale;
            if (_exiting)
            {
                _exitElapsed += dt;
                contentAlpha = 1f - Math.Clamp(_exitElapsed / ContentFade, 0f, 1f);
                seamAlpha = SeamFlashAlpha(_exitElapsed);
                _curtainSlide = Smooth(Math.Clamp(_exitElapsed / SlideDur, 0f, 1f)) * (canvasH * 0.5f + 2f);
                if (_exitElapsed >= ExitTotal)
                {
                    _exiting = false;
                    _visible = false;
                }
            }
            else if (_visible)
            {
                contentAlpha = 1f;
                seamAlpha = 0f;
                _curtainSlide = 0f;
            }
            else
            {
                contentAlpha = 0f;
                seamAlpha = 0f;
                _curtainSlide = canvasH * 0.5f + 2f;
            }

            bool show = _visible || _exiting;
            _root.Visible = show;
            _root.MouseFilter = show ? Control.MouseFilterEnum.Stop : Control.MouseFilterEnum.Ignore;
            if (!show) return;
            _content.Modulate = new Color(1, 1, 1, contentAlpha);
            Layout(view, sc, op, seamAlpha);
        }

        void ReShow()
        {
            _visible = true;
            _exiting = false;
            _exitElapsed = 0f;
            _showTime = _time;
            _dispProg = 0f;
        }

        // ───────── 置き方（Unity の UI の座標：中央が原点・上が +、単位は 1920×1080 の基準の画素） ─────────

        void Layout(Vector2 view, float beatScale, float beatOp, float seamAlpha)
        {
            float s = _scale;
            float w = view.X / s, h = view.Y / s;
            var center = view / 2f;
            Rect2 R(Vector2 size, Vector2 pos) => new(center + new Vector2(pos.X - size.X / 2f, -pos.Y - size.Y / 2f) * s, size * s);
            void Put(Control c, Vector2 size, Vector2 pos)
            {
                var r = R(size, pos);
                c.Position = r.Position;
                c.Size = r.Size;
            }

            // カーテン（上下 2 枚）と中央の継ぎ目
            float halfH = h * 0.5f + 2f;
            Put(_top, new Vector2(w + 4f, halfH), new Vector2(0f, h * 0.25f + _curtainSlide));
            Put(_bot, new Vector2(w + 4f, halfH), new Vector2(0f, -(h * 0.25f) - _curtainSlide));
            Put(_seam, new Vector2(w + 4f, 3f), Vector2.Zero);
            _seam.Modulate = new Color(SeamCol, seamAlpha);
            PutGlow(_seamGlow, new Vector2(w + 4f, 3f), Vector2.Zero, new Vector2(0f, 4f), new Color(SeamGlow, 0.9f * seamAlpha));

            // 「K M X」（字の大きさ 96・字間 22＝0.22 字）
            int logoSize = Mathf.Max(1, (int)MathF.Round(96f * s));
            _logoFont.SpacingGlyph = (int)MathF.Round(0.22f * 96f * s);
            _logo.AddThemeFontSizeOverride("normal_font_size", logoSize);
            Put(_logo, new Vector2(900f, 150f), new Vector2(0f, 70f));
            CenterText(_logo, logoSize);
            // 点：字の右上（KMX の PlaceDot：字の幅の半分＋14、上へ 26）
            float logoW = _logoFont.GetStringSize("KMX", HorizontalAlignment.Left, -1, logoSize).X / s;
            _dotPos = new Vector2(logoW * 0.5f + 14f, 70f + 26f);
            Put(_dot, new Vector2(16f, 16f) * beatScale, _dotPos);
            _dot.Modulate = new Color(Accent, beatOp);

            // 区切り線（縦だけ鼓動）
            var divSize = new Vector2(360f, 2f * beatScale);
            Put(_divider, divSize, new Vector2(0f, -2f));
            _divider.Modulate = new Color(Accent2, beatOp);
            PutGlow(_divGlow, divSize, new Vector2(0f, -2f), new Vector2(0f, 3f), new Color(Accent, 0.55f * beatOp));

            // サブタイトル（16・字間 18）
            SetText(_sub, _subFont, 16f, 18f, new Vector2(900f, 30f), new Vector2(0f, -34f));

            // 進み具合の棒
            Put(_track, new Vector2(BarWidth, BarH), new Vector2(0f, -90f));
            float fw = _dispProg * BarWidth;
            var fillPos = new Vector2(-BarWidth / 2f + fw / 2f, -90f);
            Put(_fill, new Vector2(fw, BarH), fillPos);
            PutGlow(_fillGlow, new Vector2(fw, BarH), fillPos, new Vector2(0f, 2f), new Color(Accent, 0.5f));
            _fill.Visible = fw > 0.01f;
            foreach (var g in _fillGlow) g.Visible = _fill.Visible;

            // %（13・字間 6）と一言（14）
            SetText(_pct, _pctFont, 13f, 6f, new Vector2(300f, 20f), new Vector2(0f, -112f));
            SetText(_comment, null, 14f, 0f, new Vector2(1100f, 24f), new Vector2(0f, -138f));

            void SetText(Label l, FontVariation f, float size, float spacing, Vector2 box, Vector2 pos)
            {
                int px = Mathf.Max(1, (int)MathF.Round(size * s));
                if (f != null) f.SpacingGlyph = (int)MathF.Round(spacing / 100f * size * s);
                l.AddThemeFontSizeOverride("font_size", px);
                Put(l, box, pos);
            }

            void PutGlow(TextureRect[] glow, Vector2 size, Vector2 pos, Vector2 dist, Color c)
            {
                // Unity の Outline：4 つの向き（±x, ±y）にずらした写しを後ろに描く（x が 0 なので上下に 2 つずつ）
                var offs = new[] { new Vector2(dist.X, dist.Y), new Vector2(dist.X, -dist.Y), new Vector2(-dist.X, dist.Y), new Vector2(-dist.X, -dist.Y) };
                for (int i = 0; i < glow.Length; i++)
                {
                    Put(glow[i], size, pos + offs[i]);
                    glow[i].Modulate = c;
                }
            }
        }

        /// <summary>RichTextLabel は縦の中央寄せが無いので、字の高さから上の余白を決める</summary>
        static void CenterText(RichTextLabel l, int size)
        {
            float lineH = size * 1.2f;
            l.Position += new Vector2(0f, MathF.Max(0f, (l.Size.Y - lineH) / 2f));
        }

        // ───────── 部品 ─────────

        static TextureRect Rect(Control parent, Texture2D tex)
        {
            var r = new TextureRect
            {
                Texture = tex, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            parent.AddChild(r);
            return r;
        }

        static TextureRect[] Glow(Control parent, Texture2D tex)
        {
            var a = new TextureRect[4];
            for (int i = 0; i < 4; i++) a[i] = Rect(parent, tex);
            return a;
        }

        static Label Text(Control parent, Font font, Color color, string text)
        {
            var l = new Label
            {
                Text = text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                AutowrapMode = TextServer.AutowrapMode.Off, ClipText = false, MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            l.AddThemeFontOverride("font", font);
            l.AddThemeColorOverride("font_color", color);
            parent.AddChild(l);
            return l;
        }

        static ImageTexture Tex(Image img) => ImageTexture.CreateFromImage(img);

        static Image Solid()
        {
            var img = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
            img.Fill(Colors.White);
            return img;
        }

        /// <summary>KMX の MakeDisc（白い円。縁は 1 画素でぼかす）</summary>
        static Image MakeDisc(int n)
        {
            var img = Image.CreateEmpty(n, n, false, Image.Format.Rgba8);
            float c = n * 0.5f, r = n * 0.5f - 1f;
            for (int x = 0; x < n; x++)
                for (int y = 0; y < n; y++)
                {
                    float dx = x + 0.5f - c, dy = y + 0.5f - c;
                    float a = Math.Clamp(r - MathF.Sqrt(dx * dx + dy * dy) + 0.5f, 0f, 1f);
                    img.SetPixel(x, y, new Color(1, 1, 1, a));
                }
            return img;
        }

        /// <summary>KMX の MakeBar（横の中央が濃く、端へ薄くなる白い棒）</summary>
        static Image MakeBar(int n)
        {
            const int h = 8;
            var img = Image.CreateEmpty(n, h, false, Image.Format.Rgba8);
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n;
                float a = MathF.Pow(Math.Clamp(1f - MathF.Abs(u - 0.5f) * 2f, 0f, 1f), 0.55f);
                a = MathF.Round(a * 255f) / 255f;
                for (int y = 0; y < h; y++) img.SetPixel(x, y, new Color(1, 1, 1, a));
            }
            return img;
        }

        // ───────── 動き ─────────

        static float SeamFlashAlpha(float e)
        {
            float u = e / SeamFlash;
            if (u >= 1f) return 0f;
            float a = u < 0.25f ? (u / 0.25f) : (1f - (u - 0.25f) / 0.75f);
            return Math.Clamp(a, 0f, 1f);
        }

        static float Beat(float ph)
        {
            if (ph < Onset) return 0f;
            if (ph < Peak) return Smooth((ph - Onset) / (Peak - Onset));
            if (ph < Fall) return Smooth(1f - (ph - Peak) / (Fall - Peak));
            return 0f;
        }

        static float Smooth(float x)
        {
            x = Math.Clamp(x, 0f, 1f);
            return x * x * (3f - 2f * x);
        }

        static float Repeat(float t, float len) => t - MathF.Floor(t / len) * len;
        static float Lerp(float a, float b, float t) => a + (b - a) * t;
    }
}
