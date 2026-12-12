using System.Collections.Generic;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// 小さく映る部品を描かない（--small-cull）。Unity 版 KMX の URP の Small-Mesh Screen-Percentage（GPU Resident Drawer）に合わせる。
    /// Unity（com.unity.render-pipelines.core の InstanceCuller.CalculateLODVisibility・LODRenderingUtils）の取り方：
    ///   大きさ＝ワールドの外形（AABB）の一番長い辺、距離＝カメラから外形の中心まで、
    ///   距離 × 2·tan(縦の画角/2) ÷ lodBias ＞ 大きさ ÷ (割合/100) なら描かない（＝外形が画面の高さの「割合」% より小さく映る）。
    ///   KMX.exe は品質 High（lodBias 1）、割合 1%。Unity は 1%〜1.1% の間を少しずつ消すが、ここではその境で切る。
    /// Godot では、部品ごとに visibility_range_end ＝ 大きさ × 係数 を付ける（Godot もカメラから外形の中心までの距離で比べる）。
    /// くっつけた形では、格子 × 大きさの段ごとの固まりに、その中の一番大きい部品に合わせた距離を付ける。
    /// </summary>
    public sealed class SmallCuller
    {
        public sealed record Item(GeometryInstance3D Node, float Size, Vector3 Center, int Parts, long Tris, long Lines);

        public readonly List<Item> Items = new();
        public float Factor { get; private set; }
        public bool On { get; private set; }
        public int TotalParts { get; private set; }
        public long TotalTris { get; private set; }
        public long TotalLines { get; private set; }

        public SmallCuller(float fovDeg, float percent, float lodBias = 1f)
        {
            Factor = lodBias / (percent * 0.01f * 2f * Mathf.Tan(Mathf.DegToRad(fovDeg) * 0.5f));
        }

        public void Add(GeometryInstance3D node, float size, int parts, long tris, long lines)
        {
            var center = (node.GlobalTransform * node.GetAabb()).GetCenter();
            Items.Add(new Item(node, size, center, parts, tris, lines));
            TotalParts += parts;
            TotalTris += tris;
            TotalLines += lines;
        }

        public void Apply(bool on)
        {
            On = on;
            foreach (var it in Items) it.Node.VisibilityRangeEnd = on ? it.Size * Factor : 0f;
        }

        /// <summary>今のカメラの位置で、描かない部品の数と、描く三角形・線分（画面の外で省く分は数えない）</summary>
        public (int hiddenParts, long tris, long lines) Count(Vector3 camera)
        {
            if (!On) return (0, TotalTris, TotalLines);
            int hidden = 0;
            long tris = 0, lines = 0;
            foreach (var it in Items)
            {
                if (camera.DistanceTo(it.Center) > it.Size * Factor) hidden += it.Parts;
                else { tris += it.Tris; lines += it.Lines; }
            }
            return (hidden, tris, lines);
        }
    }
}
