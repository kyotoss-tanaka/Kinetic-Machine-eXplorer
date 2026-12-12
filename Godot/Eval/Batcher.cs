using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// 同じメッシュのリソースを使う部品を MultiMesh にまとめて描く試し（--batch）。
    ///   none   … まとめない（基準）
    ///   static … 固定部だけまとめ、可動部は今までどおり 1 つずつ
    ///   all    … 全部まとめ、可動部のインスタンスの位置は毎フレーム書き直す
    /// まとめる単位は「同じメッシュのリソース」。材質はメッシュの面に付いているので、そのまま。線の面も同じメッシュの中にあるので一緒にまとまる。
    /// 2 つ以上が使うメッシュだけまとめる（1 つしか使わない物は今までどおり）。
    /// まとめた元の部品は、ノードは残して（選ぶ・位置を測るのに使えるように）、描くのだけ止める（子は止めない）。
    /// </summary>
    public sealed class Batcher
    {
        public int MultiMeshes, BatchedInstances, SingleInstances;
        public int MovableInstances, MovableInBatches;

        // all の時、可動部のインスタンスの行き先（MultiMesh と番号と元の部品）
        readonly List<(MultiMesh mm, int index, MeshInstance3D mi)> _moving = new();

        public static bool IsUnder(Node n, HashSet<Node3D> roots)
        {
            for (var x = n; x != null; x = x.GetParent())
                if (x is Node3D x3 && roots.Contains(x3)) return true;
            return false;
        }

        public void Build(Node3D modelRoot, HashSet<Node3D> movableRoots, string mode)
        {
            // 隠した物（KMX の非表示）は描かないので、まとめる対象にも入れない
            var all = Walk(modelRoot).OfType<MeshInstance3D>().Where(mi => mi.Mesh != null && mi.Mesh.GetSurfaceCount() > 0 && mi.IsVisibleInTree()).ToList();
            var movable = new HashSet<MeshInstance3D>(all.Where(mi => IsUnder(mi, movableRoots)));
            MovableInstances = movable.Count;
            if (mode == "none")
            {
                SingleInstances = all.Count;
                return;
            }

            var targets = mode == "static" ? all.Where(mi => !movable.Contains(mi)) : all;
            var groups = targets.GroupBy(mi => mi.Mesh).Where(g => g.Count() >= 2).ToList();
            var batches = new Node3D { Name = "Batches" };
            modelRoot.AddChild(batches);

            foreach (var g in groups)
            {
                var list = g.ToList();
                var mm = new MultiMesh
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    Mesh = g.Key,
                    InstanceCount = list.Count,
                };
                for (int i = 0; i < list.Count; i++)
                {
                    var mi = list[i];
                    mm.SetInstanceTransform(i, modelRoot.GlobalTransform.AffineInverse() * mi.GlobalTransform);
                    // この部品だけ描くのを止める（Visible＝false は子まで隠すので使わない）
                    RenderingServer.InstanceSetVisible(mi.GetInstance(), false);
                    if (movable.Contains(mi)) _moving.Add((mm, i, mi));
                }
                batches.AddChild(new MultiMeshInstance3D { Multimesh = mm });
                MultiMeshes++;
                BatchedInstances += list.Count;
            }
            SingleInstances = all.Count - BatchedInstances;
            MovableInBatches = _moving.Count;
        }

        /// <summary>all の時、動いた可動部の位置を MultiMesh に書き写す（毎フレーム）</summary>
        public void SyncMoving(Node3D modelRoot)
        {
            if (_moving.Count == 0) return;
            var inv = modelRoot.GlobalTransform.AffineInverse();
            foreach (var (mm, index, mi) in _moving) mm.SetInstanceTransform(index, inv * mi.GlobalTransform);
        }

        static IEnumerable<Node> Walk(Node n)
        {
            yield return n;
            foreach (var c in n.GetChildren())
                foreach (var d in Walk(c)) yield return d;
        }
    }

    /// <summary>
    /// 可動部を小さく回す（KMX で機構が動いている時の重さを見るため）。
    /// 可動部の根ごとに、自分の原点でローカルの Y のまわりに ±5°（0.5 Hz、根ごとに位相をずらす）。
    /// </summary>
    public sealed class Mover
    {
        readonly List<(Node3D node, Transform3D baseLocal, float phase)> _roots = new();

        public Mover(IEnumerable<Node3D> roots)
        {
            int i = 0;
            foreach (var r in roots) _roots.Add((r, r.Transform, i++ * 0.7f));
        }

        public int Count => _roots.Count;

        public void Update(double t)
        {
            foreach (var (node, baseLocal, phase) in _roots)
            {
                var a = Mathf.DegToRad(5f) * Mathf.Sin((float)(Math.Tau * 0.5 * t) + phase);
                node.Transform = baseLocal * new Transform3D(new Basis(Vector3.Up, a), Vector3.Zero);
            }
        }
    }
}
