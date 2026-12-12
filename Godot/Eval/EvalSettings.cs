using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// 評価の設定。user://eval.cfg（リポジトリの外）を読み、コマンドラインの引数で上書きする。
    ///
    /// 引数（Godot の引数の後に "--" を置いてから並べる。"--" なしでも読む）:
    ///   --glb=PATH        読む GLB / glTF（何個でも。";" で区切ってもよい）
    ///   --glb-dir=DIR     このフォルダの下の *.glb をすべて読む（下のフォルダも含む）
    ///   --skip=TEXT       パスにこの文字を含む GLB は読まない（例: --skip=@small。";" で区切って複数）
    ///   --out=DIR         測った数字を書くフォルダ（既定: user://eval_results）
    ///   --orbit-deg=N     自動で回す速さ（度/秒。既定 18 = 20 秒で 1 周）
    ///   --pitch-deg=N     見下ろす角度（既定 25）
    ///   --zoom=N          全体が入る距離に掛ける倍率（既定 1。0.5 で倍に寄る。画面の写し用。比べる時は 1）
    ///   --warmup=N        測り始めるまでの秒（既定 3）
    ///   --measure=N       測る秒（既定 20）
    ///   --vsync           垂直同期を入れる（既定は切る。fps の上限を外すため）
    ///   --quit-when-done  測り終えたら閉じる（続けて何度も測る時に。Godot の --quit とは別）
    ///   --probe=NAME      この名前（または "親/子" の経路の終わり）の部品のワールドの位置・向きを出す（";" で区切って複数。同じ物が複数なら最初の 1 つ）
    ///   --lines=0|1       線（輪郭線）を描く／描かない（既定 1。--no-lines でも描かない）
    ///   --shadow          影を入れる（既定は切。--no-shadow でも切る）
    /// </summary>
    public sealed class EvalSettings
    {
        public const string ConfigPath = "user://eval.cfg";
        const string Section = "eval";

        public List<string> GlbPaths = new();
        public string GlbDir = "";
        public List<string> Skip = new();
        public string OutDir = "user://eval_results";
        public float OrbitDegPerSec = 18f;
        public float PitchDeg = 25f;
        public float Zoom = 1f;
        public float WarmupSec = 3f;
        public float MeasureSec = 20f;
        public bool Vsync;
        public bool QuitWhenDone;
        public List<string> Probes = new();
        public bool Lines = true;  // 線（輪郭線）を描く。--lines=0 か --no-lines で描かない（線の面をメッシュから外す）
        public bool Shadow;  // 既定は切（KMX・KMXTool の画面に影が無いため。--shadow で入れる）

        public static EvalSettings Load()
        {
            var s = new EvalSettings();
            s.ReadConfig();
            s.ReadArgs(OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()));
            return s;
        }

        void ReadConfig()
        {
            var cfg = new ConfigFile();
            if (cfg.Load(ConfigPath) != Error.Ok) return;
            foreach (var key in cfg.GetSectionKeys(Section))
            {
                var v = cfg.GetValue(Section, key);
                var text = v.VariantType == Variant.Type.PackedStringArray
                    ? string.Join(";", v.AsStringArray())
                    : v.ToString();
                Apply(key, text, fromConfig: true);
            }
        }

        void ReadArgs(IEnumerable<string> args)
        {
            bool argGlb = false;
            foreach (var raw in args)
            {
                if (!raw.StartsWith("--")) continue;
                var body = raw.Substring(2);
                var eq = body.IndexOf('=');
                var key = eq < 0 ? body : body.Substring(0, eq);
                var val = eq < 0 ? "" : body.Substring(eq + 1).Trim('"');
                // 引数で GLB を渡したら、設定ファイルの GLB は使わない
                if ((key == "glb" || key == "glb-dir") && !argGlb)
                {
                    GlbPaths.Clear();
                    GlbDir = "";
                    argGlb = true;
                }
                Apply(key, val, fromConfig: false);
            }
        }

        void Apply(string key, string val, bool fromConfig)
        {
            switch (key.Replace('_', '-'))
            {
                case "glb":
                    GlbPaths.AddRange(SplitList(val));
                    break;
                case "glb-dir": GlbDir = val; break;
                case "skip": Skip = SplitList(val).ToList(); break;
                case "out": OutDir = val; break;
                case "orbit-deg": OrbitDegPerSec = ParseF(val, OrbitDegPerSec); break;
                case "pitch-deg": PitchDeg = ParseF(val, PitchDeg); break;
                case "zoom": Zoom = ParseF(val, Zoom); break;
                case "warmup": WarmupSec = ParseF(val, WarmupSec); break;
                case "measure": MeasureSec = ParseF(val, MeasureSec); break;
                case "vsync": Vsync = ParseB(val); break;
                case "quit-when-done": QuitWhenDone = ParseB(val); break;
                case "no-shadow": Shadow = !ParseB(val); break;
                case "shadow": Shadow = ParseB(val); break;
                case "probe": Probes.AddRange(SplitList(val)); break;
                case "lines": Lines = ParseB(val); break;
                case "no-lines": Lines = !ParseB(val); break;
            }
        }

        static IEnumerable<string> SplitList(string v) =>
            v.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        static float ParseF(string v, float def) =>
            float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : def;

        // "--vsync" のように値なしなら入れる
        static bool ParseB(string v) =>
            v == "" || v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);

        /// <summary>読む GLB の一覧（重なりを除き、決まった順に並べる）。</summary>
        public List<string> ResolveFiles()
        {
            var list = new List<string>();
            foreach (var p in GlbPaths) list.Add(Path.GetFullPath(ProjectSettings.GlobalizePath(p)));
            if (!string.IsNullOrEmpty(GlbDir) && Directory.Exists(GlbDir))
            {
                var found = Directory.EnumerateFiles(GlbDir, "*.*", SearchOption.AllDirectories)
                    .Where(f => f.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
                    .Select(Path.GetFullPath)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
                list.AddRange(found);
            }
            return list
                .Where(f => !Skip.Any(s => f.Contains(s, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>ファイルを選ぶ画面で選んだ GLB を、次から使えるように user://eval.cfg に残す。</summary>
        public static void SaveChosenFiles(string[] files)
        {
            var cfg = new ConfigFile();
            cfg.Load(ConfigPath);
            cfg.SetValue(Section, "glb", files);
            if (cfg.HasSectionKey(Section, "glb_dir")) cfg.EraseSectionKey(Section, "glb_dir");
            cfg.Save(ConfigPath);
        }

        public string OutDirAbsolute => Path.GetFullPath(ProjectSettings.GlobalizePath(OutDir));
    }
}
