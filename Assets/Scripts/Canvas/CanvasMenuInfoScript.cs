using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using TMPro;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.Video;
using UnityEngine.Windows;

public class CanvasMenuInfoScript : KssBaseScript
{
    // グローバル設定
    private GameObject globalSetting;

#nullable enable
    // カメラ
    private Camera? cameraController = null;
#nullable disable

    // 設定
    private List<UnitSetting> unitSettings = new();

    /// <summary>
    /// キャンバス
    /// </summary>
    private GameObject canvaObj;

    /// <summary>
    /// 各種ボタン
    /// </summary>
    public Button btnSetting;
    public Button btnInner;
    public Button btnDirect;
    public Button btnMotion;
    public Button btnAsm;
    public Button btnSlice;
    public Button btnSysRec;
    public Button btnTimeChart;
    public Button btnRoboPath;   // 経路生成パネル表示（ROS2連携時のみ有効）
    public Button btnAnalysis;   // 調べる道具（干渉チェック・モータの負荷・HMX の書き出し）。Prefab には無く、設定のボタンを複製して作る

    /// <summary>
    /// Analysis のボタンのアイコン（Material Symbols の query_stats）
    /// </summary>
    private const string AnalysisGlyph = "";

    /// <summary>
    /// 設定
    /// </summary>
    private GameObject uiSetting;
    private CanvasMenuSettingScript settingScript;

    /// <summary>
    /// 調べる道具（Analysis）
    /// </summary>
    private GameObject uiAnalysis;
    private CanvasMenuAnalysisScript analysisScript;

#nullable enable
    /// <summary>
    /// 内部タイマー
    /// </summary>
    private GameObject? uiInner;
#nullable disable
    private CanvasMenuTimeScript timeScript;

    /// <summary>
    /// 直接通信
    /// </summary>
    private GameObject uiDirectCom;
    private CanvasMenuDirectComScript directComScript;

    /// <summary>
    /// アセンブリ選択
    /// </summary>
    private GameObject uiAssembly;
    private CanvasMenuAssemblyScript assemblyScript;

    /// <summary>
    /// 動作ユニット情報
    /// </summary>
    private GameObject uiActUnitInfo;
    private CanvasMenuActUnitScript actUnitScript;

    /// <summary>
    /// 断面表示選択
    /// </summary>
    private GameObject uiSlice;
    private CanvasMenuSliceScript sliceScript;

    /// <summary>
    /// システムレコーダ表示選択
    /// </summary>
    private GameObject uiSysRec;
    private CanvasMenuSysRecScript sysRecScript;

    /// <summary>
    /// タイムチャート表示選択
    /// </summary>
    private GameObject uiTimeChart;
    private CanvasMenuTimeChartScript timeChartScript;

    /// <summary>
    /// 各種表示
    /// </summary>
    private bool visibleSetting = false;
    private bool visibleInner = false;
    private bool visibleDirect = false;
    private bool visibleMotion = false;
    private bool visibleAsm = false;
    private bool visibleSlice = false;
    private bool visibleSysRec = false;
    private bool visibleTimeChart = false;
    private bool visibleRoboPath = false;
    private bool visibleAnalysis = false;

    /// <summary>
    /// 軸表示用
    /// </summary>
    private GameObject axis;
    private LineRenderer[] axisLines;   // 軸のLineRendererをキャッシュ（毎フレームのGetComponentsInChildren回避）
    private bool isAxisVisible = true;

    #region 初期化処理
    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Awake()
    {
        base.Awake();
        // メニューバーの上にパネルを重ねないよう、自動配置で避ける対象にする
        KmxPanelLayout.Register((RectTransform)transform);

        // 設定
        globalSetting = GameObject.FindObjectsByType<GameObject>(FindObjectsSortMode.None).Where(d => d.name == "GlobalSetting").ToList()[0];

        //　各種ボタン
        btnSetting = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnSetting");
        btnInner = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnTime");
        btnDirect = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnCom");
        btnMotion = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnMotion");
        btnAsm = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnAsm");
        btnSlice = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnSlice");
        btnSysRec = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnSysRec");
        btnTimeChart = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnTimeChart");
        btnRoboPath = GetComponentsInChildren<Button>().ToList().Find(d => d.name == "BtnRoboPath");
        btnAnalysis = CreateAnalysisButton();
    }

