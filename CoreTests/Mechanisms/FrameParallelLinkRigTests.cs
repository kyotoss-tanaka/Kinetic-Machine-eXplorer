using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.CoreTests.Frames;
using Kmx.Shared;
using Xunit;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// アプリが使う汎用の Rig（FrameParallelLinkRig。IFrame の上）を、試験用の親子（TestParallelLinkRig）と同じ手の形で動かし、同じ置き方になるかを見る。
    /// Unity の書き出しとの比べは TestParallelLinkRig のまま（FrameParallelLinkRig は親子を枠で持つので float の丸めが違い、
    /// 7603 の書き出しでは一直線から 6〜9° の所で表のプレートの角度が 0.001〜0.0016° 違った。許しの 0.001° を少し超える）
    /// </summary>
    public class FrameParallelLinkRigTests
    {
        static (ParallelLinkSolver frame, ParallelLinkSolver test, FrameParallelLinkRig fr, TestParallelLinkRig tr) Make(Vec3 axis, Vec3 m, Vec3[] slotPos)
        {
            bool dbl = slotPos.Length == 6;
            TestFrame At(string name, Vec3 p) => new(name) { position = p };
            var main = At("Main", m);
            var slots = slotPos.Select((p, i) =>
            {
                var f = At("Slot" + i, p);
                return new FrameParallelLinkRig.Slot(f, f);
            }).ToList();
            var fr = new FrameParallelLinkRig(new FrameParallelLinkRig.Slot(main, main), slots, axis, dbl, n => new TestFrame(n));
            var frame = new ParallelLinkSolver(fr, dbl, axis, slots.Count);
            frame.Initialize();

            var tr = new TestParallelLinkRig(TestParallelLinkRig.SlotDef.At(m), slotPos.Select(TestParallelLinkRig.SlotDef.At).ToList(), axis, dbl);
            var test = new ParallelLinkSolver(tr, dbl, axis, slotPos.Length);
            test.Initialize();
            return (frame, test, fr, tr);
        }

        static void Same(IParallelLinkRig a, IParallelLinkRig b, int slots, float angle)
        {
            for (int i = -1; i < slots; i++)
            {
                Assert.True((a.Pos(i) - b.Pos(i)).magnitude < 1e-5f, $"{angle}° スロット{i} の位置 {a.Pos(i)} と {b.Pos(i)}");
                Assert.True(FrameSpec.RotDiff(a.Rot(i), b.Rot(i)) < 1e-5, $"{angle}° スロット{i} の姿勢 {a.Rot(i)} と {b.Rot(i)}");
            }
        }

        public static IEnumerable<object[]> Shapes()
        {
            // 単：平行四辺形（主軸 Z）
            yield return new object[] { "単", new Vec3(0, 0, 1), Vec3.zero, new[] { new Vec3(0.1f, 0, 0), new Vec3(0, 0.3f, 0), new Vec3(0.1f, 0.3f, 0) } };
            // 単：リンク1 が軸の向きにずれた形
            yield return new object[] { "単・軸ずれ", new Vec3(0, 0, 1), Vec3.zero, new[] { new Vec3(0.1f, 0, 0), new Vec3(0, 0.3f, 0.02f), new Vec3(0.12f, 0.3f, 0.02f) } };
            // ダブル：アーム3 はアーム2 に、プレートはアーム1 に付く
            yield return new object[] { "ダブル", new Vec3(0, 0, 1), Vec3.zero, new[]
            {
                new Vec3(0.1f, 0, 0), new Vec3(0, 0.3f, 0), new Vec3(0.1f, 0.3f, 0),
                new Vec3(0.05f, 0.3f, 0), new Vec3(0.1f, 0.1f, 0), new Vec3(0.15f, 0.25f, 0),
            } };
        }

        [Theory]
        [MemberData(nameof(Shapes))]
        public void 試験用の親子と同じに置く(string name, Vec3 axis, Vec3 m, Vec3[] slotPos)
        {
            var (frame, test, fr, tr) = Make(axis, m, slotPos);
            Assert.Equal(test.MethodName, frame.MethodName);
            Assert.Equal(test.hasTable, frame.hasTable);
            foreach (var a in new[] { 0f, 15f, 30f, -20f, 60f, -45f })
            {
                frame.PlaceAt(a);
                test.PlaceAt(a);
                Assert.Equal(test.solveOk, frame.solveOk);
                Same(fr, tr, slotPos.Length, a);
                // 連結点は外れない
                Assert.True((fr.Point(ParallelLinkSolver.Pt.P2_0) - fr.Point(ParallelLinkSolver.Pt.P2_1)).magnitude < 1e-4f, $"{name} {a}° リンク1 が外れる");
            }
        }

        [Fact]
        public void 試しの後は元の姿勢に戻す()
        {
            var (frame, _, fr, _) = Make(new Vec3(0, 0, 1), Vec3.zero, new[] { new Vec3(0.1f, 0, 0), new Vec3(0, 0.3f, 0), new Vec3(0.1f, 0.3f, 0) });
            var before = Enumerable.Range(-1, 4).Select(i => (fr.Pos(i), fr.Rot(i))).ToList();
            frame.Trial(() => frame.PlaceAt(40f));
            var after = Enumerable.Range(-1, 4).Select(i => (fr.Pos(i), fr.Rot(i))).ToList();
            for (int i = 0; i < before.Count; i++)
            {
                Assert.True((before[i].Item1 - after[i].Item1).magnitude < 1e-6f);
                Assert.True(FrameSpec.RotDiff(before[i].Item2, after[i].Item2) < 1e-5);
            }
        }
    }
}
