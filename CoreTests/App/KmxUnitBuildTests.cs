using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.CoreTests.Frames;
using Kmx.Shared;
using Xunit;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ChuckUnitSetting = Kmx.Core.Settings.ChuckUnitSetting<Kmx.Shared.KmxUnitBuild.UnitDef>;
using ChuckUnit = Kmx.Core.Settings.ChuckUnit<Kmx.Shared.KmxUnitBuild.UnitDef>;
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

            public KmxUnitBuild Build(List<KmxUnitBuild.UnitDef> units, List<UnitActionSetting> actions, List<ExMechSetting> ex = null, KmxUnitBuild.Extras extras = null)
            {
                var b = new KmxUnitBuild(units, actions, ex, p => ByPath.TryGetValue(p, out var f) ? f : null, n => new TestFrame(n), extras);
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

        static KmxUnitBuild.Extras Chuck(string parent, string child) => new()
        {
            chucks = { new ChuckUnitSetting { mechId = "M", name = parent, children = new() { new ChuckUnit { name = child, rate = 1, dir = -1 } } } },
        };

        [Fact]
        public void チャックの子は_チャックの軸の組み直しで動作モデルの所に入れ物を置き_動作モデルをその下へ入れる()
        {
            var t = new Tree();
            t.Add("P/Base", new Vec3(0, 1, 0), Quat.Euler(0, 10, 0));
            var chuck = t.Add("P/Base/Chuck", new Vec3(1, 1, 0), Quat.Euler(0, 30, 0));
            var claw = t.Add("P/Base/Claw", new Vec3(1.2f, 1.1f, 0), Quat.Euler(10, 0, 0));
            var (clawPos, clawRot) = (claw.position, claw.rotation);
            // 7603 のチャックの子と同じ形：同期・動作設定なし・親あり・衝突なし（自分では組み直されない）
            var units = new List<KmxUnitBuild.UnitDef>
            {
                new() { mechId = "M", name = "C", path = "P/Base/Chuck", parent = "P" },
                new() { mechId = "M", name = "K", path = "P/Base/Claw", parent = "P", sync = true },
            };
            var b = t.Build(units, new() { Act("C", 1, 1) }, extras: Chuck("C", "K"));

            // チャックの子が先
            Assert.Equal(new[] { "K", "C" }, b.Units.Select(u => u.Def.name));
            var k = b.Units[0];
            Assert.False(k.hasMotion);
            // 入れ物は動作モデルの元の親の下、動作モデルの位置姿勢に。動作モデルはその真下でローカル 0
            Assert.Same(t.ByPath["P/Base"], k.unitObject.parent);
            Near(clawPos, k.unitObject.position);
            Near(clawRot, k.unitObject.rotation);
            Assert.Same(k.unitObject, claw.parent);
            Near(Vec3.zero, claw.localPosition);
            Near(Quat.identity, claw.localRotation);
            Assert.Single(b.Units[1].chuckChildren);
            Assert.Same(k, b.Units[1].chuckChildren[0].setting);
            Assert.Empty(b.Notes);
        }

        [Fact]
        public void チャックの軸が子のユニットなら_親の組み直しでチャックの子の入れ物を同じ親の下へ移す()
        {
            var t = new Tree();
            t.Add("P/Base", Vec3.zero, Quat.identity);
            var head = t.Add("P/Base/Head", new Vec3(0, 2, 0), Quat.Euler(0, 0, 15));
            var chuck = t.Add("P/Base/Chuck", new Vec3(1, 1, 0), Quat.Euler(0, 30, 0));
            var claw = t.Add("P/Base/Claw", new Vec3(1.2f, 1.1f, 0), Quat.Euler(10, 0, 0));
            var (clawPos, clawRot) = (claw.position, claw.rotation);
            var units = new List<KmxUnitBuild.UnitDef>
            {
                new() { mechId = "M", name = "G", path = "P/Base/Head", parent = "P", children = { new() { name = "C", isUnit = true } } },
                new() { mechId = "M", name = "C", path = "P/Base/Chuck", parent = "P" },
                new() { mechId = "M", name = "K", path = "P/Base/Claw", parent = "P", sync = true },
            };
            var b = t.Build(units, new() { Act("G", 0, 1), Act("C", 1, 1) }, extras: Chuck("C", "K"));

            Assert.Equal(new[] { "K", "C", "G" }, b.Units.Select(u => u.Def.name));
            var (k, c, g) = (b.Units[0], b.Units[1], b.Units[2]);
            // C は G の動作モデルの下。SetChuckParent で K の入れ物も C の入れ物と同じ親（G の動作モデル）の下へ（ワールドは保つ）
            Assert.Same(head, c.unitObject.parent);
            Assert.Same(head, k.unitObject.parent);
            Near(clawPos, k.unitObject.position);
            Near(clawRot, k.unitObject.rotation);
            Assert.Same(k.unitObject, claw.parent);
            Near(clawPos, claw.position);
        }

        [Fact]
        public void 同期機構でバケットのあるチャックの子は親子付けしない()
        {
            var t = new Tree();
            t.Add("P/Base", Vec3.zero, Quat.identity);
            t.Add("P/Base/Chuck", new Vec3(1, 1, 0), Quat.identity);
            var claw = t.Add("P/Base/Claw", new Vec3(1.2f, 1.1f, 0), Quat.identity);
            var units = new List<KmxUnitBuild.UnitDef>
            {
                new() { mechId = "M", name = "C", path = "P/Base/Chuck", parent = "P" },
                new() { mechId = "M", name = "K", path = "P/Base/Claw", parent = "P", sync = true },
            };
            var extras = Chuck("C", "K");
            extras.hasBacket = (m, n) => n == "K";
            var b = t.Build(units, new() { Act("C", 1, 1) }, extras: extras);
            // 並べ替えはチャックの子が先のまま（KMX も外すのは並べ替えの後）。チャックとしては親子付けしない（同期＋バケットなので自分で組み直される）
            Assert.Equal(new[] { "K", "C" }, b.Units.Select(u => u.Def.name));
            Assert.Empty(b.Units[1].chuckChildren);
            Assert.True(b.Units[0].hasMotion);
            Assert.Same(b.Units[0].unitObject, claw.parent);
            Assert.Same(t.ByPath["P/Base"], b.Units[0].unitObject.parent);
        }

        [Fact]
        public void 可動部の整理は_一番上の入れ物だけを機番の下へ移し_印を消す()
        {
            var t = new Tree();
            t.Add("P/Base", new Vec3(0, 1, 0), Quat.Euler(0, 10, 0));
            var arm = t.Add("P/Base/Arm", new Vec3(1, 1, 0), Quat.Euler(0, 40, 0));
            var grip = t.Add("P/Base/Grip", new Vec3(2, 1, 0), Quat.Euler(0, 0, 20));
            var units = new List<KmxUnitBuild.UnitDef>
            {
                new() { mechId = "M", name = "A", path = "P/Base/Arm", parent = "P", children = { new() { name = "B", isUnit = true } } },
                new() { mechId = "M", name = "B", path = "P/Base/Grip", parent = "P" },
                // 動作モデルが無く parent も無い：入れ物は一番上のまま（KMX でも移される）
                new() { mechId = "M", name = "E" },
            };
            var b = t.Build(units, new() { Act("A", 1, 1), Act("B", 0, 0) });
            var (a, bu, e) = (b.Units.Single(u => u.Def.name == "A"), b.Units.Single(u => u.Def.name == "B"), b.Units.Single(u => u.Def.name == "E"));
            var (armPos, armRot, gripPos) = (arm.position, arm.rotation, grip.position);
            var markers = b.Units.Select(u => u.movableMarker).ToList();
            var gone = new List<Kmx.Core.Mechanisms.IFrame>();
            b.DestroyFrame = f => { f.parent = null; gone.Add(f); };

            Assert.Equal(new[] { "A", "B", "E" }, b.OrganizeOrder().Select(u => u.Def.name));
            Assert.True(b.IsTopMost(a));
            Assert.False(b.IsTopMost(bu));   // A の動作モデルの下にある
            Assert.True(b.IsTopMost(e));
            var res = b.Organize();

            var root = b.MechRoots["M"];
            Assert.Equal("#M", root.name);
            Assert.Contains(root.children, c => c.name == "UndefinedUnits");
            Assert.Equal(new[] { "A", "E" }, res.Moved.Select(u => u.Def.name));
            Assert.Same(root, a.unitObject.parent);
            Assert.Same(root, e.unitObject.parent);
            Assert.Same(arm, bu.unitObject.parent);
            // 位置・向きは変わらない
            Near(armPos, arm.position);
            Near(armRot, arm.rotation);
            Near(gripPos, grip.position);
            Assert.True(res.MaxPosDiff < Tol && res.MaxRotDiffDeg < 1e-3);
            // 印は全部消す
            Assert.Equal(markers, gone);
            Assert.All(b.Units, u => Assert.Null(u.movableMarker));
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