    /// <summary>
    /// Analysis のボタンを作る（設定のボタンを複製し、直接通信のボタンのすぐ右に置く。並びはメニューバーの横並びの決まりで決まる）
    /// </summary>
    private Button CreateAnalysisButton()
    {
        if ((btnSetting == null) || (btnDirect == null))
        {
            return null;
        }
        var obj = Instantiate(btnSetting.gameObject, btnSetting.transform.parent);
        obj.name = "BtnAnalysis";
        obj.transform.SetSiblingIndex(btnDirect.transform.GetSiblingIndex() + 1);
        var btn = obj.GetComponent<Button>();
        btn.onClick.RemoveAllListeners();
        var icon = obj.GetComponentInChildren<TMP_Text>(true);
        if (icon != null)
        {
            icon.text = AnalysisGlyph;
        }
        return btn;
    }

    protected override void OnEnable()
    {
        base.OnEnable();

        // キャンバス作成
        CreateCanvas();

        InputManager.Instance.RegisterKey(Key.A, HandleKey);
        EventManager.Instance.RegisterObjectSelect(OnObjectSelect);
        btnSetting.onClick.AddListener(btnSetting_onClick);
        btnInner.onClick.AddListener(btnInner_onClick);
        btnDirect.onClick.AddListener(btnDirect_onClick);
        btnMotion.onClick.AddListener(btnMotion_onClick);
        btnAsm.onClick.AddListener(btnAsm_onClick);
        btnSlice.onClick.AddListener(btnSlice_onClick);
        btnSysRec.onClick.AddListener(btnSysRec_onClick);
        btnTimeChart.onClick.AddListener(btnTimeChart_onClick);
        if (btnRoboPath != null) { btnRoboPath.onClick.AddListener(btnRoboPath_onClick); }
        if (btnAnalysis != null) { btnAnalysis.onClick.AddListener(btnAnalysis_onClick); }

        // マウスを乗せると、開くパネルの名前を出す（名前はパネルのタイトル。言語の切り替えに合わせる）
        KmxTooltip.Attach(btnSetting.gameObject, () => settingScript != null ? settingScript.Title : "");
        KmxTooltip.Attach(btnInner.gameObject, () => timeScript != null ? timeScript.Title : "");
        KmxTooltip.Attach(btnDirect.gameObject, () => directComScript != null ? directComScript.Title : "");
        KmxTooltip.Attach(btnMotion.gameObject, () => actUnitScript != null ? actUnitScript.Title : "");
        KmxTooltip.Attach(btnAsm.gameObject, () => assemblyScript != null ? assemblyScript.Title : "");
        KmxTooltip.Attach(btnSlice.gameObject, () => sliceScript != null ? sliceScript.Title : "");
        KmxTooltip.Attach(btnSysRec.gameObject, () => sysRecScript != null ? sysRecScript.Title : "");
        KmxTooltip.Attach(btnTimeChart.gameObject, () => timeChartScript != null ? timeChartScript.Title : "");
        if (btnRoboPath != null)
        {
            KmxTooltip.Attach(btnRoboPath.gameObject, () => Lang.T("経路計画"));
        }
        if (btnAnalysis != null)
        {
            KmxTooltip.Attach(btnAnalysis.gameObject, () => analysisScript != null ? analysisScript.Title : "");
        }
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        InputManager.Instance.UnregisterKey(Key.A, HandleKey);
        EventManager.Instance.UnregisterObjectSelect(OnObjectSelect);
        btnSetting.onClick.RemoveAllListeners();
        btnInner.onClick.RemoveAllListeners();
        btnDirect.onClick.RemoveAllListeners();
        btnMotion.onClick.RemoveAllListeners();
        btnAsm.onClick.RemoveAllListeners();
        btnSlice.onClick.RemoveAllListeners();
        btnSysRec.onClick.RemoveAllListeners();
        btnTimeChart.onClick.RemoveAllListeners();
        if (btnRoboPath != null) { btnRoboPath.onClick.RemoveAllListeners(); }
        if (btnAnalysis != null) { btnAnalysis.onClick.RemoveAllListeners(); }
    }

