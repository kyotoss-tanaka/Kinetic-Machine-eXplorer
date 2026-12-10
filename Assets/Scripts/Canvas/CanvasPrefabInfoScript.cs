using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 画面の下のプレハブのボタンの列（UNIT・ALL・A0・C0 …）。UNIT は横長の長方形（PrefabHider.MakeUnitButton）。
/// ・各プレハブのボタン：そのプレハブを隠す／出す（Renderer と Collider だけを無効にする。スクリプト・Transform は生かす）
/// ・ALL：各プレハブのボタンを一括で切り替える（1 つでも ON なら全部 OFF、全部 OFF なら全部 ON）。ALL 自身は何も隠さない。全部 ON の時だけ白
/// ・UNIT：押すたびに 3 段で回る（PrefabHider.UnitMode）。
///   常時（初め）：OFF にしたプレハブでも、そこに入るユニット（PrefabObjects の外へ移されたユニットのモデル）は出したまま
///   連動：OFF にしたプレハブのユニットも隠す
///   単独：ユニットだけを出す（ON のプレハブでも、ユニット以外の部品は隠す。出るのは ON のプレハブに入るユニットだけ）
/// ・各プレハブのボタンを右クリック：「この部位だけ」（そのプレハブだけ ON・ほかは OFF）。同じボタンをもう一度右クリックで元に戻す。
///   その間に左クリックや ALL でプレハブの ON/OFF を変えたら、戻す先は捨てる
/// UNIT の段と「この部位だけ」は、読み直し（F5）でも残す
/// </summary>
public class CanvasPrefabInfoScript : KssBaseScript
{
    private class PrefabButtonInfo
    {
        public string name;
        public Button button;
        public TextMeshProUGUI text;
        /// <summary>プレハブ（PrefabObjects の子）。ALL・UNIT は null</summary>
        public GameObject prefab;
        public bool visible;
        public bool all;
        public bool unit;
        /// <summary>このプレハブを隠した時の分</summary>
        public PrefabHider.HideSet groupHide;
        /// <summary>このプレハブに入るユニットを隠した時の分</summary>
        public PrefabHider.HideSet unitHide;
        /// <summary>UNIT「単独」で、このプレハブのユニット以外の部品を隠した時の分（プレハブの OFF とは別の理由として数える）</summary>
        public PrefabHider.HideSet onlyHide;
    }

    // プレハブ
    private GameObject allPrefab;

    /// <summary>
    /// ボタンのひな形
    /// </summary>
    private Button btnPrefab;

    /// <summary>
    /// プレハブ
    /// </summary>
    private List<GameObject> prefabs = new();

    /// <summary>
    /// 各種ボタン
    /// </summary>
    private List<PrefabButtonInfo> btnPrefabs = new();

    /// <summary>
    /// UNIT の段（常時・連動・単独）。読み直し（F5）でも残す
    /// </summary>
    private PrefabHider.UnitMode unitMode = PrefabHider.UnitMode.Keep;

    /// <summary>
    /// 「この部位だけ」にしたプレハブのボタンの名前（していなければ null）。読み直し（F5）でも残す
    /// </summary>
    private string soloName = null;

    /// <summary>
    /// 「この部位だけ」にする前の ON/OFF（ボタンの名前 → ON）。もう一度右クリックした時に戻す
    /// </summary>
    private Dictionary<string, bool> soloSaved = null;

    /// <summary>UNIT と ALL の間の空き</summary>
    private const string UnitGapName = "UnitGap";

    #region 初期化処理
    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Awake()
    {
        base.Awake();
        // Prefab バーの上にパネルを重ねないよう、自動配置で避ける対象にする
        KmxPanelLayout.Register((RectTransform)transform);
    }

