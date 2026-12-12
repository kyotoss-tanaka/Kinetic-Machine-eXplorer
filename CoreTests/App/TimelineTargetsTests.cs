using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.Core.Settings;
using Kmx.CoreTests.Frames;
using Kmx.Shared;
using Xunit;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;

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
            var units = new List<KmxUnitBuild.UnitDef>
            {
                new() { mechId = "M", name = "L", path = "P/Base/Main", parent = "P" },
                new() { mechId = "M", name = "C", path = "P/Base/Chuck", parent = "P" },
                new() { mechId = "M", name = "K", path = "P/Base/Claw", parent = "P", sync = true },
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
            };
            var extras = new KmxUnitBuild.Extras
            {
                chucks = { new ChuckUnitSetting { mechId = "M", name = "C", children = new() { new ChuckUnit { name = "K", rate = 1, dir = 1 } } } },
            };
            var b = new KmxUnitBuild(units, new() { Act("L", 1, 2), Act("C", 0, 0) }, ex, p => byPath.TryGetValue(p, out var f) ? f : null, n => new TestFrame(n), extras);
            b.Build();
            return (b, ex);
        }

        [Fact]
        public void ユニットは動作部を返し_cadPathは設定のpath()
        {
            var (b, ex) = Build();
            var t = new TimelineTargets(b, ex);
            var l = b.Units.Single(u => u.Def.name == "L");
            // 主軸に回転中心があるので動作部はピボット。cadPath は包んだ動作モデルの path（UnitInfo の path）
            var hit = t.Unit("M", "L");
            Assert.Same(l.moveObject, hit.Frame);
            Assert.Equal("Main_Pivot", hit.Frame.name);
            Assert.Equal("P/Base/Main", b.CadPathOf(hit.Frame));
            Assert.Null(t.CheckPath(hit.Frame, "P/Base/Main", ExMechLooseParts.FullPath(hit.Frame), "L"));
            // cadPath も livePath も違えば両方を書く
            var w = t.CheckPath(hit.Frame, "P/Base/Other", "X/Y", "L");
            Assert.StartsWith("L の path が違う：cadPath（記録 P/Base/Other・こちら P/Base/Main）・livePath（記録 X/Y・", w);
            // 記録に無い path は比べない
            Assert.Null(t.CheckPath(hit.Frame, null, "", "L"));
            Assert.False(t.Unit("M", "X").Found);
            Assert.False(t.Unit("Z", "L").Found);
        }

        [Fact]
        public void 機構の部品は_mechIndexとslotでrootとモデルを引く()
        {
            var (b, ex) = Build();
            var t = new TimelineTargets(b, ex);
            var m = b.Units.Single(u => u.Def.name == "L").ex;
            var main = t.MechPart(0, "L", "main");
            Assert.Same(m.mainAxis.root, main.Root);
            Assert.Same(m.mainAxis.model, main.Model);
            // axis0：root は回転中心のピボット、モデルは元の部品。cadPath はどちらも設定の path
            var a0 = t.MechPart(0, "L", "axis0");
            Assert.Same(m.axisInfos[0].pivot, a0.Root);
            Assert.Same(byPath["P/Base/Arm1"], a0.Model);
            Assert.Equal("P/Base/Arm1", b.CadPathOf(a0.Root));
            Assert.Equal("P/Base/Arm1", b.CadPathOf(a0.Model));
            Assert.Null(a0.Warn);
            // axis1：ピボットなし＝root とモデルが同じ
            var a1 = t.MechPart(0, "L", "axis1");
            Assert.Same(a1.Model, a1.Root);
            Assert.Equal("P/Base/Arm2", b.CadPathOf(a1.Root));
            // 名前の違いは知らせる。無いスロット・番号は見つからない
            Assert.StartsWith("機構 0 番のユニットの名前が違う", t.MechPart(0, "Y", "axis1").Warn);
            Assert.False(t.MechPart(0, "L", "axis3").Found);
            Assert.False(t.MechPart(0, "L", "guide").Found);
            Assert.False(t.MechPart(1, "L", "main").Found);
        }

        [Fact]
        public void チャックの子は子のユニットの動作部を返す()
        {
            var (b, ex) = Build();
            var t = new TimelineTargets(b, ex);
            var claw = byPath["P/Base/Claw"];
            var hit = t.ChuckChild("K", "C");
            Assert.Same(claw, hit.Frame);
            Assert.Null(hit.Warn);
            Assert.Null(t.CheckPath(hit.Frame, "P/Base/Claw", null, "K"));
            Assert.StartsWith("チャックの子 K の親が違う", t.ChuckChild("K", "Q").Warn);
            Assert.False(t.ChuckChild("Z", "C").Found);
        }
    }
}
