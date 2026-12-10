using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;

namespace KMX.Interference
{
    /// <summary>
    /// 中身から番号を作る（64 bit。前の計算の結果を探す鍵に使う）
    /// </summary>
    internal struct Hasher
    {
        private ulong h;

        public static Hasher New() => new() { h = 0xcbf29ce484222325UL };

        public ulong Value => h ^ (h >> 31);

        [StructLayout(LayoutKind.Explicit)]
        private struct Bits
        {
            [FieldOffset(0)] public float F;
            [FieldOffset(0)] public uint U;
        }

        public void Add(ulong v)
        {
            h = (h ^ v) * 0x100000001B3UL;
            h ^= h >> 29;
            h *= 0x9E3779B97F4A7C15UL;
        }

        public void Add(long v) => Add((ulong)v);
        public void Add(int v) => Add((ulong)(uint)v);
        public void Add(bool v) => Add(v ? 1UL : 2UL);
        public void Add(float v) => Add((ulong)new Bits { F = v }.U);

        /// <summary>q の刻みに丸めて入れる（細かい誤差で別の物にならないように）</summary>
        public void Add(float v, float q) => Add((long)Math.Round((double)v / q));

        public void Add(Vector3 v)
        {
            Add(v.x);
            Add(v.y);
            Add(v.z);
        }

        public void Add(Vector3 v, float q)
        {
            Add(v.x, q);
            Add(v.y, q);
            Add(v.z, q);
        }

        public void Add(Matrix4x4 m, float q)
        {
            for (var i = 0; i < 16; i++)
            {
                Add(m[i], q);
            }
        }

        public void Add(Vector3[] a)
        {
            if (a == null)
            {
                Add(-1);
                return;
            }
            Add(a.Length);
            foreach (var v in a)
            {
                Add(v);
            }
        }

        public void Add(int[] a)
        {
            if (a == null)
            {
                Add(-1);
                return;
            }
            Add(a.Length);
            foreach (var v in a)
            {
                Add(v);
            }
        }

        public void Add(string s)
        {
            if (s == null)
            {
                Add(-1);
                return;
            }
            Add(s.Length);
            foreach (var c in s)
            {
                Add((int)c);
            }
        }
    }

    /// <summary>
    /// 前の計算の結果を残して、変わった所だけ計算し直す。
    ///
    /// - 部品の形：メッシュの中身・リンクの座標への行列・分け方の設定が同じなら作り直さない（PartShapeBuilder.ShapeCache）。
    /// - リンクの「動き」の番号（Link.Sig）：リンクを動かす軸（自分と上のリンクを動かす物）の 1 周の位置・サイクルと、時刻 0 の行列から作る。
    ///   タイムチャートを変えた軸の下のリンクだけ番号が変わる。
    /// - 動く範囲（箱）：リンクの動きと部品の形が同じなら、前の箱を使う（prepCache）。
    /// - 1 周：部品の組ごとに、2 つのリンクの動き・部品の形・1 周の長さが同じなら、前の結果を使う（pairCache）。
    ///   余裕代は鍵に入れない。計算する時に余裕代の 2 倍（5 mm 以上足す）までのすき間を 1 ms ごとに残しておき、
    ///   余裕代を変えた時は、残したすき間から区間を出し直すだけにする（残した幅より大きくした時だけ、その組を計算し直す）。
    /// - 動作範囲：リンクの組ごとに、格子の最小のすき間を残し、余裕代を変えた時は区間を出し直すだけにする（rangeCache）。
    /// - F5 をまたいでも残し、計算が終わるたびにファイル（persistentDataPath/InterferenceCache.bin）に書く。次に起動した時に読む。
    ///   最近 KeepGenerations 回の計算で使わなかった物は捨てる。
    /// </summary>
    public partial class InterferenceMonitor
    {
        /// <summary>この回数の計算で使わなかった結果は捨てる</summary>
        private const int KeepGenerations = 6;
        /// <summary>1 周で残すすき間の数（同じ値が続く所は 1 つ）の上限。超えた組は残さない（次も計算し直す）</summary>
        private const long MaxRecordedRuns = 40_000_000;
        /// <summary>2：動作範囲の結果に、載っている先の軸の姿勢を足した（12/7）</summary>
        private const int CacheFileVersion = 2;

