using System;
using System.Collections.Generic;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.Shared
{
    /// <summary>
    /// IFrame の上のピストンクランク・揺動（Unity の ExMechPistonCrankInfo／ExMechSwingInfo の Initialize と RenewPos の写し。エンジンに依らない：Godot は NodeFrame、試験は TestFrame）。
    /// FrameParallelLinkRig と同じく、部品の枠を受け取って Core の解き方（PistonCrankSolver・SwingSolver）を Unity と同じ順で置く：
    /// drive.Capture → TryGetPoint → TryDir → 可動範囲（TryRange、取れなければ ±10%）→ ChooseAxis → Geom → Setup。
    /// 毎フレームは Renew（主軸の指令の今の位置から部品を置く）
    /// </summary>
    public sealed class FrameStrokeRig
    {
        public enum Kind { Piston, Swing }

        /// <summary>部品の枠。a・b・c＝ピストンはコンロッド・クランク・連結ピン、揺動は直動軸本体・揺動アーム・リンク。rod＝揺動の主軸のモデル（ロッド）</summary>
        public sealed class Parts
        {
            public IFrame frame;
            public StrokeDrive drive;
            public SlotFrames a, b, c;
            public IFrame rod;
            /// <summary>可動範囲（指令の動く向きの量 m）を外から渡す時（試験の答え）。null なら drive.TryRange、取れなければ ±10%</summary>
            public (float lo, float hi)? range;
            /// <summary>回る軸の候補を選ぶ時の部品の向き。null なら a・b・c から作る（SlotFrames.Frames）</summary>
            public IReadOnlyList<PartFrame> frames;
        }

        public readonly Kind kind;
        /// <summary>解けて置けた（false の時は Status が理由）</summary>
        public bool Ready { get; private set; }
        public string Status { get; private set; } = "";
        public Vec3 Dir0 { get; private set; }
        public float Lo { get; private set; }
        public float Hi { get; private set; }
        public string ChosenName { get; private set; } = "";

        PistonCrankSolver piston;
        SwingSolver swing;

        FrameStrokeRig(Kind kind) => this.kind = kind;

        /// <summary>毎フレーム：指令の今の位置から部品を置く（Unity の RenewPos）。置かなかった時は false</summary>
        public bool Renew(out float stroke, out float th, out bool ok)
        {
            stroke = 0; th = 0; ok = false;
            if (!Ready) return false;
            return kind == Kind.Piston ? piston.Renew(out stroke, out th, out ok) : swing.Renew(out stroke, out th, out ok);
        }

        static (float lo, float hi) RangeOf(Parts p, Vec3 dir0, float len)
        {
            if (p.range.HasValue) return p.range.Value;
            if (p.drive.TryRange(dir0, out var lo, out var hi)) return (lo, hi);
            var r = len * PistonCrankSolver.FallbackRangeRatio;
            return (-r, r);
        }

        FrameStrokeRig Fail(string why)
        {
            Status = why;
            return this;
        }

        /// <summary>ピストンクランク（ExMechPistonCrankInfo.Initialize と同じ順）。drive は Capture の前の物を渡す</summary>
        public static FrameStrokeRig Piston(Parts p)
        {
            var rig = new FrameStrokeRig(Kind.Piston);
            p.drive.Capture();
            if (!p.a.TryGetPoint(out var j0) || !p.a.HasModel) return rig.Fail("コンロッドのモデルが無いので動かさない");
            if (!p.b.TryGetPoint(out var c) || !p.b.HasModel) return rig.Fail("クランクのモデルが無いので動かさない");
            if (!p.c.TryGetPoint(out var k0)) return rig.Fail("連結ピンのモデルか回転中心が無いので動かさない");
            if (!p.drive.TryDir(out var dir0)) return rig.Fail("ロッドの動く向きが取れないので動かさない");
            var (lo, hi) = RangeOf(p, dir0, PistonCrankSolver.LenJC(j0, c));
            var choice = PistonCrankSolver.ChooseAxis(j0, c, k0, dir0, lo, hi, p.frames ?? SlotFrames.Frames(p.a, p.b, p.c));
            if (choice.fail != null) return rig.Fail("解けない（" + choice.fail + "）");
            var geom = new PistonCrankSolver.Geom(j0, c, k0, choice.axis, dir0);
            if (!geom.Valid) return rig.Fail("連結ピンがクランクの回る軸の上にあり解けない");
            rig.piston = new PistonCrankSolver(new PistonCrankSolver.Parts { frame = p.frame, rod = p.a, crank = p.b, pin = p.c, drive = p.drive });
            rig.piston.Setup(geom);
            rig.Set(geom.dir0, lo, hi, choice.ChosenName);
            return rig;
        }

        /// <summary>揺動（ExMechSwingInfo.Initialize と同じ順）。drive は Capture の前の物を渡す</summary>
        public static FrameStrokeRig Swing(Parts p)
        {
            var rig = new FrameStrokeRig(Kind.Swing);
            if (p.rod == null) return rig.Fail("主軸のモデル（ロッド）が無いので動かさない");
            p.drive.Capture();
            if (!p.a.TryGetPoint(out var a)) return rig.Fail("直動軸本体のモデルか回転中心が無いので動かさない");
            if (!p.b.TryGetPoint(out var c)) return rig.Fail("揺動アームのモデルか回転中心が無いので動かさない");
            if (!p.c.TryGetPoint(out var j0)) return rig.Fail("リンクのモデルか回転中心が無いので動かさない");
            var len0 = (j0 - a).magnitude;
            if (len0 < 1e-6f) return rig.Fail("直動軸本体の回転中心と連結点が同じ所にあり解けない");
            if (!p.drive.TryDir(out var dir0)) return rig.Fail("指令のダミーの動く向きが取れないので動かさない");
            var (lo, hi) = RangeOf(p, dir0, len0);
            var choice = SwingSolver.ChooseAxis(a, c, j0, dir0, lo, hi, p.frames ?? SlotFrames.Frames(p.a, p.b, p.c));
            if (choice.fail != null) return rig.Fail("解けない（" + choice.fail + "）");
            var geom = new SwingSolver.Geom(a, c, j0, choice.axis, dir0);
            if (!geom.Valid) return rig.Fail("連結点がアームの回る軸の上にあり解けない");
            rig.swing = new SwingSolver(new SwingSolver.Parts { frame = p.frame, body = p.a, arm = p.b, link = p.c, rod = p.rod, drive = p.drive });
            rig.swing.Setup(geom, j0);
            rig.Set(geom.dir0, lo, hi, choice.ChosenName);
            return rig;
        }

        void Set(Vec3 dir0, float lo, float hi, string chosen)
        {
            Ready = true;
            Dir0 = dir0;
            Lo = lo;
            Hi = hi;
            ChosenName = chosen;
            Status = $"動かす（回る軸 {chosen}・可動範囲 {lo * 1000f:0.#}〜{hi * 1000f:0.#}mm）";
        }

        // ── 組んだユニットから（KmxUnitBuild）──

        /// <summary>
        /// 組んだユニットの機構から作る（種類 4＝揺動・5＝ピストンクランク）。可動範囲は KMX の ExMechScript.StrokeRangeLocal と同じ所から取る。
        /// 作れない時も rig を返し、Status に理由（Ready＝false）
        /// </summary>
        public static FrameStrokeRig FromUnit(KmxUnitBuild.Unit u)
        {
            var ex = u.ex;
            var kind = ex.type == 5 ? Kind.Piston : Kind.Swing;
            string need = kind == Kind.Piston ? "コンロッド・クランク・連結ピン" : "直動軸本体・揺動アーム・リンク";
            string cmd = kind == Kind.Piston ? "指令のモデル（ロッド）" : "指令のモデル（ダミー）";
            if (ex.axisInfos.Count < 3) return new FrameStrokeRig(kind).Fail(need + "の 3 つが要るので動かさない");
            if (ex.commandModel == null) return new FrameStrokeRig(kind).Fail(cmd + "が無いので動かさない");
            var (axis, range, source) = StrokeRangeLocal(u);
            var p = new Parts
            {
                frame = ex.workSpace,
                drive = new StrokeDrive { command = ex.commandModel, driveAxisLocal = axis, rangeLocal = range },
                a = Slot(ex.axisInfos[0]),
                b = Slot(ex.axisInfos[1]),
                c = Slot(ex.axisInfos[2]),
                rod = ex.mainAxis?.model,
            };
            var rig = kind == Kind.Piston ? Piston(p) : Swing(p);
            if (rig.Ready) rig.Status += $"［{source}］";
            return rig;
        }

        static SlotFrames Slot(KmxUnitBuild.Axis a) => new SlotFrames { root = a?.root, model = a?.model, pivot = a?.pivotSource };

        /// <summary>
        /// 揺動・ピストンクランクの可動範囲（KMX の ExMechScript.StrokeRangeLocal）：動作表の目標・開始位置と KMXTool の可動範囲（useStroke）を、
        /// MotionInternal が指令のモデルに書くのと同じ localPosition（軸×(値×向き＋オフセット)/1000）にする。動作表が回転の時は動作表を使わない
        /// </summary>
        public static (Vec3 axis, List<Vec3> range, string source) StrokeRangeLocal(KmxUnitBuild.Unit u)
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
    }
}
