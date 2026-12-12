using System;
using System.Collections.Generic;
using System.Text;
using Godot;

namespace Kmx.Shared
{
    /// <summary>
    /// くっつけたメッシュの中で、部品ごとに隠す・選んだ色にする仕組み。
    /// - 部品の番号は、くっつけたメッシュの頂点の CUSTOM0（float 1 つ）に入れる（Merger が書く）
    /// - 部品ごとの状態は、1 枚の小さいテクスチャ（1 部品 1 画素。R＝隠す・G＝選んだ）に置き、頂点のシェーダーが番号で引く
    /// - 材質は、元の材質（StandardMaterial3D）と同じ描き方をする ShaderMaterial に替える。
    ///   本番の GLB の材質は、色・金属・粗さ・透け（BLEND。Godot は深度の前処理つきの透けにする）だけ（テクスチャ・発光・法線マップなし）なので、
    ///   Godot が StandardMaterial3D から作るシェーダーと同じ計算を、その分だけ書く（C# から作られたコードを取れないため）。
    ///   それ以外の物を使う材質は替えない（その部品は、隠す・選んだ色にできない。Unsupported で数える）
    /// 隠す部品は、頂点を全部 1 点に寄せて面・線を潰す（描く物の数は変わらず、ピクセルを塗らない）。
    /// 選んだ色は KMX と同じ (1, 1/3, 0)・不透明（CanvasMenuAssemblyScript.SelectObject の _Color・_Alpha）。
    /// 面も線も替える（KMX は描く物ごとに替えるので線も替わる）。面は光の当たり方はそのまま、色だけ替える。
    /// </summary>
    public sealed class PartShader
    {
        public const int Width = 4096;
        /// <summary>KMX の選んだ色（sRGB）</summary>
        public static readonly Color SelectColor = new(1f, 1f / 3f, 0f, 1f);

        readonly Image _image;
        readonly ImageTexture _texture;
        readonly Dictionary<Material, Material> _converted = new();
        readonly Dictionary<string, Shader> _shaders = new();
        bool _dirty;
        public int Capacity { get; }
        public int ConvertedMaterials => _converted.Count;
        public int Shaders => _shaders.Count;
        public int Unsupported { get; private set; }

        public PartShader(int parts)
        {
            Capacity = Math.Max(1, parts);
            int h = (Capacity + Width - 1) / Width;
            _image = Image.CreateEmpty(Width, h, false, Image.Format.Rg8);
            _image.Fill(new Color(0, 0, 0, 0));
            _texture = ImageTexture.CreateFromImage(_image);
        }

        public void SetHidden(int part, bool on) => Set(part, 0, on);
        public void SetSelected(int part, bool on) => Set(part, 1, on);

        void Set(int part, int channel, bool on)
        {
            if (part < 0 || part >= Capacity) return;
            int x = part % Width, y = part / Width;
            var c = _image.GetPixel(x, y);
            if (channel == 0) c.R = on ? 1 : 0; else c.G = on ? 1 : 0;
            _image.SetPixel(x, y, c);
            _dirty = true;
        }

        /// <summary>変えた状態を GPU に送る（変えた後に 1 回呼ぶ）</summary>
        public void Flush()
        {
            if (!_dirty) return;
            _texture.Update(_image);
            _dirty = false;
        }

        /// <summary>元の材質を、部品の状態を見る ShaderMaterial に替えた物（同じ材質は 1 回だけ作る）。替えられない材質はそのまま返す</summary>
        public Material Convert(Material source)
        {
            if (source == null) return null;
            if (_converted.TryGetValue(source, out var m)) return m;
            m = Build(source);
            _converted[source] = m;
            return m;
        }

        Material Build(Material source)
        {
            var why = source is BaseMaterial3D b0 ? WhyUnsupported(b0) : source.GetClass();
            if (why != null)
            {
                Unsupported++;
                GD.PushWarning($"部品ごとの表示に替えられない材質です（そのまま描きます）: {source.ResourceName}（{why}）");
                return source;
            }
            var bm = (BaseMaterial3D)source;
            bool unshaded = bm.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded;
            bool prepass = bm.Transparency == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
            bool alpha = bm.Transparency == BaseMaterial3D.TransparencyEnum.Alpha || prepass;
            var modes = new List<string>
            {
                "blend_mix",
                bm.DepthDrawMode switch
                {
                    BaseMaterial3D.DepthDrawModeEnum.Always => "depth_draw_always",
                    BaseMaterial3D.DepthDrawModeEnum.Disabled => "depth_draw_never",
                    _ => "depth_draw_opaque",
                },
                bm.CullMode switch
                {
                    BaseMaterial3D.CullModeEnum.Front => "cull_front",
                    BaseMaterial3D.CullModeEnum.Disabled => "cull_disabled",
                    _ => "cull_back",
                },
            };
            if (unshaded) modes.Add("unshaded");
            else
            {
                modes.Add(bm.DiffuseMode switch
                {
                    BaseMaterial3D.DiffuseModeEnum.Lambert => "diffuse_lambert",
                    BaseMaterial3D.DiffuseModeEnum.LambertWrap => "diffuse_lambert_wrap",
                    BaseMaterial3D.DiffuseModeEnum.Toon => "diffuse_toon",
                    _ => "diffuse_burley",
                });
                modes.Add(bm.SpecularMode switch
                {
                    BaseMaterial3D.SpecularModeEnum.Toon => "specular_toon",
                    BaseMaterial3D.SpecularModeEnum.Disabled => "specular_disabled",
                    _ => "specular_schlick_ggx",
                });
            }
            if (bm.NoDepthTest) modes.Add("depth_test_disabled");
            if (prepass) modes.Add("depth_prepass_alpha");   // Godot の glTF の読み込みは、透ける材質をこれにする

            var key = string.Join(",", modes) + (alpha ? "+alpha" : "");
            if (!_shaders.TryGetValue(key, out var shader))
            {
                shader = new Shader { Code = Code(string.Join(", ", modes), unshaded, alpha) };
                _shaders[key] = shader;
            }
            var mat = new ShaderMaterial { Shader = shader, ResourceName = source.ResourceName, RenderPriority = source.RenderPriority };
            mat.SetShaderParameter("albedo", bm.AlbedoColor);
            mat.SetShaderParameter("metallic", bm.Metallic);
            mat.SetShaderParameter("roughness", bm.Roughness);
            mat.SetShaderParameter("specular", bm.MetallicSpecular);
            mat.SetShaderParameter("kmx_part_state", _texture);
            mat.SetShaderParameter("kmx_state_width", Width);
            mat.SetShaderParameter("kmx_select_color", SelectColor);
            return mat;
        }

