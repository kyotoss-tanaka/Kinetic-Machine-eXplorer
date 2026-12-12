using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.CoreTests.Mechanisms;
using static Kmx.CoreTests.Mechanisms.SwingRecord;

namespace Kmx.CoreTests.Motion
{
    /// <summary>
    /// 動作（内部）の試験の数字（motion_internal_&lt;ユニット&gt;.json）を読む。書くのは Unity の MotionInternal.WriteTestRecord（refine-URP 3c4fee3）。
    /// 計算（RenewMoveDir・SimChain・TryBuildCycle・TryStrokeRange）を Core に移す前の答え。形：
    /// { "unit", "kind": "動作（内部）",
    ///   "input":  { "setting": 動作設定の値, "actions": [動作ごとの値], "moveDir", "isRotate", "exModeChange", "isBacket", "isLoopAxis", "isWrapAxis",
    ///               "innerPosition", "cycleMs", "armRadiusMm", "delay", "moveObject": 姿勢 },
    ///   "answer": { "derived": [ { "targetPos", "startPos", "aclTime", "dclTime", "velocity", "aclVal", "dclVal", "isChanged" } ],
    ///               "curves": [ { "index", "ok", "startPos", "targetPos", "count", "curve": [1 ms ごと] } ],
    ///               "cycle": { "ok", "cycleMs", "spans": [[始まり ms, 終わり ms, 動作の番号]], "values": [1 ms ごと] },
    ///               "stroke": { "ok", "comp", "min", "max", "source", "warning" }, "valueOfInner" } }
    /// setting・actions は公開のプロパティを全部書いた物（数・文字・真偽・向き）なので、名前ごとの JsonElement のまま持つ。数が無い所は null（NaN で読む）
    /// </summary>
    public sealed class MotionInternalRecord
    {
        public sealed class Derived
        {
            public Vec3 TargetPos, StartPos;
            public float AclTime, DclTime, Velocity, AclVal, DclVal;
            public bool IsChanged;
        }

        public sealed class Curve
        {
            public int Index, Count;
            public bool Ok;
            public Vec3 StartPos, TargetPos;
            public List<float> Values = new();
        }

        public string Unit = "", Kind = "";

        // input
        public Dictionary<string, JsonElement> Setting = new();
        public List<Dictionary<string, JsonElement>> Actions = new();
        public Vec3 MoveDir, InnerPosition;
        public bool IsRotate, ExModeChange, IsBacket, IsLoopAxis, IsWrapAxis;
        public int CycleMs;
        public float ArmRadiusMm, Delay;
        public ExMechRecord.Pose MoveObject;

        // answer
        public List<Derived> DerivedList = new();
        public List<Curve> Curves = new();
        public bool CycleOk;
        public int CycleCycleMs;
        public List<(int start, int end, int index)> Spans = new();
        public List<float> CycleValues = new();
        public bool StrokeOk;
        public int StrokeComp;
        public float StrokeMin, StrokeMax;
        public string StrokeSource = "", StrokeWarning = "";
        public float ValueOfInner;

        public static MotionInternalRecord Load(string path) => Parse(File.ReadAllText(path));

        public static MotionInternalRecord Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var r = new MotionInternalRecord
            {
                Unit = root.GetProperty("unit").GetString() ?? "",
                Kind = root.GetProperty("kind").GetString() ?? "",
            };
            var i = root.GetProperty("input");
            r.Setting = Props(i.GetProperty("setting"));
            r.Actions = i.GetProperty("actions").EnumerateArray().Select(Props).ToList();
            r.MoveDir = V(i.GetProperty("moveDir"));
            r.IsRotate = i.GetProperty("isRotate").GetBoolean();
            r.ExModeChange = i.GetProperty("exModeChange").GetBoolean();
            r.IsBacket = i.GetProperty("isBacket").GetBoolean();
            r.IsLoopAxis = i.GetProperty("isLoopAxis").GetBoolean();
            r.IsWrapAxis = i.GetProperty("isWrapAxis").GetBoolean();
            r.InnerPosition = V(i.GetProperty("innerPosition"));
            r.CycleMs = i.GetProperty("cycleMs").GetInt32();
            r.ArmRadiusMm = F(i.GetProperty("armRadiusMm"));
            r.Delay = F(i.GetProperty("delay"));
            r.MoveObject = ExMechRecord.PoseOf(i.GetProperty("moveObject"));

            var a = root.GetProperty("answer");
            foreach (var d in a.GetProperty("derived").EnumerateArray())
                r.DerivedList.Add(new Derived
                {
                    TargetPos = V(d.GetProperty("targetPos")), StartPos = V(d.GetProperty("startPos")),
                    AclTime = F(d.GetProperty("aclTime")), DclTime = F(d.GetProperty("dclTime")), Velocity = F(d.GetProperty("velocity")),
                    AclVal = F(d.GetProperty("aclVal")), DclVal = F(d.GetProperty("dclVal")), IsChanged = d.GetProperty("isChanged").GetBoolean(),
                });
            foreach (var c in a.GetProperty("curves").EnumerateArray())
                r.Curves.Add(new Curve
                {
                    Index = c.GetProperty("index").GetInt32(), Ok = c.GetProperty("ok").GetBoolean(),
                    StartPos = V(c.GetProperty("startPos")), TargetPos = V(c.GetProperty("targetPos")),
                    Count = c.GetProperty("count").GetInt32(), Values = Floats(c.GetProperty("curve")),
                });
            var cy = a.GetProperty("cycle");
            r.CycleOk = cy.GetProperty("ok").GetBoolean();
            r.CycleCycleMs = cy.GetProperty("cycleMs").GetInt32();
            foreach (var s in cy.GetProperty("spans").EnumerateArray())
            {
                var x = s.EnumerateArray().Select(e => e.GetInt32()).ToArray();
                r.Spans.Add((x[0], x[1], x[2]));
            }
            r.CycleValues = Floats(cy.GetProperty("values"));
            var st = a.GetProperty("stroke");
            r.StrokeOk = st.GetProperty("ok").GetBoolean();
            r.StrokeComp = st.GetProperty("comp").GetInt32();
            r.StrokeMin = F(st.GetProperty("min"));
            r.StrokeMax = F(st.GetProperty("max"));
            r.StrokeSource = st.GetProperty("source").GetString() ?? "";
            r.StrokeWarning = st.GetProperty("warning").GetString() ?? "";
            r.ValueOfInner = F(a.GetProperty("valueOfInner"));
            return r;
        }

        // ── 設定・動作の値（名前で引く。無い時は例外） ──
        public static int Int(Dictionary<string, JsonElement> p, string key) => p[key].GetInt32();
        public static float Num(Dictionary<string, JsonElement> p, string key) => F(p[key]);
        public static bool Bool(Dictionary<string, JsonElement> p, string key) => p[key].GetBoolean();
        public static string Str(Dictionary<string, JsonElement> p, string key) => p[key].ValueKind == JsonValueKind.Null ? null : p[key].GetString();
        public static Vec3 Vec(Dictionary<string, JsonElement> p, string key) => V(p[key]);

        static Dictionary<string, JsonElement> Props(JsonElement e)
        {
            var d = new Dictionary<string, JsonElement>();
            foreach (var p in e.EnumerateObject()) d[p.Name] = p.Value.Clone();
            return d;
        }

        static List<float> Floats(JsonElement e) => e.EnumerateArray().Select(F).ToList();
    }
}
