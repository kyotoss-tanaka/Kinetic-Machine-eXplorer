using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.Core.Settings;
using Kmx.CoreTests.Frames;
using Kmx.Shared;
using Xunit;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ChuckUnitSetting = Kmx.Core.Settings.ChuckUnitSetting<Kmx.Shared.KmxUnitBuild.UnitDef>;
using ChuckUnit = Kmx.Core.Settings.ChuckUnit<Kmx.Shared.KmxUnitBuild.UnitDef>;

namespace Kmx.CoreTests.App
{
    /// <summary>時刻で動かす時に姿勢を書く所を、記録の指し方（ユニット・mechIndex＋slot・チャックの子）から見つける（TimelineTargets）</summary>
    public class TimelineTargetsTests
    {
        readonly Dictionary<string, TestFrame> byPath = new();

        TestFrame Add(string path, Vec3 pos)
        {
            var i = path.LastIndexOf('/');
            var f = new TestFrame(i < 0 ? path : path.Substring(i + 1));
            if (i >= 0) f.parent = byPath[path.Substring(0, i)];
            f.position = pos;
            byPath[path] = f;
            return f;
        }

        static UnitActionSetting Act(string name, int mode, int axis) => new() { mechId = "M", name = name, mode = mode, axis = axis, dir = 1 };

        /// <summary>並行リンク 1 つ（主軸に回転中心・アーム1 に回転中心）と、チャックの軸とその子</summary>
        (KmxUnitBuild b, List<ExMechSetting> ex) Build()
        {
            Add("P", Vec3.zero);
            Add("P/Base", Vec3.zero);
            Add("P/Base/Main", new Vec3(0, 1, 0));
            Add("P/Base/MainCenter", new Vec3(0, 1.1f, 0));
            Add("P/Base/Arm1", new Vec3(0.2f, 1, 0));
            Add("P/Base/Arm1/C", new Vec3(0.25f, 1.05f, 0));
            Add("P/Base/Arm2", new Vec3(0.4f, 1, 0));
            Add("P/Base/Link1", new Vec3(0.3f, 1.2f, 0));
            Add("P/Base/Chuck", new Vec3(1, 1, 0));
            Add("P/Base/Claw", new Vec3(1.2f, 1, 0));
            // 揺動（主軸に回転中心）
            Add("P/Base/Rod", new Vec3(2, 1, 0));
            Add("P/Base/RodCenter", new Vec3(2, 1.1f, 0));
            Add("P/Base/Body", new Vec3(2, 0.8f, 0));
            Add("P/Base/Swing", new Vec3(2.5f, 1, 0));
            Add("P/Base/Link2", new Vec3(2.3f, 1, 0));
            var units = new List<KmxUnitBuild.UnitDef>
            {
                new() { mechId = "M", name = "L", path = "P/Base/Main", parent = "P" },
                new() { mechId = "M", name = "C", path = "P/Base/Chuck", parent = "P" },
                new() { mechId = "M", name = "K", path = "P/Base/Claw", parent = "P", sync = true },
                new() { mechId = "M", name = "S", path = "P/Base/Rod", parent = "P" },
            };
            var ex = new List<ExMechSetting>
            {
                new()
                {
                    mechId = "M", name = "L", type = 3,
                    datas = new()
                    {
                        new() { path = "P/Base/Arm1", children = { new() { path = "P/Base/Arm1/C", type = 1 } } },
                        new() { path = "P/Base/Arm2" },
                        new() { path = "P/Base/Link1" },
                        new() { path = "" }, new() { path = "" }, new() { path = "" },
                    },
                    main = new() { children = { new() { path = "P/Base/MainCenter", type = 2 } } },
                },
                new()
                {
                    mechId = "M", name = "S", type = 4,
                    datas = new() { new() { path = "P/Base/Body" }, new() { path = "P/Base/Swing" }, new() { path = "P/Base/Link2" } },
                    main = new() { children = { new() { path = "P/Base/RodCenter", type = 2 } } },
                },
            };
            var extras = new KmxUnitBuild.Extras
            {
                chucks = { new ChuckUnitSetting { mechId = "M", name = "C", children = new() { new ChuckUnit { name = "K", rate = 1, dir = 1 } } } },
            };
            var b = new KmxUnitBuild(units, new() { Act("L", 1, 2), Act("C", 0, 0), Act("S", 0, 0) }, ex, p => byPath.TryGetValue(p, out var f) ? f : null, n => new TestFrame(n), extras);
            b.Build();
            return (b, ex);
        }

