// 作ったプレハブと、今の（Pixyz の）プレハブの比べ
//   作った方：<組立>/<組立>.sldasm/<組立>/<構成> の下 と、今の方：答えの節（例 組立の名前-1）の下 を、名前のパスで合わせる
//   比べる物：名前のパス・位置・向き・体の数・三角形と稜線の数・材質・Metadata の値・KMX の設定のパスの当たり（KMXTool の GetModelPath と同じ当て方）
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using UnityEngine;
using PixyzMetadata = UnityEngine.Pixyz.UnitySDK.Components.Metadata;

namespace Kmx.SwImport
{
    static class SwPrefabCompare
    {
        sealed class Node
        {
            public string Rel;          // 合わせる所からのパス
            public Transform T;
            public bool IsBody;         // メッシュを持つ子の節（体）。部品の節に直接メッシュがある時は部品の節のまま
            public bool HasMesh;
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static Dictionary<string, Node> Collect(Transform anchor, out List<Node> order)
        {
            var d = new Dictionary<string, Node>();
            var list = new List<Node>();
            order = list;
            void W(Transform t, string rel)
            {
                foreach (Transform k in t)
                {
                    string r = rel.Length == 0 ? k.name : rel + "/" + k.name;
                    bool mesh = k.GetComponent<MeshFilter>() != null;
                    var n = new Node { Rel = r, T = k, HasMesh = mesh, IsBody = mesh && k.childCount == 0 && k.GetComponent<PixyzMetadata>() is var md && (md == null || !md.containsProperty("FilePath")) };
                    if (!d.ContainsKey(r)) d[r] = n;
                    list.Add(n);
                    W(k, r);
                }
            }
            W(anchor, "");
            return d;
        }

        /// 作ったプレハブの「構成」の節（いちばん上から 4 段目）
        public static Transform GeneratedAnchor(GameObject root)
        {
            var t = root.transform;
            for (int i = 0; i < 3; i++)
            {
                if (t.childCount == 0) return null;
                t = t.GetChild(0);
            }
            return t;
        }

        static Transform FindByName(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform k in t)
            {
                var r = FindByName(k, name);
                if (r != null) return r;
            }
            return null;
        }

        static (long tri, long lines) Count(Transform t)
        {
            var mf = t.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return (0, 0);
            var m = mf.sharedMesh;
            long tri = 0, ln = 0;
            for (int i = 0; i < m.subMeshCount; i++)
            {
                var top = m.GetTopology(i);
                long n = m.GetIndexCount(i);
                if (top == MeshTopology.Triangles) tri += n / 3;
                else if (top == MeshTopology.Lines) ln += n / 2;
                else if (top == MeshTopology.LineStrip) ln += Math.Max(0, n - 1);
            }
            return (tri, ln);
        }

        static string ColorKey(Material m)
        {
            if (m == null) return "null";
            var c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : (m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white);
            int B(float v) => Mathf.Clamp(Mathf.RoundToInt(v * 255), 0, 255);
            return $"{B(c.r):x2}{B(c.g):x2}{B(c.b):x2}{B(c.a):x2}";
        }

        static bool IsLineMat(Material m) => m != null && m.name.Contains("Default Line Material");

        static List<string> BodyColors(Transform t)
        {
            var r = t.GetComponent<MeshRenderer>();
            if (r == null) return new List<string>();
            return r.sharedMaterials.Where(m => !IsLineMat(m)).Select(ColorKey).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        }

        static Dictionary<string, string> Meta(Transform t)
        {
            var md = t.GetComponent<PixyzMetadata>();
            if (md == null) return null;
            var p = md.getPropertiesNative();
            var d = new Dictionary<string, string>();
            for (int i = 0; i < p.names.Length && i < p.values.Length; i++) d[p.names[i]] = p.values[i];
            return d;
        }