    /// <summary>
    /// 初期化処理
    /// </summary>
    private void Initialize()
    {
        // 設定
        allPrefab = GameObject.FindObjectsByType<GameObject>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(d => d.name == "PrefabObjects").ToList()[0];
        btnPrefab = GetComponentsInChildren<Button>(true).ToList().Find(d => d.name == "BtnPrefab");

        // イベント削除
        foreach (var btn in GetComponentsInChildren<Button>())
        {
            btn.onClick.RemoveAllListeners();
            Destroy(btn.gameObject);
        }
        var prvPrefabs = new List<PrefabButtonInfo>();
        prvPrefabs.AddRange(btnPrefabs);
        btnPrefabs.Clear();
        // 前に隠した物をいったん戻す（読み直しでプレハブを使い回した時に、隠したままにならないように）。
        // 作り直されて無くなった物は、数えから外す
        foreach (var prv in prvPrefabs)
        {
            PrefabHider.Show(prv.groupHide);
            PrefabHider.Show(prv.unitHide);
            PrefabHider.Show(prv.onlyHide);
            prv.groupHide = null;
            prv.unitHide = null;
            prv.onlyHide = null;
        }
        PrefabHider.Purge();

        // プレハブ取得
        prefabs.Clear();
        for (var i = 0; i < allPrefab.transform.childCount; i++)
        {
            prefabs.Add(allPrefab.transform.GetChild(i).gameObject);
        }

        //　各種ボタン作成（UNIT・ALL・各プレハブの順）
        var unitButton = CreateButton(null, true);
        var allButton = CreateButton(null, false);
        var dctName = new Dictionary<string, List<PrefabButtonInfo>>();
        foreach (var prefab in prefabs)
        {
            var info = CreateButton(prefab, false);
            if (info == null)
            {
                continue;
            }
            if (!dctName.ContainsKey(info.name))
            {
                dctName.Add(info.name, new());
            }
            dctName[info.name].Add(info);
        }
        // 同一名称チェック
        foreach (var info in dctName.Where(d => d.Value.Count > 1).ToList())
        {
            for (var i = 0; i < info.Value.Count; i++)
            {
                var name = info.Key + "-" + (i + 1);
                info.Value[i].name = name;
                info.Value[i].text.text = name;
            }
        }
        dctName.Clear();
        // UNIT は横長で 1 行。文字の大きさは隣の部位ボタン（名前の短い物）と同じ
        var sample = btnPrefabs.Where(d => d.prefab != null).OrderBy(d => d.name.Length).FirstOrDefault() ?? allButton;
        PrefabHider.MakeUnitButton(unitButton.button, unitButton.text, sample?.text);
        // UNIT と ALL の間を空ける（並びの Layout は間が 0 なので、空きの物を 1 つ挟む。読み直しで増えないよう前の物は消す）
        var oldGap = transform.Find(UnitGapName);
        if (oldGap != null)
        {
            Destroy(oldGap.gameObject);
        }
        var gap = new GameObject(UnitGapName, typeof(RectTransform));
        var gapRect = (RectTransform)gap.transform;
        gapRect.SetParent(transform, false);
        var unitRect = (RectTransform)unitButton.button.transform;
        gapRect.anchorMin = unitRect.anchorMin;
        gapRect.anchorMax = unitRect.anchorMax;
        gapRect.pivot = unitRect.pivot;
        gapRect.sizeDelta = new Vector2(PrefabHider.UnitInset(unitRect.rect.height) * 2f, unitRect.rect.height);
        gapRect.SetSiblingIndex(unitRect.GetSiblingIndex() + 1);

        // 前回の状態復帰（プレハブの ON/OFF。UNIT の段と「この部位だけ」は欄に残っている）
        foreach (var prv in prvPrefabs.Where(d => (d.prefab != null) && !d.visible))
        {
            var info = btnPrefabs.Find(d => (d.prefab != null) && (d.name == prv.name));
            if (info != null)
            {
                info.visible = false;
            }
        }
        prvPrefabs.Clear();
        // 「この部位だけ」のプレハブが無くなったら、戻す先も捨てる
        if ((soloName != null) && !btnPrefabs.Any(d => (d.prefab != null) && (d.name == soloName)))
        {
            ClearSolo();
        }

        // 右クリック・マウスを乗せた時の説明
        foreach (var info in btnPrefabs)
        {
            var b = info;
            if (b.prefab != null)
            {
                var rc = b.button.gameObject.GetComponent<PrefabButtonRightClick>() ?? b.button.gameObject.AddComponent<PrefabButtonRightClick>();
                rc.onRightClick = () => btnPrefab_onRightClick(b);
            }
            KmxTooltip.Attach(b.button.gameObject, () => Tooltip(b));
        }
        Apply();
    }

    /// <summary>
    /// イベントセット
    /// </summary>
    public void SetEvents()
    {
        Initialize();

        ResetEvents();
        foreach (var btn in btnPrefabs)
        {
            btn.button.onClick.AddListener(() => btnPrefab_onClick(btn));
        }
    }

