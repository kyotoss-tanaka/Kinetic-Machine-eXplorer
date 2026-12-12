using System.IO;
using Godot;

namespace Kmx.App
{
    /// <summary>
    /// 画面の部品の共通の見た目（KMX の KmxUiStyle の写し）。色・大きさ・フォント。
    /// KMX の Canvas は Overlay・ConstantPixelSize・倍率 1 なので、ここの数は画面の px のまま使う
    /// </summary>
    public static class KmxUiStyle
    {
        // 色（KmxUiStyle の値そのまま）
        public static readonly Color TitleBar = new(0.15f, 0.3f, 0.55f, 0.98f);
        public static readonly Color PanelBackground = new(0f, 0f, 0f, 0.6f);
        public static readonly Color HeaderBand = new(0.18f, 0.34f, 0.6f, 0.6f);
        public static readonly Color HeaderText = new(0.82f, 0.88f, 0.98f, 1f);
        public static readonly Color Button = new(0.2f, 0.4f, 0.7f, 0.95f);
        public static readonly Color ButtonActive = new(0.8f, 0.5f, 0.1f, 0.95f);
        public static readonly Color SliderTrack = new(1f, 1f, 1f, 0.25f);
        public static readonly Color SliderFill = new(0.1f, 0.7f, 1f, 0.9f);
        public static readonly Color InputBackground = new(1f, 1f, 1f, 0.15f);
        public static readonly Color CheckBox = new(1f, 1f, 1f, 0.3f);
        public static readonly Color CheckMark = new(0.1f, 0.8f, 1f, 1f);
        public static readonly Color Text = new(1f, 1f, 1f, 1f);
        public static readonly Color Placeholder = new(1f, 1f, 1f, 0.5f);
        public static readonly Color DropdownList = new(0.08f, 0.1f, 0.16f, 0.97f);

        // 大きさ
        public const float MenuTitleHeight = 30f;
        public const int TitleFontSize = 16;
        public const int BodyFontSize = 15;
        public const int SmallFontSize = 13;
        public const float PanelPadding = 8f;
        public const float CloseButtonWidth = 28f;
        public const string CloseGlyph = "×";
        public const string CollapseGlyph = "▼";

        // Unity の Selectable の色の変化（ColorBlock.defaultColorBlock。Prefab の部品も全部この値）
        public static readonly Color TintNormal = new(1f, 1f, 1f, 1f);
        public static readonly Color TintHighlighted = new(0.9607843f, 0.9607843f, 0.9607843f, 1f);
        public static readonly Color TintPressed = new(0.78431374f, 0.78431374f, 0.78431374f, 1f);
        public static readonly Color TintSelected = new(0.9607843f, 0.9607843f, 0.9607843f, 1f);
        public static readonly Color TintDisabled = new(0.78431374f, 0.78431374f, 0.78431374f, 0.5019608f);
        public const float TintFadeSec = 0.1f;

        static Font _body, _icon;

        /// <summary>
        /// 本文のフォント（KMX は NotoSansJP-Medium SDF。元の TTF は KMX でも gitignore でリポジトリに無いので、
        /// Windows に入っている Noto Sans JP の可変フォントを太さ 500（Medium）で使う。無ければ Yu Gothic UI）
        /// </summary>
        public static Font BodyFont
        {
            get
            {
                if (_body != null) return _body;
                var path = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.Fonts), "NotoSansJP-VF.ttf");
                if (File.Exists(path))
                {
                    var file = new FontFile();
                    file.LoadDynamicFont(path);
                    var v = new FontVariation { BaseFont = file };
                    v.VariationOpentype = new Godot.Collections.Dictionary { { TextServerManager.GetPrimaryInterface().NameToTag("weight"), 500 } };
                    _body = v;
                }
                else
                {
                    GD.PushWarning($"[KmxUiStyle] {path} が無いので、Yu Gothic UI で代えます");
                    _body = new SystemFont { FontNames = ["Yu Gothic UI", "Meiryo UI"], FontWeight = 500 };
                }
                return _body;
            }
        }

        /// <summary>
        /// アイコンのフォント（KMX の MaterialSymbolsRounded SDF の元の TTF。リポジトリの Assets/Fonts/Icon にある物を読むだけ）
        /// </summary>
        public static Font IconFont
        {
            get
            {
                if (_icon != null) return _icon;
                var path = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "Assets", "Fonts", "Icon",
                    "MaterialSymbolsRounded-VariableFont_FILL,GRAD,opsz,wght.ttf"));
                if (File.Exists(path))
                {
                    var file = new FontFile();
                    file.LoadDynamicFont(path);
                    _icon = file;
                }
                else
                {
                    GD.PushWarning($"[KmxUiStyle] アイコンのフォントがありません: {path}");
                    _icon = BodyFont;
                }
                return _icon;
            }
        }

        /// <summary>
        /// 文字を矩形の中に描く（TMP の縦は Middle。改行で行を分け、行の固まりを縦の真ん中に置く）。marginL/R は TMP の margin
        /// </summary>
        public static void DrawText(CanvasItem ci, Font font, int size, string text, Rect2 rect, HorizontalAlignment h, Color color,
            float marginL = 0, float marginR = 0)
        {
            if (string.IsNullOrEmpty(text)) return;
            var lines = text.Split('\n');
            var lineH = font.GetHeight(size);
            var top = rect.Position.Y + (rect.Size.Y - lineH * lines.Length) / 2f;
            var x = rect.Position.X + marginL;
            var w = rect.Size.X - marginL - marginR;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                var baseline = top + lineH * i + font.GetAscent(size);
                ci.DrawString(font, new Vector2(x, baseline), lines[i], h, w, size, color);
            }
        }
    }
}
