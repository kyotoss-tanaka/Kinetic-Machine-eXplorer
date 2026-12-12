// 部品の体（ソリッド ボディ）の名前と、面がどの体か
//   面の番号（CString「moSimpleSurfIdRep_c,33,0, 」など）の 1 つめの数＝面を作ったフィーチャーの番号
//   組立の Contents/DisplayLists：部品ファイルの path の記録の後ろに、面の記録（面の番号）と体の記録（体の名前）が並ぶ。
//   体の記録は、その体の面の記録の後ろに来る。名前の付いた体（ｲﾝﾎﾟｰﾄ した体など）だけに記録がある
// Kinetic-Machine-eXplorer の Editor 用に写した物（元：Pixyz なしの変換の試し swread）。C# 9・.NET Standard 2.1 で通るように直してある
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System;

namespace Kmx.SwImport
{
    sealed class BodyRec
    {
        public string Name;
        public HashSet<int> Fids = new();
        public bool Surface => Regex.IsMatch(Name, @"-surface\d+$");
    }

    static class SwBodies
    {
        static readonly byte[] CLS = System.Text.Encoding.ASCII.GetBytes("uoBodyPropInfo_c");   // 体の記録の型の名前（流れの中の最初の記録だけ。2 度目からは「xx 80」の番号）
        static readonly byte[] SIG = { 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0 };
        static readonly Regex RE_FILE = new(@"^[A-Za-z]:[\x5c/].*\.sld(prt|asm)$", RegexOptions.IgnoreCase);
        static readonly Regex RE_FACE = new(@"^mo\w*SurfIdRep_c,(-?\d+),");

        public static int FidOf(string key) { var m = RE_FACE.Match(key); return m.Success ? int.Parse(m.Groups[1].Value) : int.MinValue; }

        /// DisplayLists → 部品ファイル（小文字）→ 体の記録の並び（同じファイルの記録が 2 度あれば、体の多い方）
        public static Dictionary<string, List<BodyRec>> Parse(byte[] b, bool single = false)
        {
            var o = new Dictionary<string, List<BodyRec>>();
            if (b == null) return o;
            string cur = single ? "" : null; List<BodyRec> list = single ? new() : null; var pending = new HashSet<int>();
            void Flush() { if (cur != null && list.Count > 0 && (!o.TryGetValue(cur, out var old) || old.Count < list.Count)) o[cur] = list; }
            foreach (var c in SwTess.CStrings(b))
            {
                if (!single && RE_FILE.IsMatch(c.Text)) { Flush(); cur = c.Text.ToLowerInvariant(); list = new(); pending = new(); continue; }
                if (cur == null) continue;
                int f = FidOf(c.Text);
                if (f != int.MinValue) { pending.Add(f); continue; }
                int s = c.Start;
                if (s >= 40 && b.AsSpan(s - 20, 20).SequenceEqual(SIG) && c.Text.Length > 0 && (b[s - 23] == 0x80 || b.AsSpan(s - 38, 16).SequenceEqual(CLS)))
                {
                    list.Add(new BodyRec { Name = c.Text, Fids = pending });
                    pending = new();
                }
            }
            Flush();
            return o;
        }
    }

    /// 部品ファイル（手元の .sldprt か、組立の中の仮想部品）から読む体の情報：フィーチャーの番号 → 名前・種類、形の入っている構成の番号
    sealed class SwPartFile
    {
        public string Path;
        public Dictionary<int, (string name, string type)> Features = new();
        public HashSet<int> PartitionConfigs = new();   // Contents/Config-N-Partition がある構成の番号（体＝BRep がファイルに入っている構成）
        public Dictionary<string, byte[]> Streams;

        static readonly Regex RE_EL = new(@"<(\w+)\s+id=""(-?\d+)""\s+Name=""([^""]*)""([^>]*)>");
        static readonly Regex RE_TYPE = new(@"\bType=""([^""]*)""");
        static readonly Regex RE_PART = new(@"^Contents/Config-(\d+)-Partition$");

