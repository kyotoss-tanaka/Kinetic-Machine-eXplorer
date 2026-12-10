// KMX 干渉チェックの計算（凸包・凸包どうしの距離）。物理エンジンは使わない
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KMX.Interference
{
    public enum Severity { Warning, Interference }

    /// <summary>警告・干渉の区間（時刻は全体の 1 周の中の ms。End が 1 周を超える時は、1 周の終わりをまたいでいる）</summary>
    public struct Interval
    {
        public int Pair;
        public Severity Kind;
        public float Start, End;
        /// <summary>区間の中の最小クリアランス（めり込んでいる時は 0 未満。深さは求めていないので -0.0001 を入れる）</summary>
        public float MinClearance;
        public float TimeOfMin;
    }

    public static class InterferenceMath
    {
        /// <summary>めり込んでいる時に返すクリアランス（深さは求めない）</summary>
        public const float Penetrating = -1e-4f;

        /// <summary>2 点 (t0, c0)・(t1, c1) を直線で結んだ時に、値が th になる時刻</summary>
        public static float Cross(float t0, float t1, float c0, float c1, float th) =>
            Mathf.Approximately(c0, c1) ? t1 : t0 + (t1 - t0) * (c0 - th) / (c0 - c1);

        #region 方向（正二十面体を 1 回分けた 42 方向）
        private static Vector3[] directions;

        /// <summary>球の上にほぼ均等に並んだ 42 方向（向きの逆も入っている）</summary>
        public static Vector3[] Directions
        {
            get
            {
                if (directions != null)
                {
                    return directions;
                }
                var g = (1f + Mathf.Sqrt(5f)) * 0.5f;
                var ico = new List<Vector3>
                {
                    new(-1, g, 0), new(1, g, 0), new(-1, -g, 0), new(1, -g, 0),
                    new(0, -1, g), new(0, 1, g), new(0, -1, -g), new(0, 1, -g),
                    new(g, 0, -1), new(g, 0, 1), new(-g, 0, -1), new(-g, 0, 1),
                };
                var list = new List<Vector3>();
                foreach (var v in ico)
                {
                    list.Add(v.normalized);
                }
                var edge = 2f;
                for (var i = 0; i < ico.Count; i++)
                {
                    for (var j = i + 1; j < ico.Count; j++)
                    {
                        if (Mathf.Abs((ico[i] - ico[j]).magnitude - edge) < 1e-3f)
                        {
                            list.Add((ico[i] + ico[j]).normalized);
                        }
                    }
                }
                directions = list.ToArray();
                return directions;
            }
        }
        #endregion

        #region 凸包（点が少ない時の、点を 1 つずつ足していく作り方）
        /// <summary>
        /// 点の凸包の頂点と三角形（外向き）。平たくて体積が無い時は false（頂点だけ返す）
        /// </summary>
        public static bool BuildHull(IList<Vector3> input, out Vector3[] verts, out int[] tris)
        {
            // 重なった点を除く
            var size = 0f;
            var lo = Vector3.positiveInfinity;
            var hi = Vector3.negativeInfinity;
            foreach (var p in input)
            {
                lo = Vector3.Min(lo, p);
                hi = Vector3.Max(hi, p);
            }
            size = (input.Count > 0) ? (hi - lo).magnitude : 0f;
            var eps = Mathf.Max(size * 1e-5f, 1e-9f);
            var pts = new List<Vector3>();
            foreach (var p in input)
            {
                var dup = false;
                foreach (var q in pts)
                {
                    if ((p - q).sqrMagnitude <= eps * eps)
                    {
                        dup = true;
                        break;
                    }
                }
                if (!dup)
                {
                    pts.Add(p);
                }
            }
            verts = pts.ToArray();
            tris = null;
            if (pts.Count < 4)
            {
                return false;
            }
            // 最初の四面体
            int i0 = 0, i1 = -1, i2 = -1, i3 = -1;
            for (var i = 1; i < pts.Count; i++)
            {
                if (pts[i].x < pts[i0].x)
                {
                    i0 = i;
                }
            }
            var best = 0f;
            for (var i = 0; i < pts.Count; i++)
            {
                var d = (pts[i] - pts[i0]).sqrMagnitude;
                if (d > best)
                {
                    best = d;
                    i1 = i;
                }
            }
            if (i1 < 0)
            {
                return false;
            }
            best = 0f;
            var line = (pts[i1] - pts[i0]).normalized;
            for (var i = 0; i < pts.Count; i++)
            {
                var v = pts[i] - pts[i0];
                var d = (v - line * Vector3.Dot(v, line)).sqrMagnitude;
                if (d > best)
                {
                    best = d;
                    i2 = i;
                }
            }
            if ((i2 < 0) || (best <= eps * eps))
            {
                return false;
            }
            var n0 = Vector3.Cross(pts[i1] - pts[i0], pts[i2] - pts[i0]).normalized;
            best = 0f;
            for (var i = 0; i < pts.Count; i++)
            {
                var d = Mathf.Abs(Vector3.Dot(pts[i] - pts[i0], n0));
                if (d > best)
                {
                    best = d;
                    i3 = i;
                }
            }
            if ((i3 < 0) || (best <= eps))
            {
                return false;
            }
            var inner = (pts[i0] + pts[i1] + pts[i2] + pts[i3]) * 0.25f;
            var faces = new List<(int a, int b, int c, Vector3 n, float d)>();
            void AddFace(int a, int b, int c)
            {
                var n = Vector3.Cross(pts[b] - pts[a], pts[c] - pts[a]);
                if (n.sqrMagnitude < 1e-30f)
                {
                    return;
                }
                n.Normalize();
                if (Vector3.Dot(n, inner - pts[a]) > 0f)
                {
                    (b, c) = (c, b);
                    n = -n;
                }
                faces.Add((a, b, c, n, Vector3.Dot(n, pts[a])));
            }
            AddFace(i0, i1, i2);
            AddFace(i0, i1, i3);
            AddFace(i0, i2, i3);
            AddFace(i1, i2, i3);
            for (var p = 0; p < pts.Count; p++)
            {
                if ((p == i0) || (p == i1) || (p == i2) || (p == i3))
                {
                    continue;
                }
                var visible = new List<int>();
                for (var f = 0; f < faces.Count; f++)
                {
                    if (Vector3.Dot(faces[f].n, pts[p]) - faces[f].d > eps)
                    {
                        visible.Add(f);
                    }
                }
                if (visible.Count == 0)
                {
                    continue;
                }
                // 見える面の縁のうち、隣が見えない面の物（地平線）
                var vis = new HashSet<int>(visible);
                var edgeOwner = new Dictionary<(int, int), int>();
                for (var f = 0; f < faces.Count; f++)
                {
                    var fc = faces[f];
                    edgeOwner[(fc.a, fc.b)] = f;
                    edgeOwner[(fc.b, fc.c)] = f;
                    edgeOwner[(fc.c, fc.a)] = f;
                }
                var horizon = new List<(int, int)>();
                foreach (var f in visible)
                {
                    var fc = faces[f];
                    foreach (var e in new[] { (fc.a, fc.b), (fc.b, fc.c), (fc.c, fc.a) })
                    {
                        if (!edgeOwner.TryGetValue((e.Item2, e.Item1), out var other) || !vis.Contains(other))
                        {
                            horizon.Add(e);
                        }
                    }
                }
                visible.Sort();
                for (var k = visible.Count - 1; k >= 0; k--)
                {
                    faces.RemoveAt(visible[k]);
                }
                foreach (var e in horizon)
                {
                    AddFace(e.Item1, e.Item2, p);
                }
            }
            // 使った頂点だけにする
            var map = new Dictionary<int, int>();
            var outVerts = new List<Vector3>();
            var outTris = new List<int>();
            foreach (var f in faces)
            {
                foreach (var idx in new[] { f.a, f.b, f.c })
                {
                    if (!map.TryGetValue(idx, out var m))
                    {
                        m = outVerts.Count;
                        map[idx] = m;
                        outVerts.Add(pts[idx]);
                    }
                    outTris.Add(m);
                }
            }
            verts = outVerts.ToArray();
            tris = outTris.ToArray();
            return true;
        }
        #endregion

        #region 凸包どうしの距離（GJK）
        private static Vector3 Support(Vector3[] pts, Vector3 d)
        {
            var best = 0;
            var bd = Vector3.Dot(pts[0], d);
            for (var i = 1; i < pts.Length; i++)
            {
                var v = Vector3.Dot(pts[i], d);
                if (v > bd)
                {
                    bd = v;
                    best = i;
                }
            }
            return pts[best];
        }

        // Distance の作業用（スレッドごと）
        [ThreadStatic] private static Vector3[] tsWa, tsWb, tsW, tsT1, tsT2, tsT3;
        [ThreadStatic] private static float[] tsBary;
        private static readonly (int, int, int, int)[] TetraFaces = { (0, 1, 2, 3), (0, 1, 3, 2), (0, 2, 3, 1), (1, 2, 3, 0) };

        /// <summary>
        /// 2 つの点の集まりの凸包どうしの最短距離（重なっていれば Penetrating）。
        /// dir は前回の向き（同じ組を続けて計算する時に渡すと、早く終わる）。onA・onB は最近接点
        /// </summary>
        public static float Distance(Vector3[] A, Vector3[] B, ref Vector3 dir, out Vector3 onA, out Vector3 onB)
        {
            // 作業用の配列はスレッドごとに使い回す（1 回の計算で何百万回も呼ぶので、毎回作るとゴミが多い。別スレッドから並べて呼ぶ）
            var wa = tsWa ??= new Vector3[4];
            var wb = tsWb ??= new Vector3[4];
            var w = tsW ??= new Vector3[4];
            var n = 0;
            var d = (dir.sqrMagnitude > 1e-20f) ? dir : (A[0] - B[0]);
            if (d.sqrMagnitude < 1e-20f)
            {
                d = Vector3.right;
            }
            // 最初の点
            var sa = Support(A, -d);
            var sb = Support(B, d);
            wa[0] = sa;
            wb[0] = sb;
            w[0] = sa - sb;
            n = 1;
            var v = w[0];
            var bary = tsBary ??= new float[4];
            bary[0] = 1f;
            for (var iter = 0; iter < 64; iter++)
            {
                var vv = v.sqrMagnitude;
                if (vv < 1e-14f)
                {
                    break;
                }
                sa = Support(A, -v);
                sb = Support(B, v);
                var p = sa - sb;
                // これ以上近づけない
                if (vv - Vector3.Dot(v, p) <= 1e-6f * vv + 1e-12f)
                {
                    break;
                }
                var dupl = false;
                for (var k = 0; k < n; k++)
                {
                    if ((w[k] - p).sqrMagnitude < 1e-14f)
                    {
                        dupl = true;
                        break;
                    }
                }
                if (dupl)
                {
                    break;
                }
                wa[n] = sa;
                wb[n] = sb;
                w[n] = p;
                n++;
                if (!Closest(w, wa, wb, ref n, bary, out v))
                {
                    // 原点を囲んだ＝重なっている
                    dir = (dir.sqrMagnitude > 1e-20f) ? dir : Vector3.right;
                    onA = sa;
                    onB = sb;
                    return Penetrating;
                }
            }
            onA = Vector3.zero;
            onB = Vector3.zero;
            for (var k = 0; k < n; k++)
            {
                onA += wa[k] * bary[k];
                onB += wb[k] * bary[k];
            }
            var dist = v.magnitude;
            if (dist < 1e-7f)
            {
                return Penetrating;
            }
            dir = v;
            return dist;
        }

        /// <summary>
        /// 単体（点・線分・三角形・四面体）の、原点に一番近い点 v と、その重み。使わない頂点は除いて詰める。
        /// 四面体が原点を囲んでいれば false
        /// </summary>
        private static bool Closest(Vector3[] w, Vector3[] wa, Vector3[] wb, ref int n, float[] bary, out Vector3 v)
        {
            switch (n)
            {
                case 1:
                    bary[0] = 1f;
                    v = w[0];
                    return true;
                case 2:
                    {
                        var ab = w[1] - w[0];
                        var t = Mathf.Clamp01(Vector3.Dot(-w[0], ab) / Mathf.Max(ab.sqrMagnitude, 1e-30f));
                        if (t <= 0f)
                        {
                            Keep(w, wa, wb, ref n, 1);
                            bary[0] = 1f;
                            v = w[0];
                        }
                        else if (t >= 1f)
                        {
                            Keep(w, wa, wb, ref n, 2);
                            bary[0] = 1f;
                            v = w[0];
                        }
                        else
                        {
                            bary[0] = 1f - t;
                            bary[1] = t;
                            v = w[0] + ab * t;
                        }
                        return true;
                    }
                case 3:
                    v = Triangle(w[0], w[1], w[2], out var mask, out var u0, out var u1, out var u2);
                    Apply(w, wa, wb, ref n, mask, bary, u0, u1, u2);
                    return true;
                default:
                    {
                        // 四面体：原点が外にある面のうち、一番近い面
                        var faces = TetraFaces;
                        var bestD = float.PositiveInfinity;
                        var found = false;
                        Vector3 bestV = Vector3.zero;
                        int bestMask = 0, fa = 0, fb = 0, fc = 0;
                        float b0 = 0, b1 = 0, b2 = 0;
                        // つぶれた四面体（4 点がほぼ同じ平面）は囲めないので、全部の面を見る
                        var scale = Mathf.Max((w[1] - w[0]).sqrMagnitude, (w[2] - w[0]).sqrMagnitude, (w[3] - w[0]).sqrMagnitude);
                        var vol = Mathf.Abs(Vector3.Dot(Vector3.Cross(w[1] - w[0], w[2] - w[0]), w[3] - w[0]));
                        var flat = vol <= 1e-6f * scale * Mathf.Sqrt(scale);
                        foreach (var (a, b, c, o) in faces)
                        {
                            var nrm = Vector3.Cross(w[b] - w[a], w[c] - w[a]);
                            var sideO = Vector3.Dot(nrm, w[o] - w[a]);
                            var side0 = Vector3.Dot(nrm, -w[a]);
                            if (!flat && (sideO * side0 >= 0f))
                            {
                                // 原点は 4 つ目の頂点と同じ側（この面の内側）
                                continue;
                            }
                            found = true;
                            var p = Triangle(w[a], w[b], w[c], out var m, out var x0, out var x1, out var x2);
                            var dd = p.sqrMagnitude;
                            if (dd < bestD)
                            {
                                bestD = dd;
                                bestV = p;
                                bestMask = m;
                                fa = a;
                                fb = b;
                                fc = c;
                                b0 = x0;
                                b1 = x1;
                                b2 = x2;
                            }
                        }
                        if (!found)
                        {
                            v = Vector3.zero;
                            return false;
                        }
                        // その面の 3 点に詰めてから、使う頂点だけにする
                        var tw = tsT1 ??= new Vector3[3];
                        var ta = tsT2 ??= new Vector3[3];
                        var tb = tsT3 ??= new Vector3[3];
                        tw[0] = w[fa]; tw[1] = w[fb]; tw[2] = w[fc];
                        ta[0] = wa[fa]; ta[1] = wa[fb]; ta[2] = wa[fc];
                        tb[0] = wb[fa]; tb[1] = wb[fb]; tb[2] = wb[fc];
                        for (var k = 0; k < 3; k++)
                        {
                            w[k] = tw[k];
                            wa[k] = ta[k];
                            wb[k] = tb[k];
                        }
                        n = 3;
                        Apply(w, wa, wb, ref n, bestMask, bary, b0, b1, b2);
                        v = bestV;
                        return true;
                    }
            }
        }

        private static void Keep(Vector3[] w, Vector3[] wa, Vector3[] wb, ref int n, int mask)
        {
            var m = 0;
            for (var k = 0; k < n; k++)
            {
                if ((mask & (1 << k)) != 0)
                {
                    w[m] = w[k];
                    wa[m] = wa[k];
                    wb[m] = wb[k];
                    m++;
                }
            }
            n = m;
        }

        private static void Apply(Vector3[] w, Vector3[] wa, Vector3[] wb, ref int n, int mask, float[] bary, float u0, float u1, float u2)
        {
            var m = 0;
            for (var k = 0; k < 3; k++)
            {
                if ((mask & (1 << k)) != 0)
                {
                    w[m] = w[k];
                    wa[m] = wa[k];
                    wb[m] = wb[k];
                    bary[m] = (k == 0) ? u0 : ((k == 1) ? u1 : u2);
                    m++;
                }
            }
            n = m;
        }

        /// <summary>三角形の、原点に一番近い点（Ericson 5.1.5）。mask は使う頂点、u は重み</summary>
        private static Vector3 Triangle(Vector3 a, Vector3 b, Vector3 c, out int mask, out float ua, out float ub, out float uc)
        {
            var ab = b - a;
            var ac = c - a;
            var ap = -a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if ((d1 <= 0f) && (d2 <= 0f))
            {
                mask = 1; ua = 1; ub = 0; uc = 0;
                return a;
            }
            var bp = -b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if ((d3 >= 0f) && (d4 <= d3))
            {
                mask = 2; ua = 0; ub = 1; uc = 0;
                return b;
            }
            var vc = d1 * d4 - d3 * d2;
            if ((vc <= 0f) && (d1 >= 0f) && (d3 <= 0f))
            {
                var t = d1 / (d1 - d3);
                mask = 3; ua = 1 - t; ub = t; uc = 0;
                return a + ab * t;
            }
            var cp = -c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if ((d6 >= 0f) && (d5 <= d6))
            {
                mask = 4; ua = 0; ub = 0; uc = 1;
                return c;
            }
            var vb = d5 * d2 - d1 * d6;
            if ((vb <= 0f) && (d2 >= 0f) && (d6 <= 0f))
            {
                var t = d2 / (d2 - d6);
                mask = 5; ua = 1 - t; ub = 0; uc = t;
                return a + ac * t;
            }
            var va = d3 * d6 - d5 * d4;
            if ((va <= 0f) && ((d4 - d3) >= 0f) && ((d5 - d6) >= 0f))
            {
                var t = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                mask = 6; ua = 0; ub = 1 - t; uc = t;
                return b + (c - b) * t;
            }
            var den = 1f / (va + vb + vc);
            var v = vb * den;
            var w2 = vc * den;
            mask = 7; ua = 1 - v - w2; ub = v; uc = w2;
            return a + ab * v + ac * w2;
        }
        #endregion
    }
}
