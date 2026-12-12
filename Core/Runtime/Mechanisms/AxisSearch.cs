using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Mathf = Kmx.Core.Math3D.KMath;
using Quaternion = Kmx.Core.Math3D.Quat;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.Core.Mechanisms
{
    /// <summary>試しの結果 1 軸（機構ごとの Trial が持つ）</summary>
    public interface IAxisTrial
    {
        /// <summary>合格か</summary>
        bool Pass { get; }
        /// <summary>試しのずれの最大（m）</summary>
        float MaxDev { get; }
        /// <summary>ログの言葉（「合格（0.0〜74.6°・ずれ最大 0.00mm）」「不合格（…）」）</summary>
        string Text { get; }
    }

    /// <summary>回る部位の座標 1 つ（part：部位の番号。isPivot：回転中心の部品か＝false ならモデル）</summary>
    public struct PartFrame
    {
        public int part;
        public Quaternion rot;
        public bool isPivot;

        public PartFrame(int part, Quaternion rot, bool isPivot)
        {
            this.part = part;
            this.rot = rot;
            this.isPivot = isPivot;
        }
    }

    /// <summary>
    /// 回る部位のスロット 1 つ（ピストンクランク・揺動。2026-12-12 Unity から移した）。
    /// root＝動かす物（回転中心があればそのピボット、無ければモデル）、model＝モデル、pivot＝回転中心の部品。無い物は null
    /// </summary>
    public sealed class SlotFrames
    {
        public IFrame root;
        public IFrame model;
        public IFrame pivot;

        /// <summary>モデルがある（false なら回転中心の部品の位置を見るだけで、動かさない）</summary>
        public bool HasModel => model != null;

        /// <summary>基準点：モデルがあれば root の位置、無ければ回転中心の部品の原点（位置を見るだけ）。どちらも無ければ false</summary>
        public bool TryGetPoint(out Vector3 point)
        {
            if (model != null)
            {
                point = root.position;
                return true;
            }
            if (pivot != null)
            {
                point = pivot.position;
                return true;
            }
            point = Vector3.zero;
            return false;
        }

        /// <summary>回る軸の候補を集める、部位のモデルと回転中心の部品の座標（部位の番号 part）</summary>
        public static List<PartFrame> Frames(params SlotFrames[] slots)
        {
            var list = new List<PartFrame>();
            for (var i = 0; i < slots.Length; i++)
            {
                var s = slots[i];
                if (s?.model != null)
                {
                    list.Add(new PartFrame(i, s.model.rotation, false));
                }
                if (s?.pivot != null)
                {
                    list.Add(new PartFrame(i, s.pivot.rotation, true));
                }
            }
            return list;
        }
    }

    /// <summary>
    /// 直動の指令（ピストンクランク・揺動。2026-12-12 Unity から移した）。
    /// 指令は MotionInternal／MotionExternal が指令のモデル（command）の localPosition に書く。機構はこれを書き換えないので、読み返すと指令そのもの。
    /// ストローク＝指令のモデルの動き（initExPos から）→ 親でワールドへ → ロッドの向きへの射影（m）
    /// </summary>
    public sealed class StrokeDrive
    {
        public IFrame command;
        /// <summary>指令のモデルの初めの localPosition</summary>
        public Vector3 initExPos;
        /// <summary>指令の動作の軸（指令のモデルの親のローカル。MotionInternal の moveDir）。ロッドの動く向きになる</summary>
        public Vector3 driveAxisLocal = Vector3.right;
        /// <summary>可動範囲を決める指令の位置（command の localPosition。動作表の目標・開始、可動範囲の上下限）</summary>
        public List<Vector3> rangeLocal = new List<Vector3>();

        /// <summary>今の位置を初めの位置にする</summary>
        public void Capture() => initExPos = command.localPosition;

        /// <summary>ロッドの動く向き（ワールド。単位）。指令の動作の軸を、指令のモデルの親でワールドに直した物。取れなければ false</summary>
        public bool TryDir(out Vector3 dir0)
        {
            var parent = command.parent;
            var d = parent != null ? parent.TransformDirection(driveAxisLocal) : driveAxisLocal;
            if (d.sqrMagnitude < 1e-12f)
            {
                dir0 = Vector3.zero;
                return false;
            }
            dir0 = d.normalized;
            return true;
        }

        /// <summary>指令の位置 local のストローク（m。dir への射影）</summary>
        public float StrokeOf(Vector3 local, Vector3 dir)
        {
            var parent = command.parent;
            var deltaLocal = local - initExPos;
            var world = parent != null ? parent.TransformVector(deltaLocal) : deltaLocal;
            return Vector3.Dot(world, dir);
        }

        /// <summary>今のストローク（m）</summary>
        public float Stroke(Vector3 dir) => StrokeOf(command.localPosition, dir);

        /// <summary>可動範囲（ストローク m。0 を含む）。rangeLocal から取れた（幅が 0.01mm より大きい）時だけ true</summary>
        public bool TryRange(Vector3 dir0, out float lo, out float hi)
        {
            lo = 0f;
            hi = 0f;
            if ((command == null) || (rangeLocal == null) || (rangeLocal.Count == 0))
            {
                return false;
            }
            foreach (var p in rangeLocal)
            {
                var s = StrokeOf(p, dir0);
                lo = Mathf.Min(lo, s);
                hi = Mathf.Max(hi, s);
            }
            return hi - lo > 1e-5f;
        }
    }

    /// <summary>機構ごとの言葉（ログ・候補の名前）</summary>
    public sealed class AxisWords
    {
        /// <summary>部位の名前（PartFrame.part の番号の順。1 が回される部位＝アーム・クランク）</summary>
        public string[] PartNames;
        /// <summary>回される部位の半径の向きの名前（「B→J」「C→K」）</summary>
        public string Radial;
        /// <summary>向きから作る軸の言葉（「ロッドとアーム」→「ロッドとアームの向きから決めた軸」）</summary>
        public string Geo;
        /// <summary>向きから作る軸の作り方（「ロッドの向き × B→J」と、平行な時の「ロッドの向き × A→J（B→J がロッドと平行）」）</summary>
        public string GeoFirst;
        public string GeoSecond;
        /// <summary>原点・回転中心の確認を勧める言葉</summary>
        public string AskCheck;
    }

    /// <summary>回る軸の候補 1 つ</summary>
    public sealed class AxisCand
    {
        /// <summary>同じ座標の向き（単位）</summary>
        public Vector3 dir;
        /// <summary>この向きがローカルの純軸になっている部位と、その軸の名前（「本体 Y」）。部位ごとに 1 つ</summary>
        public Dictionary<string, string> parts = new Dictionary<string, string>();
        /// <summary>回される部位（part 1＝アーム・クランク）の回転中心のローカルの軸か・モデルのローカルの軸か（同じ数の時の順）</summary>
        public bool drivenPivot;
        public bool drivenModel;
        /// <summary>直動の向きとの |cos|</summary>
        public float cos;
        /// <summary>直動と直交とみなしたか（SameAngle 以内）</summary>
        public bool ortho;
        /// <summary>試し・回すのに使う向き（直交とみなした時は、直動の向きの成分を取り除いた向き。ほかは dir のまま）</summary>
        public Vector3 use;
        /// <summary>回される部位の半径の向き（B→J・C→K）と直角からのずれ（度）</summary>
        public float radial;
        /// <summary>向きから作った軸の時の、作り方（部品の軸なら null）</summary>
        public string geoFrom;
        /// <summary>言葉（向きから作った軸の名前に使う）</summary>
        public AxisWords words;
        public string Label => geoFrom != null ? $"{words.Geo}の向きから決めた軸（{geoFrom}）" : (parts.Count > 0 ? string.Join("・", parts.Values) : "（部品の軸ではない）");
    }

    /// <summary>回る軸の決め方の答え</summary>
    public class AxisChoice<T> where T : struct, IAxisTrial
    {
        /// <summary>決められなかった時の理由（決められた時は null）</summary>
        public string fail;
        /// <summary>選んだ候補・その試し</summary>
        public AxisCand pick;
        public T trial;
        /// <summary>回る軸（単位）</summary>
        public Vector3 axis;
        /// <summary>候補ごとの試しの行・知らせ・警告（ログ用。並べた順）</summary>
        public List<string> lines = new List<string>();
        public List<string> notes = new List<string>();
        public List<string> warns = new List<string>();
        public string ChosenName => $"{pick.Label}・{AxisSearch.OrthoText(pick)}";
    }

    /// <summary>
    /// 直動で回す機構（揺動機構・ピストンクランク機構）の、回る軸の決め方の共通（2026-12-12）。
    /// 回る部位には、動いても向きが変わらない軸が 1 つある（それが回る軸）。CAD の部品の座標はその軸に揃っていることがほとんど。
    ///   1. 候補：回る部位のモデルと回転中心の部品の、ローカルの X/Y/Z を全部集める。ワールドで同じ向き（±。SameAngle 以内）は 1 つにまとめる
    ///      （まとめた候補の向きは最初に見た物。回される部位の回転中心 → 回される部位 → ほか の順に見る）
    ///   2. その向きがローカルの純軸になっている部位を数える（モデルを先に見て、無ければ回転中心の部品）
    ///   3. 直動の向きと直交（SameAngle 以内）とみなした候補は、直動の向きの成分を取り除いて、ちょうど直交する向きに直す。半径の向きと直角からのずれを測る
    ///   4. 並べる順：直交 → 半径と直角（2° 以内）の物が先 → 部位の数 → 回される部位の回転中心の軸 → そのモデルの軸 →（機構ごとの順）→ 半径と直角に近い順 → 直動との cos
    ///   5. 並べた順に可動範囲で試し、最初に合格した直交の軸。同じ順位で 2 つ以上合格したら、試しのずれが小さい方
    ///   6. どれも合格しなければ、直動 × 半径（平行なら直動 × 2 つ目の向き）を試す。それも合わなければ、ずれが一番小さい軸にして警告
    /// </summary>
    public static class AxisSearch
    {
        /// <summary>同じ向き・直交・純軸とみなす角度（度）</summary>
        public const float SameAngle = 2f;

        /// <summary>向きから軸を作る時、2 つの向きを平行とみなす sin</summary>
        public const float GeoParallel = 0.05f;

        /// <summary>
        /// 回る軸を決める（上の 1〜6）。dir0＝直動の向き（単位）、radialVec＝回される部位の半径（B→J・C→K）、
        /// secondVec＝半径が直動と平行な時に使う向き（A→J・C→J）、frames＝回る部位の座標、tryAxis＝軸 1 つの試し、
        /// order＝機構ごとの並べ方（4 の回される部位のモデルの軸の次。大きい方が先。無ければ null）
        /// </summary>
        public static TChoice Choose<T, TChoice>(Vector3 dir0, Vector3 radialVec, Vector3 secondVec, IReadOnlyList<PartFrame> frames,
            AxisWords words, Func<Vector3, T> tryAxis, Func<AxisCand, float> order = null)
            where T : struct, IAxisTrial
            where TChoice : AxisChoice<T>, new()
        {
            var r = new TChoice();
            var radLen = radialVec.magnitude;
            var radDir = radLen > 1e-9f ? radialVec / radLen : Vector3.zero;

            // 1. 候補
            var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
            var cands = new List<AxisCand>();
            foreach (var pf in frames.OrderBy(f => f.part == 1 ? 0 : 1).ThenBy(f => f.isPivot ? 0 : 1))
            {
                for (var i = 0; i < 3; i++)
                {
                    var e = pf.rot * PureAxis(i);
                    var cand = cands.FirstOrDefault(k => Mathf.Abs(Vector3.Dot(k.dir, e)) >= cosSame);
                    if (cand == null)
                    {
                        cand = new AxisCand { dir = e, cos = Mathf.Abs(Vector3.Dot(e, dir0)), words = words };
                        cands.Add(cand);
                    }
                    if ((pf.part == 1) && pf.isPivot)
                    {
                        cand.drivenPivot = true;
                    }
                    if ((pf.part == 1) && !pf.isPivot)
                    {
                        cand.drivenModel = true;
                    }
                }
            }
            // 2. 純軸の部位を数える
            foreach (var cand in cands)
            {
                foreach (var pf in frames.OrderBy(f => f.isPivot ? 1 : 0))
                {
                    var name = words.PartNames[pf.part];
                    if (cand.parts.ContainsKey(name))
                    {
                        continue;
                    }
                    var i = PureAxisOf(pf.rot, cand.dir);
                    if (i >= 0)
                    {
                        cand.parts[name] = $"{name}{(pf.isPivot ? "の回転中心" : "")} {"XYZ"[i]}";
                    }
                }
                // 表示は部位の番号の順
                var cp = cand.parts;
                cand.parts = words.PartNames.Where(cp.ContainsKey).ToDictionary(k => k, k => cp[k]);
            }
            // 3. 直交とみなした候補を直す・半径と直角からのずれ
            var sinSame = Mathf.Sin(SameAngle * Mathf.Deg2Rad);
            foreach (var cand in cands)
            {
                cand.ortho = cand.cos <= sinSame;
                cand.use = cand.dir;
                if (cand.ortho)
                {
                    var fixedDir = cand.dir - dir0 * Vector3.Dot(cand.dir, dir0);
                    if (fixedDir.sqrMagnitude > 1e-12f)
                    {
                        cand.use = fixedDir.normalized;
                    }
                }
                cand.radial = RadialDev(cand.use, radDir);
            }
            // 4. 並べる。直交しない軸は本来回る軸になれない（ストロークが短いと、ずれが 1mm に収まって合格してしまう）ので、
            //    直交の候補が 1 つも合格しなかった時のずれ比べにだけ使う
            var ordered = cands
                .OrderBy(k => k.ortho ? 0 : 1)
                .ThenBy(k => RadialRank(k.radial))
                .ThenByDescending(k => k.parts.Count)
                .ThenByDescending(k => k.drivenPivot)
                .ThenByDescending(k => k.drivenModel)
                .ThenByDescending(k => order != null ? order(k) : 0f)
                .ThenBy(k => k.radial)
                .ThenBy(k => k.cos)
                .ToList();

            // 5. 並べた順に試す
            AxisCand pick = null;
            T chosenTrial = default;
            AxisCand best = null;
            T bestTrial = default;
            var bestDev = float.MaxValue;
            var tied = new List<(AxisCand cand, T t)>();
            foreach (var cand in ordered)
            {
                var t = tryAxis(cand.use);
                r.lines.Add($"{CandText(cand)}：{t.Text}" + (cand.ortho ? "" : "［直交しないので、ずれ比べだけ］"));
                if (t.Pass && cand.ortho)
                {
                    if (pick == null)
                    {
                        pick = cand;
                        chosenTrial = t;
                        tied.Add((cand, t));
                    }
                    else if (SameRank(cand, pick))
                    {
                        tied.Add((cand, t));
                    }
                }
                if (t.MaxDev < bestDev)
                {
                    best = cand;
                    bestTrial = t;
                    bestDev = t.MaxDev;
                }
            }
            if (tied.Count > 1)
            {
                var win = tied.OrderBy(x => x.t.MaxDev).First();
                r.notes.Add($"同じ順位で {tied.Count} つ合格したので、試しのずれが小さい方にしました（" +
                    string.Join("・", tied.Select(x => $"{x.cand.Label} {x.t.MaxDev * 1000f:0.000}mm")) + "）");
                pick = win.cand;
                chosenTrial = win.t;
            }
            // 6. どの部品の軸も合格しない時は、向きから作った軸を試す
            if (pick == null)
            {
                var geo = Vector3.Cross(dir0, radialVec);
                var geoFrom = words.GeoFirst;
                if (geo.magnitude < GeoParallel * radLen)
                {
                    geo = Vector3.Cross(dir0, secondVec);
                    geoFrom = words.GeoSecond;
                    if (geo.magnitude < GeoParallel * secondVec.magnitude)
                    {
                        geo = Vector3.zero;
                    }
                }
                if (geo.sqrMagnitude > 1e-18f)
                {
                    var g = new AxisCand { dir = geo.normalized, cos = 0f, ortho = true, use = geo.normalized, geoFrom = geoFrom, words = words };
                    g.radial = RadialDev(g.use, radDir);
                    var t = tryAxis(g.use);
                    r.lines.Add($"{CandText(g)}：{t.Text}");
                    if (t.Pass)
                    {
                        pick = g;
                        chosenTrial = t;
                        r.notes.Add($"部品の座標の軸ではなく、{words.Geo}の向きから決めました（{geoFrom}）");
                    }
                    else if (t.MaxDev < bestDev)
                    {
                        best = g;
                        bestTrial = t;
                        bestDev = t.MaxDev;
                    }
                }
            }
            if (pick == null)
            {
                if (best == null)
                {
                    r.fail = $"回る軸を決められません。{words.AskCheck}";
                    return r;
                }
                pick = best;
                chosenTrial = bestTrial;
                r.warns.Add($"回る軸がどれも可動範囲で合いません。ずれが一番小さい {best.Label}（{bestTrial.Text}）にしました。{words.AskCheck}");
            }
            if ((pick.geoFrom == null) && (pick.parts.Count < 3))
            {
                r.notes.Add($"回る軸（{pick.Label}）と、ローカルの軸が揃っていない部位があります");
            }
            r.pick = pick;
            r.trial = chosenTrial;
            r.axis = pick.use;
            return r;
        }

        /// <summary>軸 n の、半径の向き（単位）と直角からのずれ（度）</summary>
        public static float RadialDev(Vector3 n, Vector3 radDir) => radDir == Vector3.zero ? 0f : Mathf.Asin(Mathf.Clamp01(Mathf.Abs(Vector3.Dot(n.normalized, radDir)))) * Mathf.Rad2Deg;

        /// <summary>並べる時の半径のずれの組（2° 以内＝0 が先、ほかは 1 で同じ扱い。ピンが軸の向きにずれた形では、正しい軸でも直角から大きくずれるので、ずれの大きさでは並べない）</summary>
        public static int RadialRank(float radial) => radial <= SameAngle ? 0 : 1;

        /// <summary>並べ方で同じ順位（直交・半径のずれの組・部位の数・回される部位の回転中心・モデル）</summary>
        public static bool SameRank(AxisCand a, AxisCand b) =>
            (a.ortho == b.ortho) && (RadialRank(a.radial) == RadialRank(b.radial)) && (a.parts.Count == b.parts.Count) &&
            (a.drivenPivot == b.drivenPivot) && (a.drivenModel == b.drivenModel);

        /// <summary>候補の 1 行（「本体 Y・アーム Z・リンク X（3 部位・ワールド (0.00, 0.00, -1.00)・直動と 90.0°・B→J と直角から 54.5°）」）</summary>
        public static string CandText(AxisCand c) =>
            $"{c.Label}（{c.parts.Count} 部位・ワールド {c.use.ToString("F2")}・{OrthoText(c)}・{c.words.Radial} と直角から {c.radial:0.0}°）";

        /// <summary>向き v が、回転 rot の座標のどの純軸に近いか（SameAngle 以内。無ければ -1）</summary>
        public static int PureAxisOf(Quaternion rot, Vector3 v)
        {
            var cosTol = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
            for (var i = 0; i < 3; i++)
            {
                if (Mathf.Abs(Vector3.Dot(rot * PureAxis(i), v)) >= cosTol)
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>可動範囲の角度（「0→60.0°」。ストロークが両側にある時は「-10.0←0→20.0°」）</summary>
        public static string RangeText(float thLo, float thHi, float lo, float hi)
        {
            if ((lo < -1e-6f) && (hi > 1e-6f))
            {
                return $"{thLo:0.0}←0→{thHi:0.0}°";
            }
            return $"0→{(hi > 1e-6f ? thHi : thLo):0.0}°";
        }

        /// <summary>直動との角度（「直動と 88.1° → 90° に直した」「直動と 90.0°」「直動と 10.0°（直交しない）」）</summary>
        public static string OrthoText(AxisCand c)
        {
            var angle = Mathf.Acos(Mathf.Clamp01(c.cos)) * Mathf.Rad2Deg;
            if (!c.ortho)
            {
                return $"直動と {angle:0.0}°（直交しない）";
            }
            return c.cos > 1e-4f ? $"直動と {angle:0.0}° → 90° に直した" : $"直動と {angle:0.0}°";
        }

        /// <summary>0=X・1=Y・2=Z の純軸</summary>
        public static Vector3 PureAxis(int i) => i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward);

        /// <summary>軸の名前（座標の X/Y/Z に 2° 以内なら「ワールド Z」、ほかは「ワールド (0.12, 0.34, 0.93)」。±は同じ）</summary>
        public static string WorldAxis(Vector3 v)
        {
            var n = v.normalized;
            var cos = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
            if (Mathf.Abs(n.x) >= cos)
            {
                return "ワールド X";
            }
            if (Mathf.Abs(n.y) >= cos)
            {
                return "ワールド Y";
            }
            if (Mathf.Abs(n.z) >= cos)
            {
                return "ワールド Z";
            }
            return $"ワールド {n.ToString("F2")}";
        }

        // ---- 部位の座標から、軸の名前・候補（機構の診断。レバー・ゼネバ・並行リンクのログに使う）

        /// <summary>向き dir がローカルの純軸（SameAngle 以内）になっている部位（「クランク Z・コンロッド Z」）と、その数。frames は（部位の名前・回転・回転中心か）</summary>
        public static string Label(IReadOnlyList<(string part, Quaternion rot, bool pivot)> frames, Vector3 dir, out int count)
        {
            var hits = new List<string>();
            foreach (var p in frames.Select(f => f.part).Distinct())
            {
                foreach (var f in frames.Where(f => f.part == p).OrderBy(f => f.pivot ? 1 : 0))
                {
                    var k = PureAxisOf(f.rot, dir);
                    if (k >= 0)
                    {
                        hits.Add($"{p}{(f.pivot ? "の回転中心" : "")} {"XYZ"[k]}");
                        break;
                    }
                }
            }
            count = hits.Count;
            return hits.Count > 0 ? string.Join("・", hits) : "（部品の軸ではない）";
        }

        /// <summary>候補：各部位のローカルの X/Y/Z。SameAngle 以内（±）は 1 つ。向きは最初に見た物（frames の順）</summary>
        public static List<Vector3> Candidates(IReadOnlyList<(string part, Quaternion rot, bool pivot)> frames)
        {
            var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
            var cands = new List<Vector3>();
            foreach (var f in frames)
            {
                for (var i = 0; i < 3; i++)
                {
                    var e = f.rot * PureAxis(i);
                    if (!cands.Any(c => Mathf.Abs(Vector3.Dot(c, e)) >= cosSame))
                    {
                        cands.Add(e);
                    }
                }
            }
            return cands;
        }

        /// <summary>候補を、純軸の部位の数の多い順に、最大 max 行の文字列にする（「クランク Z・コンロッド Z（2/3・(0.00, 0.00, 1.00)・今の軸）」）</summary>
        public static List<string> CandidateLines(IReadOnlyList<(string part, Quaternion rot, bool pivot)> frames, Vector3 nowAxis, int max)
        {
            var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
            var total = frames.Select(f => f.part).Distinct().Count();
            return Candidates(frames)
                .Select(c => (dir: c, label: Label(frames, c, out var cnt), count: cnt, now: Mathf.Abs(Vector3.Dot(c, nowAxis)) >= cosSame))
                .OrderByDescending(x => x.count)
                .Take(max)
                .Select(x => $"{x.label}（{x.count}/{total}・{x.dir.ToString("F2")}{(x.now ? "・今の軸" : "")}）")
                .ToList();
        }
    }

    /// <summary>
    /// 2 つの解（円と円の交点など）から、続きの方を選ぶ（2026-12-12。Unity の ExMechBranch から移した）。
    /// 前の 2 つの値から延ばした予測（2θ[n−1] − θ[n−2]。初めの 1 刻みは前の値）に近い方を選ぶ。
    /// 「前の値に近い方」だと、リンクが一直線になる所（2 つの解が重なる所）を越えた時に、来た向きへ戻る逆の枝に入る
    /// （7603 シート吸引L のプレートで、主軸 31° を越えると逆平行四辺形の側に入っていた）。予測なら回る向きを保って越える
    /// </summary>
    public struct AngleBranch
    {
        public float last;
        public float prev;
        /// <summary>覚えている値の数（Reset の初めの値を入れて 1）</summary>
        public int count;

        public void Reset(float start = 0f)
        {
            last = start;
            prev = start;
            count = 1;
        }

        /// <summary>次の値の予測</summary>
        public float Predict => count >= 2 ? (2f * last) - prev : last;

        /// <summary>解 t1・t2（度）のうち予測に近い方を選び、覚える。返す値は予測から ±180° の中に直した物（連続した角度）</summary>
        public float Pick(float t1, float t2)
        {
            var p = Predict;
            var t = Mathf.Abs(Mathf.DeltaAngle(p, t1)) <= Mathf.Abs(Mathf.DeltaAngle(p, t2)) ? t1 : t2;
            var result = p + Mathf.DeltaAngle(p, t);
            prev = last;
            last = result;
            count = Mathf.Min(count + 1, 2);
            return result;
        }
    }
}
