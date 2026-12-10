using System;
using System.Collections.Generic;
using UnityEngine;

namespace KMX.Interference
{
    /// <summary>部品の形の 1 つ（リンクの座標の凸包）。凹んだ部品は何個かに分かれる</summary>
    public class PartShape
    {
        public string Name;
        public Transform Node;
        /// <summary>凸包の頂点（リンクの座標）</summary>
        public Vector3[] Verts;
        /// <summary>凸包の三角形（描く用。平たくて作れない時は null）</summary>
        public int[] Tris;
        /// <summary>頂点を包む球（リンクの座標）</summary>
        public Vector3 Center;
        public float Radius;
        /// <summary>頂点を包む箱の 8 隅（リンクの座標。動く範囲を取るのに使う）</summary>
        public Vector3[] Corners;
        /// <summary>形の番号（形を探す鍵と何個目かから作る。起動し直しても同じ形なら同じ）。前の計算の結果を使い回す時の鍵</summary>
        public ulong Hash;

        /// <summary>形は同じで、部品と名前だけ違う物（前に作った形を使い回す時）</summary>
        public PartShape With(Transform node, string name) =>
            new() { Name = name, Node = node, Verts = Verts, Tris = Tris, Center = Center, Radius = Radius, Corners = Corners, Hash = Hash };
    }

    /// <summary>
    /// リンク（一緒に動く部品のかたまり）の下のメッシュから、部品ごとの凸包を作る。
    ///
    /// - 凹んだ部品（曲がった腕・コの字など）は、凸包 1 つだと凹みまで埋まるので、平面で切って何個かの凸包にする。
    ///   切った 2 つの凸包の体積の合計が、元の凸包の SplitGain 倍より小さくなる時だけ切る（まっすぐな部品は切っても減らないので切らない）。
    ///   切ると一番体積が減る凸包から順に切り、MaxPieces 個になるか、部品全体の 1% より減らなくなったら止める。
    ///   切る平面は 13 方向 × 3 か所（範囲の 25・50・75%）から一番減る物。
    /// - 距離の計算を軽くするため、凸包は 42 の方向それぞれで一番外にある点だけで作る。
    /// - 小さい部品（ねじなど）は除く。
    /// メッシュを読む Collect はメインスレッド、形を作る Build は別スレッドで呼んでよい（Unity の API を使わない）
    ///
    /// 作った形は残しておき、メッシュの中身・リンクの座標への行列・分け方の設定が同じなら作り直さない（ShapeCache。F5 をまたいでも残り、ファイルにも書く）。
    /// </summary>
    public class PartShapeBuilder
    {
        /// <summary>この大きさ（ワールド・一番長い辺）より小さい部品は除く</summary>
        public float MinSize = 0.01f;
        /// <summary>1 つの部品を分ける数の上限</summary>
        public int MaxPieces = 8;
        /// <summary>切った後の体積の合計がこの倍より小さくなる時だけ切る</summary>
        public float SplitGain = 0.9f;
        /// <summary>この大きさ（ワールド）より小さくなる切り方はしない</summary>
        public float MinPieceSize = 0.02f;

        public int SkippedSmall { get; private set; }
        public int SplitParts { get; private set; }
        /// <summary>前に作った形を使い回した物・作った物の数（メッシュ単位）</summary>
        public int Reused { get; private set; }
        public int Built { get; private set; }

        internal sealed class MeshData
        {
            public Vector3[] V;
            public int[] T;
            public Bounds Bounds;
            public bool Readable;
            /// <summary>メッシュの中身（頂点・三角形）から作った番号</summary>
            public ulong Hash;
        }

        #region 前に作った形（計算をまたいで残す）
        /// <summary>部品（メッシュの中身・行列・設定）→ 作った形（Node・Name は入れない）。読み書きは lock (ShapeCache)</summary>
        internal static readonly Dictionary<ulong, CachedShapes> ShapeCache = new();

