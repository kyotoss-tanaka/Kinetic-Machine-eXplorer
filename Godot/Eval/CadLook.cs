using System.Collections.Generic;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// KMXTool の GLB（HMX hmx-model3d）の色の付け方。KMXTool の Prefab3d/web/viewer.js の写し：
    /// - GLB に材質は無い。色は asset.extras.colors（"rrggbbaa" の並び）で、部品のノードの extras.c がその番号。
    ///   extras.clear（透かす部品）は不透明度を 0.25 までに下げる。色が無い部品は 969696ff（cadMat）。
    ///   ノードに c も clear も無ければ親をたどる（プレハブの根の手前まで）。
    /// - 面は Lambert・両面・平らに塗る（flatShading。GLB に法線が無いため）。半透明は奥行きを書かない。
    /// - 輪郭線（線の primitive）は黒・不透明度 0.55・奥行きを書かない（PART_EDGE）。
    /// 同じ色は同じ材質を使い回す。
    /// </summary>
    public static class CadLook
    {
        const string FlatCommon = @"
uniform vec4 color : source_color;
void fragment() {
    // 法線が無いので、画面上の位置の変わり方から面の向きを出す（いつもカメラ側を向ける＝両面）
    vec3 n = normalize(cross(dFdx(VERTEX), dFdy(VERTEX)));
    if (dot(n, VIEW) < 0.0) n = -n;
    NORMAL = n;
    ALBEDO = color.rgb;
    ROUGHNESS = 1.0;
    METALLIC = 0.0;
";

        static readonly Shader OpaqueShader = new()
        {
            Code = "shader_type spatial;\nrender_mode cull_disabled, diffuse_lambert, specular_disabled;\n" + FlatCommon + "}\n",
        };

        static readonly Shader ClearShader = new()
        {
            Code = "shader_type spatial;\nrender_mode cull_disabled, diffuse_lambert, specular_disabled, depth_draw_never, blend_mix;\n" + FlatCommon + "    ALPHA = color.a;\n}\n",
        };

        static readonly Shader EdgeShader = new()
        {
            Code = "shader_type spatial;\nrender_mode unshaded, cull_disabled, depth_draw_never, blend_mix;\nvoid fragment() { ALBEDO = vec3(0.0); ALPHA = 0.55; }\n",
        };

        static readonly ShaderMaterial Edge = new() { Shader = EdgeShader, RenderPriority = 1 };
        static readonly Dictionary<string, ShaderMaterial> Mats = new();

        /// <summary>GenerateScene で作った場面に、KMXTool と同じ色を付ける。</summary>
        public static void Apply(Node root, GltfState state)
        {
            var colors = ReadColors(state);
            foreach (var mi in Walk(root))
            {
                var mesh = mi.Mesh;
                if (mesh == null) continue;
                ShaderMaterial face = null;
                for (int i = 0; i < mesh.GetSurfaceCount(); i++)
                {
                    var prim = mesh is ArrayMesh am ? am.SurfaceGetPrimitiveType(i) : Mesh.PrimitiveType.Triangles;
                    if (prim is Mesh.PrimitiveType.Lines or Mesh.PrimitiveType.LineStrip)
                    {
                        mi.SetSurfaceOverrideMaterial(i, Edge);
                    }
                    else
                    {
                        face ??= FaceMat(mi, root, colors);
                        mi.SetSurfaceOverrideMaterial(i, face);
                    }
                }
            }
        }

        /// <summary>KMXTool（HMX）の GLB か。asset.extras に colors か hmx がある物。</summary>
        public static bool IsKmxToolGlb(GltfState state)
        {
            var json = state.Json;
            if (json == null || !json.ContainsKey("asset")) return false;
            var asset = json["asset"].AsGodotDictionary();
            if (!asset.ContainsKey("extras")) return false;
            var extras = asset["extras"].AsGodotDictionary();
            return extras.ContainsKey("colors") || extras.ContainsKey("hmx");
        }

        static List<string> ReadColors(GltfState state)
        {
            var list = new List<string>();
            var json = state.Json;
            if (json == null || !json.ContainsKey("asset")) return list;
            var asset = json["asset"].AsGodotDictionary();
            if (!asset.ContainsKey("extras")) return list;
            var extras = asset["extras"].AsGodotDictionary();
            if (!extras.ContainsKey("colors")) return list;
            foreach (var c in extras["colors"].AsGodotArray()) list.Add(c.ToString());
            return list;
        }

        static ShaderMaterial FaceMat(Node mi, Node root, List<string> colors)
        {
            // 色はノードの extras（Godot ではメタデータ "extras"）。無ければ親をたどる（viewer.js と同じ）
            Variant c = default;
            bool hasC = false, clear = false;
            for (var n = mi; n != null && n != root; n = n.GetParent())
            {
                if (!n.HasMeta("extras")) continue;
                var ex = n.GetMeta("extras").AsGodotDictionary();
                bool hc = ex.ContainsKey("c"), hcl = ex.ContainsKey("clear");
                if (!hc && !hcl) continue;
                if (hc) { c = ex["c"]; hasC = true; }
                if (hcl) clear = ex["clear"].AsBool();
                break;
            }
            string hex = null;
            if (hasC && c.VariantType is Variant.Type.Int or Variant.Type.Float)
            {
                int ix = (int)c.AsDouble();
                if (ix >= 0 && ix < colors.Count) hex = colors[ix];
            }
            return CadMat(hex, clear);
        }

        static ShaderMaterial CadMat(string hex, bool clear)
        {
            var h = (hex ?? "969696ff").Replace("#", "");
            var key = h + (clear ? ":c" : "");
            if (Mats.TryGetValue(key, out var m)) return m;

            float r = Hex(h, 0), g = Hex(h, 2), b = Hex(h, 4);
            float a = h.Length >= 8 ? Hex(h, 6) : 1f;
            float alpha = clear ? Mathf.Min(a, 0.25f) : a;
            m = new ShaderMaterial { Shader = alpha < 0.999f ? ClearShader : OpaqueShader };
            m.SetShaderParameter("color", new Color(r, g, b, alpha));
            Mats[key] = m;
            return m;
        }

        static float Hex(string h, int at) =>
            h.Length >= at + 2 && int.TryParse(h.Substring(at, 2), System.Globalization.NumberStyles.HexNumber, null, out var v) ? v / 255f : 0.59f;

        static IEnumerable<MeshInstance3D> Walk(Node n)
        {
            if (n is MeshInstance3D mi) yield return mi;
            foreach (var c in n.GetChildren())
                foreach (var d in Walk(c)) yield return d;
        }
    }
}
