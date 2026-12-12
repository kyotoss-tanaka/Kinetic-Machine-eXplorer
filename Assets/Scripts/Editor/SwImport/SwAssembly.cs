// 組立の木を作る（qdx/sw/prefab.py の write の写し＋試しの足し）。
//   nested：下の組立のファイルが手元にあれば、その下の木（位置・名前・非表示）と形はそのファイルから読む
//           （上の組立のファイルの中の木は、上を最後に保存した時の物で古いことがある。QDX の資料 7 章）
//   fallback：形の対応表に path が無い部品は、番号の同じ・名前の違う行の形を使う（試し）
/// 組立のファイル 1 本（流れ・木の XML・形の対応表）
// Kinetic-Machine-eXplorer の Editor 用に写した物（元：Pixyz なしの変換の試し swread）。C# 9・.NET Standard 2.1 で通るように直してある
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using System;

namespace Kmx.SwImport
{
    sealed class SwFile
    {
        public static readonly XNamespace NS = "http://www.solidworks.com/sw2003/schema";
        public string Path;
        public Dictionary<string, byte[]> Streams;
        public XElement Xml;
        public Dictionary<string, XElement> Models = new(), ById = new();
        public Dictionary<string, string> Files;
        public XElement Top; public string TopName, CfgName;
        public SwTess.Bodies Bodies;
        Dictionary<string, XElement> refByPath;
        /// このファイルの木の path（「部品-番号@親/…」）→ swReference
        public Dictionary<string, XElement> RefByPath
        {
            get
            {
                if (refByPath != null) return refByPath;
                refByPath = new Dictionary<string, XElement>();
                void W(XElement model, string prefix, int depth)
                {
                    if (depth > 40) return;
                    foreach (var x in model.Elements(NS + "swReference"))
                    {
                        string seg = $"{(string)x.Attribute("swComponentName")}-{(string)x.Attribute("swReferenceNumber")}@{(string)model.Attribute("swName")}";
                        string p = prefix.Length > 0 ? prefix + "/" + seg : seg;
                        refByPath[p] = x;
                        var m = ById.TryGetValue((string)x.Attribute("swModelRef") ?? "", out var mm) ? mm : null;
                        var sub = m != null && Models.TryGetValue((string)m.Attribute("swName"), out var ss) ? ss : null;
                        if (sub != null && sub.Elements(NS + "swReference").Any()) W(sub, p, depth + 1);
                    }
                }
                W(Top, "", 0);
                return refByPath;
            }
        }

        /// 構成ごとの流れ（Contents/Config-0 など）。部品の並び（FeatureManager の木の順）が入っている
        static readonly System.Text.RegularExpressions.Regex ConfigStream = new System.Text.RegularExpressions.Regex(@"^Contents/Config-\d+$");

        /// 部品の名前（「名前-番号」）が、構成の流れに最初に出てくる位置（無ければ -1）。名前の数をいちばん多く含む構成の流れで見る。
        /// Pixyz の子の並びはこの順（FeatureManager の木の順）。COMPINSTANCETREE の順とは違うことがある
        public int[] ConfigOrder(IList<string> insts)
        {
            int[] best = null; int bestHits = -1;
            foreach (var kv in Streams.Where(k => ConfigStream.IsMatch(k.Key)).OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var pos = insts.Select(n => FindCStr(kv.Value, n)).ToArray();
                int hits = pos.Count(p => p >= 0);
                if (hits > bestHits) { best = pos; bestHits = hits; }
            }
            return best;
        }

        /// SolidWorks の文字列（FF FE FF・文字の数・UTF-16）で、ちょうどその名前の物を探す（「-1」が「-10」に当たらないように）
        static int FindCStr(byte[] b, string s)
        {
            var u = System.Text.Encoding.Unicode.GetBytes(s);
            byte[] pat;
            if (s.Length < 255)
            {
                pat = new byte[4 + u.Length];
                pat[0] = 0xFF; pat[1] = 0xFE; pat[2] = 0xFF; pat[3] = (byte)s.Length;
                Buffer.BlockCopy(u, 0, pat, 4, u.Length);
            }
            else pat = u;
            return SwContainer.IndexOf(b, pat, 0);
        }