        internal sealed class CachedShapes
        {
            public PartShape[] Shapes;
            /// <summary>最後に使った計算の番号（古い物はファイルに書かない）</summary>
            public int Gen;
        }

        /// <summary>今の計算の番号（ShapeCache の使った印）</summary>
        public int Generation;

        /// <summary>分けた形の点（メッシュの中身・設定 → 点。同じメッシュを別の場所で使う部品の分）</summary>
        private static readonly Dictionary<ulong, List<Vector3[]>> pieceCache = new();
        #endregion

        /// <summary>形を作る物（メインスレッドで集める）</summary>
        public sealed class Item
        {
            public object Owner;
            public Transform Node;
            public string Name;
            internal MeshData Data;
            /// <summary>メッシュの座標 → リンクの座標</summary>
            public Matrix4x4 M;
            /// <summary>リンクの大きさの倍率（ワールドの長さ ＝ リンクの座標の長さ × これ）</summary>
            public float Scale;

            /// <summary>メッシュの箱のワールドでの範囲（linkToWorld はリンクの今の行列）</summary>
            public Bounds WorldBounds(Matrix4x4 linkToWorld)
            {
                var m = linkToWorld * M;
                var b = Data.Bounds;
                var w = new Bounds(m.MultiplyPoint3x4(b.min), Vector3.zero);
                for (var i = 1; i < 8; i++)
                {
                    w.Encapsulate(m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
                }
                return w;
            }
        }

        /// <summary>読んだメッシュ（F5 をまたいでも残す。同じアセットのメッシュは読み直さない）</summary>
        private static readonly Dictionary<Mesh, MeshData> meshes = new();

        /// <summary>消えたメッシュを、読んだメッシュの表から除く（メインスレッド）</summary>
        public static void PurgeMeshes()
        {
            var dead = new List<Mesh>();
            foreach (var m in meshes.Keys)
            {
                if (m == null)
                {
                    dead.Add(m);
                }
            }
            foreach (var m in dead)
            {
                meshes.Remove(m);
            }
        }

        /// <summary>body の下（stop の中の節より下は除く）のメッシュを集める（メインスレッド）</summary>
        public void Collect(Transform body, ICollection<Transform> stop, object owner, List<Item> items)
        {
            var s = body.lossyScale;
            var scale = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            Walk(body, body, stop, owner, scale, items);
        }

        private void Walk(Transform node, Transform body, ICollection<Transform> stop, object owner, float scale, List<Item> items)
        {
            if (((node != body) && stop.Contains(node)) || !node.gameObject.activeInHierarchy)
            {
                return;
            }
            var mf = node.GetComponent<MeshFilter>();
            var mr = node.GetComponent<MeshRenderer>();
            if ((mf != null) && (mf.sharedMesh != null) && (mr != null) && mr.enabled)
            {
                var mesh = mf.sharedMesh;
                if (!meshes.TryGetValue(mesh, out var d))
                {
                    d = new MeshData { Readable = mesh.isReadable, Bounds = mesh.bounds };
                    if (d.Readable)
                    {
                        d.V = mesh.vertices;
                        // 面のサブメッシュだけ（CAD の稜線＝Outline Display の線のサブメッシュは除く）
                        var t = new List<int>();
                        for (var sm = 0; sm < mesh.subMeshCount; sm++)
                        {
                            if (mesh.GetTopology(sm) == MeshTopology.Triangles)
                            {
                                t.AddRange(mesh.GetTriangles(sm));
                            }
                        }
                        d.T = t.ToArray();
                    }
                    var h = Hasher.New();
                    h.Add(d.Readable ? 1 : 0);
                    h.Add(d.Bounds.center);
                    h.Add(d.Bounds.size);
                    if (d.Readable)
                    {
                        h.Add(d.V);
                        h.Add(d.T);
                    }
                    else
                    {
                        h.Add(mesh.name);
                    }
                    d.Hash = h.Value;
                    meshes[mesh] = d;
                }
                if (d.Readable && (d.T.Length == 0))
                {
                    // 線だけのメッシュ（CAD の稜線）は形にしない
                    foreach (Transform c in node)
                    {
                        Walk(c, body, stop, owner, scale, items);
                    }
                    return;
                }
                items.Add(new Item
                {
                    Owner = owner,
                    Node = node,
                    Name = (node.parent != null) ? $"{node.parent.name}/{node.name}" : node.name,
                    Data = d,
                    M = body.worldToLocalMatrix * node.localToWorldMatrix,
                    Scale = scale,
                });
            }
            foreach (Transform c in node)
            {
                Walk(c, body, stop, owner, scale, items);
            }
        }