        /// <summary>計算の番号（使った結果の印）</summary>
        private int generation;
        private bool cacheLoaded;
        private Task cacheIo;
        private string cachePath;

        /// <summary>リンクを動かす物（自分と上のリンクを動かす軸）</summary>
        private readonly Dictionary<Link, List<Driver>> linkDeps = new();

        #region 残す物
        private sealed class LinkPrep
        {
            /// <summary>1 周で動く範囲（広げる前）と、1 回の間隔で動く一番大きい距離</summary>
            public Bounds Box;
            public float Step;
            public int Gen;
        }

        /// <summary>すき間を残した区間（その間の 1 ms ごとのすき間。同じ値が続く所は 1 つにまとめる）</summary>
        private sealed class Seg
        {
            public int Start;
            /// <summary>区間の前・後の 1 ms のすき間（区間が 1 周の始め・終わりにかかる時は NaN）</summary>
            public float Prev, Next;
            public float[] V;
            public int[] N;
        }

        /// <summary>部品の組の 1 周の結果</summary>
        private sealed class PairResult
        {
            /// <summary>Intervals を出した余裕代・すき間を残した幅</summary>
            public float Margin, Rec;
            public float MinC, TMin;
            public Vector3 Dir;
            public bool AllNeg;
            public Interval[] Intervals;
            /// <summary>Rec より小さいすき間（多すぎて残さなかった時は null）</summary>
            public Seg[] Segs;
            public int Gen;
        }

        /// <summary>動作範囲の 1 つの軸</summary>
        private sealed class AxisInfo
        {
            public string Name, Unit;
            public float Min, Max;
            public bool Rotary;
            public float[] Values;

            public float Display(float v) => Rotary ? v : v * 1000f;
        }

        /// <summary>動作範囲のリンクの組の結果（格子ごとの最小のすき間）</summary>
        private sealed class RangeResult
        {
            public float Rec;
            /// <summary>調べた部品の組（これを含む組の集まりなら使い回せる）</summary>
            public HashSet<ulong> PairKeys;
            /// <summary>調べなかった（どちらも軸が無い）・載っている先の軸で動くので調べなかった</summary>
            public bool Skip, Nested;
            /// <summary>A 側（動く側）のリンクの番号</summary>
            public ulong SigA;
            public AxisInfo A, B;
            public bool SameAxis;
            public float[,] Grid;
            /// <summary>格子ごとの、すき間が一番小さかった時の載っている先の姿勢（ka × KbN ＋ kb。無ければ -1）</summary>
            public int[,] GridK;
            public int KbN = 1;
            /// <summary>載っている先の軸（A 側・B 側）と、その値の組み合わせ（姿勢ごと）</summary>
            public AxisInfo[] AncA = Array.Empty<AxisInfo>(), AncB = Array.Empty<AxisInfo>();
            public float[][] ConfA = Array.Empty<float[]>(), ConfB = Array.Empty<float[]>();
            public float MinC = float.PositiveInfinity;
            public ulong WorstKey;
            public int Gen;
        }

        private readonly Dictionary<ulong, LinkPrep> prepCache = new();
        private readonly Dictionary<ulong, PairResult> pairCache = new();
        private readonly Dictionary<ulong, RangeResult> rangeCache = new();
        #endregion

        /// <summary>残してある結果の数（画面に出す）</summary>
        public string CacheSummary
        {
            get
            {
                int shapes;
                lock (PartShapeBuilder.ShapeCache)
                {
                    shapes = PartShapeBuilder.ShapeCache.Count;
                }
                return $"形 {shapes}・組 {pairCache.Count}";
            }
        }

        /// <summary>残してある結果を全部捨てる（次の Calculate は初めから計算する）</summary>
        public void ClearCache()
        {
            if (IsRunning)
            {
                return;
            }
            cacheIo?.Wait();
            lock (PartShapeBuilder.ShapeCache)
            {
                PartShapeBuilder.ShapeCache.Clear();
            }
            prepCache.Clear();
            pairCache.Clear();
            rangeCache.Clear();
            cacheLoaded = true;
            try
            {
                if (!string.IsNullOrEmpty(cachePath) && File.Exists(cachePath))
                {
                    File.Delete(cachePath);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"{Tag} 前の結果のファイルを消せません：{ex.Message}");
            }
            Debug.Log($"{Tag} 前の計算の結果を捨てました");
        }

