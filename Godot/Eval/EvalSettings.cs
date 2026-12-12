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
    ///   --batch=MODE      同じメッシュを MultiMesh にまとめて描く：none（既定。まとめない）・static（固定部だけ）・all（全部。可動部は毎フレーム書き直す）
    ///   --move=0|1        可動部を小さく回す（既定 0。--batch=all の時はいつも回す）
    ///   --kmx-json=PATH   KMX のプロジェクトの JSON。ユニットの動作モデルを可動部にする（無い・引けない時は仮に約 2 割を可動部にする）
    ///   --kmx-hidden=PATH KMX の HiddenUnitInfo.json。KMX と同じ決め方で非表示のモデルを見えなくする（ユニットの動作モデルは隠さない）
    ///   --hidden-list=PATH 隠す部品の経路の一覧（1 行 1 経路。Unity 版で非表示の部品）。当たった部品を場面から外す
    ///   --merge-static=a|b 固定部を材質ごとに 1 つのメッシュにくっつける（a：場面全体で 1 つ、b：--merge-cell の格子ごと）。可動部はノードのまま
    ///   --merge-cell=N    b の格子の大きさ（m。既定 1）
    ///   --free-gltf       読み込みだけに使ったデータ（GltfDocument・GltfState）を手放し、GC をかけてからメモリを測る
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
        public int MaxFps;          // --max-fps=N 測る時の fps の上限（0＝上限なし。既定 0）。触る形（--explore）は project.godot の 60 のまま
        public bool QuitWhenDone;
        public bool Hud = true;     // --hud=0 で測っている間は画面の数字を書き換えない（窓も隠す）
        public bool HudSysFont = true; // 既定で入。--hud-font=0 で元の字体に戻す。 HUD に日本語の入った Windows の字体を直に指す（字体の代わりを毎回探さないように）
        public int DepthPrepass = -1;  // --depth-prepass=0|1 深度の前処理（Forward+）。-1＝プロジェクトの設定のまま
        public string LineMode = "alpha"; // --line-mode=alpha|opaque 線を黒 α0.5 か、不透明の暗い灰で描く
        public float LineGray = 0.45f;  // --line-gray=0..1 opaque の時の灰の明るさ（sRGB）
        public bool SkyLightOnly;   // --sky-light-only=1 カメラの子のヘッドライトを空に入れない（空を毎フレーム描き直さないように）
        public bool PartIds;        // --part-ids=1 くっつけたメッシュの頂点に部品の番号を入れ、材質を部品の状態を見るシェーダーに替える（アプリと同じ。重さを比べるため）
        public bool OptimizeIndices; // --optimize-indices=1 読み込みの時に、三角の面の索引を頂点キャッシュ向けに並べ替える
        public bool SmallCull;      // --small-cull=1 小さく映る部品を描かない（Unity の Small-Mesh Screen-Percentage に合わせる）
        public float SmallCullPct = 1f; // --small-cull-pct=N 画面の高さの何 % より小さく映ったら描かないか（Unity の KMX は 1）
        public bool Explore;        // --explore=1 測らずに、手で回して見る形で起動する（自動で回さない・結果を書かない）
        public bool ExploreShot;    // --explore-shot=1 触る形を開いて少し待ち、画面を eval_explore_<時刻>.png に撮る（--quit-when-done なら閉じる。確かめ用）
        public bool FrameLog;       // --frame-log で 1 フレームごとの記録を eval_<時刻>_frames.csv に出す
        public List<string> Probes = new();
        public bool Lines = true;  // 線（輪郭線）を描く。--lines=0 か --no-lines で描かない（線の面をメッシュから外す）
        public string Batch = "none";
        public bool Move;
        public string KmxJson = "";
        public string KmxHidden = "";
        public string HiddenList = "";
        public string MergeStatic = "none";
        public float MergeCell = 1f;
        public bool FreeGltf;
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
                case "max-fps": MaxFps = (int)ParseF(val, MaxFps); break;
                case "quit-when-done": QuitWhenDone = ParseB(val); break;
                case "hud": Hud = ParseB(val); break;
                case "hud-font": HudSysFont = ParseB(val); break;
                case "depth-prepass": DepthPrepass = ParseB(val) ? 1 : 0; break;
                case "line-mode": LineMode = val == "opaque" ? "opaque" : "alpha"; break;
                case "line-gray": LineGray = ParseF(val, LineGray); break;
                case "sky-light-only": SkyLightOnly = ParseB(val); break;
                case "optimize-indices": OptimizeIndices = ParseB(val); break;
                case "part-ids": PartIds = ParseB(val); break;
                case "small-cull": SmallCull = ParseB(val); break;
                case "small-cull-pct": SmallCullPct = ParseF(val, SmallCullPct); break;
                case "explore": Explore = ParseB(val); break;
                case "explore-shot": ExploreShot = ParseB(val); break;
                case "frame-log": FrameLog = ParseB(val); break;
                case "no-shadow": Shadow = !ParseB(val); break;
                case "shadow": Shadow = ParseB(val); break;
                case "probe": Probes.AddRange(SplitList(val)); break;
                case "lines": Lines = ParseB(val); break;
                case "batch": Batch = val is "static" or "all" ? val : "none"; break;
                case "move": Move = ParseB(val); break;
                case "kmx-json": KmxJson = val; break;
                case "kmx-hidden": KmxHidden = val; break;
                case "hidden-list": HiddenList = val; break;
                case "merge-static": MergeStatic = val is "a" or "b" ? val : "none"; break;
                case "merge-cell": MergeCell = ParseF(val, MergeCell); break;
                case "free-gltf": FreeGltf = ParseB(val); break;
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
