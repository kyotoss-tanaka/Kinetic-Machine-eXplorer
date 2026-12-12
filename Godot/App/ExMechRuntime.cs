using System.Collections.Generic;
using System.Linq;
using Godot;
using Kmx.Bridge;
using Kmx.Core.Mechanisms;
using Kmx.Shared;

namespace Kmx.App
{
    /// <summary>
    /// 組んだ拡張機構を Core の解き方につなぎ、毎フレーム置き直す（KMX の ExMechScript.Initialize の後半と FixedUpdate の RenewPos）。
    /// 今つないでいるのは並行リンク（ParallelLinkSolver と汎用の FrameParallelLinkRig。ExMechParallelLinkInfo の Initialize・RenewPos と同じ順）。
    /// ピストンクランク・揺動は Core に IFrame の Solver として移るのを待つ（来るまでは動かさない）。
    /// 診断（可動範囲の試し・回る軸の候補）は動きを変えないので、まだ呼ばない
    /// </summary>
    public sealed class ExMechRuntime
    {
        public sealed class Mech
        {
            public KmxUnitBuild.Unit Unit;
            public ParallelLinkSolver Parallel;
            public string Status = "";
        }

        public readonly List<Mech> Mechs = new();

        public ExMechRuntime(KmxUnitBuild build)
        {
            foreach (var u in build.Units.Where(u => u.ex != null))
            {
                var m = new Mech { Unit = u };
                Mechs.Add(m);
                // 非表示で外れた機構（入れ物か腕の入れ物が場面に無い）は動かさない（KMX でも無効の物は FixedUpdate が回らない）
                if (!InScene(u.unitObject) || !InScene(u.ex.exObj))
                {
                    m.Status = "非表示で場面から外れたので動かさない";
                    GD.Print($"[KMX] 機構 {u.Def.name}: {m.Status}");
                    continue;
                }
                switch (u.ex.type)
                {
                    case 3: InitParallel(m); break;
                    case 4: m.Status = "揺動：Core の Solver 待ち（動かさない）"; break;
                    case 5: m.Status = "ピストンクランク：Core の Solver 待ち（動かさない）"; break;
                    default: m.Status = $"種類 {u.ex.type}：まだつないでいない"; break;
                }
                GD.Print($"[KMX] 機構 {u.Def.name}: {m.Status}");
            }
        }

        static bool InScene(IFrame f) => f is NodeFrame nf && GodotObject.IsInstanceValid(nf.Node) && nf.Node.IsInsideTree();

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

        /// <summary>毎フレーム：主軸の今の姿勢から各部品を置く（KMX の FixedUpdate → RenewPos）</summary>
        public void Renew()
        {
            foreach (var m in Mechs)
                m.Parallel?.Renew();
        }
    }
}
