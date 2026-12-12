// 読み取りの結果をまとめた 1 つのデータ：木・体・形・色・メタデータ（次は Unity の Editor でこれから prefab を作る）
//   座標はどれも SolidWorks のまま（右手系・m）。Unity（Pixyz の prefab と同じ決まり）へは ToUnity* で直す：
//   位置 (x, y, −z)・回転 (−x, −y, z, w)・頂点 (x, y, −z)（三角形の向きは裏返る）。.sldasm の節は Y 軸まわり 180°（回転 (0,1,0,0)）
// Kinetic-Machine-eXplorer の Editor 用に写した物（元：Pixyz なしの変換の試し swread）。C# 9・.NET Standard 2.1 で通るように直してある
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System;

namespace Kmx.SwImport
{
    sealed class SwModel
    {
        public SwAssembly Asm;                                               // 木（Asm.Root・Asm.CfgNode・Asm.Nodes。部品の節は IsPart）
        public Dictionary<string, SwShape> Shapes = new();                   // 形（Id＝組立のファイル名｜印）。同じ形は 1 つ
        public Dictionary<SwNode, SwShape> ShapeOf = new();                  // 部品の節 → 形
        public Dictionary<SwNode, List<SwBody>> Bodies = new();              // 部品の節 → 体（下の節。Kind=direct は部品の節に直接）
        public Dictionary<SwNode, string> BodyFrom = new();                  // 体の名前の出どころ（partfile・virtual・displaylists・none(推定)・none）
        public Dictionary<SwNode, (double[] rgb, double alpha)> Colors = new(); // 部品の色（外観）と透け
        public Dictionary<SwNode, Dictionary<string, double[]>> FaceColors = new(); // 部品の節 → 面の番号（SwFace.Key）→ 色（面ごとの外観）
        public Dictionary<SwNode, List<(string k, string v)>> Meta = new();  // 部品・組立の節 → メタデータ（Pixyz の書き方。手元にファイルがある物だけ）
        public List<string> Warnings = new();

        public static readonly double[] DEFAULT_RGB = { 0.8, 0.8, 0.8 };

        public static SwModel Load(string sldasm, string cadRoot, bool fallback = true)
        {
            var M = new SwModel();
            M.Asm = SwAssembly.Read(sldasm, true, fallback, cadRoot != null ? SwAssembly.LocalResolver(cadRoot) : null);
            var R = new BodyResolver(cadRoot, M.Asm.Files);
            var colors = M.Asm.Files.ToDictionary(f => f, f => SwColor.Read(f.Streams.GetValueOrDefault("Contents/DisplayLists")));
            var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (cadRoot != null)
                foreach (var f in Directory.EnumerateFiles(cadRoot, "*.*", SearchOption.AllDirectories))
                    if (f.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)) local.TryAdd(Path.GetFileName(f), f);
            var metaCache = new Dictionary<string, List<(string, string)>>(StringComparer.OrdinalIgnoreCase);
            var byPath = M.Asm.Files.ToDictionary(f => f.Path, f => f, StringComparer.OrdinalIgnoreCase);
            var partColors = new Dictionary<string, SwColor.Part>(StringComparer.OrdinalIgnoreCase);

