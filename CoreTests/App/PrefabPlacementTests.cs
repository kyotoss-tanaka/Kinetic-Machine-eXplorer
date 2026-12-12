using System.Text;
using Kmx.Core.Math3D;
using Kmx.CoreTests.Frames;
using Kmx.Shared;
using Xunit;

namespace Kmx.CoreTests.App
{
    /// <summary>PrefabInfo.json の初めの位置・回転でプレハブを置く（KMX の BuildMechPoses・PlacePrefab の写し）</summary>
    public class PrefabPlacementTests
    {
        static PrefabPlacement P(string json) => PrefabPlacement.Parse(Encoding.UTF8.GetBytes(json));

        [Fact]
        public void 機番ごとに最初の行の値を使い_0なら置かない()
        {
            var p = P("[{\"mechId\":\"M\",\"name\":\"A.prefab\",\"pos\":[0.001,0,0],\"rot\":[0,90,0]}," +
                      "{\"mechId\":\"M\",\"name\":\"B.prefab\",\"pos\":[5,5,5],\"rot\":[0,0,0]}," +
                      "{\"mechId\":\"Z\",\"name\":\"C.prefab\",\"pos\":[0,0,0],\"rot\":[0,0,0]}," +
                      "{\"mechId\":\"N\",\"name\":\"D.prefab\"}]");
            Assert.Single(p.MechPoses);
            var (pos, rot) = p.PoseOf("M");
            Assert.Equal(new Vec3(0.001f, 0, 0), pos);
            Assert.Equal(Quat.Euler(0, 90, 0), rot);
            Assert.Equal(Vec3.zero, p.PoseOf("Z").position);
            Assert.Equal(Quat.identity, p.PoseOf(null).rotation);
        }

        [Fact]
        public void 名前で引き_無ければ含む行_置く時はプレハブの向きを残す()
        {
            var p = P("[{\"mechId\":\"M\",\"name\":\"A-00.prefab\",\"pos\":[1,2,3],\"rot\":[0,90,0]}]");
            Assert.NotNull(p.Find("A-00"));
            Assert.NotNull(p.Find("A"));      // 含む
            Assert.Null(p.Find("X"));

            var f = new TestFrame("A-00") { rotation = Quat.Euler(10, 0, 0) };
            Assert.Equal("M", p.Place(f, "A-00"));
            Assert.Equal(new Vec3(1, 2, 3), f.position);
            Assert.Equal(Quat.Euler(0, 90, 0) * Quat.Euler(10, 0, 0), f.rotation);

            // 引けないプレハブは原点・回転なし（向きはそのまま）
            var g = new TestFrame("X") { position = new Vec3(4, 4, 4), rotation = Quat.Euler(10, 0, 0) };
            Assert.Null(p.Place(g, "X"));
            Assert.Equal(Vec3.zero, g.position);
            Assert.Equal(Quat.Euler(10, 0, 0), g.rotation);
        }
    }
}