        public static SwPartFile FromStreams(string path, Dictionary<string, byte[]> st)
        {
            var p = new SwPartFile { Path = path, Streams = st };
            if (st.TryGetValue("swXmlContents/KeyWords", out var kw))
            {
                var s = System.Text.Encoding.UTF8.GetString(kw);
                foreach (Match m in RE_EL.Matches(s))
                {
                    var t = RE_TYPE.Match(m.Groups[4].Value);
                    p.Features[int.Parse(m.Groups[2].Value)] = (System.Net.WebUtility.HtmlDecode(m.Groups[3].Value), t.Success ? System.Net.WebUtility.HtmlDecode(t.Groups[1].Value) : m.Groups[1].Value);
                }
            }
            foreach (var k in st.Keys) { var m = RE_PART.Match(k); if (m.Success) p.PartitionConfigs.Add(int.Parse(m.Groups[1].Value)); }
            return p;
        }

        public static SwPartFile Open(string path) =>
            FromStreams(path, SwContainer.ReadStreams(path, n => n == "swXmlContents/KeyWords" || n == "Contents/DisplayLists" || n.StartsWith("Contents/Config-") && n.EndsWith("-Partition") || n == "Config-0-FeatureBodies/LocalBodies" || n.StartsWith("docProps/")));

        public static bool IsSolidImport(string type) => type == "ｲﾝﾎﾟｰﾄ";
        public static bool IsSurfaceImport(string type) => type == "ｻｰﾌｪｽ-ｲﾝﾎﾟｰﾄ";
    }

    /// 形の面 1 つ（FaceTessellations の部品の形の中）
    sealed class SwFace
    {
        public int Off, N; public int[] Strips; public string Key; public int Fid = int.MinValue;
    }

    /// 部品の形（頂点は float×3・m・SolidWorks の部品の座標のまま）
    sealed class SwShape
    {
        public string Id;              // 組立のファイル名｜印
        public byte[] Data;            // 形のバイト列（頂点は Data の中）
        public List<SwFace> Faces = new();
        public double[] Min, Max;
        public int Verts => Faces.Sum(f => f.N);

        public static SwShape Read(string id, byte[] data)
        {
            var s = new SwShape { Id = id, Data = data };
            var F = SwTess.FacesRaw(data);
            var cs = SwTess.CStrings(data);
            int ci = 0;
            s.Min = new[] { double.MaxValue, double.MaxValue, double.MaxValue }; s.Max = new[] { double.MinValue, double.MinValue, double.MinValue };
            for (int i = 0; i < F.Count; i++)
            {
                var (off, n, st) = F[i];
                var f = new SwFace { Off = off, N = n, Strips = st };
                int end = off + 24 * n, next = i + 1 < F.Count ? F[i + 1].off : data.Length;
                while (ci < cs.Count && cs[ci].Start < end) ci++;
                for (int k = ci; k < cs.Count && cs[k].Start < next; k++)
                    if (cs[k].Text.StartsWith("mo")) { f.Key = cs[k].Text.Split((char)10)[0].Trim(); f.Fid = SwBodies.FidOf(cs[k].Text); break; }
                for (int k = 0; k < n; k++) for (int c = 0; c < 3; c++)
                    {
                        double v = BitConverter.ToSingle(data, off + 12 * k + 4 * c);
                        if (v < s.Min[c]) s.Min[c] = v; if (v > s.Max[c]) s.Max[c] = v;
                    }
                s.Faces.Add(f);
            }
            if (s.Faces.Count == 0) s.Min = s.Max = null;
            return s;
        }

        public (double[] mn, double[] mx) BoxOf(IEnumerable<int> faces)
        {
            double[] mn = { double.MaxValue, double.MaxValue, double.MaxValue }, mx = { double.MinValue, double.MinValue, double.MinValue };
            foreach (var i in faces)
            {
                var f = Faces[i];
                for (int k = 0; k < f.N; k++) for (int c = 0; c < 3; c++)
                    {
                        double v = BitConverter.ToSingle(Data, f.Off + 12 * k + 4 * c);
                        if (v < mn[c]) mn[c] = v; if (v > mx[c]) mx[c] = v;
                    }
            }
            return mn[0] == double.MaxValue ? (null, null) : (mn, mx);
        }