            foreach (var n in M.Asm.Nodes)
            {
                // メタデータ（部品ファイル・組立ファイルの docProps）
                string lp = null;
                if (n.FilePath != null && local.TryGetValue(Path.GetFileName(n.FilePath.Replace((char)92, '/')), out lp))
                {
                    if (!metaCache.TryGetValue(lp, out var mt)) metaCache[lp] = mt = PixyzMeta(SwMeta.FileProps(lp, out _));
                    M.Meta[n] = mt;
                }
                if (!n.IsPart) continue;
                SwShape s = null;
                if (n.Stamp != null)
                {
                    string id = Path.GetFileName(n.Ctx.Path) + "|" + n.Stamp;
                    if (!M.Shapes.TryGetValue(id, out s)) M.Shapes[id] = s = SwShape.Read(id, n.Ctx.Bodies.Data(n.Stamp));
                    M.ShapeOf[n] = s;
                }
                var bi = R.Info(n, s);
                M.BodyFrom[n] = bi.From;
                M.Bodies[n] = s != null ? BodySplit.Split(s, bi) : new List<SwBody>();
                // 色：組立で部品に付けた外観（部品の path）→ 部品ファイルの外観・色 → 組立の中の部品ファイルの色の写し。
                // 面の色：部品ファイルの面の外観・色に、組立で面に付けた色を重ねる（組立で部品に外観を付けた時は、部品ファイルの面の色は使わない）
                (double[] rgb, double alpha)? c = null; Dictionary<string, double[]> fc = null;
                foreach (var f in new[] { n.SrcFile != null && byPath.TryGetValue(n.SrcFile, out var sf) ? sf : null, n.Ctx }.Where(f => f != null).Distinct())
                {
                    var col = colors[f];
                    if (c == null && col.ByPath.TryGetValue(n.SwPath, out var cp)) c = cp;
                    if (fc == null && col.Face.TryGetValue(n.SwPath, out var ff)) fc = ff;
                }
                SwColor.Part pc = null;
                if (lp != null && lp.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    lock (partColors)
                        if (!partColors.TryGetValue(lp, out pc))
                            partColors[lp] = pc = SwColor.ReadPart(SwContainer.ReadStreams(lp, x => x == "Contents/DisplayLists").GetValueOrDefault("Contents/DisplayLists"));
                }
                if (c == null && pc?.Body != null) c = pc.Body;
                // 透けは部品ファイルの材質に入っている（組立の色の記録では透けが取れないことがある）
                else if (c != null && pc?.Body != null && pc.Body.Value.alpha < 1 && c.Value.alpha >= 1) c = (c.Value.rgb, pc.Body.Value.alpha);
                if (c == null && n.FilePath != null)
                    foreach (var col in colors.Values) if (col.ByFile.TryGetValue(n.FilePath.ToUpperInvariant(), out var cf)) { c = cf; break; }
                if (pc != null && (pc.Face.Count > 0 || pc.Feature.Count > 0))
                {
                    // 部品ファイルの体の外観（形の作りの面の全部）→ 面の色 → 組立の中の面の色、の順に重ねる
                    var merged = new Dictionary<string, double[]>();
                    if (s != null && pc.Feature.Count > 0)
                        foreach (var f in s.Faces)
                            if (f.Key != null && pc.Feature.TryGetValue(SwColor.FeaturePrefix(f.Key), out var fcol)) merged[f.Key] = fcol;
                    foreach (var kv in pc.Face) merged[kv.Key] = kv.Value;
                    if (fc != null) foreach (var kv in fc) merged[kv.Key] = kv.Value;
                    fc = merged;
                }
                M.Colors[n] = c ?? (DEFAULT_RGB, 1.0);
                if (fc != null) M.FaceColors[n] = fc;
            }
            return M;
        }

        /// 部品ファイルの性質 → Pixyz の Metadata の書き方（改行は LF・Yes/No は 1/0・空は出さない）
        public static List<(string k, string v)> PixyzMeta(Dictionary<string, string> props)
        {
            var o = new List<(string, string)>();
            foreach (var (k, v0) in props)
            {
                var v = (v0 ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Trim();
                if (v.Length == 0) continue;
                if (v == "Yes") v = "1"; else if (v == "No") v = "0";
                o.Add((k, v));   // 名前はファイルのまま（Pixyz も「SW-ﾌｧｲﾙ名(File Name)」の形）
            }
            return o;
        }

        // ---- メッシュ（面を減らした三角形＋稜線。Unity の座標）
        /// 許す距離の決め方（TessCompare.TolOf の書き方）。C1 で決めた値（報告を参照）
        public string TolSpec = DEFAULT_TOL;
        public const string DEFAULT_TOL = "abs:0.1";   // 0.1 mm で一定（C1 で prefab の細かさにいちばん近い。tess_C1.txt）
        readonly Dictionary<(SwShape, string), SwMesh> meshCache = new();

        /// 体 1 つのメッシュ（同じ形・同じ体は 1 度だけ作る）。prefab では、体の節（Kind=direct は部品の節）に付ける
        public SwMesh Mesh(SwNode part, SwBody b)
        {
            var s = ShapeOf[part];
            lock (meshCache) if (meshCache.TryGetValue((s, b.Name), out var m0)) return m0;
            var m = SwDecimate.Build(s, b.Faces, TolOf(TolSpec, s, b));
            lock (meshCache) meshCache[(s, b.Name)] = m;
            return m;
        }

        /// 全部の体のメッシュを先に作る（並列）。Kind=mesh（Mesh_1）も、今は同じ作り方（減らす）で作る
        public Dictionary<SwNode, List<(SwBody body, SwMesh mesh)>> BuildMeshes()
        {
            var todo = Bodies.Where(kv => ShapeOf.ContainsKey(kv.Key)).SelectMany(kv => kv.Value.Select(b => (n: kv.Key, b))).GroupBy(x => (ShapeOf[x.n], x.b.Name)).Select(g => g.First()).ToList();
            Parallel.ForEach(todo, x => Mesh(x.n, x.b));
            return Bodies.Where(kv => ShapeOf.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value.Select(b => (b, Mesh(kv.Key, b))).ToList());
        }

        public static double TolOf(string spec, SwShape s, SwBody b)
        {
            var p = spec.Split(':');
            double D(int i) => double.Parse(p[i], CultureInfo.InvariantCulture);
            switch (p[0])
            {
                case "none": return 0;
                case "rel": return D(1) * Diag(b.Min, b.Max);
                case "abs": return D(1) / 1000;
                case "pix": return Math.Min(D(2) / 1000, D(1) * Diag(b.Min, b.Max));
                case "pixp": return Math.Min(D(2) / 1000, D(1) * Diag(s.Min, s.Max));
                default: throw new ArgumentException("tol の決め方：" + spec);
            }
        }

        static double Diag(double[] mn, double[] mx) => mn == null ? 0 : Math.Sqrt(Enumerable.Range(0, 3).Sum(i => (mx[i] - mn[i]) * (mx[i] - mn[i])));

        // ---- Unity（Pixyz の prefab の決まり）へ
        public static double[] ToUnityPos(double[] p) => new[] { p[0], p[1], -p[2] };
        public static double[] ToUnityRot(double[] q) => new[] { -q[0], -q[1], q[2], q[3] };

        /// 体 1 つの三角形（Unity の座標。頂点は面ごとに別。帯 → 三角形、Z 反転で向きも直す）
        public static (float[] verts, int[] tris) Triangles(SwShape s, SwBody b)
        {
            var V = new List<float>(); var T = new List<int>();
            foreach (var fi in b.Faces)
            {
                var f = s.Faces[fi];
                int baseV = V.Count / 3;
                for (int k = 0; k < f.N; k++)
                {
                    int o = f.Off + 12 * k;
                    V.Add(BitConverter.ToSingle(s.Data, o)); V.Add(BitConverter.ToSingle(s.Data, o + 4)); V.Add(-BitConverter.ToSingle(s.Data, o + 8));
                }
                int at = baseV;
                foreach (var L in f.Strips)
                {
                    for (int j = 0; j + 2 < L; j++)
                    {
                        int a = at + j, c1 = at + j + 1, c2 = at + j + 2;
                        if (j % 2 == 1) (c1, c2) = (c2, c1);   // 帯：奇数番目は向きを入れ替える
                        T.Add(a); T.Add(c2); T.Add(c1);           // Z 反転で向きが変わるので入れ替える
                    }
                    at += L;
                }
            }
            return (V.ToArray(), T.ToArray());
        }
    }

