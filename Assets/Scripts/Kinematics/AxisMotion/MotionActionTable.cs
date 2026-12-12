using Parameters;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

public class MotionActionTable : AxisMotionBase
{
    /// <summary>
    /// キャンバス表示
    /// </summary>
    protected override bool isCanvas { get { return true; } }

    /// <summary>
    /// データ倍率
    /// </summary>
    protected float rate;

    /// <summary>
    /// 現在時間
    /// </summary>
    [SerializeField]
    protected int time;

    /// <summary>
    /// 現在サイクル
    /// </summary>
    [SerializeField]
    protected int cycle;

    /// <summary>
    /// テーブル位置
    /// </summary>
    [SerializeField]
    protected decimal value;

    /// <summary>
    /// 現在位置
    /// </summary>
    [SerializeField]
    protected float position;

    /// <summary>
    /// オフセット
    /// </summary>
    [SerializeField]
    protected float offset;

    /// <summary>
    /// 動作テーブル
    /// </summary>
    [SerializeField]
    protected ActionTableData actionTableData;

    // Start is called before the first frame update
    protected override void Start()
    {
        base.Start();

        // ユニット設定更新
        RenewMoveDir();
    }

    /// <summary>
    /// ユニット設定から動作設定更新
    /// </summary>
    public override void RenewMoveDir()
    {
        base.RenewMoveDir();

        // サイクルタグ設定
        var tag = GlobalScript.callbackTags.Find(d => d.database == unitSetting.Database);
        cycleTag = tag == null ? null : tag.cycle;

        rate = (float)unitSetting.actionSetting.rate;

        offset = isRotate ? unitSetting.actionSetting.offset : unitSetting.actionSetting.offset / 1000f;

        // テーブル取得
        actionTableData = GlobalScript.actionTableDatas.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
        if (actionTableData == null)
        {
            actionTableData = new ActionTableData();
        }
        else
        {
            // 時間ごとにソート
            actionTableData.datas = actionTableData.datas.OrderBy(d => d.time).ToList();
        }

        // 試験の数字（書き出す所を選んだ時だけ。動きには触らない）
        if (MotionTestRecord.Enabled && HasTable)
        {
            WriteTestRecord();
        }
    }

    /// <summary>
    /// 試験の数字（2026-12-12。計算を Core に移す前の答え）：motion_table_*.json。
    /// input：動作設定・表の点（時刻 ms・値）・倍率・オフセット・向き・moveDir・回転か・サイクル・動かす物の姿勢。
    /// answer：サイクルの中の時刻 0〜サイクル−1 ms ごとの LocalAt（直動はローカルの位置 m、回転はローカルのオイラー角 °）
    /// </summary>
    private void WriteTestRecord()
    {
        try
        {
            string F(float f) => MotionTestRecord.F(f);
            var cyc = TableCycle;
            var step = Mathf.Max(1, Mathf.CeilToInt(cyc / 20000f));
            var sb = new System.Text.StringBuilder();
            sb.Append("  \"input\": {\n");
            sb.Append($"    \"setting\": {MotionTestRecord.Props(unitSetting.actionSetting)},\n");
            sb.Append($"    \"table\": [{string.Join(", ", actionTableData.datas.Select(d => $"[{MotionTestRecord.D(d.time)}, {MotionTestRecord.D(d.value)}]"))}],\n");
            sb.Append($"    \"rate\": {F(rate)}, \"offset\": {F(offset)}, \"dir\": {unitSetting.actionSetting.dir}, \"moveDir\": {MotionTestRecord.V3(moveDir)}, " +
                $"\"isRotate\": {(isRotate ? "true" : "false")}, \"tableCycle\": {cyc}, \"tableStepMs\": {TableStepMs},\n");
            sb.Append($"    \"moveObject\": {ExMechTestRecord.Pose(MovingTransform)}\n");
            sb.Append("  },\n");
            var idx = -1;
            var samples = new List<string>();
            for (var t = 0; t < cyc; t += step)
            {
                samples.Add(MotionTestRecord.V3(LocalAt(t, ref idx)));
            }
            sb.Append("  \"answer\": {\n");
            sb.Append($"    \"step\": {step},\n");
            sb.Append($"    \"localAt\": [{string.Join(", ", samples)}]\n");
            sb.Append("  }\n");
            MotionTestRecord.Write("motion_table", "動作（動作表）", unitSetting.name, sb.ToString());
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[動作（動作表）] {unitSetting?.name}: 試験の数字を作れません：{ex.Message}");
        }
    }

