using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// ピストンクランク・揺動の答え（piston_／swing_*.json）の "pose"（置いた後の各スロットの様子。refine-URP 5e9ab01）を読めるか・形が揃っているかを見る。
    /// 今は読みと形だけ。Core に IFrame の Solver（Initialize・RenewPos）が来たら、同じ値で置いた様子と比べる
    /// </summary>
    public class StrokePoseRecordTests
    {
        readonly ITestOutputHelper _out;
        public StrokePoseRecordTests(ITestOutputHelper output) => _out = output;

        /// <summary>形の違いを並べる（無ければ空）。lo・hi は同じファイルの "input" の可動範囲</summary>
        public static List<string> CheckShape(ExMechRecord r, string infoType, float lo, float hi)
        {
            var d = new List<string>();
            var names = r.InputSlots.Select(s => s.Name).ToList();
            var head = new[] { "main", "guide", "pntA", "slider" };
            if (names.Count < 7 || !names.Take(4).SequenceEqual(head) || !names.Skip(4).Select((n, i) => n == $"axis{i}").All(x => x))
                d.Add($"スロットの並びが main・guide・pntA・slider・axis0〜（3 つ以上）でない（{string.Join("・", names)}）");
            if (!r.WorkSpace.Has) d.Add("workSpace が無い");
            if (r.InputKind != "stroke") d.Add($"入力の種類が stroke でない（{r.InputKind}）");
            if (r.Lo != lo || r.Hi != hi) d.Add($"可動範囲が input と違う（pose {r.Lo:R}〜{r.Hi:R}・input {lo:R}〜{hi:R}）");
            // ExMechTestRecord.Range：lo〜hi を 20 等分
            if (r.Samples.Count != 21) d.Add($"値の数が 21 でない（{r.Samples.Count}）");
            else
                for (int i = 0; i <= 20; i++)
                {
                    var e = r.Lo + ((r.Hi - r.Lo) * i / 20);
                    if (!(Math.Abs(e - r.Samples[i].Value) <= 1e-6 * Math.Max(1e-3, Math.Max(Math.Abs(r.Lo), Math.Abs(r.Hi)))))
                        d.Add($"{i} 番目の値が違う（{e:R} のはず・{r.Samples[i].Value:R}）");
                }
            if (r.Fields.Count == 0) d.Add("機構の値が無い");
            // 機構の値は「型.名前」。その機構の型と元の型 ExMechInfo に加え、Core に移した後は Core の型（PistonCrankSolver・SwingSolver・StrokeDrive など）の欄も入る
            if (r.Fields.Keys.Any(k => k.IndexOf('.') <= 0))
                d.Add("機構の値の名前が「型.名前」でない物がある");
            if (!r.Fields.Keys.Any(k => k.StartsWith(infoType + ".", StringComparison.Ordinal))) d.Add($"{infoType} の値が無い");
            var keys = r.Fields.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            foreach (var s in r.Samples)
            {
                if (!s.Fields.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(keys)) { d.Add($"値 {s.Value} の機構の値の名前が揃っていない"); break; }
                if (!s.Slots.Select(x => x.Name).SequenceEqual(names)) { d.Add($"値 {s.Value} のスロットの並びが input と違う"); break; }
                var lost = s.Slots.Where((x, i) => r.InputSlots[i].HasModel && (!x.HasModel || !x.Root.Has || !x.Model.Has)).Select(x => x.Name).ToList();
                if (lost.Count > 0) { d.Add($"値 {s.Value} で、input にモデルがあるスロットの様子が無い（{string.Join("・", lost)}）"); break; }
            }
            return d;
        }

        void Run(string prefix, string infoType, string sub, Func<string, (float lo, float hi)> range)
        {
            var files = TestRecords.Find(prefix + "_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            int bad = 0, none = 0;
            for (int i = 0; i < files.Count; i++)
            {
                string name = TestRecords.Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                var r = ExMechRecord.LoadPose(files[i], prefix);
                if (r == null)
                {
                    none++;
                    _out.WriteLine($"{name}: pose 無し（解けなかった時か、5e9ab01 より前の書き出し）");
                    continue;
                }
                var (lo, hi) = range(files[i]);
                var diffs = CheckShape(r, infoType, lo, hi);
                int ng = r.Samples.Count(s => !s.Ok);
                _out.WriteLine($"{name}: ストローク {r.Lo * 1000:0.###}〜{r.Hi * 1000:0.###}mm・値 {r.Samples.Count}（解けない {ng}）・スロット {r.InputSlots.Count}・機構の値 {r.Fields.Count}・形の違い {diffs.Count}");
                if (diffs.Count > 0)
                {
                    bad++;
                    foreach (var x in diffs.Take(10)) _out.WriteLine("  " + x);
                }
            }
            _out.WriteLine($"ファイル {files.Count}・pose あり {files.Count - none}・形の違いのあるファイル {bad}");
            Assert.Equal(0, bad);
        }

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.Mech7603BeforeCore)]
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void ピストンクランクのposeを読める(string sub) =>
            Run("piston", "ExMechPistonCrankInfo", sub, f => { var p = PistonRecord.Load(f); return (p.Lo, p.Hi); });

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.Mech7603BeforeCore)]
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void 揺動のposeを読める(string sub) =>
            Run("swing", "ExMechSwingInfo", sub, f => { var s = SwingRecord.Load(f); return (s.Lo, s.Hi); });
    }
}
