using Npgsql;
using Parameters;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;

/// <summary>
/// 内部の時計。FixedUpdate はどのユニット（MotionInternal など順位 0 の物）よりも先に回す（2026-12-14）。
/// ユニットは曲線の経過時間をこの時刻（サイクルタグ）から読むので、ユニットが先に回ると前のステップの時刻を読んで 20 ms 遅れる。
/// 7603 の記録では、もともと全部のユニットがこの後に回っていた（この順にしても動きは変わらない）。EmuTimeLink（−32000）はこれより先
/// </summary>
[DefaultExecutionOrder(-100)]
public class ComInner : ComBaseScript, ITagCom
{

    [Serializable]
    public class ActionTiming
    {
        /// <summary>
        /// 機番
        /// </summary>
        public string name;
        /// <summary>
        /// 機番
        /// </summary>
        public int index;
        /// <summary>
        /// 機番
        /// </summary>
        public string mechId;
        /// <summary>
        /// サイクル
        /// </summary>
        public int cycle;
        /// <summary>
        /// 現在サイクル
        /// </summary>
        public int nowCycle;
        /// <summary>
        /// 現在サイクル
        /// </summary>
        public int prvCycle;
        /// <summary>
        /// タイミング番号
        /// </summary>
        public int no;
        /// <summary>
        /// タイミング
        /// </summary>
        public List<ActionTimingData> timings = new();
        /// <summary>
        /// 今のタイミング（no）を始める予定の時刻（内部処理の通しの時刻 ms。-1＝まだ決めていない）。
        /// 前の動作の完了が遅れて予定を過ぎても、空いたらすぐ始める（飛ばさない）。次の予定は遅れと関係なく元の時刻で進める
        /// </summary>
        [NonSerialized]
        public long due = -1;
        /// <summary>遅れをログに出したか（同じ遅れを何度も出さない）</summary>
        [NonSerialized]
        public bool lateLogged;
    }

    [Serializable]
    public class ActionTimingData
    {
        /// <summary>
        /// トリガタイミング
        /// </summary>
        public int trg;
        /// <summary>
        /// 入力タグ
        /// </summary>
        public string input;
        /// <summary>
        /// 出力タグ
        /// </summary>
        public string output;
        /// <summary>
        /// 継続
        /// </summary>
        public bool isContinue;
    }

    private class TimingData
    {
        /// <summary>
        /// 機番
        /// </summary>
        public string mechId;
        /// <summary>
        /// サイクル
        /// </summary>
        public int cycle;
        /// <summary>
        /// ONタイミング
        /// </summary>
        public int on;
        /// <summary>
        /// OFFタイミング
        /// </summary>
        public int off;
        /// <summary>
        /// タグ
        /// </summary>
        public string tag;
        /// <summary>
        /// ON の間をフレームの間に丸ごと飛び越した時に、ON を保っている（FixedUpdate が 1 回進むまで）
        /// </summary>
        public bool latched;
        public float latchFixedTime;
    }

    /// <summary>
    /// サーバー名。
    /// RenewData から1回の更新で数十回参照されるため、毎回連結すると
    /// その都度2つ文字列を確保することになる。Server/Port が変わったときだけ作り直す
    /// </summary>
    public string Name
    {
        get
        {
            if ((cachedName == null) || (cachedServer != Server) || (cachedPort != Port))
            {
                cachedServer = Server;
                cachedPort = Port;
                cachedName = Server + ":" + Port.ToString();
            }
            return cachedName;
        }
    }

    /// <summary>キャッシュ済みのサーバー名</summary>
    private string cachedName;
    /// <summary>キャッシュ時のサーバー</summary>
    private string cachedServer;
    /// <summary>キャッシュ時のポート</summary>
    private int cachedPort = -1;

    /// <summary>
    /// 時間停止
    /// </summary>
    [SerializeField]
    public bool isStop = false;

    /// <summary>
    /// 時間比率
    /// </summary>
    [SerializeField]
    public float timeRate = 1;

    /// <summary>
    /// タイミング設定
    /// </summary>
    [SerializeField]
    private List<TimingData> timings = new();

    /// <summary>
    /// 動作設定
    /// </summary>
    [SerializeField]
    public List<ActionTiming> acts = new();

    /// <summary>
    /// 内部デバイス(仮想I/O)の入力キー集合（(mechId, tag)）。
    /// アクション入力がこれに該当する場合、ComInner はサイクル駆動しない（スイッチ等が駆動＝保持）。
    /// </summary>
    private readonly HashSet<(string mechId, string tag)> internalInputKeys = new();

