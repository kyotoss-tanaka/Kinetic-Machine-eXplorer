using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.Shared
{
    /// <summary>
    /// 時刻で動かす時に姿勢を書く所（ノード）を、記録（timeline_&lt;機番&gt;.json。refine-URP a22d0f8 の TimelineTestRecord・版 1）の指し方から見つける。
    /// 指し方の決まりはここだけに置く（変わったらここを直す）。
    /// 物 1 つは r・p・m の 3 つ（TimelineTestRecord の Obj と同じ決め方）：
    /// - r（root）：KMX が動かす物（挟んだ物があればそれ。_Pivot・_Command）
    /// - p（pivot）：揺動で主軸に回転中心がある時（wrap=command+pivot）だけ、_Command の兄弟の _Pivot
    /// - m（model）：中の CAD のモデル（挟んだ物が無ければ r と同じ）
    /// 引き方：
    /// - ユニット（units[].unit）：mechId＋name で組んだユニットの動作部（move）
    /// - 機構の部品：mechIndex（ExMechInfo.json の中の何番目か。0 から）＋slot（main・guide・pntA・slider・axis0〜。ExMechTestRecord と同じ）
    /// - チャックの子：子のユニットの name で引き、その動作部（親のユニットの name も確かめる）
    /// 取り違えの確かめ（Check）：cadPath（読み込んだ時の CAD の path＝設定の JSON の path。KmxUnitBuild.CadPathOf）・wrap・
    /// livePath（再生中の親をたどった path）を比べる。合わなければ文を返す（見つけた物はそのまま使える）
    /// </summary>
    public sealed class TimelineTargets
    {
        readonly KmxUnitBuild build;
        readonly IReadOnlyList<ExMechSetting> exMechs;
        readonly Func<IFrame, string> livePathOf;

        /// <summary>見つけた物（r・p・m と wrap）。Root＝null は見つからない（Warn に理由）。Warn は見つけたが名前の確かめが合わない時も入る</summary>
        public readonly record struct ObjHit(IFrame Root, IFrame Pivot, IFrame Model, string CadPath, string Wrap, string Warn)
        {
            public bool Found => Root != null;
            public static ObjHit Miss(string why) => new(null, null, null, null, null, why);
            /// <summary>記録の rootIsModel</summary>
            public bool RootIsModel => Model == Root;
            public ObjHit WithWarn(string w) => this with { Warn = w };
        }

        /// <summary>記録の物の見出し（ObjHead）。無い欄は null</summary>
        public sealed record ObjHead(string cadPath, string wrap, string livePath, string parentLivePath,
            string pivotLivePath = null, string pivotParentLivePath = null, string modelLivePath = null, string modelParentLivePath = null);

        /// <param name="livePathOf">今の親をたどった path（記録の livePath と同じ書き方）。null なら LivePath</param>
        public TimelineTargets(KmxUnitBuild build, IReadOnlyList<ExMechSetting> exMechs, Func<IFrame, string> livePathOf = null)
        {
            this.build = build;
            this.exMechs = exMechs ?? Array.Empty<ExMechSetting>();
            this.livePathOf = livePathOf ?? LivePath;
        }

        /// <summary>
        /// 再生中の親をたどった path（KMX の LivePath：場面の一番上から "/" でつなぐ）。名前は KMX の名前（KmxUnitBuild.NameOfFrame）で書く
        /// （Godot は同じ親の下の同じ名前に番号を足すので、ノードの名前のままでは KMX と違う）
        /// </summary>
        public string LivePath(IFrame f)
        {
            var names = new List<string>();
            for (var p = f; p != null; p = p.parent) names.Add(build.NameOfFrame(p));
            names.Reverse();
            return string.Join("/", names);
        }

        /// <summary>取り違えの確かめ：cadPath を主に、livePath も比べる（記録に無い物＝null・空は比べない）。合えば null</summary>
        public string CheckPath(IFrame f, string cadPath, string livePath, string what)
        {
            if (f == null) return null;
            var d = new List<string>();
            if (!string.IsNullOrEmpty(cadPath) && build.CadPathOf(f) != cadPath) d.Add($"cadPath（記録 {cadPath}・こちら {build.CadPathOf(f) ?? "無し"}）");
            if (!string.IsNullOrEmpty(livePath) && livePathOf(f) != livePath) d.Add($"livePath（記録 {livePath}・こちら {livePathOf(f)}）");
            return d.Count == 0 ? null : $"{what} の path が違う：" + string.Join("・", d);
        }

        /// <summary>
        /// 見出しとの確かめ：wrap・cadPath（r の）・livePath・親の livePath・p と m の livePath と親の livePath。合えば null
        /// </summary>
        public string Check(ObjHit h, ObjHead head, string what)
        {
            if (!h.Found || head == null) return null;
            var d = new List<string>();
            if ((head.wrap ?? "") != (h.Wrap ?? "")) d.Add($"wrap（記録 {head.wrap ?? "null"}・こちら {h.Wrap ?? "null"}）");
            if (!string.IsNullOrEmpty(head.cadPath) && build.CadPathOf(h.Root) != head.cadPath)
                d.Add($"cadPath（記録 {head.cadPath}・こちら {build.CadPathOf(h.Root) ?? "無し"}）");
            void Live(string name, string rec, IFrame f)
            {
                if (string.IsNullOrEmpty(rec)) return;
                var mine = f != null ? livePathOf(f) : null;
                if (mine != rec) d.Add($"{name}（記録 {rec}・こちら {mine ?? "無し"}）");
            }
            Live("livePath", head.livePath, h.Root);
            Live("parentLivePath", head.parentLivePath, h.Root.parent);
            Live("pivotLivePath", head.pivotLivePath, h.Pivot);
            Live("pivotParentLivePath", head.pivotParentLivePath, h.Pivot?.parent);
            if (!h.RootIsModel)
            {
                Live("modelLivePath", head.modelLivePath, h.Model);
                Live("modelParentLivePath", head.modelParentLivePath, h.Model?.parent);
            }
            else if (!string.IsNullOrEmpty(head.modelLivePath))
            {
                d.Add("記録は r と m が違うが、こちらは同じ物");
            }
            return d.Count == 0 ? null : $"{what} が違う：" + string.Join("・", d);
        }

        /// <summary>挟んだ _Pivot の中の CAD のモデル（名前＋"_Pivot" が挟んだ物の名前になっている子）</summary>
        IFrame InnerOfPivot(IFrame pivot) => pivot.children.FirstOrDefault(c => build.NameOfFrame(c) + "_Pivot" == build.NameOfFrame(pivot));

        /// <summary>
        /// ユニットの動作部と主軸のスロット（TimelineTestRecord.MoveAndMain と同じ決め方）：
        /// 主軸の子モデルに種別≧1（回転中心）があれば主軸のモデルは _Pivot で、m は中の CAD のモデル。
        /// 揺動は動作部が _Command（主軸のモデルと違う）で、p は _Pivot（ある時）
        /// </summary>
        (ObjHit move, ObjHit main) MoveAndMain(KmxUnitBuild.Unit u)
        {
            var mo = u.moveObject;
            var path = u.Def.path;
            if (u.exMech == null || u.ex?.mainAxis?.model == null) return (new ObjHit(mo, null, mo, path, null, null), default);
            var mainModel = u.ex.mainAxis.model;
            IFrame pivot = null;
            var cad = mainModel;
            var hasMainPivot = u.exMech.main?.children?.Find(d => d.type >= 1 && d.gameObject != null) != null;
            if (hasMainPivot && InnerOfPivot(mainModel) != null)
            {
                pivot = mainModel;
                cad = InnerOfPivot(mainModel);
            }
            var main = new ObjHit(mainModel, null, cad, path, pivot != null ? "pivot" : null, null);
            var move = mo != mainModel
                ? new ObjHit(mo, pivot, cad, path, pivot != null ? "command+pivot" : "command", null)
                : new ObjHit(mo, null, cad, path, main.Wrap, null);
            return (move, main);
        }

        KmxUnitBuild.Unit FindUnit(string mechId, string name) =>
            build.Units.FirstOrDefault(x => !x.destroyed && x.Def.mechId == mechId && x.Def.name == name);

        /// <summary>ユニットの動作部（記録の move）</summary>
        public ObjHit Unit(string mechId, string name)
        {
            var u = FindUnit(mechId, name);
            if (u == null) return ObjHit.Miss($"ユニット {name} が無い");
            if (u.moveObject == null) return ObjHit.Miss($"ユニット {name} の動作部が無い");
            return MoveAndMain(u).move;
        }

        /// <summary>機構の部品（mechIndex＋slot）</summary>
        public ObjHit MechPart(int mechIndex, string unitName, string slot)
        {
            if (mechIndex < 0 || mechIndex >= exMechs.Count) return ObjHit.Miss($"機構 {mechIndex} 番が ExMechInfo に無い");
            var es = exMechs[mechIndex];
            var u = build.Units.FirstOrDefault(x => !x.destroyed && x.exMech == es);
            if (u?.ex == null) return ObjHit.Miss($"機構 {mechIndex} 番（{es.name}）を組んでいない");
            var ax = Slot(u.ex, slot);
            if (ax?.model == null) return ObjHit.Miss($"機構 {mechIndex} 番（{u.Def.name}）のスロット {slot} にモデルが無い");
            string warn = unitName != null && unitName != u.Def.name ? $"機構 {mechIndex} 番のユニットの名前が違う（記録 {unitName}・こちら {u.Def.name}）" : null;
            if (ax == u.ex.mainAxis) return MoveAndMain(u).main.WithWarn(warn);
            // 欄の path（同じモデルの欄が 2 つあれば初めの方）
            var data = es.datas?.Find(d => d.gameObject == ax.model);
            return new ObjHit(ax.root, null, ax.model, data?.path ?? "", ax.pivot != null ? "pivot" : null, warn);
        }

        /// <summary>ExMechTestRecord のスロットの名前（main・guide・pntA・slider・axis0〜）から軸を引く</summary>
        public static KmxUnitBuild.Axis Slot(KmxUnitBuild.ExMech ex, string slot)
        {
            switch (slot)
            {
                case "main": return ex.mainAxis;
                case "guide": return ex.guideAxis;
                case "pntA": return ex.pntAAxis;
                case "slider": return ex.sliderAxis;
            }
            if (slot != null && slot.StartsWith("axis") && int.TryParse(slot.Substring(4), out var i) && i >= 0 && i < ex.axisInfos.Count)
                return ex.axisInfos[i];
            return null;
        }

        /// <summary>チャックの子の動作部（子のユニットの name。parentName は確かめ）。cadPath はそのユニットの UnitInfo.json の path</summary>
        public ObjHit ChuckChild(string name, string parentName)
        {
            // KMX と同じく、チャックの子は名前だけで引く（chuck.setting = unitSettings.Find(d => d.name == chuck.name)）
            var owner = build.Units.FirstOrDefault(u => u.chuckChildren.Any(c => c.info.name == name && (parentName == null || u.Def.name == parentName)))
                        ?? build.Units.FirstOrDefault(u => u.chuckChildren.Any(c => c.info.name == name));
            if (owner == null) return ObjHit.Miss($"チャックの子 {name} がどのチャックの設定にも無い");
            var cs = owner.chuckChildren.First(c => c.info.name == name).setting;
            if (cs?.moveObject == null) return ObjHit.Miss($"チャックの子 {name} のユニットか動作部が無い");
            string warn = parentName != null && parentName != owner.Def.name ? $"チャックの子 {name} の親が違う（記録 {parentName}・こちら {owner.Def.name}）" : null;
            return new ObjHit(cs.moveObject, null, cs.moveObject, cs.Def.path, null, warn);
        }

        /// <summary>ユニットの入れ物（記録の units[].livePath の物）</summary>
        public IFrame UnitObject(string mechId, string name) => FindUnit(mechId, name)?.unitObject;

        // ───────── 記録の全部の物を引く ─────────

        /// <summary>記録の物 1 つを引いた結果</summary>
        public sealed record Entry(int Unit, string Kind, string Label, ObjHit Hit, TimelineTargets.ObjHead Head, string PathWarn);

        public sealed class RecordCheck
        {
            public readonly List<Entry> Entries = new();
            /// <summary>ユニットの入れ物の livePath が違う物（文）</summary>
            public readonly List<string> UnitWarns = new();
            public int Found => Entries.Count(e => e.Hit.Found);
            public int Missing => Entries.Count(e => !e.Hit.Found);
            public int PathWarns => Entries.Count(e => e.Hit.Found && e.PathWarn != null);
            public int NameWarns => Entries.Count(e => e.Hit.Found && e.Hit.Warn != null);
        }

        /// <summary>
        /// 記録の units（動作部 move・機構のスロット slots・チャックの子 chuck）を全部引き、見出し（cadPath・wrap・livePath）と比べる
        /// </summary>
        public RecordCheck CheckRecord(TimelineRecord rec)
        {
            var res = new RecordCheck();
            for (int k = 0; k < rec.Units.Count; k++)
            {
                var u = rec.Units[k];
                var uo = UnitObject(rec.MechId, u.Name);
                if (!string.IsNullOrEmpty(u.LivePath) && uo != null && livePathOf(uo) != u.LivePath)
                    res.UnitWarns.Add($"{u.Name} の入れ物の livePath が違う（記録 {u.LivePath}・こちら {livePathOf(uo)}）");
                void Add(string kind, string label, ObjHit h, ObjHead head) =>
                    res.Entries.Add(new Entry(k, kind, label, h, head, h.Found ? Check(h, head, label) : null));
                var mv = Unit(rec.MechId, u.Name);
                if (mv.Found && !string.IsNullOrEmpty(u.CadPath) && mv.CadPath != u.CadPath)
                    mv = mv.WithWarn($"ユニット {u.Name} の UnitInfo の path が違う（記録 {u.CadPath}・こちら {mv.CadPath}）");
                Add("move", $"{u.Name} の動作部", mv, u.Move);
                foreach (var (slot, head) in u.Slots)
                    Add("slot", $"{u.Name} の機構 {u.MechIndex} 番の {slot}", MechPart(u.MechIndex, u.Name, slot), head);
                foreach (var (name, parent, head) in u.Chuck)
                    Add("chuck", $"{u.Name} のチャックの子 {name}", ChuckChild(name, parent), head);
            }
            return res;
        }

        // ───────── 姿勢を比べる ─────────

        /// <summary>姿勢 1 つの違い：ローカルとワールドの位置 [m]・回転 [度]</summary>
        public readonly record struct PoseDiff(double LocalPos, double LocalRotDeg, double WorldPos, double WorldRotDeg)
        {
            public double MaxPos => Math.Max(LocalPos, WorldPos);
            public double MaxRotDeg => Math.Max(LocalRotDeg, WorldRotDeg);
        }

        /// <summary>
        /// 記録の姿勢 1 つ（14 個：localPosition 3・localRotation 4・position 3・rotation 4。Unity の座標）と、こちらの物の今の姿勢の違い
        /// </summary>
        public static PoseDiff Diff(IFrame f, IReadOnlyList<double> rec)
        {
            if (rec == null || rec.Count != 14) throw new ArgumentException("姿勢は 14 個", nameof(rec));
            static double Dist(Vec3 v, IReadOnlyList<double> r, int i)
            {
                double dx = v.x - r[i], dy = v.y - r[i + 1], dz = v.z - r[i + 2];
                return Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            static double Ang(Quat q, IReadOnlyList<double> r, int i)
            {
                double len = Math.Sqrt(r[i] * r[i] + r[i + 1] * r[i + 1] + r[i + 2] * r[i + 2] + r[i + 3] * r[i + 3]);
                double ql = Math.Sqrt((double)q.x * q.x + (double)q.y * q.y + (double)q.z * q.z + (double)q.w * q.w);
                if (len < 1e-12 || ql < 1e-12) return 180;
                var dot = Math.Abs((q.x * r[i] + q.y * r[i + 1] + q.z * r[i + 2] + q.w * r[i + 3]) / (len * ql));
                return 2 * Math.Acos(Math.Min(1, dot)) * 180 / Math.PI;
            }
            return new PoseDiff(Dist(f.localPosition, rec, 0), Ang(f.localRotation, rec, 3), Dist(f.position, rec, 7), Ang(f.rotation, rec, 10));
        }
    }
}
