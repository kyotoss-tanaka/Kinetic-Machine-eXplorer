using System.Collections.Generic;
using System.Text;
using Kmx.Core.Settings;
using Kmx.Shared;
using Xunit;

namespace Kmx.CoreTests.App
{
    /// <summary>時間のメニュー（KMX の Time Controller）の値の扱いと、内部処理（ComInner）の時計の進め方</summary>
    public class TimeControllerTests
    {
        [Fact]
        public void 物理のステップごとに進み_端数を持ち越す()
        {
            var c = new TimelineClock();
            c.Play();
            // Fixed Timestep は float で 0.02 より僅かに小さいので、最初のステップは 19 ms、その後は端数を持ち越して 20 ms ずつ
            c.FixedStep();
            Assert.Equal(19, c.TimeInt);
            c.FixedStep();
            Assert.Equal(39, c.TimeInt);
            c.FixedStep();
            Assert.Equal(59, c.TimeInt);
        }

        [Fact]
        public void 一フレームで回すのは0_06秒まで()
        {
            var c = new TimelineClock();
            c.Play();
            c.Advance(1.0);   // 0.06 秒に切られ、物理のステップは 3 回
            Assert.Equal(59, c.TimeInt);
            c.Advance(0.01);  // まだ 1 ステップに満たない
            Assert.Equal(59, c.TimeInt);
            c.Advance(0.01);
            Assert.Equal(79, c.TimeInt);
        }

        [Fact]
        public void 刻みは既定で今のKMXと同じ()
        {
            Assert.Equal(TimelineClock.FixedDeltaTime, new TimelineClock().StepSec);
        }

        [Fact]
        public void 一ms刻みでは一フレームの中で刻みの数だけ論理を回す()
        {
            var c = new TimelineClock(TimelineClock.OneMsStep);
            c.Play();
            var seen = new List<double>();
            c.LogicStep = t => seen.Add(t);
            var n = c.Advance(1.0 / 60.0);   // 60fps の 1 フレーム：16 刻み（端数は次へ持ち越す）
            Assert.Equal(16, n);
            Assert.Equal(16, c.LastSteps);
            Assert.Equal(16, c.TimeInt);
            Assert.Equal(16, seen.Count);
            for (int i = 0; i < seen.Count; i++) Assert.Equal(i + 1, seen[i]);   // 刻みごとに 1 ms ずつ
            Assert.True(c.LastLogicMs >= 0);
            c.Advance(1.0 / 60.0);
            Assert.Equal(33, c.TimeInt);     // 持ち越した端数で 17 刻み
            Assert.Equal(17, c.LastSteps);
        }

        [Fact]
        public void 刻みは正の数だけ()
        {
            Assert.Throws<System.ArgumentOutOfRangeException>(() => new TimelineClock(0f));
        }

        [Fact]
        public void 止めると進まず_倍率で速く進む()
        {
            var c = new TimelineClock();
            c.FixedStep();
            Assert.Equal(0, c.TimeInt);
            c.Play();
            c.Speed = 2.5f;
            c.FixedStep();
            c.FixedStep();
            Assert.Equal(99, c.TimeInt);
        }

        [Fact]
        public void コマ送りは止めていても次のステップで動き_その回は倍率で進まない()
        {
            var c = new TimelineClock();
            c.PendingStep = 10;
            c.FixedStep();
            Assert.Equal(10, c.TimeInt);
            Assert.Equal(0, c.PendingStep);
            c.Play();
            c.PendingStep = -30;   // 0 より前へも戻る（KMX と同じ）
            c.FixedStep();
            Assert.Equal(-20, c.TimeInt);
        }

