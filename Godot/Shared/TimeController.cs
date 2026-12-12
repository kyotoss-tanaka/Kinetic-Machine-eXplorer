using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Settings;

namespace Kmx.Shared
{
    /// <summary>
    /// 時間のメニュー（KMX の Time Controller：CanvasMenuTimeScript）の値の扱い。画面の部品からは切り離し、Godot に頼らない（CoreTests で試す）。
    /// 時計は TimelineClock（ComInner の時計の写し）。KMX の履歴（HistoryRecorder）と干渉チェックの 1 周の表示はまだ無いので、
    /// Prev / Next は「履歴を使わない時」の動き（ComInner.step に入れる）を写す
    /// </summary>
    public sealed class TimeController
    {
        public TimelineClock Clock { get; }

        /// <summary>入力欄が 0 以下になった時に戻すサイクル（ComInner の acts[0].cycle。無ければ 1000）</summary>
        public int DefaultCycle { get; }

        /// <summary>表示のサイクル [ms]（ComInner.viewCycle）</summary>
        public int ViewCycle { get; private set; }

        public TimeController(TimelineClock clock, int defaultCycle)
        {
            Clock = clock;
            DefaultCycle = defaultCycle;
            // SetEvents の初期値：Stop は外す（ComInner.isStop の既定 false）、倍率 1、viewCycle は acts[0].cycle か 1000
            Clock.Play();
            Clock.Speed = 1;
            ViewCycle = defaultCycle;
        }

        /// <summary>Stop のチェック（toggle_onValueChanged）</summary>
        public void SetStop(bool on)
        {
            if (on) Clock.Stop(); else Clock.Play();
        }

        /// <summary>スライダー（slider_onValueChanged）。横の文字を返す</summary>
        public string SetRate(float value)
        {
            Clock.Speed = value;
            return value.ToString("0.00");
        }

        /// <summary>
        /// サイクルの入力欄が変わった時（input_onValueChanged）。0 以下なら入れ直す文字を返す（Unity は入れ直しでもう一度この処理が走るので、その分も済ませる）。
        /// 数でない時は何もしない
        /// </summary>
        public string OnCycleText(string text)
        {
            if (!int.TryParse(text, out var value)) return null;
            if (value <= 0)
            {
                ViewCycle = DefaultCycle;
                return DefaultCycle.ToString();
            }
            ViewCycle = value;
            return null;
        }

        /// <summary>コマ送りの幅の入力欄（inputStep_onValueChanged）。0 以下なら "1" を返す</summary>
        public static string OnStepText(string text)
        {
            if (int.TryParse(text, out var value) && value <= 0) return "1";
            return null;
        }

        /// <summary>Prev（buttonPrev_onClick）。Stop のチェックは呼ぶ側で入れる（入れると SetStop(true) が走る）</summary>
        public void Prev(string stepText)
        {
            if (int.TryParse(stepText, out var value)) Clock.PendingStep = -value;
        }

        /// <summary>Next（buttonNext_onClick）</summary>
        public void Next(string stepText)
        {
            if (int.TryParse(stepText, out var value)) Clock.PendingStep = value;
        }

        /// <summary>表示（Update の cycle.text）</summary>
        public string CycleText => $"Cycle Time : {Clock.TimeInt % ViewCycle} msec";

        /// <summary>
        /// 初めの表示のサイクル（SetEvents の comInner.acts.Count > 0 ? acts[0].cycle : 1000）。
        /// acts は ComInner.SetParameter が作る：動作設定の並び順に、動作の行があり、サイクル（ユニットのサイクル、0 以下なら機番のマスターサイクル）が 0 より大きい物
        /// </summary>
        public static int DefaultCycleOf(IEnumerable<UnitActionSetting> actions, IReadOnlyDictionary<string, int> masterCycles)
        {
            foreach (var a in actions ?? Enumerable.Empty<UnitActionSetting>())
            {
                var cycle = UnitCycle(a.mechId, a.cycle, masterCycles);
                if ((a.actions?.Count ?? 0) > 0 && cycle > 0) return cycle;
            }
            return 1000;
        }

        /// <summary>GlobalScript.UnitCycle：ユニットのサイクルが 0 以下なら機番のマスターサイクル（無ければ 0）</summary>
        public static int UnitCycle(string mechId, int unitCycle, IReadOnlyDictionary<string, int> masterCycles)
        {
            if (unitCycle > 0) return unitCycle;
            return (mechId != null && masterCycles != null && masterCycles.TryGetValue(mechId, out var c)) ? c : 0;
        }

        // ───────── 読む物 ─────────

        static readonly JsonSerializerOptions Options = new() { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip };

        class TimeChartData { public string mechId { get; set; } = ""; public int cycle { get; set; } }
        class PostgresSetting { public int Type { get; set; } }

        /// <summary>
        /// 機番のマスターサイクル（TimeChartDataList.json。GlobalScript.MasterCycle は最初に当たった物）
        /// </summary>
        public static Dictionary<string, int> ParseMasterCycles(byte[] json)
        {
            var list = JsonSerializer.Deserialize<List<TimeChartData>>(json, Options) ?? new();
            var d = new Dictionary<string, int>();
            foreach (var t in list.Where(t => t != null))
            {
                if (!d.ContainsKey(t.mechId ?? "")) d[t.mechId ?? ""] = t.cycle;
            }
            return d;
        }

        public static Dictionary<string, int> LoadMasterCycles(string path) =>
            File.Exists(path) ? ParseMasterCycles(File.ReadAllBytes(path)) : new Dictionary<string, int>();

        /// <summary>
        /// 内部処理（ComInner）を作るか：Postgres.json に内部通信（Type 10：PostgresSetting.isInner）の行があるか。
        /// KMX の Windows 版は HmxLink.json の enabled を無視する（いつも無効）ので、それは見ない
        /// </summary>
        public static bool HasInner(byte[] postgresJson)
        {
            var list = JsonSerializer.Deserialize<List<PostgresSetting>>(postgresJson, Options);
            return list != null && list.Any(p => p != null && p.Type == 10);
        }
    }
}