    #region 計測マーカー（負荷調査用）
    /// <summary>サイクルタグのコールバック通知</summary>
    private static readonly Unity.Profiling.ProfilerMarker markerCallback = new("ComInner.Callback");
    /// <summary>I/Oタイミングのセット</summary>
    private static readonly Unity.Profiling.ProfilerMarker markerTimings = new("ComInner.Timings");
    /// <summary>動作設定のセット</summary>
    private static readonly Unity.Profiling.ProfilerMarker markerActs = new("ComInner.Acts");
    /// <summary>Inspector表示用の値の詰め替え</summary>
    private static readonly Unity.Profiling.ProfilerMarker markerInspector = new("ComInner.Inspector");
    #endregion 計測マーカー

    /// <summary>
    /// タイミング用
    /// </summary>
    System.Diagnostics.Stopwatch swTiming = new();

    /// <summary>
    /// 処理時間計測用。毎回 new せず使い回す
    /// </summary>
    private readonly System.Diagnostics.Stopwatch swProcess = new();

    /// <summary>
    /// ON にするタグ。毎回 new せず Clear して使い回す
    /// </summary>
    private readonly List<TagInfo> onTags = new();

    /// <summary>
    /// 開始タグを ON にした時の、その動作の予定の時刻（ms。形 C。2026-12-14 田中さんが決めた）。
    /// 内部の動作（MotionInternal）は、開始タグを見つけた時にここから予定の時刻を引き、曲線の経過時間を「今の時刻 − 予定の時刻」で数える。
    /// こうすると刻みが 20 ms でも、どのステップの位置も 1 ms 刻みの理想の動き（MotionPlan.BuildCycle。干渉の見張り・モータ負荷と同じ）をその時刻で読んだ値になる。
    /// 開始タグを OFF にした時に消す（ほかの物（スイッチなど）が後で同じタグを ON にしても、古い予定を使わないように）。
    /// 外部の時計（PLC など）の時は入らないので、今までどおり見つけた時刻から数える
    /// </summary>
    private static readonly Dictionary<TagInfo, long> onDue = new();

    /// <summary>開始タグ tag を ON にした時の予定の時刻（内部の時計が ON にした物だけ）</summary>
    public static bool TryGetOnDue(TagInfo tag, out long due)
    {
        lock (onDue)
        {
            return onDue.TryGetValue(tag, out due);
        }
    }

    /// <summary>
    /// OFF にするタグ。毎回 new せず Clear して使い回す
    /// </summary>
    private readonly List<TagInfo> offTags = new();

    /// <summary>
    /// 現在の時間
    /// </summary>
    private long elapsedMilliseconds = 0;

    /// <summary>前回の RenewData の時刻（ms。-1＝まだ無い）。時間割の時刻を通り過ぎたかの判定に使う</summary>
    private long prevRenewTime = -1;

    /// <summary>
    /// 通しの時刻 now 以降で、サイクルの中の位置が trg になる最初の時刻
    /// </summary>
    private static long NextOccurrence(long now, int trg, int cycle)
    {
        if (cycle <= 0)
        {
            return now;
        }
        var baseTime = now - (now % cycle);
        var t = baseTime + trg;
        return (t < now) ? t + cycle : t;
    }

    /// <summary>
    /// 前回から今回までの間（prev, now]に、サイクルの中の位置 on を通り過ぎたか
    /// </summary>
    private static bool Crossed(long prev, long now, int on, int cycle)
    {
        if ((cycle <= 0) || (prev < 0) || (now <= prev))
        {
            return false;
        }
        return FloorDiv(now - on, cycle) > FloorDiv(prev - on, cycle);
    }

    private static long FloorDiv(long a, long b)
    {
        var q = a / b;
        return ((a % b != 0) && ((a < 0) != (b < 0))) ? q - 1 : q;
    }

    /// <summary>
    /// 前回の時間
    /// </summary>
    private long prvElapsedMilliseconds = 0;

    /// <summary>
    /// 時計を仮想時間で進めるか（true：物理の 1 ステップごとに Fixed Timestep × 倍率だけ進める。false：以前の実時間）。
    /// 実時間だと、処理が重い時に 1 フレームで物理のステップが何回も回っても時計は最初の 1 回でまとめて進み、
    /// 物理（1 フレーム 0.06 秒まで）とも比が変わって、受け渡しの位置などが負荷でばらついた。
    /// 仮想時間なら、重い時は全体がゆっくり進むだけで結果は変わらない（エミュレータに合わせる時と同じ考え方）
    /// </summary>
    public static bool useVirtualTime = true;