    /// <summary>
    /// イベントリセット
    /// </summary>
    public void ResetEvents()
    {
        foreach (var btn in btnPrefabs)
        {
            btn.button.onClick.RemoveAllListeners();
        }
    }
    #endregion 初期化処理

    #region イベント
    /// <summary>
    /// ボタンクリックイベント
    /// </summary>
    private void btnPrefab_onClick(PrefabButtonInfo info)
    {
        var groups = btnPrefabs.Where(d => d.prefab != null).ToList();
        if (info.all)
        {
            // 1 つでも ON なら全部 OFF、全部 OFF なら全部 ON
            var on = !groups.Any(d => d.visible);
            groups.ForEach(d => d.visible = on);
            ClearSolo();
        }
        else if (info.unit)
        {
            // UNIT の段を変えても「この部位だけ」は続ける（合わせて、その部位のユニットだけを出せる）
            unitMode = PrefabHider.NextUnitMode(unitMode);
        }
        else
        {
            info.visible = !info.visible;
            ClearSolo();
        }
        Apply();
    }

    /// <summary>
    /// プレハブのボタンの右クリック：「この部位だけ」にする。同じボタンでもう一度なら元に戻す
    /// </summary>
    private void btnPrefab_onRightClick(PrefabButtonInfo info)
    {
        var groups = btnPrefabs.Where(d => d.prefab != null).ToList();
        if ((soloName == info.name) && (soloSaved != null))
        {
            foreach (var g in groups)
            {
                if (soloSaved.TryGetValue(g.name, out var v))
                {
                    g.visible = v;
                }
            }
            ClearSolo();
        }
        else
        {
            // ほかの部位の「この部位だけ」から移る時は、初めの状態を戻す先のまま使う
            soloSaved ??= groups.ToDictionary(d => d.name, d => d.visible);
            soloName = info.name;
            groups.ForEach(d => d.visible = (d == info));
        }
        Apply();
    }

    /// <summary>
    /// 「この部位だけ」を終える（戻す先を捨てる）
    /// </summary>
    private void ClearSolo()
    {
        soloName = null;
        soloSaved = null;
    }
    #endregion イベント

    #region メソッド
    /// <summary>
    /// ボタンの状態のとおりに隠す・出す（隠した物だけを戻す）。ボタンの色も合わせる
    /// </summary>
    private void Apply()
    {
        var groups = btnPrefabs.Where(d => d.prefab != null).ToList();
        Dictionary<GameObject, List<UnitSetting>> unitsOf = null;
        foreach (var g in groups)
        {
            // プレハブ
            if (!g.visible && (g.groupHide == null))
            {
                g.groupHide = PrefabHider.Hide(g.prefab.transform, null);
            }
            else if (g.visible && (g.groupHide != null))
            {
                PrefabHider.Show(g.groupHide);
                g.groupHide = null;
            }
            // そのプレハブに入るユニット（連動・単独）
            var hideUnits = !g.visible && (unitMode != PrefabHider.UnitMode.Keep);
            if (hideUnits && (g.unitHide == null))
            {
                unitsOf ??= PrefabHider.UnitsByPrefab(allPrefab);
                g.unitHide = PrefabHider.HideUnits(unitsOf.TryGetValue(g.prefab, out var units) ? units : new List<UnitSetting>());
            }
            else if (!hideUnits && (g.unitHide != null))
            {
                PrefabHider.Show(g.unitHide);
                g.unitHide = null;
            }
            // 単独：ON のプレハブの、ユニット以外の部品
            var hideOthers = g.visible && (unitMode == PrefabHider.UnitMode.Only);
            if (hideOthers && (g.onlyHide == null))
            {
                g.onlyHide = PrefabHider.HideExceptUnits(g.prefab.transform);
            }
            else if (!hideOthers && (g.onlyHide != null))
            {
                PrefabHider.Show(g.onlyHide);
                g.onlyHide = null;
            }
            SetButtonColor(g.button, g.visible);
        }
        foreach (var b in btnPrefabs.Where(d => d.prefab == null))
        {
            if (b.unit)
            {
                // 段ごとの色（常時＝緑・連動＝黄・単独＝橙）と文字
                PrefabHider.SetUnitButtonColor(b.button, b.text, unitMode);
            }
            else
            {
                SetButtonColor(b.button, groups.All(d => d.visible));
            }
        }
    }

