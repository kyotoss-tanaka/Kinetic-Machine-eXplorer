using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace KMX.Interference
{
    /// <summary>
    /// 動作範囲（ストロークの端から端まで）で当たる可能性のある組と、当たる範囲（PLC のインターロック・カムポジの安全範囲を決める時に使う）。
    ///
    /// - 軸ごとに、1 周で通る位置の最小〜最大（動作設定の端）を、端から端まで刻んで動かす（直動 5 mm・回転 2° ごと、1 軸 61 点まで）。
    /// - 2 つのユニットの軸の値を、時刻を合わせずに全部組み合わせ（格子）、部品の凸包どうしの距離を出す。
    /// - 当たる格子をつながりごとにまとめ、「A がこの範囲・B がこの範囲」の四角で出す（刻みの半分だけ広げた、安全側の範囲）。
    ///   A がその範囲にいる間は B をその範囲に入れなければ（またはその逆）当たらない。
    /// - 動かない部分との組は、動く側の軸の範囲だけ（どこで当たるか）を出す。
    /// - ユニットが別の軸に載っている時（Z 軸が X 軸に載っているなど）、載っている先の軸は、1 周で取る位置の組み合わせ（代表 12 個まで）で動かす。
    /// - 調べない組：同じユニット・すぐ上に載っている組・1 周ずっと重なっている組（取付）・ロボット・片方がもう片方の載っている先の軸で動く組。
    /// </summary>
    public partial class InterferenceMonitor
    {
        /// <summary>当たる（近づく）範囲。値は表に出す単位（直動 mm・回転 °）</summary>
        public class RangeRegion
        {
            public Severity Kind;
            public float A0, A1;
            /// <summary>B が動かない部分の時は NaN</summary>
            public float B0 = float.NaN, B1 = float.NaN;
        }

        /// <summary>動作範囲で当たる・近づく可能性のある、リンクの組</summary>
        public class PotentialPair
        {
            public Link A, B;
            /// <summary>A・B を動かす軸の名前と単位（B が動かない部分の時は空）</summary>
            public string AxisA, AxisB = "", UnitA, UnitB = "";
            /// <summary>調べた範囲（ストロークの端から端。表の単位）</summary>
            public float StrokeA0, StrokeA1, StrokeB0, StrokeB1;
            public float MinClearance = float.PositiveInfinity;
            public Pair Worst;
            public readonly List<RangeRegion> Regions = new();
            /// <summary>1 周の時刻どおりに動かした時の結果（干渉・警告の区間があったか）</summary>
            public bool HitInCycle, WarnInCycle;
            public bool HasB => AxisB != "";
            public Severity Kind => (MinClearance < 0f) ? Severity.Interference : Severity.Warning;
        }

        private readonly List<PotentialPair> potentials = new();
        public IReadOnlyList<PotentialPair> Potentials => potentials;

        /// <summary>リンク → そのリンクを動かす軸（同期ユニットは元の軸）</summary>
        private readonly Dictionary<Link, ValueAxis> linkAxis = new();

        private void SetLinkAxis(Transform body, ValueAxis axis)
        {
            var l = links.Find(d => d.Body == body);
            if ((l != null) && !linkAxis.ContainsKey(l))
            {
                linkAxis[l] = axis;
            }
        }

        /// <summary>直動の刻み [m]・回転の刻み [°]・1 軸の点の数の上限・載っている先の軸の姿勢の数の上限</summary>
        private const float RangeStepLinear = 0.005f;
        private const float RangeStepRotary = 2f;
        private const int RangeMaxSamples = 61;
        private const int RangeMaxConfigs = 12;

        /// <summary>リンクを、自分の軸の値ごと・載っている先の軸の姿勢ごとに動かした時の行列</summary>
        private sealed class LinkSamples
        {
            public Link Link;
            public ValueAxis Axis;
            public List<ValueAxis> Ancestors = new();
            /// <summary>載っている先の軸の値の組み合わせ（1 周で取る物から代表を選ぶ）</summary>
            public List<float[]> Configs = new();
            public float[] Values;
            public Matrix4x4[,] M;
            public float[,] S;
        }

        /// <summary>動かない（軸の無い）リンクの、今の行列</summary>
        private readonly Dictionary<Link, (Matrix4x4 m, float s)> restPose = new();

        private static float[] Samples(ValueAxis ax)
        {
            var range = ax.Max - ax.Min;
            var step = ax.Rotary ? RangeStepRotary : RangeStepLinear;
            var n = (range <= 1e-6f) ? 1 : Mathf.Clamp(Mathf.CeilToInt(range / step) + 1, 2, RangeMaxSamples);
            var v = new float[n];
            for (var i = 0; i < n; i++)
            {
                v[i] = (n == 1) ? ax.Min : ax.Min + range * i / (n - 1);
            }
            return v;
        }

        /// <summary>
        /// 動作範囲を調べる（コルーチン。姿勢を当てて行列を取るのはメインスレッド、距離の計算は別スレッド）。
        /// リンクの組ごとに、2 つのリンクの動きが前と同じで、前に調べた部品の組を全部含み、残した幅が余裕代以上なら、
        /// 前の格子（最小のすき間）から範囲を出し直すだけにする
        /// </summary>
        private IEnumerator RunRanges(float budget, Stats stats)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            potentials.Clear();
            restPose.Clear();
            var rec = RecordMargin(Margin);
            var byBody = links.ToDictionary(l => l.Body, l => l);
            // 調べるリンクの組（1 周の計算で調べた部品の組があるもの）
            var groups = pairs.GroupBy(p => (p.A.Link, p.B.Link)).ToList();
            var pairByKey = new Dictionary<ulong, Pair>();
            foreach (var p in pairs)
            {
                pairByKey[p.Key] = p;
            }
            var found = new Dictionary<(Link, Link), RangeResult>();
            var toScan = new List<IGrouping<(Link, Link), Pair>>();
            foreach (var g in groups)
            {
                if (rangeCache.TryGetValue(RangeKey(g.Key.Item1, g.Key.Item2), out var r) && (Margin <= r.Rec + 1e-7f) && r.PairKeys.IsSupersetOf(g.Select(p => p.Key)))
                {
                    r.Gen = generation;
                    found[g.Key] = r;
                }
                else
                {
                    toScan.Add(g);
                }
            }
            stats.RangeGroups = groups.Count;
            stats.RangeReused = groups.Count - toScan.Count;

            var need = new HashSet<Link>(toScan.SelectMany(g => new[] { g.Key.Item1, g.Key.Item2 }));
            var samples = new Dictionary<Link, LinkSamples>();
            foreach (var l in need)
            {
                if (!linkAxis.TryGetValue(l, out var ax))
                {
                    continue;
                }
                var ls = new LinkSamples { Link = l, Axis = ax, Values = Samples(ax) };
                for (var p = l.Body.parent; p != null; p = p.parent)
                {
                    if (byBody.TryGetValue(p, out var up) && linkAxis.TryGetValue(up, out var upAx) && (upAx != ax) && !ls.Ancestors.Contains(upAx))
                    {
                        ls.Ancestors.Add(upAx);
                    }
                }
                ls.Configs = AncestorConfigs(ls.Ancestors);
                samples[l] = ls;
            }

            // 進み：1 周の計算が 0〜0.8、行列を取るのが 0.8〜0.85、距離が 0.85〜1
            var sampleTotal = Math.Max(1, samples.Values.Sum(d => d.Configs.Count * d.Values.Length));
            var sampled = 0;
            Progress = 0.8f;
            // 行列を取る（メインスレッド。数フレームに分ける）
            var work = new System.Diagnostics.Stopwatch();
            foreach (var l in need.Where(d => !samples.ContainsKey(d)))
            {
                var s = l.Body.lossyScale;
                restPose[l] = (l.Body.localToWorldMatrix, Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z)));
            }
            foreach (var ls in samples.Values)
            {
                ls.M = new Matrix4x4[ls.Configs.Count, ls.Values.Length];
                ls.S = new float[ls.Configs.Count, ls.Values.Length];
                for (var k = 0; k < ls.Configs.Count; k++)
                {
                    var i = 0;
                    while (i < ls.Values.Length)
                    {
                        work.Restart();
                        try
                        {
                            for (var a = 0; a < ls.Ancestors.Count; a++)
                            {
                                ls.Ancestors[a].ApplyValue(ls.Configs[k][a]);
                            }
                            while ((i < ls.Values.Length) && (work.Elapsed.TotalMilliseconds < budget))
                            {
                                ls.Axis.ApplyValue(ls.Values[i]);
                                ls.M[k, i] = ls.Link.Body.localToWorldMatrix;
                                var sc = ls.Link.Body.lossyScale;
                                ls.S[k, i] = Mathf.Max(Mathf.Abs(sc.x), Mathf.Abs(sc.y), Mathf.Abs(sc.z));
                                i++;
                                sampled++;
                            }
                        }
                        finally
                        {
                            RestoreAll();
                        }
                        Progress = 0.8f + 0.05f * sampled / sampleTotal;
                        if (i < ls.Values.Length)
                        {
                            yield return null;
                        }
                    }
                }
                yield return null;
            }

            // 距離（別スレッド）
            stats.PotentialSampleMs = sw.ElapsedMilliseconds;
            // 組ごとの重さ（格子の数 × 載っている先の姿勢の数 × 部品の組の数）で進みを出す。重い組から始めて、終わりが 1 つの組で待たないようにする
            long Weight(IGrouping<(Link, Link), Pair> g)
            {
                samples.TryGetValue(g.Key.Item1, out var a);
                samples.TryGetValue(g.Key.Item2, out var b);
                long w = g.Count();
                if (a != null)
                {
                    w *= a.Values.Length * a.Configs.Count;
                }
                if (b != null)
                {
                    w *= ((a != null) && (a.Axis == b.Axis)) ? 1 : b.Values.Length * b.Configs.Count;
                }
                return Math.Max(1, w);
            }
            var weighted = toScan.Select(g => (g, w: Weight(g))).OrderByDescending(d => d.w).ToList();
            var weightTotal = Math.Max(1, weighted.Sum(d => d.w));
            long weightDone = 0;
            var task = Task.Run(() =>
            {
                Parallel.ForEach(weighted.Select(d => d.g), g =>
                {
                    try
                    {
                        var r = ScanGroup(g);
                        r.Rec = rec;
                        r.PairKeys = new HashSet<ulong>(g.Select(p => p.Key));
                        r.Gen = generation;
                        lock (found)
                        {
                            found[g.Key] = r;
                        }
                    }
                    finally
                    {
                        System.Threading.Interlocked.Add(ref weightDone, Weight(g));
                    }
                });
            });
            RangeResult ScanGroup(IGrouping<(Link, Link), Pair> g)
            {
                var (la, lb) = g.Key;
                samples.TryGetValue(la, out var sa);
                samples.TryGetValue(lb, out var sb);
                // 動く側を A にする（動かない部分は B）
                if ((sa == null) && (sb != null))
                {
                    (la, lb, sa, sb) = (lb, la, sb, sa);
                }
                if ((sa == null) || ((sb == null) && !restPose.ContainsKey(lb)))
                {
                    return new RangeResult { Skip = true };     // どちらも軸が無い（ロボット・動かない物どうし）
                }
                if ((sb != null) && (sa.Ancestors.Contains(sb.Axis) || sb.Ancestors.Contains(sa.Axis)))
                {
                    return new RangeResult { Nested = true };   // 片方が、もう片方の載っている先の軸で動く（格子にすると同じ軸を 2 回動かすことになる）
                }
                return ScanPair(g.ToList(), la, lb, sa, sb, rec);
            }
            while (!task.IsCompleted)
            {
                Progress = 0.85f + 0.15f * System.Threading.Interlocked.Read(ref weightDone) / weightTotal;
                yield return null;
            }
            stats.PotentialScanMs = sw.ElapsedMilliseconds - stats.PotentialSampleMs;
            if (task.IsFaulted)
            {
                Debug.LogException(task.Exception?.GetBaseException() ?? new Exception("動作範囲の計算で例外"));
            }
            foreach (var g in toScan)
            {
                if (found.TryGetValue(g.Key, out var r))
                {
                    rangeCache[RangeKey(g.Key.Item1, g.Key.Item2)] = r;
                }
            }

            // 今の余裕代で、当たる・近づく範囲を出す
            var hit = new HashSet<(Link, Link)>(linkIntervals.Where(d => d.Kind == Severity.Interference).Select(d => (d.A, d.B)));
            var warn = new HashSet<(Link, Link)>(linkIntervals.Where(d => d.Kind == Severity.Warning).Select(d => (d.A, d.B)));
            var result = new List<PotentialPair>();
            var skippedNested = 0;
            foreach (var g in groups)
            {
                if (!found.TryGetValue(g.Key, out var r))
                {
                    continue;
                }
                if (r.Nested)
                {
                    skippedNested++;
                }
                if (r.Skip || r.Nested)
                {
                    continue;
                }
                var (la, lb) = g.Key;
                if (la.Sig != r.SigA)
                {
                    (la, lb) = (lb, la);
                }
                var pp = MakePotential(r, la, lb, pairByKey, g);
                if (pp == null)
                {
                    continue;
                }
                pp.HitInCycle = hit.Contains((la, lb)) || hit.Contains((lb, la));
                pp.WarnInCycle = warn.Contains((la, lb)) || warn.Contains((lb, la));
                result.Add(pp);
            }
            // 当たる → 近づく。1 周では当たらない組（タイミングで避けている組）を先に
            potentials.AddRange(result
                .OrderBy(d => d.Kind == Severity.Interference ? 0 : 1)
                .ThenBy(d => d.HitInCycle ? 1 : 0)
                .ThenBy(d => d.MinClearance));
            stats.PotentialMs = sw.ElapsedMilliseconds;
            stats.RangeLinks = samples.Count;
            stats.RangeNested = skippedNested;
        }

        /// <summary>
        /// 載っている先の軸の値の組み合わせ（1 周で取る物のうち、前に取った物から一定以上変わった時。多い時は間引く）
        /// </summary>
        private List<float[]> AncestorConfigs(List<ValueAxis> anc)
        {
            var list = new List<float[]>();
            if (anc.Count == 0)
            {
                list.Add(Array.Empty<float>());
                return list;
            }
            float[] last = null;
            for (long t = 0; t < CycleMs; t++)
            {
                var v = anc.Select(a => a.ValueAt(t)).ToArray();
                var changed = last == null;
                for (var k = 0; (k < v.Length) && !changed; k++)
                {
                    var step = anc[k].Rotary ? RangeStepRotary : RangeStepLinear;
                    changed = Mathf.Abs(v[k] - last[k]) >= step;
                }
                if (changed)
                {
                    list.Add(v);
                    last = v;
                }
            }
            if (list.Count > RangeMaxConfigs)
            {
                var pick = new List<float[]>();
                for (var i = 0; i < RangeMaxConfigs; i++)
                {
                    pick.Add(list[(int)((long)i * (list.Count - 1) / (RangeMaxConfigs - 1))]);
                }
                list = pick;
            }
            return list;
        }

        private static AxisInfo Info(LinkSamples ls) => new()
        {
            Name = ls.Axis.Name, Unit = ls.Axis.Unit, Min = ls.Axis.Min, Max = ls.Axis.Max, Rotary = ls.Axis.Rotary, Values = ls.Values,
        };

        /// <summary>
        /// 1 つのリンクの組を、格子（A の値 × B の値）で調べ、格子ごとの最小のすき間を出す（rec より離れている所は +∞。当たったらその格子はそこで止める）
        /// </summary>
        private RangeResult ScanPair(List<Pair> list, Link la, Link lb, LinkSamples sa, LinkSamples sb, float rec)
        {
            // list の部品の組は A・B が入れ替わっていることがある（la を A 側にそろえる）
            var pairsAB = list.Select(p => (p.A.Link == la) ? (a: p.A, b: p.B, pr: p) : (a: p.B, b: p.A, pr: p)).ToList();
            var partsA = pairsAB.Select(d => d.a).Distinct().ToList();
            var partsB = pairsAB.Select(d => d.b).Distinct().ToList();
            var wa = partsA.ToDictionary(p => p, p => new Vector3[p.Shape.Verts.Length]);
            var wb = partsB.ToDictionary(p => p, p => new Vector3[p.Shape.Verts.Length]);
            var ca = partsA.ToDictionary(p => p, p => (c: Vector3.zero, r: 0f));
            var cb = partsB.ToDictionary(p => p, p => (c: Vector3.zero, r: 0f));
            var doneA = new HashSet<Part>();
            var doneB = new HashSet<Part>();

            var na = sa.Values.Length;
            var sameAxis = (sb != null) && (sb.Axis == sa.Axis);
            var nb = ((sb == null) || sameAxis) ? 1 : sb.Values.Length;
            var grid = new float[na, nb];
            for (var i = 0; i < na; i++)
            {
                for (var j = 0; j < nb; j++)
                {
                    grid[i, j] = float.PositiveInfinity;
                }
            }
            var res = new RangeResult
            {
                SigA = la.Sig, A = Info(sa), B = ((sb != null) && !sameAxis) ? Info(sb) : null, SameAxis = sameAxis, Grid = grid,
            };
            var kaN = sa.Configs.Count;
            var kbN = (sb == null) ? 1 : sb.Configs.Count;

            // 調べる部品全部を包む球（リンクの座標）。リンクどうしの球が残す幅より離れている姿勢は、部品の組を見ずに飛ばす
            static (Vector3 c, float r) Bound(List<Part> ps)
            {
                var c = Vector3.zero;
                foreach (var p in ps)
                {
                    c += p.Shape.Center;
                }
                c /= Math.Max(1, ps.Count);
                var r = 0f;
                foreach (var p in ps)
                {
                    r = Mathf.Max(r, (p.Shape.Center - c).magnitude + p.Shape.Radius);
                }
                return (c, r);
            }
            var boundA = Bound(partsA);
            var boundB = Bound(partsB);

            // 今置いている姿勢（同じ姿勢の間は、部品の中心と、点をワールドにした物を使い回す）
            int curKa = -1, curIa = -1;
            Matrix4x4 mA = default;
            void PlaceA(int k, int i)
            {
                if ((curKa == k) && (curIa == i))
                {
                    return;
                }
                curKa = k;
                curIa = i;
                doneA.Clear();
                mA = sa.M[k, i];
                var s = sa.S[k, i];
                foreach (var p in partsA)
                {
                    ca[p] = (mA.MultiplyPoint3x4(p.Shape.Center), p.Shape.Radius * s);
                }
            }
            int curKb = -2, curJb = -2;
            Matrix4x4 curB = default;
            void PlaceB(int k, int j, Matrix4x4 m, float s)
            {
                if ((curKb == k) && (curJb == j))
                {
                    return;
                }
                curKb = k;
                curJb = j;
                doneB.Clear();
                curB = m;
                foreach (var p in partsB)
                {
                    cb[p] = (m.MultiplyPoint3x4(p.Shape.Center), p.Shape.Radius * s);
                }
            }

            // A の姿勢（値 i・載っている先 ka）を外側にして、その姿勢のまま B を全部動かす（A の点を何度もワールドにしない）
            for (var i = 0; i < na; i++)
            {
                for (var ka = 0; ka < kaN; ka++)
                {
                    var mAk = sa.M[ka, i];
                    var wcA = mAk.MultiplyPoint3x4(boundA.c);
                    var wrA = boundA.r * sa.S[ka, i];
                    for (var j = 0; j < nb; j++)
                    {
                        var g = grid[i, j];
                        for (var kb = 0; (kb < kbN) && (g >= 0f); kb++)
                        {
                            Matrix4x4 mB;
                            float sB;
                            int keyK, keyJ;
                            if (sb == null)
                            {
                                var rp = restPose[lb];
                                (mB, sB, keyK, keyJ) = (rp.m, rp.s, -1, -1);
                            }
                            else if (sameAxis)
                            {
                                // 同じ軸で動く 2 つのリンク：同じ値・同じ載っている先の姿勢の時だけ
                                if (kb != Mathf.Min(ka, kbN - 1))
                                {
                                    continue;
                                }
                                (mB, sB, keyK, keyJ) = (sb.M[kb, i], sb.S[kb, i], kb, i);
                            }
                            else
                            {
                                (mB, sB, keyK, keyJ) = (sb.M[kb, j], sb.S[kb, j], kb, j);
                            }
                            if ((mB.MultiplyPoint3x4(boundB.c) - wcA).magnitude - boundB.r * sB - wrA >= rec)
                            {
                                continue;
                            }
                            PlaceA(ka, i);
                            PlaceB(keyK, keyJ, mB, sB);
                            foreach (var (a, b, pr) in pairsAB)
                            {
                                var (c1, r1) = ca[a];
                                var (c2, r2) = cb[b];
                                if ((c1 - c2).magnitude - r1 - r2 >= rec)
                                {
                                    continue;
                                }
                                if (doneA.Add(a))
                                {
                                    ToWorld(a.Shape.Verts, mA, wa[a]);
                                }
                                if (doneB.Add(b))
                                {
                                    ToWorld(b.Shape.Verts, curB, wb[b]);
                                }
                                var dir = pr.Dir;
                                var c = InterferenceMath.Distance(wa[a], wb[b], ref dir, out _, out _);
                                if (c < res.MinC)
                                {
                                    res.MinC = c;
                                    res.WorstKey = pr.Key;
                                }
                                if (c < g)
                                {
                                    g = c;
                                }
                                if (c < 0f)
                                {
                                    break;
                                }
                            }
                        }
                        grid[i, j] = g;
                    }
                }
            }
            return res;
        }

        /// <summary>
        /// 格子の最小のすき間から、今の余裕代で当たる・近づく範囲を出す。当たる・近づく所が無ければ null。
        /// 格子の状態：0 余裕 1 近づく（余裕代未満） 2 当たる
        /// </summary>
        private PotentialPair MakePotential(RangeResult r, Link la, Link lb, Dictionary<ulong, Pair> pairByKey, IEnumerable<Pair> group)
        {
            if (r.MinC >= Margin)
            {
                return null;
            }
            var pp = new PotentialPair
            {
                A = la, B = lb, AxisA = r.A.Name, UnitA = r.A.Unit,
                StrokeA0 = r.A.Display(r.A.Min), StrokeA1 = r.A.Display(r.A.Max),
                MinClearance = r.MinC,
                Worst = pairByKey.TryGetValue(r.WorstKey, out var w) ? w : group.First(),
            };
            if (r.SameAxis)
            {
                pp.AxisB = r.A.Name + "（同じ軸）";
                pp.UnitB = r.A.Unit;
                pp.StrokeB0 = pp.StrokeA0;
                pp.StrokeB1 = pp.StrokeA1;
            }
            else if (r.B != null)
            {
                pp.AxisB = r.B.Name;
                pp.UnitB = r.B.Unit;
                pp.StrokeB0 = r.B.Display(r.B.Min);
                pp.StrokeB1 = r.B.Display(r.B.Max);
            }
            var grid = r.Grid;
            int na = grid.GetLength(0), nb = grid.GetLength(1);
            var margin = Margin;
            byte State(int i, int j) => (grid[i, j] < 0f) ? (byte)2 : (grid[i, j] < margin) ? (byte)1 : (byte)0;
            // 当たる所があれば当たる所だけ、無ければ近づく所を、つながりごとの四角にする
            var level = (pp.MinClearance < 0f) ? (byte)2 : (byte)1;
            var seen = new bool[na, nb];
            var stack = new Stack<(int, int)>();
            for (var i = 0; i < na; i++)
            {
                for (var j = 0; j < nb; j++)
                {
                    if (seen[i, j] || (State(i, j) < level))
                    {
                        continue;
                    }
                    int i0 = i, i1 = i, j0 = j, j1 = j;
                    stack.Push((i, j));
                    seen[i, j] = true;
                    while (stack.Count > 0)
                    {
                        var (x, y) = stack.Pop();
                        i0 = Math.Min(i0, x); i1 = Math.Max(i1, x);
                        j0 = Math.Min(j0, y); j1 = Math.Max(j1, y);
                        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                        {
                            int nx = x + dx, ny = y + dy;
                            if ((nx >= 0) && (nx < na) && (ny >= 0) && (ny < nb) && !seen[nx, ny] && (State(nx, ny) >= level))
                            {
                                seen[nx, ny] = true;
                                stack.Push((nx, ny));
                            }
                        }
                    }
                    var rg = new RangeRegion { Kind = (level == 2) ? Severity.Interference : Severity.Warning };
                    (rg.A0, rg.A1) = Span(r.A, i0, i1);
                    if (r.SameAxis)
                    {
                        // 同じ軸で動く（同期ユニットなど）：B も同じ値
                        (rg.B0, rg.B1) = (rg.A0, rg.A1);
                    }
                    else if (r.B != null)
                    {
                        (rg.B0, rg.B1) = Span(r.B, j0, j1);
                    }
                    pp.Regions.Add(rg);
                }
            }
            return pp;
        }

        /// <summary>格子の i0〜i1 の範囲を、刻みの半分だけ広げて（ストロークの中に収め）表の単位で返す</summary>
        private static (float, float) Span(AxisInfo ax, int i0, int i1)
        {
            var v = ax.Values;
            var half = (v.Length > 1) ? (v[1] - v[0]) * 0.5f : 0f;
            var a = Mathf.Max(ax.Min, v[i0] - half);
            var b = Mathf.Min(ax.Max, v[i1] + half);
            float da = ax.Display(a), db = ax.Display(b);
            return (Mathf.Min(da, db), Mathf.Max(da, db));
        }

        private static void ToWorld(Vector3[] src, Matrix4x4 m, Vector3[] dst)
        {
            for (var i = 0; i < src.Length; i++)
            {
                dst[i] = m.MultiplyPoint3x4(src[i]);
            }
        }

        #region 表（ユニットの組ごとにまとめた 1 周の結果）
        /// <summary>1 周で干渉・警告になったリンクの組のまとめ</summary>
        public class CycleSummary
        {
            public Link A, B;
            public Severity Kind;
            /// <summary>区間の数・合計の長さ [ms]・最初の区間の始まり [ms]</summary>
            public int Count;
            public float TotalMs, FirstStart;
            public float MinClearance = float.PositiveInfinity, TimeOfMin;
            public Pair Worst;
        }

        /// <summary>1 周の結果を、リンクの組・種類ごとにまとめる（干渉 → 警告、近い順）</summary>
        public List<CycleSummary> SummarizeCycle()
        {
            var list = new List<CycleSummary>();
            foreach (var g in linkIntervals.GroupBy(d => (d.A, d.B, d.Kind)))
            {
                var s = new CycleSummary { A = g.Key.A, B = g.Key.B, Kind = g.Key.Kind, FirstStart = float.PositiveInfinity };
                foreach (var iv in g)
                {
                    s.Count++;
                    s.TotalMs += iv.End - iv.Start;
                    s.FirstStart = Mathf.Min(s.FirstStart, iv.Start);
                    if (iv.MinClearance < s.MinClearance)
                    {
                        s.MinClearance = iv.MinClearance;
                        s.TimeOfMin = iv.TimeOfMin;
                        s.Worst = iv.Worst;
                    }
                }
                list.Add(s);
            }
            // 干渉が警告にも出る組は、警告の行を省く（同じ組が 2 行にならないように）
            var hitPairs = new HashSet<(Link, Link)>(list.Where(d => d.Kind == Severity.Interference).Select(d => (d.A, d.B)));
            list.RemoveAll(d => (d.Kind == Severity.Warning) && hitPairs.Contains((d.A, d.B)));
            return list.OrderBy(d => d.Kind == Severity.Interference ? 0 : 1).ThenBy(d => d.MinClearance).ToList();
        }
        #endregion

        #region CSV に書き出す
        /// <summary>範囲を「a〜b 単位」で</summary>
        public static string RangeText(float a, float b, string unit) => float.IsNaN(a) ? "-" : $"{a:0.#}〜{b:0.#} {unit}";

        /// <summary>
        /// 結果を CSV に書き出す（StreamingAssets/Datas。Excel で開けるよう BOM 付きの UTF-8）。書いたフォルダを返す
        /// </summary>
        public string ExportCsv()
        {
            if (!IsReady)
            {
                return null;
            }
            var dir = System.IO.Path.Combine(Application.streamingAssetsPath, "Datas");
            var enc = new System.Text.UTF8Encoding(true);
            static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
            string Mm(float v) => (v < 0f) ? "めり込み" : (v * 1000f).ToString("0.00");

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("種類,ユニットA,ユニットB,区間の数,合計[ms],最初の始まり[ms],最小クリアランス[mm],最小の時刻[ms],部品A,部品B");
            foreach (var s in SummarizeCycle())
            {
                sb.AppendLine(string.Join(",", Q(s.Kind == Severity.Interference ? "干渉" : "警告"), Q(s.A.Name), Q(s.B.Name), s.Count, s.TotalMs.ToString("0"),
                    s.FirstStart.ToString("0"), Mm(s.MinClearance), s.TimeOfMin.ToString("0"), Q(s.Worst?.A.Shape.Name), Q(s.Worst?.B.Shape.Name)));
            }
            var cyclePath = System.IO.Path.Combine(dir, "InterferenceCycle.csv");
            System.IO.File.WriteAllText(cyclePath, sb.ToString(), enc);

            sb.Clear();
            sb.AppendLine("動作範囲で,ユニットA,軸A,Aの範囲(から),Aの範囲(まで),Aの単位,ユニットB,軸B,Bの範囲(から),Bの範囲(まで),Bの単位,最小クリアランス[mm],1周の結果,Aのストローク,Bのストローク,部品A,部品B");
            foreach (var p in potentials)
            {
                foreach (var r in p.Regions)
                {
                    sb.AppendLine(string.Join(",", Q(r.Kind == Severity.Interference ? "当たる" : "近づく"),
                        Q(p.A.Name), Q(p.AxisA), r.A0.ToString("0.#"), r.A1.ToString("0.#"), Q(p.UnitA),
                        Q(p.B.Name), Q(p.AxisB), p.HasB ? r.B0.ToString("0.#") : "", p.HasB ? r.B1.ToString("0.#") : "", Q(p.UnitB),
                        Mm(p.MinClearance), Q(p.HitInCycle ? "干渉" : p.WarnInCycle ? "警告" : "なし"),
                        Q(RangeText(p.StrokeA0, p.StrokeA1, p.UnitA)), Q(p.HasB ? RangeText(p.StrokeB0, p.StrokeB1, p.UnitB) : "-"),
                        Q(p.Worst?.A.Shape.Name), Q(p.Worst?.B.Shape.Name)));
                }
            }
            var potPath = System.IO.Path.Combine(dir, "InterferencePotential.csv");
            System.IO.File.WriteAllText(potPath, sb.ToString(), enc);
            Debug.Log($"{Tag} CSV を書き出しました：{cyclePath}・{potPath}");
            return dir;
        }
        #endregion
    }
}