        [Fact]
        public void ユニットは動作部を返し_主軸の回転中心はwrap_pivotで中のモデルも返す()
        {
            var (b, ex) = Build();
            var t = new TimelineTargets(b, ex);
            var l = b.Units.Single(u => u.Def.name == "L");
            // 主軸に回転中心があるので r はピボット、m は中の CAD のモデル。cadPath は UnitInfo の path
            var hit = t.Unit("M", "L");
            Assert.Same(l.moveObject, hit.Root);
            Assert.Equal("Main_Pivot", hit.Root.name);
            Assert.Same(byPath["P/Base/Main"], hit.Model);
            Assert.Null(hit.Pivot);
            Assert.Equal("pivot", hit.Wrap);
            Assert.False(hit.RootIsModel);
            Assert.Equal("P/Base/Main", hit.CadPath);
            Assert.Equal("P/Base/Main", b.CadPathOf(hit.Root));
            Assert.Null(t.CheckPath(hit.Root, "P/Base/Main", ExMechLooseParts.FullPath(hit.Root), "L"));
            // cadPath も livePath も違えば両方を書く
            var w = t.CheckPath(hit.Root, "P/Base/Other", "X/Y", "L");
            Assert.StartsWith("L の path が違う：cadPath（記録 P/Base/Other・こちら P/Base/Main）・livePath（記録 X/Y・", w);
            Assert.Null(t.CheckPath(hit.Root, null, "", "L"));
            Assert.False(t.Unit("M", "X").Found);
            Assert.False(t.Unit("Z", "L").Found);
            // 機構の無いユニットは r と m が同じ
            var c = t.Unit("M", "C");
            Assert.True(c.RootIsModel);
            Assert.Null(c.Wrap);
        }

        [Fact]
        public void 揺動で主軸に回転中心があれば_rは指令のダミー_pはピボット_mは中のモデル()
        {
            var (b, ex) = Build();
            var t = new TimelineTargets(b, ex);
            var hit = t.Unit("M", "S");
            Assert.Equal("Rod_Pivot_Command", hit.Root.name);
            Assert.Equal("Rod_Pivot", hit.Pivot.name);
            Assert.Same(byPath["P/Base/Rod"], hit.Model);
            Assert.Equal("command+pivot", hit.Wrap);
            Assert.Same(hit.Pivot.parent, hit.Root.parent);
            // 見出しとの確かめ：合えば null
            string L(IFrame f) => ExMechLooseParts.FullPath(f);
            var head = new TimelineTargets.ObjHead("P/Base/Rod", "command+pivot", L(hit.Root), L(hit.Root.parent),
                L(hit.Pivot), L(hit.Pivot.parent), L(hit.Model), L(hit.Model.parent));
            Assert.Null(t.Check(hit, head, "S"));
            // wrap・p の path が違えば書く
            var bad = head with { wrap = "command", pivotLivePath = "X" };
            var w = t.Check(hit, bad, "S");
            Assert.Contains("wrap（記録 command・こちら command+pivot）", w);
            Assert.Contains("pivotLivePath（記録 X・", w);
            // 主軸のスロットは r がピボット、m が中のモデル
            var main = t.MechPart(1, "S", "main");
            Assert.Same(hit.Pivot, main.Root);
            Assert.Same(hit.Model, main.Model);
            Assert.Equal("pivot", main.Wrap);
        }

