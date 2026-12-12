using Godot;
using UVec3 = System.Numerics.Vector3;   // Core の Vec3 に替える（UnityCoords.cs と同じ）
using UQuat = System.Numerics.Quaternion; // Core の Quat に替える

namespace Kmx.Bridge
{
    /// <summary>
    /// Godot の型への薄い口。式は UnityCoords だけにあり、ここは型を詰め替えるだけ。
    /// Unity の値をまだ Godot の Vector3・Quaternion に入れて計算している所（KMX のカメラの写しなど）のための
    /// UnityToGodot・GodotToUnity も、同じ式を通す。
    /// </summary>
    public static class GodotCoords
    {
        public static Vector3 ToGodotPosition(this UVec3 unity)
        {
            var (x, y, z) = UnityCoords.ToGodotPosition(unity);
            return new Vector3(x, y, z);
        }

        public static Vector3 ToGodotDirection(this UVec3 unity) => ToGodotPosition(unity);

        public static Quaternion ToGodotRotation(this UQuat unity)
        {
            var (x, y, z, w) = UnityCoords.ToGodotRotation(unity);
            return new Quaternion(x, y, z, w);
        }

        public static Vector3 ToGodotScale(this UVec3 unity)
        {
            var (x, y, z) = UnityCoords.ToGodotScale(unity);
            return new Vector3(x, y, z);
        }

        /// <summary>Unity の位置・回転・大きさ → Godot の Transform3D</summary>
        public static Transform3D ToGodotTransform(UVec3 position, UQuat rotation, UVec3 scale) =>
            new(new Basis(rotation.ToGodotRotation()).Scaled(scale.ToGodotScale()), position.ToGodotPosition());

        public static UVec3 ToUnityPosition(this Vector3 godot) => UnityCoords.FromGodotPosition(godot.X, godot.Y, godot.Z);
        public static UVec3 ToUnityDirection(this Vector3 godot) => UnityCoords.FromGodotDirection(godot.X, godot.Y, godot.Z);
        public static UQuat ToUnityRotation(this Quaternion godot) => UnityCoords.FromGodotRotation(godot.X, godot.Y, godot.Z, godot.W);
        public static UVec3 ToUnityScale(this Vector3 godot) => UnityCoords.FromGodotScale(godot.X, godot.Y, godot.Z);

        // ── Unity の値を Godot の型のまま持って計算している所のため（式は同じ） ──

        /// <summary>Godot の Vector3 に入れた Unity の位置・方向 → Godot の位置・方向</summary>
        public static Vector3 UnityToGodot(Vector3 unityValues)
        {
            var (x, y, z) = UnityCoords.MirrorPosition(unityValues.X, unityValues.Y, unityValues.Z);
            return new Vector3(x, y, z);
        }

        /// <summary>Godot の位置・方向 → Godot の Vector3 に入れた Unity の位置・方向</summary>
        public static Vector3 GodotToUnity(Vector3 godot) => UnityToGodot(godot);   // 反転は 2 回で元に戻る
    }
}
