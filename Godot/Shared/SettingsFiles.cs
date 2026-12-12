using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.Shared
{
    /// <summary>
    /// KMX が StreamingAssets/Datas から読む設定のうち、機構と主軸の動かし方に要る物を、Core の型（Kmx.Core.Settings。refine-URP 6332cdf）で読む。
    /// - ExMechInfo.json：ExMechSetting（拡張機構。ParameterLoader が mechId＋name でユニットに結ぶ）。ノードの型は IFrame（読み込みの後に gameObject に結ぶ）
    /// - ActionInfo.json：UnitActionSetting（動作設定。同じく mechId＋name）
    /// 読み方は System.Text.Json の既定（プロパティの名前どおり。無い欄は既定の値）。Godot に頼らない（CoreTests でも試す）
    /// </summary>
    public static class SettingsFiles
    {
        static readonly JsonSerializerOptions Options = new() { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip };

        /// <summary>同じユニットの設定を引く（KMX の Find(d => d.mechId == ... &amp;&amp; d.name == ...)。最初に当たった物）</summary>
        public static T Find<T>(IEnumerable<T> list, string mechId, string name, Func<T, string> getMech, Func<T, string> getName) where T : class
            => list?.FirstOrDefault(d => getMech(d) == mechId && getName(d) == name);

        public static ExMechSetting FindExMech(IEnumerable<ExMechSetting> list, string mechId, string name) =>
            Find(list, mechId, name, d => d.mechId, d => d.name);

        public static UnitActionSetting FindAction(IEnumerable<UnitActionSetting> list, string mechId, string name) =>
            Find(list, mechId, name, d => d.mechId, d => d.name);

        public static List<ExMechSetting> LoadExMech(string path) => ParseExMech(File.ReadAllBytes(path));
        public static List<UnitActionSetting> LoadActions(string path) => ParseActions(File.ReadAllBytes(path));

        public static List<ExMechSetting> ParseExMech(byte[] json) =>
            JsonSerializer.Deserialize<List<ExMechSetting>>(json, Options) ?? new List<ExMechSetting>();

        public static List<UnitActionSetting> ParseActions(byte[] json) =>
            JsonSerializer.Deserialize<List<UnitActionSetting>>(json, Options) ?? new List<UnitActionSetting>();

        public static List<ChuckUnitSetting> LoadChucks(string path) => ParseChucks(File.ReadAllBytes(path));

        public static List<ChuckUnitSetting> ParseChucks(byte[] json) =>
            JsonSerializer.Deserialize<List<ChuckUnitSetting>>(json, Options) ?? new List<ChuckUnitSetting>();
    }

    /// <summary>
    /// チャックの設定（ChuckUnitInfo.json の 1 件。KMX の AppParameter.ChuckUnitSetting の写し。Core にまだ無いので、Core に来たらそちらを使う）
    /// </summary>
    public class ChuckUnitSetting
    {
        public string mechId { get; set; }
        public string name { get; set; }
        /// <summary>チャックユニット（この軸に合わせて動く子のユニット）</summary>
        public List<ChuckUnit> children { get; set; }
    }

    /// <summary>チャックユニット 1 つ（KMX の ChuckUnit。setting は読み込みの時に名前で結ぶ）</summary>
    public class ChuckUnit
    {
        public string name { get; set; }
        public int offset { get; set; }
        public float rate { get; set; }
        public int dir { get; set; }
    }
}