        /// つながった面の組（面どうしは頂点を共有しないので、同じ位置の頂点〈float のまま〉でつなぐ）
        public List<List<int>> Components(IList<int> faces)
        {
            var parent = new Dictionary<int, int>();
            int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
            foreach (var i in faces) parent[i] = i;
            // 近さ TOL（m）までの頂点を同じとみなす。升目に入れて、隣の升目（27）まで見る
            const double TOL = 1e-5;
            var cells = new Dictionary<(long, long, long), List<(float x, float y, float z, int face)>>();
            foreach (var i in faces)
            {
                var f = Faces[i];
                for (int k = 0; k < f.N; k++)
                {
                    int o = f.Off + 12 * k;
                    float x = BitConverter.ToSingle(Data, o), y = BitConverter.ToSingle(Data, o + 4), z = BitConverter.ToSingle(Data, o + 8);
                    long cx = (long)Math.Floor(x / TOL), cy = (long)Math.Floor(y / TOL), cz = (long)Math.Floor(z / TOL);
                    for (long dx = -1; dx <= 1; dx++) for (long dy = -1; dy <= 1; dy++) for (long dz = -1; dz <= 1; dz++)
                            if (cells.TryGetValue((cx + dx, cy + dy, cz + dz), out var l))
                                foreach (var p in l)
                                    if (p.face != i && Math.Abs(p.x - x) <= TOL && Math.Abs(p.y - y) <= TOL && Math.Abs(p.z - z) <= TOL)
                                    { int a = Find(i), b = Find(p.face); if (a != b) parent[a] = b; }
                    if (!cells.TryGetValue((cx, cy, cz), out var me)) cells[(cx, cy, cz)] = me = new();
                    if (me.Count < 8 && !me.Any(p => Find(p.face) == Find(i) && p.x == x && p.y == y && p.z == z)) me.Add((x, y, z, i));
                }
            }
            var groups = new Dictionary<int, List<int>>();
            foreach (var i in faces) { int r = Find(i); if (!groups.TryGetValue(r, out var l)) groups[r] = l = new(); l.Add(i); }
            return groups.Values.OrderBy(g => g.Min()).ToList();   // 形の中の面の順（いちばん前の面）
        }
    }

    /// 部品の下の体の節 1 つ
    sealed class SwBody
    {
        public string Name;
        public string Kind;          // named（名前の付いた体）・brep（名前の無い体＝BRep_n）・mesh（Mesh_1：部品ファイルにその構成の体が無い）・direct（部品の節に形を直接：ｻｰﾌｪｽ）
        public List<int> Faces = new();
        public double[] Min, Max;    // SolidWorks の部品の座標（m）
    }

    /// 体の名前の出どころ
    sealed class BodyInfo
    {
        public string From;                              // partfile・virtual・displaylists・none
        public List<(string name, HashSet<int> fids, bool surface)> Named = new();
        public bool? HasBrep;                            // 部品ファイルにその構成の体（Partition）があるか（ファイルが無ければ null）
    }

    static class BodySplit
    {
        // SolidWorks の普通のフィーチャーの名前（体の既定の名前＝最後のフィーチャーの名前）。名前の付いた体（ｲﾝﾎﾟｰﾄ した体）と分けるのに使う（部品ファイルが無い時だけ）
        static readonly Regex RE_NATIVE = new(@"^((ｶｯﾄ|ﾎﾞｽ) - (押し出し|回転|ｽｲｰﾌﾟ|ﾛﾌﾄ|厚み付け)|面取り|ﾌｨﾚｯﾄ|回転|ｽｲｰﾌﾟ|ﾛﾌﾄ|変換された|直線ﾊﾟﾀｰﾝ|円形ﾊﾟﾀｰﾝ|ｶｰﾌﾞ駆動ﾊﾟﾀｰﾝ|ｽｹｯﾁ駆動ﾊﾟﾀｰﾝ|ﾐﾗｰ|ｼｪﾙ|ﾘﾌﾞ|抜き勾配|ﾄﾞｰﾑ|ﾗｯﾌﾟ|ねじ山|移動/ｺﾋﾟｰ|組み合わせ|分割|ｽｹｰﾙ|厚み付け|削除/保持|ﾍﾞｰｽ-ﾌﾗﾝｼﾞ|ｴｯｼﾞ-ﾌﾗﾝｼﾞ|ﾍﾞｰｽﾍﾞﾝﾄﾞ|ｴｯｼﾞﾍﾞﾝﾄﾞ|ｽｹｯﾁﾍﾞﾝﾄﾞ|ﾍﾞﾝﾄﾞのﾐﾗｰ|ﾏｲﾀｰ ﾌﾗﾝｼﾞ|ﾀﾌﾞ|ｼﾞｮｸﾞ|ﾍﾐﾝｸﾞ|ﾌﾗｯﾄ-.*|穴|M[\d.]+ (ねじ穴|すきま穴|ﾀｯﾌﾟ穴)|[^ ]+ (ねじ穴|すきま穴|ｻﾞｸﾞﾘ|皿ｻﾞｸﾞﾘ)|ﾈｼﾞ山|Boss-Extrude|Cut-Extrude|Fillet|Chamfer|Revolve|Cut-Revolve|Sweep|Cut-Sweep|Loft|Shell|Mirror|LPattern|CirPattern)\d+$");