        /// <summary>1 周ですき間を残す幅（余裕代の 2 倍、少なくとも 5 mm 足した値）</summary>
        private static float RecordMargin(float margin) => Mathf.Max(2f * margin, margin + 0.005f);

        #region 動きの番号
        /// <summary>
        /// リンクを動かす物と、リンクの動きの番号を決める（時刻 0 の姿勢を当てて行列を取る）
        /// </summary>
        private void ComputeLinkSigs()
        {
            linkDeps.Clear();
            foreach (var d in drivers)
            {
                d.ComputeHash();
            }
            try
            {
                ApplyAll(0);
                foreach (var l in links)
                {
                    var deps = drivers.Where(d => d.Moves.Any(m => (m != null) && ((l.Body == m) || l.Body.IsChildOf(m)))).ToList();
                    var h = Hasher.New();
                    h.Add(l.Unit);
                    h.Add(l.Name);

                    h.Add(l.Body.localToWorldMatrix, 1e-5f);   // 10 µm（姿勢を当てて戻す誤差で番号が変わらないように）
                    h.Add(l.Body.lossyScale, 1e-5f);
                    foreach (var dh in deps.Select(d => d.Hash).OrderBy(x => x))
                    {
                        h.Add(dh);
                    }
                    l.Sig = h.Value;
                    linkDeps[l] = deps;
                }
                // 時刻 0 の姿勢のまま記録する
                LogSigChanges();
            }
            finally
            {
                RestoreAll();
            }
        }

        /// <summary>
        /// 動きの番号の中身をファイル（persistentDataPath/InterferenceSigs.txt）に書き、前の回と違う所をログに出す
        /// （前の結果が使い回せない時に、どの軸・リンクの何が変わったかを見るため）
        /// </summary>
        private void LogSigChanges()
        {
            try
            {
                string Label(Driver d) => (d as ValueAxis)?.Name ?? d.GetType().Name;
                ulong PosHash(Vector3[] a)
                {
                    var h = Hasher.New();
                    h.Add(a);
                    return h.Value;
                }
                var now = new Dictionary<string, string>();
                foreach (var d in drivers)
                {
                    var detail = $"hash={d.Hash:X16}";
                    if (d is ValueAxis va)
                    {
                        detail += $" min={va.Min:R} max={va.Max:R}";
                    }
                    if (d is AxisDriver ad)
                    {
                        detail += $" pos={PosHash(ad.Pos):X16}";
                    }
                    if (d is ExMechDriver ed)
                    {
                        detail += $" pos={PosHash(ed.Pos):X16}";
                    }
                    now[$"D {Label(d)}"] = detail;
                }
                foreach (var l in links)
                {
                    var m = l.Body.localToWorldMatrix;
                    var h = Hasher.New();
                    h.Add(m, 1e-5f);
                    now[$"L {l.Unit}/{l.Name}"] = $"sig={l.Sig:X16} mat={h.Value:X16} t=({m.m03:R},{m.m13:R},{m.m23:R})";
                }
                var file = Path.Combine(Application.persistentDataPath, "InterferenceSigs.txt");
                if (File.Exists(file))
                {
                    var before = new Dictionary<string, string>();
                    foreach (var line in File.ReadAllLines(file))
                    {
                        var tab = line.IndexOf('\t');
                        if (tab > 0)
                        {
                            before[line.Substring(0, tab)] = line.Substring(tab + 1);
                        }
                    }
                    var diffs = now.Where(kv => before.TryGetValue(kv.Key, out var b) && (b != kv.Value))
                        .Select(kv => $"{kv.Key}：前 {before[kv.Key]} → 今 {kv.Value}").ToList();
                    var added = now.Keys.Count(k => !before.ContainsKey(k));
                    var dChanged = diffs.Count(s => s.StartsWith("D "));
                    if ((diffs.Count > 0) || (added > 0))
                    {
                        Debug.Log($"{Tag} 動きの番号が前の回と違う所：軸 {dChanged} 個・リンク {diffs.Count - dChanged} 個・新しい物 {added} 個\n" +
                            string.Join("\n", diffs.OrderBy(s => s.StartsWith("L ")).Take(30)));
                    }
                    else
                    {
                        Debug.Log($"{Tag} 動きの番号は前の回と同じです");
                    }
                }
                File.WriteAllLines(file, now.Select(kv => $"{kv.Key}\t{kv.Value}"));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{Tag} 動きの番号の記録に失敗：{e.Message}");
            }
        }