        [Fact]
        public void 機構の部品は_mechIndexとslotで_rとmを引く()
        {
            var (b, ex) = Build();
            var t = new TimelineTargets(b, ex);
            var m = b.Units.Single(u => u.Def.name == "L").ex;
            var main = t.MechPart(0, "L", "main");
            Assert.Same(m.mainAxis.model, main.Root);
            Assert.Same(byPath["P/Base/Main"], main.Model);
            Assert.Equal("P/Base/Main", main.CadPath);
            // axis0：r は回転中心のピボット、m は元の部品。cadPath は欄の path
            var a0 = t.MechPart(0, "L", "axis0");
            Assert.Same(m.axisInfos[0].pivot, a0.Root);
            Assert.Same(byPath["P/Base/Arm1"], a0.Model);
            Assert.Equal("pivot", a0.Wrap);
            Assert.Equal("P/Base/Arm1", a0.CadPath);
            Assert.Equal("P/Base/Arm1", b.CadPathOf(a0.Root));
            Assert.Null(a0.Warn);
            // axis1：ピボットなし＝r と m が同じ
            var a1 = t.MechPart(0, "L", "axis1");
            Assert.True(a1.RootIsModel);
            Assert.Null(a1.Wrap);
            Assert.Equal("P/Base/Arm2", b.CadPathOf(a1.Root));
            // 名前の違いは知らせる。無いスロット・番号は見つからない
            Assert.StartsWith("機構 0 番のユニットの名前が違う", t.MechPart(0, "Y", "axis1").Warn);
            Assert.False(t.MechPart(0, "L", "axis3").Found);
            Assert.False(t.MechPart(0, "L", "guide").Found);
            Assert.False(t.MechPart(2, "L", "main").Found);
        }

        [Fact]
        public void チャックの子は子のユニットの動作部を返す()
        {
            var (b, ex) = Build();
            var t = new TimelineTargets(b, ex);
            var claw = byPath["P/Base/Claw"];
            var hit = t.ChuckChild("K", "C");
            Assert.Same(claw, hit.Root);
            Assert.True(hit.RootIsModel);
            Assert.Equal("P/Base/Claw", hit.CadPath);
            Assert.Null(hit.Warn);
            Assert.Null(t.CheckPath(hit.Root, "P/Base/Claw", null, "K"));
            Assert.StartsWith("チャックの子 K の親が違う", t.ChuckChild("K", "Q").Warn);
            Assert.False(t.ChuckChild("Z", "C").Found);
        }

        [Fact]
        public void 記録の姿勢14個とローカル_ワールドの両方で比べる()
        {
            var parent = new TestFrame("Parent") { position = new Vec3(1, 0, 0), rotation = Quat.Euler(0, 90, 0) };
            var f = new TestFrame("F", parent) { localPosition = new Vec3(0, 0.5f, 0), localRotation = Quat.Euler(0, 0, 30) };
            double[] Rec(Vec3 lp, Quat lr, Vec3 p, Quat r) => new double[] { lp.x, lp.y, lp.z, lr.x, lr.y, lr.z, lr.w, p.x, p.y, p.z, r.x, r.y, r.z, r.w };
            var same = TimelineTargets.Diff(f, Rec(f.localPosition, f.localRotation, f.position, f.rotation));
            Assert.True(same.MaxPos < 1e-6);
            Assert.True(same.MaxRotDeg < 1e-3);
            // 回転の符号が逆（同じ向き）は違いなし。位置 1 mm・回転 2° の違いはそのまま出る
            var lr = f.localRotation;
            var d = TimelineTargets.Diff(f, Rec(f.localPosition + new Vec3(0.001f, 0, 0), new Quat(-lr.x, -lr.y, -lr.z, -lr.w), f.position, Quat.Euler(0, 0, 2) * f.rotation));
            Assert.Equal(0.001, d.LocalPos, 6);
            Assert.True(d.LocalRotDeg < 1e-3);
            Assert.True(d.WorldPos < 1e-6);
            Assert.Equal(2, d.WorldRotDeg, 3);
        }

        static string J(string s) => s == null ? "null" : System.Text.Json.JsonSerializer.Serialize(s);

        static string HeadJson(TimelineTargets.ObjHit h, string cadPath)
        {
            string L(IFrame f) => ExMechLooseParts.FullPath(f);
            var s = $"\"cadPath\": {J(cadPath)}, \"wrap\": {J(h.Wrap)}, \"livePath\": {J(L(h.Root))}, \"parentLivePath\": {J(h.Root.parent != null ? L(h.Root.parent) : null)}";
            if (h.Pivot != null) s += $", \"pivotLivePath\": {J(L(h.Pivot))}, \"pivotParentLivePath\": {J(L(h.Pivot.parent))}";
            s += $", \"rootIsModel\": {(h.RootIsModel ? "true" : "false")}";
            if (!h.RootIsModel) s += $", \"modelLivePath\": {J(L(h.Model))}, \"modelParentLivePath\": {J(L(h.Model.parent))}";
            return s;
        }

