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
    /// 組立の直下の部品を腕に付ける（ExMechLooseParts。KMX の写し）を、手で作った木で確かめる。
    /// Unity の答え（loose_ユニット名.json）が届いたら、7603 の答えとも比べる
    /// </summary>
    public class ExMechLoosePartsTests
    {
        const double Tol = 1e-5;

        sealed class Tree
        {
            public readonly Dictionary<string, TestFrame> ByPath = new();
            public readonly Dictionary<IFrame, ExMechLooseParts.Box> Boxes = new();
            public readonly TestFrame Root = new("P");

            public Tree() => ByPath["P"] = Root;

            /// <summary>枠を足す。half があれば、その大きさ（半分）のメッシュの箱を原点のまわりに持つ</summary>
            public TestFrame Add(string path, Vec3 pos, Quat rot, Vec3? half = null)
            {
                var i = path.LastIndexOf('/');
                var f = new TestFrame(path.Substring(i + 1));
                f.parent = ByPath[path.Substring(0, i)];
                f.position = pos;
                f.rotation = rot;
                ByPath[path] = f;
                if (half is { } h) Boxes[f] = new ExMechLooseParts.Box(-h, h);
                return f;
            }

            public ExMechLooseParts.Box? Mesh(IFrame f) => Boxes.TryGetValue(f, out var b) ? b : null;
            public IFrame Obj(ExMechChildren c) => c != null && ByPath.TryGetValue(c.path ?? "", out var f) ? f : null;
        }

        static void Near(Vec3 e, Vec3 a) => Assert.True((e - a).magnitude < Tol, $"位置 {e} と {a}");
        static void Near(Quat e, Quat a) => Assert.True(FrameSpec.RotDiff(e, a) < Tol, $"姿勢 {e} と {a}");

        /// <summary>
        /// 組立 Base の下に、腕 2 つ（Arm1・Arm2。x に長い箱）、主軸のモデル（Rod）、腕の子に登録した Bolt と、
        /// 組立の直下の部品（Pipe：Arm1 の上に 1 段だけ入る・Both：両方の腕に同じだけ入る・Floor：どの腕より大きい・Far：どこにも触れない・
        /// Fitting：Pipe にだけ入る）を置く
        /// </summary>
        static (Tree t, ExMechSetting es) Scene()
        {
            var t = new Tree();
            t.Add("P/Base", Vec3.zero, Quat.identity);
            t.Add("P/Base/Rod", new Vec3(0, 0, 1), Quat.identity, new Vec3(0.02f, 0.02f, 0.02f));
            t.Add("P/Base/Arm1", Vec3.zero, Quat.identity, new Vec3(0.1f, 0.02f, 0.02f));
            t.Add("P/Base/Arm2", new Vec3(0.5f, 0, 0), Quat.identity, new Vec3(0.1f, 0.02f, 0.02f));
            t.Add("P/Base/Bolt", new Vec3(-0.05f, 0.03f, 0), Quat.identity, new Vec3(0.01f, 0.01f, 0.01f));
            // y 0.02〜0.04：Arm1 の箱（2mm 広げて y 0.022 まで）に入るのは下の 1 段（9/27 点）
            t.Add("P/Base/Pipe", new Vec3(0.05f, 0.03f, 0), Quat.identity, new Vec3(0.02f, 0.01f, 0.01f));
            // x 0.05〜0.45：x 0.05 の段が Arm1、0.45 の段が Arm2 に入る（9 点ずつ）
            t.Add("P/Base/Both", new Vec3(0.25f, 0, 0), Quat.identity, new Vec3(0.2f, 0.01f, 0.01f));
            t.Add("P/Base/Floor", new Vec3(0, -1, 0), Quat.identity, new Vec3(2, 0.01f, 2));
            t.Add("P/Base/Far", new Vec3(0, 5, 0), Quat.identity, new Vec3(0.01f, 0.01f, 0.01f));
            // y 0.04〜0.05：腕には入らず、Pipe（2mm 広げて y 0.042 まで）にだけ入る（9/27 点）
            t.Add("P/Base/Fitting", new Vec3(0.05f, 0.045f, 0), Quat.identity, new Vec3(0.005f, 0.005f, 0.005f));
            var es = new ExMechSetting
            {
                mechId = "M", name = "S", type = 4,
                datas = new()
                {
                    new() { path = "P/Base/Arm1", children = { new() { path = "P/Base/Bolt", type = 0 } } },
                    new() { path = "P/Base/Arm2" },
                },
                main = new(),
            };
            return (t, es);
        }

        [Fact]
        public void 腕の箱に入る点を数えて一番多い腕に付ける()
        {
            var (t, es) = Scene();
            var plan = ExMechLooseParts.Make(es, t.Obj, t.ByPath["P/Base/Rod"], new List<IFrame>(), new List<IFrame>(), t.Mesh);

            // Pipe は Arm1。Fitting は 1 回目には腕に入らず、2 回目に「Arm1 に付いた Pipe」の分で Arm1
            Assert.Equal(new[] { "Pipe", "Fitting" }, plan.Attach.Select(a => a.part.name));
            Assert.All(plan.Attach, a => Assert.Same(t.ByPath["P/Base/Arm1"], a.link));
            Assert.All(plan.Attach, a => Assert.Equal("datas[0]", a.slot));
            Assert.Equal("Arm1 9/27 点", plan.Attach[0].detail);
            Assert.Equal("Arm1 9/27 点", plan.Attach[1].detail);
            Assert.Equal("P/Base/Pipe", plan.Attach[0].path);
            Assert.Equal("P/Base/Arm1", plan.Attach[0].linkPath);
            // 土台が先、続けて組立の子の順。Far（どこにも触れない）・Bolt（腕の子に登録）・腕は出ない
            Assert.Equal(new[] { "Floor（どの腕より大きい）", "Both（2 つの腕に付いている：Arm1 9・Arm2 9/27 点）" }, plan.Undecided);
        }

        [Fact]
        public void 文と書き出しの名前はnameOfで出す()
        {
            // アプリでは Godot が直したノードの名前ではなく、glTF の元の名前（KMX の名前）を出す
            var (t, es) = Scene();
            string NameOf(IFrame f) => f.name switch { "Pipe" => "配管:1", "Arm1" => "腕.1", "Both" => "両方@1", _ => f.name };
            var plan = ExMechLooseParts.Make(es, t.Obj, t.ByPath["P/Base/Rod"], new List<IFrame>(), new List<IFrame>(), t.Mesh, nameOf: NameOf);
            Assert.Equal("腕.1 9/27 点", plan.Attach[0].detail);
            Assert.Equal("配管:1", plan.Attach[0].partName);
            Assert.Equal("腕.1", plan.Attach[0].linkName);
            Assert.Contains("両方@1（2 つの腕に付いている：腕.1 9・Arm2 9/27 点）", plan.Undecided);
            var msg = ExMechLooseParts.Apply(plan);
            Assert.Contains("配管:1→腕.1（腕.1 9/27 点）", msg);
            var rec = LooseRecord.From("S", plan);
            Assert.Equal("配管:1", rec.attach[0].part);
            Assert.Equal("腕.1", rec.attach[0].link);
        }

        [Fact]
        public void 付け替えてもワールドの位置と向きは変わらない()
        {
            var (t, es) = Scene();
            var pipe = t.ByPath["P/Base/Pipe"];
            var (pos, rot) = (pipe.position, pipe.rotation);
            var plan = ExMechLooseParts.Make(es, t.Obj, t.ByPath["P/Base/Rod"], new List<IFrame>(), new List<IFrame>(), t.Mesh);
            var msg = ExMechLooseParts.Apply(plan);

            Assert.Same(t.ByPath["P/Base/Arm1"], pipe.parent);
            Near(pos, pipe.position);
            Near(rot, pipe.rotation);
            Near(pipe.localPosition, plan.Attach[0].localPos);
            Near(pipe.localRotation, plan.Attach[0].localRot);
            Assert.StartsWith("組立の直下で腕に入っていない部品 2 個を、付いている腕に付けました：Pipe→Arm1（Arm1 9/27 点）、Fitting→Arm1（Arm1 9/27 点）。付けなかった 2 個：", msg);
        }

        [Fact]
        public void 斜めの腕は腕の座標の箱で見る()
        {
            var t = new Tree();
            t.Add("P/Base", Vec3.zero, Quat.identity);
            // 45° 傾けた細長い腕。ワールドの箱なら (0.12, 0.02) も入るが、腕の座標では外
            t.Add("P/Base/Arm", Vec3.zero, Quat.Euler(0, 0, 45), new Vec3(0.2f, 0.01f, 0.01f));
            t.Add("P/Base/Off", new Vec3(0.12f, 0.02f, 0), Quat.identity, new Vec3(0.005f, 0.005f, 0.005f));
            t.Add("P/Base/On", new Vec3(0.106f, 0.106f, 0), Quat.identity, new Vec3(0.005f, 0.005f, 0.005f));
            var es = new ExMechSetting { mechId = "M", name = "S", type = 4, datas = new() { new() { path = "P/Base/Arm" } } };
            var plan = ExMechLooseParts.Make(es, t.Obj, null, new List<IFrame>(), new List<IFrame>(), t.Mesh);
            Assert.Equal(new[] { "On" }, plan.Attach.Select(a => a.part.name));
            Assert.Equal("Arm 27/27 点", plan.Attach[0].detail);
            Assert.Empty(plan.Undecided);
        }

        [Fact]
        public void 子のユニットとほかのユニットは付け先と除く物になる()
        {
            var t = new Tree();
            t.Add("P/Base", Vec3.zero, Quat.identity);
            t.Add("P/Base/Arm", Vec3.zero, Quat.identity, new Vec3(0.1f, 0.02f, 0.02f));
            // 子のユニット（MovableObject_ を持つ入れ物）。腕の上に離れて置く
            var head = t.Add("P/Base/Head", new Vec3(0, 0.3f, 0), Quat.identity);
            t.Add("P/Base/Head/MovableObject_M", new Vec3(0, 0.3f, 0), Quat.identity);
            t.Add("P/Base/Head/Body", new Vec3(0, 0.3f, 0), Quat.identity, new Vec3(0.05f, 0.05f, 0.05f));
            // Head にだけ入る継手と、ほかのユニットの入れ物を含む物（除く）
            t.Add("P/Base/Joint", new Vec3(0, 0.36f, 0), Quat.identity, new Vec3(0.01f, 0.01f, 0.01f));
            var other = t.Add("P/Base/Other", new Vec3(0, 0, 0), Quat.identity, new Vec3(0.01f, 0.01f, 0.01f));
            var es = new ExMechSetting { mechId = "M", name = "S", type = 4, datas = new() { new() { path = "P/Base/Arm" } } };
            var plan = ExMechLooseParts.Make(es, t.Obj, null, new List<IFrame> { head }, new List<IFrame> { other }, t.Mesh);
            Assert.Equal(new[] { "Joint" }, plan.Attach.Select(a => a.part.name));
            Assert.Same(head, plan.Attach[0].link);
            Assert.Equal("childUnit", plan.Attach[0].slot);
        }

        [Fact]
        public void 読み込みの中で拡張機構を組んだ後に付け替える()
        {
            var (t, es) = Scene();
            var pipe = t.ByPath["P/Base/Pipe"];
            var pos = pipe.position;
            var units = new List<KmxUnitBuild.UnitDef> { new() { mechId = "M", name = "S", path = "P/Base/Rod", parent = "P" } };
            var b = new KmxUnitBuild(units, new() { new() { mechId = "M", name = "S", mode = 0, axis = 0, dir = 1 } }, new() { es },
                p => t.ByPath.TryGetValue(p, out var f) ? f : null, n => new TestFrame(n)) { MeshBounds = t.Mesh };
            b.Build();
            var ex = b.Units[0].ex;
            Assert.NotNull(ex.loosePlan);
            // 腕は (ExMech) の下へ、Pipe はその腕の下へ（付け替える前の path で残す）
            Assert.Same(t.ByPath["P/Base/Arm1"], pipe.parent);
            Assert.Same(ex.exObj, t.ByPath["P/Base/Arm1"].parent);
            Near(pos, pipe.position);
            Assert.Equal("P/Base/Pipe", ex.loosePlan.Attach[0].path);
            Assert.Contains(ex.details, d => d.StartsWith("組立の直下で腕に入っていない部品 2 個", System.StringComparison.Ordinal));
            Assert.DoesNotContain(b.Notes, n => n.Contains("ExMechLooseParts"));
        }
    }
}
