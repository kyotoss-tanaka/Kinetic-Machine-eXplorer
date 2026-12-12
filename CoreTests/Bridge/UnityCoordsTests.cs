using System;
using System.Numerics;
using Kmx.Bridge;
using Xunit;

namespace Kmx.CoreTests.Bridge
{
    /// <summary>座標の変換（Unity ↔ Godot）の式の試験。値は作った数だけ（客先のデータは使わない）</summary>
    public class UnityCoordsTests
    {
        static readonly Random Rng = new(12345);

        static Vector3 RandVec() => new((float)(Rng.NextDouble() * 20 - 10), (float)(Rng.NextDouble() * 20 - 10), (float)(Rng.NextDouble() * 20 - 10));

        static Quaternion RandQuat()
        {
            var axis = Vector3.Normalize(RandVec() + new Vector3(1e-3f, 0, 0));
            return Quaternion.CreateFromAxisAngle(axis, (float)(Rng.NextDouble() * Math.PI * 2));
        }

        static Vector3 V((float x, float y, float z) t) => new(t.x, t.y, t.z);
        static Quaternion Q((float x, float y, float z, float w) t) => new(t.x, t.y, t.z, t.w);

        static void Near(Vector3 a, Vector3 b, float eps = 1e-5f) =>
            Assert.True(Vector3.Distance(a, b) <= eps * (1 + a.Length()), $"{a} と {b} が違う");

        // 同じ回転か（q と -q は同じ回転）
        static void SameRotation(Quaternion a, Quaternion b, float eps = 1e-5f) =>
            Assert.True(1 - MathF.Abs(Quaternion.Dot(a, b)) <= eps, $"{a} と {b} が違う回転");

        [Fact]
        public void 位置はZを反転する()
        {
            Assert.Equal((1f, 2f, -3f), UnityCoords.ToGodotPosition(new Vector3(1, 2, 3)));
            Assert.Equal(new Vector3(1, 2, -3), UnityCoords.FromGodotPosition(1, 2, 3));
        }

        [Fact]
        public void 回転はXとYを反転する()
        {
            Assert.Equal((-0.1f, -0.2f, 0.3f, 0.9f), UnityCoords.ToGodotRotation(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f)));
            Assert.Equal(new Quaternion(-0.1f, -0.2f, 0.3f, 0.9f), UnityCoords.FromGodotRotation(0.1f, 0.2f, 0.3f, 0.9f));
        }

        [Fact]
        public void 大きさはそのまま()
        {
            Assert.Equal((1f, 2f, 3f), UnityCoords.ToGodotScale(new Vector3(1, 2, 3)));
        }

        [Fact]
        public void 行って戻ると元の値()
        {
            for (int i = 0; i < 1000; i++)
            {
                var p = RandVec();
                var (x, y, z) = UnityCoords.ToGodotPosition(p);
                Assert.Equal(p, UnityCoords.FromGodotPosition(x, y, z));

                var q = RandQuat();
                var (qx, qy, qz, qw) = UnityCoords.ToGodotRotation(q);
                Assert.Equal(q, UnityCoords.FromGodotRotation(qx, qy, qz, qw));
            }
        }

        [Fact]
        public void 回した点を直すのと_直してから回すのは同じ()
        {
            // Unity で q で v を回してから Godot へ直した物 ＝ Godot へ直した q で、Godot へ直した v を回した物
            for (int i = 0; i < 1000; i++)
            {
                var q = RandQuat();
                var v = RandVec();
                var expected = V(UnityCoords.ToGodotPosition(Vector3.Transform(v, q)));
                var actual = Vector3.Transform(V(UnityCoords.ToGodotPosition(v)), Q(UnityCoords.ToGodotRotation(q)));
                Near(expected, actual);
            }
        }

        [Fact]
        public void 回転を重ねてから直すのと_直してから重ねるのは同じ()
        {
            for (int i = 0; i < 1000; i++)
            {
                var a = RandQuat();
                var b = RandQuat();
                var expected = Q(UnityCoords.ToGodotRotation(a * b));
                var actual = Q(UnityCoords.ToGodotRotation(a)) * Q(UnityCoords.ToGodotRotation(b));
                SameRotation(expected, actual);
            }
        }

        [Fact]
        public void 親子の位置を直すのと_直してから親子にするのは同じ()
        {
            // 世界の位置 = 親の位置 + 親の回転 * 子の位置（大きさ 1）
            for (int i = 0; i < 1000; i++)
            {
                var pp = RandVec(); var pq = RandQuat(); var cp = RandVec();
                var unityWorld = pp + Vector3.Transform(cp, pq);
                var expected = V(UnityCoords.ToGodotPosition(unityWorld));
                var actual = V(UnityCoords.ToGodotPosition(pp)) + Vector3.Transform(V(UnityCoords.ToGodotPosition(cp)), Q(UnityCoords.ToGodotRotation(pq)));
                Near(expected, actual);
            }
        }

        [Fact]
        public void Unityの前はGodotの後ろ向き()
        {
            // Unity の前 (0,0,1) は Godot の (0,0,-1)（Godot のカメラは -Z を向く）。Y 軸 90° は Unity で前を右 (1,0,0) へ回す
            Assert.Equal((0f, 0f, -1f), UnityCoords.ToGodotDirection(new Vector3(0, 0, 1)));
            var unityYaw90 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
            Near(new Vector3(1, 0, 0), Vector3.Transform(new Vector3(0, 0, 1), unityYaw90));
            var g = Q(UnityCoords.ToGodotRotation(unityYaw90));
            Near(new Vector3(1, 0, 0), Vector3.Transform(new Vector3(0, 0, -1), g));
        }
    }
}