        /// <summary>集めた物の形を作る（別スレッドで呼んでよい）</summary>
        public List<(object owner, PartShape shape)> Build(List<Item> items)
        {
            var result = new List<(object, PartShape)>();
            foreach (var it in items)
            {
                // メッシュの座標での大きさの下限（リンクの倍率とメッシュの倍率から）
                var meshScale = it.Scale * Mathf.Max(it.M.GetColumn(0).magnitude, it.M.GetColumn(1).magnitude, it.M.GetColumn(2).magnitude);
                var size = it.Data.Bounds.size * meshScale;
                if (Mathf.Max(size.x, size.y, size.z) < MinSize)
                {
                    SkippedSmall++;
                    continue;
                }
                var minPieceMesh = (meshScale > 0f) ? MinPieceSize / meshScale : 0f;
                // 前に作った形（メッシュの中身・行列・分け方の設定が同じ物）
                var key = Hasher.New();
                key.Add(it.Data.Hash);
                key.Add(it.M, 1e-5f);   // 10 µm（今の姿勢で測るので、1 µm だと浮動小数の誤差で起動ごとに変わった）
                key.Add(Math.Max(1, MaxPieces));
                key.Add(SplitGain);
                key.Add(Quant(minPieceMesh));
                CachedShapes cached;
                lock (ShapeCache)
                {
                    ShapeCache.TryGetValue(key.Value, out cached);
                    if (cached != null)
                    {
                        cached.Gen = Generation;
                    }
                }
                if (cached == null)
                {
                    var pieceKey = Hasher.New();
                    pieceKey.Add(it.Data.Hash);
                    pieceKey.Add(Math.Max(1, MaxPieces));
                    pieceKey.Add(SplitGain);
                    pieceKey.Add(Quant(minPieceMesh));
                    List<Vector3[]> pieces;
                    lock (pieceCache)
                    {
                        pieceCache.TryGetValue(pieceKey.Value, out pieces);
                    }
                    if (pieces == null)
                    {
                        pieces = Decompose(it.Data, minPieceMesh);
                        lock (pieceCache)
                        {
                            pieceCache[pieceKey.Value] = pieces;
                        }
                    }
                    var made = new List<PartShape>();
                    foreach (var pc in pieces)
                    {
                        var shape = MakeShape(pc, it.M);
                        if (shape != null)
                        {
                            // 形の番号は、形を探す鍵（メッシュの中身・10 µm に丸めた行列・設定）と何個目かから作る。
                            // 凸包の頂点から作ると、今の姿勢で測る行列の誤差で起動ごとに変わり、動く範囲などの前の結果が使えなかった
                            var sh = Hasher.New();
                            sh.Add(key.Value);
                            sh.Add(made.Count);
                            shape.Hash = sh.Value;
                            made.Add(shape);
                        }
                    }
                    cached = new CachedShapes { Shapes = made.ToArray(), Gen = Generation };
                    lock (ShapeCache)
                    {
                        ShapeCache[key.Value] = cached;
                    }
                    Built++;
                }
                else
                {
                    Reused++;
                }
                if (cached.Shapes.Length > 1)
                {
                    SplitParts++;
                }
                for (var k = 0; k < cached.Shapes.Length; k++)
                {
                    result.Add((it.Owner, cached.Shapes[k].With(it.Node, (cached.Shapes.Length > 1) ? $"{it.Name}#{k + 1}" : it.Name)));
                }
            }
            return result;
        }

