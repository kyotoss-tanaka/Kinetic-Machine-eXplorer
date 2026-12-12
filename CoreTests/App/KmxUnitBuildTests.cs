using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.CoreTests.Frames;
using Kmx.Shared;
using Xunit;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<Kmx.Core.Mechanisms.IFrame>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.CoreTests.App
{
    /// <summary>
    /// ユニットの入れ物と拡張機構の親子（KmxUnitBuild。KMX の ParameterLoader・AxisMotionBase・ExMechScript の写し）を、手で作った木で確かめる
    /// </summary>
    public class KmxUnitBuildTests
    {
        const double Tol = 1e-5;

        sealed class Tree
        {
            public readonly Dictionary<string, TestFrame> ByPath = new();
            public readonly TestFrame Root = new("P");

            public Tree() => ByPath["P"] = Root;

            public TestFrame Add(string path, Vec3 pos, Quat rot)
            {
                var i = path.LastIndexOf('/');
                var f = new TestFrame(path.Substring(i + 1));
                f.parent = ByPath[path.Substring(0, i)];
                f.position = pos;
                f.rotation = rot;
                ByPath[path] = f;
                return f;
            }

            public KmxUnitBuild Build(List<KmxUnitBuild.UnitDef> units, List<UnitActionSetting> actions, List<ExMechSetting> ex = null)
            {
                var b = new KmxUnitBuild(units, actions, ex, p => ByPath.TryGetValue(p, out var f) ? f : null, n => new TestFrame(n));
                b.Build();
                return b;
            }
        }

        static void Near(Vec3 e, Vec3 a) => Assert.True((e - a).magnitude < Tol, $"位置 {e} と {a}");
        static void Near(Quat e, Quat a) => Assert.True(FrameSpec.RotDiff(e, a) < Tol, $"姿勢 {e} と {a}");

        static UnitActionSetting Act(string name, int mode, int axis, int dir = 1) =>
            new() { mechId = "M", name = name, mode = mode, axis = axis, dir = dir };

        [Fact]
        public void 入れ物は動作モデルの位置に入り_動作モデルと子はその下で同じ所に残る()
        {
            var t = new Tree();
            t.Add("P/Base", new Vec3(0, 1, 0), Quat.Euler(0, 10, 0));
            var arm = t.Add("P/Base/Arm", new Vec3(1, 1, 0), Quat.Euler(0, 40, 0));
            var cover = t.Add("P/Base/Cover", new Vec3(1, 2, 0), Quat.Euler(5, 0, 0));
            var grip = t.Add("P/Base/Grip", new Vec3(2, 1, 0), Quat.Euler(0, 0, 20));
            var (armPos, armRot, coverPos, coverRot, gripPos, gripRot) = (arm.position, arm.rotation, cover.position, cover.rotation, grip.position, grip.rotation);

            var units = new List<KmxUnitBuild.UnitDef>
            {
                new() { mechId = "M", name = "A", path = "P/Base/Arm", parent = "P",
                    children = { new() { name = "Cover", path = "P/Base/Cover" }, new() { name = "B", isUnit = true } } },
                new() { mechId = "M", name = "B", path = "P/Base/Grip", parent = "P" },
            };
            var b = t.Build(units, new() { Act("A", 1, 1), Act("B", 0, 0) });

            // 子のユニットが先（SortUnitSettings）
            Assert.Equal(new[] { "B", "A" }, b.Units.Select(u => u.Def.name));
            var a = b.Units[1];
            var bu = b.Units[0];
            // 入れ物は動作モデルの元の親の下、元の位置姿勢
            Assert.Same(t.ByPath["P/Base"], a.unitObject.parent);
            Near(armPos, a.unitObject.position);
            Near(armRot, a.unitObject.rotation);
            // 動作モデルは入れ物の真下でローカル 0
            Assert.Same(a.unitObject, arm.parent);
            Near(Vec3.zero, arm.localPosition);
            Near(Quat.identity, arm.localRotation);
            // 子のモデル・子のユニットは動作モデルの下へ（ワールドは保つ）
            Assert.Same(arm, cover.parent);
            Near(coverPos, cover.position);
            Near(coverRot, cover.rotation);
            Assert.Same(arm, bu.unitObject.parent);
            Assert.Same(bu.unitObject, grip.parent);
            Near(gripPos, grip.position);
            Near(gripRot, grip.rotation);
            // 入れ物の下に MovableObject_機番
            Assert.Contains(bu.unitObject.children, c => c.name == "MovableObject_M");
        }

        [Fact]
        public void 並行リンクの拡張機構の親子と回転中心()
        {
            var t = new Tree();
            t.Add("P/Base", Vec3.zero, Quat.identity);
            var main = t.Add("P/Base/Main", new Vec3(0, 1, 0), Quat.Euler(0, 0, 30));
            var mainCenter = t.Add("P/Base/MainCenter", new Vec3(0, 1.1f, 0), Quat.identity);
            var arm1 = t.Add("P/Base/Arm1", new Vec3(0.2f, 1, 0), Quat.identity);
            var arm1Center = t.Add("P/Base/Arm1/C", new Vec3(0.25f, 1.05f, 0), Quat.identity);
            var arm2 = t.Add("P/Base/Arm2", new Vec3(0.4f, 1, 0), Quat.Euler(0, 0, 10));
            var link1 = t.Add("P/Base/Link1", new Vec3(0.3f, 1.2f, 0), Quat.identity);
            var holder = t.Add("P/Base/Holder", new Vec3(0.3f, 1.3f, 0), Quat.identity);
            var (arm1Pos, arm1Rot, mainPos, mainRot) = (arm1.position, arm1.rotation, main.position, main.rotation);

            var units = new List<KmxUnitBuild.UnitDef>
            {
                new() { mechId = "M", name = "L", path = "P/Base/Main", parent = "P", children = { new() { name = "H", isUnit = true } } },
                new() { mechId = "M", name = "H", path = "P/Base/Holder", parent = "P" },
            };
            var ex = new ExMechSetting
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
            };
            var b = t.Build(units, new() { Act("L", 1, 2), Act("H", 0, 0) }, new() { ex });

            var l = b.Units.Single(u => u.Def.name == "L");
            var m = l.ex;
            Assert.NotNull(m);
            Assert.Equal(3, m.type);
            Assert.False(m.isDouble);
            Assert.Equal(Vec3.forward, m.mainDir);
            // 主軸の回転中心：動作モデルをピボットで包み、主軸はピボット（固定の回転中心はその場に残る）
            Assert.Equal("Main_Pivot", m.mainAxis.model.name);
            Assert.Same(m.mainAxis.model, main.parent);
            Assert.Same(m.driveObject, m.mainAxis.model);
            Near(mainCenter.position, m.mainAxis.model.position);
            Near(mainPos, main.position);
            Near(mainRot, main.rotation);
            Assert.Same(t.ByPath["P/Base"], mainCenter.parent);
            // 作業エリアは入れ物の下
            Assert.Same(l.unitObject, m.workSpace.parent);
            // スロットのモデルは (ExMech) の下へ。アーム1 は回転中心（追従）のピボットを差し込む
            Assert.Equal("L(ExMech)", m.exObj.name);
            Assert.Same(m.exObj, arm2.parent);
            Assert.Same(m.exObj, link1.parent);
            Assert.NotNull(m.axisInfos[0].pivot);
            Assert.Same(m.exObj, m.axisInfos[0].pivot.parent);
            Assert.Same(m.axisInfos[0].pivot, arm1.parent);
            Near(arm1Center.position, m.axisInfos[0].pivot.position);
            Near(arm1Pos, arm1.position);
            Near(arm1Rot, arm1.rotation);
            Assert.Same(arm1, arm1Center.parent);
            // 子のユニットは機構の動作端（単はアーム1 のモデル）へ
            var h = b.Units.Single(u => u.Def.name == "H");
            Assert.Same(arm1, m.parentModel);
            Assert.Same(arm1, h.unitObject.parent);
            Near(new Vec3(0.3f, 1.3f, 0), holder.position);
        }

        [Fact]
        public void 揺動は指令のダミーに主軸の値を入れる()
        {
            var t = new Tree();
            t.Add("P/Base", Vec3.zero, Quat.identity);
            var rod = t.Add("P/Base/Rod", new Vec3(0, 1, 0), Quat.Euler(0, 0, 15));
            t.Add("P/Base/Body", new Vec3(0, 0.8f, 0), Quat.identity);
            t.Add("P/Base/Swing", new Vec3(0.5f, 1, 0), Quat.identity);
            t.Add("P/Base/Link", new Vec3(0.3f, 1, 0), Quat.identity);
            var units = new List<KmxUnitBuild.UnitDef> { new() { mechId = "M", name = "S", path = "P/Base/Rod", parent = "P" } };
            var ex = new ExMechSetting
            {
                mechId = "M", name = "S", type = 4,
                datas = new() { new() { path = "P/Base/Body" }, new() { path = "P/Base/Swing" }, new() { path = "P/Base/Link" } },
            };
            var b = t.Build(units, new() { Act("S", 0, 0) }, new() { ex });
            var m = b.Units[0].ex;
            Assert.Same(rod, m.mainAxis.model);
            Assert.Equal("Rod_Command", m.commandModel.name);
            Assert.Same(m.commandModel, m.driveObject);
            Assert.Same(rod.parent, m.commandModel.parent);
            Near(rod.localPosition, m.commandModel.localPosition);
            Assert.Same(t.ByPath["P/Base/Swing"], m.parentModel);
        }
    }
}
