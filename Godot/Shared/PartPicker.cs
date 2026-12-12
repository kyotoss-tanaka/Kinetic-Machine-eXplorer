using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Kmx.Shared
{
    /// <summary>
    /// 押した所の部品を探す。KMX の写し：
    /// - 当たりの形は、部品（描く物を持つノード）ごとの箱。箱はメッシュの外形（ローカル）を部品の向き・大きさで置いた物
    ///   （ParameterLoader.CreateBoxCollider：mf.sharedMesh.bounds の BoxCollider。親に箱がある物には付けない）
    /// - 光線は 100 まで。当たった物を全部取り、近い順に並べる（MainProcess.MouseDownEvent の Physics.RaycastAll）
    /// - 光線の始まりが箱の中にある物には当たらない（Unity の Raycast と同じ）
    /// 隠した部品（場面から外した物）は箱を持たない（KMX も非表示の物には箱を付けない）。
    /// </summary>
    public sealed class PartPicker
    {
        public const float MaxDistance = 100f;
        readonly List<MeshInstance3D> _parts;

        public PartPicker(IEnumerable<MeshInstance3D> parts) => _parts = parts.ToList();
        public int Count => _parts.Count;

        /// <summary>当たった部品を近い順に</summary>
        public List<(MeshInstance3D part, float distance)> RaycastAll(Vector3 origin, Vector3 dir)
        {
            dir = dir.Normalized();
            var hits = new List<(MeshInstance3D, float)>();
            foreach (var mi in _parts)
            {
                if (!GodotObject.IsInstanceValid(mi) || !mi.IsVisibleInTree()) continue;
                if (!RayBox(mi, mi.GetAabb(), origin, dir, out float t)) continue;
                if (t <= MaxDistance) hits.Add((mi, t));
            }
            hits.Sort((a, b) => a.Item2.CompareTo(b.Item2));
            return hits;
        }

        /// <summary>光線（dir は正規化した物）と、ノードのローカルの箱。距離は世界の長さ。始まりが箱の中なら当たらない</summary>
        public static bool RayBox(Node3D node, Aabb localBox, Vector3 origin, Vector3 dir, out float distance)
        {
            // ローカルに直して箱と比べる。t は世界の光線の長さのまま（方向を正規化しないで直すため）
            var inv = node.GlobalTransform.AffineInverse();
            return Slab(localBox, inv * origin, inv.Basis * dir, out distance);
        }

        // 光線と箱。始まりが箱の中なら当たらない
        static bool Slab(Aabb box, Vector3 o, Vector3 d, out float tEnter)
        {
            tEnter = 0;
            float tmin = float.NegativeInfinity, tmax = float.PositiveInfinity;
            var min = box.Position;
            var max = box.End;
            for (int i = 0; i < 3; i++)
            {
                float oi = o[i], di = d[i];
                if (Mathf.Abs(di) < 1e-12f)
                {
                    if (oi < min[i] || oi > max[i]) return false;
                    continue;
                }
                float t1 = (min[i] - oi) / di, t2 = (max[i] - oi) / di;
                if (t1 > t2) (t1, t2) = (t2, t1);
                if (t1 > tmin) tmin = t1;
                if (t2 < tmax) tmax = t2;
                if (tmin > tmax) return false;
            }
            if (tmin < 0) return false;   // 後ろ、または始まりが中
            tEnter = tmin;
            return true;
        }
    }
}
