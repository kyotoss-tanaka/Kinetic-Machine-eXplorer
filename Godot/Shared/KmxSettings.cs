using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Kmx.Shared
{
    /// <summary>
    /// KMX が StreamingAssets/Datas から読む設定のうち、機構と主軸の動かし方に要る物（KMX の AppParameter の写し。欄の名前も同じ）。
    /// - ExMechInfo.json：ExMechSetting（拡張機構。ParameterLoader が mechId＋name でユニットに結ぶ）
    /// - ActionInfo.json：UnitActionSetting（動作設定。同じく mechId＋name）
    /// Godot に頼らない（CoreTests でも試す）。読めない欄は既定の値のまま（KMX の Newtonsoft と同じく、無い欄は既定）
    /// </summary>
    public static class KmxSettings
    {
        /// <summary>KMX の ExMechChildren（モデル 1 つ。type：0＝通常、1＝回転中心（追従）、2＝回転中心（固定。中心の参照だけ）</summary>
        public class ExMechChildren
        {
            public string model = "", group = "", path = "";
            public int type;
        }

        /// <summary>KMX の ExMechModel（スロット 1 つ）</summary>
        public sealed class ExMechModel : ExMechChildren
        {
            public List<ExMechChildren> children = new();
        }

        /// <summary>KMX の ExMechSetting。type：0＝スライダークランク、1＝ゼネバ、2＝レバー、3＝並行リンク、4＝揺動、5＝ピストンクランク</summary>
        public sealed class ExMechSetting
        {
            public string mechId = "", name = "";
            public int type;
            public List<ExMechModel> datas = new();
            /// <summary>主軸の子モデル（回転中心の指定用。古いデータは null）</summary>
            public ExMechModel main;
            /// <summary>使わない（古いデータとの互換。KMX も読まない）</summary>
            public int swingAxis;
        }

        /// <summary>KMX の UnitAction（動作表の 1 行のうち、範囲に使う欄）</summary>
        public sealed class UnitAction
        {
            public float target, offset, stroke, time;
            public int dir;
            /// <summary>動作完了の名前（手動の位置の名前に出す）</summary>
            public string endName = "";
        }

        /// <summary>KMX の UnitActionSetting（主軸の動かし方に使う欄）。mode：0＝直線、1＝回転、2＝外部（直線）、3＝外部（回転）</summary>
        public sealed class UnitActionSetting
        {
            public string mechId = "", name = "";
            public int mode, axis, dir, offset;
            public bool exModeChange, useStroke, file;
            public float strokeMin, strokeMax, loopLength;
            /// <summary>外部動作の倍率（1 m・1° あたりのタグの数。0 は 1000 とみなす）</summary>
            public double rate;
            public List<UnitAction> actions = new();

            // KMX の AppParameter と同じ見分け
            public bool isInternal => (mode == 0 || mode == 1) && !file;
            public bool isExternal => (mode == 2 || mode == 3) && !file;
        }

        /// <summary>同じユニットの設定を引く（KMX の Find(d => d.mechId == ... &amp;&amp; d.name == ...)。最初に当たった物）</summary>
        public static T Find<T>(IEnumerable<T> list, string mechId, string name, Func<T, string> getMech, Func<T, string> getName) where T : class
            => list?.FirstOrDefault(d => getMech(d) == mechId && getName(d) == name);

        public static ExMechSetting FindExMech(IEnumerable<ExMechSetting> list, string mechId, string name) =>
            Find(list, mechId, name, d => d.mechId, d => d.name);

        public static UnitActionSetting FindAction(IEnumerable<UnitActionSetting> list, string mechId, string name) =>
            Find(list, mechId, name, d => d.mechId, d => d.name);

        // ───────── 読み込み ─────────

        public static List<ExMechSetting> LoadExMech(string path) => ParseExMech(File.ReadAllBytes(path));
        public static List<UnitActionSetting> LoadActions(string path) => ParseActions(File.ReadAllBytes(path));

        public static List<ExMechSetting> ParseExMech(byte[] json)
        {
            using var doc = JsonDocument.Parse(json, Options);
            return Array(doc.RootElement).Select(e => new ExMechSetting
            {
                mechId = Str(e, "mechId"),
                name = Str(e, "name"),
                type = Int(e, "type"),
                datas = Array(Get(e, "datas")).Select(Model).ToList(),
                main = Get(e, "main") is { ValueKind: JsonValueKind.Object } m ? Model(m) : null,
                swingAxis = Int(e, "swingAxis"),
            }).ToList();
        }

        public static List<UnitActionSetting> ParseActions(byte[] json)
        {
            using var doc = JsonDocument.Parse(json, Options);
            return Array(doc.RootElement).Select(e => new UnitActionSetting
            {
                mechId = Str(e, "mechId"),
                name = Str(e, "name"),
                mode = Int(e, "mode"),
                axis = Int(e, "axis"),
                dir = Int(e, "dir"),
                offset = Int(e, "offset"),
                exModeChange = Bool(e, "exModeChange"),
                useStroke = Bool(e, "useStroke"),
                file = Bool(e, "file"),
                strokeMin = Float(e, "strokeMin"),
                strokeMax = Float(e, "strokeMax"),
                loopLength = Float(e, "loopLength"),
                rate = Get(e, "rate") is { ValueKind: JsonValueKind.Number } r ? r.GetDouble() : 0,
                actions = Array(Get(e, "actions")).Select(a => new UnitAction
                {
                    target = Float(a, "target"),
                    offset = Float(a, "offset"),
                    stroke = Float(a, "stroke"),
                    time = Float(a, "time"),
                    dir = Int(a, "dir"),
                    endName = Str(a, "endName"),
                }).ToList(),
            }).ToList();
        }

        static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

        static ExMechModel Model(JsonElement e)
        {
            var m = new ExMechModel();
            Fill(m, e);
            m.children = Array(Get(e, "children")).Select(c =>
            {
                var x = new ExMechChildren();
                Fill(x, c);
                return x;
            }).ToList();
            return m;
        }

        static void Fill(ExMechChildren x, JsonElement e)
        {
            x.model = Str(e, "model");
            x.group = Str(e, "group");
            x.path = Str(e, "path");
            x.type = Int(e, "type");
        }

        static JsonElement Get(JsonElement o, string k) =>
            o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) ? v : default;

        static IEnumerable<JsonElement> Array(JsonElement a) =>
            a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToList() : Enumerable.Empty<JsonElement>();

        static string Str(JsonElement o, string k) => Get(o, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";
        static int Int(JsonElement o, string k) => Get(o, k) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var i) ? i : (int)Float(o, k);
        static float Float(JsonElement o, string k) => Get(o, k) is { ValueKind: JsonValueKind.Number } v ? (float)v.GetDouble() : 0f;
        static bool Bool(JsonElement o, string k) => Get(o, k).ValueKind == JsonValueKind.True;
    }
}
