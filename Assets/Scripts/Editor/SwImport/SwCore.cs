// QDX の qdx/sw（container.py・tess.py・prefab.py）の写し（C#）。読むだけ。
// Kinetic-Machine-eXplorer の Editor 用に写した物（元：Pixyz なしの変換の試し swread）。C# 9・.NET Standard 2.1 で通るように直してある
using System.Collections.Generic;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using System;

namespace Kmx.SwImport
{
    static class SwContainer
    {
        static readonly byte[] HEAD = { 0x14, 0x00, 0x06, 0x00, 0x08, 0x00 };

        public static int IndexOf(byte[] b, byte[] pat, int from)
        {
            if (from >= b.Length) return -1;
            int i = b.AsSpan(from).IndexOf(pat);
            return i < 0 ? -1 : from + i;
        }

        public sealed class Stream1 { public string Name; public byte[] Data; public int Offset; public int CSize; public uint USize; public uint F1, A; }

        /// ファイル → 流れの並び（同じ名前は最初の、展開できるもの）
        public static List<Stream1> ReadAll(byte[] b, bool keepDup = false, Func<string, bool> want = null)
        {
            var list = new List<Stream1>();
            var seen = new HashSet<string>();
            int s = 0;
            while ((s = IndexOf(b, HEAD, s)) >= 0)
            {
                int at = s; s += HEAD.Length;
                if (at + 26 > b.Length) continue;
                uint f1 = BitConverter.ToUInt32(b, at + 6), a = BitConverter.ToUInt32(b, at + 10);
                uint csize = BitConverter.ToUInt32(b, at + 14), usize = BitConverter.ToUInt32(b, at + 18), nlen = BitConverter.ToUInt32(b, at + 22);
                if (nlen > 400 || csize > b.Length || at + 26 + nlen > b.Length) continue;
                var nb = new byte[nlen];
                for (int i = 0; i < nlen; i++) { int x = b[at + 26 + i]; nb[i] = (byte)(((x >> 4) | (x << 4)) & 0xff); }
                string name;
                try { name = new UTF8Encoding(false, true).GetString(nb); } catch { continue; }
                if (!keepDup && seen.Contains(name)) continue;
                if (want != null && !want(name)) continue;
                int d = at + 26 + (int)nlen;
                int len = (int)Math.Min(csize, (uint)(b.Length - d));
                try
                {
                    using var ms = new MemoryStream(b, d, len);
                    using var ds = new DeflateStream(ms, CompressionMode.Decompress);
                    using var o = new MemoryStream();
                    var swd = System.Diagnostics.Stopwatch.StartNew();
                    ds.CopyTo(o);
                    if (swd.ElapsedMilliseconds > 500) SwLog.Warn($"  遅い流れ：{name} @{at} csize={csize} usize={usize} → {o.Length} バイト・{swd.ElapsedMilliseconds} ms");
                    list.Add(new Stream1 { Name = name, Data = o.ToArray(), Offset = at, CSize = (int)csize, USize = usize, F1 = f1, A = a });
                    seen.Add(name);
                }
                // 頭の印の当たりで探すので、流れでない所も拾う。展開できない物は捨てる
                // （.NET は InvalidDataException、Unity の Mono は IOException「Corrupted data」を投げる）
                catch (InvalidDataException) { }
                catch (IOException) { }
            }
            return list;
        }

        public static Dictionary<string, byte[]> ReadStreams(string path, Func<string, bool> want = null)
        {
            var d = new Dictionary<string, byte[]>();
            foreach (var s in ReadAll(File.ReadAllBytes(path), false, want)) if (!d.ContainsKey(s.Name)) d[s.Name] = s.Data;
            return d;
        }
    }

    static class SwTess
    {
        public readonly struct CStr
        {
            public readonly int Start; public readonly string Text; public readonly int End;
            public CStr(int start, string text, int end) { Start = start; Text = text; End = end; }
            public void Deconstruct(out int start, out string text, out int end) { start = Start; text = Text; end = End; }
        }
        static readonly Regex RE_SID = new Regex(@"^\d{3}-\d{3}-\d{3}$");

