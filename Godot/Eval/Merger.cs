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

        sealed class Bucket
        {
            public readonly List<Vector3> Pos = new();
            public readonly List<Vector3> Nrm = new();
            public readonly List<int> Idx = new();
            public bool HasNormals = true;
        }

        public void Build(Node3D modelRoot, HashSet<Node3D> movableRoots, string mode, float cell)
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

            // (格子, 材質, 三角か線) ごとに集める
            var buckets = new Dictionary<(Vector3I cell, Material mat, Mesh.PrimitiveType prim), Bucket>();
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

                for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                {
                    var prim = mesh is ArrayMesh am ? am.SurfaceGetPrimitiveType(s) : Mesh.PrimitiveType.Triangles;
                    if (prim == Mesh.PrimitiveType.LineStrip || prim == Mesh.PrimitiveType.TriangleStrip) continue;   // この GLB には無い
                    SourceSurfaces++;
                    var mat = mi.GetActiveMaterial(s);
                    var key = (c, mat, prim);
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
                        if (n != null && n.Length == v.Length) b.Nrm.Add((nb * n[k]).Normalized());
                        else b.HasNormals = false;
                    }
                    if (ix != null) foreach (var i in ix) b.Idx.Add(baseIndex + i);
                    else for (int k = 0; k < v.Length; k++) b.Idx.Add(baseIndex + k);
                }
                // この部品だけ描くのを止める（Visible＝false は子まで隠すので使わない）
                RenderingServer.InstanceSetVisible(mi.GetInstance(), false);
            }

            // 格子ごとに 1 つの MeshInstance3D（材質ごと・三角と線ごとに面を分ける）
            var merged = new Node3D { Name = "Merged" };
            modelRoot.AddChild(merged);
            // Godot の 1 つのメッシュの面は 256 まで（RenderingServer の MAX_MESH_SURFACES）なので、それを超える時は分ける
            const int maxSurfaces = 256;
            foreach (var g in buckets.GroupBy(kv => kv.Key.cell)
                         .SelectMany(cg => cg.Select((kv, i) => (kv, chunk: i / maxSurfaces))
                                             .GroupBy(x => (cg.Key, x.chunk), x => x.kv)))
            {
                var am = new ArrayMesh();
                foreach (var (key, b) in g)
                {
                    var arr = new Godot.Collections.Array();
                    arr.Resize((int)Mesh.ArrayType.Max);
                    arr[(int)Mesh.ArrayType.Vertex] = b.Pos.ToArray();
                    if (b.HasNormals && b.Nrm.Count == b.Pos.Count) arr[(int)Mesh.ArrayType.Normal] = b.Nrm.ToArray();
                    arr[(int)Mesh.ArrayType.Index] = b.Idx.ToArray();
                    am.AddSurfaceFromArrays(key.prim, arr);
                    am.SurfaceSetMaterial(am.GetSurfaceCount() - 1, key.mat);
                    MergedSurfaces++;
                    MergedVertices += b.Pos.Count;
                    if (key.prim == Mesh.PrimitiveType.Triangles) MergedTriangles += b.Idx.Count / 3;
                    else MergedLineSegments += b.Idx.Count / 2;
                }
                var (cellKey, chunk) = g.Key;
                merged.AddChild(new MeshInstance3D { Mesh = am, Name = $"Cell_{cellKey.X}_{cellKey.Y}_{cellKey.Z}_{chunk}" });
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
