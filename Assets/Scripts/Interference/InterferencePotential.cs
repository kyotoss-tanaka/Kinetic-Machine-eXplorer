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
    /// - 時間割の軸で動くロボット（X・Y・Z）は、一番大きく動く軸を自分の軸に、残りを載っている先の軸と同じ扱いで端・真ん中・端の組み合わせで動かす。
    /// - 調べない組：同じユニット・すぐ上に載っている組・1 周ずっと重なっている組（取付）・6 軸の多関節ロボット・片方がもう片方の載っている先の軸で動く組。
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
            /// <summary>当たった時の載っている先の軸の位置の範囲（表に出す。"A：" "B：" を付けた名前・表の単位）</summary>
            public readonly List<(string Name, float Lo, float Hi, string Unit)> Ancestors = new();
            /// <summary>この範囲で一番深く当たった時の載っている先の軸の値（軸の単位。行を押した時に置く）</summary>
            public float[] PreviewAncA, PreviewAncB;
            /// <summary>載っている先の軸の位置の文字（表の列）</summary>
            public string AncestorText => (Ancestors.Count == 0) ? "-" : string.Join("・", Ancestors.Select(a => RangeText(a.Lo, a.Hi, a.Unit).Insert(0, a.Name + " ")));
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

        /// <summary>
        /// リンク → 自分の軸のほかに、載っている先の軸と同じ扱いで動かす軸（ロボットの目標の残りの軸）。
        /// 1 周の代表ではなく、範囲の端・真ん中・端の組み合わせで調べる
        /// </summary>
        private readonly Dictionary<Link, List<ValueAxis>> linkExtra = new();

        private void SetLinkAxis(Transform body, ValueAxis axis, List<ValueAxis> extra = null)
        {
            var l = links.Find(d => d.Body == body);
            if ((l != null) && !linkAxis.ContainsKey(l))
            {
                linkAxis[l] = axis;
                if ((extra != null) && (extra.Count > 0))
                {
                    linkExtra[l] = extra;
                }
            }
        }

        /// <summary>
        /// 載っている先の軸の組み合わせに、追加の軸（ロボットの目標の残りの軸）の端・真ん中・端の組み合わせを足す。
        /// 多い時は、載っている先の軸の代表を間引く
        /// </summary>
        private static List<float[]> WithExtra(List<float[]> baseCfg, List<ValueAxis> extra)
        {
            if ((extra == null) || (extra.Count == 0))
            {
                return baseCfg;
            }
            var combos = new List<float[]> { Array.Empty<float>() };
            foreach (var e in extra)
            {
                var vals = (e.Max - e.Min > 1e-6f) ? new[] { e.Min, (e.Min + e.Max) * 0.5f, e.Max } : new[] { e.Min };
                combos = combos.SelectMany(c => vals.Select(v => c.Append(v).ToArray())).ToList();
            }
            var maxBase = Math.Max(1, RangeMaxConfigs * 3 / combos.Count);
            var b = baseCfg;
            if (b.Count > maxBase)
            {
                b = Enumerable.Range(0, maxBase).Select(i => baseCfg[(int)((long)i * (baseCfg.Count - 1) / Math.Max(1, maxBase - 1))]).ToList();
            }
            return b.SelectMany(x => combos.Select(c => x.Concat(c).ToArray())).ToList();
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
            if (cacheOnly && (toScan.Count > 0))
            {
                // 起動時に前の結果だけで出す時：動作範囲で前の結果に無い組がある
                cacheMiss = $"動作範囲 {toScan.Count} 組";
                yield break;
            }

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
                // ロボットの目標の残りの軸は、載っている先の軸の後ろに並べる（AncestorAxes と同じ並び）
                if (linkExtra.TryGetValue(l, out var extra))
                {
                    var add = extra.Where(e => (e != ax) && !ls.Ancestors.Contains(e)).ToList();
                    ls.Ancestors.AddRange(add);
                    ls.Configs = WithExtra(ls.Configs, add);
                }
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
                    return new RangeResult { Skip = true };     // どちらも軸が無い（6 軸ロボット・動かない物どうし）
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
            var kaN = sa.Configs.Count;
            var kbN = (sb == null) ? 1 : sb.Configs.Count;
            var gridK = new int[na, nb];
            for (var i = 0; i < na; i++)
            {
                for (var j = 0; j < nb; j++)
                {
                    gridK[i, j] = -1;
                }
            }
            static AxisInfo AncInfo(ValueAxis ax) => new() { Name = ax.Name, Unit = ax.Unit, Rotary = ax.Rotary };
            var res = new RangeResult
            {
                SigA = la.Sig, A = Info(sa), B = ((sb != null) && !sameAxis) ? Info(sb) : null, SameAxis = sameAxis, Grid = grid,
                GridK = gridK, KbN = kbN,
                AncA = sa.Ancestors.Select(AncInfo).ToArray(), ConfA = sa.Configs.ToArray(),
                AncB = ((sb != null) && !sameAxis) ? sb.Ancestors.Select(AncInfo).ToArray() : Array.Empty<AxisInfo>(),
                ConfB = ((sb != null) && !sameAxis) ? sb.Configs.ToArray() : Array.Empty<float[]>(),
            };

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
            var rp = (sb == null) ? restPose[lb] : default;

            // A の値 i ごとに別のスレッドで調べる（重い組が 1 本のスレッドに残って全体を待たせないように）。
            // 部品をワールドに置いた点・中心・箱は、スレッドごとの入れ物に持つ
            var gate = new object();
            System.Threading.Tasks.Parallel.For(0, na, () => new ScanCtx(partsA, partsB), (i, loopState, x) =>
            {
                for (var ka = 0; ka < kaN; ka++)
                {
                    var mAk = sa.M[ka, i];
                    var wcA = mAk.MultiplyPoint3x4(boundA.c);
                    var wrA = boundA.r * sa.S[ka, i];
                    for (var j = 0; j < nb; j++)
                    {
                        var g = grid[i, j];
                        var gk = gridK[i, j];
                        for (var kb = 0; (kb < kbN) && (g >= 0f); kb++)
                        {
                            Matrix4x4 mB;
                            float sB;
                            int keyK, keyJ;
                            if (sb == null)
                            {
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
                            x.PlaceA(ka, i, sa.M[ka, i], sa.S[ka, i]);
                            x.PlaceB(keyK, keyJ, mB, sB);
                            foreach (var (a, b, pr) in pairsAB)
                            {
                                var (c1, r1, box1) = x.Ca[a];
                                var (c2, r2, box2) = x.Cb[b];
                                if ((c1 - c2).magnitude - r1 - r2 >= rec)
                                {
                                    continue;
                                }
                                // 箱どうしの距離（凸包は箱の中なので、凸包どうしの距離はこれ以上）。細長い部品は球より箱の方がよく振り落とせる
                                if (BoxGap(box1, box2) >= rec)
                                {
                                    continue;
                                }
                                if (x.DoneA.Add(a))
                                {
                                    ToWorld(a.Shape.Verts, x.MA, x.Wa[a]);
                                }
                                if (x.DoneB.Add(b))
                                {
                                    ToWorld(b.Shape.Verts, x.MB, x.Wb[b]);
                                }
                                var dir = pr.Dir;
                                var c = InterferenceMath.Distance(x.Wa[a], x.Wb[b], ref dir, out _, out _);
                                if (c < x.MinC)
                                {
                                    x.MinC = c;
                                    x.WorstKey = pr.Key;
                                }
                                if (c < g)
                                {
                                    g = c;
                                    gk = ka * kbN + kb;
                                }
                                if (c < 0f)
                                {
                                    break;
                                }
                            }
                        }
                        grid[i, j] = g;
                        gridK[i, j] = gk;
                    }
                }
                return x;
            }, x =>
            {
                lock (gate)
                {
                    if (x.MinC < res.MinC)
                    {
                        res.MinC = x.MinC;
                        res.WorstKey = x.WorstKey;
                    }
                }
            });
            return res;
        }

        /// <summary>動作範囲の格子を調べる 1 本のスレッドの入れ物（部品をワールドに置いた点・中心・箱。同じ姿勢の間は使い回す）</summary>
        private sealed class ScanCtx
        {
            public readonly Dictionary<Part, Vector3[]> Wa = new();
            public readonly Dictionary<Part, Vector3[]> Wb = new();
            public readonly Dictionary<Part, (Vector3 c, float r, Bounds box)> Ca = new();
            public readonly Dictionary<Part, (Vector3 c, float r, Bounds box)> Cb = new();
            public readonly HashSet<Part> DoneA = new();
            public readonly HashSet<Part> DoneB = new();
            public Matrix4x4 MA, MB;
            public float MinC = float.PositiveInfinity;
            public ulong WorstKey;
            private readonly List<Part> partsA, partsB;
            private int curKa = -1, curIa = -1, curKb = -2, curJb = -2;

            public ScanCtx(List<Part> a, List<Part> b)
            {
                partsA = a;
                partsB = b;
                foreach (var p in a)
                {
                    Wa[p] = new Vector3[p.Shape.Verts.Length];
                }
                foreach (var p in b)
                {
                    Wb[p] = new Vector3[p.Shape.Verts.Length];
                }
            }

            public void PlaceA(int k, int i, Matrix4x4 m, float s)
            {
                if ((curKa == k) && (curIa == i))
                {
                    return;
                }
                curKa = k;
                curIa = i;
                DoneA.Clear();
                MA = m;
                foreach (var p in partsA)
                {
                    Ca[p] = (m.MultiplyPoint3x4(p.Shape.Center), p.Shape.Radius * s, WorldBox(p.Shape.Corners, m));
                }
            }

            public void PlaceB(int k, int j, Matrix4x4 m, float s)
            {
                if ((curKb == k) && (curJb == j))
                {
                    return;
                }
                curKb = k;
                curJb = j;
                DoneB.Clear();
                MB = m;
                foreach (var p in partsB)
                {
                    Cb[p] = (m.MultiplyPoint3x4(p.Shape.Center), p.Shape.Radius * s, WorldBox(p.Shape.Corners, m));
                }
            }
        }

        /// <summary>凸包の箱の隅（リンクの座標）をワールドにして包む箱</summary>
        private static Bounds WorldBox(Vector3[] corners, Matrix4x4 m)
        {
            if ((corners == null) || (corners.Length == 0))
            {
                return new Bounds(m.MultiplyPoint3x4(Vector3.zero), Vector3.one * 1e6f);
            }
            var b = new Bounds(m.MultiplyPoint3x4(corners[0]), Vector3.zero);
            for (var i = 1; i < corners.Length; i++)
            {
                b.Encapsulate(m.MultiplyPoint3x4(corners[i]));
            }
            return b;
        }

        /// <summary>2 つの箱のすき間（重なっていれば 0）</summary>
        private static float BoxGap(Bounds a, Bounds b)
        {
            var dx = Mathf.Max(0f, Mathf.Max(a.min.x - b.max.x, b.min.x - a.max.x));
            var dy = Mathf.Max(0f, Mathf.Max(a.min.y - b.max.y, b.min.y - a.max.y));
            var dz = Mathf.Max(0f, Mathf.Max(a.min.z - b.max.z, b.min.z - a.max.z));
            return Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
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
                    var cells = new List<(int, int)>();
                    while (stack.Count > 0)
                    {
                        var (x, y) = stack.Pop();
                        cells.Add((x, y));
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
                    AddAncestors(r, rg, cells);
                    pp.Regions.Add(rg);
                }
            }
            return pp;
        }

        /// <summary>
        /// 範囲のマスで当たっていた時の載っている先の軸の位置の範囲と、一番深く当たった時の値（行を押した時に置く）を出す
        /// </summary>
        private static void AddAncestors(RangeResult r, RangeRegion rg, List<(int i, int j)> cells)
        {
            if ((r.GridK == null) || ((r.AncA.Length == 0) && (r.AncB.Length == 0)))
            {
                return;
            }
            var kbN = Math.Max(1, r.KbN);
            var lo = new float[r.AncA.Length + r.AncB.Length];
            var hi = new float[lo.Length];
            for (var m = 0; m < lo.Length; m++)
            {
                lo[m] = float.PositiveInfinity;
                hi[m] = float.NegativeInfinity;
            }
            var worst = float.PositiveInfinity;
            var worstK = -1;
            foreach (var (i, j) in cells)
            {
                var k = r.GridK[i, j];
                if (k < 0)
                {
                    continue;
                }
                int ka = k / kbN, kb = k % kbN;
                for (var m = 0; m < r.AncA.Length; m++)
                {
                    if ((ka < r.ConfA.Length) && (m < r.ConfA[ka].Length))
                    {
                        var v = r.ConfA[ka][m];
                        lo[m] = Mathf.Min(lo[m], v);
                        hi[m] = Mathf.Max(hi[m], v);
                    }
                }
                for (var m = 0; m < r.AncB.Length; m++)
                {
                    if ((kb < r.ConfB.Length) && (m < r.ConfB[kb].Length))
                    {
                        var v = r.ConfB[kb][m];
                        lo[r.AncA.Length + m] = Mathf.Min(lo[r.AncA.Length + m], v);
                        hi[r.AncA.Length + m] = Mathf.Max(hi[r.AncA.Length + m], v);
                    }
                }
                if (r.Grid[i, j] < worst)
                {
                    worst = r.Grid[i, j];
                    worstK = k;
                }
            }
            for (var m = 0; m < lo.Length; m++)
            {
                if (float.IsInfinity(lo[m]))
                {
                    continue;
                }
                var ax = (m < r.AncA.Length) ? r.AncA[m] : r.AncB[m - r.AncA.Length];
                var side = (m < r.AncA.Length) ? "A：" : "B：";
                float d0 = ax.Display(lo[m]), d1 = ax.Display(hi[m]);
                rg.Ancestors.Add((side + ax.Name, Mathf.Min(d0, d1), Mathf.Max(d0, d1), ax.Unit));
            }
            if (worstK >= 0)
            {
                int ka = worstK / kbN, kb = worstK % kbN;
                rg.PreviewAncA = (ka < r.ConfA.Length) ? r.ConfA[ka] : null;
                rg.PreviewAncB = (kb < r.ConfB.Length) ? r.ConfB[kb] : null;
            }
        }

        /// <summary>
        /// リンクを動かす軸の、載っている先の軸（根元から順ではなく、すぐ上から順。動作範囲の計算と同じ並び）
        /// </summary>
        private List<ValueAxis> AncestorAxes(Link l, ValueAxis ax)
        {
            var list = new List<ValueAxis>();
            var byBody = links.ToDictionary(d => d.Body, d => d);
            for (var p = l.Body.parent; p != null; p = p.parent)
            {
                if (byBody.TryGetValue(p, out var up) && linkAxis.TryGetValue(up, out var upAx) && (upAx != ax) && !list.Contains(upAx))
                {
                    list.Add(upAx);
                }
            }
            if (linkExtra.TryGetValue(l, out var extra))
            {
                list.AddRange(extra.Where(e => (e != ax) && !list.Contains(e)));
            }
            return list;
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
