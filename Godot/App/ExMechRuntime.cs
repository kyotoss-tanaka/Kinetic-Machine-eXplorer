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
    /// ピストンクランク・揺動は Core の PistonCrankSolver・SwingSolver（refine-URP 56a4d85）を NodeFrame で Setup・Renew する（ExMechPistonCrankInfo／ExMechSwingInfo の Initialize・RenewPos と同じ順）。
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
                case 4: InitSwing(m); break;
                case 5: InitPiston(m); break;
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


        /// <summary>
        /// 揺動・ピストンクランクの可動範囲（KMX の ExMechScript.StrokeRangeLocal）：動作表の目標・開始位置と KMXTool の可動範囲（useStroke）を、
        /// MotionInternal が指令のモデルに書くのと同じ localPosition（軸×(値×向き＋オフセット)/1000）にする。動作表が回転の時は動作表を使わない
        /// </summary>
        static (Vec3 axis, List<Vec3> range, string source) StrokeRangeLocal(KmxUnitBuild.Unit u)
        {
            var range = new List<Vec3>();
            var s = u.action;
            var axisVec = u.ex.mainAxisVector;
            if (s == null) return (Vec3.right, range, "動作設定なし");
            var notes = new List<string>();
            var actions = s.actions;
            if (u.ex.isMainRotate) notes.Add("動作表は回転（度）なので使わない");
            else if (actions != null && actions.Count > 0)
            {
                foreach (var a in actions)
                {
                    var d = a.dir == 0 ? 1 : a.dir;
                    range.Add(axisVec * ((a.target * d + a.offset) / 1000f));
                    range.Add(axisVec * (((a.target - a.stroke) * d + a.offset) / 1000f));
                }
                notes.Add($"動作表 {actions.Count} 行");
            }
            if (s.useStroke && s.strokeMax > s.strokeMin)
            {
                var first = actions != null && actions.Count > 0 ? actions[0] : null;
                var d = first == null || first.dir == 0 ? 1 : first.dir;
                var off = first?.offset ?? 0f;
                range.Add(axisVec * ((s.strokeMin * d + off) / 1000f));
                range.Add(axisVec * ((s.strokeMax * d + off) / 1000f));
                notes.Add($"KMXTool の可動範囲 {s.strokeMin:0.#}〜{s.strokeMax:0.#}mm");
            }
            return (axisVec, range, notes.Count > 0 ? string.Join("・", notes) : "動作表・可動範囲なし");
        }

        static SlotFrames Slot(KmxUnitBuild.Axis a) => new SlotFrames { root = a?.root, model = a?.model, pivot = a?.pivotSource };

        StrokeDrive Drive(KmxUnitBuild.Unit u, out string rangeSource)
        {
            var (axis, range, source) = StrokeRangeLocal(u);
            rangeSource = source;
            var drive = new StrokeDrive { command = u.ex.commandModel, driveAxisLocal = axis, rangeLocal = range };
            drive.Capture();
            return drive;
        }

        static (float lo, float hi) Range(StrokeDrive drive, Vec3 dir0, float len)
        {
            if (drive.TryRange(dir0, out var lo, out var hi)) return (lo, hi);
            var r = len * PistonCrankSolver.FallbackRangeRatio;
            return (-r, r);
        }

        /// <summary>ピストンクランク（KMX の ExMechPistonCrankInfo.Initialize と同じ順）</summary>
        void InitPiston(Mech m)
        {
            var ex = m.Unit.ex;
            const string kind = "ピストンクランク：";
            if (ex.axisInfos.Count < 3) { m.Status = kind + "コンロッド・クランク・連結ピンの 3 つが要るので動かさない"; return; }
            if (ex.commandModel == null) { m.Status = kind + "指令のモデル（ロッド）が無いので動かさない"; return; }
            var drive = Drive(m.Unit, out var rangeSource);
            var rod = Slot(ex.axisInfos[0]);
            var crank = Slot(ex.axisInfos[1]);
            var pin = Slot(ex.axisInfos[2]);
            if (!rod.TryGetPoint(out var j0) || !rod.HasModel) { m.Status = kind + "コンロッドのモデルが無いので動かさない"; return; }
            if (!crank.TryGetPoint(out var c) || !crank.HasModel) { m.Status = kind + "クランクのモデルが無いので動かさない"; return; }
            if (!pin.TryGetPoint(out var k0)) { m.Status = kind + "連結ピンのモデルか回転中心が無いので動かさない"; return; }
            if (!drive.TryDir(out var dir0)) { m.Status = kind + "ロッドの動く向きが取れないので動かさない"; return; }
            var (lo, hi) = Range(drive, dir0, PistonCrankSolver.LenJC(j0, c));
            var choice = PistonCrankSolver.ChooseAxis(j0, c, k0, dir0, lo, hi, SlotFrames.Frames(rod, crank, pin));
            if (choice.fail != null) { m.Status = kind + "解けない（" + choice.fail + "）"; return; }
            var geom = new PistonCrankSolver.Geom(j0, c, k0, choice.axis, dir0);
            if (!geom.Valid) { m.Status = kind + "連結ピンがクランクの回る軸の上にあり解けない"; return; }
            var solver = new PistonCrankSolver(new PistonCrankSolver.Parts { frame = ex.workSpace, rod = rod, crank = crank, pin = pin, drive = drive });
            solver.Setup(geom);
            m.Renew = () => solver.Renew(out _, out _, out _);
            m.Status = kind + $"動かす（回る軸 {choice.ChosenName}・可動範囲 {lo * 1000f:0.#}〜{hi * 1000f:0.#}mm［{rangeSource}］）";
        }

        /// <summary>揺動（KMX の ExMechSwingInfo.Initialize と同じ順）</summary>
        void InitSwing(Mech m)
        {
            var ex = m.Unit.ex;
            const string kind = "揺動：";
            if (ex.axisInfos.Count < 3) { m.Status = kind + "直動軸本体・揺動アーム・リンクの 3 つが要るので動かさない"; return; }
            if (ex.commandModel == null) { m.Status = kind + "指令のモデル（ダミー）が無いので動かさない"; return; }
            if (ex.mainAxis?.model == null) { m.Status = kind + "主軸のモデル（ロッド）が無いので動かさない"; return; }
            var drive = Drive(m.Unit, out var rangeSource);
            var body = Slot(ex.axisInfos[0]);
            var arm = Slot(ex.axisInfos[1]);
            var link = Slot(ex.axisInfos[2]);
            if (!body.TryGetPoint(out var a)) { m.Status = kind + "直動軸本体のモデルか回転中心が無いので動かさない"; return; }
            if (!arm.TryGetPoint(out var c)) { m.Status = kind + "揺動アームのモデルか回転中心が無いので動かさない"; return; }
            if (!link.TryGetPoint(out var j0)) { m.Status = kind + "リンクのモデルか回転中心が無いので動かさない"; return; }
            var len0 = (j0 - a).magnitude;
            if (len0 < 1e-6f) { m.Status = kind + "直動軸本体の回転中心と連結点が同じ所にあり解けない"; return; }
            if (!drive.TryDir(out var dir0)) { m.Status = kind + "指令のダミーの動く向きが取れないので動かさない"; return; }
            var (lo, hi) = Range(drive, dir0, len0);
            var choice = SwingSolver.ChooseAxis(a, c, j0, dir0, lo, hi, SlotFrames.Frames(body, arm, link));
            if (choice.fail != null) { m.Status = kind + "解けない（" + choice.fail + "）"; return; }
            var geom = new SwingSolver.Geom(a, c, j0, choice.axis, dir0);
            if (!geom.Valid) { m.Status = kind + "連結点がアームの回る軸の上にあり解けない"; return; }
            var solver = new SwingSolver(new SwingSolver.Parts { frame = ex.workSpace, body = body, arm = arm, link = link, rod = ex.mainAxis.model, drive = drive });
            solver.Setup(geom, j0);
            m.Renew = () => solver.Renew(out _, out _, out _);
            m.Status = kind + $"動かす（回る軸 {choice.ChosenName}・可動範囲 {lo * 1000f:0.#}〜{hi * 1000f:0.#}mm［{rangeSource}］）";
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