        /// CString（ff fe ff ＋長さ＋UTF-16）の並び。re.finditer と同じく、見つけた所の 4 バイト先から次を探す
        public static List<CStr> CStrings(byte[] b)
        {
            var o = new List<CStr>();
            int i = 0, n = b.Length;
            while (i + 3 < n)
            {
                if (b[i] == 0xff && b[i + 1] == 0xfe && b[i + 2] == 0xff)
                {
                    int len = b[i + 3], e = i + 4;
                    if (len == 0xff) { if (e + 2 > n) break; len = BitConverter.ToUInt16(b, e); e += 2; }
                    int cnt = Math.Min(2 * len, Math.Max(0, n - e)) & ~1;
                    o.Add(new CStr(i, Encoding.Unicode.GetString(b, e, cnt), e + 2 * len));
                    i += 4;
                    continue;
                }
                i++;
            }
            return o;
        }

        public sealed class Entry { public string Path; public byte[] Ref, Own; public string Stream; public string OwnKey => SwBytes.Hex(Own); }

        public static List<Entry> Directory(byte[] b)
        {
            var items = CStrings(b);
            var o = new List<Entry>();
            for (int k = 0; k < items.Count; k++)
            {
                var (_, s, en) = items[k];
                if (!s.Contains('@') || k + 1 >= items.Count) continue;
                var (st2, s2, _) = items[k + 1];
                if (s2.Length > 0 && !RE_SID.IsMatch(s2)) continue;
                if (st2 - en < 28) continue;
                o.Add(new Entry { Path = s, Ref = SwBytes.Sub(b, en + 12, 8), Own = SwBytes.Sub(b, en + 20, 8), Stream = s2 });
            }
            return o;
        }

        public sealed class Bodies
        {
            public List<Entry> Entries;
            public Dictionary<string, Entry> ByPath = new();
            public Dictionary<string, (string sid, int p)> Pos = new();
            Dictionary<string, List<int>> starts = new();
            Dictionary<string, byte[]> streams;

            public Bodies(Dictionary<string, byte[]> st)
            {
                streams = st;
                Entries = st.TryGetValue("FaceTessellations/Directory", out var d) ? Directory(d) : new List<Entry>();
                foreach (var e in Entries) ByPath[e.Path] = e;
                foreach (var e in Entries)
                {
                    if (e.Stream.Length == 0) continue;
                    if (!st.TryGetValue("FaceTessellations/" + e.Stream, out var s)) continue;
                    int p = SwContainer.IndexOf(s, e.Own, 0);
                    if (p < 4) continue;
                    Pos[e.OwnKey] = (e.Stream, p - 4);
                    if (!starts.TryGetValue(e.Stream, out var l)) starts[e.Stream] = l = new List<int>();
                    l.Add(p - 4);
                }
                foreach (var k in starts.Keys.ToList()) starts[k].Sort();
            }

            static readonly string ZERO8 = new string('0', 16);

            public string StampOf(string path)
            {
                if (!ByPath.TryGetValue(path, out var e)) return null;
                string st = e.Stream.Length > 0 ? e.OwnKey : (SwBytes.Hex(e.Ref) != ZERO8 ? SwBytes.Hex(e.Ref) : null);
                return st != null && Pos.ContainsKey(st) ? st : null;
            }

            public byte[] Data(string stamp)
            {
                var (sid, p) = Pos[stamp];
                var L = starts[sid];
                int i = L.IndexOf(p);
                var s = streams["FaceTessellations/" + sid];
                int end = i + 1 < L.Count ? L[i + 1] : s.Length;
                return SwBytes.Sub(s, p, end - p);
            }
        }

