using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Shared;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.App
{
    /// <summary>
    /// 可動部を KMX と同じに引く準備の試験。KMXTool が書き出す UnitInfo.json の path を、Transform.Find の写し（KmxTransformFind）で GLB のノードに当てる。
    /// - 作った木で Find の決まりを確かめる
    /// - 作業フォルダ（KMX_TEST_WORK_DIR）があれば、CAD/Test/app/UnitInfo.json と CAD/Test/glb_full/*.glb で引いて数を出し、
    ///   今のアプリの引き方（Eval の KmxMovable：プロジェクトの JSON の名前の組）と比べる。無い時は飛ばす
    ///   （客先のデータなので、名前は KMX_TEST_VERBOSE=1 の時だけ出す）
    /// </summary>
    public class UnitInfoFindTests
    {
        readonly ITestOutputHelper _out;
        public UnitInfoFindTests(ITestOutputHelper output) => _out = output;
        static bool Verbose => Environment.GetEnvironmentVariable("KMX_TEST_VERBOSE") == "1";

        // ── 作った木 ──
        //  0 A
        //  ├ 1 B
        //  │ └ 2 X
        //  ├ 3 B
        //  │ └ 4 Y
        //  └ 5 C
        //  6 D
        static readonly string[] Names = { "A", "B", "X", "B", "Y", "C", "D" };
        static readonly int[][] Kids = { new[] { 1, 3, 5 }, new[] { 2 }, Array.Empty<int>(), new[] { 4 }, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>() };
        static int F(string path, out bool amb) => KmxTransformFind.Find(path, new[] { 0, 6 }, i => Kids[i], i => Names[i], out amb);

        [Fact]
        public void Findは名前を頭から1つずつ下りる()
        {
            Assert.Equal(0, F("A", out _));
            Assert.Equal(5, F("A/C", out _));
            Assert.Equal(6, F("D", out _));
            Assert.Equal(-1, F("A/Z", out _));
            Assert.Equal(-1, F("C", out _));      // 一番上の子だけから始める
            Assert.Equal(-1, F("", out _));       // 空は探さない
            Assert.Equal(-1, F("A/C/X", out _));
        }

        [Fact]
        public void Findは同じ名前の兄弟を順に試す()
        {
            // B が 2 つ。最初の B の下に Y は無いので、次の B の下の Y を返す
            Assert.Equal(4, F("A/B/Y", out bool amb));
            Assert.True(amb);
            // 最初の B で当たる
            Assert.Equal(2, F("A/B/X", out amb));
            Assert.True(amb);
            // 同じ名前の兄弟が 1 つも無い道なら ambiguous でない
            F("A/C", out amb);
            Assert.False(amb);
        }

        // ───────── 作業フォルダのデータで数を出す ─────────

        sealed class GlbTree
        {
            public readonly List<string> Name = new();
            public readonly List<int[]> Children = new();
            public readonly List<int> Parent = new();
            public readonly List<int> Roots = new();
            public readonly List<int> GlbOf = new();
            public readonly List<int> GlbStart = new();   // GLB ごとの最初の番号
            public int GlbCount => GlbStart.Count;

            public void Add(string path)
            {
                using var fs = File.OpenRead(path);
                var br = new BinaryReader(fs);
                br.ReadBytes(12);
                int len = br.ReadInt32();
                br.ReadInt32();
                using var doc = JsonDocument.Parse(br.ReadBytes(len));
                var root = doc.RootElement;
                var nodes = root.GetProperty("nodes");
                int baseIndex = Name.Count, g = GlbStart.Count;
                GlbStart.Add(baseIndex);
                foreach (var n in nodes.EnumerateArray())
                {
                    Name.Add(n.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "");
                    Children.Add(n.TryGetProperty("children", out var ch) ? ch.EnumerateArray().Select(e => baseIndex + e.GetInt32()).ToArray() : Array.Empty<int>());
                    Parent.Add(-1);
                    GlbOf.Add(g);
                }
                for (int i = baseIndex; i < Name.Count; i++)
                    foreach (var c in Children[i]) Parent[c] = i;
                int scene = root.TryGetProperty("scene", out var s) ? s.GetInt32() : 0;
                foreach (var r in root.GetProperty("scenes")[scene].GetProperty("nodes").EnumerateArray()) Roots.Add(baseIndex + r.GetInt32());
            }

            public int Find(string path, out bool amb) => KmxTransformFind.Find(path, Roots, i => Children[i], i => Name[i], out amb);

            public string PathOf(int i) => i < 0 ? "" : (Parent[i] >= 0 ? PathOf(Parent[i]) + "/" : "") + Name[i];
        }

        // 今のアプリの引き方（Eval の KmxMovable.Match。名前の組）を、比べるためにここで同じ決まりで行う：
        // GLB ごとに、group が空なら model の名前のノードがその GLB に 1 個の時だけ、group があれば group の名前のノードの下（か同じ物）の、番号が一番小さい model の名前のノード
        static int OldMatch(GlbTree t, string group, string model)
        {
            for (int g = 0; g < t.GlbCount; g++)
            {
                int start = t.GlbStart[g], end = g + 1 < t.GlbCount ? t.GlbStart[g + 1] : t.Name.Count;
                var cands = Enumerable.Range(start, end - start).Where(i => t.Name[i] == model).ToList();
                if (cands.Count == 0) continue;
                if (group == "")
                {
                    if (cands.Count == 1) return cands[0];
                    continue;
                }
                var groups = Enumerable.Range(start, end - start).Where(i => t.Name[i] == group).ToHashSet();
                if (groups.Count == 0) continue;
                foreach (var c in cands)
                    for (int p = c; p >= 0; p = t.Parent[p])
                        if (groups.Contains(p)) return c;
            }
            return -1;
        }

        sealed class OldUnit { public string Name = "", Group = "", Model = ""; public bool Moving, Enabled; }

        // Eval の KmxMovable.Walk と同じ決まりで、プロジェクトの JSON からユニット（model.parentModel と act がある物）を集める
        static readonly HashSet<string> NotMoving = new() { "ledSetting", "signalTowerSetting", "switchSetting", "conveyorSetting" };
        static void WalkProject(JsonElement e, List<OldUnit> list)
        {
            if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) WalkProject(x, list); return; }
            if (e.ValueKind != JsonValueKind.Object) return;
            if (e.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object
                && model.TryGetProperty("parentModel", out var pm) && pm.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("act", out var act) && act.ValueKind == JsonValueKind.Object)
            {
                string S(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var m = S(pm, "model");
                if (m != "")
                    list.Add(new OldUnit
                    {
                        Name = S(model, "name"), Group = S(pm, "group"), Model = m,
                        Enabled = e.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True && !(e.TryGetProperty("kindEnableds", out var ke) && ke.ValueKind == JsonValueKind.Array && ke.GetArrayLength() > 0),
                        Moving = act.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.Null && !NotMoving.Contains(p.Name)),
                    });
            }
            foreach (var p in e.EnumerateObject()) WalkProject(p.Value, list);
        }

        [Fact]
        public void 作業フォルダ_UnitInfoのpathで引ける数()
        {
            var work = Environment.GetEnvironmentVariable("KMX_TEST_WORK_DIR");
            var unitInfo = work == null ? null : Path.Combine(work, "CAD", "Test", "app", "UnitInfo.json");
            var glbDir = work == null ? null : Path.Combine(work, "CAD", "Test", "glb_full");
            if (unitInfo == null || !File.Exists(unitInfo) || !Directory.Exists(glbDir))
            {
                _out.WriteLine("KMX_TEST_WORK_DIR の CAD/Test/app/UnitInfo.json か glb_full が無いので飛ばす");
                return;
            }
            var tree = new GlbTree();
            foreach (var f in Directory.GetFiles(glbDir, "*.glb").OrderBy(f => f, StringComparer.Ordinal)) tree.Add(f);

            using var doc = JsonDocument.Parse(File.ReadAllText(unitInfo));
            string S(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            bool B(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

            int units = 0, withPath = 0, found = 0, notFound = 0, ambiguous = 0, empty = 0;
            int childPaths = 0, childFound = 0, childAmb = 0;
            var emptyWhy = new Dictionary<string, int>();
            var newNode = new Dictionary<string, int>();   // ユニット名 → 引けたノード（無ければ -1）
            var lines = new List<string>();
            foreach (var u in doc.RootElement.EnumerateArray())
            {
                units++;
                string name = S(u, "name"), path = S(u, "path");
                if (path != "")
                {
                    withPath++;
                    int hit = tree.Find(path, out bool amb);
                    if (amb) ambiguous++;
                    if (hit >= 0) found++; else notFound++;
                    newNode[name] = hit;
                    lines.Add($"path 有 {(hit >= 0 ? "引けた" : "引けない")}{(amb ? "（同じ名前の兄弟あり）" : "")}: {name}");
                }
                else
                {
                    empty++;
                    // KMX：isRoboTimeChart は見えない物を作る。それ以外で path が空なら、動作モデル無し（moveObject = null）
                    string why = B(u, "isRoboTimeChart") ? "タイムチャートのロボット（見えない物を作る）"
                        : S(u, "parent") == "" ? "モデルの指定なし"
                        : S(u, "group") == "" ? "group が空（KMXTool はパスを作らない）"
                        : "group を含むパスに model が無い";
                    emptyWhy[why] = emptyWhy.GetValueOrDefault(why) + 1;
                    newNode[name] = -1;
                    lines.Add($"path 空（{why}）: {name}");
                }
                if (u.TryGetProperty("children", out var ch))
                    foreach (var c in ch.EnumerateArray())
                    {
                        if (B(c, "isUnit") || S(c, "path") == "") continue;
                        childPaths++;
                        if (tree.Find(S(c, "path"), out bool a) >= 0) childFound++;
                        if (a) childAmb++;
                    }
            }
            _out.WriteLine($"UnitInfo のユニット {units}：path 有 {withPath}（引けた {found}・引けない {notFound}・同じ名前の兄弟を通る {ambiguous}）・path 空 {empty}");
            foreach (var (why, n) in emptyWhy.OrderByDescending(x => x.Value)) _out.WriteLine($"  path 空の訳: {why} {n}");
            _out.WriteLine($"子のモデル（ユニット以外）の path {childPaths}：引けた {childFound}・同じ名前の兄弟を通る {childAmb}");
            if (Verbose) foreach (var l in lines) _out.WriteLine("  " + l);

            // ── 今のアプリの引き方と比べる ──
            var project = Directory.GetFiles(work!, "*.json").FirstOrDefault(f => !Path.GetFileName(f).StartsWith("swing_", StringComparison.Ordinal));
            if (project != null)
            {
                var old = new List<OldUnit>();
                using (var pdoc = JsonDocument.Parse(File.ReadAllBytes(project), new JsonDocumentOptions { AllowTrailingCommas = true }))
                    WalkProject(pdoc.RootElement, old);
                int oldMatched = old.Count(o => OldMatch(tree, o.Group, o.Model) >= 0);
                int notInUnitInfo = 0, notInUnitInfoEnabled = 0, notInUnitInfoMatched = 0, emptyButOld = 0, differ = 0, same = 0, bothNone = 0, newOnly = 0;
                var diffLines = new List<string>();
                foreach (var o in old)
                {
                    int oldHit = OldMatch(tree, o.Group, o.Model);
                    if (!newNode.TryGetValue(o.Name, out int nn))
                    {
                        notInUnitInfo++;
                        if (o.Enabled) notInUnitInfoEnabled++;
                        if (oldHit >= 0) { notInUnitInfoMatched++; diffLines.Add($"UnitInfo に無い（{(o.Enabled ? "有効なのに" : "無効")}）のに今は引く: {o.Name}"); }
                        continue;
                    }
                    if (nn < 0 && oldHit >= 0) { emptyButOld++; diffLines.Add($"KMX は動作モデル無しなのに今は引く（group={(o.Group == "" ? "空" : "有")}）: {o.Name}"); }
                    else if (nn >= 0 && oldHit < 0) { newOnly++; diffLines.Add($"KMX は引くのに今は引けない: {o.Name}  group={o.Group}  model={o.Model}  KMX={tree.PathOf(nn)}"); }
                    else if (nn >= 0 && oldHit != nn) { differ++; diffLines.Add($"違うノードを引く: {o.Name}  KMX={tree.PathOf(nn)}  今={tree.PathOf(oldHit)}"); }
                    else if (nn >= 0) same++;
                    else bothNone++;
                }
                _out.WriteLine($"今の引き方：プロジェクトのユニット {old.Count}（引ける {oldMatched}）");
                _out.WriteLine($"  UnitInfo に無い {notInUnitInfo}（有効 {notInUnitInfoEnabled}・そのうち今は引いている {notInUnitInfoMatched}）");
                _out.WriteLine($"  同じノード {same}・どちらも無し {bothNone}・KMX は無しなのに今は引く {emptyButOld}・KMX だけ引ける {newOnly}・違うノード {differ}");
                if (Verbose) foreach (var l in diffLines) _out.WriteLine("  " + l);
            }

            // KMX の写しで引けない path は無いはず（UnitInfo は同じプレハブから作られている）
            Assert.Equal(0, notFound);
            Assert.Equal(childPaths, childFound);
        }
    }
}
