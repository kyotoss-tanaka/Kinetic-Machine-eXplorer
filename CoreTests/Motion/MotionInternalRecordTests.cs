using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.CoreTests.Mechanisms;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.Motion
{
    /// <summary>
    /// 動作（内部）の試験の数字（motion_internal_*.json）を読めるか・形が揃っているかを見る。
    /// 今は読みと形だけ。MotionInternal の計算が Core に移ったら（計画の手順 ②）、同じ入力で計算した物と比べる
    /// </summary>
    public class MotionInternalRecordTests
    {
        readonly ITestOutputHelper _out;
        public MotionInternalRecordTests(ITestOutputHelper output) => _out = output;

        const string Sample = """
        { "unit": "U", "kind": "動作（内部）",
          "input": {
            "setting": { "mechId": "M", "name": "U", "mode": 0, "axis": 1, "dir": 1, "cycle": 4.0, "useStroke": false, "strokeMin": null },
            "actions": [ { "trg": "a", "target": 25.0, "acl": 0.1, "isChanged": false }, { "trg": "b", "target": 0.0, "acl": 0.1, "isChanged": false } ],
            "moveDir": [0, 1, 0], "isRotate": false, "exModeChange": false, "isBacket": false, "isLoopAxis": false, "isWrapAxis": false,
            "innerPosition": [0, 0, 0], "cycleMs": 4, "armRadiusMm": 0, "delay": 0,
            "moveObject": { "name": "Rod", "pos": [1, 2, 3], "rot": [0, 0, 0, 1], "localPos": [0, 0, 0], "localRot": [0, 0, 0, 1], "localEuler": [0, 0, 0], "parent": null, "parentRot": [0, 0, 0, 1] }
          },
          "answer": {
            "derived": [
              { "targetPos": [0, 0.025, 0], "startPos": [0, 0, 0], "aclTime": 0.1, "dclTime": 0.1, "velocity": 0.2, "aclVal": 2, "dclVal": 2, "isChanged": false },
              { "targetPos": [0, 0, 0], "startPos": [0, 0.025, 0], "aclTime": 0.1, "dclTime": 0.1, "velocity": 0.2, "aclVal": 2, "dclVal": 2, "isChanged": false }
            ],
            "curves": [
              { "index": 0, "ok": true, "startPos": [0, 0, 0], "targetPos": [0, 0.025, 0], "count": 3, "curve": [0, 0.01, 0.025] },
              { "index": 1, "ok": false, "startPos": [0, 0, 0], "targetPos": [0, 0, 0], "count": 0, "curve": [] }
            ],
            "cycle": { "ok": true, "cycleMs": 4, "spans": [[-1, 2, 0], [2, 3, 1]], "values": [0, 0.025, 0.025, null] },
            "stroke": { "ok": true, "comp": 1, "min": 0, "max": 0.025, "source": "設定", "warning": "" },
            "valueOfInner": 0
          } }
        """;

        [Fact]
        public void 手の形を読む()
        {
            var r = MotionInternalRecord.Parse(Sample);
            Assert.Equal("動作（内部）", r.Kind);
            Assert.Equal(1, MotionInternalRecord.Int(r.Setting, "axis"));
            Assert.Equal(4f, MotionInternalRecord.Num(r.Setting, "cycle"));
            Assert.True(float.IsNaN(MotionInternalRecord.Num(r.Setting, "strokeMin")));
            Assert.Equal("b", MotionInternalRecord.Str(r.Actions[1], "trg"));
            Assert.Equal(new Vec3(0, 1, 0), r.MoveDir);
            Assert.Equal(4, r.CycleMs);
            Assert.True(r.MoveObject.Has);
            Assert.Equal("Rod", r.MoveObject.Name);
            Assert.Equal(new Vec3(0, 0.025f, 0), r.DerivedList[0].TargetPos);
            Assert.Equal(0.2f, r.DerivedList[1].Velocity);
            Assert.Equal(new List<float> { 0, 0.01f, 0.025f }, r.Curves[0].Values);
            Assert.False(r.Curves[1].Ok);
            Assert.Equal(new[] { (-1, 2, 0), (2, 3, 1) }, r.Spans);
            Assert.True(float.IsNaN(r.CycleValues[3]));
            Assert.Equal(1, r.StrokeComp);
            Assert.Equal(0.025f, r.StrokeMax);
            Assert.Equal("設定", r.StrokeSource);
            Assert.Empty(CheckShape(r));
        }

        [Fact]
        public void 形の違いを見つける()
        {
            var r = MotionInternalRecord.Parse(Sample);
            r.DerivedList.RemoveAt(1);
            r.Curves[0].Values.RemoveAt(0);
            r.Spans.Add((3, 5, 2));
            r.CycleValues.RemoveAt(0);
            r.StrokeMin = 1;
            var d = CheckShape(r);
            Assert.Contains("RenewMoveDir の値の数が動作の数と違う（1・動作 2）", d);
            Assert.Contains("曲線 0 の点の数が count と違う（2・count 3）", d);
            Assert.Contains("1 サイクルの位置の数がサイクルと違う（3・4 ms）", d);
            Assert.Contains("動いている区間 [3, 5, 2] がおかしい", d);
            Assert.Contains("可動範囲の min が max より大きい（1・0.025）", d);
            Assert.Equal(5, d.Count);
        }

        /// <summary>形の違いを並べる（無ければ空）</summary>
        public static List<string> CheckShape(MotionInternalRecord r)
        {
            var d = new List<string>();
            if (r.Kind != "動作（内部）") d.Add($"種類が違う（{r.Kind}）");
            foreach (var k in new[] { "mechId", "name", "mode", "axis", "cycle" })
                if (!r.Setting.ContainsKey(k)) d.Add($"動作設定に {k} が無い");
            if (!r.MoveObject.Has) d.Add("動かす物の姿勢が無い");
            if (r.DerivedList.Count != r.Actions.Count) d.Add($"RenewMoveDir の値の数が動作の数と違う（{r.DerivedList.Count}・動作 {r.Actions.Count}）");
            // 曲線は、動作の入出力が揃った時だけ動作ごとに 1 つ（揃わなければ無し）
            if (r.Curves.Count != 0 && r.Curves.Count != r.Actions.Count) d.Add($"曲線の数が動作の数と違う（{r.Curves.Count}・動作 {r.Actions.Count}）");
            for (int i = 0; i < r.Curves.Count; i++)
            {
                var c = r.Curves[i];
                if (c.Index != i) d.Add($"曲線 {i} の番号が {c.Index}");
                if (c.Values.Count != c.Count) d.Add($"曲線 {i} の点の数が count と違う（{c.Values.Count}・count {c.Count}）");
            }
            if (r.CycleOk)
            {
                if (r.CycleCycleMs != r.CycleMs) d.Add($"1 サイクルの長さが input と違う（{r.CycleCycleMs}・input {r.CycleMs} ms）");
                if (r.CycleValues.Count != r.CycleCycleMs) d.Add($"1 サイクルの位置の数がサイクルと違う（{r.CycleValues.Count}・{r.CycleCycleMs} ms）");
            }
            else if (r.CycleValues.Count != 0) d.Add("1 サイクルを作れないのに位置がある");
            // 区間は 2 サイクル目の中で着いた物（始まりは 1 サイクル目のこともあるので負になり得る）
            foreach (var (s, e, i) in r.Spans)
                if (e < s || e < 0 || e >= r.CycleCycleMs || i < 0 || i >= r.Actions.Count) d.Add($"動いている区間 [{s}, {e}, {i}] がおかしい");
            if (r.StrokeOk && !(r.StrokeMin <= r.StrokeMax)) d.Add($"可動範囲の min が max より大きい（{r.StrokeMin:R}・{r.StrokeMax:R}）");
            return d;
        }

        /// <summary>Godot（Core）で同じ入力から計算した物：動作ごとの曲線（SimChain）と 1 サイクルの位置（TryBuildCycle）</summary>
        public sealed class Computed
        {
            public List<(bool ok, List<float> values)> Curves = new();
            public bool CycleOk;
            public List<float> CycleValues = new();
        }

        /// <summary>
        /// 答えと計算した物を比べる（比べ方。計算が Core に来たらこれで比べる）：
        /// - curves は、答えが ok=true の物だけ値を比べる。ok=false の物は「同じ入力で計算しても false になる」ことだけを確かめる
        ///   （curves は各動作を初めの位置から動かした形で作るので、戻りの動作は動く量が 0 で SimChain が false を返す。7603 の 29 個はどれもこれ）。
        /// - 戻りの動作の動きは cycle.values（1 ms ごと）で比べる（作れたかも同じか見る）。位置の無い所（NaN）は NaN 同士で同じ
        /// </summary>
        public static List<string> CompareComputed(MotionInternalRecord r, Computed c, float tol)
        {
            var d = new List<string>();
            static bool Same(float a, float b, float tol) => (float.IsNaN(a) && float.IsNaN(b)) || System.Math.Abs(a - b) <= tol;
            if (c.Curves.Count != r.Curves.Count) d.Add($"曲線の数が違う（答え {r.Curves.Count}・こちら {c.Curves.Count}）");
            for (int i = 0; i < System.Math.Min(c.Curves.Count, r.Curves.Count); i++)
            {
                var (ok, values) = c.Curves[i];
                var e = r.Curves[i];
                if (!e.Ok)
                {
                    if (ok) d.Add($"曲線 {i}: 答えは作れない（false）のに、こちらは作れた");
                    continue;
                }
                if (!ok) { d.Add($"曲線 {i}: 答えは作れたのに、こちらは作れない"); continue; }
                if (values.Count != e.Values.Count) { d.Add($"曲線 {i}: 点の数が違う（答え {e.Values.Count}・こちら {values.Count}）"); continue; }
                int at = Enumerable.Range(0, values.Count).FirstOrDefault(k => !Same(e.Values[k], values[k], tol), -1);
                if (at >= 0) d.Add($"曲線 {i}: {at} ms で違う（答え {e.Values[at]:R}・こちら {values[at]:R}）");
            }
            if (c.CycleOk != r.CycleOk) d.Add($"1 サイクルを作れたかが違う（答え {r.CycleOk}・こちら {c.CycleOk}）");
            else if (r.CycleOk)
            {
                if (c.CycleValues.Count != r.CycleValues.Count) d.Add($"1 サイクルの位置の数が違う（答え {r.CycleValues.Count}・こちら {c.CycleValues.Count}）");
                else
                {
                    int at = Enumerable.Range(0, c.CycleValues.Count).FirstOrDefault(k => !Same(r.CycleValues[k], c.CycleValues[k], tol), -1);
                    if (at >= 0) d.Add($"1 サイクル: {at} ms で違う（答え {r.CycleValues[at]:R}・こちら {c.CycleValues[at]:R}）");
                }
            }
            return d;
        }

        /// <summary>答えをそのまま「計算した物」にした形（比べ方の確かめ用）</summary>
        static Computed AsComputed(MotionInternalRecord r) => new()
        {
            Curves = r.Curves.Select(c => (c.Ok, c.Values.ToList())).ToList(),
            CycleOk = r.CycleOk,
            CycleValues = r.CycleValues.ToList(),
        };

        [Fact]
        public void 比べ方_作れない曲線は作れないことだけを見る()
        {
            var r = MotionInternalRecord.Parse(Sample);
            Assert.Empty(CompareComputed(r, AsComputed(r), 1e-6f));
            // 答えが false の曲線は、こちらも false なら値は見ない
            var c = AsComputed(r);
            c.Curves[1] = (false, new List<float> { 9, 9 });
            Assert.Empty(CompareComputed(r, c, 1e-6f));
            // こちらが作れてしまったら違い
            c.Curves[1] = (true, new List<float>());
            Assert.Equal(new[] { "曲線 1: 答えは作れない（false）のに、こちらは作れた" }, CompareComputed(r, c, 1e-6f));
            // 作れた曲線は値を比べる
            c = AsComputed(r);
            c.Curves[0].values[1] = 0.02f;
            Assert.Equal(new[] { "曲線 0: 1 ms で違う（答え 0.01・こちら 0.02）" }, CompareComputed(r, c, 1e-6f));
            // 戻りの動作は 1 サイクルの位置で比べる（NaN は NaN 同士で同じ）
            c = AsComputed(r);
            c.CycleValues[2] = 0.02f;
            Assert.Equal(new[] { "1 サイクル: 2 ms で違う（答え 0.025・こちら 0.02）" }, CompareComputed(r, c, 1e-6f));
            c.CycleValues[2] = 0.025f;
            c.CycleValues[3] = 0f;
            Assert.Single(CompareComputed(r, c, 1e-6f));
        }

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.Mech7603BeforeCore)]
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void Unityの書き出しを読める(string sub)
        {
            var files = TestRecords.Find("motion_internal_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            int bad = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var r = MotionInternalRecord.Load(files[i]);
                var diffs = CheckShape(r);
                string name = TestRecords.Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                _out.WriteLine($"{name}: {(r.IsRotate ? "回転" : "直動")}・動作 {r.Actions.Count}・曲線 {r.Curves.Count}（作れない {r.Curves.Count(c => !c.Ok)}）・" +
                               $"サイクル {(r.CycleOk ? $"{r.CycleCycleMs} ms・区間 {r.Spans.Count}" : "作れない")}・可動範囲 {(r.StrokeOk ? "あり" : "なし")}・形の違い {diffs.Count}");
                if (diffs.Count > 0)
                {
                    bad++;
                    foreach (var x in diffs.Take(10)) _out.WriteLine("  " + x);
                }
            }
            _out.WriteLine($"ファイル {files.Count}・形の違いのあるファイル {bad}");
            Assert.Equal(0, bad);
        }
    }
}
