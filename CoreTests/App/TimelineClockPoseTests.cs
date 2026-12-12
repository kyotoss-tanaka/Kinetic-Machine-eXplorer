using Kmx.Core.Math3D;
using Kmx.CoreTests.Frames;
using Kmx.Shared;
using Xunit;

namespace Kmx.CoreTests.App
{
    /// <summary>時刻で動かす時の時計（TimelineClock）と、初めの姿勢・書く所（TimelinePose）</summary>
    public class TimelineClockPoseTests
    {
        [Fact]
        public void 時計は再生中だけ進み_止める_0へ戻せる()
        {
            var c = new TimelineClock();
            Assert.Equal(0, c.Tick(0.5));
            Assert.Equal(0, c.TimeMs);
            c.Play();
            c.Tick(0.25);
            Assert.Equal(250, c.TimeMs, 9);
            c.Speed = 2;
            c.Tick(0.1);
            Assert.Equal(450, c.TimeMs, 9);
            c.Stop();
            c.Tick(1);
            Assert.Equal(450, c.TimeMs, 9);
            c.Reset();
            Assert.Equal(0, c.TimeMs);
            Assert.False(c.Playing);
            c.Seek(-5);
            Assert.Equal(0, c.TimeMs);
        }

        [Fact]
        public void サイクルの中の時刻と何サイクル目かに分ける()
        {
            Assert.Equal((0L, 0.0), TimelineClock.Split(0, 4000));
            Assert.Equal((0L, 3999.5), TimelineClock.Split(3999.5, 4000));
            Assert.Equal((1L, 0.0), TimelineClock.Split(4000, 4000));
            Assert.Equal((2L, 500.0), TimelineClock.Split(8500, 4000));
            // サイクルが無い時は通しのまま
            Assert.Equal((0L, 8500.0), TimelineClock.Split(8500, 0));
        }

        [Fact]
        public void 初めの姿勢を取り_書いて_戻す()
        {
            var parent = new TestFrame("Parent") { position = new Vec3(1, 0, 0), rotation = Quat.Euler(0, 30, 0) };
            var f = new TestFrame("Move", parent) { localPosition = new Vec3(0, 0.1f, 0), localRotation = Quat.Euler(0, 0, 20) };
            var p = new TimelinePose(f);
            Assert.Equal(new Vec3(0, 0.1f, 0), p.InitPos);
            Assert.True(FrameSpec.RotDiff(Quat.Euler(0, 0, 20), p.InitRot) < 1e-5);
            Assert.True((p.InitEuler - new Vec3(0, 0, 20)).magnitude < 1e-3);
            p.SetLocalPosition(new Vec3(0, 0.2f, 0));
            p.SetLocalRotation(Quat.Euler(0, 0, 45));
            Assert.Equal(new Vec3(0, 0.2f, 0), f.localPosition);
            Assert.True(FrameSpec.RotDiff(Quat.Euler(0, 0, 45), f.localRotation) < 1e-5);
            p.Restore();
            Assert.True((f.localPosition - new Vec3(0, 0.1f, 0)).magnitude < 1e-6);
            Assert.True(FrameSpec.RotDiff(Quat.Euler(0, 0, 20), f.localRotation) < 1e-5);
        }
    }
}