    /// <summary>
    /// マウスを乗せた時の説明
    /// </summary>
    private string Tooltip(PrefabButtonInfo info)
    {
        if (info.all)
        {
            return "全部の部位を出す・隠す（1 つでも出ていれば全部隠す）";
        }
        if (info.unit)
        {
            return $"今：{PrefabHider.UnitModeText(unitMode)}\n押すたびに切り替え\n" + PrefabHider.UnitModeHelp;
        }
        var solo = (soloName == info.name) ? "\n（今「この部位だけ」。もう一度右クリックで元に戻す）" : "";
        return $"{info.prefab.name}\n左クリック：出す・隠す\n右クリック：この部位だけ出す（もう一度右クリックで元に戻す）" + solo;
    }

    /// <summary>
    /// ボタンの色セット
    /// </summary>
    private void SetButtonColor(Button button, bool value)
    {
        SetButtonColor(button, value ? Color.white : new Color(0.6f, 0.6f, 0.6f));
    }

    /// <summary>
    /// ボタンの色セット
    /// </summary>
    private void SetButtonColor(Button button, Color color)
    {
        ColorBlock colors = button.colors;
        colors.normalColor = color;
        colors.highlightedColor = color;
        button.colors = colors;
        button.targetGraphic.color = colors.normalColor;
    }

    /// <summary>
    /// ボタン作成（prefab が null なら ALL か UNIT）
    /// </summary>
    private PrefabButtonInfo CreateButton(GameObject prefab, bool unit)
    {
        var name = unit ? "UNIT" : "ALL";
        if (prefab != null)
        {
            var names = prefab.name.Split('-');
            if (names.Length > 1)
            {
                name = names[1];
            }
            else if ((names.Length == 1) && (names[0].Length >= 2))
            {
                name = names[0].Substring(0, 2);
            }
            else
            {
                return null;
            }
        }
        var btn = Instantiate(btnPrefab);
        btn.transform.SetParent(transform, false);
        btn.gameObject.SetActive(true);
        var text = btn.GetComponentInChildren<TextMeshProUGUI>();
        text.text = name;

        var info = new PrefabButtonInfo
        {
            name = name,
            text = text,
            button = btn,
            prefab = prefab,
            visible = true,
            all = (prefab == null) && !unit,
            unit = unit,
        };

        btnPrefabs.Add(info);
        return info;
    }
    #endregion メソッド
}

/// <summary>
/// プレハブ・ユニットを隠す（Renderer と Collider だけを無効にする）。PC と VR のプレハブのボタンで使う。
/// 同じ Renderer を、プレハブのボタンとユニットのように 2 つの理由で隠した時に、片方を戻しただけで出てこないよう、
/// 隠している理由の数を数え、0 になった時だけ戻す。初めから無効だった物には触らない
/// </summary>
public static class PrefabHider
{
    /// <summary>
    /// UNIT ボタンの段（画面の言葉は「UNIT 常時」「UNIT 連動」「UNIT 単独」）
    /// </summary>
    public enum UnitMode
    {
        /// <summary>常時：OFF にしたプレハブでも、そこに入るユニットは出したまま</summary>
        Keep,
        /// <summary>連動：OFF にしたプレハブのユニットも隠す</summary>
        Linked,
        /// <summary>単独：ユニットだけを出す（ON のプレハブのユニット以外の部品も隠す）</summary>
        Only,
    }

    /// <summary>次の段（常時 → 連動 → 単独 → 常時）</summary>
    public static UnitMode NextUnitMode(UnitMode mode) => mode switch
    {
        UnitMode.Keep => UnitMode.Linked,
        UnitMode.Linked => UnitMode.Only,
        _ => UnitMode.Keep,
    };

    /// <summary>ボタンの文字</summary>
    public static string UnitModeText(UnitMode mode) => mode switch
    {
        UnitMode.Linked => "UNIT 連動",
        UnitMode.Only => "UNIT 単独",
        _ => "UNIT 常時",
    };

    /// <summary>UNIT の段の説明（マウスを乗せた時）</summary>
    public const string UnitModeHelp =
        "常時：Prefab を隠しても、そこのユニットは出したまま\n" +
        "連動：Prefab を隠すと、そこのユニットも隠す\n" +
        "単独：ユニットだけを出す（出している Prefab のユニットだけ）";

    // UNIT の地の色は 3 つとも不透明（VR のほかのボタンは半透明の黄色系なので、それと見分ける）

