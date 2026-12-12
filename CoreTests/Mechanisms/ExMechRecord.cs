using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Kmx.Core.Math3D;
using static Kmx.CoreTests.Mechanisms.SwingRecord;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// スライダークランク・レバー・ゼネバ機構の試験の数字（slider_／lever_／geneva_&lt;ユニット&gt;.json）を読む。
    /// 書くのは Unity の ExMechTestRecord（refine-URP c4682b3）。形：
    /// { "unit", "kind": 機構の名前,
    ///   "input":  { "slots": [スロット（main・guide・pntA・slider・axis0〜）], "workSpace": 姿勢, "fields": 値（初期化の前） },
    ///   "answer": { "inputKind": "angle"/"stroke", "lo", "hi", "fields": 値（初期化の後）,
    ///               "samples": [ { "value", "ok", "nowPos", "nowAngle", "slots": [..], "fields": {..} } ], "logLine", "logFull" } }
    /// スロット＝{ "slot", "hasModel", "rootIsModel", "root": 姿勢, "model": 姿勢 }（b27a393 からは "parentSlot"・"children": [{ "name", "localPos", "localRot" }] も）。
    /// 姿勢＝{ "name", "pos", "rot", "localPos", "localRot", "localEuler", "parent": 親の名前, "parentRot" } か null。
    /// 値＝"型.名前" ごとに、数・向き [x,y,z]・姿勢 [x,y,z,w]・文字・真偽・数の並び、GameObject は姿勢。型は値から決めず、そのまま持つ。
    /// 値は Unity の座標（左手系）のまま。数が無い所は null で書かれる。
    /// </summary>
    public sealed class ExMechRecord
    {
        public struct Pose
        {
            public bool Has;
            public string Name, Parent;
            public Vec3 Pos, LocalPos, LocalEuler;
            public Quat Rot, LocalRot, ParentRot;
        }

        /// <summary>モデルのすぐ下の子（名前・ローカルの位置・姿勢）</summary>
        public struct Child
        {
            public string Name;
            public Vec3 LocalPos;
            public Quat LocalRot;
        }

        public struct Slot
        {
            public string Name;
            public bool HasModel, RootIsModel;
            public Pose Root, Model;
            /// <summary>root の親になっているスロットの名前（無ければ null）</summary>
            public string ParentSlot;
            /// <summary>parentSlot・children が書かれているか（b27a393 からの書き出しだけ。d974_before_core には無い）</summary>
            public bool HasChildren;
            public List<Child> Children;
        }

        public sealed class Sample
        {
            public float Value;
            public bool Ok;
            public Vec3 NowPos, NowAngle;
            public List<Slot> Slots = new();
            public Dictionary<string, JsonElement> Fields = new();
        }

        public string Unit = "", Kind = "";
        public List<Slot> InputSlots = new();
        public Pose WorkSpace;
        public Dictionary<string, JsonElement> InputFields = new();

        public string InputKind = "";
        public float Lo, Hi;
        public Dictionary<string, JsonElement> Fields = new();
        public List<Sample> Samples = new();
        public string LogLine = "", LogFull = "";

        public static ExMechRecord Load(string path) => Parse(File.ReadAllText(path));

        public static ExMechRecord Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var r = new ExMechRecord
            {
                Unit = root.GetProperty("unit").GetString() ?? "",
                Kind = root.GetProperty("kind").GetString() ?? "",
            };
            ReadInput(root.GetProperty("input"), r);
            var a = root.GetProperty("answer");
            ReadSamples(a, r);
            r.LogLine = a.GetProperty("logLine").GetString() ?? "";
            r.LogFull = a.GetProperty("logFull").GetString() ?? "";
            return r;
        }

        /// <summary>
        /// ピストンクランク・揺動の答え（piston_／swing_*.json）の "pose" を読む（refine-URP 5e9ab01 の ExMechTestRecord.StrokePose）。
        /// 形：{ "input": { "slots", "workSpace", "fields" }, "inputKind": "stroke", "lo", "hi", "fields", "samples": [..] }（ログの行は無い）。
        /// pose が無い（解けなかった時・5e9ab01 より前の書き出し）時は null
        /// </summary>
        public static ExMechRecord LoadPose(string path, string kind)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (!root.TryGetProperty("answer", out var a) || !a.TryGetProperty("pose", out var pose) || pose.ValueKind != JsonValueKind.Object) return null;
            var r = new ExMechRecord { Unit = root.GetProperty("unit").GetString() ?? "", Kind = kind };
            ReadInput(pose.GetProperty("input"), r);
            ReadSamples(pose, r);
            return r;
        }

        static void ReadInput(JsonElement input, ExMechRecord r)
        {
            foreach (var s in input.GetProperty("slots").EnumerateArray()) r.InputSlots.Add(SlotOf(s));
            r.WorkSpace = PoseOf(input.GetProperty("workSpace"));
            r.InputFields = FieldsOf(input.GetProperty("fields"));
        }

        static void ReadSamples(JsonElement a, ExMechRecord r)
        {
            r.InputKind = a.GetProperty("inputKind").GetString() ?? "";
            r.Lo = F(a.GetProperty("lo"));
            r.Hi = F(a.GetProperty("hi"));
            r.Fields = FieldsOf(a.GetProperty("fields"));
            foreach (var s in a.GetProperty("samples").EnumerateArray())
            {
                var smp = new Sample
                {
                    Value = F(s.GetProperty("value")),
                    Ok = s.GetProperty("ok").GetBoolean(),
                    NowPos = V(s.GetProperty("nowPos")),
                    NowAngle = V(s.GetProperty("nowAngle")),
                    Fields = FieldsOf(s.GetProperty("fields")),
                };
                foreach (var x in s.GetProperty("slots").EnumerateArray()) smp.Slots.Add(SlotOf(x));
                r.Samples.Add(smp);
            }
        }

        // ── 値の読み方（"型.名前" で引く。無い時は例外） ──
        public static float Num(Dictionary<string, JsonElement> f, string key) => F(f[key]);
        public static Vec3 Vec(Dictionary<string, JsonElement> f, string key) => V(f[key]);
        public static Quat Rot(Dictionary<string, JsonElement> f, string key) => Q(f[key]);
        public static bool Bool(Dictionary<string, JsonElement> f, string key) => f[key].GetBoolean();
        public static Pose Obj(Dictionary<string, JsonElement> f, string key) => PoseOf(f[key]);

        static Dictionary<string, JsonElement> FieldsOf(JsonElement e)
        {
            var d = new Dictionary<string, JsonElement>();
            foreach (var p in e.EnumerateObject()) d[p.Name] = p.Value.Clone();
            return d;
        }

        static Slot SlotOf(JsonElement e)
        {
            var s = new Slot { Name = e.GetProperty("slot").GetString() ?? "", HasModel = e.GetProperty("hasModel").GetBoolean() };
            if (!s.HasModel) return s;
            s.RootIsModel = e.GetProperty("rootIsModel").GetBoolean();
            s.Root = PoseOf(e.GetProperty("root"));
            s.Model = PoseOf(e.GetProperty("model"));
            if (e.TryGetProperty("children", out var kids))
            {
                s.HasChildren = true;
                s.Children = new List<Child>();
                foreach (var c in kids.EnumerateArray())
                    s.Children.Add(new Child { Name = c.GetProperty("name").GetString() ?? "", LocalPos = V(c.GetProperty("localPos")), LocalRot = Q(c.GetProperty("localRot")) });
                var ps = e.GetProperty("parentSlot");
                s.ParentSlot = ps.ValueKind == JsonValueKind.Null ? null : ps.GetString();
            }
            return s;
        }

        public static Pose PoseOf(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Null) return new Pose();
            var parent = e.GetProperty("parent");
            return new Pose
            {
                Has = true,
                Name = e.GetProperty("name").GetString() ?? "",
                Pos = V(e.GetProperty("pos")),
                Rot = Q(e.GetProperty("rot")),
                LocalPos = V(e.GetProperty("localPos")),
                LocalRot = Q(e.GetProperty("localRot")),
                LocalEuler = V(e.GetProperty("localEuler")),
                Parent = parent.ValueKind == JsonValueKind.Null ? null : parent.GetString(),
                ParentRot = Q(e.GetProperty("parentRot")),
            };
        }
    }
}
