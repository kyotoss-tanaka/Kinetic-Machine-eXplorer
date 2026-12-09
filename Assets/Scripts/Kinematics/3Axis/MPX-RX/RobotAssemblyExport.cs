using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using UnityEngine;

/// <summary>
/// ロボットの組み立てで決まった値を Datas/RobotAssembly.json に書き出す（HMX の 3D 用）。
/// HMX は逆運動の式（MPX-RX.kinematics_R）と部品の回し方（MPX-R6.ApplyAngles）だけを持ち、
/// モデルから決める値（肘の向き・X の反転・θ の向き・部品の回る軸と初めの回転・向き）はここで受け取る。
/// 実行中に Ctrl+Shift+E で書き出す（ParameterLoader.HandleKey）。今は MPX-R6 だけ
/// </summary>
public static class RobotAssemblyExport
{
    public const string FileName = "RobotAssembly.json";

    public class Vec3
    {
        public float x { get; set; }
        public float y { get; set; }
        public float z { get; set; }
        public static Vec3 Of(Vector3 v) => new Vec3 { x = v.x, y = v.y, z = v.z };
    }

    public class Quat
    {
        public float x { get; set; }
        public float y { get; set; }
        public float z { get; set; }
        public float w { get; set; }
        public static Quat Of(Quaternion q) => new Quat { x = q.x, y = q.y, z = q.z, w = q.w };
    }

    /// <summary>入力（タグ → 目標）の読み方</summary>
    public class InputInfo
    {
        public List<string> tags { get; set; } = new();
        public List<int> rates { get; set; } = new();
        /// <summary>ツールオフセット（mm・mm・度）。目標から引いてから逆解へ渡す</summary>
        public Vec3 offset { get; set; }
        public bool isTm { get; set; }
        public List<string> tmUnitNames { get; set; } = new();
        /// <summary>目標を丸める範囲（min&lt;max の軸だけ効く）</summary>
        public Vec3 rangeMin { get; set; }
        public Vec3 rangeMax { get; set; }
        public string formula { get; set; }
    }

    /// <summary>逆解の値（MPX-RX.kinematics_R と MPX-R6.SetTarget/ToIkZ）</summary>
    public class IkInfo
    {
        public float r1 { get; set; }
        public float r2 { get; set; }
        public float tx { get; set; }
        public float tz { get; set; }
        public float elbowSign { get; set; }
        public bool isRvs { get; set; }
        public int axisType { get; set; }
        public float xSign { get; set; }
        public float ySign { get; set; }
        public float zSign { get; set; }
        public float zScale { get; set; }
        public float head_offset { get; set; }
        public float a0Init { get; set; }
        public float a1Init { get; set; }
        public float a2Init { get; set; }
        /// <summary>モデルの初期姿勢の目標（入力と同じ形＝オフセット込み）</summary>
        public Vec3 initialTarget { get; set; }
        public string formula { get; set; }
    }

    /// <summary>部品 1 つ（組み立て後の親子で）</summary>
    public class PartInfo
    {
        public string name { get; set; }
        public string objectName { get; set; }
        /// <summary>prefab の中の元の道筋（UnitInfo の path と同じ書き方）。組み立てで作った入れ物は空</summary>
        public string path { get; set; }
        /// <summary>組み立て後の親（"mpx" ＝ロボットの基準。それ以外は部品名か物の名前）</summary>
        public string parent { get; set; }
        /// <summary>組み立て後の親から見た初めの位置（Unity の local の単位）</summary>
        public Vec3 localPosition { get; set; }
        /// <summary>組み立て後の親から見た初めの回転（partInitRot）</summary>
        public Quat localRotation { get; set; }
        public Vec3 localEulerAngles { get; set; }
        /// <summary>回る軸（組み立て後の親の座標）</summary>
        public Vec3 axis { get; set; }
        public float sign { get; set; }
        /// <summary>逆解の角度の変化分 d0・d1・d2 から、この部品の回転の変化分を出す式</summary>
        public string delta { get; set; }
    }

    /// <summary>確かめ用：入力と、KMX が実際に入れた値</summary>
    public class CheckInfo
    {
        public string label { get; set; }
        /// <summary>入力（タグを mm・度にした値。オフセットを引く前）</summary>
        public Vec3 input { get; set; }
        public List<float> angle { get; set; } = new();
        public List<Quat> localRotations { get; set; } = new();
        /// <summary>ヘッド（無ければプレート）の位置。ロボットの基準(mpx)から見た mm</summary>
        public Vec3 headInMpxMm { get; set; }
    }

    public class RobotRecord
    {
        public string mechId { get; set; }
        public string name { get; set; }
        public string type { get; set; }
        /// <summary>ユニットの動作モデルの道筋（UnitInfo の path）。mpx はこの物の下に原点・回転 0 で置く</summary>
        public string unitPath { get; set; }
        public string head { get; set; }
        public InputInfo input { get; set; }
        public IkInfo ik { get; set; }
        public List<PartInfo> parts { get; set; } = new();
        public List<CheckInfo> checks { get; set; } = new();
    }

    public class FileData
    {
        public string format { get; set; } = "kmx-robot-assembly 0.1";
        public string createdAt { get; set; }
        public string note { get; set; } = "座標は Unity（左手系）の local のまま。角度は度。部品の localRotation = AngleAxis(sign * delta, axis) * 初めの localRotation";
        public List<RobotRecord> robots { get; set; } = new();
    }

    /// <summary>
    /// 動いているロボットの値を集めて書き出す。書いた先を返す（書けなければ null）
    /// </summary>
    public static string Export()
    {
        var data = new FileData { createdAt = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
        foreach (var r6 in Object.FindObjectsByType<MPX_R6>(FindObjectsSortMode.None))
        {
            var rec = r6.BuildAssemblyRecord();
            if (rec != null)
            {
                data.robots.Add(rec);
            }
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        Debug.LogWarning("[RobotAssembly] WebGL では書き出せません");
        return null;
#else
        var path = Path.Combine(Application.streamingAssetsPath, "Datas", FileName);
        var opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 日本語をそのまま出力
        };
        File.WriteAllText(path, JsonSerializer.Serialize(data, opts));
        Debug.Log($"[RobotAssembly] {data.robots.Count} 台のロボットの組み立ての値を書き出しました：{path}");
        return path;
#endif
    }

    /// <summary>prefab の中の元の道筋（ParameterLoader.RecordDesignPaths の記録。\ → /）</summary>
    public static string DesignPath(GameObject obj)
    {
        return ((obj != null) && GlobalScript.designPaths.TryGetValue(obj, out var p)) ? p.Replace("\\", "/") : "";
    }
}