    /// <summary>常時の緑（KmxUiStyle に緑は無いので、ボタンの青・橙と同じ濃さで決めた）</summary>
    private static readonly Color UnitShowColor = new Color(0.2f, 0.6f, 0.3f, 1f);

    /// <summary>連動の黄（灰だと OFF に見えるため。橙に寄りすぎない黄）</summary>
    private static readonly Color UnitLinkedColor = new Color(0.85f, 0.75f, 0.2f, 1f);

    /// <summary>単独の橙（KmxUiStyle.ButtonActive を不透明にした物）</summary>
    private static readonly Color UnitOnlyColor = new Color(KmxUiStyle.ButtonActive.r, KmxUiStyle.ButtonActive.g, KmxUiStyle.ButtonActive.b, 1f);

    /// <summary>ボタンの地の色：常時＝緑・連動＝黄・単独＝橙</summary>
    public static Color UnitModeColor(UnitMode mode) => mode switch
    {
        UnitMode.Linked => UnitLinkedColor,
        UnitMode.Only => UnitOnlyColor,
        _ => UnitShowColor,
    };

    /// <summary>字の色：緑・橙の上は白、黄の上は濃い灰（白では薄くて読みにくい）</summary>
    public static Color UnitModeTextColor(UnitMode mode) => (mode == UnitMode.Linked) ? new Color(0.12f, 0.12f, 0.12f, 1f) : KmxUiStyle.Text;

    /// <summary>
    /// UNIT ボタンを横長の長方形（角を少しだけ丸める）にし、「UNIT 常時」などを 1 行で、縮めずに出す。
    /// ・ボタンのひな形の文字はアイコンのフォント（MaterialSymbolsRounded）で日本語が無いので、本文のフォント（KmxUiStyle.BodyFont＝NotoSansJP）にする
    /// ・文字の大きさは隣の部位ボタン（sample。自動で大きさを決めている）と同じ。上下の余白を除いた高さに収まらなければ、それに合わせる
    /// ・字の左右・上下に余白を取る（TMP の margin）。幅は 3 段のうち一番長い文字＋左右の余白で固定（押しても変わらない）。高さはそのまま
    /// 戻り値：決めたボタンの幅
    /// </summary>
    public static float MakeUnitButton(Button button, TextMeshProUGUI text, TextMeshProUGUI sample)
    {
        var rt = (RectTransform)button.transform;
        if (text == null)
        {
            return rt.rect.width;
        }
        var body = KmxUiStyle.BodyFont;
        if (body != null)
        {
            text.font = body;
        }
        var size = 0f;
        if (sample != null)
        {
            sample.ForceMeshUpdate();
            size = sample.fontSize;
        }
        if (size <= 0f)
        {
            size = text.fontSize;
        }
        var height = rt.rect.height;
        var padX = Mathf.Round(height * 0.35f);
        // 地（長方形）は帯の上下から UnitInset だけ離す。字の上下の余白は、縮めた地の内側に 2 は残す
        var inset = UnitInset(height);
        var padY = Mathf.Max(Mathf.Round(height * 0.15f), inset + 2f);
        text.enableAutoSizing = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.margin = new Vector4(padX, padY, padX, padY);
        text.fontSize = size;
        var line = text.GetPreferredValues(UnitModeText(UnitMode.Keep)).y;
        var inner = height - padY * 2f;
        if (line > inner)
        {
            text.fontSize = size * inner / line;
        }
        var w = 0f;
        foreach (UnitMode m in Enum.GetValues(typeof(UnitMode)))
        {
            w = Mathf.Max(w, text.GetPreferredValues(UnitModeText(m)).x);
        }
        // 文字の枠はボタンいっぱい（ひな形のまま）から margin を引いた所。幅は文字の幅＋左右の余白
        var width = Mathf.Ceil(w + padX * 2f);
        rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        if (button.targetGraphic is Image img)
        {
            // 地は子の画像にして、上下を inset だけ内側に縮める（並びの高さと押せる範囲はボタンのまま）。
            // ひな形の丸（Knob）の画像は、押せる範囲として残し、見えなくする
            var bg = new GameObject("UnitBack", typeof(RectTransform), typeof(Image));
            var bgRect = (RectTransform)bg.transform;
            bgRect.SetParent(rt, false);
            bgRect.SetAsFirstSibling();   // 字より後ろ
            bgRect.anchorMin = Vector2.zero;
            bgRect.anchorMax = Vector2.one;
            bgRect.offsetMin = new Vector2(0f, inset);
            bgRect.offsetMax = new Vector2(0f, -inset);
            var back = bg.GetComponent<Image>();
            // 角を少しだけ丸めた長方形（9 スライスの丸の画像で、角の半径を約 6px に）
            back.sprite = KmxUiStyle.RoundSprite;
            back.type = Image.Type.Sliced;
            back.pixelsPerUnitMultiplier = KmxUiStyle.RoundBorder / 6f;
            back.raycastTarget = false;
            back.color = img.color;
            img.color = new Color(1f, 1f, 1f, 0f);
            button.targetGraphic = back;
        }
        return width;
    }

