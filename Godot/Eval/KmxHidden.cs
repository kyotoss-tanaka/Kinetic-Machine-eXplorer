using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// KMX の非表示モデル（--kmx-hidden）。KMX が読む HiddenUnitInfo.json（KMXTool がプロジェクトの hideModelSetting から書き出す物）を読み、
    /// KMX の ParameterLoader.RenewHiddenObjs と同じ決め方で GLB のノードを隠す：
    /// - disable が 0（有効）で kind が 1（カバー＝線画の図を作る時だけ隠す）でない行だけ使う
    /// - ノードの名前を mode で照らす（0 一致・1 前方一致・2 後方一致・3 含まれている）
    /// - parent が空でなければ、場面の経路（名前を "/" でつないだ物）に parent が含まれている物だけ
    /// - 隠すのはそのノードと子の全部（KMX は SetActive(false)）
    /// - ユニットの動作モデルは隠さない（KMX は hiddenObjs から moveObject を外す）
    /// ノードの名前は glTF の元の名前（GltfNode.OriginalName）。KMX の GameObject の名前と同じはず。
    /// </summary>
    public sealed class KmxHidden
    {
        sealed class Row
        {
            public string name { get; set; }
            public string parent { get; set; }
            public int mode { get; set; }
            public int disable { get; set; }
            public int kind { get; set; }
            public string mechId { get; set; }
        }

        readonly List<Row> _rows = new();
        public int RowsUsed => _rows.Count;
        public int RowsTotal;
        public string Error;
        public int HiddenNodes;          // 隠した根の数
        public int KeptMotionModels;     // 動作モデルなので隠さなかった数

        public static KmxHidden Load(string path)
        {
            var h = new KmxHidden();
            try
            {
                var rows = JsonSerializer.Deserialize<List<Row>>(File.ReadAllText(path)) ?? new List<Row>();
                h.RowsTotal = rows.Count;
                h._rows.AddRange(rows.Where(r => r.disable == 0 && r.kind != 1 && !string.IsNullOrEmpty(r.name)));
            }
            catch (Exception e) { h.Error = e.Message; }
            return h;
        }

        /// <summary>GLB 1 本に当てる。keep は隠さないノード（ユニットの動作モデル）</summary>
        public void Apply(GltfState state, HashSet<Node3D> keep)
        {
            var nodes = state.GetNodes();
            var paths = new string[nodes.Count];
            string PathOf(int i)
            {
                if (paths[i] != null) return paths[i];
                var p = nodes[i].Parent;
                return paths[i] = (p >= 0 ? PathOf(p) + "/" : "") + nodes[i].OriginalName;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                var nm = nodes[i].OriginalName;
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
                    if (!string.IsNullOrEmpty(r.parent) && !PathOf(i).Contains(r.parent, StringComparison.Ordinal)) continue;
                    if (Kmx.Shared.CadScene.SceneNode(state, i) is not Node3D sn) break;
                    if (keep.Contains(sn)) { KeptMotionModels++; break; }
                    if (sn.Visible) { sn.Visible = false; HiddenNodes++; }
                    break;
                }
            }
        }
    }
}
