using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.CoreTests.Frames;
using Kmx.CoreTests.Mechanisms;
using Kmx.CoreTests.Motion;
using Kmx.Shared;
using Xunit;
using Xunit.Abstractions;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<Kmx.Core.Mechanisms.IFrame>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.CoreTests.App
{
    /// <summary>選んだユニットの主軸を手で動かす（MainAxisManual。KMX のマニュアルの写し）を、手で作ったユニットと Unity の書き出しで確かめる</summary>
    public class MainAxisManualTests
    {
        readonly ITestOutputHelper _out;
        public MainAxisManualTests(ITestOutputHelper output) => _out = output;

        static KmxUnitBuild.Unit Unit(UnitActionSetting s, TestFrame move = null) =>
            new() { Def = new KmxUnitBuild.UnitDef { name = "U" }, action = s, moveObject = move ?? new TestFrame("Move") };

        static void Near(Vec3 e, Vec3 a) => Assert.True((e - a).magnitude < 1e-5, $"{e} と {a}");

        [Fact]
        public void 内部の直動はタイムチャートの範囲で_mmをmにして入れる()
        {
            var move = new TestFrame("Move");
            var s = new UnitActionSetting { mode = 0, axis = 1, actions = { new() { target = 25, dir = 1, endName = "上" }, new() { target = 0, dir = 1, endName = "下" } } };
            var m = MainAxisManual.For(Unit(s, move));
            Assert.True(m.CanMove);
            Assert.Equal("mm", m.UnitText);
            Assert.Equal(0f, m.Min);
            Assert.Equal(25f, m.Max);
            Assert.Equal(0f, m.Value);
            Assert.Equal("範囲 0〜25mm（タイムチャートの範囲）\n位置：上 25mm・下 0mm", m.Note);
            m.Set(10);
            Near(new Vec3(0, 0.01f, 0), move.localPosition);
            m.Set(30);
            Assert.Equal(25f, m.Value);
            Near(new Vec3(0, 0.025f, 0), move.localPosition);
            // 今の姿勢から読み直すと同じ値
            Assert.Equal(25f, MainAxisManual.For(Unit(s, move)).Value, 3);
        }

        [Fact]
        public void 内部の回転はKMXToolの可動範囲を1行目の向きとオフセットで直す()
        {
            var move = new TestFrame("Move");
            // 見た目の角度＝値 ×（−1）＋ 5
            var s = new UnitActionSetting { mode = 1, axis = 2, useStroke = true, strokeMin = -10, strokeMax = 90, actions = { new() { target = 0, dir = -1, offset = 5 }, new() { target = 80, dir = -1, offset = 5 } } };
            Assert.True(MainAxisManual.TryStrokeRange(s, true, out var a, out var b));
            Assert.Equal(-85f, a);
            Assert.Equal(15f, b);
            var m = MainAxisManual.For(Unit(s, move));
            Assert.Equal(-10f, m.Min);
            Assert.Equal(90f, m.Max);
            Assert.Equal(5f, m.Origin);   // 値 5 で見た目 0°
            m.Set(30);
            Near(new Vec3(0, 0, 335), move.localEulerAngles);   // −25° は 335° で返る（Unity と同じ）
            Assert.Equal(30f, MainAxisManual.For(Unit(s, move)).Value, 3);
        }

        [Fact]
        public void 内部の回転で可動範囲が無ければ前後180度()
        {
            var s = new UnitActionSetting { mode = 1, axis = 0, actions = { new() { target = 0, dir = 1 }, new() { target = 270, dir = 1 } } };
            var m = MainAxisManual.For(Unit(s));
            Assert.Equal(-180f, m.Min);
            Assert.Equal(270f, m.Max);
            Assert.StartsWith("範囲 -180〜270°（可動範囲なし）", m.Note);
        }

        [Fact]
        public void 外部はタグの値を倍率で割って入れる()
        {
            var move = new TestFrame("Move");
            var s = new UnitActionSetting { mode = 2, axis = 0, dir = 1, offset = 0, rate = 1000 };
            var m = MainAxisManual.For(Unit(s, move));
            Assert.True(m.CanMove);
            Assert.True(m.Integer);
            Assert.True(float.IsInfinity(m.Max));
            m.Set(12.6f);
            Assert.Equal(13f, m.Value);
            Near(new Vec3(0.013f, 0, 0), move.localPosition);   // 倍率 1000＝1m あたり 1000
        }

        [Fact]
        public void 動かせない物は理由を出す()
        {
            Assert.Equal("動作設定が無いので動きません", MainAxisManual.For(Unit(null)).Reason);
            Assert.False(MainAxisManual.For(Unit(new UnitActionSetting { mode = 0, exModeChange = true, actions = { new() } })).CanMove);
            Assert.Equal("この動作の種類（動作表）は、まだ手で動かせません", MainAxisManual.For(Unit(new UnitActionSetting { file = true })).Reason);
            Assert.Equal("この動作の種類（ロボット）は、まだ手で動かせません", MainAxisManual.For(Unit(new UnitActionSetting { mode = 4 })).Reason);
            var u = Unit(new UnitActionSetting { mode = 1, actions = { new() } });
            u.ex = new KmxUnitBuild.ExMech { type = 5 };
            var m = MainAxisManual.For(u, "準備中");
            Assert.False(m.CanMove);
            Assert.Equal("準備中", m.Reason);
        }

        /// <summary>
        /// Unity の書き出し（motion_internal_*.json の stroke）と、直動の範囲が合うか。KMX は直動のシリンダで型式から推定した範囲を、
        /// 位置の幅と合う時だけ使う（＝タイムチャートの範囲）ので、写していない推定の代わりのタイムチャートの範囲と同じになるはず
        /// </summary>
        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.Mech7603BeforeCore)]
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void 直動の範囲はUnityの可動範囲と合う(string sub)
        {
            var files = TestRecords.Find("motion_internal_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            int compared = 0, bad = 0, notCopied = 0;
            foreach (var f in files)
            {
                var r = MotionInternalRecord.Load(f);
                if (r.IsRotate || !r.StrokeOk || r.ExModeChange) continue;
                var s = new UnitActionSetting
                {
                    mode = MotionInternalRecord.Int(r.Setting, "mode"), axis = MotionInternalRecord.Int(r.Setting, "axis"),
                    dir = MotionInternalRecord.Int(r.Setting, "dir"), offset = MotionInternalRecord.Int(r.Setting, "offset"),
                    useStroke = MotionInternalRecord.Bool(r.Setting, "useStroke"),
                    strokeMin = MotionInternalRecord.Num(r.Setting, "strokeMin"), strokeMax = MotionInternalRecord.Num(r.Setting, "strokeMax"),
                    actions = r.Actions.Select(a => new UnitAction
                    {
                        target = MotionInternalRecord.Num(a, "target"), dir = MotionInternalRecord.Int(a, "dir"), offset = MotionInternalRecord.Num(a, "offset"),
                    }).ToList(),
                };
                var m = MainAxisManual.For(Unit(s));
                // 手動の範囲（動作設定の位置）→ 見た目の位置（m）
                var first = s.actions[0];
                float Conv(float v) => (v * (first.dir == 0 ? 1 : first.dir) + first.offset) / 1000f;
                float lo = Math.Min(Conv(m.Min), Conv(m.Max)), hi = Math.Max(Conv(m.Min), Conv(m.Max));
                compared++;
                bool same = Math.Abs(lo - r.StrokeMin) < 1e-6 && Math.Abs(hi - r.StrokeMax) < 1e-6;
                // モータの直動は KMX が LM ガイド（無ければベルトのプーリ）の端から推定する。それは写していないので、違っても並べるだけ
                bool guide = !same && r.StrokeSource.StartsWith("推定", StringComparison.Ordinal) && !(Math.Abs(r.StrokeMax - r.StrokeMin - (hi - lo)) < 1e-6);
                if (guide) notCopied++;
                else if (!same) bad++;
                _out.WriteLine($"{(TestRecords.Verbose ? Path.GetFileName(f) : $"{compared} 個目")}: 答え {r.StrokeMin * 1000:0.###}〜{r.StrokeMax * 1000:0.###}mm・こちら {lo * 1000:0.###}〜{hi * 1000:0.###}mm" +
                               (same ? "" : guide ? "　違う（推定の幅が位置の幅と違う＝LM ガイドなどからの推定。写していない）" : "　違う"));
            }
            _out.WriteLine($"比べた直動 {compared}・違う {bad}・写していない推定 {notCopied}");
            Assert.Equal(0, bad);
        }
    }
}