    /// <summary>
    /// UNIT の地を帯の上下から離す量（ボタンの高さの 1/8。PC 48 → 6・VR 60 → 8）。ALL との間（UnitGap など）はこの 2 倍
    /// </summary>
    public static float UnitInset(float height) => Mathf.Round(height / 8f);

    /// <summary>
    /// UNIT ボタンの色（地と字）を段に合わせる
    /// </summary>
    public static void SetUnitButtonColor(Button button, TextMeshProUGUI text, UnitMode mode)
    {
        var color = UnitModeColor(mode);
        var colors = button.colors;
        colors.normalColor = color;
        colors.highlightedColor = color;
        colors.selectedColor = color;
        button.colors = colors;
        if (button.targetGraphic != null)
        {
            button.targetGraphic.color = color;
        }
        if (text != null)
        {
            text.color = UnitModeTextColor(mode);
            text.text = UnitModeText(mode);
        }
    }

    /// <summary>
    /// 1 回分の隠した物
    /// </summary>
    public class HideSet
    {
        public List<Renderer> renderers = new();
        public List<Collider> colliders = new();
    }

    private static readonly Dictionary<Renderer, int> rendererCount = new();
    private static readonly Dictionary<Collider, int> colliderCount = new();

    /// <summary>
    /// 無くなった物（読み直しで作り直されたモデル）を数えから外す
    /// </summary>
    public static void Purge()
    {
        foreach (var r in rendererCount.Keys.Where(d => d == null).ToList())
        {
            rendererCount.Remove(r);
        }
        foreach (var c in colliderCount.Keys.Where(d => d == null).ToList())
        {
            colliderCount.Remove(c);
        }
    }

