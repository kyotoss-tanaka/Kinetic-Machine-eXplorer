// 体ごとに面を減らす（Pixyz の細かさに合わせる）＋稜線（面の境の線）を作る
//   自前（パッケージなし）。Unity の Editor にそのまま写せるよう、System と System.Collections.Generic だけを使う
//   （PriorityQueue・Span・範囲の書き方は使わない。C# 9 まで）。
//
// 減らし方（QEM ＋ 半辺のつぶし。頂点は動かさないので、残る頂点は元の面の上にある）
//   1. 体の面を集め、同じ位置（WELD＝1e-5 m 以内）の頂点を 1 つにする。三角形は面の番号を持つ。
//   2. 稜線（特徴の辺）＝違う面の三角形にはさまれた辺か、三角形が 2 つでない辺（面の縁。QDX の「面の中で 1 回しか使わない辺」と同じ）。
//   3. 頂点の種類：稜線が 0 本＝面の中（どの隣へもつぶせる）・2 本＝稜線の途中（その稜線に沿ってだけつぶせる）・ほか＝角（動かさない）。
//      → 面の境（稜線）は残る（稜線の途中の頂点は減るが、線は元の稜線の頂点を通る）。
//   4. 順番は QEM（つぶした先の点の、元の三角形の面からの距離の 2 乗の和）の小さい順。
//   5. 受け入れの判定：
//      ・リンクの条件（形が壊れない）・三角形が裏返らない・面積が 0 にならない
//      ・消えた元の頂点を、同じ面の新しい三角形へ割り当てて、その距離がどれも tol 以下（元の頂点 → 新しい面）
//      ・作り直した三角形の 7 つの点が、同じ面の元の三角形から tol 以内（新しい面 → 元の面。折れ返り・はみ出しを止める）
//   6. tol は呼ぶ側が決める（Pixyz の TessellateRelativelyToAABB と同じく、体の箱の大きさ × 係数。上限もつけられる）。
/// 体 1 つの、減らした後のメッシュ（Unity の座標。Pixyz の prefab と同じ決まり：頂点 (x, y, −z)・三角形の向きは裏返す）
// Kinetic-Machine-eXplorer の Editor 用に写した物（元：Pixyz なしの変換の試し swread）。C# 9・.NET Standard 2.1 で通るように直してある
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;

namespace Kmx.SwImport
{
    sealed class SwMesh
    {
        public float[] V;        // 三角形の頂点（x, y, z の順。面ごとに別の頂点＝面の境で法線が切れる）
        public float[] N;        // その法線（SolidWorks の控えの法線。元の頂点のまま）
        public int[] Tris;       // 三角形（V の番号 3 つずつ）
        public int[] TriFace;    // 三角形 → 形の面の番号（SwShape.Faces の添字。面ごとの色に使う）
        public float[] LineV;    // 稜線の頂点（x, y, z。三角形の頂点とは別。Pixyz の prefab も別の範囲）
        public int[] Lines;      // 稜線の線分（LineV の番号 2 つずつ。Unity の MeshTopology.Lines）
        public int OrigTris, OrigLines; // 減らす前の三角形・線分の数
        public double Tol;       // 許した距離（m）
        public double MaxDev;    // 元の頂点から、同じ面の減らした三角形までの距離の最大（m）
        public int TriCount => Tris.Length / 3;
        public int LineCount => Lines.Length / 2;
        /// 符号付きの体積（m³。閉じた体なら外向きで正）。減らす前後の確かめに使う
        public double Volume()
        {
            double s = 0;
            for (int t = 0; t < Tris.Length; t += 3)
            {
                int a = 3 * Tris[t], b = 3 * Tris[t + 1], c = 3 * Tris[t + 2];
                s += V[a] * ((double)V[b + 1] * V[c + 2] - (double)V[b + 2] * V[c + 1]) - V[a + 1] * ((double)V[b] * V[c + 2] - (double)V[b + 2] * V[c]) + V[a + 2] * ((double)V[b] * V[c + 1] - (double)V[b + 1] * V[c]);
            }
            return s / 6;
        }
    }