        public static bool LooksNative(string name) => RE_NATIVE.IsMatch(name);

        /// 体を分ける。faces＝形の面ぜんぶ
        public static List<SwBody> Split(SwShape s, BodyInfo bi)
        {
            var all = Enumerable.Range(0, s.Faces.Count).ToList();
            var bodies = new List<SwBody>();
            if (bi.HasBrep == false)
            {
                bodies.Add(new SwBody { Name = "Mesh_1", Kind = "mesh", Faces = all });
            }
            else
            {
                var solids = bi.Named.Where(n => !n.surface).ToList();
                var surfs = bi.Named.Where(n => n.surface).ToList();
                var byFid = new Dictionary<int, int>();   // フィーチャーの番号 → 体（solids の番号。ｻｰﾌｪｽは -2）
                for (int i = 0; i < solids.Count; i++) foreach (var f in solids[i].fids) byFid.TryAdd(f, i);
                foreach (var sf in surfs) foreach (var f in sf.fids) byFid.TryAdd(f, -2);
                var assign = new int[s.Faces.Count];
                var rest = new List<int>();
                for (int i = 0; i < s.Faces.Count; i++)
                {
                    assign[i] = byFid.TryGetValue(s.Faces[i].Fid, out var b) ? b : -1;
                    if (assign[i] == -1) rest.Add(i);
                }
                if (rest.Count > 0)
                {
                    if (solids.Count == 1 && surfs.Count == 0) foreach (var i in rest) assign[i] = 0;
                    else if (solids.Count + surfs.Count > 0)
                    {
                        // つながった組ごとに、名前の分かっている面の多い体へ
                        foreach (var comp in s.Components(all))
                        {
                            var known = comp.Where(i => assign[i] != -1).GroupBy(i => assign[i]).OrderByDescending(g => g.Count()).FirstOrDefault();
                            if (known == null) continue;
                            foreach (var i in comp) if (assign[i] == -1) assign[i] = known.Key;
                        }
                    }
                }
                for (int i = 0; i < solids.Count; i++)
                {
                    var f = Enumerable.Range(0, s.Faces.Count).Where(k => assign[k] == i).ToList();
                    if (f.Count > 0) bodies.Add(new SwBody { Name = solids[i].name, Kind = "named", Faces = f });
                }
                var sfFaces = Enumerable.Range(0, s.Faces.Count).Where(k => assign[k] == -2).ToList();
                if (sfFaces.Count > 0)
                {
                    // ｻｰﾌｪｽの体：2 つ以上なら部品の節に直接（1 つの形）。1 つなら BRep_1（試しの組立の 3 例から。確かめは足りない）
                    if (surfs.Count >= 2) bodies.Add(new SwBody { Name = "", Kind = "direct", Faces = sfFaces });
                    else rest.AddRange(sfFaces.Where(k => !rest.Contains(k)));
                }
                var left = Enumerable.Range(0, s.Faces.Count).Where(k => assign[k] == -1 || (assign[k] == -2 && surfs.Count < 2)).ToList();
                if (left.Count > 0)
                {
                    int no = 1;
                    foreach (var comp in s.Components(left)) bodies.Add(new SwBody { Name = "BRep_" + no++, Kind = "brep", Faces = comp });
                }
            }
            foreach (var b in bodies) (b.Min, b.Max) = s.BoxOf(b.Faces);
            return bodies;
        }
    }

    /// 部品の節 → 体の名前の出どころを探す
    sealed class BodyResolver
    {
        readonly Dictionary<string, string> local;                     // ファイル名（小文字）→ 手元の path
        readonly Dictionary<string, SwPartFile> cache = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<SwFile, Dictionary<string, List<BodyRec>>> dl = new();
        readonly List<SwFile> files;

        public BodyResolver(string cadRoot, IEnumerable<SwFile> asmFiles)
        {
            local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (cadRoot != null)
                foreach (var f in Directory.EnumerateFiles(cadRoot, "*.sldprt", SearchOption.AllDirectories)) local.TryAdd(System.IO.Path.GetFileName(f), f);
            files = asmFiles.ToList();
            foreach (var f in files) dl[f] = SwBodies.Parse(f.Streams.GetValueOrDefault("Contents/DisplayLists"));
        }