    /// <summary>
    /// 動作テーブル内の現在位置。cycle はサイクルごとに0へ戻るが、
    /// その際も後方 walk で復帰する（1サイクルに1回だけの走査で済む）
    /// </summary>
    private int tableIndex = -1;

    /// <summary>
    /// 更新処理
    /// </summary>
    /// <summary>
    /// マニュアルで入れた位置（テーブルの値と同じ基準。直動 mm・回転 °。NaN＝入れていない＝テーブルの時刻の位置）
    /// </summary>
    private float manualPos = float.NaN;

    /// <summary>テーブルの値 → 位置の表示（直動 mm・回転 °。テーブルの値を倍率で割った物。オフセット・向きは掛けない）</summary>
    private float ValueToShow(decimal v) => (float)v / (rate == 0 ? 1000f : rate) * (isRotate ? 1f : 1000f);

    /// <summary>位置の表示 → テーブルの値</summary>
    private decimal ShowToValue(float p) => (decimal)(p / (isRotate ? 1f : 1000f) * (rate == 0 ? 1000f : rate));

    /// <summary>
    /// マニュアルで動かせる軸（位置。直動 mm・回転 °）。範囲は、直動はテーブルの位置の最小〜最大、回転は ±180°。
    /// KMXTool で可動範囲を入れていれば、その範囲（テーブルの位置と同じ基準）
    /// </summary>
    public override List<ManualAxis> GetManualAxes()
    {
        var lo = float.PositiveInfinity;
        var hi = float.NegativeInfinity;
        if (actionTableData?.datas != null)
        {
            foreach (var d in actionTableData.datas)
            {
                var p = ValueToShow(d.value);
                lo = Mathf.Min(lo, p);
                hi = Mathf.Max(hi, p);
            }
        }
        var u = isRotate ? "°" : "mm";
        var table = (hi >= lo) ? $"位置：{lo:0.#}〜{hi:0.#}{u}" : "";
        string note;
        var s = unitSetting?.actionSetting;
        if ((s != null) && s.useStroke && (s.strokeMax > s.strokeMin))
        {
            // 可動範囲の中だけ
            lo = s.strokeMin;
            hi = s.strokeMax;
            note = $"可動範囲 {lo:0.#}〜{hi:0.#}{u}（KMXTool の値）";
        }
        else if (isRotate)
        {
            // 可動範囲が無い回転は、角度を確かめられるように ±180°（テーブルの位置がそれより外なら、そこまで）
            lo = (hi >= lo) ? Mathf.Min(-180f, lo) : -180f;
            hi = Mathf.Max(180f, hi);
            note = $"範囲 {lo:0.#}〜{hi:0.#}{u}（可動範囲なし）";
        }
        else
        {
            note = "範囲＝テーブルの範囲（可動範囲なし）";
        }
        if (!(hi > lo))
        {
            lo = float.NegativeInfinity;
            hi = float.PositiveInfinity;
        }
        note = string.IsNullOrEmpty(table) ? note : $"{note}\n{table}";
        return new List<ManualAxis>
        {
            new ManualAxis
            {
                name = "位置",
                unit = isRotate ? "°" : "mm",
                get = () => float.IsNaN(manualPos) ? ValueToShow(value) : manualPos,
                set = v => manualPos = v,
                dragStep = isRotate ? 0.5f : 1f,
                min = lo,
                max = hi,
                note = note,
                // 原点位置：(値 ＋ オフセット) × 向き ＝ 0 になる位置
                origin = -(float)unitSetting.actionSetting.offset,
            },
        };
    }