    static class SwDecimate
    {
        public const double WELD = 1e-5;   // 同じ位置とみなす距離（m）

        /// 形 s の面 faces（1 つの体）を、tol（m）まで減らす。tol ≤ 0 なら減らさない（頂点を 1 つにして稜線を作るだけ）
        public static SwMesh Build(SwShape s, IList<int> faces, double tol)
        {
            // ---- 1. 集める（SolidWorks の部品の座標のまま）
            var P = new List<double>();                 // 1 つにした頂点の位置
            var T = new List<int>(); var TF = new List<int>();
            var nrm = new Dictionary<long, int>();      // (面, 頂点) → 法線（NL の番号）
            var NL = new List<float>();
            var grid = new Dictionary<(long, long, long), List<int>>();
            int Weld(double x, double y, double z)
            {
                long cx = (long)Math.Floor(x / WELD), cy = (long)Math.Floor(y / WELD), cz = (long)Math.Floor(z / WELD);
                for (long dx = -1; dx <= 1; dx++) for (long dy = -1; dy <= 1; dy++) for (long dz = -1; dz <= 1; dz++)
                        {
                            List<int> l;
                            if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out l)) continue;
                            foreach (var i in l)
                                if (Math.Abs(P[3 * i] - x) <= WELD && Math.Abs(P[3 * i + 1] - y) <= WELD && Math.Abs(P[3 * i + 2] - z) <= WELD) return i;
                        }
                int id = P.Count / 3; P.Add(x); P.Add(y); P.Add(z);
                List<int> me;
                if (!grid.TryGetValue((cx, cy, cz), out me)) grid[(cx, cy, cz)] = me = new List<int>();
                me.Add(id);
                return id;
            }
            var d = s.Data;
            foreach (var fi in faces)
            {
                var f = s.Faces[fi];
                var vid = new int[f.N];
                for (int k = 0; k < f.N; k++)
                {
                    int o = f.Off + 12 * k, on = f.Off + 12 * f.N + 16 + 12 * k;   // 法線の並びは頂点の並びの後（見出し 16 バイトをはさむ）
                    vid[k] = Weld(BitConverter.ToSingle(d, o), BitConverter.ToSingle(d, o + 4), BitConverter.ToSingle(d, o + 8));
                    long key = ((long)fi << 32) | (uint)vid[k];
                    if (!nrm.ContainsKey(key))
                    {
                        nrm[key] = NL.Count / 3;
                        NL.Add(BitConverter.ToSingle(d, on)); NL.Add(BitConverter.ToSingle(d, on + 4)); NL.Add(BitConverter.ToSingle(d, on + 8));
                    }
                }
                int at = 0;
                foreach (var L in f.Strips)
                {
                    for (int j = 0; j + 2 < L; j++)
                    {
                        // 帯 → 三角形（QDX の model3d-sw-build.cjs と同じ：奇数番目は前の 2 つを入れ替える）
                        int a = vid[at + (j % 2 == 0 ? j : j + 1)], b = vid[at + (j % 2 == 0 ? j + 1 : j)], c = vid[at + j + 2];
                        if (a == b || b == c || a == c) continue;
                        T.Add(a); T.Add(b); T.Add(c); TF.Add(fi);
                    }
                    at += L;
                }
            }
            var core = new Core(P.ToArray(), T.ToArray(), TF.ToArray());
            int origLines = core.FeatureCount;
            if (tol > 0) core.Run(tol);

