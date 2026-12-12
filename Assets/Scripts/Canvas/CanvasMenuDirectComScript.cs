using Kmx.Core.Com;
using NUnit.Framework;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.UI;
using PostgresSettingDirect = Parameters.PostgresSetting.KmxDirectData;

public class CanvasMenuDirectComScript : CanvasMenuBaseScript
{
    // グローバル設定
    private GameObject globalSetting;

    private GameObject directComContentsBase;
    private GameObject directComContents;
    private List<GameObject> directComInfos = new();

    /// <summary>
    /// IP アドレスの欄にポートも出すので広げる幅
    /// </summary>
    private const float IpWidenWidth = 50f;

    /// <summary>
    /// 先頭に足す Emu（実機とエミュレータの切り替え）の欄の幅
    /// </summary>
    private const float EmuWidth = 40f;

    /// <summary>
    /// パネルの幅（Prefab の 500 ＋ IP の欄を広げた分 ＋ Emu の欄）
    /// </summary>
    private const float PanelWidth = 500f + IpWidenWidth + EmuWidth;

    /// <summary>
    /// 次のロード（F5）で接続先が変わる行の IP の文字の色
    /// </summary>
    private static readonly Color PendingColor = new Color(1f, 0.6f, 0.2f, 1f);

    /// <summary>
    /// 1行の高さ（Prefab と同じ）
    /// </summary>
    private const float RowHeight = 30f;

    /// <summary>
    /// 応答時間の表に出す最大の行数（遅れの大きい順）
    /// </summary>
    private const int ResponseMaxRows = 8;

    /// <summary>
    /// 応答時間の表の列（左端・幅）。ユニット（完了IO）・予定・直近・最大の遅れ・遅れ回数/回数
    /// </summary>
    private static readonly (float x, float w)[] ResponseColumns = { (0f, 250f), (250f, 70f), (320f, 70f), (390f, 80f), (470f, 80f) };

    /// <summary>
    /// 遅れた行の文字の色
    /// </summary>
    private static readonly Color LateColor = new Color(1f, 0.6f, 0.2f, 1f);

    /// <summary>
    /// 応答時間の欄（名前に Contents を含めて、最小化で一緒に隠す）
    /// </summary>
    private RectTransform responseContents;
    /// <summary>
    /// 応答時間の表（列の見出しと動作ごとの行）。標準では閉じておき、見出しの行の Show で開く。
    /// 通信と描画を分けたので普段は見る必要がなく、エミュレータと時計を合わせている時は
    /// 実際の時間で測るこの表は PLC から見た遅れと合わないため。計測と [応答遅れ] のログはそのまま
    /// </summary>
    private RectTransform responseTable;
    private TextMeshProUGUI txtResponseToggle;
    private bool responseOpen;
    private TextMeshProUGUI txtResponseSummary;
    private readonly List<TextMeshProUGUI[]> responseRows = new();
    private int responseShownVersion = -1;
    private int responseShownRows = -1;
    private float responseRefreshTimer;

    /// <summary>
    /// 通信先の行数（応答時間の欄はこの下に置く）
    /// </summary>
    private int comRowCount;

    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Awake()
    {
        // IP アドレスの欄を広げて右の列を寄せる（Prefab は変えない。枠の組み立て前に直し、余白や背景を合わせる）
        WidenIpColumn();
        // 先頭に Emu の欄を足す（Prefab は変えない）
        AddEmuColumn();

        base.Awake();

        // 設定
        globalSetting = GameObject.FindObjectsByType<GameObject>(FindObjectsSortMode.None).Where(d => d.name == "GlobalSetting").ToList()[0];

        // コンポネント取得
        directComContents = GetComponentsInChildren<Transform>(true).ToList().Find(d => d.name == "DirectComContents").gameObject;
        directComContentsBase = GetComponentsInChildren<Transform>(true).ToList().Find(d => d.name == "DirectComContentsBase").gameObject;

        // 応答時間の欄（SetEvents で最小化の対象を集める前に作る）
        BuildResponseContents();
    }