        static string PoseJson(IFrame f)
        {
            var lp = f.localPosition; var lr = f.localRotation; var p = f.position; var r = f.rotation;
            return $"[{lp.x}, {lp.y}, {lp.z}, {lr.x}, {lr.y}, {lr.z}, {lr.w}, {p.x}, {p.y}, {p.z}, {r.x}, {r.y}, {r.z}, {r.w}]";
        }

        [Fact]
        public void 記録を読み_全部の物を引いて見出しと比べる()
        {
            var (b, ex) = Build();
            var t = new TimelineTargets(b, ex);
            var l = t.Unit("M", "L"); var s = t.Unit("M", "S"); var c = t.Unit("M", "C");
            var lMain = t.MechPart(0, "L", "main"); var lA0 = t.MechPart(0, "L", "axis0");
            var k = t.ChuckChild("K", "C");
            string Unit(string name, TimelineTargets.ObjHit mv, string extra) =>
                $"{{ \"unit\": {J(name)}, \"isRotate\": false, \"cadPath\": {J(mv.CadPath)}, \"livePath\": {J(ExMechLooseParts.FullPath(t.UnitObject("M", name)))}, \"move\": {{ {HeadJson(mv, mv.CadPath)} }}{extra} }}";
            var json = "{ \"input\": { \"version\": 1, \"mechId\": \"M\", \"cycleMs\": 4000, \"cycles\": 3, \"t0\": 20, \"units\": [" +
                Unit("C", c, $", \"chuck\": [ {{ \"name\": \"K\", \"parentUnit\": \"C\", {HeadJson(k, "P/Base/Claw")} }} ]") + "," +
                Unit("L", l, $", \"mechIndex\": 0, \"exType\": 3, \"slots\": [ {{ \"slot\": \"main\", {HeadJson(lMain, "P/Base/Main")} }}, {{ \"slot\": \"axis0\", {HeadJson(lA0, "P/Base/Arm1")} }} ]") + "," +
                Unit("S", s, "") +
                "] }, \"answer\": { \"frameCount\": 1, \"frames\": [ { \"t\": 20, \"u\": [" +
                $"{{ \"i\": [0, 0, 0], \"move\": {{ \"r\": {PoseJson(c.Root)} }}, \"chuck\": [ {{ \"r\": {PoseJson(k.Root)} }} ] }}," +
                $"{{ \"i\": [0, 0, 0], \"move\": {{ \"r\": {PoseJson(l.Root)}, \"m\": {PoseJson(l.Model)} }}, \"slots\": [ {{ \"r\": {PoseJson(lMain.Root)}, \"m\": {PoseJson(lMain.Model)} }}, {{ \"r\": {PoseJson(lA0.Root)}, \"m\": {PoseJson(lA0.Model)} }} ] }}," +
                $"{{ \"i\": [0, 0, 0], \"move\": {{ \"r\": {PoseJson(s.Root)}, \"p\": {PoseJson(s.Pivot)}, \"m\": {PoseJson(s.Model)} }} }}" +
                "] } ] } }";
            var rec = TimelineRecord.Parse(System.Text.Encoding.UTF8.GetBytes(json));
            Assert.Equal(1, rec.Version);
            Assert.Equal(3, rec.Units.Count);
            Assert.Equal("command+pivot", rec.Units[2].Move.wrap);
            Assert.Single(rec.Frames);
            Assert.Equal(14, rec.Frames[0].U[2].Move.P.Length);
            var res = t.CheckRecord(rec);
            // 動作部 3・スロット 2・チャックの子 1
            Assert.Equal(6, res.Entries.Count);
            Assert.Equal(0, res.Missing);
            Assert.Equal(0, res.PathWarns);
            Assert.Equal(0, res.NameWarns);
            Assert.Empty(res.UnitWarns);
            // 姿勢も同じ
            var d = TimelineTargets.Diff(s.Pivot, rec.Frames[0].U[2].Move.P);
            Assert.True(d.MaxPos < 1e-6 && d.MaxRotDeg < 1e-3);
            // 見出しが違えば数える
            var bad = TimelineRecord.Parse(System.Text.Encoding.UTF8.GetBytes(json.Replace("\"wrap\": " + J("command+pivot"), "\"wrap\": \"command\"")));
            Assert.Equal(1, t.CheckRecord(bad).PathWarns);
        }
    }
}
