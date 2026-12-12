// SolidWorks の組立から読んだ物（SwModel）で、Pixyz の prefab と同じ形のプレハブを作る（Pixyz の API は使わない）
//   木の名前：<組立>/<組立>.sldasm/<組立>/<構成>/<部品-番号>/…/体。.sldasm の節は Y 軸まわり 180°、ほかは SolidWorks の置き方を Z 反転
//   体ごとに MeshFilter・MeshRenderer。サブメッシュは面の色ごとの三角形、最後に稜線（MeshTopology.Lines。頂点は三角形と別の範囲）
//   材質は色ごとに 1 つ（KMX が読み込みの後にシェーダーを置き換える：_Surface で不透明・透けを分け、名前に "Default Line Material" の物は線）
//   Metadata（Pixyz Unity SDK の部品）は Pixyz と同じ節・同じ名前・同じ並びで付ける（UniqueID の値は Pixyz とは別の通し番号）
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using PixyzMetadata = UnityEngine.Pixyz.UnitySDK.Components.Metadata;

namespace Kmx.SwImport
{
    public sealed class SwBuildStats
    {
        public int Nodes, Bodies, Renderers, UniqueMeshes, Materials, MetaNodes;
        public long Triangles, Lines, Vertices;
        public string PrefabPath, DataPath;
    }

    static class SwPrefabBuilder
    {
        const string LineMaterialName = "Default Line Material";

        sealed class Ctx
        {
            public SwModel M;
            public Dictionary<SwNode, List<(SwBody body, SwMesh mesh)>> Meshes;
            public Dictionary<string, Material> Mats = new Dictionary<string, Material>();
            public Dictionary<string, Mesh> MeshCache = new Dictionary<string, Mesh>();
            public Dictionary<SwMesh, int> MeshIds = new Dictionary<SwMesh, int>();
            public Material Line;
            public Shader Opaque, Transparent;
            public int UniqueId;
            public SwBuildStats St = new SwBuildStats();
        }

        /// プレハブを作る。outDir は Assets の下のフォルダ（Assets/... の形）。lineTemplate があれば線の材質の値を写す
        public static SwBuildStats Build(SwModel M, Dictionary<SwNode, List<(SwBody body, SwMesh mesh)>> meshes, string outDir, Material lineTemplate)
        {
            var c = new Ctx { M = M, Meshes = meshes };
            c.Opaque = Shader.Find("Shader Graphs/OpaqueShader") ?? Shader.Find("Universal Render Pipeline/Lit");
            c.Transparent = Shader.Find("Shader Graphs/TransparentShader") ?? Shader.Find("Universal Render Pipeline/Lit");
            var lines = Shader.Find("Shader Graphs/LinesShader") ?? Shader.Find("Universal Render Pipeline/Unlit");
            c.Line = new Material(lines) { name = LineMaterialName };
            if (lineTemplate != null)
            {
                c.Line.CopyPropertiesFromMaterial(lineTemplate);
            }
            else
            {
                if (c.Line.HasProperty("_Color")) c.Line.SetColor("_Color", Color.black);
                if (c.Line.HasProperty("_Alpha")) c.Line.SetFloat("_Alpha", 0.5f);
            }

            var rootGo = Make(c, M.Asm.Root, null);
            try
            {
                Directory.CreateDirectory(outDir);
                string name = M.Asm.Root.Name;
                string dataPath = AssetDatabase.GenerateUniqueAssetPath($"{outDir}/{name}_data.asset");
                string prefabPath = $"{outDir}/{name}.prefab";
                // メッシュと材質は 1 つのファイルにまとめる（最初のメッシュを主にして、残りを足す）
                var assets = new List<UnityEngine.Object>();
                assets.AddRange(c.MeshCache.Values.Distinct());
                assets.AddRange(c.Mats.Values);
                assets.Add(c.Line);
                if (assets.Count > 0)
                {
                    AssetDatabase.CreateAsset(assets[0], dataPath);
                    for (int i = 1; i < assets.Count; i++)
                    {
                        AssetDatabase.AddObjectToAsset(assets[i], dataPath);
                    }
                    AssetDatabase.SaveAssets();
                }
                PrefabUtility.SaveAsPrefabAsset(rootGo, prefabPath, out bool ok);
                if (!ok) throw new Exception("プレハブを保存できませんでした：" + prefabPath);
                c.St.PrefabPath = prefabPath;
                c.St.DataPath = dataPath;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(rootGo);
            }
            c.St.UniqueMeshes = c.MeshCache.Values.Distinct().Count();
            c.St.Materials = c.Mats.Count;
            return c.St;
        }