    /// <summary>
    /// 応答時間の欄を作る（Prefab は変えない）。
    /// 1行目：見出し・合計・リセット／2行目：列の見出し／以降：動作ごと（遅れの大きい順に最大 ResponseMaxRows 行）
    /// </summary>
    private void BuildResponseContents()
    {
        var pad = KmxUiStyle.PanelPadding;
        responseContents = new GameObject("ResponseContents", typeof(RectTransform)).GetComponent<RectTransform>();
        responseContents.SetParent(transform, false);
        responseContents.anchorMin = new Vector2(0f, 1f);
        responseContents.anchorMax = new Vector2(0f, 1f);
        responseContents.pivot = new Vector2(0f, 1f);
        responseContents.sizeDelta = new Vector2(PanelWidth, RowHeight * 3);

        // 1行目：見出し（PLC から開始IOを受けてから完了IOを送り終えるまで）・合計・表の開閉・リセット（閉じている時もこの行は出す）
        KmxUiStyle.AddText(responseContents, "TxtResponseTitle", new Vector2(pad, 0f), new Vector2(200f, RowHeight), "Response Time (ms)", TextAlignmentOptions.MidlineLeft);
        txtResponseSummary = KmxUiStyle.AddText(responseContents, "TxtResponseSummary", new Vector2(200f, 0f), new Vector2(PanelWidth - 200f - 156f, RowHeight), "", TextAlignmentOptions.MidlineRight);
        var btnToggle = KmxUiStyle.AddButton(responseContents, "BtnResponseToggle", new Vector2(PanelWidth - 146f - pad, -3f), new Vector2(70f, RowHeight - 6f), "Show", ToggleResponseTable);
        txtResponseToggle = btnToggle.GetComponentInChildren<TextMeshProUGUI>(true);
        KmxUiStyle.AddButton(responseContents, "BtnResponseReset", new Vector2(PanelWidth - 70f - pad, -3f), new Vector2(70f, RowHeight - 6f), "Reset", () => ResponseStats.Clear());

        // 2行目から下（表）はまとめて開け閉めする。位置は見出しの行と同じ左上を基準にする
        responseTable = new GameObject("ResponseTable", typeof(RectTransform)).GetComponent<RectTransform>();
        responseTable.SetParent(responseContents, false);
        responseTable.anchorMin = new Vector2(0f, 1f);
        responseTable.anchorMax = new Vector2(0f, 1f);
        responseTable.pivot = new Vector2(0f, 1f);
        responseTable.anchoredPosition = Vector2.zero;
        responseTable.sizeDelta = new Vector2(PanelWidth, RowHeight * 3);

        // 2行目：列の見出し（上の表の見出しと同じ帯）
        KmxUiStyle.AddBand(responseTable, "ResponseContentsTitle", -RowHeight, RowHeight, KmxUiStyle.HeaderBand);
        var titles = new[] { "Unit (Done IO)", "Plan", "Last", "Max Late", "Late/All" };
        for (int c = 0; c < titles.Length; c++)
        {
            KmxUiStyle.AddText(responseTable, "TxtResponseHead" + c, ColumnPos(c, -RowHeight), new Vector2(ResponseColumns[c].w - (c == 0 ? pad : 0f), RowHeight), titles[c],
                c == 0 ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.Center);
        }

        // 動作ごとの行（使い回す。表示する行数だけ出す）
        for (int r = 0; r < ResponseMaxRows; r++)
        {
            var y = -RowHeight * (2 + r);
            var cells = new TextMeshProUGUI[ResponseColumns.Length];
            for (int c = 0; c < ResponseColumns.Length; c++)
            {
                cells[c] = KmxUiStyle.AddText(responseTable, $"TxtResponse{r}_{c}", ColumnPos(c, y), new Vector2(ResponseColumns[c].w - (c == 0 ? pad : 0f), RowHeight), "",
                    c == 0 ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.Center);
            }
            responseRows.Add(cells);
        }
        responseTable.gameObject.SetActive(responseOpen);
    }

    /// <summary>
    /// 応答時間の表を開く／閉じる（見出しの行の Show / Hide）
    /// </summary>
    private void ToggleResponseTable()
    {
        responseOpen = !responseOpen;
        responseTable.gameObject.SetActive(responseOpen);
        // 閉じている間は行を書いていないので、開いた時に書き直す
        responseShownVersion = -1;
        RenewResponse();
    }

