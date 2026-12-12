using System.Collections.Generic;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 試験用の IParallelLinkRig（Godot・Unity に頼らない親子）。Unity の ExMechParallelLinkInfo.Rig と同じ読み書きを、次の親子で組む：
    /// - 各スロット（−1＝主軸、0〜5）に root とモデル。回転中心の指定が無ければ root＝モデル。有る時は、モデルは root の子。
    /// - root の親は動かない（ワールドの姿勢 parentRot だけ持つ）か、ほかのスロットのモデル（ParentSlot。リンクがアームやプレートの子になっている機構がある）。
    /// - 点（ParallelLinkSolver.Pt）はモデルの子：P0＝主軸、P2_0・P4＝アーム1、P2_1・P3＝アーム2、P5_3＝アーム3、P5_4＝プレート。
    ///   初めの位置は、P0＝アーム1 の root、P2_x＝リンク1 の root、P3＝アーム3 の root、P4＝プレートの root、P5_x＝リンク2 の root（Unity の Initialize と同じ）。
    /// 拡大・縮小は持たない（位置はワールドで覚えた物を親の向きで戻すだけ）。主軸の軸の向き（MainAxisIn）は、Unity の InverseTransformPoint の差の代わりに、
    /// 回転だけで直す（拡大が一様なら同じ向き）。
    /// </summary>
    public sealed class TestParallelLinkRig : IParallelLinkRig
    {
        public sealed class Node
        {
            public Node Parent;
            /// <summary>親が無い時の、動かない親のワールドの姿勢</summary>
            public Quat StaticParentRot = Quat.identity;
            /// <summary>親が有る時は親の座標、無い時はワールドの位置</summary>
            public Vec3 LPos;
            public Quat LRot = Quat.identity;

            public Quat ParentRot => Parent != null ? Parent.Rot : StaticParentRot;
            public Vec3 Pos => Parent != null ? Parent.Pos + Parent.Rot * LPos : LPos;
            public Quat Rot => ParentRot * LRot;
            public void SetPos(Vec3 w) => LPos = Parent != null ? Quat.Inverse(Parent.Rot) * (w - Parent.Pos) : w;
            public void SetRot(Quat q) => LRot = Quat.Inverse(ParentRot) * q;

            public static Node World(Vec3 pos, Quat rot, Quat parentRot) => new Node { StaticParentRot = parentRot, LPos = pos, LRot = Quat.Inverse(parentRot) * rot };

            public static Node ChildAt(Node parent, Vec3 worldPos, Quat worldRot)
            {
                var n = new Node { Parent = parent };
                n.SetPos(worldPos);
                n.SetRot(worldRot);
                return n;
            }
        }

        /// <summary>スロット 1 つの組み方（ワールド）</summary>
        public struct SlotDef
        {
            public bool Has;
            public bool RootIsModel;
            public Vec3 RootPos, ModelPos;
            public Quat RootRot, ModelRot, RootParentRot;
            /// <summary>Unity が覚えているローカルの姿勢（有れば、ワールドから戻した物の代わりにそのまま使う。float の丸めまで同じにするため）</summary>
            public Quat? RootLocalRot, ModelLocalRot;
            /// <summary>root の親が、ほかのスロットのモデルの時（スロットの番号）。無ければ動かない親</summary>
            public int? ParentSlot;

            public static SlotDef At(Vec3 pos) => new SlotDef { Has = true, RootIsModel = true, RootPos = pos, ModelPos = pos, RootRot = Quat.identity, ModelRot = Quat.identity, RootParentRot = Quat.identity };
        }

        /// <summary>
        /// 同じ組み方を TestFrame の親子で組み、アプリが使う汎用の Rig（FrameParallelLinkRig）にする（書き出しとの比べを、アプリの道筋で通すため）。
        /// root の親は動かない枠（原点・姿勢 parentRot）か、ほかのスロットのモデル
        /// </summary>
        public static Kmx.Shared.FrameParallelLinkRig FrameRig(SlotDef main, IReadOnlyList<SlotDef> slots, Vec3 mainDir, bool isDouble)
        {
            int count = slots.Count + 1;
            var roots = new Kmx.CoreTests.Frames.TestFrame[count];
            var models = new Kmx.CoreTests.Frames.TestFrame[count];
            for (int i = 0; i < count; i++)
            {
                var s = i == 0 ? main : slots[i - 1];
                if (!s.Has) continue;
                var fixedParent = new Kmx.CoreTests.Frames.TestFrame("Parent" + i) { rotation = s.RootParentRot };
                var r = new Kmx.CoreTests.Frames.TestFrame("Root" + i, fixedParent) { position = s.RootPos, rotation = s.RootRot };
                if (s.RootLocalRot.HasValue) r.localRotation = s.RootLocalRot.Value;
                roots[i] = r;
                if (s.RootIsModel) models[i] = r;
                else
                {
                    var m = new Kmx.CoreTests.Frames.TestFrame("Model" + i, r) { position = s.ModelPos, rotation = s.ModelRot };
                    if (s.ModelLocalRot.HasValue) m.localRotation = s.ModelLocalRot.Value;
                    models[i] = m;
                }
            }
            for (int i = 1; i < count; i++)
            {
                var s = slots[i - 1];
                if (!s.Has || !s.ParentSlot.HasValue) continue;
                roots[i].parent = models[s.ParentSlot.Value + 1];
                if (s.RootLocalRot.HasValue) roots[i].localRotation = s.RootLocalRot.Value;
            }
            var list = new List<Kmx.Shared.FrameParallelLinkRig.Slot>();
            for (int i = 1; i < count; i++) list.Add(new Kmx.Shared.FrameParallelLinkRig.Slot(roots[i], models[i]));
            return new Kmx.Shared.FrameParallelLinkRig(new Kmx.Shared.FrameParallelLinkRig.Slot(roots[0], models[0]), list, mainDir, isDouble,
                n => new Kmx.CoreTests.Frames.TestFrame(n));
        }

        readonly Node[] roots, models;   // 添字＝スロット＋1（0＝主軸）
        readonly bool[] has;
        readonly Node[] pts = new Node[7];
        readonly Vec3 mainDir;
        List<(Vec3 p, Quat r)> saved;

        public TestParallelLinkRig(SlotDef main, IReadOnlyList<SlotDef> slots, Vec3 mainDir, bool isDouble)
        {
            this.mainDir = mainDir;
            int count = slots.Count + 1;
            roots = new Node[count];
            models = new Node[count];
            has = new bool[count];
            for (int i = 0; i < count; i++)
            {
                var s = i == 0 ? main : slots[i - 1];
                has[i] = s.Has;
                if (!s.Has) continue;
                roots[i] = Node.World(s.RootPos, s.RootRot, s.RootParentRot);
                if (s.RootLocalRot.HasValue) roots[i].LRot = s.RootLocalRot.Value;
                models[i] = s.RootIsModel ? roots[i] : Node.ChildAt(roots[i], s.ModelPos, s.ModelRot);
                if (!s.RootIsModel && s.ModelLocalRot.HasValue) models[i].LRot = s.ModelLocalRot.Value;
            }
            // root の親がほかのスロットのモデルの時は、付け替える（ワールドの姿勢はそのまま。ローカルの姿勢は Unity が覚えている物）
            for (int i = 1; i < count; i++)
            {
                var s = slots[i - 1];
                if (!s.Has || !s.ParentSlot.HasValue) continue;
                var parent = models[s.ParentSlot.Value + 1];
                var r = roots[i];
                var child = Node.ChildAt(parent, r.Pos, r.Rot);
                if (s.RootLocalRot.HasValue) child.LRot = s.RootLocalRot.Value;
                if (models[i] == r) models[i] = child;
                else models[i].Parent = child;
                roots[i] = child;
            }
            Node Pt(int slot, int at) => Node.ChildAt(models[slot + 1], roots[at + 1].Pos, Quat.identity);
            pts[ParallelLinkSolver.Pt.P0] = Pt(-1, 0);
            pts[ParallelLinkSolver.Pt.P2_0] = Pt(0, 2);
            pts[ParallelLinkSolver.Pt.P2_1] = Pt(1, 2);
            if (isDouble)
            {
                pts[ParallelLinkSolver.Pt.P3] = Pt(1, 3);
                pts[ParallelLinkSolver.Pt.P4] = Pt(0, 4);
                pts[ParallelLinkSolver.Pt.P5_3] = Pt(3, 5);
                pts[ParallelLinkSolver.Pt.P5_4] = Pt(4, 5);
            }
        }

        Node Root(int slot) => roots[slot + 1];
        Node Main => models[0];

        public bool HasModel(int slot) => slot + 1 >= 0 && slot + 1 < has.Length && has[slot + 1];
        public Vec3 Pos(int slot) => Root(slot).Pos;
        public Quat Rot(int slot) => Root(slot).Rot;
        public Quat LocalRot(int slot) => Root(slot).LRot;
        public Vec3 LocalEuler(int slot) => Root(slot).LRot.eulerAngles;
        public void SetPos(int slot, Vec3 p) => Root(slot).SetPos(p);
        public void SetRot(int slot, Quat q) => Root(slot).SetRot(q);
        public void SetLocalRot(int slot, Quat q) => Root(slot).LRot = q;
        public void SetLocalEuler(int slot, Vec3 e) => Root(slot).LRot = Quat.Euler(e);
        public Vec3 Point(int pt) => pts[pt].Pos;

        public Quat MainLocalRot
        {
            get => Main.LRot;
            set => Main.LRot = value;
        }

        public Quat MainRootLocalRot
        {
            get => roots[0].LRot;
            set => roots[0].LRot = value;
        }

        public Vec3 MainRootLocalEuler => roots[0].LRot.eulerAngles;
        public Vec3 MainAxisWorld => (Main.Rot * mainDir).normalized;
        public Vec3 MainAxisIn(int slot) => (Quat.Inverse(Root(slot).Rot) * (Main.Rot * mainDir)).normalized;

        IEnumerable<Node> All()
        {
            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i] == null) continue;
                yield return roots[i];
                if (models[i] != roots[i]) yield return models[i];
            }
        }

        public void SavePoses()
        {
            saved = new List<(Vec3, Quat)>();
            foreach (var n in All()) saved.Add((n.LPos, n.LRot));
        }

        public void RestorePoses()
        {
            if (saved == null) return;
            int i = 0;
            foreach (var n in All())
            {
                n.LPos = saved[i].p;
                n.LRot = saved[i].r;
                i++;
            }
        }
    }
}