        static GameObject Make(Ctx c, SwNode n, Transform parent)
        {
            var go = new GameObject(n.Name);
            c.St.Nodes++;
            var t = go.transform;
            if (parent != null) t.SetParent(parent, false);
            if (n.RawPos != null)
            {
                var p = SwModel.ToUnityPos(n.RawPos);
                var q = SwModel.ToUnityRot(n.RawRot);
                t.localPosition = new Vector3((float)p[0], (float)p[1], (float)p[2]);
                t.localRotation = new Quaternion((float)q[0], (float)q[1], (float)q[2], (float)q[3]);
            }
            else if (n.Name.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) && n.Parent != null && n.Parent.Parent == null)
            {
                // .sldasm の節は Y 軸まわり 180°（Pixyz の prefab と同じ）
                t.localRotation = new Quaternion(0, 1, 0, 0);
            }
            AddMeta(c, n, go);
            if (n.IsPart && c.Meshes.TryGetValue(n, out var list))
            {
                foreach (var (body, mesh) in list)
                {
                    GameObject bgo;
                    if (body.Kind == "direct")
                    {
                        bgo = go;
                    }
                    else
                    {
                        bgo = new GameObject(body.Name);
                        bgo.transform.SetParent(t, false);
                        c.St.Nodes++;
                        if (body.Kind != "mesh")
                        {
                            // 体の節の Metadata は UniqueID だけ（Mesh_n には無い）＝ Pixyz と同じ
                            SetMeta(bgo, new List<(string, string)> { ("UniqueID", NextId(c)) });
                            c.St.MetaNodes++;
                        }
                    }
                    AddBody(c, n, bgo, mesh);
                }
            }
            foreach (var k in n.Kids) Make(c, k, t);
            return go;
        }

        static string NextId(Ctx c) => (++c.UniqueId).ToString(CultureInfo.InvariantCulture);

        /// 部品・組立の節の Metadata（Pixyz の並び）
        ///   部品：UniqueID・Component Type・ファイルの性質（名前の順）…・FilePath
        ///   組立：Assembly type・Component Type・ファイルの性質…・FilePath・UniqueID
        ///   手元にファイルが無い：UniqueID・FilePath
        static void AddMeta(Ctx c, SwNode n, GameObject go)
        {
            if (n.FilePath == null) return;
            var kv = new List<(string, string)>();
            if (c.M.Meta.TryGetValue(n, out var props))
            {
                var sorted = props.Where(p => p.k != "FilePath" && p.k != "UniqueID").OrderBy(p => p.k, StringComparer.Ordinal).ToList();
                if (n.IsAsm)
                {
                    kv.Add(("Assembly type", "0"));
                    kv.Add(("Component Type", "0"));
                    kv.AddRange(sorted);
                    kv.Add(("FilePath", n.FilePath));
                    kv.Add(("UniqueID", NextId(c)));
                }
                else
                {
                    kv.Add(("UniqueID", NextId(c)));
                    kv.Add(("Component Type", "0"));
                    kv.AddRange(sorted);
                    kv.Add(("FilePath", n.FilePath));
                }
            }
            else
            {
                kv.Add(("UniqueID", NextId(c)));
                kv.Add(("FilePath", n.FilePath));
            }
            SetMeta(go, kv);
            c.St.MetaNodes++;
        }

        static void SetMeta(GameObject go, List<(string k, string v)> kv)
        {
            var md = go.AddComponent<PixyzMetadata>();
            md.setProperties(new PixyzMetadata.Properties(kv.Select(x => x.k).ToArray(), kv.Select(x => x.v).ToArray()));
        }

        static string Hex(double[] rgb, double a)
        {
            int B(double v) => Math.Max(0, Math.Min(255, (int)Math.Round(v * 255)));
            return $"{B(rgb[0]):x2}{B(rgb[1]):x2}{B(rgb[2]):x2}{AlphaByte(a):x2}";
        }

        /// 不透明度の 0〜255。Pixyz と同じく切り捨て（透明度 0.75 → 63＝0.247）
        static int AlphaByte(double a) => Math.Max(0, Math.Min(255, (int)Math.Floor(a * 255 + 1e-6)));