        /// <summary>鍵に入れる長さ（細かい誤差で別の物にならないよう丸める）</summary>
        private static float Quant(float v) => Mathf.Round(v * 1e6f) * 1e-6f;

        private static PartShape MakeShape(Vector3[] src, Matrix4x4 m)
        {
            if (src.Length == 0)
            {
                return null;
            }
            var pts = new List<Vector3>(src.Length);
            var lo = Vector3.positiveInfinity;
            var hi = Vector3.negativeInfinity;
            foreach (var v in src)
            {
                var p = m.MultiplyPoint3x4(v);
                pts.Add(p);
                lo = Vector3.Min(lo, p);
                hi = Vector3.Max(hi, p);
            }
            InterferenceMath.BuildHull(pts, out var verts, out var tris);
            var center = (lo + hi) * 0.5f;
            var r = 0f;
            foreach (var v in verts)
            {
                r = Mathf.Max(r, (v - center).magnitude);
            }
            var corners = new Vector3[8];
            for (var i = 0; i < 8; i++)
            {
                corners[i] = new Vector3((i & 1) == 0 ? lo.x : hi.x, (i & 2) == 0 ? lo.y : hi.y, (i & 4) == 0 ? lo.z : hi.z);
            }
            var h = Hasher.New();
            foreach (var v in verts)
            {
                h.Add(v, 1e-6f);
            }
            return new PartShape { Verts = verts, Tris = tris, Center = center, Radius = r, Corners = corners, Hash = h.Value };
        }

        #region 凹んだ部品を分ける
        private sealed class Piece
        {
            /// <summary>三角形の頂点（3 つずつ）</summary>
            public Vector3[] Tri;
            public Vector3[] Extremes;
            public float Volume;
            public bool Final;
            /// <summary>一番よい切り方を調べたか・その結果と、減る体積</summary>
            public bool Evaluated;
            public List<Piece> Halves;
            public float Gain;
        }

        private List<Vector3[]> Decompose(MeshData d, float minPieceMesh)
        {
            if (!d.Readable || (d.V == null) || (d.V.Length == 0) || (d.T == null) || (d.T.Length < 3))
            {
                var b = d.Bounds;
                var corners = new Vector3[8];
                for (var i = 0; i < 8; i++)
                {
                    corners[i] = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                }
                return new List<Vector3[]> { corners };
            }
            var tri = new Vector3[d.T.Length];
            for (var i = 0; i < d.T.Length; i++)
            {
                tri[i] = d.V[d.T[i]];
            }
            var whole = MakePiece(tri);
            // 部品全体の 1% より小さい改善のためには切らない
            var minGain = whole.Volume * 0.01f;
            var pieces = new List<Piece> { whole };
            while (pieces.Count < Math.Max(1, MaxPieces))
            {
                // 切ると一番体積が減る物から切る（凹みの大きい所から分かれる）
                Piece pick = null;
                foreach (var p in pieces)
                {
                    if (p.Final)
                    {
                        continue;
                    }
                    if (!p.Evaluated)
                    {
                        p.Halves = Split(p, minPieceMesh);
                        p.Gain = (p.Halves != null) ? p.Volume - p.Halves[0].Volume - p.Halves[1].Volume : 0f;
                        p.Evaluated = true;
                        if ((p.Halves == null) || (p.Gain < minGain))
                        {
                            p.Final = true;
                            p.Halves = null;
                            continue;
                        }
                    }
                    if ((pick == null) || (p.Gain > pick.Gain))
                    {
                        pick = p;
                    }
                }
                if (pick == null)
                {
                    break;
                }
                pieces.Remove(pick);
                pieces.AddRange(pick.Halves);
            }
            var result = new List<Vector3[]>();
            foreach (var p in pieces)
            {
                result.Add(p.Extremes);
            }
            return result;
        }