        /// <summary>このリンクたちを動かすのに当てる物（拡張機構は載っている軸の後、ロボットは最後）</summary>
        private List<Driver> DriversFor(IEnumerable<Link> ls)
        {
            var set = new HashSet<Driver>();
            foreach (var l in ls)
            {
                if (linkDeps.TryGetValue(l, out var deps))
                {
                    set.UnionWith(deps);
                }
            }
            return drivers.Where(set.Contains).OrderBy(ApplyOrder).ToList();
        }

        /// <summary>一部の物だけ時刻 t の姿勢にする（ds はロボットが最後）</summary>
        private void ApplySome(long t, List<Driver> ds)
        {
            foreach (var d in ds)
            {
                d.Apply(t);
            }
            stamp++;
        }

        private ulong PrepKey(Link l, Part p, int stride)
        {
            var h = Hasher.New();
            h.Add(l.Sig);
            h.Add(p.Shape.Hash);
            h.Add(CycleMs);
            h.Add(stride);
            return h.Value;
        }

        /// <summary>部品の組の鍵（A・B を入れ替えても同じ）</summary>
        private ulong PairKey(Part a, Part b)
        {
            var ka = (a.Link.Sig, a.Shape.Hash);
            var kb = (b.Link.Sig, b.Shape.Hash);
            if ((ka.Item1 > kb.Item1) || ((ka.Item1 == kb.Item1) && (ka.Item2 > kb.Item2)))
            {
                (ka, kb) = (kb, ka);
            }
            var h = Hasher.New();
            h.Add(ka.Item1);
            h.Add(ka.Item2);
            h.Add(kb.Item1);
            h.Add(kb.Item2);
            h.Add(CycleMs);
            h.Add(FullCycleMs);
            return h.Value;
        }

        private ulong RangeKey(Link a, Link b)
        {
            var (x, y) = (a.Sig <= b.Sig) ? (a.Sig, b.Sig) : (b.Sig, a.Sig);
            var h = Hasher.New();
            h.Add(x);
            h.Add(y);
            h.Add(CycleMs);
            return h.Value;
        }

        /// <summary>前の結果を今の余裕代で使えるか</summary>
        private bool Usable(PairResult r) =>
            (Mathf.Abs(r.Margin - Margin) < 1e-7f) || ((r.Segs != null) && (Margin <= r.Rec + 1e-7f));
        #endregion

        #region 区間を出す
        /// <summary>
        /// 1 周の終わりで続いている区間を閉じる（1 周の長さがサイクルの最小公倍数そのものの時は、始めの区間とつなぐ）
        /// </summary>
        private static List<Interval> CloseIntervals(List<Interval> raw, bool[] inside, float[] start, float[] mn, float[] tmn, long cycleMs, long fullMs)
        {
            for (var s = 0; s < 2; s++)
            {
                if (!inside[s])
                {
                    continue;
                }
                var kind = (s == 0) ? Severity.Interference : Severity.Warning;
                var open = new Interval { Kind = kind, Start = start[s], End = cycleMs, MinClearance = mn[s], TimeOfMin = tmn[s] };
                var head = raw.FindIndex(d => (d.Kind == kind) && (d.Start <= 0f));
                if ((head >= 0) && (cycleMs == fullMs))
                {
                    var h = raw[head];
                    open.End = h.End + cycleMs;
                    if (h.MinClearance < open.MinClearance)
                    {
                        open.MinClearance = h.MinClearance;
                        open.TimeOfMin = h.TimeOfMin;
                    }
                    raw.RemoveAt(head);
                }
                raw.Add(open);
            }
            return raw;
        }

