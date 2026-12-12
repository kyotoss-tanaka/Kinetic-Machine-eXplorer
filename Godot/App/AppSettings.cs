using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;

namespace Kmx.App
{
    /// <summary>
    /// アプリの起動の引数（Godot の引数の "--" の後ろに書く）。
    ///   --project=パス      KMX のプロジェクトの JSON（可動部＝ユニットの動作モデルを決める）
    ///   --glb-dir=フォルダ  読む GLB のフォルダ（下のフォルダも含めて、名前の順に読む）
    ///   --hidden=パス       KMXTool が書き出した HiddenUnitInfo.json（KMX の非表示モデル）
    ///   --check-hidden=パス Unity 版で非表示だった部品の経路の一覧（hidden_paths.txt）。外した物と比べて、違いを書き出す（確かめ用）
    ///   --out=フォルダ      確かめの結果・画面を書くフォルダ（既定 user://app_out）
    ///   --shot=1            読み終えて少し待ち、画面を撮って閉じる（確かめ用）
    ///   --small-cull-pct=N  画面の高さの何 % より小さく映ったら描かないか（KMX と同じ 1）
    /// </summary>
    public sealed class AppSettings
    {
        public string Project = "";
        public string GlbDir = "";
        public string Hidden = "";
        public string CheckHidden = "";
        public string OutDir = "user://app_out";
        public bool Shot;
        public float SmallCullPct = 1f;

        // 見え方は評価の M3 の組で決め打ち（Mobile・固定部をくっつける・小さい部品を描かない・線は不透明の灰 0.15・
        // ヘッドライトを空に入れない・索引の並べ替え）
        public const float LineGray = 0.15f;
        public const float MergeCell = 1f;

        public static AppSettings Load()
        {
            var s = new AppSettings();
            foreach (var raw in OS.GetCmdlineUserArgs())
            {
                if (!raw.StartsWith("--")) continue;
                var body = raw.Substring(2);
                var eq = body.IndexOf('=');
                var key = eq < 0 ? body : body.Substring(0, eq);
                var val = eq < 0 ? "" : body.Substring(eq + 1).Trim('"');
                switch (key)
                {
                    case "project": s.Project = val; break;
                    case "glb-dir": s.GlbDir = val; break;
                    case "hidden": s.Hidden = val; break;
                    case "check-hidden": s.CheckHidden = val; break;
                    case "out": s.OutDir = val; break;
                    case "shot": s.Shot = val == "" || val == "1"; break;
                    case "small-cull-pct":
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) s.SmallCullPct = f;
                        break;
                }
            }
            return s;
        }

        public List<string> GlbFiles()
        {
            if (string.IsNullOrEmpty(GlbDir) || !Directory.Exists(GlbDir)) return new List<string>();
            return Directory.EnumerateFiles(GlbDir, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFullPath)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public string OutDirAbsolute => Path.GetFullPath(ProjectSettings.GlobalizePath(OutDir));
    }
}
