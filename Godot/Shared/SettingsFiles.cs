using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ChuckUnitSetting = Kmx.Core.Settings.ChuckUnitSetting<Kmx.Shared.KmxUnitBuild.UnitDef>;
using ChuckUnit = Kmx.Core.Settings.ChuckUnit<Kmx.Shared.KmxUnitBuild.UnitDef>;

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
}
