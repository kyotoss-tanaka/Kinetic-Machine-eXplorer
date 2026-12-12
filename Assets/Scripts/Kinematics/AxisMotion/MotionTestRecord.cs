using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

/// <summary>
/// 動作（MotionActionTable・MotionInternal）の試験の数字を書き出す（2026-12-12。計算を Core に移す前の答えを取っておくため）。
/// 機構と同じく「Kyotoss/機構の試験の数字を書き出す…」で決めた所（SwingTestRecord.Dir）へ、RenewMoveDir の後に書く（読み直すと上書き）。
/// motion_table_*.json：動作表（ActionTableInfo）の点と、サイクルの中の時刻ごとの LocalAt。
/// motion_internal_*.json：動作設定（KMXTool の値と、RenewMoveDir が決めた値）、動作ごとの曲線、1 サイクルの位置と区間（TryBuildCycle）、可動範囲（TryStrokeRange）
/// </summary>
public static class MotionTestRecord
{
    /// <summary>書き出すか（書き出す所が決まっている時）</summary>
    public static bool Enabled => !string.IsNullOrEmpty(SwingTestRecord.Dir);

    public static string F(float f) => SwingTestRecord.F(f);
    public static string S(string s) => SwingTestRecord.Str(s ?? "");
    public static string V3(Vector3 v) => $"[{F(v.x)}, {F(v.y)}, {F(v.z)}]";
    public static string D(decimal d) => d.ToString(CultureInfo.InvariantCulture);
    public static string Floats(IEnumerable<float> xs) => "[" + string.Join(", ", xs.Select(F)) + "]";

    /// <summary>
    /// 物の公開のプロパティ（数・文字・真偽・Vector3）を全部書く（JsonIgnore の物も。リストなどは書かない）
    /// </summary>
    public static string Props(object o)
    {
        if (o == null)
        {
            return "null";
        }
        var parts = new List<string>();
        foreach (var p in o.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public).OrderBy(p => p.MetadataToken))
        {
            if (!p.CanRead || (p.GetIndexParameters().Length > 0))
            {
                continue;
            }
            object v;
            try
            {
                v = p.GetValue(o);
            }
            catch (Exception)
            {
                continue;
            }
            string s = v switch
            {
                null => "null",
                float f => F(f),
                double d => d.ToString("R", CultureInfo.InvariantCulture),
                int i => i.ToString(CultureInfo.InvariantCulture),
                long l => l.ToString(CultureInfo.InvariantCulture),
                decimal m => D(m),
                bool b => b ? "true" : "false",
                string str => S(str),
                Vector3 v3 => V3(v3),
                _ => null,
            };
            if (s != null)
            {
                parts.Add($"{S(p.Name)}: {s}");
            }
        }
        return "{ " + string.Join(", ", parts) + " }";
    }

    /// <summary>
    /// 1 ユニット分を書く。body＝"input" と "answer" の 2 つの項目（前後の { } と unit・kind は付ける）
    /// </summary>
    public static void Write(string prefix, string kind, string unit, string body)
    {
        var dir = SwingTestRecord.Dir;
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }
        try
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"unit\": {S(unit)},\n");
            sb.Append($"  \"kind\": {S(kind)},\n");
            sb.Append(body);
            sb.Append("}\n");
            Directory.CreateDirectory(dir);
            var safe = string.Concat((unit ?? "").Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(dir, $"{prefix}_{safe}.json");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[{kind}] 試験の数字を書き出しました：{path}");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[{kind}] 試験の数字を書き出せません（{unit}）：{ex.Message}");
        }
    }
}
