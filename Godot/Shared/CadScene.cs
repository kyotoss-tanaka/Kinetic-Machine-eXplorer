using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Kmx.Shared
{
    /// <summary>
    /// 評価（Eval）とアプリ（App）で同じに使う、場面の用意の部品。
    /// 本番の GLB を Unity 版 KMX と同じ見え方で描くための物（refine-URP docs/描画設定_Unity版.md に合わせる）。
    /// </summary>
    public static class CadScene
    {
        public static IEnumerable<Node> Walk(Node n)
        {
            yield return n;
            foreach (var c in n.GetChildren())
                foreach (var d in Walk(c)) yield return d;
        }

        /// <summary>
        /// glTF のノードの番号から、場面のノードを引く。GltfState.GetSceneNode はメッシュのノードに使えない
        /// （GenerateScene が ImporterMeshInstance3D を MeshInstance3D に作り替えて元を消すので、手放した物を指していて落ちる）。
        /// メッシュのノードは、親（メッシュでないノード）から名前（GltfNode.GetName。兄弟で重ならないように直した名前）で引く
        /// </summary>
        public static Node SceneNode(GltfState state, int index)
        {
            var n = SceneNodes.GetValue(state, BuildSceneNodes)[index];
            // 引いた後に場面から外して手放した物は返さない
            return n != null && GodotObject.IsInstanceValid(n) ? n : null;
        }

        // GLB 1 本の、glTF のノードの番号 → 場面のノード（1 回だけ作る）
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GltfState, Node[]> SceneNodes = new();

        static Node[] BuildSceneNodes(GltfState state)
        {
            var nodes = state.GetNodes();
            var result = new Node[nodes.Count];
            var done = new bool[nodes.Count];
            // 親ごとの「名前 → 子」（子を名前で比べる。名前は経路として読ませない。部品の名前に記号が入るため）
            var children = new Dictionary<Node, Dictionary<string, Node>>();
            Node Resolve(int i)
            {
                if (done[i]) return result[i];
                done[i] = true;
                var gn = nodes[i];
                if (gn.Mesh < 0) return result[i] = state.GetSceneNode(i);
                if (gn.Parent < 0) return null;
                var parent = Resolve(gn.Parent);
                if (parent == null) return null;
                if (!children.TryGetValue(parent, out var byName))
                {
                    byName = new Dictionary<string, Node>();
                    foreach (var c in parent.GetChildren()) byName.TryAdd(c.Name, c);
                    children[parent] = byName;
                }
                return result[i] = byName.GetValueOrDefault(gn.GetName().ToString());
            }
            for (int i = 0; i < nodes.Count; i++) Resolve(i);
            return result;
        }

        public static long SurfaceTriangles(Mesh mesh, int surface)
        {
            if (mesh is ArrayMesh am)
            {
                if (am.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) return 0;
                int idx = am.SurfaceGetArrayIndexLen(surface);
                return (idx > 0 ? idx : am.SurfaceGetArrayLen(surface)) / 3;
            }
            var arrays = mesh.SurfaceGetArrays(surface);
            var indices = arrays[(int)Mesh.ArrayType.Index];
            if (indices.VariantType == Variant.Type.PackedInt32Array) return indices.AsInt32Array().Length / 3;
            return arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length / 3;
        }

        public static long SurfaceLineSegments(Mesh mesh, int surface)
        {
            if (mesh is not ArrayMesh am) return 0;
            var prim = am.SurfaceGetPrimitiveType(surface);
            if (prim != Mesh.PrimitiveType.Lines && prim != Mesh.PrimitiveType.LineStrip) return 0;
            int idx = am.SurfaceGetArrayIndexLen(surface);
            int n = idx > 0 ? idx : am.SurfaceGetArrayLen(surface);
            return prim == Mesh.PrimitiveType.Lines ? n / 2 : Math.Max(0, n - 1);
        }

        /// <summary>
        /// 描画の質：MSAA・FXAA・TAA なし、レンダースケール 1.0（Unity 版 KMX に合わせる）。1 フレームの CPU・GPU の時間も測る
        /// </summary>
        public static void SetupViewport(Viewport vp)
        {
            vp.Msaa3D = Viewport.Msaa.Disabled;
            vp.ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Disabled;
            vp.UseTaa = false;
            vp.Scaling3DScale = 1.0f;
            RenderingServer.ViewportSetMeasureRenderTime(vp.GetViewportRid(), true);
        }

        /// <summary>
        /// 本番の GLB の背景・光：Unity 版 KMX の描画の設定に合わせる。
        /// 空＝Unity 既定の Procedural Sky に近い ProceduralSkyMaterial、環境光は空から・強さ 1、トーンマップ Linear、
        /// ポストプロセス（グロー・SSAO・SSR・SSIL・SDFGI・ボリュメトリックフォグ・フォグ）はすべて切。
        /// 光は平行光源 2 つ：場面に固定の 0.3（Unity の既定の向き (50, -30, 0)）と、カメラの子のヘッドライト 0.2。
        /// skyLightOnly：カメラと一緒に回る光を空に入れない（空の光の向きが毎フレーム変わり、空を描き直すのを避ける）
        /// </summary>
        public static void BuildUnityWorld(Node worldParent, Camera3D camera, bool shadow, bool skyLightOnly)
        {
            var env = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Sky,
                Sky = new Sky { SkyMaterial = new ProceduralSkyMaterial() },
                AmbientLightSource = Godot.Environment.AmbientSource.Sky,
                AmbientLightEnergy = 1.0f,
                ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
                TonemapMode = Godot.Environment.ToneMapper.Linear,
                GlowEnabled = false,
                SsaoEnabled = false,
                SsrEnabled = false,
                SsilEnabled = false,
                SdfgiEnabled = false,
                FogEnabled = false,
                VolumetricFogEnabled = false,
            };
            worldParent.AddChild(new WorldEnvironment { Environment = env });

            // Unity の向き (50, -30, 0) の前方は Unity で (-0.321, -0.766, 0.557)。Godot の座標へは Kmx.Bridge で直す
            var dir = Kmx.Bridge.GodotCoords.UnityToGodot(new Vector3(-0.3214f, -0.7660f, 0.5567f)).Normalized();
            var sun = new DirectionalLight3D { Name = "Sun", LightEnergy = 0.3f, ShadowEnabled = shadow };
            worldParent.AddChild(sun);
            sun.LookAtFromPosition(-dir, Vector3.Zero, Vector3.Up);

            // ヘッドライト：カメラの子で、カメラの向き（-Z）を照らす
            var head = new DirectionalLight3D { Name = "Headlight", LightEnergy = 0.2f, ShadowEnabled = false };
            if (skyLightOnly) head.SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly;
            camera.AddChild(head);
        }

        /// <summary>Unity 版と同じ線の材質：unshaded・黒・アルファ 0.5（1 ピクセル）</summary>
        public static readonly StandardMaterial3D AlphaLineMaterial = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0, 0, 0, 0.5f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };

        /// <summary>不透明の暗い灰の線（gray は sRGB の明るさ）。不透明なので並べ替えがなく、同じメッシュの線は自動でまとめて描ける</summary>
        public static StandardMaterial3D OpaqueLineMaterial(float gray) => new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(gray, gray, gray),
            Transparency = BaseMaterial3D.TransparencyEnum.Disabled,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };

        /// <summary>GLB の線（Lines・LineStrip）の材質を替える。メッシュのリソースの材質を替えるので、使い回しは崩さない</summary>
        public static void SetLineMaterial(Node root, Material mat)
        {
            var done = new HashSet<Mesh>();
            foreach (var mi in Walk(root).OfType<MeshInstance3D>())
            {
                if (mi.Mesh is not ArrayMesh am || !done.Add(am)) continue;
                for (int i = 0; i < am.GetSurfaceCount(); i++)
                {
                    var prim = am.SurfaceGetPrimitiveType(i);
                    if (prim is Mesh.PrimitiveType.Lines or Mesh.PrimitiveType.LineStrip) am.SurfaceSetMaterial(i, mat);
                }
            }
        }

        /// <summary>
        /// 三角の面の索引を頂点キャッシュ向けに並べ替える（GenerateScene の前に ImporterMesh で）。
        /// 頂点の並びは変えず、索引だけを替える。線の面・索引のない面はそのまま戻す（材質・名前・圧縮の印も戻す）。
        /// 並べ替えた面の数を返す
        /// </summary>
        public static int OptimizeIndices(GltfState state)
        {
            int optimized = 0;
            foreach (var gm in state.GetMeshes())
            {
                var im = gm.Mesh;
                if (im == null) continue;
                int n = im.GetSurfaceCount();
                var surfs = new List<(Mesh.PrimitiveType prim, Godot.Collections.Array arr, Godot.Collections.Array<Godot.Collections.Array> blend, Material mat, string name, Mesh.ArrayFormat flags)>();
                bool any = false;
                for (int i = 0; i < n; i++)
                {
                    var prim = im.GetSurfacePrimitiveType(i);
                    var arr = im.GetSurfaceArrays(i);
                    var blend = new Godot.Collections.Array<Godot.Collections.Array>();
                    for (int b = 0; b < im.GetBlendShapeCount(); b++) blend.Add(im.GetSurfaceBlendShapeArrays(i, b));
                    var flags = (Mesh.ArrayFormat)im.GetSurfaceFormat(i) & Mesh.ArrayFormat.FlagCompressAttributes;
                    if (prim == Mesh.PrimitiveType.Triangles && arr[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil
                        && arr[(int)Mesh.ArrayType.Index].AsInt32Array().Length > 0)
                    {
                        var st = new SurfaceTool();
                        st.CreateFromArrays(arr, prim);
                        st.OptimizeIndicesForCache();
                        var opt = st.CommitToArrays();
                        var idx = opt[(int)Mesh.ArrayType.Index].AsInt32Array();
                        if (idx.Length == arr[(int)Mesh.ArrayType.Index].AsInt32Array().Length
                            && opt[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length == arr[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length)
                        {
                            arr[(int)Mesh.ArrayType.Index] = idx;
                            any = true;
                            optimized++;
                        }
                    }
                    surfs.Add((prim, arr, blend, im.GetSurfaceMaterial(i), im.GetSurfaceName(i), flags));
                }
                if (!any) continue;
                var blendNames = Enumerable.Range(0, im.GetBlendShapeCount()).Select(b => im.GetBlendShapeName(b)).ToList();
                var blendMode = im.GetBlendShapeMode();
                im.Clear();
                foreach (var bn in blendNames) im.AddBlendShape(bn);
                im.SetBlendShapeMode(blendMode);
                foreach (var s in surfs) im.AddSurface(s.prim, s.arr, s.blend, null, s.mat, s.name, (ulong)s.flags);
            }
            return optimized;
        }
    }
}