        // 色・金属・粗さ・透けだけの材質か（テクスチャ・発光・法線マップ・ほかの透け方などは使わない）
        // 使えない物があれば、その名前を返す
        static string WhyUnsupported(BaseMaterial3D m)
        {
            if (m.Transparency is not (BaseMaterial3D.TransparencyEnum.Disabled or BaseMaterial3D.TransparencyEnum.Alpha or BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass)) return "transparency=" + m.Transparency;
            if (m.ShadingMode is not (BaseMaterial3D.ShadingModeEnum.PerPixel or BaseMaterial3D.ShadingModeEnum.Unshaded)) return "shading=" + m.ShadingMode;
            if (m.BlendMode != BaseMaterial3D.BlendModeEnum.Mix) return "blend=" + m.BlendMode;
            if (m.AlbedoTexture != null) return "albedo_texture";
            if (m.MetallicTexture != null) return "metallic_texture";
            if (m.RoughnessTexture != null) return "roughness_texture";
            if (m.EmissionEnabled) return "emission";
            if (m.NormalEnabled) return "normal";
            if (m.RimEnabled) return "rim";
            if (m.ClearcoatEnabled) return "clearcoat";
            if (m.AnisotropyEnabled) return "anisotropy";
            if (m.AOEnabled) return "ao";
            if (m.HeightmapEnabled) return "heightmap";
            if (m.SubsurfScatterEnabled) return "subsurf";
            if (m.BacklightEnabled) return "backlight";
            if (m.RefractionEnabled) return "refraction";
            if (m.DetailEnabled) return "detail";
            if (m.BillboardMode != BaseMaterial3D.BillboardModeEnum.Disabled) return "billboard";
            if (m.Grow) return "grow";
            if (m.UsePointSize) return "point_size";
            if (m.FixedSize) return "fixed_size";
            if (m.NextPass != null) return "next_pass";
            return null;
        }

        // Godot が StandardMaterial3D から作るシェーダーと同じ計算（テクスチャの無い分）に、部品の状態を見る数行を足した物
        static string Code(string renderMode, bool unshaded, bool alpha)
        {
            var sb = new StringBuilder();
            sb.Append("shader_type spatial;\nrender_mode ").Append(renderMode).Append(";\n");
            sb.Append(
                "uniform vec4 albedo : source_color;\n" +
                "uniform float metallic : hint_range(0.0, 1.0, 0.01);\n" +
                "uniform float roughness : hint_range(0.0, 1.0);\n" +
                "uniform float specular : hint_range(0.0, 1.0, 0.01);\n" +
                "uniform sampler2D kmx_part_state : filter_nearest;\n" +
                "uniform int kmx_state_width = 4096;\n" +
                "uniform vec4 kmx_select_color : source_color = vec4(1.0, 0.333333, 0.0, 1.0);\n" +
                "varying flat float kmx_selected;\n" +
                "\n" +
                "void vertex() {\n" +
                "\tint kmx_id = int(CUSTOM0.x + 0.5);\n" +
                "\tvec2 kmx_st = texelFetch(kmx_part_state, ivec2(kmx_id % kmx_state_width, kmx_id / kmx_state_width), 0).rg;\n" +
                "\tkmx_selected = kmx_st.g;\n" +
                "\tif (kmx_st.r > 0.5) { VERTEX = vec3(0.0); }\n" +
                "}\n" +
                "\n" +
                "void fragment() {\n" +
                "\tvec3 kmx_albedo = kmx_selected > 0.5 ? kmx_select_color.rgb : albedo.rgb;\n" +
                "\tALBEDO = kmx_albedo;\n");
            if (!unshaded)
                sb.Append(
                "\tMETALLIC = metallic;\n" +
                "\tSPECULAR = specular;\n" +
                "\tROUGHNESS = roughness;\n");
            if (alpha)
                sb.Append("\tALPHA = kmx_selected > 0.5 ? 1.0 : albedo.a;\n");
            sb.Append("}\n");
            return sb.ToString();
        }
    }
}
