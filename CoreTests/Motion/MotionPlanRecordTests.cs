using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.Core.Motion;
using Kmx.Core.Settings;
using Kmx.CoreTests.Mechanisms;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.Motion
{
    /// <summary>
    /// Core の MotionPlan（Derive・Chain・BuildCycle）を、Unity が Core に移す前に書いた答え（motion_internal_*.json）と比べる。
    /// 入力は Unity の RenewMoveDir と同じ：動作設定を読んだ値（RenewMoveDir が決める値は [JsonIgnore] なので読まない）から、動作ごとに Derive。
    /// 曲線は初めの位置から Chain（Unity の SimChain）、1 サイクルは BuildCycle（Unity の TryBuildCycle。モード変更の軸も作る）の ValueOf。
    /// 比べ方：Derive の値・曲線の点の数・作れたか・動いている区間は同じ。曲線の値は 1e-5、1 サイクルの位置は 1e-7 m（回転は °）まで。
    /// 以前は Unity（Mono）が float の式の途中を double で計算し、.NET は float のままで最後の桁がずれた。Core（refine-URP f35b227）で速度・時間の計算を
    /// 明示の double と float への丸めで書き、7603 の 32 個は Derive・曲線・1 サイクルとも差 0（幅は決めた物のまま。広げない）
    /// </summary>
    public class MotionPlanRecordTests
    {
        readonly ITestOutputHelper _out;
        public MotionPlanRecordTests(ITestOutputHelper output) => _out = output;

        public const float CurveTol = 1e-5f;
        public const float CycleTol = 1e-7f;

        /// <summary>答えの入力から動作設定を作る（読んだ時と同じ値。null の数は読まない＝既定値）</summary>
        public static UnitActionSetting SettingOf(MotionInternalRecord r)
        {
            var s = JsonSerializer.Deserialize<UnitActionSetting>(Json(r.Setting, "actions"));
            s.actions = r.Actions.Select(a => JsonSerializer.Deserialize<UnitAction>(Json(a))).ToList();
            return s;
        }

        static string Json(Dictionary<string, JsonElement> p, string skip = null)
            => JsonSerializer.Serialize(p.Where(kv => kv.Key != skip && kv.Value.ValueKind != JsonValueKind.Null).ToDictionary(kv => kv.Key, kv => kv.Value));

        /// <summary>Unity と同じ流れで計算した物：Derive した動作設定・曲線・1 サイクル・区間</summary>
        public sealed class Result
        {
            public UnitActionSetting Setting;
            public MotionInternalRecordTests.Computed Computed = new();
            public List<(int start, int end, int index)> Spans = new();
        }

        public static Result Compute(MotionInternalRecord r)
        {
            var s = SettingOf(r);
            foreach (var a in s.actions)
                MotionPlan.Derive(a, s, r.Unit, r.MoveDir, r.ExModeChange, r.IsRotate, () => r.ArmRadiusMm, null, null);
            var res = new Result { Setting = s };
            var timeMode = s.acl == 1;
            // 曲線は、動作の入出力が揃った時だけ（Unity は揃わなければ書かない。答えの曲線の数で見る）
            if (r.Curves.Count > 0)
            {
                for (int i = 0; i < s.actions.Count; i++)
                {
                    var ok = MotionPlan.Chain(s.actions, i, r.InnerPosition, r.IsRotate, r.IsWrapAxis, timeMode, out var curve, out _, out _);
                    res.Computed.Curves.Add((ok, curve));
                }
            }
            // TryBuildCycle が作らない時（動作が無い・ループの軸・バケット・サイクル 0 以下）
            if (s.actions.Count > 0 && !r.IsLoopAxis && !r.IsBacket && r.MoveObject.Has && r.CycleMs > 0)
            {
                var spans = new List<int[]>();
                var pos = MotionPlan.BuildCycle(s.actions, r.CycleMs, r.InnerPosition, r.MoveDir, r.IsRotate, r.IsWrapAxis, timeMode, spans);
                res.Computed.CycleOk = true;
                res.Computed.CycleValues = pos.Select(p => MotionPlan.ValueOf(r.MoveDir, p)).ToList();
                res.Spans = spans.Select(x => (x[0], x[1], x[2])).ToList();
            }
            return res;
        }

        /// <summary>Derive の値・曲線の点の数・区間の違い（どれも同じであるべき物）</summary>
        public static List<string> CompareExact(MotionInternalRecord r, Result c)
        {
            var d = new List<string>();
            // 答えの null（NaN・∞）は、こちらも NaN か ∞
            static bool Same(float want, float got) => float.IsNaN(want) ? (float.IsNaN(got) || float.IsInfinity(got)) : want == got;
            for (int i = 0; i < r.DerivedList.Count; i++)
            {
                var e = r.DerivedList[i];
                var a = c.Setting.actions[i];
                void Check(string name, float want, float got)
                {
                    if (!Same(want, got)) d.Add($"動作 {i} の {name} が違う（答え {want:R}・こちら {got:R}）");
                }
                Check("targetPos.x", e.TargetPos.x, a.targetPos.x); Check("targetPos.y", e.TargetPos.y, a.targetPos.y); Check("targetPos.z", e.TargetPos.z, a.targetPos.z);
                Check("startPos.x", e.StartPos.x, a.startPos.x); Check("startPos.y", e.StartPos.y, a.startPos.y); Check("startPos.z", e.StartPos.z, a.startPos.z);
                Check("aclTime", e.AclTime, a.aclTime); Check("dclTime", e.DclTime, a.dclTime); Check("velocity", e.Velocity, a.velocity);
                Check("aclVal", e.AclVal, a.aclVal); Check("dclVal", e.DclVal, a.dclVal);
                if (e.IsChanged != a.isChanged) d.Add($"動作 {i} の isChanged が違う（答え {e.IsChanged}・こちら {a.isChanged}）");
            }
            for (int i = 0; i < System.Math.Min(r.Curves.Count, c.Computed.Curves.Count); i++)
            {
                var (ok, values) = c.Computed.Curves[i];
                if (r.Curves[i].Ok != ok) d.Add($"曲線 {i} の作れたかが違う（答え {r.Curves[i].Ok}・こちら {ok}）");
                else if (ok && r.Curves[i].Count != values.Count) d.Add($"曲線 {i} の点の数が違う（答え {r.Curves[i].Count}・こちら {values.Count}）");
            }
            if (r.CycleOk && c.Computed.CycleOk && !r.Spans.SequenceEqual(c.Spans))
                d.Add($"動いている区間が違う（答え {string.Join(" ", r.Spans)}・こちら {string.Join(" ", c.Spans)}）");
            return d;
        }

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.Mech7603BeforeCore)]
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void Unityの答えと同じ(string sub)
        {
            var files = TestRecords.Find("motion_internal_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            int bad = 0, curvePts = 0, curveOff = 0, cycleOff = 0;
            float curveMax = 0, cycleMax = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var r = MotionInternalRecord.Load(files[i]);
                var c = Compute(r);
                var diffs = CompareExact(r, c);
                diffs.AddRange(MotionInternalRecordTests.CompareComputed(r, c.Computed, CurveTol).Where(x => x.StartsWith("曲線")));
                diffs.AddRange(MotionInternalRecordTests.CompareComputed(r, c.Computed, CycleTol).Where(x => x.StartsWith("1 サイクル")));
                // どれだけ違ったか（値の違いの数と一番大きい差）
                for (int k = 0; k < System.Math.Min(r.Curves.Count, c.Computed.Curves.Count); k++)
                {
                    if (!r.Curves[k].Ok || r.Curves[k].Values.Count != c.Computed.Curves[k].values.Count) continue;
                    for (int t = 0; t < r.Curves[k].Values.Count; t++)
                    {
                        var x = System.Math.Abs(r.Curves[k].Values[t] - c.Computed.Curves[k].values[t]);
                        curvePts++;
                        if (x > 0) { curveOff++; curveMax = System.Math.Max(curveMax, x); }
                    }
                }
                if (r.CycleOk && c.Computed.CycleValues.Count == r.CycleValues.Count)
                    for (int t = 0; t < r.CycleValues.Count; t++)
                    {
                        if (float.IsNaN(r.CycleValues[t])) continue;
                        var x = System.Math.Abs(r.CycleValues[t] - c.Computed.CycleValues[t]);
                        if (x > 0) { cycleOff++; cycleMax = System.Math.Max(cycleMax, x); }
                    }
                string name = TestRecords.Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                _out.WriteLine($"{name}: 動作 {r.Actions.Count}・曲線 {r.Curves.Count(x => x.Ok)}/{r.Curves.Count}・サイクル {(r.CycleOk ? r.CycleMs + " ms" : "なし")}・違い {diffs.Count}");
                if (diffs.Count > 0)
                {
                    bad++;
                    foreach (var x in diffs.Take(10)) _out.WriteLine("  " + x);
                }
            }
            _out.WriteLine($"ファイル {files.Count}・違いのあるファイル {bad}");
            _out.WriteLine($"曲線の点 {curvePts}・値が少し違う点 {curveOff}（一番大きい差 {curveMax:G3}）・1 サイクルの値が少し違う所 {cycleOff}（一番大きい差 {cycleMax:G3}）");
            Assert.Equal(0, bad);
        }

    }
}