        public SwPartFile PartFile(SwNode n, out string from)
        {
            from = null;
            if (n.FilePath == null) return null;
            string fn = System.IO.Path.GetFileName(n.FilePath.Replace((char)92, '/'));
            if (cache.TryGetValue(n.FilePath, out var p)) { from = p == null ? null : p.Path.StartsWith("VirtualComp/") ? "virtual" : "partfile"; return p; }
            if (local.TryGetValue(fn, out var lp)) { p = SwPartFile.Open(lp); from = "partfile"; }
            else
            {
                // 仮想部品：組立のファイルの中の流れ「VirtualComp/<名前の ^ の前>」（部品ファイルと同じ入れ物）
                string vn = "VirtualComp/" + System.IO.Path.GetFileNameWithoutExtension(fn).Split('^')[0];
                foreach (var f in new[] { n.Ctx }.Concat(files).Where(f => f != null))
                    if (f.Streams.TryGetValue(vn, out var vb))
                    {
                        var st = new Dictionary<string, byte[]>();
                        foreach (var s in SwContainer.ReadAll(vb)) st.TryAdd(s.Name, s.Data);
                        p = SwPartFile.FromStreams(vn, st); from = "virtual"; break;
                    }
            }
            cache[n.FilePath] = p;
            return p;
        }

        public BodyInfo Info(SwNode n, SwShape s = null)
        {
            var bi = new BodyInfo { From = "none" };
            var p = PartFile(n, out var from);
            if (p != null && p.Features.Count > 0)
            {
                bi.From = from;
                // 体の名前は部品ファイルの DisplayLists の体の記録（ｲﾝﾎﾟｰﾄ の後で名前を変えた体：「0111863」など）。
                // 名前の付いた体＝面がｲﾝﾎﾟｰﾄ のフィーチャーの体。記録の無いｲﾝﾎﾟｰﾄ はフィーチャーの名前
                var imp = p.Features.Where(kv => SwPartFile.IsSolidImport(kv.Value.type) || SwPartFile.IsSurfaceImport(kv.Value.type)).ToDictionary(kv => kv.Key, kv => kv.Value);
                var recs = SwBodies.Parse(p.Streams.GetValueOrDefault("Contents/DisplayLists"), true).GetValueOrDefault("") ?? new();
                var used = new HashSet<int>();
                foreach (var r in recs)
                {
                    var f = r.Fids.Where(imp.ContainsKey).ToHashSet();
                    if (f.Count == 0) continue;
                    bi.Named.Add((r.Name, f, f.Any(x => SwPartFile.IsSurfaceImport(imp[x].type))));
                    used.UnionWith(f);
                }
                foreach (var (id, (nm, t)) in imp.OrderBy(k => k.Key))
                    if (!used.Contains(id)) bi.Named.Add((nm, new HashSet<int> { id }, SwPartFile.IsSurfaceImport(t)));
                if (n.RefConfigId >= 0 && p.PartitionConfigs.Count > 0) bi.HasBrep = p.PartitionConfigs.Contains(n.RefConfigId);
                return bi;
            }
            string key = (n.FilePath ?? "").ToLowerInvariant();
            foreach (var f in new[] { n.Ctx }.Concat(files).Where(f => f != null).Distinct())
                if (dl.TryGetValue(f, out var d) && d.TryGetValue(key, out var recs))
                {
                    bi.From = "displaylists";
                    foreach (var r in recs)
                        if (!BodySplit.LooksNative(r.Name)) bi.Named.Add((r.Name, r.Fids, r.Surface));
                    return bi;
                }
            // 手掛かりが無い時の推定：ｲﾝﾎﾟｰﾄ した面（moSimpleSurfIdRep_c）のフィーチャーごとに「ｲﾝﾎﾟｰﾄ1」「ｲﾝﾎﾟｰﾄ2」…（名前を変えた体は外れる）
            if (s != null)
            {
                var fids = s.Faces.Where(f => f.Key != null && f.Key.StartsWith("moSimpleSurfIdRep_c,")).Select(f => f.Fid).Distinct().OrderBy(x => x).ToList();
                if (fids.Count > 0) { bi.From = "none(推定)"; int k = 1; foreach (var f in fids) bi.Named.Add(("ｲﾝﾎﾟｰﾄ" + k++, new HashSet<int> { f }, false)); }
            }
            return bi;
        }
    }
}
