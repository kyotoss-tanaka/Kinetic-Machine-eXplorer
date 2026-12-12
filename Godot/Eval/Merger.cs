using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// 固定部をくっつける試し（--merge-static）。可動部に入らない、表示している部品の面を、材質ごとに 1 つのメッシュにくっつける
    /// （ワールドの位置で頂点を焼き込む。三角形と線は別のメッシュ）。
    ///   a … 場面全体で材質ごとに 1 つ
    ///   b … 空間の格子（--merge-cell。既定 1m。部品の外形の中心で決める）ごとに、材質ごとに 1 つ（カメラの外を描かずに済むか見るため）
    /// 頂点が 65,535 を超えると、Godot は索引を 32bit にする（分けない）。
    /// 元の部品のノードは場面に残し（選ぶ・隠すのに使えるように）、描くのだけ止める（子は止めない）。
    /// GLB は頂点の位置・法線・索引だけ（UV・接線・頂点色なし）なので、その 3 つをくっつける。
    /// </summary>
    public sealed class Merger
    {
        public int MergedMeshes, MergedSurfaces, SourceInstances, SourceSurfaces;
        public long MergedVertices, MergedTriangles, MergedLineSegments, SourceUniqueVertices;
        public int Cells;

        /// <summary>くっつけた 1 つの MeshInstance3D ごとの、元の部品の一番大きい外形（最大の辺, m）・部品の数・三角形・線分（小さい部品を描かない時に使う）</summary>
        public readonly List<(MeshInstance3D node, float maxSize, int parts, long tris, long lines)> Groups = new();
        /// <summary>くっつけて、描くのを止めた元の部品</summary>
        public readonly HashSet<MeshInstance3D> MergedSources = new();

        /// <summary>
        /// 入れると、部品の番号（Parts の何番目か）を頂点の CUSTOM0 に入れ、材質を MaterialMap で替える
        /// （部品ごとに隠す・選んだ色にするため。Kmx.Shared.PartShader）。入れない時は今まで通り
        /// </summary>
        public bool PartIds;
        public Func<Material, Material> MaterialMap;
        /// <summary>PartIds の時の、番号順の部品</summary>
        public readonly List<MeshInstance3D> Parts = new();
        public readonly Dictionary<MeshInstance3D, int> PartIndex = new();

        /// <summary>部品の大きさ（ワールドの外形の一番長い辺）。Unity の小さいメッシュを消す時と同じ取り方</summary>
        public static float WorldSize(VisualInstance3D vi)
        {
            var s = (vi.GlobalTransform * vi.GetAabb()).Size;
            return Mathf.Max(Mathf.Max(s.X, s.Y), s.Z);
        }

        /// <summary>大きさの段（2 倍ごと）</summary>
        static int SizeTier(float size) => Mathf.FloorToInt(Mathf.Log(Mathf.Max(size, 1e-4f)) / Mathf.Log(2f));

        sealed class Bucket
        {
            public readonly List<Vector3> Pos = new();
            public readonly List<Vector3> Nrm = new();
            public readonly List<int> Idx = new();
            public readonly List<float> Ids = new();
            public bool HasNormals = true;
        }

        /// <param name="sizeTiers">true なら、格子の中をさらに部品の大きさの段（2 倍ごと）で分ける（小さい部品を描かない時に、段ごとに距離を付けるため）</param>
        public void Build(Node3D modelRoot, HashSet<Node3D> movableRoots, string mode, float cell, bool sizeTiers = false)
        {
            var inv = modelRoot.GlobalTransform.AffineInverse();
            var items = Walk(modelRoot).OfType<MeshInstance3D>()
                .Where(mi => mi.Mesh != null && mi.Mesh.GetSurfaceCount() > 0 && mi.IsVisibleInTree() && !Batcher.IsUnder(mi, movableRoots))
                .ToList();

            // 面の中身は同じメッシュの間で使い回すので、1 回だけ取り出す
            var arraysCache = new Dictionary<(Mesh, int), Godot.Collections.Array>();
            Godot.Collections.Array ArraysOf(Mesh m, int s)
            {
                if (!arraysCache.TryGetValue((m, s), out var a))
                {
                    a = m.SurfaceGetArrays(s);
                    arraysCache[(m, s)] = a;
                    SourceUniqueVertices += a[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                }
                return a;
            }

            // (格子, 大きさの段, 材質, 三角か線) ごとに集める。(格子, 段) ごとに、一番大きい部品の大きさと部品の数も取る
            var buckets = new Dictionary<(Vector3I cell, int tier, Material mat, Mesh.PrimitiveType prim), Bucket>();
            var groupInfo = new Dictionary<(Vector3I cell, int tier), (float maxSize, int parts)>();
            foreach (var mi in items)
            {
                var mesh = mi.Mesh;
                var xf = inv * mi.GlobalTransform;
                var nb = xf.Basis.Inverse().Transposed();   // 法線は逆転置で直す（縮み・伸びがあっても向きが合うように）
                var c = Vector3I.Zero;
                if (mode == "b")
                {
                    var center = (xf * mi.GetAabb()).GetCenter();
                    c = new Vector3I(Mathf.FloorToInt(center.X / cell), Mathf.FloorToInt(center.Y / cell), Mathf.FloorToInt(center.Z / cell));
                }
                SourceInstances++;
                float size = WorldSize(mi);
                int tier = sizeTiers ? SizeTier(size) : 0;
                groupInfo.TryGetValue((c, tier), out var gi);
                groupInfo[(c, tier)] = (Mathf.Max(gi.maxSize, size), gi.parts + 1);
                MergedSources.Add(mi);
                float partId = 0;
                if (PartIds)
                {
                    partId = Parts.Count;
                    PartIndex[mi] = Parts.Count;
                    Parts.Add(mi);
                }

                for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                {
                    var prim = mesh is ArrayMesh am ? am.SurfaceGetPrimitiveType(s) : Mesh.PrimitiveType.Triangles;
                    if (prim == Mesh.PrimitiveType.LineStrip || prim == Mesh.PrimitiveType.TriangleStrip) continue;   // この GLB には無い
                    SourceSurfaces++;
                    var mat = mi.GetActiveMaterial(s);
                    var key = (c, tier, mat, prim);
                    if (!buckets.TryGetValue(key, out var b)) buckets[key] = b = new Bucket();

                    var a = ArraysOf(mesh, s);
                    var v = a[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var nv = a[(int)Mesh.ArrayType.Normal];
                    var n = nv.VariantType == Variant.Type.PackedVector3Array ? nv.AsVector3Array() : null;
                    var iv = a[(int)Mesh.ArrayType.Index];
                    var ix = iv.VariantType == Variant.Type.PackedInt32Array ? iv.AsInt32Array() : null;

                    int baseIndex = b.Pos.Count;
                    for (int k = 0; k < v.Length; k++)
                    {
                        b.Pos.Add(xf * v[k]);
                        if (PartIds) b.Ids.Add(partId);
                        if (n != null && n.Length == v.Length) b.Nrm.Add((nb * n[k]).Normalized());
                        else b.HasNormals = false;
                    }
                    if (ix != null) foreach (var i in ix) b.Idx.Add(baseIndex + i);
                    else for (int k = 0; k < v.Length; k++) b.Idx.Add(baseIndex + k);
                }
                // この部品だけ描くのを止める（Visible＝false は子まで隠すので使わない）
                RenderingServer.InstanceSetVisible(mi.GetInstance(), false);
            }

            // (格子, 大きさの段) ごとに 1 つの MeshInstance3D（材質ごと・三角と線ごとに面を分ける）
            var merged = new Node3D { Name = "Merged" };
            modelRoot.AddChild(merged);
            // Godot の 1 つのメッシュの面は 256 まで（RenderingServer の MAX_MESH_SURFACES）なので、それを超える時は分ける
            const int maxSurfaces = 256;
            foreach (var g in buckets.GroupBy(kv => (kv.Key.cell, kv.Key.tier))
                         .SelectMany(cg => cg.Select((kv, i) => (kv, chunk: i / maxSurfaces))
                                             .GroupBy(x => (cg.Key, x.chunk), x => x.kv)))
            {
                var am = new ArrayMesh();
                long tris = 0, lines = 0;
                foreach (var (key, b) in g)
                {
                    var arr = new Godot.Collections.Array();
                    arr.Resize((int)Mesh.ArrayType.Max);
                    arr[(int)Mesh.ArrayType.Vertex] = b.Pos.ToArray();
                    if (b.HasNormals && b.Nrm.Count == b.Pos.Count) arr[(int)Mesh.ArrayType.Normal] = b.Nrm.ToArray();
                    arr[(int)Mesh.ArrayType.Index] = b.Idx.ToArray();
                    var flags = (Mesh.ArrayFormat)0;
                    if (PartIds)
                    {
                        arr[(int)Mesh.ArrayType.Custom0] = b.Ids.ToArray();
                        flags = (Mesh.ArrayFormat)((long)Mesh.ArrayCustomFormat.RFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift);
                    }
                    am.AddSurfaceFromArrays(key.prim, arr, null, null, flags);
                    am.SurfaceSetMaterial(am.GetSurfaceCount() - 1, MaterialMap != null ? MaterialMap(key.mat) : key.mat);
                    MergedSurfaces++;
                    MergedVertices += b.Pos.Count;
                    if (key.prim == Mesh.PrimitiveType.Triangles) { MergedTriangles += b.Idx.Count / 3; tris += b.Idx.Count / 3; }
                    else { MergedLineSegments += b.Idx.Count / 2; lines += b.Idx.Count / 2; }
                }
                var ((cellKey, tier), chunk) = g.Key;
                var mi = new MeshInstance3D { Mesh = am, Name = $"Cell_{cellKey.X}_{cellKey.Y}_{cellKey.Z}_t{tier}_{chunk}" };
                merged.AddChild(mi);
                var info = groupInfo[(cellKey, tier)];
                // 面が 256 を超えて分けた時は、部品の数を最初の 1 つにだけ数える
                Groups.Add((mi, info.maxSize, chunk == 0 ? info.parts : 0, tris, lines));
                MergedMeshes++;
            }
            Cells = buckets.Keys.Select(k => k.cell).Distinct().Count();
        }

        static IEnumerable<Node> Walk(Node n)
        {
            yield return n;
            foreach (var c in n.GetChildren())
                foreach (var d in Walk(c)) yield return d;
        }
    }
}