        public static SwFile Open(string path)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var f = new SwFile { Path = path, Streams = SwContainer.ReadStreams(path, n => n == "swXmlContents/COMPINSTANCETREE" || n == "Contents/DisplayLists" || n.StartsWith("VirtualComp/") || n.StartsWith("FaceTessellations/") || ConfigStream.IsMatch(n)) };
            if (!f.Streams.TryGetValue("swXmlContents/COMPINSTANCETREE", out var xml)) throw new Exception($"{System.IO.Path.GetFileName(path)}：COMPINSTANCETREE がありません");
            f.Xml = XElement.Load(new MemoryStream(xml));
            foreach (var m in f.Xml.Descendants(NS + "swModel"))
            {
                f.ById[(string)m.Attribute("id")] = m;
                string nm = (string)m.Attribute("swName");
                if (m.Elements(NS + "swReference").Any() || !f.Models.ContainsKey(nm)) f.Models[nm] = m;
            }
            f.Files = f.Xml.Descendants(NS + "swFile").ToDictionary(x => (string)x.Attribute("id"), x => ((string)x.Attribute("swPath") ?? ""));
            var cfg = f.Xml.Descendants(NS + "swConfiguration").FirstOrDefault();
            XElement top = cfg != null && f.ById.TryGetValue((string)cfg.Attribute("swModelRef"), out var t0) ? t0 : null;
            if (top != null && f.Models.TryGetValue((string)top.Attribute("swName"), out var t1)) top = t1;
            if (top == null) throw new Exception("組立のいちばん上が見つかりません");
            f.Top = top; f.TopName = (string)top.Attribute("swName"); f.CfgName = (string)cfg.Attribute("swName") ?? "ﾃﾞﾌｫﾙﾄ";
            long tRead = sw.ElapsedMilliseconds;
            f.Bodies = new SwTess.Bodies(f.Streams);
                    return f;
        }
    }

    sealed class SwAssembly
    {
        static readonly XNamespace NS = SwFile.NS;
        public List<SwNode> Nodes = new();
        public SwNode Root, CfgNode;
        public SwFile Main;
        public List<(string path, string why)> Skipped = new();
        public Dictionary<string, int> Stat = new() { ["parts"] = 0, ["hidden"] = 0, ["nogeo"] = 0, ["asm"] = 0 };
        public List<string> NestedUsed = new(), NestedMissing = new();
        public List<string> ConfigWarn = new();
        public List<SwFile> Files = new();   // 読んだ組立のファイル（上と、手元から読んだ下の組立）
        public Dictionary<string, byte[]> Streams => Main.Streams;

        public static double[] QuatRows(double[][] R)
        {
            var m = new double[3, 3];
            for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) m[r, c] = R[c][r];
            double tr = m[0, 0] + m[1, 1] + m[2, 2], w, x, y, z, s;
            if (tr > 0) { s = Math.Sqrt(tr + 1.0) * 2; w = 0.25 * s; x = (m[2, 1] - m[1, 2]) / s; y = (m[0, 2] - m[2, 0]) / s; z = (m[1, 0] - m[0, 1]) / s; }
            else if (m[0, 0] > m[1, 1] && m[0, 0] > m[2, 2]) { s = Math.Sqrt(1.0 + m[0, 0] - m[1, 1] - m[2, 2]) * 2; w = (m[2, 1] - m[1, 2]) / s; x = 0.25 * s; y = (m[0, 1] + m[1, 0]) / s; z = (m[0, 2] + m[2, 0]) / s; }
            else if (m[1, 1] > m[2, 2]) { s = Math.Sqrt(1.0 + m[1, 1] - m[0, 0] - m[2, 2]) * 2; w = (m[0, 2] - m[2, 0]) / s; x = (m[0, 1] + m[1, 0]) / s; y = 0.25 * s; z = (m[1, 2] + m[2, 1]) / s; }
            else { s = Math.Sqrt(1.0 + m[2, 2] - m[0, 0] - m[1, 1]) * 2; w = (m[1, 0] - m[0, 1]) / s; x = (m[0, 2] + m[2, 0]) / s; y = (m[1, 2] + m[2, 1]) / s; z = 0.25 * s; }
            double n = Math.Sqrt(x * x + y * y + z * z + w * w); if (n == 0) n = 1;
            return new[] { x / n, y / n, z / n, w / n };
        }

        static (string name, string num, string parent) Seg(string s)
        {
            int at = s.LastIndexOf('@');
            string inst = at >= 0 ? s.Substring(0, at) : s, par = at >= 0 ? s.Substring(at + 1) : "";
            int d = inst.LastIndexOf('-');
            return d >= 0 ? (inst.Substring(0, d), inst.Substring(d + 1), par) : (inst, "", par);
        }

        static string StripRev(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"-dd$", "");

        /// 形の対応表に path が無い時の代わり（試し）：段の数が同じで、各段の「番号」が同じ（名前は違ってよい）・まだ使っていない行。1 つに決まる時だけ
        static string FallbackStamp(SwTess.Bodies bodies, string pth, HashSet<string> used, out string why)
        {
            why = null;
            var segs = pth.Split('/');
            var cands = new List<SwTess.Entry>();
            foreach (var e in bodies.Entries)
            {
                var es = e.Path.Split('/');
                if (es.Length != segs.Length || used.Contains(e.Path)) continue;
                bool ok = true; int diff = 0;
                for (int i = 0; i < segs.Length && ok; i++)
                {
                    if (es[i] == segs[i]) continue;
                    var a = Seg(es[i]); var b = Seg(segs[i]);
                    // 違ってよいのは版（名前の終わりの -00・-10 など）だけ
                    if (a.num != b.num || StripRev(a.name) != StripRev(b.name) || StripRev(a.parent) != StripRev(b.parent)) { ok = false; break; }
                    diff++;
                }
                if (ok && diff > 0) cands.Add(e);
            }
            var good = cands.Where(c => bodies.StampOf(c.Path) != null).ToList();
            if (good.Count != 1) return null;
            why = good[0].Path.Split('/').Last();
            return bodies.StampOf(good[0].Path);
        }

        /// resolve：組立のファイルの path（H:\…）→ 手元のファイル（無ければ null）。nested の時だけ使う
        public static SwAssembly Read(string sldasm, bool geometry = true, bool fallback = false, Func<string, string> resolve = null)
        {
            var A = new SwAssembly();
            var main = SwFile.Open(sldasm);
            A.Main = main;
            var opened = new Dictionary<string, SwFile>(StringComparer.OrdinalIgnoreCase) { [Path.GetFullPath(sldasm)] = main };
            var rawCache = new Dictionary<(SwFile, string), (double[] mn, double[] mx, int nv, int nf, int nt)>();

            SwNode Add(string nm, SwNode parent)
            {
                var nd = new SwNode { Id = A.Nodes.Count + 1, Name = nm, Parent = parent };
                A.Nodes.Add(nd); parent?.Kids.Add(nd);
                return nd;
            }

            void Walk(SwFile ctx, XElement model, SwNode parent, string prefix, List<(SwFile f, string pre)> outer)
            {
                foreach (var x in model.Elements(NS + "swReference"))
                {
                    string inst = $"{(string)x.Attribute("swComponentName")}-{(string)x.Attribute("swReferenceNumber")}";
                    string seg = $"{inst}@{(string)model.Attribute("swName")}";
                    string pth = prefix.Length > 0 ? prefix + "/" + seg : seg;
                    // 外の組立のファイルで、この部品を非表示・抑制にしていれば従う（上の組立から下の部品を隠した時は上のファイルに入る）
                    string outerHide = null;
                    foreach (var (of, op) in outer)
                        if (of.RefByPath.TryGetValue(op + "/" + seg, out var ox) && ((string)ox.Attribute("swSuppressed") == "YES" || (string)ox.Attribute("swHidden") == "YES"))
                        { outerHide = (string)ox.Attribute("swSuppressed") == "YES" ? "抑制（外のファイル）" : "非表示（外のファイル）"; break; }
                    if (outerHide != null)
                    {
                        A.Stat["hiddenOuter"] = A.Stat.GetValueOrDefault("hiddenOuter") + 1;
                        A.Skipped.Add((parent.FullPath + "/" + inst, outerHide));
                        continue;
                    }
                    if ((string)x.Attribute("swSuppressed") == "YES" || (string)x.Attribute("swHidden") == "YES")
                    {
                        A.Stat["hidden"]++;
                        A.Skipped.Add((parent.FullPath + "/" + inst, (string)x.Attribute("swSuppressed") == "YES" ? "抑制" : "非表示"));
                        continue;
                    }
                    var M = ((string)x.Attribute("swTransform")).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                    var q = QuatRows(new[] { M.Skip(0).Take(3).ToArray(), M.Skip(4).Take(3).ToArray(), M.Skip(8).Take(3).ToArray() });
                    var nd = Add(inst, parent);
                    nd.RawPos = new[] { M[12], M[13], M[14] }; nd.RawRot = q;
                    nd.Pos = new[] { -M[12], M[13], M[14] }; nd.Rot = new[] { q[0], -q[1], -q[2], q[3] };
                    nd.SwPath = pth; nd.CompName = (string)x.Attribute("swComponentName"); nd.Ctx = ctx; nd.SrcFile = ctx.Path;
                    nd.RefConfig = (string)x.Attribute("swConfigurationName");
                    XElement m = ctx.ById.TryGetValue((string)x.Attribute("swModelRef") ?? "", out var mm) ? mm : null;
                    if (m != null) nd.FilePath = ctx.Files.TryGetValue((string)m.Attribute("swFileRef") ?? "", out var fp) ? fp : null;
                    if (m != null && int.TryParse((string)m.Attribute("swConfigurationId"), out var cid)) nd.RefConfigId = cid;
                    XElement sub = m != null && ctx.Models.TryGetValue((string)m.Attribute("swName"), out var ss) ? ss : null;
                    if (sub != null && sub.Elements(NS + "swReference").Any())
                    {
                        nd.IsAsm = true; A.Stat["asm"]++;
                        string local = resolve != null && nd.FilePath != null ? resolve(nd.FilePath) : null;
                        if (local != null)
                        {
                            string key = Path.GetFullPath(local);
                            if (!opened.TryGetValue(key, out var f2)) opened[key] = f2 = SwFile.Open(local);
                            if (f2 != ctx)
                            {
                                if (!A.NestedUsed.Contains(local)) A.NestedUsed.Add(local);
                                if (nd.RefConfig != null && f2.CfgName != nd.RefConfig) A.ConfigWarn.Add($"{nd.FullPath}：参照の構成「{nd.RefConfig}」・ファイルの構成「{f2.CfgName}」");
                                var o2 = new List<(SwFile, string)> { (ctx, pth) };
                                foreach (var (of, op) in outer) o2.Add((of, op + "/" + seg));
                                Walk(f2, f2.Top, nd, "", o2);
                                continue;
                            }
                        }
                        else if (resolve != null && nd.FilePath != null && !A.NestedMissing.Contains(nd.FilePath)) A.NestedMissing.Add(nd.FilePath);
                        Walk(ctx, sub, nd, pth, outer);
                        continue;
                    }
                    nd.IsPart = true;
                    nd.InDirectory = ctx.Bodies.ByPath.ContainsKey(pth);
                    nd.Stamp = ctx.Bodies.StampOf(pth);
                    if (nd.Stamp == null)
                    {
                        // 外の組立のファイルの形の対応表も見る（内から順に）
                        foreach (var (of, op) in outer)
                        {
                            string p2 = op + "/" + seg;
                            var st2 = of.Bodies.StampOf(p2);
                            if (st2 != null) { nd.Stamp = st2; nd.Ctx = of; nd.OuterGeo = System.IO.Path.GetFileName(of.Path); A.Stat["outerGeo"] = A.Stat.GetValueOrDefault("outerGeo") + 1; break; }
                        }
                    }
                }
                SortKids(ctx, parent);
            }

            // 子の並びを Pixyz と同じ FeatureManager の木の順にする（KMX の GetModelPath は最初に当たった節を使うので、並びが効く）。
            // 構成の流れに名前が 1 つでも無ければ、COMPINSTANCETREE の順のまま
            void SortKids(SwFile ctx, SwNode parent)
            {
                if (parent.Kids.Count < 2) return;
                var pos = ctx.ConfigOrder(parent.Kids.Select(k => k.Name).ToList());
                if (pos == null || pos.Any(p => p < 0))
                {
                    A.Stat["orderKept"] = A.Stat.GetValueOrDefault("orderKept") + 1;
                    return;
                }
                var sorted = parent.Kids.Select((k, i) => (k, p: pos[i], i)).OrderBy(x => x.p).ThenBy(x => x.i).Select(x => x.k).ToList();
                if (!sorted.SequenceEqual(parent.Kids)) A.Stat["orderChanged"] = A.Stat.GetValueOrDefault("orderChanged") + 1;
                parent.Kids.Clear();
                parent.Kids.AddRange(sorted);
            }

            void Geo(SwNode nd)
            {
                string stamp = nd.Stamp;
                if (stamp == null) { A.Stat["nogeo"]++; return; }
                if (!geometry) { A.Stat["parts"]++; return; }
                if (!rawCache.TryGetValue((nd.Ctx, stamp), out var rc))
                {
                    var data = nd.Ctx.Bodies.Data(stamp);
                    var F = SwTess.FacesRaw(data);
                    var mn = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
                    var mx = new[] { double.MinValue, double.MinValue, double.MinValue };
                    int nv = 0, nt = 0;
                    foreach (var (off, n, strips) in F)
                    {
                        for (int k = 0; k < n; k++)
                        {
                            double vx = BitConverter.ToSingle(data, off + 12 * k), vy = BitConverter.ToSingle(data, off + 12 * k + 4), vz = BitConverter.ToSingle(data, off + 12 * k + 8);
                            if (vx < mn[0]) mn[0] = vx; if (vx > mx[0]) mx[0] = vx;
                            if (vy < mn[1]) mn[1] = vy; if (vy > mx[1]) mx[1] = vy;
                            if (vz < mn[2]) mn[2] = vz; if (vz > mx[2]) mx[2] = vz;
                        }
                        nv += n; foreach (var L in strips) nt += Math.Max(0, L - 2);
                    }
                    rc = nv > 0 ? (mn, mx, nv, F.Count, nt) : (null, null, 0, 0, 0);
                    rawCache[(nd.Ctx, stamp)] = rc;
                }
                if (rc.nv == 0) { A.Stat["nogeo"]++; nd.Stamp = null; return; }
                nd.BoxMin = rc.mn; nd.BoxMax = rc.mx; nd.Verts = rc.nv; nd.Faces = rc.nf; nd.Tris = rc.nt;
                A.Stat["parts"]++;
            }

            A.Root = Add(main.TopName, null);
            A.CfgNode = Add(main.CfgName, Add(main.TopName, Add(main.TopName + ".sldasm", A.Root)));
            Walk(main, main.Top, A.CfgNode, "", new List<(SwFile, string)>());
            if (fallback)
            {
                foreach (var g in A.Nodes.Where(n => n.IsPart && n.Stamp == null).GroupBy(n => n.Ctx))
                {
                    var used = new HashSet<string>(A.Nodes.Where(n => n.Ctx == g.Key && n.SwPath != null).Select(n => n.SwPath));
                    foreach (var nd in g)
                    {
                        nd.Stamp = FallbackStamp(g.Key.Bodies, nd.SwPath, used, out var why);
                        if (nd.Stamp != null) { nd.Fallback = why; A.Stat["fallback"] = A.Stat.GetValueOrDefault("fallback") + 1; }
                    }
                }
            }
            // 同じ部品のファイル・同じ構成の部品は形も同じ（部品の座標）。形の無い部品は、ほかの置き場所の形を使う
            var byFile = new Dictionary<string, (SwFile, string)>(StringComparer.OrdinalIgnoreCase);
            foreach (var nd in A.Nodes.Where(n => n.IsPart && n.Stamp != null && n.FilePath != null))
                byFile.TryAdd(nd.FilePath + "|" + nd.RefConfig, (nd.Ctx, nd.Stamp));
            foreach (var nd in A.Nodes.Where(n => n.IsPart && n.Stamp == null && n.FilePath != null))
                if (byFile.TryGetValue(nd.FilePath + "|" + nd.RefConfig, out var hit))
                {
                    nd.Ctx = hit.Item1; nd.Stamp = hit.Item2; nd.Fallback = "同じファイル";
                    A.Stat["sameFile"] = A.Stat.GetValueOrDefault("sameFile") + 1;
                }
            foreach (var nd in A.Nodes.Where(n => n.IsPart)) Geo(nd);
            A.Stat["meshes"] = rawCache.Count;
            A.Stat["files"] = opened.Count;
            A.Files = opened.Values.ToList();
            return A;
        }

        /// 手元の組立を名前で探す（CAD の下ぜんぶ）
        public static Func<string, string> LocalResolver(string cadRoot)
        {
            var idx = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var f in Directory.EnumerateFiles(cadRoot, "*.*", SearchOption.AllDirectories))
                if (f.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) && !idx.ContainsKey(Path.GetFileName(f))) idx[Path.GetFileName(f)] = f;
                    return p => idx.TryGetValue(Path.GetFileName(p.Replace('\\', '/')), out var l) ? l : null;
        }
    }
}