    /// <summary>
    /// 初期化処理
    /// </summary>
    private void Initialize()
    {
        // カメラ表示
        var cameraControllers = FindObjectsByType<Camera>(FindObjectsSortMode.None).ToList();
        if (cameraControllers.Count > 0)
        {
            cameraController = cameraControllers[0];
        }

        // 動作ユニット表示
        settingScript.SetEvents();
        analysisScript?.SetEvents();
        timeScript.SetEvents();
        directComScript.SetEvents();
        actUnitScript.SetEvents(unitSettings);
        assemblyScript.SetEvents(uiActUnitInfo);
        sliceScript.SetEvents();
        sysRecScript.SetEvents();
        timeChartScript.SetEvents();

        // 有効/無効切り替え
        btnInner.interactable = timeScript.IsEnabled;
        btnDirect.interactable = globalSetting.GetComponents<ComProtocolBase>().Where(d => d.IsDirect).Count() > 0;

        uiInner!.SetActive(visibleInner && btnInner.interactable);
        uiDirectCom.SetActive(visibleDirect && btnDirect.interactable);

        btnSysRec.interactable = sysRecScript.IsEnabled;

        // 経路生成ボタンは ROS2 連携（ComRos2PlanPanel あり）のときだけ有効。
        if (btnRoboPath != null)
        {
            btnRoboPath.interactable = globalSetting.GetComponent<ComRos2PlanPanel>() != null;
            // F5 リロードでは ComRos2PlanPanel が破棄・再生成され、前に開いていれば開いた状態で始まる。
            // ボタンの押下状態(黄色)は Update でパネルの実際の表示に合わせる
        }
    }

    /// <summary>
    /// イベントセット
    /// </summary>
    public void SetEvents(List<UnitSetting> unitSettings)
    {
        this.unitSettings = unitSettings;

        Initialize();
    }

    /// <summary>
    /// イベントリセット
    /// </summary>
    public void ResetEvents()
    {
    }
    #endregion 初期化処理

    #region イベント
    /// <summary>
    /// 設定切り替え
    /// </summary>
    private void btnSetting_onClick()
    {
        visibleSetting = !visibleSetting;
        uiSetting.SetActive(visibleSetting);

        SetButtonColor(btnSetting, visibleSetting);
    }

    /// <summary>
    /// 調べる道具（Analysis）の表示切り替え
    /// </summary>
    private void btnAnalysis_onClick()
    {
        if (uiAnalysis == null)
        {
            return;
        }
        visibleAnalysis = !visibleAnalysis;
        uiAnalysis.SetActive(visibleAnalysis);

        SetButtonColor(btnAnalysis, visibleAnalysis);
    }

    /// <summary>
    /// タイマー表示切り替え
    /// </summary>
    private void btnInner_onClick()
    {
        visibleInner = !visibleInner && btnInner.interactable;
        uiInner!.SetActive(visibleInner);

        SetButtonColor(btnInner, visibleInner);
    }

    /// <summary>
    /// 直接通信表示切り替え
    /// </summary>
    private void btnDirect_onClick()
    {
        visibleDirect = !visibleDirect && btnDirect.interactable;
        uiDirectCom.SetActive(visibleDirect);

        SetButtonColor(btnDirect, visibleDirect);
    }

    /// <summary>
    /// ユニット動作表示切り替え
    /// </summary>
    private void btnMotion_onClick()
    {
        visibleMotion = !visibleMotion && btnMotion.interactable;
        uiActUnitInfo.SetActive(visibleMotion);

        SetButtonColor(btnMotion, visibleMotion);
    }

    /// <summary>
    /// ユニット動作表示切り替え
    /// </summary>
    public void btnMotion_Visible(bool visible)
    {
        if (visibleMotion != visible)
        {
            btnMotion_onClick();
        }
    }
    /// <summary>
    /// アセンブリ表示表示切り替え
    /// </summary>
    private void btnAsm_onClick()
    {
        visibleAsm = !visibleAsm && btnAsm.interactable;
        uiAssembly.SetActive(visibleAsm);

        SetButtonColor(btnAsm, visibleAsm);
    }

    /// <summary>
    /// アセンブリ表示切り替え
    /// </summary>
    public void btnAsm_Visible(bool visible)
    {
        if (visibleAsm != visible)
        {
            btnAsm_onClick();
        }
    }

    /// <summary>
    /// アセンブリ表示切り替え
    /// </summary>
    private void btnSlice_onClick()
    {
        visibleSlice = !visibleSlice && btnSlice.interactable;
        uiSlice.SetActive(visibleSlice);

        SetButtonColor(btnSlice, visibleSlice);
    }

