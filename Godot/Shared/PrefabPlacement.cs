using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.Shared
{
    /// <summary>
    /// 機番ごとの初めの位置・回転（PrefabInfo.json の pos・rot。KMXTool のプレハブ初期オフセット）でプレハブを置く。
    /// KMX の ParameterLoader.BuildMechPoses（機番ごとに最初の行の値。0 なら置かない）と PlacePrefab
    /// （名前で行を引き、無ければ名前を含む行。プレハブを pose.position・pose.rotation × 元の向きに置く）の写し。
    /// 回転のある機番の座標系（mechFrames。バケットの経路などが使う）は、まだ作らない
    /// </summary>
    public sealed class PrefabPlacement
    {
        /// <summary>PrefabInfo.json の 1 行（KMX の AppParameter.PrefabSetting）</summary>
        public sealed class Setting
        {
            public string mechId { get; set; }
            public string name { get; set; }
            public List<float> pos { get; set; }
            public List<float> rot { get; set; }
        }

        public readonly List<Setting> Settings;
        /// <summary>機番 → 初めの位置・回転（GlobalScript.mechPoses。値の無い機番は入れない＝原点・回転なし）</summary>
        public readonly Dictionary<string, (Vec3 position, Quat rotation)> MechPoses = new();
        /// <summary>置いた時のログ（KMX の「[プレハブ] 機番 …: 初期オフセット」と同じ文）</summary>
        public readonly List<string> Notes = new();

        public PrefabPlacement(List<Setting> settings)
        {
            Settings = settings ?? new List<Setting>();
            BuildMechPoses();
        }

        public static PrefabPlacement Load(string path) => Parse(File.ReadAllBytes(path));

        public static PrefabPlacement Parse(byte[] json) => new PrefabPlacement(
            JsonSerializer.Deserialize<List<Setting>>(json, new JsonSerializerOptions { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip }));

        /// <summary>ParameterLoader.BuildMechPoses</summary>
        void BuildMechPoses()
        {
            foreach (var ps in Settings)
            {
                if (ps.mechId == null || MechPoses.ContainsKey(ps.mechId)) continue;
                var pos = ps.pos != null && ps.pos.Count >= 3 ? new Vec3(ps.pos[0], ps.pos[1], ps.pos[2]) : Vec3.zero;
                var rotEuler = ps.rot != null && ps.rot.Count >= 3 ? new Vec3(ps.rot[0], ps.rot[1], ps.rot[2]) : Vec3.zero;
                // オフセットなし（従来どおり原点）。Unity の == と同じ判定
                if (pos == Vec3.zero && rotEuler == Vec3.zero) continue;
                MechPoses[ps.mechId] = (pos, Quat.Euler(rotEuler));
                Notes.Add($"[プレハブ] 機番 {ps.mechId}: 初期オフセット 位置 ({pos.x * 1000f:0.#}, {pos.y * 1000f:0.#}, {pos.z * 1000f:0.#})mm 回転 ({rotEuler.x:0.#}, {rotEuler.y:0.#}, {rotEuler.z:0.#})°");
            }
        }

        /// <summary>GlobalScript.GetMechPose（無ければ原点・回転なし）</summary>
        public (Vec3 position, Quat rotation) PoseOf(string mechId) =>
            mechId != null && MechPoses.TryGetValue(mechId, out var p) ? p : (Vec3.zero, Quat.identity);

        /// <summary>プレハブの名前で行を引く（拡張子を除いた名前が同じ物、無ければ名前を含む物）</summary>
        public Setting Find(string prefabName) =>
            Settings.FirstOrDefault(d => Path.GetFileNameWithoutExtension(d.name ?? "") == prefabName)
            ?? Settings.FirstOrDefault(d => (d.name ?? "").Contains(prefabName));

        /// <summary>ParameterLoader.PlacePrefab：プレハブを機番の初めの位置・回転に置く（プレハブ自身の回転は残す）。使った機番を返す（無ければ null）</summary>
        public string Place(IFrame prefab, string prefabName)
        {
            var ps = Find(prefabName);
            var pose = PoseOf(ps?.mechId);
            prefab.position = pose.position;
            prefab.rotation = pose.rotation * prefab.rotation;
            return ps?.mechId;
        }
    }
}