    /// <summary>仮想時間の 1 ms に満たない端数（倍率で 1 ステップが整数 ms にならない時の分を持ち越す）</summary>
    private double virtualCarryMs;

    /// <summary>
    /// 読み込み後の最初の更新を済ませたか
    /// </summary>
    private bool started = false;

    [SerializeField]
    public int actIndex = 0;
    [SerializeField]
    public long actCycle = 0;
    [SerializeField]
    public int no = 0;
    [SerializeField]
    public List<int> inputs = new();
    [SerializeField]
    public List<int> outputs = new();

    /// <summary>
    /// 表示サイクル
    /// </summary>
    public int viewCycle = 1000;

    /// <summary>
    /// コマ送りステップ
    /// </summary>
    public int step = 0;

    /// <summary>
    /// 経過時間
    /// </summary>
    public int time = 0;

    // Start is called before the first frame update
    protected override void Start()
    {
        if (!GlobalScript.tagDatas.ContainsKey(Name))
        {
            GlobalScript.tagDatas.Add(Name, new Dictionary<string, Dictionary<string, TagInfo>>());
        }
        if (!GlobalScript.inners.ContainsKey(Name))
        {
            GlobalScript.inners.Add(Name, this);
        }
        swTiming.Start();
    }

    /// <summary>
    /// 更新処理
    /// </summary>
    protected override void FixedUpdate()
    {
        if (GlobalScript.isLoaded)
        {
            base.FixedUpdate();

            // 読み込み後の最初の更新。読み込み最後の長いフレームの分は時刻に入れない
            // （入れると最初の更新で時刻が一度に進み、その間のトリガが一斉に出てしまう）
            if (!started)
            {
                started = true;
                prvElapsedMilliseconds = swTiming.ElapsedMilliseconds;
                // 見るだけの履歴（TimeController の Prev/Next で過去の見た目を表示する）
                HistoryRecorder.Ensure(this);
            }

            // システムレコーダーの再生中は値を作らない（記録した値をレコーダーが入れる。直接通信が通信を止めるのと同じ）。
            // 時間の基準は進め続け、再生をやめた時にタイムチャートの時刻が再生していた分だけ飛ばないようにする
            if (GlobalScript.isSystemRecorder)
            {
                prvElapsedMilliseconds = swTiming.ElapsedMilliseconds;
                return;
            }

            // データ交換処理
            DataExchangeProcess();

            // データ更新処理
            lock (objLock)
            {
                RenewData();
            }
        }
        else
        {
            swTiming.Restart();
            // 読み込み直した時は最初の更新からやり直す
            started = false;
        }
    }

    /// <summary>
    /// 時刻の基準を今に合わせる（履歴の表示で FixedUpdate を止めていた間の経過時間を時刻に入れない）
    /// </summary>
    public void ResyncClock()
    {
        prvElapsedMilliseconds = swTiming.ElapsedMilliseconds;
    }

    /// <summary>
    /// 削除時
    /// </summary>
    protected override void OnDestroy()
    {
        base.OnDestroy();
    }