        /// 部品の形のバイト列 → [(頂点の始まり, 頂点の数, 帯の長さ)]（tess.faces_raw の写し。面の鍵は読まない）
        public static List<(int off, int n, int[] strips)> FacesRaw(byte[] b)
        {
            var arrs = new List<(int i, int n, (int end, int[] v)? last)>();
            (int end, int[] v)? last = null;
            int nb = b.Length, end = 0;
            int j = 0;
            while (j + 12 <= nb)
            {
                byte c0 = b[j];
                bool m = (c0 == 1 || c0 == 4 || c0 == 8 || c0 == 12) && b[j + 1] == 0 && b[j + 2] == 0 && b[j + 3] == 0
                    && (b[j + 4] == 8 || b[j + 4] == 100) && b[j + 5] == 0 && b[j + 6] == 0 && b[j + 7] == 0
                    && b[j + 8] == 2 && b[j + 9] == 0 && b[j + 10] == 0 && b[j + 11] == 0;
                if (!m) { j++; continue; }
                int i = j; j += 12;
                if (i < end || i + 16 > nb) continue;
                uint es = BitConverter.ToUInt32(b, i), t = BitConverter.ToUInt32(b, i + 4), n = BitConverter.ToUInt32(b, i + 12);
                if (!(n > 0 && n < 10_000_000 && (long)i + 16 + (long)es * n <= nb)) continue;
                if (t == 100 && es == 12) { arrs.Add((i, (int)n, last)); last = null; }
                else if (t == 8 && es == 4)
                {
                    var v = new int[n];
                    for (int q = 0; q < n; q++) v[q] = BitConverter.ToInt32(b, i + 16 + 4 * q);
                    last = (i + 16 + 4 * (int)n, v);
                }
                else if (t == 8 && es == 1) last = null;
                end = i + 16 + (int)(es * n);
            }
            var o = new List<(int, int, int[])>();
            int k = 0;
            while (k + 1 < arrs.Count)
            {
                var (a0, an, al) = arrs[k];
                var (c0, cn, _) = arrs[k + 1];
                if (an == cn && c0 == a0 + 16 + 12 * an)
                {
                    int[] st = al.HasValue && al.Value.end == a0 && al.Value.v.Sum() == an && al.Value.v.All(x => x >= 3) ? al.Value.v : new[] { an };
                    o.Add((a0 + 16, an, st));
                    k += 2;
                }
                else k++;
            }
            return o;
        }
    }

    /// 部品の木（prefab.py の write の写し。形は箱と数だけ）
    sealed class SwNode
    {
        public int Id; public string Name; public SwNode Parent; public List<SwNode> Kids = new();
        public double[] Pos = { 0, 0, 0 }; public double[] Rot = { 0, 0, 0, 1 };   // Unity（X 反転済み）
        public double[] RawPos; public double[] RawRot;                              // SolidWorks のまま
        public string SwPath;       // 「部品-番号@親/…」
        public string Stamp; public bool IsPart; public bool IsAsm;
        public string FilePath; public string CompName;
        public double[] BoxMin, BoxMax;   // 部品の座標（SolidWorks のまま・m）
        public int Verts, Faces, Tris;
        public bool InDirectory; public string Fallback;
        public string FullPath => Parent == null ? Name : Parent.FullPath + "/" + Name;
        public SwFile Ctx;          // 形を引いた組立のファイル
        public string SrcFile;      // 木（位置）を読んだ組立のファイル
        public string RefConfig;    // 参照している構成
        public int RefConfigId = -1;   // 参照している構成の番号（部品ファイルの Config-N）
        public string OuterGeo;     // 外の組立のファイルから形を引いた時、そのファイル名
    }


    /// バイト列の小さな道具（.NET Standard 2.1 に無い物の代わり）
    static class SwBytes
    {
        public static byte[] Sub(byte[] b, int start, int len)
        {
            var o = new byte[len];
            Buffer.BlockCopy(b, start, o, 0, len);
            return o;
        }

        public static string Hex(byte[] b)
        {
            var c = new char[b.Length * 2];
            const string H = "0123456789ABCDEF";
            for (int i = 0; i < b.Length; i++) { c[2 * i] = H[b[i] >> 4]; c[2 * i + 1] = H[b[i] & 15]; }
            return new string(c);
        }
    }

    /// 知らせ（Editor では Console に出す。呼ぶ側が差し替える）
    static class SwLog
    {
        public static Action<string> Sink;
        public static void Warn(string s) { Sink?.Invoke(s); }
    }
}