        [Fact]
        public void Prev_Nextは幅の数で時刻を動かし_表示はサイクルで割った余り()
        {
            var c = new TimelineClock();
            var t = new TimeController(c, 4000);
            Assert.True(c.Playing);
            Assert.Equal(4000, t.ViewCycle);
            t.SetStop(true);
            Assert.False(c.Playing);
            t.Next("4010");
            c.FixedStep();
            Assert.Equal("Cycle Time : 10 msec", t.CycleText);
            t.Prev("20");
            c.FixedStep();
            Assert.Equal("Cycle Time : 3990 msec", t.CycleText);
            // 数でない幅は何もしない
            t.Next("abc");
            Assert.Equal(0, c.PendingStep);
            // 0 より前は、C# の余りのまま負の数で出す（KMX と同じ）
            t.Prev("4000");
            c.FixedStep();
            Assert.Equal("Cycle Time : -10 msec", t.CycleText);
        }

        [Fact]
        public void サイクルの入力欄は0以下なら初めのサイクルに戻し_数でなければそのまま()
        {
            var t = new TimeController(new TimelineClock(), 4000);
            Assert.Null(t.OnCycleText("500"));
            Assert.Equal(500, t.ViewCycle);
            Assert.Null(t.OnCycleText(""));
            Assert.Null(t.OnCycleText("x"));
            Assert.Equal(500, t.ViewCycle);
            Assert.Equal("4000", t.OnCycleText("0"));
            Assert.Equal(4000, t.ViewCycle);
            Assert.Equal("4000", t.OnCycleText("-5"));
        }

        [Fact]
        public void コマ送りの幅は0以下なら1()
        {
            Assert.Equal("1", TimeController.OnStepText("0"));
            Assert.Equal("1", TimeController.OnStepText("-3"));
            Assert.Null(TimeController.OnStepText("10"));
            Assert.Null(TimeController.OnStepText(""));
        }

        [Fact]
        public void 速さの文字は小数2桁()
        {
            var c = new TimelineClock();
            var t = new TimeController(c, 1000);
            Assert.Equal("2.50", t.SetRate(2.5f));
            Assert.Equal(2.5, c.Speed, 9);
        }

        static UnitActionSetting Act(string mech, int cycle, int actions)
        {
            var a = new UnitActionSetting { mechId = mech, name = "u", cycle = cycle };
            for (int i = 0; i < actions; i++) a.actions.Add(new UnitAction());
            return a;
        }

        [Fact]
        public void 初めのサイクルは動作の行があるユニットの最初の物_0なら機番のマスターサイクル()
        {
            var masters = new Dictionary<string, int> { ["M1"] = 3000 };
            // 動作の行が無い物・サイクルが 0 でマスターも無い物は飛ばす
            Assert.Equal(3000, TimeController.DefaultCycleOf(new[] { Act("M1", 500, 0), Act("M2", 0, 1), Act("M1", 0, 2) }, masters));
            Assert.Equal(700, TimeController.DefaultCycleOf(new[] { Act("M2", 700, 1), Act("M1", 0, 1) }, masters));
            Assert.Equal(1000, TimeController.DefaultCycleOf(new[] { Act("M2", 0, 1) }, masters));
            Assert.Equal(1000, TimeController.DefaultCycleOf(null, masters));
        }

        [Fact]
        public void 内部処理の有る無しとマスターサイクルを読む()
        {
            Assert.True(TimeController.HasInner(Encoding.UTF8.GetBytes("[{\"No\":1,\"Type\":0},{\"No\":2,\"Type\":10}]")));
            Assert.False(TimeController.HasInner(Encoding.UTF8.GetBytes("[{\"No\":1,\"Type\":1}]")));
            Assert.False(TimeController.HasInner(Encoding.UTF8.GetBytes("[]")));
            var m = TimeController.ParseMasterCycles(Encoding.UTF8.GetBytes("[{\"mechId\":\"M1\",\"cycle\":2500,\"datas\":[]},{\"mechId\":\"M1\",\"cycle\":9}]"));
            Assert.Equal(2500, m["M1"]);
            Assert.Empty(TimeController.LoadMasterCycles(""));
        }
    }
}