    /// <summary>
    /// データ更新
    /// </summary>
    public override void RenewData()
    {
        base.RenewData();
        swProcess.Restart();

        // 経過時間作成
        var lap = swTiming.ElapsedMilliseconds;
        if (step != 0)
        {
            elapsedMilliseconds += step;
            step = 0;
        }
        else if (useVirtualTime)
        {
            // 仮想時間：この物理ステップの分だけ進める（Stop で止まり、倍率で速くなる）
            virtualCarryMs += isStop ? 0.0 : Time.fixedDeltaTime * 1000.0 * timeRate;
            var whole = (long)Math.Floor(virtualCarryMs + 1e-6);
            virtualCarryMs -= whole;
            elapsedMilliseconds += whole;
        }
        else
        {
            elapsedMilliseconds = (long)((lap - prvElapsedMilliseconds) * (isStop ? 0 : timeRate)) + elapsedMilliseconds;
        }
        prvElapsedMilliseconds = lap;
        time = (int)elapsedMilliseconds;
        using (markerCallback.Auto())
        {
            foreach (var tags in GlobalScript.callbackTags)
            {
                GlobalScript.SetTagData(tags.cycle, time);
            }
        }
        try
        {
            // 3段の文字列キー辞書を毎回たどると、参照回数ぶんハッシュ計算が積み上がる。
            // 機番までは回内で変わらないので先に引いておく（キーが無ければ従来どおり catch へ）
            var tagDb = GlobalScript.tagDatas[Name];

            // I/Oタイミングセット
            using (markerTimings.Auto())
            {
            foreach (var timing in timings)
            {
                var now = time % timing.cycle;
                var value = 0;
                if (timing.on < timing.off)
                {
                    if ((now >= timing.on) && (now < timing.off))
                    {
                        value = 1;
                    }
                }
                else
                {
                    if ((now >= timing.on) || (now < timing.off))
                    {
                        value = 1;
                    }
                }
                // 処理が重くて ON の間をフレームの間に丸ごと飛び越した時も、ON を落とさない
                // （FixedUpdate で読むユニットが 1 回は見られるよう、FixedUpdate が 1 回進むまで ON を保つ）
                if ((value == 0) && Crossed(prevRenewTime, elapsedMilliseconds, timing.on, timing.cycle))
                {
                    timing.latched = true;
                    timing.latchFixedTime = Time.fixedTime;
                }
                if (timing.latched)
                {
                    if ((value == 1) || (Time.fixedTime > timing.latchFixedTime))
                    {
                        timing.latched = false;
                    }
                    else
                    {
                        value = 1;
                    }
                }
                tagDb[timing.mechId][timing.tag].Value = value;
            }
            }

            // 動作設定セット
            onTags.Clear();
            offTags.Clear();
            using (markerActs.Auto())
            {
            foreach (var act in acts)
            {
                var input = act.timings[act.no].input;
                var output = act.timings[act.no].output;
                act.nowCycle = (int)(time % act.cycle);
                if ((input == "") || (output == ""))
                {
                    continue;
                }
                var mechTags = tagDb[act.mechId];
                // 入力が内部デバイス(仮想I/O)ならサイクル駆動しない＝スイッチ等が駆動する（内部モードでも保持・上書きしない）。
                if (internalInputKeys.Contains((act.mechId, input)))
                {
                    act.prvCycle = act.nowCycle;
                    continue;
                }
                // 今のタイミングを始める予定の時刻（初め・時刻が戻った時は、今の時刻から決め直す）
                if ((act.due < 0) || (elapsedMilliseconds < prevRenewTime))
                {
                    // 初めの予定は時刻 0 から決める（読み込みの後の最初の更新（約 20 ms）より前の予定（trg 0 など）も 1 サイクル目に入れる。形 C）
                    act.due = NextOccurrence((prevRenewTime < 0) ? 0 : elapsedMilliseconds, act.timings[act.no].trg, act.cycle);
                    act.lateLogged = false;
                }
                if (mechTags[input].Value == 1)
                {
                    // ON中完了信号待ち
                    if (mechTags[output].Value == 1)
                    {
                        offTags.Add(mechTags[input]);
                        AdvanceTiming(act);
                    }
                }
                else
                {
                    // OFF中であれば、予定の時刻を過ぎたら始める。
                    // 以前は「前回から今回までの間に予定の時刻を通り過ぎたか」だけを見ていたため、
                    // 処理が重くて前の動作の完了が遅れ、その間に予定の時刻を過ぎると、その動作をサイクルごと飛ばしていた
                    bool isContinue = act.timings[act.no].isContinue;
                    if (isContinue)
                    {
                        // 連続動作の場合は次のポイントへ
                        AdvanceTiming(act);
                    }
                    else if (elapsedMilliseconds >= act.due)
                    {
                        var late = elapsedMilliseconds - act.due;
                        if ((late > act.cycle) && (act.cycle > 0))
                        {
                            // 1 サイクル以上遅れた時は、遅れを持ち越さないよう、予定を今のサイクルに合わせる（遅れたことはログに出す）
                            if (!act.lateLogged)
                            {
                                act.lateLogged = true;
                                UnityEngine.Debug.LogWarning($"[ComInner] {act.mechId} {act.name}：動作の開始が {late} ms 遅れたため、予定を今のサイクルに合わせ直しました");
                            }
                            act.due = elapsedMilliseconds - (elapsedMilliseconds - act.due) % act.cycle;
                        }
                        onTags.Add(mechTags[input]);
                        lock (onDue)
                        {
                            onDue[mechTags[input]] = act.due;
                        }
                    }
                }
                act.prvCycle = act.nowCycle;
            }
            }
            prevRenewTime = elapsedMilliseconds;
            // 一括出力
            foreach (var tag in onTags)
            {
                tag.Value = 1;
            }
            foreach (var tag in offTags)
            {
                tag.Value = 0;
                lock (onDue)
                {
                    onDue.Remove(tag);
                }
            }
            using (markerInspector.Auto())
            {
            if (acts.Count > actIndex)
            {
                var act = acts[actIndex];
                if (inputs.Count != act.timings.Count)
                {
                    outputs.Clear();
                    inputs.Clear();
                    foreach (var timing in act.timings)
                    {
                        inputs.Add(0);
                        outputs.Add(0);
                    }
                }
                this.actCycle = act.nowCycle;
                no = act.no;
                var viewTags = tagDb[act.mechId];
                for (var i = 0; i < inputs.Count; i++)
                {
                    inputs[i] = viewTags[act.timings[i].input].Value;
                    outputs[i] = viewTags[act.timings[i].output].Value;
                }
            }
            }
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.Log("ComInner : " + ex.Message);
        }
        processTime = swProcess.ElapsedMilliseconds;
    }