        private static Piece MakePiece(Vector3[] tri)
        {
            var ext = Extremes(tri, tri.Length);
            return new Piece { Tri = tri, Extremes = ext, Volume = HullVolume(ext) };
        }

        private static float HullVolume(Vector3[] pts)
        {
            if (!InterferenceMath.BuildHull(pts, out var hv, out var ht))
            {
                return 0f;
            }
            var vol = 0f;
            for (var i = 0; i + 2 < ht.Length; i += 3)
            {
                vol += Vector3.Dot(hv[ht[i]], Vector3.Cross(hv[ht[i + 1]], hv[ht[i + 2]]));
            }
            return Mathf.Abs(vol) / 6f;
        }

        /// <summary>切る平面の向き（X・Y・Z、その間の斜め 6 つ、立方体の対角 4 つ）</summary>
        private static readonly Vector3[] CutDirs =
        {
            new(1, 0, 0), new(0, 1, 0), new(0, 0, 1),
            new Vector3(1, 1, 0).normalized, new Vector3(1, -1, 0).normalized,
            new Vector3(1, 0, 1).normalized, new Vector3(1, 0, -1).normalized,
            new Vector3(0, 1, 1).normalized, new Vector3(0, 1, -1).normalized,
            new Vector3(1, 1, 1).normalized, new Vector3(1, 1, -1).normalized,
            new Vector3(1, -1, 1).normalized, new Vector3(-1, 1, 1).normalized,
        };

        private static readonly float[] CutAt = { 0.25f, 0.5f, 0.75f };

        /// <summary>候補の平面を比べる時に使う三角形の数の上限（多い時は間引く）</summary>
        private const int RankTriangles = 2000;

        /// <summary>
        /// 13 方向 × 3 か所の平面のうち、一番体積が減る物で 2 つに切る（SplitGain 倍より減らなければ null）。
        /// 候補は間引いた三角形を切って比べ、選んだ平面で全部の三角形をきちんと切る
        /// </summary>
        private List<Piece> Split(Piece p, float minPieceMesh)
        {
            if ((p.Volume <= 0f) || (p.Tri.Length < 6))
            {
                return null;
            }
            // 候補は、三角形を間引いて実際に切って比べる（切り口の点も入るので、きちんと切った時とほぼ同じになる）
            var triCount = p.Tri.Length / 3;
            var stride = Math.Max(1, triCount / RankTriangles);
            var sample = new List<Vector3>((triCount / stride + 1) * 3);
            for (var i = 0; i < triCount; i += stride)
            {
                sample.Add(p.Tri[i * 3]);
                sample.Add(p.Tri[i * 3 + 1]);
                sample.Add(p.Tri[i * 3 + 2]);
            }
            var sampleArr = sample.ToArray();
            var bestVol = p.Volume * SplitGain;
            var bestN = Vector3.zero;
            var bestD = 0f;
            var found = false;
            foreach (var n in CutDirs)
            {
                float min = float.PositiveInfinity, max = float.NegativeInfinity;
                foreach (var q in sample)
                {
                    var v = Vector3.Dot(n, q);
                    min = Mathf.Min(min, v);
                    max = Mathf.Max(max, v);
                }
                if (max - min < 2f * minPieceMesh)
                {
                    continue;
                }
                foreach (var f in CutAt)
                {
                    var d = min + (max - min) * f;
                    if ((d - min < minPieceMesh) || (max - d < minPieceMesh))
                    {
                        continue;
                    }
                    Clip(sampleArr, n, d, out var lo, out var hi);
                    if ((lo.Count < 4) || (hi.Count < 4))
                    {
                        continue;
                    }
                    var vol = HullVolume(Extremes(lo, lo.Count)) + HullVolume(Extremes(hi, hi.Count));
                    if (vol < bestVol)
                    {
                        bestVol = vol;
                        bestN = n;
                        bestD = d;
                        found = true;
                    }
                }
            }
            if (!found)
            {
                return null;
            }
            Clip(p.Tri, bestN, bestD, out var tlo, out var thi);
            if ((tlo.Count < 3) || (thi.Count < 3))
            {
                return null;
            }
            var a = MakePiece(tlo.ToArray());
            var b = MakePiece(thi.ToArray());
            // 間引いて比べた見込みと違い、きちんと切ると減らなかった時は切らない
            return (a.Volume + b.Volume < p.Volume * SplitGain) ? new List<Piece> { a, b } : null;
        }