    /// <summary>
    /// システムレコーダ表示切り替え
    /// </summary>
    private void btnSysRec_onClick()
    {
        visibleSysRec = !visibleSysRec && btnSysRec.interactable;
        GlobalScript.isSystemRecorder = visibleSysRec;
        uiSysRec.SetActive(visibleSysRec);

        SetButtonColor(btnSysRec, visibleSysRec);
    }

    /// <summary>
    /// タイムチャート表示切り替え
    /// </summary>
    private void btnTimeChart_onClick()
    {
        visibleTimeChart = !visibleTimeChart && btnTimeChart.interactable;
        uiTimeChart.SetActive(visibleTimeChart);

        SetButtonColor(btnTimeChart, visibleTimeChart);
    }

    /// <summary>
    /// 経路生成パネル表示切り替え（ROS2連携時のみ・ComRos2PlanPanel をトグル）
    /// </summary>
    private void btnRoboPath_onClick()
    {
        var panel = globalSetting != null ? globalSetting.GetComponent<ComRos2PlanPanel>() : null;
        if (panel == null)
        {
            return;   // ROS2連携無効時は何もしない（ボタンも非活性）
        }
        visibleRoboPath = !visibleRoboPath;
        panel.SetVisible(visibleRoboPath);
        SetButtonColor(btnRoboPath, visibleRoboPath);
    }

    /// <summary>
    /// キーイベント
    /// </summary>
    /// <param name="key"></param>
    private void HandleKey(Key key, bool value, bool isCtrl, bool isShift)
    {
        if (value)
        {
            if (key == Key.A)
            {
                // A 表示/非表示切り替え
                isAxisVisible = !isAxisVisible;
            }
        }
    }

    /// <summary>
    /// オブジェクト選択
    /// </summary>
    /// <param name="gameObject"></param>
    private void OnObjectSelect(GameObject gameObject)
    {
        assemblyScript.SetAssembly(gameObject);
        GlobalScript.selectedObject = gameObject;
    }
    #endregion イベント

    #region メソッド
    /// <summary>
    /// 更新処理
    /// </summary>
    protected override void Update()
    {
        // 軸更新
        AxisUpdate();
        // パネル側の閉じるボタンで閉じた時に、ボタンの押下状態(黄色)と開閉フラグを合わせる
        SyncClosed(ref visibleSetting, uiSetting, btnSetting);
        SyncClosed(ref visibleAnalysis, uiAnalysis, btnAnalysis);
        SyncClosed(ref visibleInner, uiInner, btnInner);
        SyncClosed(ref visibleDirect, uiDirectCom, btnDirect);
        SyncClosed(ref visibleMotion, uiActUnitInfo, btnMotion);
        SyncClosed(ref visibleAsm, uiAssembly, btnAsm);
        SyncClosed(ref visibleSlice, uiSlice, btnSlice);
        SyncClosed(ref visibleSysRec, uiSysRec, btnSysRec);
        // システムレコーダーは再生中の印も戻す（閉じるボタンで閉じた時に通信・内部処理が止まったままになっていた）
        if (!visibleSysRec && GlobalScript.isSystemRecorder)
        {
            GlobalScript.isSystemRecorder = false;
        }
        SyncClosed(ref visibleTimeChart, uiTimeChart, btnTimeChart);
        if (btnRoboPath != null)
        {
            // ボタンの押下状態を、パネルが実際に開いているかに合わせる
            // （閉じるボタン・Esc で閉じた時、F5 で作り直したパネルが前の状態で開いた時）
            var panel = globalSetting != null ? globalSetting.GetComponent<ComRos2PlanPanel>() : null;
            var open = (panel != null) && panel.IsVisible;
            if (visibleRoboPath != open)
            {
                visibleRoboPath = open;
                SetButtonColor(btnRoboPath, open);
            }
        }
    }

    /// <summary>
    /// 開いているはずのパネルが閉じていたら（パネル側の閉じるボタン等）、開閉フラグとボタンの色を戻す
    /// </summary>
    private void SyncClosed(ref bool visible, GameObject ui, Button button)
    {
        if (visible && (ui != null) && !ui.activeSelf)
        {
            visible = false;
            if (button != null)
            {
                SetButtonColor(button, false);
            }
        }
    }

    /// <summary>
    /// ボタンの色セット
    /// </summary>
    /// <param name="button"></param>
    /// <param name="value"></param>
    private void SetButtonColor(Button button, bool value)
    {
        SetButtonColor(button, value ? Color.yellow : Color.white);
    }

