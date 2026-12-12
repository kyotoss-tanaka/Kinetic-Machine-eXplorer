using System.Collections.Generic;
using System.Linq;
using Godot;
using Kmx.Bridge;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.Shared;

namespace Kmx.App
{
    /// <summary>
    /// 組んだ拡張機構を Core の解き方につなぎ、毎フレーム置き直す（KMX の ExMechScript.Initialize の後半と FixedUpdate の RenewPos）。
    /// 並行リンクは ParallelLinkSolver と汎用の FrameParallelLinkRig（ExMechParallelLinkInfo の Initialize・RenewPos と同じ順）。
    /// ピストンクランク・揺動は FrameStrokeRig（Core の PistonCrankSolver・SwingSolver を ExMechPistonCrankInfo／ExMechSwingInfo の Initialize・RenewPos と同じ順で置く）。
    /// 診断（可動範囲の試し・回る軸の候補）は動きを変えないので、まだ呼ばない
    /// </summary>
    public sealed class ExMechRuntime
    {
        public sealed class Mech
        {
            public KmxUnitBuild.Unit Unit;
            public ParallelLinkSolver Parallel;
            /// <summary>ピストンクランク・揺動の毎フレームの置き直し（Core の Renew）</summary>
            public System.Action Renew;
            /// <summary>ピストンクランク・揺動の Rig（作れなかった時も理由を持つ）</summary>
            public FrameStrokeRig Stroke;
            /// <summary>機構を動かしている（解けてつないだ）。false の時は Status が動かない理由</summary>
            public bool Running => !Inactive && ((Parallel?.linkSolverReady ?? false) || Renew != null);
            /// <summary>非表示で場面から外れた（動かさない）</summary>
            public bool Inactive;
            public string Status = "";
        }

        public readonly List<Mech> Mechs = new();

        public Mech Of(KmxUnitBuild.Unit u) => Mechs.FirstOrDefault(m => m.Unit == u);

        /// <summary>
        /// 機構 1 つを Core の解き方につなぐ（KMX の ExMechScript.Start → Initialize の後半）。
        /// KMX と同じく、組む途中（ユニットの繰り返しの区切り）で呼ぶ。非表示はまだ当てていないので、隠れる部品の位置も読める
        /// </summary>
        public Mech Init(KmxUnitBuild.Unit u)
        {
            var m = new Mech { Unit = u };
            Mechs.Add(m);
            switch (u.ex.type)
            {
                case 3: InitParallel(m); break;
                case 4: InitStroke(m); break;
                case 5: InitStroke(m); break;
                default: m.Status = $"種類 {u.ex.type}：まだつないでいない"; break;
            }
            GD.Print($"[KMX] 機構 {u.Def.name}: {m.Status}");
            return m;
        }

        /// <summary>
        /// 非表示を当てた後：入れ物か腕の入れ物が場面から外れた（見えなくなった）機構は動かさない（KMX でも無効の物は FixedUpdate が回らない）
        /// </summary>
        public void ApplyHidden()
        {
            foreach (var m in Mechs)
            {
                var u = m.Unit;
                if (InScene(u.unitObject) && InScene(u.ex.exObj)) continue;
                m.Inactive = true;
                m.Status = "非表示で場面から外れたので動かさない";
                GD.Print($"[KMX] 機構 {u.Def.name}: {m.Status}");
            }
        }

        // 非表示の中の機構は、部品を残しても見えなくしただけ（KMX の無効と同じく動かさない）
        static bool InScene(IFrame f) => f is NodeFrame nf && GodotObject.IsInstanceValid(nf.Node) && nf.Node.IsInsideTree() && nf.Node.IsVisibleInTree();

        void InitParallel(Mech m)
        {
            var ex = m.Unit.ex;
            bool Has(int i) => i < ex.axisInfos.Count && ex.axisInfos[i].model != null;
            // 必須のモデル（単：アーム1・アーム2・リンク1、ダブル：＋アーム3・プレート・リンク2）。欠けていれば動かさない（KMX と同じ）
            if (ex.mainAxis.model == null || !Has(0) || !Has(1) || !Has(2) || (ex.isDouble && (!Has(3) || !Has(4) || !Has(5))))
            {
                m.Status = "並行リンク：必須のモデルが割り付けられていないので動かさない";
                return;
            }
            var slots = ex.axisInfos.Select(a => new FrameParallelLinkRig.Slot(a.model != null ? a.root : null, a.model)).ToList();
            var rig = new FrameParallelLinkRig(new FrameParallelLinkRig.Slot(ex.mainAxis.root, ex.mainAxis.model), slots, ex.mainDir, ex.isDouble, NodeFrame.Create);
            m.Parallel = new ParallelLinkSolver(rig, ex.isDouble, ex.mainDir, ex.axisInfos.Count);
            m.Status = "並行リンク：" + m.Parallel.Initialize() + $"（{m.Parallel.MethodName}）";
        }

        /// <summary>ピストンクランク・揺動（KMX の ExMechPistonCrankInfo／ExMechSwingInfo の Initialize。置き方は FrameStrokeRig）</summary>
        static void InitStroke(Mech m)
        {
            var rig = FrameStrokeRig.FromUnit(m.Unit);
            m.Stroke = rig;
            m.Status = (rig.kind == FrameStrokeRig.Kind.Piston ? "ピストンクランク：" : "揺動：") + rig.Status;
            if (rig.Ready) m.Renew = () => rig.Renew(out _, out _, out _);
        }

        /// <summary>毎フレーム：主軸の今の姿勢から各部品を置く（KMX の FixedUpdate → RenewPos）</summary>
        public void Renew()
        {
            foreach (var m in Mechs)
            {
                if (m.Inactive) continue;
                m.Parallel?.Renew();
                m.Renew?.Invoke();
            }
        }
    }
}
