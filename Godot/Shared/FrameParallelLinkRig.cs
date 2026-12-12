using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.Shared
{
    /// <summary>
    /// IFrame の上の IParallelLinkRig（Unity の ExMechParallelLinkInfo.Rig の写し。エンジンに依らない：Godot は NodeFrame、試験は TestFrame）。
    /// - スロット：−1＝主軸の root（回転中心があればピボット）、0〜＝各スロットの root（ピボットがあればピボット、無ければモデル）
    /// - 点（ParallelLinkSolver.Pt）：Unity の Initialize と同じく、新しい枠を作ってモデルの子にし、ワールドの位置を入れる
    ///   （P0＝主軸のモデル・アーム1 の root、P2_0＝アーム1・リンク1、P2_1＝アーム2・リンク1、ダブルは P3＝アーム2・アーム3、P4＝アーム1・プレート、
    ///   P5_3＝アーム3・リンク2、P5_4＝プレート・リンク2）
    /// - 主軸の軸をスロットの向きに直す時は、Unity と同じく InverseTransformPoint の差を長さ 1 にする（大きさが掛かっていても向きが合う）
    /// - 試しの前後の取っておき・戻しは ExMechDiag.Save と同じ：主軸の root・各スロットの root・主軸のモデルの localPosition と localEulerAngles
    /// </summary>
    public sealed class FrameParallelLinkRig : IParallelLinkRig
    {
        /// <summary>スロット 1 つ（モデルが無ければ model＝null）</summary>
        public readonly struct Slot
        {
            public readonly IFrame root, model;
            public Slot(IFrame root, IFrame model)
            {
                this.root = root;
                this.model = model;
            }
        }

        readonly Slot main;
        readonly IReadOnlyList<Slot> slots;
        readonly Vec3 mainDir;
        readonly IFrame[] pts = new IFrame[7];
        List<(IFrame t, Vec3 p, Vec3 e)> saved;

        /// <summary>点の枠（作った物。試験・書き出しで読む）</summary>
        public IReadOnlyList<IFrame> Points => pts;

        /// <param name="create">新しい枠を作る（ワールドの原点・回転なし・親なし。Unity の new GameObject）</param>
        public FrameParallelLinkRig(Slot main, IReadOnlyList<Slot> slots, Vec3 mainDir, bool isDouble, Func<string, IFrame> create)
        {
            this.main = main;
            this.slots = slots;
            this.mainDir = mainDir;
            IFrame Pt(string name, IFrame parent, int at)
            {
                var p = create(name);
                p.parent = parent;
                p.position = slots[at].root.position;
                return p;
            }
            pts[ParallelLinkSolver.Pt.P0] = Pt("Point0", main.model, 0);
            pts[ParallelLinkSolver.Pt.P2_0] = Pt("Point2_0", slots[0].model, 2);
            pts[ParallelLinkSolver.Pt.P2_1] = Pt("Point2_1", slots[1].model, 2);
            if (isDouble)
            {
                pts[ParallelLinkSolver.Pt.P3] = Pt("Point3", slots[1].model, 3);
                pts[ParallelLinkSolver.Pt.P4] = Pt("Point4", slots[0].model, 4);
                pts[ParallelLinkSolver.Pt.P5_3] = Pt("Point5_3", slots[3].model, 5);
                pts[ParallelLinkSolver.Pt.P5_4] = Pt("Point5_4", slots[4].model, 5);
            }
        }

        IFrame Root(int slot) => slot < 0 ? main.root : slots[slot].root;
        IFrame Main => main.model;

        public bool HasModel(int slot) => slot >= 0 && slot < slots.Count && slots[slot].model != null;
        public Vec3 Pos(int slot) => Root(slot).position;
        public Quat Rot(int slot) => Root(slot).rotation;
        public Quat LocalRot(int slot) => Root(slot).localRotation;
        public Vec3 LocalEuler(int slot) => Root(slot).localEulerAngles;
        public void SetPos(int slot, Vec3 p) => Root(slot).position = p;
        public void SetRot(int slot, Quat q) => Root(slot).rotation = q;
        public void SetLocalRot(int slot, Quat q) => Root(slot).localRotation = q;
        public void SetLocalEuler(int slot, Vec3 e) => Root(slot).localEulerAngles = e;
        public Vec3 Point(int pt) => pts[pt].position;

        public Quat MainLocalRot
        {
            get => Main.localRotation;
            set => Main.localRotation = value;
        }

        public Quat MainRootLocalRot
        {
            get => main.root.localRotation;
            set => main.root.localRotation = value;
        }

        public Vec3 MainRootLocalEuler => main.root.localEulerAngles;
        public Vec3 MainAxisWorld => Main.TransformDirection(mainDir).normalized;

        public Vec3 MainAxisIn(int slot)
        {
            var obj = Root(slot);
            var pnt0 = obj.InverseTransformPoint(Main.TransformPoint(Vec3.zero));
            var pnt1 = obj.InverseTransformPoint(Main.TransformPoint(mainDir));
            return (pnt1 - pnt0).normalized;
        }

        public void SavePoses()
        {
            var list = new List<IFrame> { main.root };
            list.AddRange(slots.Where(s => s.model != null).Select(s => s.root));
            list.Add(Main);
            saved = list.Where(t => t != null).Distinct().Select(t => (t, t.localPosition, t.localEulerAngles)).ToList();
        }

        public void RestorePoses()
        {
            if (saved == null) return;
            foreach (var (t, p, e) in saved)
            {
                t.localPosition = p;
                t.localEulerAngles = e;
            }
        }
    }
}