    /// <summary>
    /// root の下を隠す。include が null でなければ、それに合う物だけ。
    /// 経路のスプロケット・経由点で使うモデル（BacketPathOverlay.KeepVisibleModels の下）は残す
    /// </summary>
    public static HideSet Hide(Transform root, Func<Transform, bool> include)
    {
        var set = new HideSet();
        if (root == null)
        {
            return set;
        }
        var keep = BacketPathOverlay.KeepVisibleModels;
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (((include != null) && !include(r.transform)) || IsKeepVisible(r.transform, keep))
            {
                continue;
            }
            rendererCount.TryGetValue(r, out var n);
            if ((n == 0) && !r.enabled)
            {
                // 初めから無効（ほかの仕組みで隠した物など）は触らない
                continue;
            }
            rendererCount[r] = n + 1;
            r.enabled = false;
            set.renderers.Add(r);
        }
        // 見えないモデルが選択に反応しないようコライダも無効化する
        foreach (var c in root.GetComponentsInChildren<Collider>(true))
        {
            if (((include != null) && !include(c.transform)) || IsKeepVisible(c.transform, keep))
            {
                continue;
            }
            colliderCount.TryGetValue(c, out var n);
            if ((n == 0) && !c.enabled)
            {
                continue;
            }
            colliderCount[c] = n + 1;
            c.enabled = false;
            set.colliders.Add(c);
        }
        return set;
    }

    /// <summary>
    /// 隠した物を戻す（ほかの理由でも隠している物は、まだ戻さない）
    /// </summary>
    public static void Show(HideSet set)
    {
        if (set == null)
        {
            return;
        }
        foreach (var r in set.renderers)
        {
            if ((r != null) && rendererCount.TryGetValue(r, out var n))
            {
                if (n <= 1)
                {
                    rendererCount.Remove(r);
                    r.enabled = true;
                }
                else
                {
                    rendererCount[r] = n - 1;
                }
            }
        }
        foreach (var c in set.colliders)
        {
            if ((c != null) && colliderCount.TryGetValue(c, out var n))
            {
                if (n <= 1)
                {
                    colliderCount.Remove(c);
                    c.enabled = true;
                }
                else
                {
                    colliderCount[c] = n - 1;
                }
            }
        }
    }

    /// <summary>
    /// プレハブ（PrefabObjects の子）ごとの、そこに入るユニット。
    /// 当て方：ユニットのモデルのパス（UnitSetting.path。PrefabObjects から見たパスで、一番上がプレハブの名前）の一番上の名前で、
    /// PrefabObjects.transform.Find(名前) と同じ物を引く。読み込み（ParameterLoader）が prefabObj.transform.Find(path) で
    /// ユニットのモデルを探したのと同じ引き方なので、名前の短い表示が同じ（A0-1・A0-2 のように R8790-A0 と R9240-A0）でも、
    /// プレハブの名前そのもので当たり、ユニットのモデルが取られたのと同じプレハブになる。
    /// パスの無いユニット（RoboTimeChart など）はどこにも入れない（隠さない）。
    /// 子ユニット・取付先で別のユニットの下に入った物も、自分のパスの一番上で決める（HideUnits で、ほかのユニットの下は除く）
    /// </summary>
    public static Dictionary<GameObject, List<UnitSetting>> UnitsByPrefab(GameObject allPrefab)
    {
        var map = new Dictionary<GameObject, List<UnitSetting>>();
        if (allPrefab == null)
        {
            return map;
        }
        foreach (var u in GlobalScript.unitSettings ?? new List<UnitSetting>())
        {
            if ((u == null) || (u.unitObject == null) || u.isRoboTimeChart || string.IsNullOrEmpty(u.path))
            {
                continue;
            }
            var top = u.path.Split('/')[0];
            var prefab = allPrefab.transform.Find(top);
            if (prefab == null)
            {
                continue;
            }
            if (!map.TryGetValue(prefab.gameObject, out var list))
            {
                map[prefab.gameObject] = list = new List<UnitSetting>();
            }
            list.Add(u);
        }
        return map;
    }

    /// <summary>
    /// ユニットを隠す。ユニットのオブジェクトの下でも、ほかのユニット（子ユニット・取付先に載ったユニット）の下の物は
    /// そのユニットの持ち物なので除く
    /// </summary>
    public static HideSet HideUnits(List<UnitSetting> units)
    {
        var all = new HideSet();
        var unitRoots = UnitRoots();
        foreach (var u in units)
        {
            if (u.unitObject == null)
            {
                continue;
            }
            var root = u.unitObject.transform;
            var set = Hide(root, t => OwnerUnit(t, unitRoots) == root);
            all.renderers.AddRange(set.renderers);
            all.colliders.AddRange(set.colliders);
        }
        return all;
    }

    /// <summary>
    /// UNIT「単独」：プレハブの下で、ユニットの物でない部品を隠す（プレハブの下に残ったユニットのオブジェクトの下は除く）
    /// </summary>
    public static HideSet HideExceptUnits(Transform prefab)
    {
        var unitRoots = UnitRoots();
        return Hide(prefab, t => OwnerUnit(t, unitRoots) == null);
    }

    /// <summary>
    /// 全ユニットのオブジェクト
    /// </summary>
    private static HashSet<Transform> UnitRoots()
    {
        var unitRoots = new HashSet<Transform>();
        foreach (var u in GlobalScript.unitSettings ?? new List<UnitSetting>())
        {
            if ((u != null) && (u.unitObject != null))
            {
                unitRoots.Add(u.unitObject.transform);
            }
        }
        return unitRoots;
    }

    /// <summary>
    /// 一番近い上のユニットのオブジェクト
    /// </summary>
    private static Transform OwnerUnit(Transform t, HashSet<Transform> unitRoots)
    {
        for (var p = t; p != null; p = p.parent)
        {
            if (unitRoots.Contains(p))
            {
                return p;
            }
        }
        return null;
    }

    /// <summary>
    /// Prefab非表示時にも表示を維持するモデル配下か
    /// </summary>
    private static bool IsKeepVisible(Transform t, HashSet<Transform> keep)
    {
        foreach (var k in keep)
        {
            if ((k != null) && t.IsChildOf(k))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// プレハブのボタンの右クリック（Button の onClick は左クリックだけなので、別に受ける）
/// </summary>
public class PrefabButtonRightClick : MonoBehaviour, IPointerClickHandler
{
    public Action onRightClick;

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Right)
        {
            onRightClick?.Invoke();
        }
    }
}
