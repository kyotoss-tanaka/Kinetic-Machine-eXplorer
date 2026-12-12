using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// KMX のプロジェクトの JSON から可動部（ユニットの動作モデル）を引き、GLB のノードに当てる。
    /// ユニットは unitSettings の木（children）にあり、model.parentModel が { group: 組立の名前, model: 部品の名前 }。
    /// act の下に動きの設定（timeChartSetting・robotSetting・linearSetting など）があるユニットを「動く」とみなす
    /// （ledSetting・signalTowerSetting・switchSetting・conveyorSetting だけの物は動かないとみなす）。
    /// GLB のノードは glTF の元の名前（GltfNode.OriginalName。Godot は重なる名前に番号を足すため）で、
    /// group の名前のノードの下にある model の名前のノードを探す（group が空なら全体から model の名前で探す）。
    /// これは名前の組で引いた物で、KMX のコード（モデルの探し方）の写しではない。
    /// </summary>
    public sealed class KmxMovable
    {
        public sealed class Unit
        {
            public string Name, Type, Group, Model, Acts;
        }

        static readonly HashSet<string> NotMoving = new() { "ledSetting", "signalTowerSetting", "switchSetting", "conveyorSetting" };

        public readonly List<Unit> MovingUnits = new();
        public readonly List<Unit> AllUnits = new();
        public int UnitsTotal;
        public string Error;

        public static KmxMovable Load(string path)
        {
            var r = new KmxMovable();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { AllowTrailingCommas = true });
                r.Walk(doc.RootElement);
            }
            catch (Exception e) { r.Error = e.Message; }
            return r;
        }

        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in e.EnumerateArray()) Walk(x);
                return;
            }
            if (e.ValueKind != JsonValueKind.Object) return;

            if (e.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object
                && model.TryGetProperty("parentModel", out var pm) && pm.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("act", out var act) && act.ValueKind == JsonValueKind.Object)
            {
                UnitsTotal++;
                // 光る・色が変わるだけの物（LED・シグナルタワー・スイッチ）と、物を運ぶだけで自分は動かないコンベヤは可動部にしない
                var acts = act.EnumerateObject()
                    .Where(p => p.Value.ValueKind != JsonValueKind.Null && !NotMoving.Contains(p.Name))
                    .Select(p => p.Name).ToList();
                var m = Str(pm, "model");
                if (m != "")
                {
                    var unit = new Unit
                    {
                        Name = Str(model, "name"),
                        Type = Str(model, "type"),
                        Group = Str(pm, "group"),
                        Model = m,
                        Acts = string.Join("+", acts),
                    };
                    AllUnits.Add(unit);   // 動作モデルは KMX では非表示にしない（ParameterLoader の hiddenObjs.Remove(moveObject)）
                    if (acts.Count > 0) MovingUnits.Add(unit);
                }
            }
            foreach (var p in e.EnumerateObject()) Walk(p.Value);
        }

        static string Str(JsonElement o, string k) =>
            o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        /// <summary>GLB 1 本の中で、動くユニットの動作モデルのノードを探す。見つかった (ユニット, 場面のノード) を返す</summary>
        public List<(Unit unit, Node3D node)> Match(GltfState state) => Match(state, MovingUnits);

        /// <summary>
        /// 引けなかった訳を調べるための数（GLB 1 本の中）：model の名前のノードの数・group の名前のノードの数・group の下にある model の数
        /// </summary>
        public static (int model, int group, int modelUnderGroup) Probe(GltfState state, Unit u)
        {
            var nodes = state.GetNodes();
            var models = new List<int>();
            var groups = new HashSet<int>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i].OriginalName;
                if (n == u.Model) models.Add(i);
                if (u.Group != "" && n == u.Group) groups.Add(i);
            }
            int under = 0;
            foreach (var c in models)
                for (int p = c; p >= 0; p = nodes[p].Parent)
                    if (groups.Contains(p)) { under++; break; }
            return (models.Count, groups.Count, under);
        }

        public List<(Unit unit, Node3D node)> Match(GltfState state, List<Unit> units)
        {
            var nodes = state.GetNodes();
            var byName = new Dictionary<string, List<int>>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i].OriginalName;
                if (!byName.TryGetValue(n, out var l)) byName[n] = l = new List<int>();
                l.Add(i);
            }
            bool Under(int i, int ancestor)
            {
                for (int p = nodes[i].Parent; p >= 0; p = nodes[p].Parent)
                    if (p == ancestor) return true;
                return false;
            }

            var found = new List<(Unit, Node3D)>();
            foreach (var u in units)
            {
                if (!byName.TryGetValue(u.Model, out var cands)) continue;
                int hit = -1;
                if (u.Group == "")
                {
                    if (cands.Count == 1) hit = cands[0];
                }
                else if (byName.TryGetValue(u.Group, out var groups))
                {
                    hit = cands.FirstOrDefault(c => groups.Any(g => g == c || Under(c, g)), -1);
                }
                if (hit < 0) continue;
                if (Kmx.Shared.CadScene.SceneNode(state, hit) is Node3D sn) found.Add((u, sn));
            }
            return found;
        }
    }
}