        /// <summary>残したすき間から、余裕代 margin の干渉・警告の区間を出す（margin は残した幅以下）</summary>
        private List<Interval> DeriveIntervals(PairResult r, float margin)
        {
            var raw = new List<Interval>();
            var inside = new bool[2];
            var start = new float[2];
            var mn = new float[2];
            var tmn = new float[2];
            var prev = float.NaN;
            void Step(long t, float c)
            {
                var tf = (float)t;
                for (var s = 0; s < 2; s++)
                {
                    var th = (s == 0) ? 0f : margin;
                    var below = c < th;
                    if (below && !inside[s])
                    {
                        inside[s] = true;
                        start[s] = (t == 0) ? 0f : InterferenceMath.Cross(tf - 1f, tf, prev, c, th);
                        mn[s] = float.PositiveInfinity;
                    }
                    if (below)
                    {
                        if (c < mn[s])
                        {
                            mn[s] = c;
                            tmn[s] = tf;
                        }
                    }
                    else if (inside[s])
                    {
                        inside[s] = false;
                        raw.Add(new Interval
                        {
                            Kind = (s == 0) ? Severity.Interference : Severity.Warning,
                            Start = start[s],
                            End = InterferenceMath.Cross(tf - 1f, tf, prev, c, th),
                            MinClearance = mn[s],
                            TimeOfMin = tmn[s],
                        });
                    }
                }
                prev = c;
            }
            foreach (var seg in r.Segs)
            {
                prev = seg.Prev;
                long t = seg.Start;
                for (var i = 0; i < seg.V.Length; i++)
                {
                    for (var k = 0; k < seg.N[i]; k++)
                    {
                        Step(t, seg.V[i]);
                        t++;
                    }
                }
                if (!float.IsNaN(seg.Next))
                {
                    Step(t, seg.Next);
                }
            }
            return CloseIntervals(raw, inside, start, mn, tmn, CycleMs, FullCycleMs);
        }

        /// <summary>今の余裕代の区間</summary>
        private List<Interval> IntervalsFor(PairResult r) =>
            (Mathf.Abs(r.Margin - Margin) < 1e-7f) ? r.Intervals.ToList() : DeriveIntervals(r, Margin);
        #endregion

        #region 捨てる・ファイル
        /// <summary>しばらく使わなかった結果を捨てる</summary>
        private void PruneCache()
        {
            var old = generation - KeepGenerations;
            foreach (var k in prepCache.Where(d => d.Value.Gen < old).Select(d => d.Key).ToList())
            {
                prepCache.Remove(k);
            }
            foreach (var k in pairCache.Where(d => d.Value.Gen < old).Select(d => d.Key).ToList())
            {
                pairCache.Remove(k);
            }
            foreach (var k in rangeCache.Where(d => d.Value.Gen < old).Select(d => d.Key).ToList())
            {
                rangeCache.Remove(k);
            }
            lock (PartShapeBuilder.ShapeCache)
            {
                foreach (var k in PartShapeBuilder.ShapeCache.Where(d => d.Value.Gen < old).Select(d => d.Key).ToList())
                {
                    PartShapeBuilder.ShapeCache.Remove(k);
                }
            }
        }

