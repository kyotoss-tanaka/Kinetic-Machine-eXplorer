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
    ///   --datas=フォルダ    KMX の StreamingAssets/Datas と同じ物（KMXTool の書き出し）。中の UnitInfo.json・HiddenUnitInfo.json・
    ///                       ExMechInfo.json・ActionInfo.json・ChuckUnitInfo.json を読む（無いファイルは読まない）
    ///   --units=パス        KMXTool が書き出した UnitInfo.json（可動部＝ユニットの動作モデルを、KMX と同じに path で引く。--datas より先に効く）
    ///   --glb-dir=フォルダ  読む GLB のフォルダ（下のフォルダも含めて、名前の順に読む）
    ///   --hidden=パス       KMXTool が書き出した HiddenUnitInfo.json（KMX の非表示モデル。--datas より先に効く）
    ///   --check-hidden=パス Unity 版で非表示だった部品の経路の一覧（hidden_paths.txt）。外した物と比べて、違いを書き出す（確かめ用）
    ///   --check-loose=フォルダ  Unity の ExMechLooseParts の答え（loose_ユニット名.json）のフォルダ。写しの付け替えと比べ、違いを書き出す（確かめ用）
    ///   --check-timeline=パス  Unity の時刻ごとの動きの答え（timeline_機番.json）。書いてある物（動作部・機構の r/p/m・チャックの子）を全部引けるか、path が合うかを書き出す（確かめ用）
    ///   --out=フォルダ      確かめの結果・画面を書くフォルダ（既定 user://app_out）
    ///   --shot=1            読み終えて少し待ち、画面を撮って閉じる（確かめ用）
    ///   --small-cull-pct=N  画面の高さの何 % より小さく映ったら描かないか（KMX と同じ 1）
    ///   --test-select=経路の終わり  その部品を選んだ形で始める（確かめ用）
    ///   --test-hide=経路の終わり;…  その部品（とその下）を隠した形で始める（くっつけた部品はシェーダーで。確かめ用）
    ///   --shot-splash=1     読み込み画面を、読み込みの途中（ユニットを組む段の半ば）と退場の途中で撮る（確かめ用。--shot と一緒に）
    ///   --test-manual=1     機構のあるユニットの主軸を手で動かす所で端から端（回転で 360° の幅なら半分）まで動かし、機構の部品が付いて動いたかを書き出す（確かめ用。最後の機構の部品を選んだ形で残す）
    ///   --test-time-menu=1  読み終えたら時間のメニュー（Time Controller）を開いた形で始める（確かめ用）
    ///   --timeline-base=step  内部の時計で動かす時の曲線の経過時間の数え方（既定 due＝予定の時刻から＝KMX の形 C。step＝見つけたステップの時刻から＝前の形。--check-timeline の比べにも使う）
    ///   --clock-step-ms=1  内部処理の時計の論理の刻み [ms]（既定は今の KMX と同じ約 20 ms）。1 フレームで回した刻みの数と論理の重さを 2 秒ごとに書き出す
    /// </summary>
    public sealed class AppSettings
    {
        public string Datas = "";
        public string Units = "";
        public string GlbDir = "";
        public string Hidden = "";
        /// <summary>ExMechInfo.json・ActionInfo.json（--datas のフォルダにあれば。無ければ ""）</summary>
        public string ExMech = "", Actions = "";
        /// <summary>ChuckUnitInfo.json（--datas のフォルダにあれば。無ければ ""）</summary>
        public string Chucks = "";
        /// <summary>Postgres.json・TimeChartDataList.json（時間のメニュー：内部処理があるか・機番のマスターサイクル。無ければ ""）</summary>
        public string Postgres = "", TimeChart = "";
        /// <summary>InnerProcess.json・InternalDevice.json・BacketInfo.json（内部の時計で動かす時の I/O のタイミング・内部デバイス・バケット。無ければ ""）</summary>
        public string InnerProcess = "", InternalDevice = "", Backet = "";
        /// <summary>PrefabInfo.json（機番の初めの位置・回転。無ければ ""）</summary>
        public string PrefabInfo = "";
        /// <summary>--timeline-base=due|step：曲線の経過時間をどこから数えるか（due＝予定の時刻から＝KMX の形 C・既定、step＝見つけたステップの時刻から＝前の形）。アプリと --check-timeline の両方</summary>
        public bool TimelineDue = true;
        /// <summary>--test-time-menu=1：読み終えたら時間のメニューを開いた形で始める（確かめ用）</summary>
        public bool TestTimeMenu;
        /// <summary>--clock-step-ms：内部処理の時計の論理の刻み [ms]（0 以下は既定＝今の KMX の Fixed Timestep）</summary>
        public float ClockStepMs;
        public string CheckHidden = "";
        public string CheckLoose = "";
        /// <summary>--check-timeline=パス：時刻ごとの動きの答え（timeline_機番.json）の物を全部引けるか確かめる（確かめ用）</summary>
        public string CheckTimeline = "";
        public string OutDir = DefaultOut;
        public bool Shot;
        public float SmallCullPct = 1f;
        public string TestSelect = "";
        public bool TestManual;
        public bool ShotSplash;
        public List<string> TestHide = new();
        public List<Vector2> TestClick = new();   // --test-click=x,y;x,y  その画面の位置を Ctrl＋左クリックした形で始める
        public List<Vector2> TestHideAt = new();  // --test-hide-at=x,y;…  その画面の位置で一番手前の部品を隠した形で始める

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
                    case "datas": s.Datas = val; break;
                    case "units": s.Units = val; break;
                    case "glb-dir": s.GlbDir = val; break;
                    case "hidden": s.Hidden = val; break;
                    case "check-hidden": s.CheckHidden = val; break;
                    case "check-loose": s.CheckLoose = val; break;
                    case "check-timeline": s.CheckTimeline = val; break;
                    case "timeline-base": s.TimelineDue = val != "step"; break;
                    case "out": s.OutDir = val; break;
                    case "shot": s.Shot = val == "" || val == "1"; break;
                    case "test-select": s.TestSelect = val; break;
                    case "test-manual": s.TestManual = val == "" || val == "1"; break;
                    case "shot-splash": s.ShotSplash = val == "" || val == "1"; break;
                    case "test-time-menu": s.TestTimeMenu = val == "" || val == "1"; break;
                    case "clock-step-ms": s.ClockStepMs = float.Parse(val, System.Globalization.CultureInfo.InvariantCulture); break;
                    case "test-click": s.TestClick.AddRange(Points(val)); break;
                    case "test-hide-at": s.TestHideAt.AddRange(Points(val)); break;
                    case "test-hide": s.TestHide.AddRange(val.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                    case "small-cull-pct":
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) s.SmallCullPct = f;
                        break;
                }
            }
            // --datas のフォルダの中のファイル（個別に指した物はそのまま）
            if (s.Datas != "")
            {
                if (s.Units == "") s.Units = DataFile(s.Datas, "UnitInfo.json");
                if (s.Hidden == "") s.Hidden = DataFile(s.Datas, "HiddenUnitInfo.json");
                s.ExMech = DataFile(s.Datas, "ExMechInfo.json");
                s.Actions = DataFile(s.Datas, "ActionInfo.json");
                s.Chucks = DataFile(s.Datas, "ChuckUnitInfo.json");
                s.Postgres = DataFile(s.Datas, "Postgres.json");
                s.TimeChart = DataFile(s.Datas, "TimeChartDataList.json");
                s.InnerProcess = DataFile(s.Datas, "InnerProcess.json");
                s.InternalDevice = DataFile(s.Datas, "InternalDevice.json");
                s.Backet = DataFile(s.Datas, "BacketInfo.json");
                s.PrefabInfo = DataFile(s.Datas, "PrefabInfo.json");
            }
            return s;
        }

        /// <summary>フォルダの中のファイル（無ければ ""。その設定は読まない）</summary>
        static string DataFile(string dir, string name)
        {
            var p = Path.Combine(dir, name);
            return File.Exists(p) ? p : "";
        }

        static IEnumerable<Vector2> Points(string v) =>
            v.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(','))
             .Where(a => a.Length == 2)
             .Select(a => new Vector2(float.Parse(a[0], CultureInfo.InvariantCulture), float.Parse(a[1], CultureInfo.InvariantCulture)));

        public List<string> GlbFiles()
        {
            if (string.IsNullOrEmpty(GlbDir) || !Directory.Exists(GlbDir)) return new List<string>();
            return Directory.EnumerateFiles(GlbDir, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFullPath)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        const string DefaultOut = "user://app_out";

        /// <summary>
        /// 書き出し先。--out で渡したフォルダが無い時は作らず、user://app_out に書く（引数の間違いで知らない所にフォルダを作らないように）
        /// </summary>
        public string OutDirAbsolute
        {
            get
            {
                var dir = Path.GetFullPath(ProjectSettings.GlobalizePath(OutDir));
                if (OutDir == DefaultOut || Directory.Exists(dir)) return dir;
                GD.PushError("--out のフォルダがありません（user://app_out に書きます）: " + dir);
                return Path.GetFullPath(ProjectSettings.GlobalizePath(DefaultOut));
            }
        }
    }
}
