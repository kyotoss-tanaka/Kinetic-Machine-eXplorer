using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// 隠す部品の一覧（--hidden-list）。Unity 版 KMX で非表示になっている部品の、いちばん上のノードの経路が 1 行に 1 つ
    /// （CAD\Test\eval_unity\hidden_paths.txt。unity 側が KMX の HiddenUnitInfo を当てた結果から作った物）。
    /// 経路は GLB のいちばん上のノードの名前から、glTF の元の名前（GltfNode.OriginalName）を "/" でつないだ形。
    /// 同じ経路に当たるノード（同じ名前の兄弟）は全部隠す（KMX は名前で当てるため）。
    /// 隠すのは見えなくするのではなく、場面から外す（Unity は無効にしているので、描画にもカリングにも入らない形に合わせる）。
    /// </summary>
    public sealed class HiddenList
    {
        readonly HashSet<string> _paths = new(StringComparer.Ordinal);
        public int Lines => _paths.Count;
        public string Error;

        // 外した数（外す前に数える）
        public int RemovedRoots, RemovedNodes, RemovedInstances;
        public long RemovedTriangles, RemovedLineSegments;
        public readonly HashSet<string> MatchedPaths = new(StringComparer.Ordinal);

        public static HiddenList Load(string path)
        {
            var h = new HiddenList();
            try
            {
                foreach (var raw in File.ReadAllLines(path))
                {
                    var l = raw.Trim().TrimStart('﻿');
                    if (l.Length > 0) h._paths.Add(l);
                }
            }
            catch (Exception e) { h.Error = e.Message; }
            return h;
        }

        /// <summary>GLB 1 本に当てて、当たったノード（とその下）を場面から外す</summary>
        public void Apply(GltfState state, Func<Mesh, int, long> triangles, Func<Mesh, int, long> lineSegments)
        {
            var nodes = state.GetNodes();
            var paths = new string[nodes.Count];
            string PathOf(int i)
            {
                if (paths[i] != null) return paths[i];
                var p = nodes[i].Parent;
                return paths[i] = (p >= 0 ? PathOf(p) + "/" : "") + nodes[i].OriginalName;
            }

            var hit = new List<Node>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var p = PathOf(i);
                if (!_paths.Contains(p)) continue;
                MatchedPaths.Add(p);
                if (Kmx.Shared.CadScene.SceneNode(state, i) is Node n) hit.Add(n);
            }

            // 外側から外す（外した物の下に当たった物は、外側と一緒に消える）
            var set = new HashSet<Node>(hit);
            foreach (var n in hit)
            {
                bool underOther = false;
                for (var x = n.GetParent(); x != null; x = x.GetParent())
                    if (set.Contains(x)) { underOther = true; break; }
                if (underOther) continue;

                RemovedRoots++;
                foreach (var d in Walk(n))
                {
                    RemovedNodes++;
                    if (d is MeshInstance3D mi && mi.Mesh != null && mi.Mesh.GetSurfaceCount() > 0)
                    {
                        RemovedInstances++;
                        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                        {
                            RemovedTriangles += triangles(mi.Mesh, s);
                            RemovedLineSegments += lineSegments(mi.Mesh, s);
                        }
                    }
                }
                n.GetParent()?.RemoveChild(n);
                n.Free();
            }
        }

        static IEnumerable<Node> Walk(Node n)
        {
            yield return n;
            foreach (var c in n.GetChildren())
                foreach (var d in Walk(c)) yield return d;
        }
    }
}
