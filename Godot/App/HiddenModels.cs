using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using Kmx.Shared;

namespace Kmx.App
{
    /// <summary>
    /// 非表示モデル。KMX と同じく、KMXTool が書き出す HiddenUnitInfo.json を読み、
    /// KMX の ParameterLoader.RenewHiddenObjs と非表示処理（SetActive(false)）を写して GLB のノードを隠す
    /// （refine-URP Assets/Scripts/Common/ParameterLoader.cs）：
    /// - 有効（disable が 0）で、カバー（kind 1＝線画の図を作る時だけ隠す。実行時は表示）でない行だけ使う
    /// - どの行もすべてのノードの名前に当てる（mode 0 一致・1 前方一致・2 後方一致・3 含まれている）
    /// - parent が空でなければ、場面の経路（名前を "/" でつないだ物）に parent が含まれている物だけ
    /// - ユニットの動作モデルそのものは隠さない（KMX の hiddenObjs.Remove(moveObject)。親が隠れれば一緒に隠れるのも KMX と同じ）
    /// 隠し方は、見えなくするのではなく場面から外す（Unity は無効にしているので、描画にもカリングにも入らない形に合わせる）。
    /// 外すのは、ユニットの入れ物・拡張機構の親子を組んだ後（Mark で印を付け、RemovePending で外す。KMX は無効の物も入れて組むため）。
    /// ノードの名前は glTF の元の名前（GltfNode.OriginalName）。KMX の GameObject の名前と同じ。
    /// 重なりの組立を隠す行（KMXTool の DuplicateFinder が足す行）も、HiddenUnitInfo.json に入っているのでそのまま当たる。
    /// </summary>
    public sealed class HiddenModels
    {
        sealed class Row
        {
            public string mechId { get; set; }
            public string name { get; set; }
            public string parent { get; set; }
            public int mode { get; set; }
            public int disable { get; set; }
            public int kind { get; set; }
        }

        readonly List<Row> _rows = new();
        public int RowsTotal { get; private set; }
        public int RowsUsed => _rows.Count;
        public int RowsCover { get; private set; }
        public string Error { get; private set; }

        // 外した数（外す前に数える）
        public int RemovedRoots, RemovedNodes, RemovedInstances, KeptMotionModels;
        public long RemovedTriangles, RemovedLineSegments;
        /// <summary>外した根の経路（GLB のいちばん上のノードから、元の名前を "/" でつないだ物）</summary>
        public readonly List<string> RemovedPaths = new();

        public static HiddenModels Load(string path)
        {
            var h = new HiddenModels();
            try
            {
                var rows = JsonSerializer.Deserialize<List<Row>>(File.ReadAllText(path)) ?? new List<Row>();
                h.RowsTotal = rows.Count;
                h.RowsCover = rows.Count(r => r.kind == 1);
                // KMX：if (!m.isEnable || m.isCover) continue;
                h._rows.AddRange(rows.Where(r => r.disable == 0 && r.kind != 1 && r.name != null));
            }
            catch (Exception e) { h.Error = e.Message; }
            return h;
        }

        /// <summary>
        /// GLB 1 本に当てて、当たったノードを外す物として取っておき、外す数を数える（外すのは RemovePending）。keep は隠さないノード（ユニットの動作モデル）。
        /// KMX は非表示を無効にするだけで、ユニットの入れ物・拡張機構の親子（腕に付ける部品の数え方も）は非表示の部品も含めて組むので、
        /// 外すのはそれを組んだ後にする
        /// </summary>
        public void Mark(GltfState state, HashSet<Node3D> keep)
        {
            var nodes = state.GetNodes();
            var paths = new string[nodes.Count];
            string PathOf(int i)
            {
                if (paths[i] != null) return paths[i];
                var p = nodes[i].Parent;
                return paths[i] = (p >= 0 ? PathOf(p) + "/" : "") + nodes[i].OriginalName;
            }

            var hit = new List<(Node3D node, int index)>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var nm = nodes[i].OriginalName ?? "";
                bool hidden = false;
                foreach (var r in _rows)
                {
                    bool match = r.mode switch
                    {
                        0 => nm == r.name,
                        1 => nm.StartsWith(r.name, StringComparison.Ordinal),
                        2 => nm.EndsWith(r.name, StringComparison.Ordinal),
                        3 => nm.Contains(r.name, StringComparison.Ordinal),
                        _ => false,
                    };
                    if (!match) continue;
                    if (string.IsNullOrEmpty(r.parent) || PathOf(i).Contains(r.parent, StringComparison.Ordinal)) { hidden = true; break; }
                }
                if (!hidden || Kmx.Shared.CadScene.SceneNode(state, i) is not Node3D sn) continue;
                if (keep.Contains(sn)) { KeptMotionModels++; continue; }
                hit.Add((sn, i));
            }

            // 外側から外す（外した物の下に当たった物は、外側と一緒に消える）
            // 外す根は、外し始める前に決める（外した物の下の物は、外した時に一緒に消えるので、後で触らない）
            var set = new HashSet<Node>(hit.Select(h => (Node)h.node));
            var outer = hit.Where(h =>
            {
                for (var x = h.node.GetParent(); x != null; x = x.GetParent())
                    if (set.Contains(x)) return false;
                return true;
            }).ToList();
            foreach (var (n, i) in outer)
            {
                RemovedRoots++;
                RemovedPaths.Add(PathOf(i));
                foreach (var d in CadScene.Walk(n))
                {
                    RemovedNodes++;
                    if (d is MeshInstance3D mi && mi.Mesh != null && mi.Mesh.GetSurfaceCount() > 0)
                    {
                        RemovedInstances++;
                        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                        {
                            RemovedTriangles += CadScene.SurfaceTriangles(mi.Mesh, s);
                            RemovedLineSegments += CadScene.SurfaceLineSegments(mi.Mesh, s);
                        }
                    }
                }
            }
            _pending.AddRange(hit.Select(h => h.node));
        }

        readonly List<Node3D> _pending = new();

        /// <summary>外す予定の物か、その下にあるか（今の親子で。自分が外す物なら self＝true）</summary>
        public bool UnderPending(Node n, out bool self)
        {
            var set = new HashSet<Node>(_pending);
            self = set.Contains(n);
            for (var x = n; x != null; x = x.GetParent())
                if (set.Contains(x)) return true;
            return false;
        }

        /// <summary>外さず見えなくした物（機構の部品を含むため）の数</summary>
        public int KeptHidden { get; private set; }

        /// <summary>
        /// Mark で取っておいたノード（とその下）を場面から外す。組んだ後の今の親子で、外側から外す
        /// （付け替えで外の物の下から出た物は残り、外す物の下に入った物は一緒に外れる。KMX の無効と同じ）。
        /// keep（機構が位置を読む・置く部品）を含む物は外さず見えなくするだけ（KMX の無効と同じく、位置は読め、親に付いて動く。数えは同じ）
        /// </summary>
        public void RemovePending(ISet<Node> keep = null)
        {
            var valid = _pending.Where(GodotObject.IsInstanceValid).ToList();
            _pending.Clear();
            var set = new HashSet<Node>(valid);
            var outer = valid.Where(n =>
            {
                for (var x = n.GetParent(); x != null; x = x.GetParent())
                    if (set.Contains(x)) return false;
                return true;
            }).ToList();
            foreach (var n in outer)
            {
                if (keep != null && keep.Any(k => k == n || n.IsAncestorOf(k)))
                {
                    if (n is Node3D n3) n3.Visible = false;
                    KeptHidden++;
                    continue;
                }
                n.GetParent()?.RemoveChild(n);
                n.Free();
            }
        }
    }
}