    /// <summary>
    /// 次のタイミングへ進める。次の予定の時刻は、今の予定から元の時間割どおりに進める（遅れて始まっても、次は元の時刻）
    /// </summary>
    private static void AdvanceTiming(ActionTiming act)
    {
        var oldTrg = act.timings[act.no].trg;
        act.no = (act.no + 1) % act.timings.Count;
        var delta = (long)act.timings[act.no].trg - oldTrg;
        if ((delta <= 0) && (act.cycle > 0))
        {
            delta += act.cycle;
        }
        if (act.due >= 0)
        {
            act.due += delta;
        }
    }

    /// <summary>
    /// タグに値をセットする
    /// </summary>
    /// <param name="tag"></param>
    /// <param name=""></param>
    public void SetDatas(List<TagInfo> tags)
    {
        foreach (var tag in tags)
        {
            if (GlobalScript.tagDatas[tag.Database].ContainsKey(tag.MechId))
            {
                if (GlobalScript.tagDatas[tag.Database][tag.MechId].ContainsKey(tag.Tag))
                {
                    GlobalScript.tagDatas[tag.Database][tag.MechId][tag.Tag].Value = tag.Value;
                }
            }
        }
    }

    /// <summary>
    /// パラメータをセットする
    /// </summary>
    /// <param name="components"></param>
    /// <param name="scriptables"></param>
    /// <param name="kssInstanceIds"></param>
    /// <param name="root"></param>
    public override void SetParameter(List<Component> components, List<KssPartsBase> scriptables, List<KssInstanceIds> kssInstanceIds, JsonElement root)
    {
        base.SetParameter(components, scriptables, kssInstanceIds, root);
        Server = GetStringFromPrm(root, "Server");
        Port = GetInt32FromPrm(root, "Port");
        Database = GetStringFromPrm(root, "Database");
        User = GetStringFromPrm(root, "User");
        Password = GetStringFromPrm(root, "Password");
    }