    /// <summary>テーブルの 1 サイクルの長さ [ms]（0 の時は 1000。MyFixedUpdate と同じ）</summary>
    public int TableCycle => unitSetting.actionSetting.cycle == 0 ? 1000 : unitSetting.actionSetting.cycle;

    /// <summary>
    /// テーブルの点の間隔 [ms]（間隔の中央値。同じ時刻の点は除く）。
    /// 点の間を直線でつなぐので、速度は点ごとに折れる（加速度を出す時は、この幅でならす）
    /// </summary>
    public int TableStepMs
    {
        get
        {
            var d = actionTableData?.datas;
            if ((d == null) || (d.Count < 2))
            {
                return 1;
            }
            var gaps = new List<decimal>();
            for (var i = 1; i < d.Count; i++)
            {
                var g = d[i].time - d[i - 1].time;
                if (g > 0)
                {
                    gaps.Add(g);
                }
            }
            if (gaps.Count == 0)
            {
                return 1;
            }
            gaps.Sort();
            return Mathf.Max(1, (int)System.Math.Round(gaps[gaps.Count / 2]));
        }
    }

    /// <summary>動作テーブルを持っているか</summary>
    public bool HasTable => (actionTableData != null) && (actionTableData.datas.Count > 0);

    /// <summary>
    /// サイクルの中の時刻 [ms] での、動作オブジェクトのローカルの位置（直動）か角度（回転）（MyFixedUpdate と同じ計算）
    /// </summary>
    public Vector3 LocalAt(int t, ref int index)
    {
        decimal v = 0;
        CommonFunction.FindActionSpan(actionTableData.datas, t, ref index, out var before, out var after);
        if (before != null && after != null && before.time != after.time)
        {
            v = before.value + (after.value - before.value) * (t - before.time) / (after.time - before.time);
        }
        else
        {
            v = before != null ? before.value : (after != null ? after.value : v);
        }
        var p = ((float)v / (rate == 0 ? 1000f : rate) + offset) * unitSetting.actionSetting.dir;
        return moveDir * p;
    }

    /// <summary>テーブルで動かす物（MyFixedUpdate と同じ物）</summary>
    public Transform MovingTransform => (moveObject != null) ? moveObject.transform : null;

    /// <summary>マニュアルを入れた時：今の位置をマニュアルの位置にして、そこで止める</summary>
    protected override void OnManualStart()
    {
        manualPos = ValueToShow(value);
    }

    protected override void MyFixedUpdate()
    {
        time = GlobalScript.GetTagData(cycleTag);
        if (!isManual)
        {
            cycle = time % (unitSetting.actionSetting.cycle == 0 ? 1000 : unitSetting.actionSetting.cycle);
            // マニュアルをやめたら、入れた位置は忘れる（次にマニュアルにした時は今の位置から）
            manualPos = float.NaN;
        }
        if (isManual && !float.IsNaN(manualPos) && (moveObject != null))
        {
            // マニュアルで入れた位置（テーブルの時刻ではなく位置で動かす）
            value = ShowToValue(manualPos);
            position = ((float)value / (rate == 0 ? 1000f : rate) + offset) * unitSetting.actionSetting.dir;
            if (isRotate)
            {
                moveObject.transform.localEulerAngles = moveDir * position;
            }
            else
            {
                moveObject.transform.localPosition = moveDir * position;
            }
        }
        else if ((actionTableData != null) && (actionTableData.datas.Count > 0))
        {
            value = 0;
            CommonFunction.FindActionSpan(actionTableData.datas, cycle, ref tableIndex, out var before, out var after);
            if (before != null && after != null && before.time != after.time)
            {
                value = before.value + (after.value - before.value) * (cycle - before.time) / (after.time - before.time);
            }
            else
            {
                value = before != null ? before.value : (after != null ? after.value : value);
            }
            position = ((float)value / (rate == 0 ? 1000f : rate) + offset) * unitSetting.actionSetting.dir;
            if (isRotate)
            {
                moveObject.transform.localEulerAngles = moveDir * position;
            }
            else
            {
                moveObject.transform.localPosition = moveDir * position;
            }
        }
    }
}
