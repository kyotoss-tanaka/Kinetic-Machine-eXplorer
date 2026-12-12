using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.Core.Motion;
using Kmx.Core.Settings;
using Kmx.CoreTests.Mechanisms;
using Kmx.Shared;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.Motion
{
    /// <summary>
    /// Core の UnitTimeline（内部の時計で動くユニットの位置をステップごとに出す）を、Unity の時刻ごとの動きの答え（timeline_機番.json）の
    /// innerPosition（frames[].u[].i）と比べる。
    /// 入力：ユニットごとの動作設定は motion_internal_ユニット名.json から作り、Unity と同じく MotionPlan.Derive してから足す
    /// （初めの位置も同じ答えの innerPosition）。ComInner が使う物（動作設定の全部・マスターサイクル・I/O のタイミング・内部デバイス）は、
    /// 再生に使った設定（CAD/Test/app/Datas の ActionInfo・TimeChartDataList・InnerProcess・InternalDevice）から読む。
    /// 刻みは答えの fixedDeltaTime。順と数え方は引数（前の形の答えは ComFirst・StepTime）。
    /// 比べ方：答えの時刻とこちらの時刻が同じステップで、位置はビットまで同じ（0 の符号は記録に残らないので == で比べる）
    /// </summary>
    public class UnitTimelineRecordTests
    {
        readonly ITestOutputHelper _out;
        public UnitTimelineRecordTests(ITestOutputHelper output) => _out = output;

        /// <summary>再生に使った設定のフォルダ（作業フォルダの CAD/Test/app/Datas）。無ければ null</summary>
        static string DatasDir()
        {
            var work = Environment.GetEnvironmentVariable("KMX_TEST_WORK_DIR");
            if (string.IsNullOrEmpty(work)) return null;
            var d = Path.Combine(work, "CAD", "Test", "app", "Datas");
            return Directory.Exists(d) ? d : null;
        }



        /// <summary>比べた結果</summary>
        public sealed class Result
        {
            public int Steps, Values, Off, StartStep;
            public float Max;
            public bool TimeMismatch;
            public string MissingUnit;
            public readonly List<string> Notes = new();
        }

        /// <summary>答え 1 つを、UnitTimeline で回して比べる</summary>
        public static Result Run(TimelineRecord rec, IReadOnlyDictionary<string, MotionInternalRecord> internals, string datas,
            UnitTimeline.StepOrder order, UnitTimeline.TimeBase timeBase)
        {
            var res = new Result();
            var actions = SettingsFiles.LoadActions(Path.Combine(datas, "ActionInfo.json"));
            var masters = TimeController.LoadMasterCycles(Path.Combine(datas, "TimeChartDataList.json"));
            masters.TryGetValue(rec.MechId, out var master);
            var io = File.Exists(Path.Combine(datas, "InnerProcess.json")) ? UnitTimelineRunner.IoTimingsOf(File.ReadAllBytes(Path.Combine(datas, "InnerProcess.json")), rec.MechId) : null;
            var dev = File.Exists(Path.Combine(datas, "InternalDevice.json")) ? UnitTimelineRunner.InternalInputsOf(File.ReadAllBytes(Path.Combine(datas, "InternalDevice.json")), rec.MechId) : null;
            var tl = new UnitTimeline(rec.MechId, actions, master, io, dev, (float)rec.FixedDeltaTime, 1f, order, timeBase);
            foreach (var u in rec.Units)
            {
                if (!internals.TryGetValue(u.Name, out var r))
                {
                    res.MissingUnit = u.Name;
                    return res;
                }
                var c = MotionPlanRecordTests.Compute(r);
                // 初めの値は答えの初めの刻みの innerPosition（最初のステップでは、どのユニットも止まっている）
                var i0 = rec.Frames.Count > 0 ? rec.Frames[0].U[tl.Units.Count].Inner : null;
                var inner = i0 != null ? new Vec3((float)i0[0], (float)i0[1], (float)i0[2]) : r.InnerPosition;
                tl.AddUnit(c.Setting, inner, r.IsRotate, r.ExModeChange);
            }
            if (rec.Frames.Count == 0) return res;
            // 答えの初めの時刻まで回す（読み込みの後の最初のステップから書いている）
            var guard = 0;
            do
            {
                tl.Step();
                res.StartStep++;
            } while (tl.time < rec.Frames[0].T && ++guard < 100000);
            for (int f = 0; f < rec.Frames.Count; f++)
            {
                if (f > 0) tl.Step();
                var frame = rec.Frames[f];
                if (tl.time != frame.T)
                {
                    res.TimeMismatch = true;
                    res.Notes.Add($"刻み {f}：時刻が違う（答え {frame.T}・こちら {tl.time}）");
                    return res;
                }
                res.Steps++;
                for (int k = 0; k < frame.U.Count && k < tl.Units.Count; k++)
                {
                    var want = frame.U[k].Inner;
                    var got = tl.Units[k].inner;
                    res.Values++;
                    float dx = Math.Abs((float)want[0] - got.x), dy = Math.Abs((float)want[1] - got.y), dz = Math.Abs((float)want[2] - got.z);
                    var m = Math.Max(dx, Math.Max(dy, dz));
                    if ((float)want[0] != got.x || (float)want[1] != got.y || (float)want[2] != got.z)
                    {
                        res.Off++;
                        res.Max = Math.Max(res.Max, m);
                        if (res.Notes.Count < 10)
                            res.Notes.Add($"刻み {f}（時刻 {frame.T}）・{k + 1} 番目のユニット：答え ({want[0]:R}, {want[1]:R}, {want[2]:R})・こちら ({got.x:R}, {got.y:R}, {got.z:R})");
                    }
                }
            }
            return res;
        }

        [Theory]
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core（前の形：ComInner が先・見つけたステップの時刻から）
        public void 前の形の答えとビットまで同じ(string sub) =>
            Check(sub, UnitTimeline.StepOrder.ComFirst, UnitTimeline.TimeBase.StepTime);

        [Theory]
        [InlineData(TestRecords.Mech7603AfterC)]           // CAD/Test/7603_after_c（形 C：ComInner が先・予定の時刻から）
        public void 形Cの答えとビットまで同じ(string sub) =>
            Check(sub, UnitTimeline.StepOrder.ComFirst, UnitTimeline.TimeBase.Due);

        void Check(string sub, UnitTimeline.StepOrder order, UnitTimeline.TimeBase timeBase)
        {
            var files = TestRecords.Find("timeline_*.json", sub, out var skip);
            var datas = DatasDir();
            if (files == null || datas == null)
            {
                _out.WriteLine(skip ?? "CAD/Test/app/Datas が無いので飛ばす");
                return;
            }
            var internals = (TestRecords.Find("motion_internal_*.json", sub, out _) ?? new List<string>())
                .Select(MotionInternalRecord.Load).GroupBy(r => r.Unit).ToDictionary(g => g.Key, g => g.First());
            int bad = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var rec = TimelineRecord.Load(files[i]);
                var res = Run(rec, internals, datas, order, timeBase);
                string name = TestRecords.Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                if (res.MissingUnit != null)
                {
                    _out.WriteLine($"{name}: motion_internal の答えが無いユニットがある" + (TestRecords.Verbose ? $"（{res.MissingUnit}）" : ""));
                    bad++;
                    continue;
                }
                _out.WriteLine($"{name}: ユニット {rec.Units.Count}・刻み {res.Steps}/{rec.Frames.Count}（初めの {res.StartStep} ステップで答えの初めの時刻）・値 {res.Values}・違う {res.Off}（一番大きい差 {res.Max:G3}）");
                foreach (var n in res.Notes) _out.WriteLine("  " + (TestRecords.Verbose ? n : n.Split('：')[0]));
                if (res.TimeMismatch || res.Off > 0 || res.Steps != rec.Frames.Count) bad++;
            }
            Assert.Equal(0, bad);
        }
    }
}