    /// <summary>
    /// 応答時間の表の列の位置（1列目は左の余白を空ける）
    /// </summary>
    private static Vector2 ColumnPos(int column, float y)
    {
        return new Vector2(ResponseColumns[column].x + (column == 0 ? KmxUiStyle.PanelPadding : 0f), y);
    }

    /// <summary>
    /// IP アドレスの欄を「IP:ポート」が収まる幅に広げ、右の列（Ping・Connected・Cycle）をその分右へ寄せる
    /// </summary>
    private void WidenIpColumn()
    {
        var widen = new HashSet<string> { "TxtIpAddressTitle", "TxtIpAddress", "DirectComContentsTitle", "DirectComContentsBase", "DirectComContents" };
        var shift = new HashSet<string> { "TxtPingTitle", "TxtPing", "TxtConnectiionTitle", "TxtConnection", "TxtCycleTitle", "TxtCycle" };
        foreach (var rt in GetComponentsInChildren<RectTransform>(true))
        {
            if (widen.Contains(rt.name))
            {
                rt.sizeDelta += new Vector2(IpWidenWidth, 0f);
            }
            else if (shift.Contains(rt.name))
            {
                rt.anchoredPosition += new Vector2(IpWidenWidth, 0f);
            }
        }
        ((RectTransform)transform).sizeDelta += new Vector2(IpWidenWidth, 0f);
        var title = GetComponentsInChildren<TextMeshProUGUI>(true).FirstOrDefault(d => d.name == "TxtIpAddressTitle");
        if (title != null)
        {
            title.text = "IP Address : Port";
        }
    }

    /// <summary>
    /// 先頭に Emu の欄を足す：見出しに「Emu」、行のひな形にチェックを置き、ほかの列を EmuWidth だけ右へ寄せる
    /// </summary>
    private void AddEmuColumn()
    {
        RectTransform titleBand = null;
        RectTransform rowBase = null;
        var widen = new HashSet<string> { "DirectComContentsTitle", "DirectComContentsBase", "DirectComContents" };
        foreach (var rt in GetComponentsInChildren<RectTransform>(true))
        {
            if (widen.Contains(rt.name))
            {
                rt.sizeDelta += new Vector2(EmuWidth, 0f);
            }
            if (rt.name == "DirectComContentsTitle")
            {
                titleBand = rt;
            }
            else if (rt.name == "DirectComContentsBase")
            {
                rowBase = rt;
            }
        }
        ((RectTransform)transform).sizeDelta += new Vector2(EmuWidth, 0f);
        if ((titleBand == null) || (rowBase == null))
        {
            return;
        }
        // 見出しと行の列（Prefab の文字）を右へ
        foreach (var parent in new[] { titleBand, rowBase })
        {
            foreach (Transform child in parent)
            {
                if (child.name.StartsWith("Txt"))
                {
                    ((RectTransform)child).anchoredPosition += new Vector2(EmuWidth, 0f);
                }
            }
        }
        KmxUiStyle.AddText(titleBand, "TxtEmuTitle", Vector2.zero, new Vector2(EmuWidth, RowHeight), "Emu", TextAlignmentOptions.Center);
        CreateEmuToggle(rowBase);
    }