    /// <summary>
    /// パラメータセット
    /// </summary>
    /// <param name="No"></param>
    /// <param name="Cycle"></param>
    /// <param name="Server"></param>
    /// <param name="Port"></param>
    /// <param name="Database"></param>
    /// <param name="User"></param>
    /// <param name="Password"></param>
    /// <param name="isClientMode"></param>
    public void SetParameter(int No, int Cycle, string Server, int Port, string Database, string User, string Password, bool isClientMode, DataExchangeSetting dataExchange, List<InnerProcessSetting> innerSettings, List<UnitActionSetting> actionSettings, List<InternalDeviceSetting> internalDeviceSettings)
    {
        SetParameter(No, Cycle, Server, Port, Database, User, Password, isClientMode, dataExchange);

        // 内部デバイス(仮想I/O)の入力キー集合を構築（アクション入力の照合用）。
        // これらの入力はサイクル駆動せず、スイッチ等に委ねる（内部モードでも保持・上書きしない）。
        internalInputKeys.Clear();
        if (internalDeviceSettings != null)
        {
            foreach (var dev in internalDeviceSettings)
            {
                if (dev == null || dev.tags == null) { continue; }
                foreach (var tag in dev.tags)
                {
                    if (!string.IsNullOrEmpty(tag)) { internalInputKeys.Add((dev.mechId, tag)); }
                }
            }
        }

        // 初期タグ作成
        if (!GlobalScript.tagDatas.ContainsKey(Name))
        {
            GlobalScript.tagDatas.Add(Name, new Dictionary<string, Dictionary<string, TagInfo>>());
        }
        foreach (var inner in innerSettings)
        {
            if (!GlobalScript.tagDatas[Name].ContainsKey(inner.mechId))
            {
                GlobalScript.tagDatas[Name].Add(inner.mechId, new Dictionary<string, TagInfo>());
            }
            if (!GlobalScript.tagDatas[Name][inner.mechId].ContainsKey(inner.tag))
            {
                GlobalScript.tagDatas[Name][inner.mechId].Add(inner.tag, ScriptableObject.CreateInstance<TagInfo>());
            }
        }
        foreach (var tags in GlobalScript.callbackTags)
        {
            if (!GlobalScript.tagDatas[Name].ContainsKey(tags.cycle.MechId))
            {
                GlobalScript.tagDatas[Name].Add(tags.cycle.MechId, new Dictionary<string, TagInfo>());
            }
            if (!GlobalScript.tagDatas[Name][tags.cycle.MechId].ContainsKey(tags.cycle.Tag))
            {
                GlobalScript.tagDatas[Name][tags.cycle.MechId].Add(tags.cycle.Tag, ScriptableObject.CreateInstance<TagInfo>());
            }
        }

        // I/Oタイミングセット
        timings = new();
        // サイクル 0 は機番のマスターサイクル（動作設定と同じ）。ただし ON・OFF が同じ（何も入れていない）行は使わない
        // （以前はサイクル 0 の行を全部捨てていたので、サイクルを入れずに ON・OFF だけ入れた I/O が動かなかった）
        foreach (var inner in innerSettings.FindAll(d => (d.cycle != 0) || (d.onTiming != d.offTiming)))
        {
            var cycle = GlobalScript.UnitCycle(inner.mechId, (int)inner.cycle);
            if (cycle <= 0)
            {
                continue;
            }
            var timing = new TimingData
            {
                mechId = inner.mechId,
                cycle = (int)cycle,
                on = (int)inner.onTiming,
                off = (int)inner.offTiming,
                tag = inner.tag
            };
            timings.Add(timing);
        }

        // 動作設定セット
        acts = new();
        foreach (var actionSetting in actionSettings)
        {
            // ユニットのサイクルが 0 なら、機番のマスターサイクル（タイムチャート設定のサイクル）で回す
            var cycle = GlobalScript.UnitCycle(actionSetting.mechId, actionSetting.cycle);
            var act = new ActionTiming
            {
                name = actionSetting.name,
                index = actionSettings.IndexOf(actionSetting),
                mechId = actionSetting.mechId,
                cycle = cycle,
                timings = new()
            };
            foreach (var action in actionSetting.actions)
            {
                var timing = new ActionTimingData
                {
                    trg = action.trg,
                    isContinue = action.isContinue,
                    input = action.start,
                    output = action.end
                };
                // タグ作成
                if (!GlobalScript.tagDatas[Name].ContainsKey(actionSetting.mechId))
                {
                    GlobalScript.tagDatas[Name].Add(actionSetting.mechId, new Dictionary<string, TagInfo>());
                }
                if (!GlobalScript.tagDatas[Name][actionSetting.mechId].ContainsKey(action.start))
                {
                    GlobalScript.tagDatas[Name][actionSetting.mechId].Add(action.start, ScriptableObject.CreateInstance<TagInfo>());
                }
                if (!GlobalScript.tagDatas[Name][actionSetting.mechId].ContainsKey(action.end))
                {
                    GlobalScript.tagDatas[Name][actionSetting.mechId].Add(action.end, ScriptableObject.CreateInstance<TagInfo>());
                }
                act.timings.Add(timing);
            }
            if ((act.timings.Count > 0) && (act.cycle <= 0))
            {
                // 0 で割らないよう時間割には入れない（タグは上で作ってある）
                UnityEngine.Debug.LogWarning($"[ComInner] {act.mechId} {act.name}：ユニットのサイクルもマスターサイクルも 0 なので、内部処理では動かしません");
            }
            else if (act.timings.Count > 0)
            {
                acts.Add(act);
            }
        }
    }
}