        /// <summary>三角形を平面 n·x = d で切り分ける（切り口の点は両方に入る）</summary>
        private static void Clip(Vector3[] tri, Vector3 n, float d, out List<Vector3> lo, out List<Vector3> hi)
        {
            lo = new List<Vector3>();
            hi = new List<Vector3>();
            var poly = new List<Vector3>(4);
            for (var i = 0; i + 2 < tri.Length; i += 3)
            {
                Vector3 a = tri[i], b = tri[i + 1], c = tri[i + 2];
                float da = Vector3.Dot(n, a) - d, db = Vector3.Dot(n, b) - d, dc = Vector3.Dot(n, c) - d;
                if ((da <= 0f) && (db <= 0f) && (dc <= 0f))
                {
                    lo.Add(a); lo.Add(b); lo.Add(c);
                    continue;
                }
                if ((da >= 0f) && (db >= 0f) && (dc >= 0f))
                {
                    hi.Add(a); hi.Add(b); hi.Add(c);
                    continue;
                }
                ClipSide(a, b, c, da, db, dc, -1f, poly, lo);
                ClipSide(a, b, c, da, db, dc, 1f, poly, hi);
            }
        }

        private static void ClipSide(Vector3 a, Vector3 b, Vector3 c, float da, float db, float dc, float side, List<Vector3> poly, List<Vector3> output)
        {
            poly.Clear();
            var v = new[] { a, b, c };
            var dv = new[] { da * side, db * side, dc * side };
            for (var i = 0; i < 3; i++)
            {
                var j = (i + 1) % 3;
                if (dv[i] >= 0f)
                {
                    poly.Add(v[i]);
                }
                if ((dv[i] >= 0f) != (dv[j] >= 0f))
                {
                    var t = dv[i] / (dv[i] - dv[j]);
                    poly.Add(v[i] + (v[j] - v[i]) * t);
                }
            }
            for (var k = 1; k + 1 < poly.Count; k++)
            {
                output.Add(poly[0]);
                output.Add(poly[k]);
                output.Add(poly[k + 1]);
            }
        }

        /// <summary>点のうち、42 方向それぞれで一番外にある物</summary>
        private static Vector3[] Extremes(IList<Vector3> pts, int count)
        {
            var dirs = InterferenceMath.Directions;
            var best = new int[dirs.Length];
            var bestD = new float[dirs.Length];
            for (var k = 0; k < dirs.Length; k++)
            {
                bestD[k] = float.NegativeInfinity;
            }
            for (var i = 0; i < count; i++)
            {
                var p = pts[i];
                for (var k = 0; k < dirs.Length; k++)
                {
                    var dd = p.x * dirs[k].x + p.y * dirs[k].y + p.z * dirs[k].z;
                    if (dd > bestD[k])
                    {
                        bestD[k] = dd;
                        best[k] = i;
                    }
                }
            }
            var seen = new HashSet<int>();
            var list = new List<Vector3>();
            foreach (var i in best)
            {
                if (seen.Add(i))
                {
                    list.Add(pts[i]);
                }
            }
            return list.ToArray();
        }
        #endregion
    }
}