    /// <summary>
    /// 行のひな形に Emu のチェックを作る（行を作る時に一緒に写る。動きは Initialize で行ごとに付ける）
    /// </summary>
    private static void CreateEmuToggle(RectTransform rowBase)
    {
        var rt = new GameObject("EmuToggle", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        rt.SetParent(rowBase, false);
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta = new Vector2(EmuWidth, RowHeight);
        rt.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);   // 欄全体をクリック領域に

        var box = new GameObject("Box", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        box.SetParent(rt, false);
        box.anchorMin = new Vector2(0.5f, 0.5f);
        box.anchorMax = new Vector2(0.5f, 0.5f);
        box.pivot = new Vector2(0.5f, 0.5f);
        box.anchoredPosition = Vector2.zero;
        box.sizeDelta = new Vector2(18f, 18f);
        var boxImg = box.GetComponent<Image>();
        boxImg.color = KmxUiStyle.CheckBox;

        var mark = new GameObject("Check", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        mark.SetParent(box, false);
        mark.anchorMin = new Vector2(0.15f, 0.15f);
        mark.anchorMax = new Vector2(0.85f, 0.85f);
        mark.offsetMin = Vector2.zero;
        mark.offsetMax = Vector2.zero;
        var markImg = mark.GetComponent<Image>();
        markImg.color = KmxUiStyle.CheckMark;

        var toggle = rt.gameObject.AddComponent<Toggle>();
        toggle.targetGraphic = boxImg;
        toggle.graphic = markImg;
        toggle.isOn = false;
    }

    /// <summary>
    /// 行の Emu のチェックを接続先に合わせる。切り替えられない接続先（エミュレータの無いプロトコル・実機の接続先が分からない）は出さない
    /// </summary>
    private static void SetupEmuToggle(GameObject row, ComProtocolBase protocol)
    {
        var toggle = row.GetComponentsInChildren<Toggle>(true).FirstOrDefault(d => d.name == "EmuToggle");
        var txtIp = row.GetComponentsInChildren<TextMeshProUGUI>(true).FirstOrDefault(d => d.name == "TxtIpAddress");
        var data = protocol.DirectData;
        if (toggle == null)
        {
            return;
        }
        toggle.onValueChanged.RemoveAllListeners();
        if ((data == null) || !DirectEmuSwitch.CanSwitch(data))
        {
            toggle.gameObject.SetActive(false);
            return;
        }
        toggle.gameObject.SetActive(true);
        var normalColor = txtIp != null ? txtIp.color : KmxUiStyle.Text;
        toggle.SetIsOnWithoutNotify(DirectEmuSwitch.Wanted(data));
        RenewEmuRow(toggle.isOn, data, txtIp, normalColor);
        toggle.onValueChanged.AddListener(on =>
        {
            DirectEmuSwitch.SetWanted(data, on);
            RenewEmuRow(on, data, txtIp, normalColor);
        });
    }

    /// <summary>
    /// 選んだ接続先が今と違えば、IP の欄に次の接続先を色を変えて出す（F5 で反映）
    /// </summary>
    private static void RenewEmuRow(bool wanted, PostgresSettingDirect data, TextMeshProUGUI txtIp, Color normalColor)
    {
        if (txtIp == null)
        {
            return;
        }
        if (wanted != data.isEmulator)
        {
            txtIp.text = $"F5: {DirectEmuSwitch.Address(data, wanted)}";
            txtIp.color = PendingColor;
        }
        else
        {
            txtIp.text = $"{data.IpAddress}:{data.PortNo}";
            txtIp.color = normalColor;
        }
    }

    /// <summary>
    /// 初期化処理
    /// </summary>
    private void Initialize()
    {
        // キャンパス削除
        foreach (var direct in directComInfos)
        {
            Destroy(direct);
        }
        directComInfos.Clear();

        // 直接通信
        var index = 0;
        foreach (var protocol in globalSetting.GetComponents<ComProtocolBase>().Where(d => d.IsDirect))
        {
            if (protocol.IsDirect)
            {
                var directComInfo = Instantiate(directComContentsBase);
                directComInfo.transform.parent = directComContents.transform;
                directComInfo.transform.localPosition = new Vector3(0, - 30 * index, 0);
                directComInfo.SetActive(true);
                protocol.SetDirectCanvas(directComInfo);
                SetupEmuToggle(directComInfo, protocol);
                directComInfos.Add(directComInfo);
                index++;
            }
        }
        // キャンバス表示更新
        comRowCount = directComInfos.Count;
        if (directComInfos.Count > 0)
        {
            directComContents.GetComponent<RectTransform>().sizeDelta = new Vector2(PanelWidth, 30 * directComInfos.Count);
        }

        // 応答時間はロードし直したら数え直す（ユニットが作り直されるため）
        ResponseStats.Clear();
        responseContents.anchoredPosition = new Vector2(0f, -(60 + 30 * comRowCount));
        responseShownVersion = -1;
        responseShownRows = -1;
        RenewResponse();
    }

    /// <summary>
    /// 更新処理
    /// </summary>
    protected override void Update()
    {
        base.Update();
        // 表示は間引く（通信スレッドから毎周期足されるため）
        responseRefreshTimer += Time.unscaledDeltaTime;
        if (responseRefreshTimer >= 0.5f)
        {
            responseRefreshTimer = 0f;
            RenewResponse();
        }
    }

    /// <summary>
    /// 応答時間の表を書き直す（集計が変わった時だけ）。行数が変わったらパネルの大きさも合わせる
    /// </summary>
    private void RenewResponse()
    {
        if (ResponseStats.Version == responseShownVersion)
        {
            return;
        }
        responseShownVersion = ResponseStats.Version;
        var list = ResponseStats.Snapshot(out var totalCount, out var totalLate);
        // ≥ はフォント（静的アトラス）に無いかもしれないので使わない
        txtResponseSummary.text = $"Late ({ResponseStats.LateThresholdMs:0}ms+) {totalLate} / {totalCount}";
        txtResponseSummary.color = totalLate > 0 ? LateColor : KmxUiStyle.Text;
        txtResponseToggle.text = responseOpen ? "Hide" : "Show";

        // 閉じている時は見出しの行だけ（表の行は書かない）
        if (!responseOpen)
        {
            ApplyResponseSize(0);
            return;
        }

        // 計測が無い間は1行で案内する（外部通信の開始IOで動くユニットだけ測る）
        var rows = Mathf.Max(1, Mathf.Min(list.Count, ResponseMaxRows));
        for (int r = 0; r < ResponseMaxRows; r++)
        {
            var cells = responseRows[r];
            var visible = r < rows;
            for (int c = 0; c < cells.Length; c++)
            {
                cells[c].gameObject.SetActive(visible);
            }
            if (!visible)
            {
                continue;
            }
            if (list.Count == 0)
            {
                cells[0].text = "No data (measured when a start IO arrives)";
                cells[0].overflowMode = TextOverflowModes.Overflow;
                cells[0].color = KmxUiStyle.Text;
                for (int c = 1; c < cells.Length; c++)
                {
                    cells[c].text = "";
                }
                continue;
            }
            var e = list[r];
            var late = e.maxLateMs >= ResponseStats.LateThresholdMs;
            cells[0].overflowMode = TextOverflowModes.Ellipsis;
            cells[0].text = $"{e.unit} ({e.end})";
            cells[1].text = e.expectedMs.ToString("0");
            cells[2].text = e.lastMs.ToString("0");
            cells[3].text = e.maxLateMs.ToString("+0;-0;0");
            cells[4].text = $"{e.lateCount}/{e.count}";
            foreach (var cell in cells)
            {
                cell.color = late ? LateColor : KmxUiStyle.Text;
            }
        }

        ApplyResponseSize(rows);
    }

    /// <summary>
    /// 応答時間の欄とパネルの大きさを合わせる。rows は表の行数（0=表を閉じていて見出しの行だけ）。
    /// 変わった時だけ大きさを変える（最小化中は展開時の大きさとして控えるだけ）
    /// </summary>
    private void ApplyResponseSize(int rows)
    {
        if (rows == responseShownRows)
        {
            return;
        }
        responseShownRows = rows;
        var responseHeight = rows == 0 ? RowHeight : RowHeight * (2 + rows);
        responseContents.sizeDelta = new Vector2(PanelWidth, responseHeight);
        responseTable.sizeDelta = new Vector2(PanelWidth, responseHeight);
        SetPanelSize(new Vector2(PanelWidth, 60 + 30 * comRowCount + responseHeight));
    }

    /// <summary>
    /// イベント登録
    /// </summary>
    public override void SetEvents()
    {
        base.SetEvents();
        Initialize();
    }

    /// <summary>
    /// イベント解除
    /// </summary>
    public override void ResetEvents()
    {
        base.ResetEvents();
    }

    #region イベント処理
    #endregion イベント処理
}
