using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<Kmx.Core.Mechanisms.IFrame>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.Shared
{
    /// <summary>
    /// 拡張機構の腕に付いているのに、CAD では腕の部品の中ではなく、その上の組立の直下に置かれている部品（継手・配管など）を、
    /// 読み込んだ時の位置で付いている腕に付ける（親を付け替える）。KMX の ExMechLooseParts の写し（refine-URP 5e9ab01。読むだけ）。
    /// 決め方は KMX と同じ：部品の各メッシュの箱（部品の座標の箱）に 3×3×3 の格子点を取り、腕の各メッシュの箱（腕の部品の座標の箱を 2 mm 広げた物）の
    /// 中に入る点を数える。一番多い腕に付ける。
    /// 付けない物：入る点が部品の点の 5% 未満・2 番目の腕との差が 1.5 倍未満・土台（一番大きい腕より大きい物）の中の方が多い・ユニットを含む。
    /// 違う所：
    /// - メッシュの箱は呼ぶ側が渡す（meshBounds。Godot では MeshInstance3D の Mesh の AABB を Unity の座標に直した物）。
    /// - KMX の Surfaces・Contact・Vertices・ClosestOnTriangle（面の接し方）は Make から呼ばれていないので写していない。
    /// - 名前は nameOf で出す（アプリでは glTF の元の名前＝KMX の名前）。
    /// 非表示の部品も KMX と同じく数え・付け替える（アプリは非表示を、組んだ後で場面から外す）。
    /// </summary>
    public static class ExMechLooseParts
    {
        /// <summary>腕の箱を広げる量 [m]（面で接しているだけの物も拾うため）</summary>
        const float Touch = 0.002f;
        /// <summary>付けるのに要る、腕の中に入る点の割合</summary>
        const float MinShare = 0.05f;
        /// <summary>1 番目の腕が 2 番目の腕の何倍以上なら決めるか</summary>
        const float Dominance = 1.5f;

        /// <summary>軸に沿った箱（Unity の Bounds のうち使う所。Contains は端を含む）</summary>
        public struct Box
        {
            public Vec3 min, max;
            public Box(Vec3 min, Vec3 max) { this.min = min; this.max = max; }
            public Vec3 size => max - min;
            public bool Contains(Vec3 p) => p.x >= min.x && p.x <= max.x && p.y >= min.y && p.y <= max.y && p.z >= min.z && p.z <= max.z;
            /// <summary>Unity の Bounds.Expand(amount)：大きさを amount 足す（片側 amount / 2）</summary>
            public void Expand(float amount)
            {
                var h = new Vec3(amount * 0.5f, amount * 0.5f, amount * 0.5f);
                min -= h;
                max += h;
            }
        }

        /// <summary>ワールド ↔ 枠の座標の行列（大きさ込み。Unity の localToWorldMatrix・worldToLocalMatrix の MultiplyPoint3x4）</summary>
        readonly struct Affine
        {
            readonly Vec3 o, cx, cy, cz;   // ワールドの原点と列
            readonly Vec3 ix, iy, iz;      // 逆の行

            public Affine(IFrame f)
            {
                o = f.TransformPoint(Vec3.zero);
                cx = f.TransformVector(Vec3.right);
                cy = f.TransformVector(Vec3.up);
                cz = f.TransformVector(Vec3.forward);
                // 3×3 の逆（列 cx・cy・cz の行列の逆の行は、外積 / 行列式）
                var det = Vec3.Dot(cx, Vec3.Cross(cy, cz));
                var inv = Math.Abs(det) > 1e-30 ? 1f / det : 0f;
                ix = Vec3.Cross(cy, cz) * inv;
                iy = Vec3.Cross(cz, cx) * inv;
                iz = Vec3.Cross(cx, cy) * inv;
            }

            public Vec3 ToWorld(Vec3 p) => o + cx * p.x + cy * p.y + cz * p.z;

            public Vec3 ToLocal(Vec3 w)
            {
                var d = w - o;
                return new Vec3(Vec3.Dot(ix, d), Vec3.Dot(iy, d), Vec3.Dot(iz, d));
            }

            /// <summary>Unity の lossyScale の大きさ（各軸の長さ）</summary>
            public Vec3 Scale => new(cx.magnitude, cy.magnitude, cz.magnitude);
        }

        /// <summary>メッシュの箱（部品の座標）と、ワールド → その座標</summary>
        struct Obb
        {
            public Affine M;
            public Box Local;
        }

        /// <summary>付ける部品 1 つ</summary>
        public sealed class Item
        {
            public IFrame part, link;
            /// <summary>部品・付け先の名前（nameOf で出した物。アプリでは glTF の元の名前＝KMX の名前）</summary>
            public string partName = "", linkName = "";
            /// <summary>付け先の腕："main"（主軸の moveObject）・"datas[i]"（ExMechInfo の datas の i 番目）・"childUnit"</summary>
            public string slot = "";
            /// <summary>付け替える前の path（pathOf で出した物）</summary>
            public string path = "", linkPath = "";
            /// <summary>腕ごとの点の数（ログと同じ）</summary>
            public string detail = "";
            /// <summary>付け替えた直後の、付け先の腕のモデルの中のローカル（Apply で入れる）</summary>
            public Vec3 localPos;
            public Quat localRot = Quat.identity;
        }

        public sealed class Plan
        {
            public readonly List<Item> Attach = new();
            public readonly List<string> Undecided = new();
        }

        /// <summary>
        /// 付ける計画を作る（腕の親を付け替える前に呼ぶ。KMX と同じく SetExMechSetting の初め、主軸の回転中心のピボットより前）。
        /// mainModel：主軸で動く腕のモデル（回転中心のピボットで包む前の物）。
        /// datas：ExMechInfo の datas（並びのまま）と、その path で引いたモデル（obj）。
        /// childrenObject：KMX の unitSetting.childrenObject。allUnitFrames：KMX の GlobalScript.unitSettings の unitObject と moveObject。
        /// meshBounds：その枠にメッシュがあれば、その座標の箱（無ければ null）。nameOf：文に出す名前（既定は IFrame.name）
        /// </summary>
        public static Plan Make(ExMechSetting es, Func<ExMechChildren, IFrame> obj, IFrame mainModel, IEnumerable<IFrame> childrenObject,
            IEnumerable<IFrame> allUnitFrames, Func<IFrame, Box?> meshBounds, Func<IFrame, string> pathOf = null, Func<IFrame, string> nameOf = null)
        {
            var plan = new Plan();
            if (es?.datas == null) return plan;
            pathOf ??= FullPath;
            nameOf ??= f => f.name;
            var links = new List<(IFrame root, List<Obb> obbs, float volume)>();
            var specs = new List<(IFrame root, List<IFrame> parts, string slot)>();
            if (mainModel != null) specs.Add((mainModel, new List<IFrame> { mainModel }, "main"));
            var datas = new List<(ExMechModel d, int index)>();
            for (int i = 0; i < es.datas.Count; i++)
                if (es.datas[i] != null && obj(es.datas[i]) != null) datas.Add((es.datas[i], i));
            foreach (var (d, i) in datas)
            {
                var ps = new List<IFrame> { obj(d) };
                ps.AddRange((d.children ?? new List<ExMechChildren>()).Where(c => c != null && obj(c) != null && c.type != 2).Select(obj));
                specs.Add((obj(d), ps, $"datas[{i}]"));
            }
            // このユニットの子のユニット（ヘッドなど）は別の付け先とし、その部品は腕の数から外す
            var childUnits = new List<IFrame>();
            foreach (var child in childrenObject ?? Enumerable.Empty<IFrame>())
            {
                if (child == null || !IsUnitObject(child) || specs.Exists(x => x.root == child)) continue;
                childUnits.Add(child);
                specs.Add((child, new List<IFrame> { child }, "childUnit"));
            }
            var slotOf = new Dictionary<IFrame, string>();
            foreach (var (root, ps, slot) in specs)
            {
                var list = ps.Where(p => p != null).ToList();
                var stops = childUnits.Where(u => u != root).ToList();
                var obbs = list.SelectMany(p => MeshObbs(p, meshBounds, stops)).ToList();
                if (obbs.Count == 0) continue;
                links.Add((root, obbs, WorldVolume(list, meshBounds)));
                if (!slotOf.ContainsKey(root)) slotOf[root] = slot;
            }
            if (links.Count == 0) return plan;
            var maxLinkVolume = links.Max(l => l.volume);
            // 見る組立：腕（入れ子でない物）の今の親
            var linkRoots = links.Select(l => l.root).ToList();
            var assemblies = datas.Select(d => obj(d.d))
                .Where(t => !linkRoots.Exists(o => o != t && IsChildOf(t, o)))
                .Select(t => t.parent).Where(p => p != null).Distinct().ToList();
            // 拡張機構の設定で子として登録した部品は、設定どおりに付くので除く
            var registered = datas.SelectMany(d => d.d.children ?? new List<ExMechChildren>())
                .Concat(es.main?.children ?? new List<ExMechChildren>())
                .Where(c => c != null && obj(c) != null).Select(obj).ToList();
            // ユニット（ほかのユニット・自分の動く部分）は除く
            var unitFrames = (allUnitFrames ?? Enumerable.Empty<IFrame>()).Where(t => t != null).ToList();
            foreach (var asm in assemblies)
            {
                var loose = new List<IFrame>();
                foreach (var c in asm.children)
                {
                    if (linkRoots.Exists(l => l == c || IsChildOf(l, c) || IsChildOf(c, l))) continue;
                    if (unitFrames.Exists(u => u == c || IsChildOf(u, c))) continue;
                    if (registered.Exists(r => r == c || IsChildOf(r, c))) continue;
                    if (MeshObbs(c, meshBounds).Count > 0) loose.Add(c);
                }
                // 土台（一番大きい腕より大きい物）
                var bases = loose.Where(c => WorldVolume(new[] { c }, meshBounds) > maxLinkVolume).ToList();
                var baseObbs = bases.SelectMany(b => MeshObbs(b, meshBounds)).ToList();
                foreach (var b in bases) plan.Undecided.Add($"{nameOf(b)}（どの腕より大きい）");
                var parts = loose.Where(c => !bases.Contains(c)).ToList();
                var pts = parts.ToDictionary(c => c, c => SamplePoints(c, meshBounds));
                var own = parts.ToDictionary(c => c, c => MeshObbs(c, meshBounds));
                // 1 回目：腕だけで決める。2 回目：1 回目で腕に付いた部品も、その腕の一部として数え直す
                Dictionary<IFrame, IFrame> first = null, decided = null;
                Dictionary<IFrame, string> notes = null;
                for (var pass = 0; pass < 2; pass++)
                {
                    decided = new Dictionary<IFrame, IFrame>();
                    notes = new Dictionary<IFrame, string>();
                    foreach (var c in parts)
                    {
                        var p = pts[c];
                        var scored = links.Select(l =>
                        {
                            var n = CountInside(p, l.obbs);
                            if (first != null)
                            {
                                var extra = first.Where(kv => kv.Key != c && kv.Value == l.root).SelectMany(kv => own[kv.Key]).ToList();
                                n = Math.Max(n, CountInside(p, l.obbs.Concat(extra).ToList()));
                            }
                            return (root: l.root, n);
                        }).OrderByDescending(s => s.n).ToList();   // OrderBy は安定（Unity の LINQ と同じ）
                        var best = scored[0];
                        var second = scored.Count > 1 ? scored[1].n : 0;
                        var onBase = CountInside(p, baseObbs);
                        var detail = string.Join("・", scored.Where(s => s.n > 0).Take(3).Select(s => $"{nameOf(s.root)} {s.n}")) + $"/{p.Count} 点";
                        if (best.n < Math.Max(2, (int)Math.Ceiling(p.Count * MinShare)))
                        {
                            if (best.n > 0) notes[c] = $"{nameOf(c)}（腕に少し触れているだけ：{detail}）";
                            continue;
                        }
                        if (scored.Count > 1 && best.n < second * Dominance)
                        {
                            // 1 番目と 2 番目が入れ子なら、外側の腕に付ける
                            var a = best.root;
                            var b = scored[1].root;
                            if (IsChildOf(b, a) || IsChildOf(a, b))
                            {
                                var outer = IsChildOf(b, a) ? a : b;
                                if (onBase < best.n)
                                {
                                    decided[c] = outer;
                                    notes[c] = detail + "（入れ子なので外側）";
                                    continue;
                                }
                            }
                        }
                        if (best.n < second * Dominance)
                        {
                            notes[c] = $"{nameOf(c)}（2 つの腕に付いている：{detail}）";
                            continue;
                        }
                        if (onBase >= best.n)
                        {
                            notes[c] = $"{nameOf(c)}（土台の中の方が多い 土台 {onBase}・{detail}）";
                            continue;
                        }
                        decided[c] = best.root;
                        notes[c] = detail;
                    }
                    first = decided;
                }
                foreach (var c in parts)
                {
                    if (decided.TryGetValue(c, out var link))
                        plan.Attach.Add(new Item
                        {
                            part = c, link = link, partName = nameOf(c), linkName = nameOf(link), slot = slotOf.TryGetValue(link, out var s) ? s : "",
                            path = pathOf(c), linkPath = pathOf(link), detail = notes[c],
                        });
                    else if (notes.TryGetValue(c, out var why))
                        plan.Undecided.Add(why);
                }
            }
            return plan;
        }

        /// <summary>計画どおり付ける（ワールドの位置・向きは変えない）。ログと同じ文を返す（何も無ければ null）</summary>
        public static string Apply(Plan plan)
        {
            if (plan == null || (plan.Attach.Count == 0 && plan.Undecided.Count == 0)) return null;
            foreach (var a in plan.Attach)
            {
                if (a.part == null || a.link == null) continue;
                a.part.parent = a.link;
                a.localPos = a.part.localPosition;
                a.localRot = a.part.localRotation;
            }
            var msg = $"組立の直下で腕に入っていない部品 {plan.Attach.Count} 個を、付いている腕に付けました";
            if (plan.Attach.Count > 0)
                msg += "：" + string.Join("、", plan.Attach.Select(a => $"{a.partName}→{a.linkName}（{a.detail}）"));
            if (plan.Undecided.Count > 0)
                msg += $"。付けなかった {plan.Undecided.Count} 個：" + string.Join("、", plan.Undecided);
            return msg;
        }

        /// <summary>この下（自分を含む。Unity の GetComponentsInChildren と同じ順）の枠</summary>
        static IEnumerable<IFrame> Walk(IFrame root)
        {
            yield return root;
            foreach (var c in root.children)
                foreach (var x in Walk(c))
                    yield return x;
        }

        /// <summary>この下のメッシュの箱（部品の座標）。腕の側は Touch だけ広げる</summary>
        static List<Obb> MeshObbs(IFrame root, Func<IFrame, Box?> meshBounds, ICollection<IFrame> stops = null)
        {
            var list = new List<Obb>();
            foreach (var f in Walk(root))
            {
                if (UnderStop(f, root, stops)) continue;
                if (meshBounds(f) is not { } b) continue;
                var m = new Affine(f);
                var s = m.Scale;
                var scale = Math.Max(Math.Abs(s.x), Math.Max(Math.Abs(s.y), Math.Abs(s.z)));
                if (scale > 1e-9f) b.Expand(2f * Touch / scale);
                list.Add(new Obb { M = m, Local = b });
            }
            return list;
        }

        /// <summary>部品の各メッシュの箱（部品の座標）の 3×3×3 の格子点（ワールド）</summary>
        static List<Vec3> SamplePoints(IFrame root, Func<IFrame, Box?> meshBounds)
        {
            var pts = new List<Vec3>();
            foreach (var f in Walk(root))
            {
                if (meshBounds(f) is not { } b) continue;
                var m = new Affine(f);
                for (var i = 0; i < 3; i++)
                    for (var j = 0; j < 3; j++)
                        for (var k = 0; k < 3; k++)
                            pts.Add(m.ToWorld(b.min + Vec3.Scale(b.size, new Vec3(i * 0.5f, j * 0.5f, k * 0.5f))));
            }
            return pts;
        }

        /// <summary>ユニットの入れ物か（動く部分 MovableObject_ を持つ）</summary>
        static bool IsUnitObject(IFrame t) => t.children.Any(c => c.name.StartsWith("MovableObject_", StringComparison.Ordinal));

        /// <summary>t が、root の中にある別の腕（stops のうち root より下の物）の中にあるか</summary>
        static bool UnderStop(IFrame t, IFrame root, ICollection<IFrame> stops)
        {
            if (stops == null) return false;
            foreach (var s in stops)
                if (s != null && s != root && IsChildOf(s, root) && IsChildOf(t, s)) return true;
            return false;
        }

        /// <summary>Unity の IsChildOf（自分も含む）</summary>
        static bool IsChildOf(IFrame f, IFrame of)
        {
            for (var p = f; p != null; p = p.parent)
                if (p == of) return true;
            return false;
        }

        /// <summary>箱のどれかの中に入る点の数</summary>
        static int CountInside(List<Vec3> pts, List<Obb> obbs)
        {
            var n = 0;
            foreach (var p in pts)
                foreach (var o in obbs)
                    if (o.Local.Contains(o.M.ToLocal(p))) { n++; break; }
            return n;
        }

        /// <summary>この下のメッシュ全部を包むワールドの箱の体積</summary>
        static float WorldVolume(IEnumerable<IFrame> roots, Func<IFrame, Box?> meshBounds)
        {
            Box? all = null;
            foreach (var r in roots)
                foreach (var f in Walk(r))
                {
                    if (meshBounds(f) is not { } b) continue;
                    var m = new Affine(f);
                    var c = (b.min + b.max) * 0.5f;
                    var e = b.size * 0.5f;
                    for (var i = 0; i < 8; i++)
                    {
                        var p = m.ToWorld(c + Vec3.Scale(e, new Vec3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                        all = all is { } a ? new Box(Vec3.Min(a.min, p), Vec3.Max(a.max, p)) : new Box(p, p);
                    }
                }
            if (all is not { } w) return 0f;
            var s = w.size;
            return s.x * s.y * s.z;
        }

        /// <summary>一番上からの path（名前を "/" でつなぐ）</summary>
        public static string FullPath(IFrame f)
        {
            var names = new List<string>();
            for (var p = f; p != null; p = p.parent) names.Add(p.name);
            names.Reverse();
            return string.Join("/", names);
        }
    }
}
