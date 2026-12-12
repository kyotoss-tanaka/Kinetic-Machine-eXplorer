using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.CoreTests.Frames;
using Mathf = Kmx.Core.Math3D.KMath;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// Unity の書き出し（slider_／lever_／geneva_*.json）の入力から、部品の親子を TestFrame で組み直し、
    /// Unity の ExMechInfo・SliderCrankInfo・ExMechLeverInfo・ExMechGenevaInfo と同じ順で Core の解き方を通す（試験用）。
    /// - 部品：スロット（main・guide・pntA・slider）の root とモデル、workSpace。親がスロットでない物（ユニット・「(ExMech)」など）は、
    ///   書き出しの子の位置・姿勢と親の姿勢（parentRot）から、親の枠を作って立てる（大きさは 1。書き出しの子のワールドとローカルの距離が同じ）。
    /// - モデルの子：書き出しの children（無い古い書き出しは、機構の値の pntFarObject を子 1 つとして入れる）。
    /// - 基の初期化（ExMechInfo.Initialize）：ガイドの空間・moveDir・pntAOffset・sliderOffset・armL を Unity と同じ式で出す。
    ///   guideDir だけはメッシュの大きさから出すので、書き出しの値（ExMechInfo._guideDir）を使う。
    /// - 診断と書き出しの「取っておき・戻し」も Unity と同じ（動かす root と主軸のモデルを localPosition・localEulerAngles で戻し、機構の値を戻す）
    /// </summary>
    public sealed class ExMechRig
    {
        public readonly ExMechRecord Rec;
        public readonly string Kind;

        /// <summary>スロットの名前ごとの root とモデル（root がモデルなら同じ物）</summary>
        public readonly Dictionary<string, TestFrame> Root = new(), Model = new();
        public TestFrame WorkSpace;

        /// <summary>立てた親の位置の食い違いの最大（同じ親を 2 つ以上の子から出した時。m）</summary>
        public double StandInMismatch;
        /// <summary>モデルの子を入れた所（children／pntFarObject／なし）</summary>
        public string ChildrenFrom = "なし";

        // ── 基（ExMechInfo）の値 ──
        public sealed class Info
        {
            public bool exModeChange;
            public bool solveOk = true;
            public Vec3 nowPos, nowAngle;
            public TestFrame guideSpace;
            public IFrame calcSpace;
            public float armL;
            public Vec3 pntAOffset, sliderOffset, initExPos, moveExPos;
            public Vec3 _mainDir, _moveDir, _guideDir, _sliderDir;
        }

        public readonly Info info = new();
        public SliderCrankSolver Slider;
        public LeverSolver Lever;
        public GenevaSolver Geneva;
        object Solver => (object)Slider ?? (object)Lever ?? Geneva;

        public readonly List<string> Details = new(), Warns = new();
        public ExMechDiagResult Diag;

        /// <summary>入力の値ごとの様子（書き出しの samples と同じ順）</summary>
        public sealed class Sample
        {
            public float Value;
            public bool Ok;
            public Vec3 NowPos, NowAngle;
            public Dictionary<string, (Vec3 pos, Quat rot)> Slots = new();
            public Dictionary<string, object> Fields = new();
        }

        public readonly List<Sample> Samples = new();
        public Dictionary<string, object> Fields = new();

        ExMechRig(ExMechRecord rec)
        {
            Rec = rec;
            Kind = rec.Kind;
        }

        TestFrame Main => Root["main"];
        TestFrame MainModel => Model["main"];
        TestFrame Has(string slot) => Root.TryGetValue(slot, out var f) ? f : null;

        // ───────────── 部品の親子を組む ─────────────

        /// <summary>書き出しの入力から部品を組む（初期化の前の様子）</summary>
        public static ExMechRig Build(ExMechRecord rec)
        {
            var rig = new ExMechRig(rec);
            var standIns = new Dictionary<string, TestFrame>();
            var pending = new List<(TestFrame f, ExMechRecord.Pose pose, string parentSlot)>();

            TestFrame Make(ExMechRecord.Pose p)
            {
                var f = new TestFrame(p.Name);
                f.position = p.Pos;
                f.rotation = p.Rot;
                return f;
            }

            foreach (var s in rec.InputSlots.Where(s => s.HasModel))
            {
                var root = Make(s.Root);
                rig.Root[s.Name] = root;
                rig.Model[s.Name] = s.RootIsModel ? root : Make(s.Model);
                pending.Add((root, s.Root, s.HasChildren ? s.ParentSlot ?? "" : null));
                if (!s.RootIsModel) pending.Add((rig.Model[s.Name], s.Model, null));
            }
            rig.WorkSpace = Make(rec.WorkSpace);
            pending.Add((rig.WorkSpace, rec.WorkSpace, null));

            // 親を決める：スロットの root かモデル（書き出しの parentSlot、無ければ名前）か、立てた親
            var attachLater = new Dictionary<TestFrame, List<TestFrame>>();
            foreach (var (f, pose, parentSlot) in pending)
            {
                if (pose.Parent == null) continue;
                TestFrame parent = null;
                if (!string.IsNullOrEmpty(parentSlot))
                {
                    parent = rig.Model[parentSlot].name == pose.Parent ? rig.Model[parentSlot] : rig.Root[parentSlot];
                }
                else if (parentSlot == null)
                {
                    parent = rig.Model.Values.Concat(rig.Root.Values).FirstOrDefault(x => x != f && x.name == pose.Parent && !IsBelow(x, f));
                }
                if (parent == null)
                {
                    // 立てた親（ワールドの姿勢は parentRot、位置は子のワールド − 親の回転 × 子のローカル）
                    var at = pose.Pos - pose.ParentRot * pose.LocalPos;
                    if (standIns.TryGetValue(pose.Parent, out var sp))
                    {
                        rig.StandInMismatch = Math.Max(rig.StandInMismatch, Vec3.Distance(sp.position, at));
                    }
                    else
                    {
                        sp = new TestFrame(pose.Parent) { position = at, rotation = pose.ParentRot };
                        standIns[pose.Parent] = sp;
                    }
                    parent = sp;
                }
                if (!attachLater.TryGetValue(parent, out var list)) attachLater[parent] = list = new List<TestFrame>();
                list.Add(f);
            }

            // モデルの子の並び（Unity の foreach (Transform c in model) の順）。スロットの root がその子なら、その場所に付ける
            foreach (var s in rec.InputSlots.Where(s => s.HasModel))
            {
                var model = rig.Model[s.Name];
                attachLater.TryGetValue(model, out var waiting);
                if (s.HasChildren)
                {
                    rig.ChildrenFrom = "children";
                    foreach (var c in s.Children)
                    {
                        var existing = waiting?.FirstOrDefault(w => w.name == c.Name);
                        if (existing != null)
                        {
                            existing.parent = model;
                            waiting.Remove(existing);
                            continue;
                        }
                        new TestFrame(c.Name, model) { localPosition = c.LocalPos, localRotation = c.LocalRot };
                    }
                }
                else if (s.Name == "pntA")
                {
                    var key = rec.Fields.Keys.FirstOrDefault(k => k.EndsWith(".pntFarObject", StringComparison.Ordinal));
                    if (key != null && rec.Fields[key].ValueKind == JsonValueKind.Object)
                    {
                        var far = ExMechRecord.PoseOf(rec.Fields[key]);
                        rig.ChildrenFrom = "pntFarObject";
                        new TestFrame(far.Name, model) { localPosition = far.LocalPos, localRotation = far.LocalRot };
                    }
                }
            }
            foreach (var (parent, list) in attachLater)
                foreach (var f in list)
                    if (f.parent == null) f.parent = parent;
            return rig;
        }

        static bool IsBelow(IFrame a, IFrame b)
        {
            for (var p = a.parent; p != null; p = p.parent) if (p == b) return true;
            return false;
        }

        // ───────────── 値の読み方 ─────────────

        Vec3 RecVec(string key, Vec3 dflt = default) =>
            Rec.Fields.TryGetValue(key, out var e) && e.ValueKind == JsonValueKind.Array ? ExMechRecord.Vec(Rec.Fields, key) : dflt;

        bool RecBool(string key) => Rec.Fields.TryGetValue(key, out var e) && e.ValueKind == JsonValueKind.True;

        List<float> RecList(string key) =>
            Rec.Fields.TryGetValue(key, out var e) && e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(x => x.GetSingle()).ToList() : new List<float>();

        string RecStr(string key) => Rec.Fields.TryGetValue(key, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : "";

        static Vec3 Mask(Vec3 d) => ExMechCommon.Mask(d);

        static float NormalizeAngle(float a) => ExMechCommon.NormalizeAngle(a);

        // ───────────── 基（ExMechInfo）の初期化と RenewPos ─────────────

        void BaseInitialize()
        {
            var guide = Model.TryGetValue("guide", out var g) ? g : null;
            if (guide == null)
            {
                info._moveDir = info._mainDir;
            }
            else
            {
                var gs = new TestFrame("GuideSpace");
                gs.parent = WorkSpace.parent;
                gs.position = Main.position;
                gs.eulerAngles = guide.eulerAngles;
                gs.localScale = Vec3.one;
                info.guideSpace = gs;
                // ガイドの方向はメッシュの大きさから出すので、書き出しの値
                info._guideDir = RecVec("ExMechInfo._guideDir");
                info._moveDir = guide.InverseTransformVector(MainModel.TransformVector(info._mainDir));
            }
            Vec3 Pos(string slot) => info.guideSpace != null ? info.guideSpace.InverseTransformPoint(Root[slot].position)
                : Has(slot) != null ? WorkSpace.InverseTransformPoint(Root[slot].position) : Vec3.zero;
            info.pntAOffset = Pos("pntA");
            info.sliderOffset = Pos("slider");
            info.armL = Vec3.Distance(Vec3.zero, Vec3.Scale(info.pntAOffset, Mask(info._moveDir)));
        }

        void BaseRenewPos()
        {
            info.solveOk = true;
            var local = Quat.Inverse(WorkSpace.rotation) * MainModel.rotation;
            var md = info._moveDir;
            var a = Vec3.Scale(local.eulerAngles, md);
            a.x = NormalizeAngle(a.x - 90) * Math.Abs(md.x);
            a.y = NormalizeAngle(a.y - 90) * Math.Abs(md.y);
            a.z = NormalizeAngle(a.z - 90) * Math.Abs(md.z);
            info.nowAngle = a;
        }

        public void RenewPos()
        {
            switch (Solver)
            {
                case SliderCrankSolver s:
                    s.moveExPos = info.moveExPos;
                    s.Renew();
                    info.solveOk = s.solveOk;
                    info.nowPos = s.nowPos;
                    info.nowAngle = s.nowAngle;
                    break;
                case LeverSolver l:
                    BaseRenewPos();
                    l.Renew();
                    break;
                case GenevaSolver gv:
                    BaseRenewPos();
                    gv.Renew();
                    info.nowPos = gv.nowPos;
                    info.nowAngle = gv.nowAngle;
                    break;
            }
        }

        // ───────────── 取っておき・戻し（ExMechDiag.Save） ─────────────

        sealed class Saved
        {
            public readonly List<(object o, FieldInfo f, object v)> Items = new();
            public readonly List<(TestFrame t, Vec3 p, Vec3 e)> Poses = new();

            public void Restore()
            {
                foreach (var (t, p, e) in Poses)
                {
                    t.localPosition = p;
                    // Unity と同じく localEulerAngles で戻す
                    t.localEulerAngles = e;
                }
                foreach (var (o, f, v) in Items) f.SetValue(o, v);
            }
        }

        Saved Save(params TestFrame[] extra)
        {
            var s = new Saved();
            void Add(object o)
            {
                if (o == null) return;
                foreach (var f in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (f.IsInitOnly || f.IsLiteral) continue;
                    if (f.FieldType.IsValueType || f.FieldType == typeof(string)) s.Items.Add((o, f, f.GetValue(o)));
                }
            }
            Add(info);
            Add(Solver);
            var moved = new[] { "main", "guide", "pntA", "slider" }.Select(Has).Where(t => t != null);
            foreach (var t in moved.Concat(extra.Where(t => t != null)).Distinct())
                s.Poses.Add((t, t.localPosition, t.localEulerAngles));
            return s;
        }

        // ───────────── 機構を通す（Initialize → 診断 → 書き出しの値ごとに置く） ─────────────

        IReadOnlyList<(string part, Quat rot, bool pivot)> Frames(params (string part, string slot)[] parts)
        {
            var list = new List<(string, Quat, bool)>();
            foreach (var (part, slot) in parts)
                if (Model.TryGetValue(slot, out var m)) list.Add((part, m.rotation, false));
            return list;
        }

        static IFrame Create(string name) => new TestFrame(name);

        /// <summary>書き出しの入力から組み、Unity と同じ順で機構を通す</summary>
        public static ExMechRig Run(ExMechRecord rec)
        {
            var rig = Build(rec);
            rig.RunInner();
            return rig;
        }

        void RunInner()
        {
            var i = info;
            i.exModeChange = RecBool("ExMechInfo.exModeChange");
            i._mainDir = RecVec("ExMechInfo._mainDir");
            i.initExPos = Vec3.zero;
            var rangeValues = RecList("ExMechInfo.diagRangeValues");
            var rangeSource = RecStr("ExMechInfo.diagRangeSource");
            Action<float> setInput;
            Func<float, float> unused = null;
            _ = unused;

            switch (Kind)
            {
                case "スライダークランク機構":
                {
                    BaseInitialize();
                    var s = Slider = new SliderCrankSolver(new SliderCrankSolver.Parts
                    {
                        mainRoot = Main, mainModel = MainModel,
                        rodRoot = Root["pntA"], rodModel = Model["pntA"],
                        sliderRoot = Root["slider"], sliderModel = Model["slider"],
                        guideSpace = i.guideSpace, workSpace = WorkSpace,
                        // スライダーに回転中心がある（Unity の sliderAxis.pivot != null。root がモデルでない時と同じ）
                        sliderPivot = Root["slider"] != Model["slider"],
                    }, Create)
                    {
                        exModeChange = i.exModeChange, mainDir = i._mainDir, moveDir = i._moveDir, guideDir = i._guideDir,
                        armL = i.armL, pntAOffset = i.pntAOffset, sliderOffset = i.sliderOffset, initExPos = i.initExPos,
                        moveExPos = i.moveExPos, nowPos = i.nowPos, nowAngle = i.nowAngle,
                    };
                    s.Initialize();
                    i.armL = s.armL;
                    i.pntAOffset = s.pntAOffset;
                    i.sliderOffset = s.sliderOffset;
                    i.initExPos = s.initExPos;
                    i.calcSpace = s.calcSpace;
                    i.nowPos = s.nowPos;
                    i.nowAngle = s.nowAngle;
                    var mm = i.exModeChange;
                    var mainRoot0 = Main.localRotation;
                    Diag = s.Diagnose(rangeValues, rangeSource, () => Frames(("クランク", "main"), ("コンロッド", "pntA")),
                        () => Save(MainModel).Restore, Details.Add, Warns.Add);
                    i.solveOk = true;
                    setInput = a =>
                    {
                        if (mm) i.moveExPos = new Vec3(a, 0, 0);
                        else Main.localRotation = mainRoot0 * Quat.AngleAxis(a, i._mainDir.normalized);
                    };
                    break;
                }
                case "レバー機構":
                {
                    BaseInitialize();
                    var l = Lever = new LeverSolver(new LeverSolver.Parts
                    {
                        mainRoot = Main, mainModel = MainModel, followerRoot = Root["pntA"],
                        sliderRoot = Root["slider"], sliderModel = Model["slider"], guideSpace = i.guideSpace,
                    })
                    {
                        exModeChange = i.exModeChange, mainDir = i._mainDir, guideDir = i._guideDir,
                        pntAOffset = i.pntAOffset, sliderOffset = i.sliderOffset, initExPos = i.initExPos,
                    };
                    l.Initialize();
                    i.initExPos = l.initExPos;
                    Diag = l.Diagnose(rangeValues, rangeSource, () => Frames(("主軸", "main"), ("カムフォロア", "pntA")),
                        RenewPos, () => Save(MainModel).Restore, Details.Add, Warns.Add);
                    i.solveOk = true;
                    var mainRoot0 = Main.localRotation;
                    setInput = a => Main.localRotation = mainRoot0 * Quat.AngleAxis(a, i._mainDir.normalized);
                    break;
                }
                case "ゼネバ機構":
                {
                    var gv = Geneva = new GenevaSolver(new GenevaSolver.Parts
                    {
                        mainModel = MainModel, drivenRoot = Root["guide"], pinRoot = Root["slider"], workSpace = WorkSpace,
                    }, Create)
                    {
                        mainDir = i._mainDir, nowPos = i.nowPos, nowAngle = i.nowAngle,
                    };
                    gv.Initialize();
                    i._moveDir = gv.moveDir;
                    i._guideDir = gv.guideDir;
                    i._sliderDir = gv.sliderDir;
                    i.calcSpace = gv.calcSpace;
                    var root0 = Main.localRotation;
                    // 可動範囲は動作表の値（主軸の角度）を、初めの角度からの角度にして使う（ca8ec61 から）
                    var initValue = ExMechCommon.SignedAngleAbout(root0, i._mainDir);
                    Diag = gv.Diagnose(rangeValues, rangeSource, initValue, () => Frames(("駆動", "main"), ("従動", "guide"), ("ピン", "slider")),
                        a => Main.localRotation = a == 0f ? root0 : root0 * Quat.AngleAxis(a, i._mainDir.normalized),
                        RenewPos, () => Save(MainModel).Restore, Details.Add, Warns.Add);
                    i.solveOk = true;
                    setInput = a => Main.localRotation = root0 * Quat.AngleAxis(a, i._mainDir.normalized);
                    break;
                }
                default:
                    throw new InvalidOperationException("機構の名前が違う：" + Kind);
            }

            // 書き出しと同じ：値ごとに置いて様子を取り、終わったら戻す
            var saved = Save(MainModel, Main);
            try
            {
                foreach (var smp in Rec.Samples)
                {
                    setInput(smp.Value);
                    i.solveOk = true;
                    RenewPos();
                    var row = new Sample { Value = smp.Value, Ok = i.solveOk, NowPos = i.nowPos, NowAngle = i.nowAngle, Fields = CaptureFields() };
                    foreach (var slot in Root.Keys) row.Slots[slot + ".root"] = (Root[slot].position, Root[slot].rotation);
                    foreach (var slot in Model.Keys) row.Slots[slot + ".model"] = (Model[slot].position, Model[slot].rotation);
                    Samples.Add(row);
                }
            }
            finally
            {
                saved.Restore();
                i.solveOk = true;
            }
            Fields = CaptureFields();
        }

        /// <summary>機構の値（書き出しの fields と同じ名前「型.名前」。数・向き・姿勢・真偽、枠はワールドの位置と姿勢）</summary>
        Dictionary<string, object> CaptureFields()
        {
            var d = new Dictionary<string, object>();
            void Add(string type, object o)
            {
                foreach (var f in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    var v = f.GetValue(o);
                    d[$"{type}.{f.Name}"] = v is IFrame fr ? (fr.position, fr.rotation) : v;
                }
            }
            var s = Solver;
            Add(s.GetType().Name, s);
            Add("ExMechInfo", info);
            return d;
        }

        /// <summary>ログ（Unity の ExMechReport.Finish と同じ形。head＝「機構の名前 ユニット」）</summary>
        public (string line, string full) Log()
        {
            var line = $"{Kind} {Rec.Unit}：{Diag.result} {(Warns.Count == 0 ? "OK" : "NG")}";
            var full = line;
            if (Warns.Count > 0) full += "\n  警告：" + string.Join("\n  警告：", Warns);
            if (Details.Count > 0) full += "\n  詳しく：\n    " + string.Join("\n    ", Details.SelectMany(x => x.Split('\n')).Select(x => x.TrimStart()));
            return (line, full);
        }
    }
}