        static string Norm(string s) => (s ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Trim();

        static bool SameValue(string a, string b)
        {
            a = Norm(a); b = Norm(b);
            if (a == b) return true;
            if (double.TryParse(a, NumberStyles.Float, Inv, out var x) && double.TryParse(b, NumberStyles.Float, Inv, out var y))
                return Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
            return false;
        }

        static string Kind(string name)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^BRep_\d+$")) return "BRep_n";
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^Mesh_\d+$")) return "Mesh_n";
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"-solid\d+$")) return "-solidN";
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^ｲﾝﾎﾟｰﾄ\d+$")) return "ｲﾝﾎﾟｰﾄN";
            if (name.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)) return ".sldprt";
            return "名前";
        }

        public static string Run(GameObject generated, GameObject reference, string refNodeName, string projectJson, string outPath, SwBuildStats stats = null)
        {
            var o = new StringBuilder();
            void W(string s = "") => o.AppendLine(s);
            var ga = GeneratedAnchor(generated);
            var ra = FindByName(reference.transform, refNodeName);
            W($"# 作ったプレハブと今のプレハブの比べ（{DateTime.Now:yyyy-MM-dd HH:mm}）");
            W($"作った方：{generated.name}（{(ga != null ? Path(ga) : "?")} の下）");
            W($"今の方：{reference.name}（{(ra != null ? Path(ra) : "見つかりません：" + refNodeName)} の下）");
            if (stats != null)
            {
                W($"作った数：節 {stats.Nodes:N0}・体 {stats.Bodies:N0}・固有のメッシュ {stats.UniqueMeshes:N0}・材質 {stats.Materials:N0}（線を除く）・三角形 {stats.Triangles:N0}・稜線 {stats.Lines:N0}・頂点 {stats.Vertices:N0}・Metadata のある節 {stats.MetaNodes:N0}");
            }
            if (ga == null || ra == null)
            {
                Write(outPath, o);
                return o.ToString();
            }
            var G = Collect(ga, out var gOrder);
            var R = Collect(ra, out var rOrder);

            // ---- 1. 名前のパス（体を除く）
            W();
            W("## 1. 名前のパス（体の節を除く）");
            var gp = new HashSet<string>(gOrder.Where(n => !n.IsBody).Select(n => n.Rel));
            var rp = new HashSet<string>(rOrder.Where(n => !n.IsBody).Select(n => n.Rel));
            var both = gp.Intersect(rp).ToList();
            W($"一致 {both.Count}・作った方だけ {gp.Count - both.Count}・今の方だけ {rp.Count - both.Count}（作った方 {gp.Count}・今の方 {rp.Count}）");
            foreach (var p in gp.Except(rp).Take(15)) W("  作った方だけ：" + p);
            foreach (var p in rp.Except(gp).Take(15)) W("  今の方だけ：" + p);

            // ---- 位置・向き（どちらにもある節。合わせる所からの位置・向き）
            W();
            W("## 2. 位置・向き（どちらにもある節。合わせる所からの位置・向き）");
            double maxD = 0, maxA = 0; int overD = 0, overA = 0;
            var bad = new List<(double d, double a, string p)>();
            foreach (var p in both)
            {
                var a = G[p].T; var b = R[p].T;
                var pa = ga.InverseTransformPoint(a.position); var pb = ra.InverseTransformPoint(b.position);
                var qa = Quaternion.Inverse(ga.rotation) * a.rotation; var qb = Quaternion.Inverse(ra.rotation) * b.rotation;
                double d = (pa - pb).magnitude, ang = Quaternion.Angle(qa, qb);
                maxD = Math.Max(maxD, d); maxA = Math.Max(maxA, ang);
                if (d > 1e-4) overD++;
                if (ang > 0.01) overA++;
                if (d > 1e-4 || ang > 0.01) bad.Add((d, ang, p));
            }
            W($"位置の差：最大 {maxD * 1000:0.###} mm・0.1 mm を超える節 {overD}");
            W($"向きの差：最大 {maxA:0.###}°・0.01° を超える節 {overA}");
            foreach (var x in bad.OrderByDescending(x => x.d + x.a / 1000).Take(15)) W($"  {x.d * 1000:0.###} mm　{x.a:0.###}°　{x.p}");

            // ---- 3. 体
            W();
            W("## 3. 体（部品の下のメッシュの節。部品に直接のメッシュも 1 つと数える）");
            var gBodies = gOrder.Where(n => n.HasMesh).ToList();
            var rBodies = rOrder.Where(n => n.HasMesh).ToList();
            W($"体の数：作った方 {gBodies.Count}・今の方 {rBodies.Count}");
            var gb = new HashSet<string>(gBodies.Select(n => n.Rel));
            var rb = new HashSet<string>(rBodies.Select(n => n.Rel));
            var bb = gb.Intersect(rb).ToList();
            W($"パスの合う体 {bb.Count}・作った方だけ {gb.Count - bb.Count}・今の方だけ {rb.Count - bb.Count}");
            W("体の名前の種類（作った方だけ／今の方だけ）：");
            foreach (var g in gb.Except(rb).GroupBy(p => Kind(p.Split('/').Last())).OrderByDescending(g => g.Count())) W($"  作った方だけ {g.Key}：{g.Count()}　例 {g.First()}");
            foreach (var g in rb.Except(gb).GroupBy(p => Kind(p.Split('/').Last())).OrderByDescending(g => g.Count())) W($"  今の方だけ {g.Key}：{g.Count()}　例 {g.First()}");

            // ---- 4. 三角形・稜線
            W();
            W("## 4. 三角形・稜線の数");
            (long t, long l) Sum(IEnumerable<Node> ns) { long t = 0, l = 0; foreach (var n in ns) { var c = Count(n.T); t += c.tri; l += c.lines; } return (t, l); }
            var gs = Sum(gBodies); var rs = Sum(rBodies);
            W($"全部：三角形 作った方 {gs.t:N0}・今の方 {rs.t:N0}（{Ratio(gs.t, rs.t)}）　稜線 作った方 {gs.l:N0}・今の方 {rs.l:N0}（{Ratio(gs.l, rs.l)}）");
            var gm = Sum(bb.Select(p => G[p])); var rm = Sum(bb.Select(p => R[p]));
            W($"パスの合う体だけ：三角形 {gm.t:N0} / {rm.t:N0}（{Ratio(gm.t, rm.t)}）　稜線 {gm.l:N0} / {rm.l:N0}（{Ratio(gm.l, rm.l)}）");
            var ratios = bb.Select(p => (p, g: Count(G[p].T), r: Count(R[p].T))).Where(x => x.r.tri > 0).Select(x => (x.p, rt: (double)x.g.tri / x.r.tri, x.g, x.r)).ToList();
            if (ratios.Count > 0)
            {
                var srt = ratios.Select(x => x.rt).OrderBy(x => x).ToList();
                W($"体ごとの三角形の比（作った方／今の方）：中央 {srt[srt.Count / 2]:0.00}・5% {srt[srt.Count / 20]:0.00}・95% {srt[Math.Min(srt.Count - 1, srt.Count * 19 / 20)]:0.00}　0.5 未満 {srt.Count(x => x < 0.5)}・2 を超える {srt.Count(x => x > 2)}");
                foreach (var x in ratios.OrderByDescending(x => Math.Abs(Math.Log(Math.Max(x.rt, 1e-6)))).Take(10)) W($"  比 {x.rt:0.00}　三角形 {x.g.tri}/{x.r.tri}　稜線 {x.g.lines}/{x.r.lines}　{x.p}");
            }
            int gNoLine = gBodies.Count(n => Count(n.T).lines == 0), rNoLine = rBodies.Count(n => Count(n.T).lines == 0);
            W($"稜線の無い体：作った方 {gNoLine}・今の方 {rNoLine}");
            foreach (var g in rBodies.Where(n => Count(n.T).lines == 0).GroupBy(n => Kind(n.T.name)).OrderByDescending(g => g.Count())) W($"  今の方で稜線の無い体 {g.Key}：{g.Count()}");

            // ---- 5. 材質
            W();
            W("## 5. 材質（線の材質を除く）");
            HashSet<Material> Mats(IEnumerable<Node> ns) => new HashSet<Material>(ns.Select(n => n.T.GetComponent<MeshRenderer>()).Where(r => r != null).SelectMany(r => r.sharedMaterials).Where(m => m != null && !IsLineMat(m)));
            var gmat = Mats(gBodies); var rmat = Mats(rBodies);
            W($"材質の数：作った方 {gmat.Count}・今の方 {rmat.Count}　色の数：作った方 {gmat.Select(ColorKey).Distinct().Count()}・今の方 {rmat.Select(ColorKey).Distinct().Count()}");
            W($"透けの材質：作った方 {gmat.Count(m => m.HasProperty("_Surface") && m.GetFloat("_Surface") > 0.5f)}・今の方 {rmat.Count(m => m.HasProperty("_Surface") && m.GetFloat("_Surface") > 0.5f)}");
            int sameCol = 0, diffCol = 0; var colEx = new List<string>();
            foreach (var p in bb)
            {
                var a = BodyColors(G[p].T); var b = BodyColors(R[p].T);
                if (a.SequenceEqual(b)) sameCol++;
                else { diffCol++; if (colEx.Count < 12) colEx.Add($"  作った方 [{string.Join(",", a)}]　今の方 [{string.Join(",", b)}]　{p}"); }
            }
            W($"パスの合う体の色の組：同じ {sameCol}・違う {diffCol}");
            foreach (var s in colEx) W(s);
            int gSub = gBodies.Sum(n => n.T.GetComponent<MeshRenderer>()?.sharedMaterials.Count(m => !IsLineMat(m)) ?? 0);
            int rSub = rBodies.Sum(n => n.T.GetComponent<MeshRenderer>()?.sharedMaterials.Count(m => !IsLineMat(m)) ?? 0);
            W($"三角形のサブメッシュの数：作った方 {gSub}・今の方 {rSub}");

            // ---- 6. Metadata
            W();
            W("## 6. Metadata（UniqueID は値を比べない。Pixyz の通し番号なので）");
            int nodesBoth = 0, nodesG = 0, nodesR = 0;
            var perKey = new Dictionary<string, int[]>();   // [同じ, 違う, 作った方に無い, 作った方だけ]
            var diffEx = new List<string>();
            int orderSame = 0, orderDiff = 0;
            foreach (var p in G.Keys.Union(R.Keys))
            {
                var a = G.TryGetValue(p, out var gn) ? Meta(gn.T) : null;
                var b = R.TryGetValue(p, out var rn) ? Meta(rn.T) : null;
                if (a == null && b == null) continue;
                if (a != null && b != null) nodesBoth++; else if (a != null) { nodesG++; continue; } else { nodesR++; continue; }
                foreach (var k in a.Keys.Union(b.Keys))
                {
                    if (!perKey.TryGetValue(k, out var c)) perKey[k] = c = new int[4];
                    bool ina = a.TryGetValue(k, out var va), inb = b.TryGetValue(k, out var vb);
                    if (ina && inb)
                    {
                        if (k == "UniqueID" || SameValue(va, vb)) c[0]++;
                        else { c[1]++; if (diffEx.Count < 25) diffEx.Add($"  {k}：作った方「{Norm(va)}」・今の方「{Norm(vb)}」　{p}"); }
                    }
                    else if (inb) c[2]++;
                    else c[3]++;
                }
                var ka = gn.T.GetComponent<PixyzMetadata>().getPropertiesNative().names;
                var kb = rn.T.GetComponent<PixyzMetadata>().getPropertiesNative().names;
                if (ka.SequenceEqual(kb)) orderSame++; else orderDiff++;
            }
            W($"Metadata のある節：どちらにも {nodesBoth}・作った方だけ {nodesG}・今の方だけ {nodesR}");
            W($"名前の並びまで同じ節 {orderSame}・違う節 {orderDiff}");
            W("名前\t同じ\t違う\t作った方に無い\t作った方だけ");
            foreach (var kv in perKey.OrderByDescending(kv => kv.Value.Sum())) W($"{kv.Key}\t{kv.Value[0]}\t{kv.Value[1]}\t{kv.Value[2]}\t{kv.Value[3]}");
            W("違う値の例：");
            foreach (var s in diffEx) W(s);

            // ---- 7. KMX の設定のパスの当たり
            W();
            W("## 7. KMX の設定のパス（KMXTool の GetModelPath と同じ当て方：名前の一致の最初の節で、パスが group を含む物）");
            if (string.IsNullOrEmpty(projectJson) || !File.Exists(projectJson)) W("（KMXTool のプロジェクトの JSON を選んでいないので、しない）");
            else
            {
                try { PathHits(projectJson, refNodeName, gOrder, W); }
                catch (Exception ex) { W("JSON を読めません：" + ex.Message); }
            }

            // ---- 8. 子の並び（KMX の GetModelPath は木を深さ優先で見て、最初に当たった節を使うので、並びが違うと別の節に当たる）
            W();
            W("## 8. 子の並び（どちらにもある親。体の節を除く。名前の順が同じか）");
            {
                int parents = 0, same = 0, orderOnly = 0, members = 0;
                var ex = new List<string>();
                var allParents = new List<(string rel, Transform g, Transform r)> { ("", ga, ra) };
                allParents.AddRange(both.Where(p => G[p].T.childCount > 0 && R[p].T.childCount > 0).Select(p => (p, G[p].T, R[p].T)));
                foreach (var (rel, gt, rt) in allParents)
                {
                    var gk = Kids(gt, G, rel);
                    var rk = Kids(rt, R, rel);
                    if (gk.Count == 0 && rk.Count == 0) continue;
                    parents++;
                    if (gk.SequenceEqual(rk)) { same++; continue; }
                    // 両方にある子だけで並びを比べる
                    var common = new HashSet<string>(gk.Intersect(rk));
                    var g2 = gk.Where(common.Contains).ToList();
                    var r2 = rk.Where(common.Contains).ToList();
                    if (g2.SequenceEqual(r2)) { members++; continue; }
                    orderOnly++;
                    if (ex.Count < 15)
                    {
                        int i = 0;
                        while (i < g2.Count && g2[i] == r2[i]) i++;
                        ex.Add($"  {(rel == "" ? "（合わせる所）" : rel)}：{i + 1} 番目から違う（作った方 {g2[i]}・今の方 {r2[i]}）");
                    }
                }
                W($"親 {parents}・並びが同じ {same}・顔ぶれだけ違う（両方にある子の並びは同じ） {members}・並びが違う {orderOnly}");
                foreach (var s in ex) W(s);
            }

            Write(outPath, o);
            return o.ToString();
        }

        /// 親の子の名前（体の節を除く・並びのまま）
        static List<string> Kids(Transform t, Dictionary<string, Node> all, string rel)
        {
            var l = new List<string>();
            foreach (Transform k in t)
            {
                string r = rel.Length == 0 ? k.name : rel + "/" + k.name;
                if (all.TryGetValue(r, out var n) && n.IsBody) continue;
                l.Add(k.name);
            }
            return l;
        }

        static string Ratio(long a, long b) => b == 0 ? "-" : (a / (double)b).ToString("0.000", Inv) + " 倍";

        static string Path(Transform t) => t.parent == null ? t.name : Path(t.parent) + "/" + t.name;

        static void Write(string outPath, StringBuilder o)
        {
            if (string.IsNullOrEmpty(outPath)) return;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, o.ToString(), new UTF8Encoding(false));
        }

        sealed class JNode { public string Name, Path; public List<JNode> Kids = new List<JNode>(); }

        static JNode ReadNode(JsonElement e)
        {
            var n = new JNode
            {
                Name = e.TryGetProperty("Name", out var nm) ? nm.GetString() : "",
                Path = e.TryGetProperty("Path", out var pt) ? pt.GetString() : "",
            };
            if (e.TryGetProperty("Children", out var ch) && ch.ValueKind == JsonValueKind.Array)
                foreach (var c in ch.EnumerateArray()) n.Kids.Add(ReadNode(c));
            return n;
        }

        static bool IsInGroup(string nodePath, string group)
        {
            group = group.Trim();
            if (group == "") return true;
            return (group[0] == '*') ? nodePath.Contains(group.Substring(1).Replace("\\", "/")) : nodePath.Contains(group + "/");
        }

        static void PathHits(string projectJson, string anchorName, List<Node> gOrder, Action<string> W)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(projectJson, Encoding.UTF8).TrimStart('﻿'));
            var refs = new List<(string model, string group, string where)>();
            var mechs = new List<List<JNode>>();
            void Walk(JsonElement e, string where)
            {
                if (e.ValueKind == JsonValueKind.Array) { int i = 0; foreach (var x in e.EnumerateArray()) Walk(x, where + "[" + i++ + "]"); return; }
                if (e.ValueKind != JsonValueKind.Object) return;
                if (e.TryGetProperty("prefabNodes", out var pn) && pn.ValueKind == JsonValueKind.Array)
                    mechs.Add(pn.EnumerateArray().Select(ReadNode).ToList());
                if (e.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String && e.TryGetProperty("group", out var g) && g.ValueKind == JsonValueKind.String)
                    refs.Add((m.GetString().Trim(), g.GetString().Trim(), where));
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name == "prefabNodes") continue;
                    Walk(p.Value, where + "." + p.Name);
                }
            }
            Walk(doc.RootElement, "");
            // 答えの節を持つ機番の prefabNodes
            JNode anchor = null; List<JNode> mechNodes = null;
            foreach (var ms in mechs)
            {
                JNode F(JNode n) { if (n.Name == anchorName) return n; foreach (var k in n.Kids) { var r = F(k); if (r != null) return r; } return null; }
                foreach (var r in ms) { anchor = F(r); if (anchor != null) break; }
                if (anchor != null) { mechNodes = ms; break; }
            }
            if (anchor == null) { W($"JSON の prefabNodes に「{anchorName}」がありません"); return; }
            string pre = anchor.Path + "/";
            // 今の方：KMXTool と同じ順（深さ優先）の一覧。作った方：答えの節の下を作った方の木に入れ替えた一覧
            var cur = new List<(string name, string path)>();
            var gen = new List<(string name, string path)>();
            void Flat(JNode n)
            {
                cur.Add((n.Name, n.Path));
                if (n == anchor)
                {
                    gen.Add((n.Name, n.Path));
                    foreach (var g in gOrder) gen.Add((g.T.name, pre + g.Rel));
                    foreach (var k in n.Kids) FlatCurOnly(k);
                    return;
                }
                gen.Add((n.Name, n.Path));
                foreach (var k in n.Kids) Flat(k);
            }
            void FlatCurOnly(JNode n) { cur.Add((n.Name, n.Path)); foreach (var k in n.Kids) FlatCurOnly(k); }
            foreach (var r in mechNodes) Flat(r);
            string Find(List<(string name, string path)> list, string model, string group)
            {
                if (model == "" || group == "") return "";
                foreach (var x in list) if (x.name == model && IsInGroup(x.path, group)) return x.path;
                return "";
            }
            int inside = 0, same = 0, diff = 0, miss = 0;
            var ex = new List<string>();
            var bodyRe = new System.Text.RegularExpressions.Regex(@"(^Mesh_\d+$|-solid\d+$|^ｲﾝﾎﾟｰﾄ\d+$|\.sldprt$|^BRep_\d+$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            int bodyRefs = 0, bodySame = 0;
            foreach (var (model, group, where) in refs)
            {
                var a = Find(cur, model, group);
                if (!a.StartsWith(pre)) continue;
                inside++;
                var b = Find(gen, model, group);
                bool isBody = bodyRe.IsMatch(model);
                if (isBody) bodyRefs++;
                if (a == b) { same++; if (isBody) bodySame++; }
                else if (b == "") { miss++; if (ex.Count < 25) ex.Add($"  当たらない：{model}　group={group}　今の方={a.Substring(pre.Length)}"); }
                else { diff++; if (ex.Count < 25) ex.Add($"  別の節に当たる：{model}　group={group}　今の方={a.Substring(pre.Length)}　作った方={b.Substring(pre.Length)}"); }
            }
            W($"JSON の model の参照 {refs.Count}（model と group のある物）：今の方で「{anchorName}」の下に当たる {inside}");
            W($"その中で、作った方でも同じ節に当たる {same}・別の節に当たる {diff}・当たらない {miss}");
            W($"（体を指す参照 {bodyRefs}：同じ節に当たる {bodySame}）");
            foreach (var s in ex) W(s);
        }
    }
}