            // ---- 出す（Unity の座標へ：z を反転・三角形の向きを裏返す）
            var m = new SwMesh { OrigTris = T.Count / 3, OrigLines = origLines, Tol = tol, MaxDev = tol > 0 ? core.MaxDeviation() : 0 };
            var V = new List<float>(); var Nn = new List<float>(); var Tr = new List<int>(); var TrF = new List<int>();
            var outIdx = new Dictionary<long, int>();
            int Out(int face, int v)
            {
                long key = ((long)face << 32) | (uint)v;
                int i;
                if (outIdx.TryGetValue(key, out i)) return i;
                i = V.Count / 3; outIdx[key] = i;
                V.Add((float)core.X[3 * v]); V.Add((float)core.X[3 * v + 1]); V.Add(-(float)core.X[3 * v + 2]);
                int ni = nrm[key];
                Nn.Add(NL[3 * ni]); Nn.Add(NL[3 * ni + 1]); Nn.Add(-NL[3 * ni + 2]);
                return i;
            }
            for (int t = 0; t < core.TriN; t++)
            {
                if (!core.Alive[t]) continue;
                int f = core.TFace[t];
                int a = Out(f, core.Tri[3 * t]), b = Out(f, core.Tri[3 * t + 1]), c = Out(f, core.Tri[3 * t + 2]);
                Tr.Add(a); Tr.Add(c); Tr.Add(b); TrF.Add(f);
            }
            var LV = new List<float>(); var Ln = new List<int>();
            var lineIdx = new Dictionary<int, int>();
            int LOut(int v)
            {
                int i;
                if (lineIdx.TryGetValue(v, out i)) return i;
                i = LV.Count / 3; lineIdx[v] = i;
                LV.Add((float)core.X[3 * v]); LV.Add((float)core.X[3 * v + 1]); LV.Add(-(float)core.X[3 * v + 2]);
                return i;
            }
            var feats = new List<long>(core.Features); feats.Sort();   // 順番を決める（毎回同じ結果に）
            foreach (var e in feats) { Ln.Add(LOut((int)(e >> 32))); Ln.Add(LOut((int)(e & 0xffffffffL))); }
            m.V = V.ToArray(); m.N = Nn.ToArray(); m.Tris = Tr.ToArray(); m.TriFace = TrF.ToArray();
            m.LineV = LV.ToArray(); m.Lines = Ln.ToArray();
            return m;
        }

        /// 減らす本体（位置は double・三角形は頂点の番号 3 つ・三角形ごとに面の番号）
        sealed class Core
        {
            public double[] X; public int[] Tri; public int[] TFace; public bool[] Alive; public int TriN;
            public HashSet<long> Features = new HashSet<long>();
            public int FeatureCount => Features.Count;
            readonly List<int>[] vt;        // 頂点 → その頂点を使う三角形
            readonly List<int>[] pts;       // 三角形 → 割り当てた、消えた元の頂点（面は三角形の面）
            readonly double[] Q;            // 頂点ごとの QEM（10 個）
            readonly int[] stamp;
            double tol;

            static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

            public Core(double[] x, int[] tri, int[] tf)
            {
                X = x; Tri = tri; TFace = tf; TriN = tf.Length;
                int nv = x.Length / 3;
                Alive = new bool[TriN]; vt = new List<int>[nv]; pts = new List<int>[TriN]; Q = new double[10 * nv]; stamp = new int[nv];
                for (int i = 0; i < nv; i++) vt[i] = new List<int>(6);
                var edges = new Dictionary<long, (int n, int face, bool mixed)>();
                for (int t = 0; t < TriN; t++)
                {
                    Alive[t] = true;
                    for (int k = 0; k < 3; k++)
                    {
                        vt[Tri[3 * t + k]].Add(t);
                        long e = Key(Tri[3 * t + k], Tri[3 * t + (k + 1) % 3]);
                        (int n, int face, bool mixed) r;
                        if (edges.TryGetValue(e, out r)) edges[e] = (r.n + 1, r.face, r.mixed || r.face != tf[t]);
                        else edges[e] = (1, tf[t], false);
                    }
                    // QEM：三角形の面（重みなし）を 3 つの頂点に足す
                    double nx, ny, nz; Normal(t, -1, -1, out nx, out ny, out nz);
                    double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (len <= 0) continue;
                    nx /= len; ny /= len; nz /= len;
                    int a0 = Tri[3 * t];
                    double dd = -(nx * X[3 * a0] + ny * X[3 * a0 + 1] + nz * X[3 * a0 + 2]);
                    for (int k = 0; k < 3; k++)
                    {
                        int q = 10 * Tri[3 * t + k];
                        Q[q] += nx * nx; Q[q + 1] += nx * ny; Q[q + 2] += nx * nz; Q[q + 3] += nx * dd;
                        Q[q + 4] += ny * ny; Q[q + 5] += ny * nz; Q[q + 6] += ny * dd;
                        Q[q + 7] += nz * nz; Q[q + 8] += nz * dd; Q[q + 9] += dd * dd;
                    }
                }
                foreach (var kv in edges) if (kv.Value.n != 2 || kv.Value.mixed) Features.Add(kv.Key);
            }

            // 三角形 t の法線（長さ＝面積の 2 倍）。頂点 from を to に置きかえた時の値も出せる
            void Normal(int t, int from, int to, out double nx, out double ny, out double nz)
            {
                int a = Tri[3 * t], b = Tri[3 * t + 1], c = Tri[3 * t + 2];
                if (a == from) a = to; if (b == from) b = to; if (c == from) c = to;
                double ux = X[3 * b] - X[3 * a], uy = X[3 * b + 1] - X[3 * a + 1], uz = X[3 * b + 2] - X[3 * a + 2];
                double vx = X[3 * c] - X[3 * a], vy = X[3 * c + 1] - X[3 * a + 1], vz = X[3 * c + 2] - X[3 * a + 2];
                nx = uy * vz - uz * vy; ny = uz * vx - ux * vz; nz = ux * vy - uy * vx;
            }

            double QCost(int u, int v)
            {
                int a = 10 * u, b = 10 * v;
                double x = X[3 * v], y = X[3 * v + 1], z = X[3 * v + 2];
                double q0 = Q[a] + Q[b], q1 = Q[a + 1] + Q[b + 1], q2 = Q[a + 2] + Q[b + 2], q3 = Q[a + 3] + Q[b + 3], q4 = Q[a + 4] + Q[b + 4];
                double q5 = Q[a + 5] + Q[b + 5], q6 = Q[a + 6] + Q[b + 6], q7 = Q[a + 7] + Q[b + 7], q8 = Q[a + 8] + Q[b + 8], q9 = Q[a + 9] + Q[b + 9];
                return q0 * x * x + 2 * q1 * x * y + 2 * q2 * x * z + 2 * q3 * x + q4 * y * y + 2 * q5 * y * z + 2 * q6 * y + q7 * z * z + 2 * q8 * z + q9;
            }

            void Neighbors(int u, List<int> o)
            {
                o.Clear();
                foreach (var t in vt[u])
                    for (int k = 0; k < 3; k++) { int w = Tri[3 * t + k]; if (w != u && !o.Contains(w)) o.Add(w); }
            }

            // 頂点 u をつぶせる先（稜線 0 本：隣全部・2 本：稜線の隣 2 つ・ほか：無し）
            readonly List<int> nbBuf = new List<int>(), candBuf = new List<int>();
            bool Candidates(int u, List<int> cand, out int fd)
            {
                cand.Clear(); fd = 0;
                if (vt[u].Count == 0) return false;
                Neighbors(u, nbBuf);
                int f0 = -1, f1 = -1, nf = 0;
                foreach (var t in vt[u])
                {
                    int f = TFace[t];
                    if (f == f0 || f == f1) continue;
                    if (nf == 0) f0 = f; else if (nf == 1) f1 = f;
                    nf++;
                }
                foreach (var w in nbBuf) if (Features.Contains(Key(u, w))) { fd++; cand.Add(w); }
                if (fd == 0) { cand.AddRange(nbBuf); return cand.Count > 0; }
                if (fd == 2 && nf <= 2) return true;
                cand.Clear(); return false;
            }

            // ---- 小さい順の山（Unity でも動くよう自前）
            double[] hk = new double[64]; int[] hu = new int[64], hs = new int[64]; int hn;
            void Push(double k, int u, int st)
            {
                if (hn == hk.Length) { Array.Resize(ref hk, hn * 2); Array.Resize(ref hu, hn * 2); Array.Resize(ref hs, hn * 2); }
                int i = hn++;
                while (i > 0) { int p = (i - 1) / 2; if (hk[p] <= k) break; hk[i] = hk[p]; hu[i] = hu[p]; hs[i] = hs[p]; i = p; }
                hk[i] = k; hu[i] = u; hs[i] = st;
            }
            void Pop(out int u, out int st)
            {
                u = hu[0]; st = hs[0];
                double k = hk[--hn]; int lu = hu[hn], ls = hs[hn]; int i = 0;
                while (true)
                {
                    int c = 2 * i + 1; if (c >= hn) break;
                    if (c + 1 < hn && hk[c + 1] < hk[c]) c++;
                    if (hk[c] >= k) break;
                    hk[i] = hk[c]; hu[i] = hu[c]; hs[i] = hs[c]; i = c;
                }
                hk[i] = k; hu[i] = lu; hs[i] = ls;
            }

            void Evaluate(int u)
            {
                stamp[u]++;
                int fd;
                if (!Candidates(u, candBuf, out fd)) return;
                double best = double.MaxValue;
                foreach (var v in candBuf) best = Math.Min(best, QCost(u, v));
                Push(best, u, stamp[u]);
            }


            // ---- 元の三角形（面ごと）を升目に入れて、「点が元の面から tol 以内か」を引く
            int[] oTri; double cell; Dictionary<(long, long, long), List<int>> og; Dictionary<int, List<int>> oBig;
            static readonly double[][] SAMPLE = {
                new[] { 1 / 3.0, 1 / 3.0, 1 / 3.0 }, new[] { 0.5, 0.5, 0 }, new[] { 0, 0.5, 0.5 }, new[] { 0.5, 0, 0.5 },
                new[] { 2 / 3.0, 1 / 6.0, 1 / 6.0 }, new[] { 1 / 6.0, 2 / 3.0, 1 / 6.0 }, new[] { 1 / 6.0, 1 / 6.0, 2 / 3.0 } };

            void BuildOrig()
            {
                oTri = (int[])Tri.Clone();
                double el = 0; int ne = 0;
                for (int t = 0; t < TriN; t++) for (int k = 0; k < 3; k++)
                    {
                        int a = Tri[3 * t + k], b = Tri[3 * t + (k + 1) % 3];
                        el += Math.Sqrt((X[3 * a] - X[3 * b]) * (X[3 * a] - X[3 * b]) + (X[3 * a + 1] - X[3 * b + 1]) * (X[3 * a + 1] - X[3 * b + 1]) + (X[3 * a + 2] - X[3 * b + 2]) * (X[3 * a + 2] - X[3 * b + 2])); ne++;
                    }
                cell = Math.Max(2 * tol, ne > 0 ? el / ne : tol);
                og = new Dictionary<(long, long, long), List<int>>(); oBig = new Dictionary<int, List<int>>();
                for (int t = 0; t < TriN; t++)
                {
                    long[] lo = new long[3], hi = new long[3];
                    for (int c = 0; c < 3; c++)
                    {
                        double mn = Math.Min(X[3 * Tri[3 * t] + c], Math.Min(X[3 * Tri[3 * t + 1] + c], X[3 * Tri[3 * t + 2] + c]));
                        double mx = Math.Max(X[3 * Tri[3 * t] + c], Math.Max(X[3 * Tri[3 * t + 1] + c], X[3 * Tri[3 * t + 2] + c]));
                        lo[c] = (long)Math.Floor(mn / cell); hi[c] = (long)Math.Floor(mx / cell);
                    }
                    if ((hi[0] - lo[0] + 1) * (hi[1] - lo[1] + 1) * (hi[2] - lo[2] + 1) > 64)
                    {
                        List<int> bl; if (!oBig.TryGetValue(TFace[t], out bl)) oBig[TFace[t]] = bl = new List<int>(); bl.Add(t); continue;
                    }
                    for (long x = lo[0]; x <= hi[0]; x++) for (long y = lo[1]; y <= hi[1]; y++) for (long z = lo[2]; z <= hi[2]; z++)
                            {
                                List<int> l; if (!og.TryGetValue((x, y, z), out l)) og[(x, y, z)] = l = new List<int>(); l.Add(t);
                            }
                }
            }

            bool NearOrigTri(int a, int b, int c, int face)
            {
                double tol2 = tol * tol;
                foreach (var w in SAMPLE)
                {
                    double px = w[0] * X[3 * a] + w[1] * X[3 * b] + w[2] * X[3 * c];
                    double py = w[0] * X[3 * a + 1] + w[1] * X[3 * b + 1] + w[2] * X[3 * c + 1];
                    double pz = w[0] * X[3 * a + 2] + w[1] * X[3 * b + 2] + w[2] * X[3 * c + 2];
                    if (!NearOrig(px, py, pz, face, tol2)) return false;
                }
                return true;
            }

            bool NearOrig(double px, double py, double pz, int face, double tol2)
            {
                long x0 = (long)Math.Floor((px - tol) / cell), x1 = (long)Math.Floor((px + tol) / cell);
                long y0 = (long)Math.Floor((py - tol) / cell), y1 = (long)Math.Floor((py + tol) / cell);
                long z0 = (long)Math.Floor((pz - tol) / cell), z1 = (long)Math.Floor((pz + tol) / cell);
                for (long x = x0; x <= x1; x++) for (long y = y0; y <= y1; y++) for (long z = z0; z <= z1; z++)
                        {
                            List<int> l; if (!og.TryGetValue((x, y, z), out l)) continue;
                            foreach (var t in l)
                                if (TFace[t] == face && PointTri2(px, py, pz, oTri[3 * t], oTri[3 * t + 1], oTri[3 * t + 2]) <= tol2) return true;
                        }
                List<int> bl;
                if (oBig.TryGetValue(face, out bl))
                    foreach (var t in bl)
                        if (PointTri2(px, py, pz, oTri[3 * t], oTri[3 * t + 1], oTri[3 * t + 2]) <= tol2) return true;
                return false;
            }
            public void Run(double tolerance)
            {
                tol = tolerance;
                BuildOrig();
                int nv = X.Length / 3;
                for (int u = 0; u < nv; u++) Evaluate(u);
                var cand = new List<int>(); var order = new List<(double, int)>(); var nb = new List<int>();
                while (hn > 0)
                {
                    int u, st; Pop(out u, out st);
                    if (st != stamp[u]) continue;
                    int fd;
                    if (!Candidates(u, cand, out fd)) continue;
                    order.Clear();
                    foreach (var v in cand) order.Add((QCost(u, v), v));
                    order.Sort((p, q) => p.Item1.CompareTo(q.Item1));
                    foreach (var (_, v) in order)
                    {
                        if (!TryCollapse(u, v, fd, cand)) continue;
                        stamp[u]++;
                        Evaluate(v);
                        Neighbors(v, nb);
                        foreach (var w in nb) Evaluate(w);
                        break;
                    }
                }
            }

            // ---- つぶし u → v（受け入れの判定と、合えば実行）
            readonly List<int> nu = new List<int>(), nvv = new List<int>(), opp = new List<int>(), fan = new List<int>();
            readonly List<(int p, int face)> gp = new List<(int, int)>();
            readonly List<(int p, int tri)> asg = new List<(int, int)>();

            bool TryCollapse(int u, int v, int fd, List<int> cand)
            {
                var tu = vt[u];
                // リンクの条件：u と v の共通の隣 ＝ 辺 (u, v) をはさむ三角形の 3 つ目の頂点
                Neighbors(u, nu); Neighbors(v, nvv);
                opp.Clear();
                foreach (var t in tu)
                {
                    int a = Tri[3 * t], b = Tri[3 * t + 1], c = Tri[3 * t + 2];
                    if (a != v && b != v && c != v) continue;
                    opp.Add(a != u && a != v ? a : b != u && b != v ? b : c);
                }
                if (opp.Count == 0) return false;
                foreach (var w in nu) if (w != v && nvv.Contains(w) && !opp.Contains(w)) return false;
                // 稜線に沿う時：もう一方の稜線の隣 w2 と v が、すでに稜線でつながっていたらだめ（輪が 2 点につぶれる）
                int w2 = -1;
                if (fd == 2)
                {
                    foreach (var w in cand) if (w != v) w2 = w;
                    if (w2 < 0 || Features.Contains(Key(v, w2))) return false;
                }
                // 裏返り・面積 0
                foreach (var t in tu)
                {
                    int a = Tri[3 * t], b = Tri[3 * t + 1], c = Tri[3 * t + 2];
                    if (a == v || b == v || c == v) continue;
                    double ox, oy, oz, nx, ny, nz;
                    Normal(t, -1, -1, out ox, out oy, out oz);
                    Normal(t, u, v, out nx, out ny, out nz);
                    double l0 = Math.Sqrt(ox * ox + oy * oy + oz * oz), l1 = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (l1 <= 1e-14 || l1 <= 1e-6 * l0) return false;
                    if (ox * nx + oy * ny + oz * nz <= 0.2 * l0 * l1) return false;   // 78° を超えて回る三角形は作らない
                }
                // 新しい扇（u を v にした後の、v のまわりの三角形）
                fan.Clear();
                foreach (var t in tu) { int a = Tri[3 * t], b = Tri[3 * t + 1], c = Tri[3 * t + 2]; if (a != v && b != v && c != v) fan.Add(t); }
                foreach (var t in vt[v]) { int a = Tri[3 * t], b = Tri[3 * t + 1], c = Tri[3 * t + 2]; if (a != u && b != u && c != u) fan.Add(t); }
                // 割り当て直す点：u（u の面ごと）と、u の三角形に割り当て済みの点
                gp.Clear();
                foreach (var t in tu)
                {
                    var f = TFace[t];
                    bool have = false; foreach (var g in gp) if (g.p == u && g.face == f) { have = true; break; }
                    if (!have) gp.Add((u, f));
                    if (pts[t] != null) foreach (var p in pts[t]) gp.Add((p, f));
                }
                asg.Clear();
                double tol2 = tol * tol;
                foreach (var g in gp)
                {
                    double best = double.MaxValue; int bt = -1;
                    foreach (var t in fan)
                    {
                        if (TFace[t] != g.face) continue;
                        double d2 = Dist2(g.p, t, u, v);
                        if (d2 < best) { best = d2; bt = t; if (d2 == 0) break; }
                    }
                    if (bt < 0 || best > tol2) return false;
                    asg.Add((g.p, bt));
                }
                // 逆向き：作り直した三角形の 7 つの点（重心・辺の中点・内側の 3 点）が、同じ面の元の三角形から tol 以内
                foreach (var t in tu)
                {
                    int a = Tri[3 * t], b = Tri[3 * t + 1], c = Tri[3 * t + 2];
                    if (a == v || b == v || c == v) continue;
                    if (a == u) a = v; if (b == u) b = v; if (c == u) c = v;
                    if (!NearOrigTri(a, b, c, TFace[t])) return false;
                }
                // ---- 実行
                var list = new List<int>(tu);
                foreach (var t in list)
                {
                    if (pts[t] != null) pts[t].Clear();
                    int a = Tri[3 * t], b = Tri[3 * t + 1], c = Tri[3 * t + 2];
                    if (a == v || b == v || c == v)
                    {
                        Alive[t] = false;
                        for (int k = 0; k < 3; k++) { int w = Tri[3 * t + k]; if (w != u) vt[w].Remove(t); }
                    }
                    else
                    {
                        for (int k = 0; k < 3; k++) if (Tri[3 * t + k] == u) Tri[3 * t + k] = v;
                        vt[v].Add(t);
                    }
                }
                tu.Clear();
                if (fd == 2) { Features.Remove(Key(u, v)); Features.Remove(Key(u, w2)); Features.Add(Key(v, w2)); }
                for (int k = 0; k < 10; k++) Q[10 * v + k] += Q[10 * u + k];
                foreach (var a in asg)
                {
                    if (a.p == v) continue;
                    if (pts[a.tri] == null) pts[a.tri] = new List<int>();
                    pts[a.tri].Add(a.p);
                }
                return true;
            }

            // 点 p と三角形 t（頂点 from を to に置きかえた形）の距離の 2 乗（Ericson の最近点）
            double Dist2(int p, int t, int from, int to)
            {
                int ia = Tri[3 * t], ib = Tri[3 * t + 1], ic = Tri[3 * t + 2];
                if (ia == from) ia = to; if (ib == from) ib = to; if (ic == from) ic = to;
                return PointTri2(X[3 * p], X[3 * p + 1], X[3 * p + 2], ia, ib, ic);
            }

            double PointTri2(double px, double py, double pz, int ia, int ib, int ic)
            {
                double ax = X[3 * ia], ay = X[3 * ia + 1], az = X[3 * ia + 2];
                double abx = X[3 * ib] - ax, aby = X[3 * ib + 1] - ay, abz = X[3 * ib + 2] - az;
                double acx = X[3 * ic] - ax, acy = X[3 * ic + 1] - ay, acz = X[3 * ic + 2] - az;
                double apx = px - ax, apy = py - ay, apz = pz - az;
                double d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz;
                double qx, qy, qz;
                if (d1 <= 0 && d2 <= 0) { qx = ax; qy = ay; qz = az; }
                else
                {
                    double bpx = px - X[3 * ib], bpy = py - X[3 * ib + 1], bpz = pz - X[3 * ib + 2];
                    double d3 = abx * bpx + aby * bpy + abz * bpz, d4 = acx * bpx + acy * bpy + acz * bpz;
                    double cpx = px - X[3 * ic], cpy = py - X[3 * ic + 1], cpz = pz - X[3 * ic + 2];
                    double d5 = abx * cpx + aby * cpy + abz * cpz, d6 = acx * cpx + acy * cpy + acz * cpz;
                    double vc = d1 * d4 - d3 * d2, vb = d5 * d2 - d1 * d6, va = d3 * d6 - d5 * d4;
                    if (d3 >= 0 && d4 <= d3) { qx = X[3 * ib]; qy = X[3 * ib + 1]; qz = X[3 * ib + 2]; }
                    else if (vc <= 0 && d1 >= 0 && d3 <= 0) { double w = d1 / (d1 - d3); qx = ax + w * abx; qy = ay + w * aby; qz = az + w * abz; }
                    else if (d6 >= 0 && d5 <= d6) { qx = X[3 * ic]; qy = X[3 * ic + 1]; qz = X[3 * ic + 2]; }
                    else if (vb <= 0 && d2 >= 0 && d6 <= 0) { double w = d2 / (d2 - d6); qx = ax + w * acx; qy = ay + w * acy; qz = az + w * acz; }
                    else if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0)
                    {
                        double w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                        qx = X[3 * ib] + w * (X[3 * ic] - X[3 * ib]); qy = X[3 * ib + 1] + w * (X[3 * ic + 1] - X[3 * ib + 1]); qz = X[3 * ib + 2] + w * (X[3 * ic + 2] - X[3 * ib + 2]);
                    }
                    else
                    {
                        double den = 1.0 / (va + vb + vc);
                        if (double.IsInfinity(den) || double.IsNaN(den)) { qx = ax; qy = ay; qz = az; }
                        else
                        {
                            double v2 = vb * den, w = vc * den;
                            qx = ax + abx * v2 + acx * w; qy = ay + aby * v2 + acy * w; qz = az + abz * v2 + acz * w;
                        }
                    }
                }
                double ex = px - qx, ey = py - qy, ez = pz - qz;
                return ex * ex + ey * ey + ez * ez;
            }

            /// 元の頂点（消えた物）から、割り当てた三角形（同じ面）までの距離の最大（m）
            public double MaxDeviation()
            {
                double mx = 0;
                for (int t = 0; t < TriN; t++)
                {
                    if (!Alive[t] || pts[t] == null) continue;
                    foreach (var p in pts[t])
                        mx = Math.Max(mx, PointTri2(X[3 * p], X[3 * p + 1], X[3 * p + 2], Tri[3 * t], Tri[3 * t + 1], Tri[3 * t + 2]));
                }
                return Math.Sqrt(mx);
            }
        }
    }
}
