// 座標の変換の 1 か所（Unity の座標 ↔ Godot の座標）。Godot に頼らない数の計算だけ（CoreTests でもそのまま試す）。
// Unity の値の型は、今は System.Numerics の Vector3・Quaternion で代えている。
// Core の Vec3・Quat が来たら、下の 2 行の別名と、その下の「型から数を出す・数から型を作る」4 つだけを替える
// （Core の型は x・y・z・w が小文字のフィールド）。
using UVec3 = System.Numerics.Vector3;
using UQuat = System.Numerics.Quaternion;

namespace Kmx.Bridge
{
    /// <summary>
    /// Unity（左手系・Y 上）と Godot（右手系・Y 上）の座標の変換。GLB を作った時（prefab2glb）と同じく、Z を反転する：
    ///   位置・向き（方向）・頂点：(x, y, z) → (x, y, -z)
    ///   回転（四元数）：(x, y, z, w) → (-x, -y, z, w)
    ///   大きさ（スケール）：そのまま
    /// 反転はどちら向きも同じ式（2 回で元に戻る）。長さの単位は m のまま。
    /// Godot の場面は glTF の座標そのもの（Godot は glTF を変えずに読む）なので、GLB の中の値とも同じ座標になる。
    /// </summary>
    public static class UnityCoords
    {
        // ── Unity の型との出入り（Core の型に替える時は、ここの 4 つだけを直す） ──
        static (float x, float y, float z) Of(UVec3 v) => (v.X, v.Y, v.Z);
        static UVec3 Vec(float x, float y, float z) => new(x, y, z);
        static (float x, float y, float z, float w) Of(UQuat q) => (q.X, q.Y, q.Z, q.W);
        static UQuat Quat(float x, float y, float z, float w) => new(x, y, z, w);

        // ── 変換の式（数だけ） ──

        /// <summary>位置・方向：Z を反転（どちら向きも同じ）</summary>
        public static (float x, float y, float z) MirrorPosition(float x, float y, float z) => (x, y, -z);

        /// <summary>回転：X・Y を反転（どちら向きも同じ）。Z の反転 M で R → M R M にした物</summary>
        public static (float x, float y, float z, float w) MirrorRotation(float x, float y, float z, float w) => (-x, -y, z, w);

        // ── Unity の型 → Godot の数 ──

        public static (float x, float y, float z) ToGodotPosition(UVec3 unity)
        {
            var (x, y, z) = Of(unity);
            return MirrorPosition(x, y, z);
        }

        /// <summary>方向（前・上など）は位置と同じ式</summary>
        public static (float x, float y, float z) ToGodotDirection(UVec3 unity) => ToGodotPosition(unity);

        public static (float x, float y, float z, float w) ToGodotRotation(UQuat unity)
        {
            var (x, y, z, w) = Of(unity);
            return MirrorRotation(x, y, z, w);
        }

        /// <summary>大きさはそのまま</summary>
        public static (float x, float y, float z) ToGodotScale(UVec3 unity) => Of(unity);

        // ── Godot の数 → Unity の型 ──

        public static UVec3 FromGodotPosition(float x, float y, float z)
        {
            var (ux, uy, uz) = MirrorPosition(x, y, z);
            return Vec(ux, uy, uz);
        }

        public static UVec3 FromGodotDirection(float x, float y, float z) => FromGodotPosition(x, y, z);

        public static UQuat FromGodotRotation(float x, float y, float z, float w)
        {
            var (ux, uy, uz, uw) = MirrorRotation(x, y, z, w);
            return Quat(ux, uy, uz, uw);
        }

        public static UVec3 FromGodotScale(float x, float y, float z) => Vec(x, y, z);
    }
}