    /// 外観の色と透け（qdx/sw/color.py の写し）
    sealed class SwColor
    {
        public Dictionary<string, (double[] rgb, double alpha)> ByPath = new(), ByFile = new();
        public Dictionary<string, Dictionary<string, double[]>> Face = new();
        static readonly Regex RE_COMP = new(@"^[^\n]+-\d+@[^\n]+$");
        static readonly Regex RE_MAT = new(@"\|\d+$");

        public static SwColor Read(byte[] b)
        {
            var o = new SwColor();
            if (b == null) return o;
            var S = SwTess.CStrings(b);
            var rgbP = new Dictionary<string, double[]>(); var rgbF = new Dictionary<string, double[]>();
            var trP = new Dictionary<string, double>(); var trF = new Dictionary<string, double>();
            string curPath = null, curFile = null; double[] last = null; int n = b.Length;
            for (int i = 0; i < S.Count; i++)
            {
                var (_, s, e) = S[i];
                if (s.StartsWith("mo"))
                {
                    if (last != null && curPath != null)
                    {
                        if (!o.Face.TryGetValue(curPath, out var d)) o.Face[curPath] = d = new();
                        d.TryAdd(s.Split((char)10)[0].Trim(), last);
                    }
                    last = null; continue;
                }
                if (RE_COMP.IsMatch(s)) { curPath = s; last = null; continue; }
                if (s.ToUpperInvariant().EndsWith(".SLDPRT")) { curFile = s.ToUpperInvariant(); continue; }
                if (RE_MAT.IsMatch(s) && e + 48 <= n)
                {
                    var d = Enumerable.Range(0, 6).Select(k => BitConverter.ToDouble(b, e + 8 * k)).ToArray();
                    if (d.Take(5).All(x => x >= 0 && x <= 1.0001))
                    {
                        if (curPath != null) trP.TryAdd(curPath, d[4]);
                        if (curFile != null) trF.TryAdd(curFile, d[4]);
                    }
                    continue;
                }
                if (e + 5 <= n && (b[e] == 2 || b[e] == 3) && b[e + 4] == 0)
                {
                    string nxt = i + 1 < S.Count ? S[i + 1].Text : "";
                    if (!nxt.ToLowerInvariant().EndsWith(".p2m")) continue;
                    var c = new[] { b[e + 1] / 255.0, b[e + 2] / 255.0, b[e + 3] / 255.0 };
                    last = c;
                    if (curPath != null) rgbP.TryAdd(curPath, c);
                    if (curFile != null) rgbF.TryAdd(curFile, c);
                }
            }
            foreach (var (k, v) in rgbP) o.ByPath[k] = (v, Alpha(trP.GetValueOrDefault(k)));
            foreach (var (k, v) in rgbF) o.ByFile[k] = (v, Alpha(trF.GetValueOrDefault(k)));
            return o;
        }

