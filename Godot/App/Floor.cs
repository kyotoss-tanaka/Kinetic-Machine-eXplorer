using Godot;
using Kmx.Shared;

namespace Kmx.App
{
    /// <summary>
    /// 床。KMX の写し（refine-URP）：
    /// - Scenes/Simuration.unity の Floor：Cube のメッシュ（1×1×1）を、位置 (0, -0.5, 0)・大きさ (1000, 1, 1000) に置いた物
    ///   （上の面が y = 0、1 km 四方）。親（CommonDatas／NormalSetting）は動かしていない
    /// - 材質 Resources/Materials/FloorMaterial.mat：URP の Lit、白、金属 0、なめらかさ 0.5、不透明、裏は描かない
    /// - 当たりは BoxCollider（大きさ 1）。描くのを止めても当たりは残る（FloorAutoHide はレンダラだけ止める）
    /// - Common/FloorAutoHide.cs：カメラが床の上の面より下にいる間は描かない（見上げた時に機械の裏が見えるように）。
    ///   境でちらつかないように 0.02 の幅を持たせる
    /// 床の当たりに付く ObjectDeleteScript・FieldScript（ワークを消す・ワークが当たる）は、ワークを動かす所と一緒に足す。
    /// 座標は Unity と Godot で y が同じで、床は z について対称なので、Unity の値のまま置ける。
    /// </summary>
    public sealed class Floor
    {
        const float Hysteresis = 0.02f;

        // Unity のなめらかさ 0.5 → Godot の粗さ 1 - 0.5
        const float Smoothness = 0.5f;

        public readonly MeshInstance3D Node;
        readonly float _topY;
        bool _hidden;

        public bool Hidden => _hidden;

        public Floor(Node parent)
        {
            var mat = new StandardMaterial3D
            {
                AlbedoColor = Colors.White,
                Metallic = 0f,
                Roughness = 1f - Smoothness,
                CullMode = BaseMaterial3D.CullModeEnum.Back,
            };
            Node = new MeshInstance3D
            {
                Name = "Floor",
                Mesh = new BoxMesh { Size = Vector3.One, Material = mat },
                Position = new Vector3(0, -0.5f, 0),
                Scale = new Vector3(1000, 1, 1000),
            };
            parent.AddChild(Node);
            // KMX は描く物の外形の上の面（bounds.max.y）
            _topY = (Node.GlobalTransform * Node.GetAabb()).End.Y;
        }

        /// <summary>毎フレーム（KMX の FloorAutoHide.LateUpdate）</summary>
        public void Update(Camera3D cam)
        {
            float y = cam.GlobalPosition.Y;
            bool shouldHide = _hidden ? y < _topY + Hysteresis : y < _topY - Hysteresis;
            if (shouldHide == _hidden) return;
            _hidden = shouldHide;
            Node.Visible = !_hidden;
        }

        /// <summary>光線と床の当たりの箱（描いていない時も当たる）。始まりが箱の中なら当たらない</summary>
        public bool Raycast(Vector3 origin, Vector3 dir, out float distance)
            => PartPicker.RayBox(Node, new Aabb(-Vector3.One * 0.5f, Vector3.One), origin, dir, out distance)
               && distance <= PartPicker.MaxDistance;
    }
}