        static Material Mat(Ctx c, double[] rgb, double a)
        {
            string key = Hex(rgb, a);
            if (c.Mats.TryGetValue(key, out var m)) return m;
            bool transparent = AlphaByte(a) < 255;
            m = new Material(transparent ? c.Transparent : c.Opaque) { name = "Color #" + key };
            var col = new Color((float)rgb[0], (float)rgb[1], (float)rgb[2], AlphaByte(a) / 255f);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", col);
            if (m.HasProperty("_Color")) m.SetColor("_Color", col);
            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", transparent ? 1f : 0f);
            if (transparent) m.renderQueue = (int)RenderQueue.Transparent;
            c.Mats[key] = m;
            return m;
        }

        /// 体 1 つ：面の色でサブメッシュを分け（出てきた順）、最後に稜線
        static void AddBody(Ctx c, SwNode part, GameObject go, SwMesh sm)
        {
            var shape = c.M.ShapeOf[part];
            var (prgb, palpha) = c.M.Colors.TryGetValue(part, out var pc) ? pc : (SwModel.DEFAULT_RGB, 1.0);
            c.M.FaceColors.TryGetValue(part, out var faceCols);
            int nt = sm.TriCount;
            var keys = new List<string>();
            var mats = new List<Material>();
            var triGroup = new int[nt];
            var faceGroup = new Dictionary<int, int>();
            for (int t = 0; t < nt; t++)
            {
                int fi = sm.TriFace[t];
                if (!faceGroup.TryGetValue(fi, out int g))
                {
                    double[] rgb = prgb;
                    var fk = shape.Faces[fi].Key;
                    if (faceCols != null && fk != null && faceCols.TryGetValue(fk, out var fc)) rgb = fc;
                    string key = Hex(rgb, palpha);
                    g = keys.IndexOf(key);
                    if (g < 0) { g = keys.Count; keys.Add(key); mats.Add(Mat(c, rgb, palpha)); }
                    faceGroup[fi] = g;
                }
                triGroup[t] = g;
            }
            if (!c.MeshIds.TryGetValue(sm, out int mid)) { mid = c.MeshIds.Count + 1; c.MeshIds[sm] = mid; }
            // 同じ形・同じ分け方なら同じメッシュを使う
            string sig = mid + "|" + string.Join(",", faceGroup.OrderBy(kv => kv.Key).Select(kv => kv.Key + ":" + kv.Value));
            if (!c.MeshCache.TryGetValue(sig, out var mesh))
            {
                mesh = MakeMesh(sm, triGroup, keys.Count);
                mesh.name = "Mesh " + (c.MeshCache.Count + 1);
                c.MeshCache[sig] = mesh;
            }
            bool hasLines = sm.Lines.Length > 0;
            if (hasLines) mats.Add(c.Line);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = mats.ToArray();
            c.St.Bodies++;
            c.St.Renderers++;
            c.St.Triangles += nt;
            c.St.Lines += sm.LineCount;
            c.St.Vertices += sm.V.Length / 3 + sm.LineV.Length / 3;
        }

        static Mesh MakeMesh(SwMesh sm, int[] triGroup, int groups)
        {
            int nv = sm.V.Length / 3, nl = sm.LineV.Length / 3;
            bool hasLines = sm.Lines.Length > 0;
            var verts = new Vector3[nv + (hasLines ? nl : 0)];
            var norms = new Vector3[verts.Length];
            for (int i = 0; i < nv; i++)
            {
                verts[i] = new Vector3(sm.V[3 * i], sm.V[3 * i + 1], sm.V[3 * i + 2]);
                norms[i] = new Vector3(sm.N[3 * i], sm.N[3 * i + 1], sm.N[3 * i + 2]);
            }
            if (hasLines)
            {
                for (int i = 0; i < nl; i++)
                {
                    verts[nv + i] = new Vector3(sm.LineV[3 * i], sm.LineV[3 * i + 1], sm.LineV[3 * i + 2]);
                }
            }
            var mesh = new Mesh();
            mesh.indexFormat = verts.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.subMeshCount = groups + (hasLines ? 1 : 0);
            var lists = new List<int>[groups];
            for (int g = 0; g < groups; g++) lists[g] = new List<int>();
            for (int t = 0; t < triGroup.Length; t++)
            {
                var l = lists[triGroup[t]];
                l.Add(sm.Tris[3 * t]); l.Add(sm.Tris[3 * t + 1]); l.Add(sm.Tris[3 * t + 2]);
            }
            for (int g = 0; g < groups; g++) mesh.SetTriangles(lists[g], g, false);
            if (hasLines)
            {
                var li = new int[sm.Lines.Length];
                for (int i = 0; i < li.Length; i++) li[i] = sm.Lines[i] + nv;
                mesh.SetIndices(li, MeshTopology.Lines, groups, false);
            }
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