    /// <summary>
    /// ボタンの色セット
    /// </summary>
    /// <param name="button"></param>
    /// <param name="color"></param>
    private void SetButtonColor(Button button, Color color)
    {
        ColorBlock colors = button.colors;
        colors.normalColor = color;
        colors.highlightedColor = color;
        button.colors = colors;
        button.targetGraphic.color = colors.normalColor;
    }

    /// <summary>
    /// キャンバス作成
    /// </summary>
    private void CreateCanvas()
    {
        // キャンバス取得
        var canvasObjs = GameObject.FindObjectsByType<GameObject>(FindObjectsSortMode.None).Where(d => d.name == "Canvas").ToList();
        canvaObj = canvasObjs.Count == 0 ? new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)) : canvasObjs[0];

        // 設定表示
        var setting = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "SettingInfo");
        if (setting.Count > 0)
        {
            if (uiSetting != null)
            {
                Destroy(uiSetting);
            }
            uiSetting = Instantiate(setting[0]);
            uiSetting.transform.SetParent(canvaObj.transform, false);
            settingScript = uiSetting.AddComponent<CanvasMenuSettingScript>();

            // 調べる道具（Analysis）：枠は設定と同じ Prefab。中身は CanvasMenuAnalysisScript が作り直す
            if (uiAnalysis != null)
            {
                Destroy(uiAnalysis);
            }
            uiAnalysis = Instantiate(setting[0]);
            uiAnalysis.name = "AnalysisInfo";
            uiAnalysis.transform.SetParent(canvaObj.transform, false);
            analysisScript = uiAnalysis.AddComponent<CanvasMenuAnalysisScript>();
        }

        // 内部処理
        var inner = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "ComInner");
        if (inner.Count > 0)
        {
            if (uiInner != null)
            {
                Destroy(uiInner);
            }
            uiInner = Instantiate(inner[0]);
            uiInner.transform.SetParent(canvaObj.transform, false);
            timeScript = uiInner.AddComponent<CanvasMenuTimeScript>();
        }

        // 直接通信
        var direct = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "DirectComInfo");
        if (direct.Count > 0)
        {
            if (uiDirectCom != null)
            {
                Destroy(uiDirectCom);
            }
            uiDirectCom = Instantiate(direct[0]);
            uiDirectCom.transform.SetParent(canvaObj.transform, false);
            directComScript = uiDirectCom.AddComponent<CanvasMenuDirectComScript>();
        }

        // 動作確認
        var actUnit = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "ActUnitInfo");
        if (actUnit.Count > 0)
        {
            if (uiActUnitInfo != null)
            {
                Destroy(uiActUnitInfo);
            }
            uiActUnitInfo = Instantiate(actUnit[0]);
            uiActUnitInfo.transform.SetParent(canvaObj.transform, false);
            actUnitScript = uiActUnitInfo.AddComponent<CanvasMenuActUnitScript>();
        }

        // アセンブリ表示
        var asm = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "AssemblySetting");
        if (asm.Count > 0)
        {
            if (uiAssembly != null)
            {
                Destroy(uiAssembly);
            }
            uiAssembly = Instantiate(asm[0]);
            uiAssembly.transform.SetParent(canvaObj.transform, false);
            assemblyScript = uiAssembly.AddComponent<CanvasMenuAssemblyScript>();
        }

        // 断面表示
        var slice = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "SliceSetting");
        if (slice.Count > 0)
        {
            if (uiSlice != null)
            {
                Destroy(uiSlice);
            }
            uiSlice = Instantiate(slice[0]);
            uiSlice.transform.SetParent(canvaObj.transform, false);
            sliceScript = uiSlice.AddComponent<CanvasMenuSliceScript>();
        }

        // システムレコーダ表示
        var sysRec = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "SysRecSetting");
        if (sysRec.Count > 0)
        {
            if (uiSysRec != null)
            {
                Destroy(uiSysRec);
            }
            uiSysRec = Instantiate(sysRec[0]);
            uiSysRec.transform.SetParent(canvaObj.transform, false);
            sysRecScript = uiSysRec.AddComponent<CanvasMenuSysRecScript>();
        }

        // システムレコーダ表示
        var timeChart = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "TimeChartSetting");
        if (timeChart.Count > 0)
        {
            if (uiTimeChart != null)
            {
                Destroy(uiTimeChart);
            }
            uiTimeChart = Instantiate(timeChart[0]);
            uiTimeChart.transform.SetParent(canvaObj.transform, false);
            timeChartScript = uiTimeChart.AddComponent<CanvasMenuTimeChartScript>();
        }
        
        // 各種表示
        uiSetting.SetActive(visibleSetting);
        uiAnalysis?.SetActive(visibleAnalysis);
        uiInner!.SetActive(visibleInner);
        uiDirectCom.SetActive(visibleDirect);
        uiActUnitInfo.SetActive(visibleMotion);
        uiAssembly.SetActive(visibleAsm);
        uiSlice.SetActive(visibleSlice);
        uiSysRec.SetActive(visibleSysRec);
        uiTimeChart.SetActive(visibleTimeChart);
    }

    /// <summary>
    /// アセンブリ選択
    /// </summary>
    public void SetAssemblyObject(GameObject gameObject, bool isSelectOnly = false)
    {
        if (!isSelectOnly)
        {
            assemblyScript.SetAssembly(gameObject);
        }
        GlobalScript.selectedObject = gameObject;
    }

    /// <summary>
    /// 軸作成
    /// </summary>
    /// <param name="dir"></param>
    /// <param name="color"></param>
    private void CreateAxis(GameObject parent, Vector3 dir, Color color)
    {
        var go = new GameObject("Axis_" + color);
        go.transform.parent = transform;

        var lr = go.AddComponent<LineRenderer>();
        lr.startWidth = 0.02f;
        lr.endWidth = 0.02f;
        lr.positionCount = 2;
        lr.useWorldSpace = false;
        lr.SetPosition(0, Vector3.zero);
        lr.SetPosition(1, dir * 0.2f);

        lr.material = new Material(Shader.Find("Sprites/Default"));
        lr.startColor = color;
        lr.endColor = color;
        go.transform.parent = parent.transform;
    }

    /// <summary>
    /// 軸更新処理
    /// </summary>
    private void AxisUpdate()
    {
        if ((axis == null) || axis.IsDestroyed())
        {
            axis = new GameObject("AxisView");
            CreateAxis(axis, Vector3.right, Color.red);
            CreateAxis(axis, Vector3.up, Color.green);
            CreateAxis(axis, Vector3.forward, Color.blue);
            axisLines = axis.GetComponentsInChildren<LineRenderer>();   // 生成時に1回だけ取得しキャッシュ
        }
        if ((GlobalScript.selectedObject == null) || !isAxisVisible)
        {
            if (axis.activeSelf)
            {
                axis.SetActive(false);
            }
        }
        else if (isAxisVisible)
        {
            if (!axis.activeSelf)
            {
                axis.SetActive(true);
            }
            axis.transform.parent = GlobalScript.selectedObject.transform;
            axis.transform.localPosition = Vector3.zero;
            // 軸の向きは親空間に合わせる（動作設定・X/Y/Zキーの手動動作はlocalPosition駆動＝親空間のため、
            // 選択モデル自身の回転で表示すると色と動作方向が一致しない）
            var parentT = GlobalScript.selectedObject.transform.parent;
            axis.transform.rotation = parentT != null ? parentT.rotation : Quaternion.identity;
            // 親のスケール（機械モデルは1/25程度）を打ち消し、軸の長さ・太さをワールド単位に揃える
            var ls = GlobalScript.selectedObject.transform.lossyScale;
            axis.transform.localScale = new Vector3(
                1f / Mathf.Max(Mathf.Abs(ls.x), 1e-6f),
                1f / Mathf.Max(Mathf.Abs(ls.y), 1e-6f),
                1f / Mathf.Max(Mathf.Abs(ls.z), 1e-6f));

            // カメラから選択原点までの距離に応じてサイズを調整（近くで邪魔にならず、遠くで見失わない）
            float dist = Vector3.Distance(axis.transform.position, cameraController.transform.position);
            float t = Mathf.InverseLerp(0.5f, 5f, dist);
            float width = Mathf.Lerp(0.002f, 0.015f, t);
            float length = Mathf.Lerp(0.05f, 0.5f, t);

            // 全軸に適用（キャッシュ済みLineRendererを使用＝毎フレームのGetComponentsInChildren回避）
            if (axisLines != null)
            {
                for (int i = 0; i < axisLines.Length; i++)
                {
                    var lr = axisLines[i];
                    lr.startWidth = width;
                    lr.endWidth = width;
                    lr.SetPosition(1, (i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward)) * length);
                }
            }
        }
    }
    #endregion メソッド
}