        /// 透明度（0＝不透明）→ 不透明度
        static double Alpha(double t) => t != 0 ? Math.Round(Math.Max(0, Math.Min(1, 1 - t)), 3) : 1.0;

        /// 部品ファイルの色（部品の外観・面ごとの外観と色・透け）
        public sealed class Part
        {
            /// 部品の色と透け（無ければ null）
            public (double[] rgb, double alpha)? Body;
            /// 面の番号（SwFace.Key）→ 色
            public Dictionary<string, double[]> Face = new();
            /// 形の作りの頭（「moSimpleSurfIdRep_c,29,」）→ 色（体の外観。その頭の面の全部）
            public Dictionary<string, double[]> Feature = new();
        }

        /// 面の番号の、形の作りの頭（2 つ目の「,」まで）
        public static string FeaturePrefix(string key)
        {
            int a = key.IndexOf(',');
            int b = a >= 0 ? key.IndexOf(',', a + 1) : -1;
            return b >= 0 ? key.Substring(0, b + 1) : key;
        }

        /// 色の記録（moVisualProperties_c）の色：CString の頭 p の前に「色(3)・0・4 バイト・色(3)・0」があり、
        /// その前がクラスの印（2 バイト目が 0x80 の参照）か、クラスの名前（初めて出る時）
        static double[] VisualProps(byte[] b, int p)
        {
            if (p < 14 || b[p - 1] != 0 || b[p - 9] != 0) return null;
            bool tag = (b[p - 13] & 0x80) != 0 && b[p - 13] != 0xff;
            bool named = p >= 32 && System.Text.Encoding.ASCII.GetString(b, p - 32, 20) == "moVisualProperties_c";
            if (!tag && !named) return null;
            return new[] { b[p - 12] / 255.0, b[p - 11] / 255.0, b[p - 10] / 255.0 };
        }

        /// 部品ファイルの Contents/DisplayLists を読む。面の記録は「mo…」の文字の組に挟まれていて、その中の外観（.p2m）か色の記録が面の色。
        /// 組の外（初めの所）の外観・色の記録・材質の透明度が部品の色と透け
        public static Part ReadPart(byte[] b)
        {
            var o = new Part();
            if (b == null) return o;
            var S = SwTess.CStrings(b);
            int n = b.Length;
            string open = null;   // 開いている面の記録の「mo…」（同じ文字で閉じる）
            bool inFace = false;
            double[] faceApp = null, faceVp = null, bodyApp = null, bodyVp = null;
            double? bodyTr = null;
            for (int i = 0; i < S.Count; i++)
            {
                var (st, s, e) = S[i];
                if (s.StartsWith("mo"))
                {
                    if (inFace && s == open)
                    {
                        string key = s.Split((char)10)[0].Trim();
                        // 外観（.p2m）は体の外観で、体の初めの面の記録に入っている → 同じ形の作り（「種類,番号,」）の面の全部。
                        // 色の記録だけ（ねじの「Thread」など）は、その面だけ
                        if (faceApp != null) o.Feature.TryAdd(FeaturePrefix(key), faceApp);
                        else if (faceVp != null) o.Face.TryAdd(key, faceVp);
                        inFace = false;
                        open = null;
                    }
                    else
                    {
                        inFace = true;
                        open = s;
                    }
                    faceApp = faceVp = null;
                    continue;
                }
                var vp = VisualProps(b, st);
                if (vp != null)
                {
                    if (inFace) faceVp ??= vp; else bodyVp ??= vp;
                }
                if (RE_MAT.IsMatch(s) && e + 48 <= n)
                {
                    var d = Enumerable.Range(0, 6).Select(k => BitConverter.ToDouble(b, e + 8 * k)).ToArray();
                    if (!inFace && bodyTr == null && d.Take(5).All(x => x >= 0 && x <= 1.0001)) bodyTr = d[4];
                    continue;
                }
                if (e + 5 <= n && (b[e] == 2 || b[e] == 3) && b[e + 4] == 0)
                {
                    string nxt = i + 1 < S.Count ? S[i + 1].Text : "";
                    if (!nxt.ToLowerInvariant().EndsWith(".p2m")) continue;
                    var c = new[] { b[e + 1] / 255.0, b[e + 2] / 255.0, b[e + 3] / 255.0 };
                    if (inFace) faceApp ??= c; else bodyApp ??= c;
                }
            }
            var rgb = bodyApp ?? bodyVp;
            if (rgb != null) o.Body = (rgb, Alpha(bodyTr ?? 0));
            return o;
        }
    }
}
