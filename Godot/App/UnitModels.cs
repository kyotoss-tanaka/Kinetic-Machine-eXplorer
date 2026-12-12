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
    /// 可動部（ユニットの動作モデル）を KMX と同じに引く。KMX の写し（refine-URP）：
    /// - KMXTool が書き出した UnitInfo.json（KMX の StreamingAssets/Datas と同じ物）を読む。無効のユニットは KMXTool が書き出さないので、ここにも無い
    /// - ParameterLoader.CreateUnitObject：unitSetting.path が空でなければ prefabObj.transform.Find(path) を動作モデル（moveObject）にする。
    ///   空なら動作モデル無し（isRoboTimeChart は見えない物を作るだけ）
    /// - 子のモデル（children のうち isUnit でない物）も Find(child.path) で引く。動作モデルがあるユニットの子だけがユニットと一緒に動く
    ///   （ParameterLoader の unitSetting.childrenObject）
    /// - 非表示モデルから外すのは、動作モデルだけ（hiddenObjs.Remove(moveObject)）
    /// Find は KmxTransformFind（Transform.Find の写し）で、glTF のノードの木の上で行う（非表示で外す前に）。
    /// 一番上は glTF の場面の根（KMX の prefabObj の子＝プレハブ。名前もプレハブと同じ）。
    /// </summary>
    public sealed class UnitModels
    {
        public sealed class Unit
        {
            public string Name = "", MechId = "", Path = "";
            public bool IsRoboTimeChart;
            public List<string> ChildPaths = new();
            /// <summary>引けた動作モデル（どの GLB でも引けなければ null）</summary>
            public Node3D Move;
            public readonly List<Node3D> Children = new();
            public int ChildrenFound;
        }

        public readonly List<Unit> Units = new();
        public string Error;
        /// <summary>ほかに引く path（拡張機構のスロット・取付先など）。Resolve の前に入れる</summary>
        public readonly HashSet<string> ExtraPaths = new(StringComparer.Ordinal);
        /// <summary>引けた path → ノード（動作モデル・子のモデル・ExtraPaths。最初に引けた GLB の物）</summary>
        public readonly Dictionary<string, Node3D> Found = new(StringComparer.Ordinal);
        /// <summary>glTF の元の名前（KMX の GameObject の名前）</summary>
        public readonly Dictionary<Node, string> OriginalNames = new();
        /// <summary>glTF の一番上のノード（KMX の PrefabObjects の直下に当たる）</summary>
        public readonly HashSet<Node> GlbRoots = new();

        /// <summary>
        /// KMX の PrefabObjects からの path（今の親子で。名前は元の名前）。glTF の一番上のノードの下に無い時は「?/」＋一番上からの path
        /// （unity-コーダ君の loose_*.json の path・linkPath と同じ見方）
        /// </summary>
        public string PathOf(Node3D n)
        {
            var names = new List<string>();
            for (Node x = n; x is Node3D x3; x = x.GetParent())
            {
                names.Add(OriginalNames.TryGetValue(x3, out var on) ? on : x3.Name);
                if (GlbRoots.Contains(x3))
                {
                    names.Reverse();
                    return string.Join("/", names);
                }
            }
            names.Reverse();
            return "?/" + string.Join("/", names);
        }

        public int WithPath => Units.Count(u => u.Path != "");
        public int EmptyPath => Units.Count(u => u.Path == "");

        public static UnitModels Load(string path)
        {
            var r = new UnitModels();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    var u = new Unit
                    {
                        Name = Str(e, "name"),
                        MechId = Str(e, "mechId"),
                        Path = Str(e, "path"),
                        IsRoboTimeChart = e.TryGetProperty("isRoboTimeChart", out var rt) && rt.ValueKind == JsonValueKind.True,
                    };
                    if (e.TryGetProperty("children", out var ch) && ch.ValueKind == JsonValueKind.Array)
                        foreach (var c in ch.EnumerateArray())
                        {
                            bool isUnit = c.TryGetProperty("isUnit", out var iu) && iu.ValueKind == JsonValueKind.True;
                            var cp = Str(c, "path");
                            if (!isUnit && cp != "") u.ChildPaths.Add(cp);
                        }
                    r.Units.Add(u);
                }
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        static string Str(JsonElement o, string k) =>
            o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        /// <summary>
        /// GLB 1 本の中で、まだ引けていない動作モデル・子のモデルを引く（非表示で外す前に呼ぶ）。
        /// この GLB で引けた動作モデル（非表示から外す物）を返す
        /// </summary>
        public HashSet<Node3D> Resolve(GltfState state)
        {
            var nodes = state.GetNodes();
            var roots = state.RootNodes;
            int Find(string path) => KmxTransformFind.Find(path, roots, i => nodes[i].Children, i => nodes[i].OriginalName ?? "");
            Node3D Scene(int i) => i < 0 ? null : CadScene.SceneNode(state, i) as Node3D;

            // 書き出しと同じ path を出すため、glTF の元の名前と一番上のノードを取っておく（PathOf）
            for (int i = 0; i < nodes.Count; i++)
                if (CadScene.SceneNode(state, i) is Node n && nodes[i].OriginalName is { } on) OriginalNames[n] = on;
            foreach (var r in roots)
                if (Scene(r) is Node3D rn) GlbRoots.Add(rn);

            var moves = new HashSet<Node3D>();
            foreach (var u in Units)
            {
                if (u.Move == null && u.Path != "" && Scene(Find(u.Path)) is Node3D m)
                {
                    u.Move = m;
                    moves.Add(m);
                    Found.TryAdd(u.Path, m);
                }
                foreach (var cp in u.ChildPaths)
                    if (Scene(Find(cp)) is Node3D c)
                    {
                        u.Children.Add(c);
                        u.ChildrenFound++;
                        Found.TryAdd(cp, c);
                    }
            }
            foreach (var p in ExtraPaths)
                if (!Found.ContainsKey(p) && Scene(Find(p)) is Node3D x) Found[p] = x;
            return moves;
        }
    }
}