        /// <summary>残した結果をファイルに書く（別スレッド。書いている間に次の計算を始めないよう cacheIo で待つ）</summary>
        private void SaveCacheAsync()
        {
            PruneCache();
            List<KeyValuePair<ulong, PartShapeBuilder.CachedShapes>> shapes;
            lock (PartShapeBuilder.ShapeCache)
            {
                shapes = PartShapeBuilder.ShapeCache.ToList();
            }
            var preps = prepCache.ToList();
            var prs = pairCache.ToList();
            var rgs = rangeCache.ToList();
            var path = cachePath;
            cacheIo = Task.Run(() =>
            {
                try
                {
                    var tmp = path + ".tmp";
                    using (var w = new BinaryWriter(File.Create(tmp)))
                    {
                        w.Write("KMXIC");
                        w.Write(CacheFileVersion);
                        w.Write(shapes.Count);
                        foreach (var (k, v) in shapes)
                        {
                            w.Write(k);
                            w.Write(v.Shapes.Length);
                            foreach (var s in v.Shapes)
                            {
                                WriteV3s(w, s.Verts);
                                WriteInts(w, s.Tris);
                                WriteV3(w, s.Center);
                                w.Write(s.Radius);
                                WriteV3s(w, s.Corners);
                                w.Write(s.Hash);
                            }
                        }
                        w.Write(preps.Count);
                        foreach (var (k, v) in preps)
                        {
                            w.Write(k);
                            WriteV3(w, v.Box.center);
                            WriteV3(w, v.Box.size);
                            w.Write(v.Step);
                        }
                        w.Write(prs.Count);
                        foreach (var (k, v) in prs)
                        {
                            w.Write(k);
                            w.Write(v.Margin);
                            w.Write(v.Rec);
                            w.Write(v.MinC);
                            w.Write(v.TMin);
                            WriteV3(w, v.Dir);
                            w.Write(v.AllNeg);
                            w.Write(v.Intervals.Length);
                            foreach (var iv in v.Intervals)
                            {
                                w.Write((byte)iv.Kind);
                                w.Write(iv.Start);
                                w.Write(iv.End);
                                w.Write(iv.MinClearance);
                                w.Write(iv.TimeOfMin);
                            }
                            w.Write(v.Segs?.Length ?? -1);
                            foreach (var s in v.Segs ?? Array.Empty<Seg>())
                            {
                                w.Write(s.Start);
                                w.Write(s.Prev);
                                w.Write(s.Next);
                                w.Write(s.V.Length);
                                for (var i = 0; i < s.V.Length; i++)
                                {
                                    w.Write(s.V[i]);
                                    w.Write(s.N[i]);
                                }
                            }
                        }
                        w.Write(rgs.Count);
                        foreach (var (k, v) in rgs)
                        {
                            w.Write(k);
                            w.Write(v.Rec);
                            w.Write(v.PairKeys.Count);
                            foreach (var pk in v.PairKeys)
                            {
                                w.Write(pk);
                            }
                            w.Write(v.Skip);
                            w.Write(v.Nested);
                            if (v.Skip || v.Nested)
                            {
                                continue;
                            }
                            w.Write(v.SigA);
                            w.Write(v.SameAxis);
                            WriteAxis(w, v.A);
                            w.Write(v.B != null);
                            if (v.B != null)
                            {
                                WriteAxis(w, v.B);
                            }
                            int na = v.Grid.GetLength(0), nb = v.Grid.GetLength(1);
                            w.Write(na);
                            w.Write(nb);
                            for (var i = 0; i < na; i++)
                            {
                                for (var j = 0; j < nb; j++)
                                {
                                    w.Write(v.Grid[i, j]);
                                }
                            }
                            w.Write(v.MinC);
                            w.Write(v.WorstKey);
                            // 載っている先の軸と姿勢・格子ごとの姿勢
                            w.Write(v.KbN);
                            WriteAnc(w, v.AncA, v.ConfA);
                            WriteAnc(w, v.AncB, v.ConfB);
                            var hasK = v.GridK != null;
                            w.Write(hasK);
                            if (hasK)
                            {
                                for (var i = 0; i < na; i++)
                                {
                                    for (var j = 0; j < nb; j++)
                                    {
                                        w.Write(v.GridK[i, j]);
                                    }
                                }
                            }
                        }
                    }
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                    File.Move(tmp, path);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"{Tag} 前の結果をファイルに書けません：{ex.Message}");
                }
            });
        }

        private static void WriteAnc(BinaryWriter w, AxisInfo[] anc, float[][] conf)
        {
            w.Write(anc.Length);
            foreach (var a in anc)
            {
                w.Write(a.Name ?? "");
                w.Write(a.Unit ?? "");
                w.Write(a.Rotary);
            }
            w.Write(conf.Length);
            foreach (var c in conf)
            {
                w.Write(c.Length);
                foreach (var x in c)
                {
                    w.Write(x);
                }
            }
        }

