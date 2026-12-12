using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// KHR_mesh_quantization を「扱える」と Godot に伝えるだけの拡張。
    /// KMXTool の GLB（meshoptimizer で詰めた物）はこの拡張を必須にしているが、Godot 4.8 は名前を知らないので読まない。
    /// 中身は「頂点の位置・法線・UV を整数（正規化あり・なし）で持ってよい」という決まりだけで、
    /// Godot のアクセサの読み取りは整数の型と normalized をそのまま float に直すため、名乗るだけで読める。
    /// </summary>
    [GlobalClass]
    public partial class MeshQuantizationExtension : GltfDocumentExtension
    {
        public override string[] _GetSupportedExtensions() => new[] { "KHR_mesh_quantization" };

        static bool _registered;

        public static void Register()
        {
            if (_registered) return;
            GltfDocument.RegisterGltfDocumentExtension(new MeshQuantizationExtension());
            _registered = true;
        }
    }
}
