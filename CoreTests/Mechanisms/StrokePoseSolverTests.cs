using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.CoreTests.Frames;
using Kmx.Shared;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// ピストンクランク・揺動の部品を置く所（Core の PistonCrankSolver・SwingSolver の Setup・Renew。refine-URP 56a4d85）を、
    /// Unity の答えの "pose"（置いた後の各スロットの様子）と比べる。pose の input のスロット・作業エリア・指令のモデルの姿勢で TestFrame を組み、
    /// Godot と同じ FrameStrokeRig（Unity の Initialize と同じ順：drive.Capture → TryGetPoint → TryDir → ChooseAxis → Geom → Setup）で置いてから、
    /// ExMechTestRecord.StrokePose と同じく指令のモデルをロッドの向きへストローク分動かして Renew し、スロットの root・モデルのワールドの位置・姿勢を比べる。
    /// 可動範囲（lo・hi）と回る軸の候補の座標（frames）は、答えの input の値を使う（pose の input に rangeLocal・回転中心の部品の姿勢が無いため）
    /// </summary>
    public class StrokePoseSolverTests
    {
        readonly ITestOutputHelper _out;
        public StrokePoseSolverTests(ITestOutputHelper output) => _out = output;

        /// <summary>位置の許し（m）・角度の許し（°）。unity-コーダ君の .NET での最大は 0.61µm・0.00009°</summary>
        const double LengthTol = 2e-6, AngleTolDeg = 1e-3;

        /// <summary>pose の input で組んだ部品</summary>
        sealed class Scene
        {
            public TestFrame WorkSpace, Command;
            public readonly Dictionary<string, (TestFrame root, TestFrame model)> Slots = new();

            public SlotFrames Slot(string name, Vec3 point)
            {
                if (Slots.TryGetValue(name, out var s)) return new SlotFrames { root = s.root, model = s.model };
                // モデルの無いスロット：回転中心の部品の原点を見るだけ（答えの基準点に置く）
                return new SlotFrames { pivot = new TestFrame(name + "_pivot") { position = point } };
            }
        }

        /// <summary>
        /// 姿勢をワールドに置いた枠。withParent の時だけ、親の姿勢だけを持つ動かない親を付ける（指令のモデル：driveAxisLocal・localPosition が親のローカルのため）。
        /// それ以外は親を付けない（TestFrame は float なので、要らない親を挟むと往復の丸めで 1µm 近くずれる）
        /// </summary>
        static TestFrame Place(ExMechRecord.Pose p, bool withParent = false)
        {
            var parent = withParent ? new TestFrame(p.Name + "_parent") { rotation = p.ParentRot } : null;
            return new TestFrame(p.Name, parent) { position = p.Pos, rotation = p.Rot };
        }

        static Scene Build(ExMechRecord pose)
        {
            var sc = new Scene { WorkSpace = Place(pose.WorkSpace) };
            var cmd = ExMechRecord.Obj(pose.InputFields, "ExMechInfo.commandModel");
            foreach (var s in pose.InputSlots.Where(s => s.HasModel))
            {
                // 指令のモデルである root だけ親の向きを持たせる（driveAxisLocal・localPosition が親のローカル）
                var root = Place(s.Root, withParent: s.Root.Name == cmd.Name);
                var model = s.RootIsModel ? root : new TestFrame(s.Model.Name, root) { position = s.Model.Pos, rotation = s.Model.Rot };
                sc.Slots[s.Name] = (root, model);
            }
            // スロットの root の親が別のスロットのモデルなら、その下に入れる（ワールドは保つ）
            foreach (var s in pose.InputSlots.Where(s => s.HasModel && s.Root.Parent != null))
            {
                var owner = sc.Slots.FirstOrDefault(x => x.Key != s.Name && x.Value.model.name == s.Root.Parent);
                if (owner.Value.model != null) sc.Slots[s.Name].root.parent = owner.Value.model;
            }
            // 指令のモデル：スロットの root かモデルと同じ物ならそれ、違えば別に置く（揺動のダミー）
            sc.Command = sc.Slots.Values.SelectMany(x => new[] { x.root, x.model }).FirstOrDefault(f => f.name == cmd.Name) ?? Place(cmd, withParent: true);
            return sc;
        }

        static double Deg(double rad) => rad * 180 / Math.PI;

        /// <summary>刻みごとに Renew してスロットの様子を答えと比べる。違いを d に足し、最大の差を返す</summary>
        static (double pos, double rot) CompareSamples(ExMechRecord pose, Scene sc, StrokeDrive drive, Vec3 dir0, Func<(bool moved, float stroke, float th, bool ok)> renew, List<string> d)
        {
            double maxPos = 0, maxRot = 0;
            var parent = sc.Command.parent;
            foreach (var smp in pose.Samples)
            {
                // ExMechTestRecord.StrokePose：指令のモデルをロッドの向きへ s だけ動かす
                var w = dir0 * smp.Value;
                sc.Command.localPosition = drive.initExPos + (parent != null ? parent.InverseTransformVector(w) : w);
                var (moved, stroke, th, ok) = renew();
                bool solveOk = ok;   // Unity：RenewPos の solveOk（Renew が解けなければ部品は動かさず ok＝false）
                string at = $"ストローク {smp.Value * 1000:0.###}mm";
                if (solveOk != smp.Ok) d.Add($"{at}: 解けたかが違う（答え {smp.Ok}・こちら {solveOk}）");
                if (moved)
                {
                    var dp = Math.Abs(stroke * 1000f - smp.NowPos.x) / 1000;
                    if (dp > LengthTol) d.Add($"{at}: ストロークが {dp * 1000:0.######}mm 違う");
                    var dt = Math.Abs(th - smp.NowAngle.z);
                    if (dt > AngleTolDeg) d.Add($"{at}: 角度が {dt:0.######}° 違う");
                }
                foreach (var s in smp.Slots.Where(s => s.HasModel))
                {
                    if (!sc.Slots.TryGetValue(s.Name, out var f)) continue;
                    foreach (var (what, e, a) in new[] { ("root", s.Root, f.root), ("モデル", s.Model, f.model) })
                    {
                        double p = (e.Pos - a.position).magnitude, r = FrameSpec.RotDiff(e.Rot, a.rotation);
                        maxPos = Math.Max(maxPos, p);
                        maxRot = Math.Max(maxRot, r);
                        if (p > LengthTol) d.Add($"{at} {s.Name} {what}: 位置が {p * 1000:0.######}mm 違う");
                        if (r > AngleTolDeg) d.Add($"{at} {s.Name} {what}: 向きが {r:0.######}° 違う");
                    }
                }
            }
            return (maxPos, maxRot);
        }

        static void Near(List<string> d, string what, Vec3 e, Vec3 a)
        {
            var x = (e - a).magnitude;
            if (x > LengthTol) d.Add($"{what}が {x * 1000:0.######}mm 違う（答え {e}・こちら {a}）");
        }

        /// <summary>Rig（Godot と同じ FrameStrokeRig）で置いて、基準点・ロッドの向きも答えと比べる</summary>
        static List<string> CompareRig(ExMechRecord pose, Scene sc, StrokeDrive drive, FrameStrokeRig.Parts p, bool piston,
            (Vec3 a, Vec3 b, Vec3 c, Vec3 dir0) want, string[] names, out (double pos, double rot) max)
        {
            var d = new List<string>();
            max = (0, 0);
            var rig = piston ? FrameStrokeRig.Piston(p) : FrameStrokeRig.Swing(p);
            if (p.a.TryGetPoint(out var a)) Near(d, names[0], want.a, a);
            if (p.b.TryGetPoint(out var b)) Near(d, names[1], want.b, b);
            if (p.c.TryGetPoint(out var c)) Near(d, names[2], want.c, c);
            if (!rig.Ready) { d.Add("置けない：" + rig.Status); return d; }
            Near(d, "ロッドの向き", want.dir0, rig.Dir0);
            max = CompareSamples(pose, sc, drive, rig.Dir0, () =>
            {
                bool moved = rig.Renew(out var s, out var th, out var ok);
                return (moved, s, th, ok);
            }, d);
            return d;
        }

        public static List<string> ComparePiston(string file, out (double pos, double rot) max)
        {
            max = (0, 0);
            var rec = PistonRecord.Load(file);
            var pose = ExMechRecord.LoadPose(file, "piston");
            if (pose == null) return new List<string>();
            var sc = Build(pose);
            var drive = new StrokeDrive { command = sc.Command, driveAxisLocal = ExMechRecord.Vec(pose.InputFields, "ExMechPistonCrankInfo.driveAxisLocal") };
            var p = new FrameStrokeRig.Parts
            {
                frame = sc.WorkSpace, drive = drive,
                a = sc.Slot("axis0", rec.J0), b = sc.Slot("axis1", rec.C), c = sc.Slot("axis2", rec.K0),
                range = (pose.Lo, pose.Hi), frames = rec.Frames,
            };
            return CompareRig(pose, sc, drive, p, true, (rec.J0, rec.C, rec.K0, rec.Dir0), new[] { "J0 ", "C ", "K0 " }, out max);
        }

        public static List<string> CompareSwing(string file, out (double pos, double rot) max)
        {
            max = (0, 0);
            var rec = SwingRecord.Load(file);
            var pose = ExMechRecord.LoadPose(file, "swing");
            if (pose == null) return new List<string>();
            var sc = Build(pose);
            if (!sc.Slots.TryGetValue("main", out var main)) return new List<string> { "主軸のモデル（ロッド）が無い" };
            var drive = new StrokeDrive { command = sc.Command, driveAxisLocal = ExMechRecord.Vec(pose.InputFields, "ExMechSwingInfo.driveAxisLocal") };
            var p = new FrameStrokeRig.Parts
            {
                frame = sc.WorkSpace, drive = drive,
                a = sc.Slot("axis0", rec.A), b = sc.Slot("axis1", rec.C), c = sc.Slot("axis2", rec.J0), rod = main.model,
                range = (pose.Lo, pose.Hi), frames = rec.Frames,
            };
            return CompareRig(pose, sc, drive, p, false, (rec.A, rec.C, rec.J0, rec.Dir0), new[] { "A ", "C ", "J0 " }, out max);
        }

        void Run(string prefix, string sub, Func<string, (List<string> d, (double pos, double rot) max)> compare)
        {
            var files = TestRecords.Find(prefix + "_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            int bad = 0, compared = 0;
            for (int i = 0; i < files.Count; i++)
            {
                string name = TestRecords.Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                if (ExMechRecord.LoadPose(files[i], prefix) == null) { _out.WriteLine($"{name}: pose 無し"); continue; }
                compared++;
                var (d, max) = compare(files[i]);
                _out.WriteLine($"{name}: 違い {d.Count}（位置の差最大 {max.pos * 1e6:0.###}µm・向き {max.rot:0.######}°）");
                if (d.Count > 0)
                {
                    bad++;
                    foreach (var x in d.Take(15)) _out.WriteLine("  " + x);
                }
            }
            _out.WriteLine($"比べたファイル {compared}・違いのあるファイル {bad}");
            Assert.Equal(0, bad);
        }

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.Mech7603BeforeCore)]
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void ピストンクランクの部品を置く所がUnityと同じ(string sub) =>
            Run("piston", sub, f => (ComparePiston(f, out var m), m));

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.Mech7603BeforeCore)]
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void 揺動の部品を置く所がUnityと同じ(string sub) =>
            Run("swing", sub, f => (CompareSwing(f, out var m), m));
    }
}