        private static (AxisInfo[], float[][]) ReadAnc(BinaryReader r)
        {
            var anc = new AxisInfo[r.ReadInt32()];
            for (var i = 0; i < anc.Length; i++)
            {
                anc[i] = new AxisInfo { Name = r.ReadString(), Unit = r.ReadString(), Rotary = r.ReadBoolean() };
            }
            var conf = new float[r.ReadInt32()][];
            for (var i = 0; i < conf.Length; i++)
            {
                conf[i] = new float[r.ReadInt32()];
                for (var j = 0; j < conf[i].Length; j++)
                {
                    conf[i][j] = r.ReadSingle();
                }
            }
            return (anc, conf);
        }

        /// <summary>ファイルから前の結果を読む（別スレッド。読めない時は何も残っていないのと同じ）</summary>
        private void LoadCache()
        {
            var path = cachePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }
            var shapes = new Dictionary<ulong, PartShapeBuilder.CachedShapes>();
            var preps = new Dictionary<ulong, LinkPrep>();
            var prs = new Dictionary<ulong, PairResult>();
            var rgs = new Dictionary<ulong, RangeResult>();
            try
            {
                using var r = new BinaryReader(File.OpenRead(path));
                if ((r.ReadString() != "KMXIC") || (r.ReadInt32() != CacheFileVersion))
                {
                    return;
                }
                var n = r.ReadInt32();
                for (var i = 0; i < n; i++)
                {
                    var k = r.ReadUInt64();
                    var c = r.ReadInt32();
                    var arr = new PartShape[c];
                    for (var j = 0; j < c; j++)
                    {
                        arr[j] = new PartShape
                        {
                            Verts = ReadV3s(r),
                            Tris = ReadInts(r),
                            Center = ReadV3(r),
                            Radius = r.ReadSingle(),
                            Corners = ReadV3s(r),
                            Hash = r.ReadUInt64(),
                        };
                    }
                    shapes[k] = new PartShapeBuilder.CachedShapes { Shapes = arr };
                }
                n = r.ReadInt32();
                for (var i = 0; i < n; i++)
                {
                    var k = r.ReadUInt64();
                    preps[k] = new LinkPrep { Box = new Bounds(ReadV3(r), ReadV3(r)), Step = r.ReadSingle() };
                }
                n = r.ReadInt32();
                for (var i = 0; i < n; i++)
                {
                    var k = r.ReadUInt64();
                    var v = new PairResult
                    {
                        Margin = r.ReadSingle(),
                        Rec = r.ReadSingle(),
                        MinC = r.ReadSingle(),
                        TMin = r.ReadSingle(),
                        Dir = ReadV3(r),
                        AllNeg = r.ReadBoolean(),
                    };
                    v.Intervals = new Interval[r.ReadInt32()];
                    for (var j = 0; j < v.Intervals.Length; j++)
                    {
                        v.Intervals[j] = new Interval
                        {
                            Kind = (Severity)r.ReadByte(),
                            Start = r.ReadSingle(),
                            End = r.ReadSingle(),
                            MinClearance = r.ReadSingle(),
                            TimeOfMin = r.ReadSingle(),
                        };
                    }
                    var sc = r.ReadInt32();
                    if (sc >= 0)
                    {
                        v.Segs = new Seg[sc];
                        for (var j = 0; j < sc; j++)
                        {
                            var s = new Seg { Start = r.ReadInt32(), Prev = r.ReadSingle(), Next = r.ReadSingle() };
                            var len = r.ReadInt32();
                            s.V = new float[len];
                            s.N = new int[len];
                            for (var q = 0; q < len; q++)
                            {
                                s.V[q] = r.ReadSingle();
                                s.N[q] = r.ReadInt32();
                            }
                            v.Segs[j] = s;
                        }
                    }
                    prs[k] = v;
                }
                n = r.ReadInt32();
                for (var i = 0; i < n; i++)
                {
                    var k = r.ReadUInt64();
                    var v = new RangeResult { Rec = r.ReadSingle(), PairKeys = new HashSet<ulong>() };
                    var pc = r.ReadInt32();
                    for (var j = 0; j < pc; j++)
                    {
                        v.PairKeys.Add(r.ReadUInt64());
                    }
                    v.Skip = r.ReadBoolean();
                    v.Nested = r.ReadBoolean();
                    if (!v.Skip && !v.Nested)
                    {
                        v.SigA = r.ReadUInt64();
                        v.SameAxis = r.ReadBoolean();
                        v.A = ReadAxis(r);
                        if (r.ReadBoolean())
                        {
                            v.B = ReadAxis(r);
                        }
                        int na = r.ReadInt32(), nb = r.ReadInt32();
                        v.Grid = new float[na, nb];
                        for (var a = 0; a < na; a++)
                        {
                            for (var b = 0; b < nb; b++)
                            {
                                v.Grid[a, b] = r.ReadSingle();
                            }
                        }
                        v.MinC = r.ReadSingle();
                        v.WorstKey = r.ReadUInt64();
                        v.KbN = r.ReadInt32();
                        (v.AncA, v.ConfA) = ReadAnc(r);
                        (v.AncB, v.ConfB) = ReadAnc(r);
                        if (r.ReadBoolean())
                        {
                            v.GridK = new int[na, nb];
                            for (var a = 0; a < na; a++)
                            {
                                for (var b = 0; b < nb; b++)
                                {
                                    v.GridK[a, b] = r.ReadInt32();
                                }
                            }
                        }
                    }
                    rgs[k] = v;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"{Tag} 前の結果のファイルを読めません（初めから計算します）：{ex.Message}");
                return;
            }
            lock (PartShapeBuilder.ShapeCache)
            {
                foreach (var (k, v) in shapes)
                {
                    PartShapeBuilder.ShapeCache.TryAdd(k, v);
                }
            }
            foreach (var (k, v) in preps)
            {
                prepCache.TryAdd(k, v);
            }
            foreach (var (k, v) in prs)
            {
                pairCache.TryAdd(k, v);
            }
            foreach (var (k, v) in rgs)
            {
                rangeCache.TryAdd(k, v);
            }
            Debug.Log($"{Tag} 前の結果を読みました（形 {shapes.Count}・動く範囲 {preps.Count}・1 周の組 {prs.Count}・動作範囲の組 {rgs.Count}）：{path}");
        }

        private static void WriteV3(BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        private static Vector3 ReadV3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        private static void WriteV3s(BinaryWriter w, Vector3[] a)
        {
            w.Write(a?.Length ?? -1);
            foreach (var v in a ?? Array.Empty<Vector3>())
            {
                WriteV3(w, v);
            }
        }

        private static Vector3[] ReadV3s(BinaryReader r)
        {
            var n = r.ReadInt32();
            if (n < 0)
            {
                return null;
            }
            var a = new Vector3[n];
            for (var i = 0; i < n; i++)
            {
                a[i] = ReadV3(r);
            }
            return a;
        }

        private static void WriteInts(BinaryWriter w, int[] a)
        {
            w.Write(a?.Length ?? -1);
            foreach (var v in a ?? Array.Empty<int>())
            {
                w.Write(v);
            }
        }

        private static int[] ReadInts(BinaryReader r)
        {
            var n = r.ReadInt32();
            if (n < 0)
            {
                return null;
            }
            var a = new int[n];
            for (var i = 0; i < n; i++)
            {
                a[i] = r.ReadInt32();
            }
            return a;
        }

        private static void WriteAxis(BinaryWriter w, AxisInfo a)
        {
            w.Write(a.Name ?? "");
            w.Write(a.Unit ?? "");
            w.Write(a.Min);
            w.Write(a.Max);
            w.Write(a.Rotary);
            w.Write(a.Values.Length);
            foreach (var v in a.Values)
            {
                w.Write(v);
            }
        }

        private static AxisInfo ReadAxis(BinaryReader r)
        {
            var a = new AxisInfo { Name = r.ReadString(), Unit = r.ReadString(), Min = r.ReadSingle(), Max = r.ReadSingle(), Rotary = r.ReadBoolean() };
            a.Values = new float[r.ReadInt32()];
            for (var i = 0; i < a.Values.Length; i++)
            {
                a.Values[i] = r.ReadSingle();
            }
            return a;
        }
        #endregion
    }
}
