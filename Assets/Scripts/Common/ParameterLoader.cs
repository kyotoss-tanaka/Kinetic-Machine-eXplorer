using MongoDB.Driver;
using NUnit.Framework;
using Oculus.Interaction;
using Oculus.Interaction.Surfaces;
using Org.BouncyCastle.Ocsp;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TMPro;
using Unity.IO.LowLevel.Unsafe;
using Unity.VisualScripting;
using UnityEditor;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using XCharts.Runtime;
using static GlobalScript;
using static UnityEngine.UI.CanvasScaler;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;
using ChuckUnitSetting = Kmx.Core.Settings.ChuckUnitSetting<Parameters.UnitSetting>;
using ChuckUnit = Kmx.Core.Settings.ChuckUnit<Parameters.UnitSetting>;

namespace Parameters
{
    /// <summary>
    /// csvに記載されたパラメータテーブルを読込み、UnitSettingリストを作成する。
    /// csvのフォーマット変更に対する柔軟性はなく、項目変更などがある場合は修正を要する
    /// </summary>
    public class ParameterLoader : MonoBehaviour
    {
        [Serializable]
        public class ObjEntry
        {
            public string key;
            public GameObject obj;
        }

        /// <summary>
        /// 動作可能オブジェクト名
        /// </summary>
        private static string movableName = "MovableObject";
        private GameObject globalSetting;
        private GameObject prefabObj;
        private GameObject deviceObj;

        /// <summary>
        /// ワークのテンプレート置き場。
        /// テンプレートは親なしで Instantiate されるためシーンのルートに散らばっていた。
        /// PrefabObjects / PreLoadPrefab / #機番 と同じ粒度でまとめる
        /// </summary>
        private GameObject workObj;
        private GameObject prePrefabObj;

        /// <summary>
        /// ロード中に描画を止めたカメラと、元の cullingMask（ロード完了で戻す）
        /// </summary>
        private readonly List<KeyValuePair<Camera, int>> loadCulledCameras = new();

        /// <summary>
        /// ロード中のフレームレート。描画はカメラ側で止めるので下げなくてよい（下げると yield 1回ごとに長く待つ）
        /// </summary>
        private const int LoadingFrameRate = 60;
        private GameObject mtRoom;
        private List<GameObject> hiddenObjs = new List<GameObject>();
        private List<ObjEntry> movableObjs = new List<ObjEntry>();
        private List<ObjEntry> undefinedUnits = new List<ObjEntry>();
        private List<GameObject> prefabs = new List<GameObject>();
        private List<GameObject> switchPrefabs = new List<GameObject>();
        private List<GameObject> towerPrefabs = new List<GameObject>();
        private List<GameObject> switchModel = new List<GameObject>();
        private List<GameObject> towerModel = new List<GameObject>();
        private List<ObjEntry> works = new List<ObjEntry>();
        private List<PostgresSetting> postgresSettings;
        private List<DataExchangeSetting> dataExSettings;
        private List<UnitSetting> unitSettings;
        private List<UnitActionSetting> actionSettings;
        private List<InnerProcessSetting> innerSettings;
        private List<InternalDeviceSetting> internalDeviceSettings;   // 内部デバイス（仮想I/O）定義
        private List<HiddenUnit> hiddenSettings;
        private List<ChuckUnitSetting> chuckUnitSettings;
        private List<RobotSetting> robotSettings;
        private List<LinearSetting> linearSettings;
        private List<PlanarMotorSetting> pmSettings;
        private List<ConveyerSetting> cvSettings;
        private List<WorkCreateSetting> wkSettings;
        private List<WorkDeleteSetting> wkDeleteSettings;
        private List<WorkTransferSetting> wkTransferSettings;
        private List<WorkModelSetting> wmSettings;
        private List<SensorSetting> sensorSettings;
        private List<SuctionSetting> suctionSettings;
        private List<ShapeSetting> shapeSettings;
        private List<SafetyZoneSetting> safetyZoneSettings;   // DCS安全ゾーン（可視化/読むだけ）
        // DCS安全ゾーンの取得元＝ROS のみ。取得不可なら消去（JSONフォールバックはしない）。
        // topic受信で内容が変わると ZonesUpdated が発火→自動再適用する（最大 poll_sec 秒で反映）。
        private readonly RosSafetyZoneSource rosZoneSource = new RosSafetyZoneSource();
        private List<ExMechSetting> exMechSettings;
        /// <summary>拡張機構の設定の ExMechInfo.json の中の番号（0 から。無ければ -1）。時刻ごとの動きの試験の数字（TimelineTestRecord）が読む</summary>
        internal int RecExMechIndex(ExMechSetting setting) => exMechSettings?.IndexOf(setting) ?? -1;
        private List<BacketSetting> backetSettings;
        private List<PathInfoSetting> pathInfoSettings;
        private List<SwitchSetting> switchSettings;
        private List<SignalTowerSetting> towerSettings;
        private List<LedSetting> ledSettings;
        private List<PrefabSetting> prefabSettings;
        private List<CardboardSetting> cardboardSettings;
        private List<ChangeOverSetting> changeOverSettings;
        private List<DebugSetting> debugSettings;
        private List<ActionTableData> actionTableDatas;
        private UnitSetting innerUnit;

        // シェーダー
        private HashSet<Material> allMaterials = new HashSet<Material>();
        private HashSet<Material> allLineMaterials = new HashSet<Material>();
        private Shader opaqueShader;
        private Shader transparentShader;
        private Shader linesShader;
        private Shader opaqueDanmen;
        private Shader transparentDanmen;

        // スライス用プレーン
        private GameObject slicePlane;

        // パラメータ描画用
        private GameObject canvaObj;

        // メニュー一覧
        private GameObject uiInfoMenu;
        private CanvasMenuInfoScript menuInfoScript;

        private GameObject uiInfoPrefab;
        private CanvasPrefabInfoScript prefabInfoScript;

        // プログレスバー
        private int devMax = 4;
        private GameObject uiProgress;
        private Slider prgSlider;
        private TextMeshProUGUI prgText;
        private TextMeshProUGUI prgText2;

        private bool isLines = false;
        private GlobalScript.ClipInfo clipInfo = new();

        // マルチオブジェクトファクトリー
        MultiObjectFactoryScript multiObjectFactory;

        void Awake()
        {
            // 精神と時の部屋取得
            mtRoom = transform.parent.GetComponentsInChildren<Transform>(true).Where(d => d.name == "精神と時の部屋").First().gameObject;
            GlobalScript.isXRMode = transform.parent.GetComponentsInChildren<Transform>().Where(d => (d.name == "VRSetting") || (d.name == "MRSetting")).FirstOrDefault() != null;
            GlobalScript.isXRPrefab = false;

            // メインプロセス実行
            globalSetting = FindObjectsByType<GameObject>(FindObjectsSortMode.None).Where(d => d.name == "GlobalSetting").ToList()[0];
            globalSetting.AddComponent<MainProcess>();

            // マルチオブジェクトファクトリー作成
            multiObjectFactory =  globalSetting.AddComponent<MultiObjectFactoryScript>();

            CommonFunction.DebugLog($"***** Start Load *****");

            // シェーダーロード
            linesShader = Shader.Find("Shader Graphs/LinesShader");
            opaqueShader = Shader.Find("Shader Graphs/OpaqueShader");
            transparentShader = Shader.Find("Shader Graphs/TransparentShader");
            opaqueDanmen = Shader.Find("Shader Graphs/OpaqueDANMEN");
            transparentDanmen = Shader.Find("Shader Graphs/TransparentDANMEN");

            // スライス用プレーン取得
            slicePlane = FindObjectsByType<GameObject>(FindObjectsSortMode.None).Where(d => d.name == "SlicePlane").ToList()[0];

            isLines = GlobalScript.isLiens;
            clipInfo.isOn = GlobalScript.clipInfo.isOn;
            clipInfo.isRvs = GlobalScript.clipInfo.isRvs;
            clipInfo.mode = GlobalScript.clipInfo.mode;
            clipInfo.x = GlobalScript.clipInfo.x;
            clipInfo.y = GlobalScript.clipInfo.y;
            clipInfo.z = GlobalScript.clipInfo.z;

            // キャンバス生成
            CreateCanvas();

            // ロード開始
            StartCoroutine(LoadParameter());
        }

        private void Update()
        {
            // 線表示更新
            UnityEngine.Profiling.Profiler.BeginSample("PL.RenewLines");
            RenewLines();
            UnityEngine.Profiling.Profiler.EndSample();

            // 断面表示更新
            UnityEngine.Profiling.Profiler.BeginSample("PL.RenewDanmen");
            RenewDanmen();
            UnityEngine.Profiling.Profiler.EndSample();

            // DCS安全ゾーン: topic 停止監視（無配信ならゾーン消去）
            UnityEngine.Profiling.Profiler.BeginSample("PL.RosZoneTick");
            rosZoneSource.Tick();
            UnityEngine.Profiling.Profiler.EndSample();
        }

        private void OnEnable()
        {
            InputManager.Instance.RegisterKey(Key.F5, HandleKey);
            InputManager.Instance.RegisterKey(Key.F12, HandleKey);
            InputManager.Instance.RegisterKey(Key.L, HandleKey);
            InputManager.Instance.RegisterKey(Key.E, HandleKey);
            rosZoneSource.ZonesUpdated += OnRosZonesUpdated;   // topic で DCS変化→自動再適用
        }

        private void OnDisable()
        {
            InputManager.Instance.UnregisterKey(Key.F5, HandleKey);
            InputManager.Instance.UnregisterKey(Key.F12, HandleKey);
            InputManager.Instance.UnregisterKey(Key.L, HandleKey);
            InputManager.Instance.UnregisterKey(Key.E, HandleKey);
            rosZoneSource.ZonesUpdated -= OnRosZonesUpdated;
        }

        /// <summary>ROS topic で DCS が更新されたら（変化時のみ発火）units へ再適用して自動再描画する。</summary>
        private void OnRosZonesUpdated()
        {
            if (!GlobalScript.isLoaded) { return; }   // ロード中は触らない（完了後の次配信で反映）
            ReloadSafetyZones();
        }

        /// <summary>
        /// パラメータロード
        /// </summary>
        /// <returns></returns>
        private IEnumerator LoadParameter(bool isEditMode = false)
        {
            // ロード開始
            GlobalScript.isLoading = true;

            // デバッグ時間開始
            CommonFunction.DebugInfoInit();
            CommonFunction.DebugLog($"***** Load Start *****", true);
            KmxEval.OnLoadStart();   // 測定モードの時だけ時刻とメモリを取る（ふだんは何もしない）
            SetProgress(0, devMax, 0);
            SetProgressLabel("Loading Prefab Files");
            // ロード中は3Dの描画を止める（WebGL/Windows 両方・F5も同様）：重いシーンの毎フレーム描画が
            // 単一スレッドのロード処理とCPUを取り合うため。以前はフレームレートを1fpsに下げて抑えていたが、
            // それだと yield や非同期の完了待ちのたびに約1秒待つことになり、待ちだけで十数秒かかっていた。
            // そこでカメラの描画対象を UI だけにし（ローディング画面は ScreenSpaceOverlay なので影響しない）、
            // フレームレートは下げない。完了後にカメラを戻す。
            {
                BeginLoadCulling();
                QualitySettings.vSyncCount = 0;   // vSync有効だと targetFrameRate が無視される
                Application.targetFrameRate = LoadingFrameRate;
                Debug.Log($"[FrameRate] ロード中 targetFrameRate={Application.targetFrameRate}（3Dの描画は止める：カメラ {loadCulledCameras.Count} 台）");
            }

            // データ削除
            yield return null; // 1フレーム待
            BacketPathOverlay.Clear();
            WorkAdjustPanel.Clear();
            ConveyorScript.ClearWorkFilterCache();
            CardboardScript.ClearInstances();
            // ワークのテンプレート実体を破棄する。
            // GlobalScript.works（プールの供給元）は ClearDictionary で毎回作り直されるのに、
            // その中身を作る側のこのリストは保持されたままだった。そのためF5では初回ロード時の
            // インスタンスが使われ続け、プレハブやワークモデルを差し替えても反映されない。
            // MultiObjectFactoryScript 側はプールを完全に破棄・再構築しているので、
            // テンプレートも作り直すのが整合する
            foreach (var w in works)
            {
                if (w.obj != null)
                {
                    Destroy(w.obj);
                }
            }
            works.Clear();
            GlobalScript.ClearDictionary();
            yield return null; // 1フレーム待

            // 必要オブジェクト作成
            prefabObj = new GameObject("PrefabObjects");
            deviceObj = new GameObject("DeviceObjects");
            // テンプレートは直前のループで破棄済み。入れ物も作り直して残骸を残さない
            if (workObj != null)
            {
                Destroy(workObj);
            }
            workObj = new GameObject("WorkObjects");
            if (prePrefabObj == null)
            {
                prePrefabObj = new GameObject("PreLoadPrefab");
            }
            {
                // 各種設定ファイルロード
                CommonFunction.DebugLog($"***** Parameter Load *****");

                // Taskを実行
                var task = LoadParameterFiles();
                // 完了するまで待つ
                yield return new WaitUntil(() => task.IsCompleted);
                CommonFunction.DebugLog($"***** Parameter Loaded *****", true);
                KmxEval.Mark("param_loaded");
                if (prefabSettings == null)
                {
                    SetProgressLabel("Parameter Files Not Found");
                    EndLoadCulling();
                    yield break;
                }

                CommonFunction.DebugLog($"***** Load Prefab Model *****", true);
                yield return StartCoroutine(LoadPrefabModel());

                // スイッチモデルロード
                if (switchPrefabs.Count == 0)
                {
                    switchPrefabs = GlobalScript.LoadSwitchModel();
                }
                // シグナルタワーモデルロード
                if (towerPrefabs.Count == 0)
                {
                    towerPrefabs = GlobalScript.LoadSignalTowerModel();
                }
            }
            {
                // 折り返し用データ
                CommonFunction.DebugLog($"***** Set Debug Info *****", true);
                SetDebugComInfo();

                CommonFunction.DebugLog($"***** Set Database *****", true);
                SetDatabaseSetting();

                yield return null; // 1フレーム待

                if (isEditMode)
                {
                    // 編集モード
                    movableObjs.Clear();
                    undefinedUnits.Clear();
                }
                else
                {
                    // 無視オブジェクト更新
                    RenewHiddenObjs();

                    // ワーク作成
                    CreateWork();

                    // 段ボール作成
                    CreateCardboard();

                    // ワークセット
                    foreach (var work in works)
                    {
                        GlobalScript.works[work.key] = work.obj;
                        if (work.obj != null)
                        {
                            // ワールド姿勢は維持する。テンプレートの姿勢は
                            // Instantiate 後の初期配置に効くため、親付けで動かしてはいけない
                            work.obj.transform.SetParent(workObj.transform, true);
                        }
                    }

                    // ユニットにDB設定を保持
                    foreach (var unitSetting in unitSettings)
                    {
                        // ユニット設定にDB情報セット
                        var db = postgresSettings.Find(d => d.No == unitSetting.dbNo);
                        if (db != null)
                        {
                            unitSetting.Database = db.Name;
                        }
                    }
                    // ワークモデル設定の生成タグ：ユニットに属さず、モデルの位置に生成する
                    foreach (var wm in wmSettings)
                    {
                        if (string.IsNullOrEmpty(wm.createTag) || string.IsNullOrEmpty(wm.name))
                        {
                            continue;
                        }
                        if (!GlobalScript.workModels.TryGetValue(wm.name, out var template) || (template == null))
                        {
                            CommonFunction.DebugLog($"ワーク「{wm.name}」の生成タグがありますが、モデルの位置が分かりません（モデルを指定してください）");
                            continue;
                        }
                        var database = unitSettings.Find(d => d.mechId == wm.mechId)?.Database ?? "";
                        multiObjectFactory.SetFixedCreate(database, wm.mechId, wm.name, wm.createTag, template);
                    }
                    // 内部デバイス（仮想I/O）を tagDatas に確保（通信モード非依存・スイッチ⇄タイムチャート内部結線用）。
                    ReserveInternalDevices();
                    // 全オブジェクト名を一度だけ取得（ToList(275k)＋per設定の Find(.name) を回避）
                    var existingNames = new HashSet<string>();
                    foreach (var g in FindObjectsByType<GameObject>(FindObjectsSortMode.None))
                    {
                        existingNames.Add(g.name);
                    }

                    // ユニットオブジェクト先に生成しておく
                    CreateUnitObject();

                    // 存在しないスイッチモデル生成
                    CreateSwitchModel(existingNames);

                    // 存在しないシグナルタワーモデル生成
                    CreateSinalTowerModel(existingNames);

                    // 親モデルに動作スクリプトを付与
                    CommonFunction.DebugLog($"***** Load Units *****", true);
                    // Unit/Organize ループは実処理が軽く、フレーム待ち(yield)が主体。ロード中は描画を止めて
                    // 60fps のままなので、ここでフレームレートを変える必要はない（以前は 1fps→30fps に一時変更していた）
                    // 同期機構＋バケットのユニットはチャック親子付けの対象から外す
                    // （爪は同期元の送り量ミラーで経路上を動かすため親子付け不要。
                    //   親子付けするとモデルが設計位置からスナップされ、経路・爪基準位置がずれる）
                    // 除外前に「同期ユニット→同期元（＋オフセット/倍率/方向）」の対応を控えておく（ミラー駆動の紐づけに使用）
                    var syncBacketMasters = new Dictionary<string, KeyValuePair<string, ChuckUnit>>();
                    foreach (var chuck in chuckUnitSettings)
                    {
                        chuck.children.RemoveAll(c =>
                        {
                            var u = unitSettings.Find(d => (d.mechId == chuck.mechId) && (d.name == c.name));
                            var isSyncBk = (u != null) && u.sync
                                && (backetSettings.Find(b => (b.mechId == u.mechId) && (b.name == u.name)) != null);
                            if (isSyncBk)
                            {
                                syncBacketMasters[$"{chuck.mechId}/{c.name}"] = new KeyValuePair<string, ChuckUnit>(chuck.name, c);
                            }
                            return isSyncBk;
                        });
                    }
                    int ui = -1;
                    foreach (var unitSetting in unitSettings)
                    {
                        ui++;   // 進捗用インデックス（unitSettings.IndexOf の O(N²) を回避）
                        if (prefabs.Count == 0)
                        {
                            continue;
                        }
                        SetProgressLabel($"Loading Unit : {unitSetting.name}");
                        // デバッグ用
                        innerUnit = unitSetting;
                        unitSetting.childrenObject = new List<GameObject>();

                        var gameObjects = new List<GameObject>();
                        if (unitSetting.moveObject != null)
                        {
                            //　子モデルセット
                            foreach (var child in unitSetting.children)
                            {
                                if (child.childObject != null)
                                {
                                    unitSetting.childrenObject.Add(child.childObject);
                                }
                            }
                            // 非表示オブジェクトなら非表示から削除
                            hiddenObjs.Remove(unitSetting.moveObject);
                            // ロボット紐づけ
                            unitSetting.robotSetting = robotSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // リニア紐づけ
                            unitSetting.linearSetting = linearSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // ワーク生成設定紐づけ
                            unitSetting.workSettings = wkSettings.FindAll(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // ワーク削除設定紐づけ
                            unitSetting.workDeleteSettings = wkDeleteSettings.FindAll(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // ワーク受渡設定紐づけ
                            unitSetting.workTransferSettings = wkTransferSettings.FindAll(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // センサ設定紐づけ
                            unitSetting.sensorSettings = sensorSettings.FindAll(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // 吸引設定紐づけ
                            unitSetting.suctionSetting = suctionSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // 物体形状設定紐づけ
                            unitSetting.shapeSetting = shapeSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // DCS安全ゾーン紐づけ＋可視化付与（読むだけ・KMX_ROS2非依存）
                            unitSetting.safetyZoneSetting = safetyZoneSettings?.Find(d => MatchZone(d, unitSetting));
                            AttachSafetyZone(unitSetting);
                            // スイッチ設定紐づけ
                            unitSetting.switchSetting = switchSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // シグナルタワー設定紐づけ
                            unitSetting.towerSetting = towerSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // LED設定紐づけ
                            unitSetting.ledSetting = ledSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // 機構拡張設定紐づけ
                            unitSetting.exMechSetting = exMechSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // バケット設定紐づけ
                            unitSetting.backetSetting = backetSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // 型替え設定紐づけ
                            unitSetting.changeOverSetting = changeOverSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            // チャック設定更新
                            var chuckSetting = chuckUnitSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            if (chuckSetting != null)
                            {
                                foreach (var chuck in chuckSetting.children)
                                {
                                    chuck.setting = unitSettings.Find(d => d.name == chuck.name);
                                }
                            }
                            // 動作設定との紐づけ
                            unitSetting.actionSetting = actionSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                            if (unitSetting.actionSetting != null)
                            {
                                // 動作設定
                                if (unitSetting.actionSetting.isInternal)
                                {
                                    // 内部動作なら
                                    var instance = unitSetting.unitObject.AddComponent<MotionInternal>();
                                    instance.SetUnitSettings(unitSetting, chuckSetting);
                                }
                                else if (unitSetting.actionSetting.isExternal)
                                {
                                    // 外部動作なら
                                    var instance = unitSetting.unitObject.AddComponent<MotionExternal>();
                                    instance.SetUnitSettings(unitSetting, chuckSetting);
                                }
                                else if (unitSetting.actionSetting.isActionTable)
                                {
                                    // 動作テーブルなら
                                    var instance = unitSetting.unitObject.AddComponent<MotionActionTable>();
                                    instance.SetUnitSettings(unitSetting, chuckSetting);
                                }
                                else if (unitSetting.actionSetting.isRobo)
                                {
                                    // 外部ロボットなら(再構築のみ)
                                    var instance = unitSetting.unitObject.AddComponent<AxisMotionBase>();
                                    instance.SetUnitSettings(unitSetting, chuckSetting);
                                    // ロボットタイプ取得
                                    var robo = robotSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                                    if (robo != null)
                                    {
                                        // ロボットタイプ判別
                                        var roboType = GetRobotType(unitSetting);
                                        robo.headUnit = unitSettings.Find(d => d.name == robo.head);
                                        if (robo.isTm)
                                        {
                                            // タイムチャートユニットセット
                                            robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[0]));
                                            robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[1]));
                                            robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[2]));
                                            robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[3]));
                                            robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[4]));
                                            robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[5]));
                                        }
                                        else
                                        {
                                            // 空ユニットセット
                                            robo.tmUnits.Add(null);
                                            robo.tmUnits.Add(null);
                                            robo.tmUnits.Add(null);
                                            robo.tmUnits.Add(null);
                                            robo.tmUnits.Add(null);
                                            robo.tmUnits.Add(null);
                                        }
                                        if (roboType == RobotType.ARM)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<ArmRobot>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.CEILING_ARM)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<CeilingArmRobot>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.MPS2_3AS)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<MPS2_3AS>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.MPS2_4AS)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<MPS2_4AS>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.MPX_PI)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<MPX_PI>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.MPX_R6)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<MPX_R6>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.MPX_R2)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<MPX_R2>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.MPX_R3)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<MPX_R3>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.MPX_R3S)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<MPX_R3S>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.YF03N4)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<YF03N4>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.RS007L)
                                        {
                                            // KAWASAKI RS007L（Kinematics6D 実装）。CRX と同じ流儀でアタッチ。
                                            // ※ 現状 GetRobotType は RS007L を検出しない（Kawasaki モデルの識別子が未登録）ため
                                            //   この分岐は未到達。実モデルが入ったら GetRobotType に検出（子名 Contains）を追加すること。
                                            var rObj = unitSetting.moveObject.AddComponent<RS007L>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.CRX_30iA)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<CRX_30iA>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                        else if (roboType == RobotType.M_20iD25)
                                        {
                                            var rObj = unitSetting.moveObject.AddComponent<M_20iD25>();
                                            rObj.SetParameter(unitSetting, robo);
                                        }
                                    }
                                    else
                                    {
                                        Debug.Log($"エラー：ユニット名(ロボット名)「{unitSetting.name}」の動作設定が存在しません。");
                                    }
                                }
                                else if (unitSetting.actionSetting.isLinear)
                                {
                                    // リニアなら
                                    var instance = unitSetting.unitObject.AddComponent<MotionLinear>();
                                    // チャック設定更新
                                    var linearSetting = linearSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                                    instance.SetUnitSettings(unitSetting, chuckSetting, linearSetting);
                                }
                                else if (unitSetting.actionSetting.isPlanarMotor)
                                {
                                    // 平面リニアなら(再構築のみ)
                                    var instance = unitSetting.unitObject.AddComponent<AxisMotionBase>();
                                    instance.SetUnitSettings(unitSetting, chuckSetting);
                                    var pm = pmSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                                    if (pm != null)
                                    {
                                        pm.moverUnit = unitSettings.Find(d => d.name == pm.mover);
                                        var pmObj = unitSetting.unitObject.AddComponent<Br6DScript>();
                                        pmObj.SetParameter(unitSetting, pm);
                                    }
                                    else
                                    {
                                        Debug.Log($"エラー：ユニット名(平面リニア名)「{unitSetting.name}」の動作設定が存在しません。");
                                    }
                                }
                                else if (unitSetting.actionSetting.isConveyer)
                                {
                                    // コンベアなら(再構築のみ)
                                    var instance = unitSetting.unitObject.AddComponent<AxisMotionBase>();
                                    instance.SetUnitSettings(unitSetting, chuckSetting);
                                    var cv = cvSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                                    if (cv != null)
                                    {
                                        var cvObj = unitSetting.moveObject.AddComponent<ConveyorScript>();
                                        cvObj.SetParameter(unitSetting, cv);
                                        // 速度の元のタイムチャートのユニット（モデル無しで速度だけ作るユニット）
                                        if (!string.IsNullOrEmpty(cv.speedUnit))
                                        {
                                            var src = unitSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == cv.speedUnit));
                                            if (src == null)
                                            {
                                                Debug.LogWarning($"コンベア「{unitSetting.name}」の速度の元「{cv.speedUnit}」のユニットがありません");
                                            }
                                            cvObj.SetSpeedSource(src);
                                        }
                                    }
                                    else
                                    {
                                        Debug.Log($"エラー：ユニット名(ロボット名)「{unitSetting.name}」の動作設定が存在しません。");
                                    }
                                }
                                else if (unitSetting.actionSetting.isChangeOver)
                                {
                                    // 型替え部品なら
                                    var instance = unitSetting.unitObject.AddComponent<MotionChangeOver>();
                                    instance.SetUnitSettings(unitSetting, chuckSetting, unitSetting.changeOverSetting);
                                }
                            }
                            else
                            {
                                // 動作設定なし
                                var isFamiry = unitSettings.Find(d => d.children.Find(x => x.name == unitSetting.name) != null) != null;
                                var isChuck = chuckUnitSettings.Find(d => d.children.Find(x => x.name == unitSetting.name) != null) != null;
                                // 同期機構でバケットを持つユニット（前爪/後爪の共通駆動等）: 同期元の送り量で爪を動かす
                                var isSyncBacket = unitSetting.sync && (unitSetting.backetSetting != null);
                                if (isFamiry ||                                     // 親子関係あり
                                    (!unitSetting.sync && (unitSetting.parent != "")) ||             // ※実質全て？同期ユニットがおかしくなるので有効にするなら対策必要
                                    (unitSetting.shapeSetting != null) ||           // 形状設定あり
                                    (unitSetting.switchSetting != null) ||          // スイッチ設定あり
                                    (unitSetting.towerSetting != null) ||           // シグナルタワー設定あり
                                    (unitSetting.ledSetting != null) ||             // LED設定あり
                                    isSyncBacket ||                                 // 同期機構＋バケット
                                    (unitSetting.isCollision && !isChuck))          // チャック以外の衝突検知あり
                                {
                                    // 構成のみセット
                                    var instance = unitSetting.unitObject.AddComponent<AxisMotionBase>();
                                    if (isSyncBacket)
                                    {
                                        // 同期元を紐づける（チャック除外前に控えた対応表から引く）
                                        // ※SetUnitSettingsより前に行う（同期ユニットは経路ライン等の重複生成をスキップするため）
                                        syncBacketMasters.TryGetValue($"{unitSetting.mechId}/{unitSetting.name}", out var masterInfo);
                                        var master = (masterInfo.Key != null) ? unitSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == masterInfo.Key)) : null;
                                        if (master != null)
                                        {
                                            instance.SetSyncMaster(master, masterInfo.Value);
                                        }
                                        else
                                        {
                                            Debug.Log($"エラー：同期ユニット「{unitSetting.name}」の同期元（チャック親）が見つかりません。");
                                        }
                                    }
                                    instance.SetUnitSettings(unitSetting, chuckSetting);
                                }
                            }
                        }
                        else if(unitSetting.parent != "")
                        {
                            Debug.Log($"エラー：ユニット名「{unitSetting.name}」の親モデル「{unitSetting.parent}」が存在しません。");
                            Destroy(unitSetting.unitObject);
                            //                            EndApplication();
                        }
                        if ((Application.platform == RuntimePlatform.Android) || (Application.platform == RuntimePlatform.IPhonePlayer))
                        {
                            //                        yield return null; // 1フレーム待
                        }
                        // プログレスバー設定
                        if (SetProgress(2, devMax, (float)ui / unitSettings.Count))
                        {
                            yield return null; // 1フレーム待
                        }
                        CommonFunction.DebugLog($"***** {unitSetting.name} Loaded *****", false);
                    }

                    // 取付先モデル指定ユニットの親子付け替え：
                    // 拡張機構（並行リンク等）は個々のモデルだけが動くため、ツリーの親ユニット直下では追従できない。
                    // 取付先モデルが指定されていれば、そのモデルのTransform配下へ移す（ワールド姿勢維持。空=従来通り）
                    foreach (var unitSetting in unitSettings)
                    {
                        if ((unitSetting.attachObject != null) && (unitSetting.unitObject != null))
                        {
                            unitSetting.unitObject.transform.SetParent(unitSetting.attachObject.transform, true);
                            Debug.Log($"ユニット取付: {unitSetting.name} を取付先モデル {unitSetting.attachObject.name} に載せました");
                        }
                    }

                    CommonFunction.DebugLog($"***** Organize Units *****", true);
                    yield return null; // 1フレーム待(下のオブジェクト取得時にNULLにならないようにするために必要)
                    // 使い勝手向上のため動作可能オブジェクトを移動
                    // 全GameObjectを ToList せず単一パスで抽出（275k要素のList二重確保を回避）
                    string movablePrefix = movableName + "_";
                    var allMobableObjs = new List<GameObject>();
                    foreach (var g in FindObjectsByType<GameObject>(FindObjectsSortMode.None))
                    {
                        if (g.name.Contains(movablePrefix))
                        {
                            allMobableObjs.Add(g);
                        }
                    }
                    // 名前順にソート
                    allMobableObjs.Sort((a, b) => a.transform.parent.name.CompareTo(b.transform.parent.name));
                    var moveObjs = new List<GameObject>();
                    for (int mi = 0; mi < allMobableObjs.Count; mi++)   // IndexOf(O(N²)) 回避
                    {
                        var obj = allMobableObjs[mi];
                        if (obj.IsDestroyed())
                        {
                            continue;
                        }
                        // 祖先のいずれかが movable な直下の子を持つなら、このobjは最上流ではない
                        // （元: GetComponentsInChildren(全子孫)+Where+ToList → 早期exitのforeach＋直下の子のみ走査）
                        var selfParent = obj.transform.parent;
                        bool isFind = false;
                        foreach (var p in selfParent.GetComponentsInParent<Transform>())
                        {
                            if (p.parent == null || p == selfParent)
                            {
                                continue;   // ルート/自分の親は除外（元の Where(parent!=null)+Remove(self) と等価）
                            }
                            foreach (var d in p.GetComponentsInChildren<Transform>())
                            {
                                if (d.parent == p && d.name.Contains(movablePrefix))
                                {
                                    isFind = true;
                                    break;
                                }
                            }
                            if (isFind)
                            {
                                break;
                            }
                        }
                        if (!isFind)
                        {
                            moveObjs.Add(obj);   // 最上流の動作可能親オブジェクト
                        }
                        SetProgressLabel($"Organize Unit : {obj.transform.parent.name}");
                        if (SetProgress(3, devMax, (float)mi / allMobableObjs.Count))
                        {
                            yield return null; // 1フレーム待
                        }
                    }
                    CommonFunction.DebugLog($"***** Units Organized *****", true);
                    foreach (var m in moveObjs)
                    {
                        var mechId = m.name.Split('_')[1]!;
                        var uo = undefinedUnits.Find(d => d.key == mechId)!.obj;
                        var mo = movableObjs.Find(d => d.key == mechId)!.obj;
                        m.transform.parent.transform.parent = m.transform.parent.gameObject.isStatic ? uo.transform : mo.transform;
                        // 衝突検知は親が持つ
                        var rbs = m.transform.parent.GetComponentsInChildren<Rigidbody>().ToList();
                        if (rbs.Count > 1)
                        {
                            // 2つ以上のRigidbodyが有った場合は親以外のRigidbodyは削除(衝突検知は親で行う)
                            var prb = rbs.Find(d => d.transform.parent == m.transform.parent);
                            if (prb != null)
                            {
                                // 最上流のオブジェクト取得
                                rbs.Remove(prb);
                                var removeRbs = new List<Rigidbody>();
                                foreach (var rb in rbs)
                                {
                                    if (rb.transform.GetComponent<SuctionScript>() == null)
                                    {
                                        // 吸引以外は無視
                                        Destroy(rb);
                                    }
                                }
                            }
                        }
                    }
                    foreach (var m in allMobableObjs)
                    {
                        Destroy(m);
                    }
                    Destroy(deviceObj);

                    // 非表示処理
                    {
                        foreach (var o in hiddenObjs)
                        {
                            if (!o.IsDestroyed())
                            {
                                o.SetActive(false);
                            }
                        }
                    }
                }
                // コライダーセット
                {
                    //  描画エリア取得
                    var renderers = prefabObj.GetComponentsInChildren<Renderer>().ToList();
                    if (renderers.Count > 0)
                    {
                        // 最初のRendererで初期化
                        GlobalScript.clipInfo.bounds = renderers[0].bounds;
                        // 残りのRendererを包含
                        foreach (Renderer rend in renderers)
                        {
                            GlobalScript.clipInfo.bounds.Encapsulate(rend.bounds);
                        }
                    }
                    // BoxCollider作成(プレハブオブジェクトとセンサは反応させない)
                    CreateBoxCollider(renderers, true);

                    // 動作オブジェクト追加
                    renderers = new();
                    foreach (var m in movableObjs)
                    {
                        renderers.AddRange(m.obj.GetComponentsInChildren<Renderer>().ToList());
                    }
                    // BoxCollider作成
                    CreateBoxCollider(renderers, false);
                }

                // デバッグ情報
                if (GlobalScript.buildConfig.isRelease)
                {
                    // 静的バッチングに変更
                    MeshRenderer[] renderers = prefabObj.GetComponentsInChildren<MeshRenderer>();
                    GameObject[] batchTargets = new GameObject[renderers.Length];
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        renderers[i].gameObject.isStatic = true;
                        batchTargets[i] = renderers[i].gameObject;
                        // VRは透明オブジェクトを削除
                        if ((Application.platform == RuntimePlatform.Android) || (Application.platform == RuntimePlatform.IPhonePlayer))// || GlobalScript.isVRPrefab)
                        {
                            // 透明オブジェクトチェック
                            Material material = renderers[i].sharedMaterial;
                            if (material != null)
                            {
                                if (material.HasProperty("_Mode"))
                                {
                                    // _Modeプロパティの値を取得
                                    if (material.GetFloat("_Mode") == 3f)
                                    {
                                        // 透明は非表示
                                        renderers[i].gameObject.SetActive(false);
                                    }
                                }
                                /*
                                else if (material.HasColor("_BaseColor"))
                                {
                                    if (material.GetColor("_BaseColor").a < 1f)
                                    {
                                        // 透明は非表示
                                        renderers[i].gameObject.SetActive(false);
                                    }
                                }
                                */
                            }
                        }
                    }
                    // 静的バッチングを実行（親にまとめてバッチング）※tri数が多くなるのと静的バッチングが実行されないので無効化
                    //                    StaticBatchingUtility.Combine(batchTargets, prefabObj);
                }

                // VRならPrefab非表示にしておく
                if ((Application.platform == RuntimePlatform.Android) || (Application.platform == RuntimePlatform.IPhonePlayer))
                {
                    prefabObj.SetActive(false);
                }
                else
                {
                    // 機械の干渉は KMX.Interference.InterferenceMonitor（1 周を 1 ms ごとに凸包で調べる）に任せる。
                    //   ON/OFF は Use Collision Detection（GlobalScript.isCollision）。ロードが終わると InterferenceMonitor が自分で作り直す。
                    //   以前のメッシュ直読みのチェッカ（MachineInterferenceChecker）と、BoxCollider のトリガで赤くする判定
                    //   （WorkCollisionScript）は使わない（二重の判定・誤検知を防ぐ）
                    var oldChecker = globalSetting.GetComponent<MachineInterferenceChecker>();
                    if (oldChecker != null) { Destroy(oldChecker); }
                    GlobalScript.useMeshInterference = true;
                }
            }
            // 全てのマテリアル更新
            RefreshAllMaterials();

            //　プログレスバー終了
            if (SetProgress(devMax, devMax, 0))
            {
                yield return null; // 1フレーム待
            }

            // イベント登録（メニューで例外が出ても、ロードは最後まで進める。止まるとローディング画面のままになる）
            try
            {
                menuInfoScript.SetEvents(unitSettings);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
            try
            {
                prefabInfoScript.SetEvents();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }

            // 静的ラベルの言語置換（英語設定時のみ動作）
            Lang.TranslateAllTexts();

            GlobalScript.isLoading = false;
            GlobalScript.isLoaded = true;
            // ロード完了後、実行時フレームレートに戻す。WebGLモード(実機 or EditorのWebGLテストトグルON)は
            // WebGlSetting.targetFrameRate(既定15。Pi5 等の非力な端末で描画と3D処理がCPU・GPUを使い切るため)、Quest(XR)は120、それ以外(Windows/通常Editor)は60。
#if UNITY_WEBGL && !UNITY_EDITOR
            bool webglMode = true;
#elif UNITY_EDITOR
            bool webglMode = UnityEditor.EditorPrefs.GetBool("KMX_EditorWebGLMode", false);
#else
            bool webglMode = false;
#endif
            if (webglMode)
            {
                int runFps = (GlobalScript.webGlSetting != null) ? GlobalScript.webGlSetting.targetFrameRate : 15;
                Application.targetFrameRate = runFps > 0 ? runFps : 120;
            }
            else
            {
                // Quest(XR)はVR快適性のため120維持、Windows/通常Editorは60で十分。
                Application.targetFrameRate = GlobalScript.isXRMode ? 120 : 60;
            }
            EndLoadCulling();
            Debug.Log($"[FrameRate] 実行時 targetFrameRate={Application.targetFrameRate} (webglMode={webglMode})");
            CommonFunction.DebugLog($"***** Load Finished *****", true);
            KmxEval.OnLoadFinished();   // 測定モードの時だけ：ここから測る（フレームの上限を外す）
        }

        /// <summary>
        /// ロード中、カメラの描画対象を UI だけにする（重い3Dシーンを毎フレーム描かない）。元の cullingMask は控えておく
        /// </summary>
        private void BeginLoadCulling()
        {
            var uiLayer = LayerMask.NameToLayer("UI");
            var uiMask = uiLayer >= 0 ? (1 << uiLayer) : 0;
            foreach (var cam in Camera.allCameras)
            {
                if ((cam == null) || loadCulledCameras.Exists(d => d.Key == cam))
                {
                    continue;
                }
                // 前のロードが途中で止まった（再生中にスクリプトを読み直したなど）時は、UI だけのまま残っている。
                // それを元の値として控えると、ロードが終わっても 3D が映らなくなるので、全部を映す値に戻す
                var org = cam.cullingMask;
                if (org == uiMask)
                {
                    Debug.LogWarning($"[FrameRate] カメラ {cam.name} が UI だけを映すままだったので、全部を映すように戻します（前のロードが途中で止まった）");
                    org = ~0;
                }
                loadCulledCameras.Add(new KeyValuePair<Camera, int>(cam, org));
                cam.cullingMask = uiMask;
            }
        }

        /// <summary>
        /// ロード中に止めたカメラの描画を元に戻す
        /// </summary>
        private void EndLoadCulling()
        {
            foreach (var kv in loadCulledCameras)
            {
                if (kv.Key != null)
                {
                    kv.Key.cullingMask = kv.Value;
                }
            }
            loadCulledCameras.Clear();
        }

        /// <summary>
        /// 全てのマテリアル更新
        /// </summary>
        private void RefreshAllMaterials()
        {
            if (allMaterials.Count == 0)
            {
                var objs = new List<GameObject>();
                objs.Add(prefabObj);
                objs.AddRange(movableObjs.Where(d => d.obj != null).Select(d => d.obj));
                foreach (var obj in objs)
                {
                    // シェーダーセット
                    foreach (Renderer renderer in obj.transform.GetComponentsInChildren<Renderer>())
                    {
                        if ((renderer.GetComponentInParent<SwitchScript>() != null) || 
                            (renderer.GetComponentInParent<SignalTowerScript>() != null))
                        {
                            // スイッチかシグナルタワーなら光らなくなるので無視
                            continue;
                        }
                        foreach (Material mat in renderer.sharedMaterials)
                        {
                            if (mat != null)
                            {
                                if (mat.name.Contains("Default Line Material"))
                                {
                                    if (!allLineMaterials.Contains(mat))
                                    {
                                        allLineMaterials.Add(mat);
                                    }
                                }
                                else
                                {
                                    if (!allMaterials.Contains(mat))
                                    {
                                        allMaterials.Add(mat);
                                    }
                                }
                            }
                        }
                    }
                }
                foreach (var mat in allMaterials)
                {
                    if (mat.HasProperty("_Surface"))
                    {
                        float surface = mat.GetFloat("_Surface");
                        bool isTransparent = surface > 0.5f;
                        if (isTransparent)
                        {
                            mat.shader = transparentShader;
                        }
                        else
                        {
                            mat.shader = opaqueShader;
                        }
                    }
                    else if (mat.shader.name.Contains("Transparent"))
                    {
                        mat.shader = transparentShader;
                    }
                    else if (mat.shader.name.Contains("Opaque"))
                    {
                        mat.shader = opaqueShader;
                    }
                }
                foreach (var mat in allLineMaterials)
                {
                    mat.shader = linesShader;
                    mat.SetColor("_Color", new Color(0, 0, 0, 1f));
                    mat.SetFloat("_Alpha", GlobalScript.isLiens ? 0.5f : 0f);
                }
            }
        }

        /// <summary>
        /// 動作パラメータのみ更新
        /// </summary>
        /// <returns></returns>
        private IEnumerator LoadActParameter()
        {
            CommonFunction.DebugInfoInit();
            CommonFunction.DebugLog($"***** Load Start *****", true);
            var motions = new List<AxisMotionBase>();
            var works = new List<ObjectScript>();

            // ユニット設定を保持
            var dctUnitSetting = new Dictionary<string, GameObject>();
            foreach (var setting in unitSettings)
            {
                dctUnitSetting.Add(setting.name, setting.unitObject);
            }

            // Taskを実行
            var task = LoadParameterFiles();
            // 完了するまで待つ
            yield return new WaitUntil(() => task.IsCompleted);

            foreach (var obj in movableObjs)
            {
                motions.AddRange(obj.obj.GetComponentsInChildren<AxisMotionBase>().ToList());
                works.AddRange(obj.obj.GetComponentsInChildren<ObjectScript>().ToList());
            }
            foreach (var work in works)
            {
                Destroy(work.gameObject);
            }
            // ユニット設定戻し
            foreach (var unitSetting in unitSettings)
            {
                if (dctUnitSetting.ContainsKey(unitSetting.name))
                {
                    unitSetting.unitObject = dctUnitSetting[unitSetting.name];
                }
            }
            multiObjectFactory.DeleteSetting();

            // 通信設定
            SetDatabaseSetting();
            // 動作テーブルを global へ公開（フルロードは SetDebugComInfo で行うが、部分リロードはそれを呼ばない。
            // これを入れないと下の RenewMoveDir が旧 GlobalScript.actionTableDatas を読み直し、テーブルが更新されない）。
            GlobalScript.actionTableDatas = actionTableDatas;
            // 内部デバイス（仮想I/O）を再確保（部分リロードで com/tagDatas が作り直されるため）。
            ReserveInternalDevices();
            foreach (var unitSetting in unitSettings)
            {
                var motion = motions.Find(d => (d.unitSetting.mechId == unitSetting.mechId) && (d.unitSetting.name == unitSetting.name));
                if (motion != null)
                {
                    // ロボット紐づけ
                    motion.unitSetting.robotSetting = robotSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // リニア紐づけ
                    unitSetting.linearSetting = linearSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // ワーク生成設定紐づけ
                    motion.unitSetting.workSettings = wkSettings.FindAll(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // ワーク削除設定紐づけ
                    motion.unitSetting.workDeleteSettings = wkDeleteSettings.FindAll(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // ワーク受渡設定紐づけ
                    motion.unitSetting.workTransferSettings = wkTransferSettings.FindAll(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // センサ設定紐づけ
                    motion.unitSetting.sensorSettings = sensorSettings.FindAll(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // 吸引設定紐づけ
                    motion.unitSetting.suctionSetting = suctionSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // 物体形状設定紐づけ
                    motion.unitSetting.shapeSetting = shapeSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // DCS安全ゾーン紐づけ＋可視化付与（読むだけ・KMX_ROS2非依存）
                    motion.unitSetting.safetyZoneSetting = safetyZoneSettings?.Find(d => MatchZone(d, motion.unitSetting));
                    AttachSafetyZone(motion.unitSetting);
                    // スイッチ設定紐づけ
                    motion.unitSetting.switchSetting = switchSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // シグナルタワー設定紐づけ
                    motion.unitSetting.towerSetting = towerSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // LED設定紐づけ
                    motion.unitSetting.ledSetting = ledSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // 機構拡張設定紐づけ
                    motion.unitSetting.exMechSetting = exMechSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // バケット設定紐づけ
                    unitSetting.backetSetting = backetSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // 動作設定との紐づけ
                    motion.unitSetting.actionSetting = actionSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    // チャック設定
                    var chuckSetting = chuckUnitSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                    if (chuckSetting != null)
                    {
                        foreach (var chuck in chuckSetting.children)
                        {
                            chuck.setting = unitSettings.Find(d => d.name == chuck.name);
                        }
                    }
                    // 動作設定のみ更新
                    motion.RenewUnitSetting(true);
                    motion.RenewChuckSetting(chuckSetting);
                    motion.RenewMoveDir();

                    // 単軸動作以外かチェック
                    if ((motion.GetType()== typeof(AxisMotionBase)) && (motion.unitSetting.actionSetting != null))
                    {
                        var mobj = motion.unitSetting.moveObject.GetComponent<KinematicsBase>();
                        if (motion != null)
                        {
                            if (motion.unitSetting.actionSetting.isRobo)
                            {
                                // ロボットタイプ取得
                                var robo = robotSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                                if (robo != null)
                                {
                                    robo.headUnit = unitSettings.Find(d => d.name == robo.head);
                                    if (robo.isTm)
                                    {
                                        // タイムチャートユニットセット
                                        robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[0]));
                                        robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[1]));
                                        robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[2]));
                                        robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[3]));
                                        robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[4]));
                                        robo.tmUnits.Add(unitSettings.Find(d => d.name == robo.tmUnitNames[5]));
                                    }
                                    else
                                    {
                                        // 空ユニットセット
                                        robo.tmUnits.Add(null);
                                        robo.tmUnits.Add(null);
                                        robo.tmUnits.Add(null);
                                        robo.tmUnits.Add(null);
                                        robo.tmUnits.Add(null);
                                        robo.tmUnits.Add(null);
                                    }
                                    mobj.SetParameter(motion.unitSetting, robo);
                                }
                            }
                            else if (motion.unitSetting.actionSetting.isPlanarMotor)
                            {
                                var pm = pmSettings.Find(d => (d.mechId == unitSetting.mechId) && (d.name == unitSetting.name));
                                if (pm != null)
                                {
                                    var mover = motions.Find(d => (d.unitSetting.mechId == unitSetting.mechId) && (d.unitSetting.name == pm.mover));
                                    pm.moverUnit = mover.unitSetting;
                                    mobj.SetParameter(motion.unitSetting, pm);
                                }
                            }
                            else if (motion.unitSetting.actionSetting.isConveyer)
                            {
                            }
                        }
                    }
                }
            }
            // メニュー設定（メニューで例外が出ても、ロードは最後まで進める）
            try
            {
                menuInfoScript.SetEvents(unitSettings);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }

            Resources.UnloadUnusedAssets();
            CommonFunction.DebugLog($"***** Load Finished *****", true);

            // 静的ラベルの言語置換（英語設定時のみ動作）
            Lang.TranslateAllTexts();

            // ここでロード完了確定（フルロードの LoadParameter 末尾と同じ扱い）。
            // 部分リロードは isReqLoadEvent で購読側（ComRos2 再init 等）へ再構築を通知する。
            GlobalScript.isLoading = false;
            GlobalScript.isLoaded = true;
            GlobalScript.isReqLoadEvent = true;
        }

        /// <summary>
        /// DCS安全ゾーンを ROS から取得する。取得不可（未接続/無応答/エラー）は空を返す＝**ゾーンを消去**する
        /// （JSONフォールバックはしない）。起動時・F5リロード・「DCS再読込」の3導線が共通で通る唯一の取得口。
        /// </summary>
        private async Task<List<SafetyZoneSetting>> FetchSafetyZonesAsync()
        {
            try { var z = await rosZoneSource.FetchAsync(); if (z != null) { return z; } } catch { }
            return new List<SafetyZoneSetting>();   // ROS取れず → 空＝消去
        }

        /// <summary>
        /// DCS安全ゾーン可視化コンポーネントをロボットunitに付与/更新する（binding直後・冪等）。設定が null なら既存を消す。
        /// SafetyZoneScript は自身で基準Transform を待って描画するので、ここでは設定を渡すだけ。KMX_ROS2 非依存。
        /// </summary>
        private void AttachSafetyZone(UnitSetting u)
        {
            if (u == null || u.moveObject == null) { return; }
            var sz = u.moveObject.GetComponent<SafetyZoneScript>();
            if (u.safetyZoneSetting == null)
            {
                if (sz != null) { sz.SetParameter(null); }   // 設定が消えたらゾーンをクリア（再読込で0件になった等）
                return;
            }
            if (sz == null) { sz = u.moveObject.AddComponent<SafetyZoneScript>(); }
            sz.SetParameter(u.safetyZoneSetting);
        }

        /// <summary>
        /// DCS安全ゾーン設定 d をユニット u に結線してよいか。
        /// JSON運用: mechId+name で一致（mechId は任意）。ROS運用: robot_id を解決した name で一致（mechId 空）。
        /// name/mechId ともに空（ROSで robot_id 未解決＝レジストリ未構築等）は誤結線防止のため結線しない
        /// （その状況は ROS 未接続と重なり JSON が使われるので実害なし）。
        /// </summary>
        private static bool MatchZone(SafetyZoneSetting d, UnitSetting u)
        {
            if (d == null || u == null) { return false; }
            // name/mechId が明示（JSON or robot_id 解決済み）→ 従来一致。
            if (!string.IsNullOrEmpty(d.name) || !string.IsNullOrEmpty(d.mechId))
            {
                bool mechOk = string.IsNullOrEmpty(d.mechId) || (d.mechId == u.mechId);
                bool nameOk = string.IsNullOrEmpty(d.name) || (d.name == u.name);
                return mechOk && nameOk;
            }
            // ROS で robot_id="" 未解決 → DCS対応ロボ（6軸＋base確定）へ結線（単機前提・レジストリ非依存）。
            return IsDcsCapableRobot(u);
        }

        /// <summary>DCS結線対象＝6軸以上かつ基準(base)確定のロボットか（CRX等。3軸の集積ロボは除外）。</summary>
        private static bool IsDcsCapableRobot(UnitSetting u)
        {
            if (u == null || u.moveObject == null) { return false; }
            var t = u.moveObject.GetComponent<IRos2PlanTarget>();
            return t != null && t.JointCount >= 6 && t.GetBaseTransform() != null;
        }

        /// <summary>
        /// 内部デバイス（仮想I/O）を tagDatas に事前確保する（通信モード非依存）。
        /// 内部デバイスは実PLC/DBに無いので、スイッチ書込み(SetTagValue)・タイムチャート読取り(GetTagValue)が
        /// 参照する `tagDatas[Database][mechId][tag]` を作っておかないと、GetTagInfo が null を返し結線されない。
        /// Database は該当 mechId のユニットの dbNo→Postgres.Name から解決（参照駆動）。実comはこのタグを同期しない。
        /// 起動時・Shift+F5(部分リロード)の双方から呼ぶ。冪等（既存タグはスキップ）。
        /// </summary>
        private void ReserveInternalDevices()
        {
            if (internalDeviceSettings == null || internalDeviceSettings.Count == 0
                || unitSettings == null || postgresSettings == null)
            {
                return;
            }
            int n = 0;
            foreach (var dev in internalDeviceSettings)
            {
                if (dev == null || dev.tags == null || dev.tags.Count == 0) { continue; }
                // この内部デバイスの mechId を持つユニットの Database 配下に確保（スイッチ/動作は同一 Database+mechId）。
                foreach (var u in unitSettings)
                {
                    if (u == null || u.mechId != dev.mechId) { continue; }
                    var db = postgresSettings.Find(d => d.No == u.dbNo);
                    if (db == null || string.IsNullOrEmpty(db.Name)) { continue; }
                    foreach (var tag in dev.tags)
                    {
                        if (string.IsNullOrEmpty(tag)) { continue; }
                        if (EnsureInternalTag(db.Name, u.mechId, tag)) { n++; }
                    }
                }
            }
            if (n > 0) { CommonFunction.DebugLog($"[InternalDevice] 内部デバイスを {n} 件確保"); }
        }

        /// <summary>tagDatas[db][mechId][tag] が無ければ TagInfo を確保する。作成したら true。</summary>
        private static bool EnsureInternalTag(string db, string mechId, string tag)
        {
            if (!GlobalScript.tagDatas.ContainsKey(db))
            {
                GlobalScript.tagDatas.Add(db, new Dictionary<string, Dictionary<string, TagInfo>>());
            }
            if (!GlobalScript.tagDatas[db].ContainsKey(mechId))
            {
                GlobalScript.tagDatas[db].Add(mechId, new Dictionary<string, TagInfo>());
            }
            if (!GlobalScript.tagDatas[db][mechId].ContainsKey(tag))
            {
                GlobalScript.tagDatas[db][mechId].Add(tag, ScriptableObject.CreateInstance<TagInfo>());
                return true;
            }
            return false;
        }

        /// <summary>
        /// DCS安全ゾーン(SafetyZoneInfo.json)だけを再読込し、各ロボットへ再反映して再描画する。
        /// 全体リロード(F5)不要の軽量版。ROS計画パネルの「DCS再読込」ボタン用。
        /// （起動時・F5リロード時は LoadParameterFiles 経由で自動的に再受信される）。
        ///
        /// clearIfEmpty=false: 受信が空(未接続/未受信の瞬間)なら既存表示を消さず維持する。
        ///   ★計画時の「必ず受信」呼び出し用。latched topic は同一内容だと再発火しないため、
        ///     一度消すと戻らない → 計画のたびに消える不具合を防ぐ（取れた時だけ更新）。
        /// </summary>
        public async void ReloadSafetyZones(bool clearIfEmpty = true)
        {
            var fetched = await FetchSafetyZonesAsync();
            if ((fetched == null || fetched.Count == 0) && !clearIfEmpty)
            {
                // 受信できなかった → 既存の DCS表示を維持（非破壊）。
                CommonFunction.DebugLog("[SafetyZone] 受信0件（非破壊呼び出し）→ 既存表示を維持");
                return;
            }
            safetyZoneSettings = fetched;
            if (unitSettings == null) { return; }
            int n = 0;
            foreach (var u in unitSettings)
            {
                u.safetyZoneSetting = safetyZoneSettings?.Find(d => MatchZone(d, u));
                if (u.safetyZoneSetting != null) { n++; }
                AttachSafetyZone(u);
            }
            CommonFunction.DebugLog($"[SafetyZone] 再適用: {n} unit へ反映");
        }

        /// <summary>
        /// パラメータリロード
        /// </summary>
        /// <summary>ロード開始時刻（リロードのスタック検知用）</summary>
        private float loadStartTime;

        public void ReloadParameter(bool isEditMode = false)
        {
            // ロード中の例外等でisLoadingが立ちっぱなしになってもF5が効くように、
            // 60秒以上ロード中のままなら固まったとみなして強制リロードを許可する
            if (GlobalScript.isLoading && (Time.realtimeSinceStartup - loadStartTime > 60f))
            {
                Debug.LogWarning("リロード: 前回ロードが60秒以上完了していないため強制リロードします");
                GlobalScript.isLoading = false;
            }
            if (!GlobalScript.isLoading)
            {
                loadStartTime = Time.realtimeSinceStartup;
                GlobalScript.isLoading = true;
                GlobalScript.isLoaded = false;
                CommonFunction.DebugLog($"Start Reload");
                // ★F5リロードでは DCS の latched topic が同一内容だと再発火せず戻らないため、
                //   受信ソースのキャッシュをリセットして再接続後に必ず再購読・再適用させる。
                rosZoneSource.ResetForReload();
                // 情報削除
                DeleteObjects();
                // ロード開始
                StartCoroutine(LoadParameter(isEditMode));
            }
        }

        /// <summary>
        /// 動作パラメータリロード
        /// </summary>
        public void ReloadActParameter()
        {
            if (!GlobalScript.isLoading)
            {
                GlobalScript.isLoading = true;
                GlobalScript.isLoaded = false;
                // 情報削除
                foreach (var obj in globalSetting.GetComponentsInChildren<ComBaseScript>())
                {
                    Destroy(obj);
                }
                // ComHmi も破棄（重複/WS多重接続を防止）
                foreach (var obj in globalSetting.GetComponentsInChildren<ComHmi>())
                {
                    Destroy(obj);
                }
                DestroyRos2Components();   // ComRos2一式を破棄（重複接続・古いDB解決の残留を防止）
                // フラグ確定はコルーチン末尾（LoadActParameter）で行う。ここで立てると
                // ファイル読込(yield待ち)が終わる前に「完了」扱いになり、isReqLoadEvent 購読側が半端データで動く。
                StartCoroutine(LoadActParameter());
            }
        }

        /// <summary>
        /// ComRos2 一式を破棄する（ComBaseScript 非継承のためリロード/削除時に別途破棄が要る）。
        /// 破棄順: 計画UI(PlanPanel) → PathPlanner → 障害物 → ComRos2
        /// （PlanPanel は RequireComponent(PathPlanner) なので依存を後ろから解く）。
        /// </summary>
        private void DestroyRos2Components()
        {
            foreach (var obj in globalSetting.GetComponentsInChildren<ComRos2Launcher>())
            {
                Destroy(obj);
            }
            foreach (var obj in globalSetting.GetComponentsInChildren<ComRos2PlanPanel>())
            {
                Destroy(obj);
            }
            foreach (var obj in globalSetting.GetComponentsInChildren<ComRos2PathPlanner>())
            {
                Destroy(obj);
            }
            foreach (var obj in globalSetting.GetComponentsInChildren<ComRos2Obstacles>())
            {
                Destroy(obj);
            }
            foreach (var obj in globalSetting.GetComponentsInChildren<Ros2PlanTargetRegistry>())
            {
                Destroy(obj);
            }
            foreach (var obj in globalSetting.GetComponentsInChildren<ComRos2>())
            {
                Destroy(obj);
            }
        }

        /// <summary>
        /// オブジェクト削除
        /// </summary>
        private void DeleteObjects()
        {
            foreach (var obj in globalSetting.GetComponentsInChildren<ComBaseScript>())
            {
                Destroy(obj);
            }
            // ComHmi は ComBaseScript 非継承のため別途破棄（リロードでの重複/WS多重接続を防止）
            foreach (var obj in globalSetting.GetComponentsInChildren<ComHmi>())
            {
                Destroy(obj);
            }
            DestroyRos2Components();   // ComRos2一式を破棄（ComBaseScript 非継承・重複接続防止）
            /*
            foreach (var obj in globalSetting.GetComponentsInChildren<Br6DScript>())
            {
                Destroy(obj);
            }
            */
            foreach (var obj in switchModel)
            {
                CommonFunction.DestroyWithMaterials(obj);
            }
            foreach (var obj in towerModel)
            {
                CommonFunction.DestroyWithMaterials(obj);
            }

            CommonFunction.DestroyWithMaterials(prefabObj);
            foreach (var obj in movableObjs)
            {
                CommonFunction.DestroyWithMaterials(obj.obj);
            }
        }

        /// <summary>
        /// パラメータロード
        /// </summary>
        private async Task LoadParameterFiles()
        {
            // 全JSONを並列ロード（WebGLは各 await が HTTP往復＝逐次だと初回が遅い→同時発行でブラウザが並行fetch）。
            // ※非WebGLは同期読込なので実質逐次（害なし）。ファイル間に依存は無いので並列で安全。
            var tPostgres = GlobalScript.LoadListJson<List<PostgresSetting>>("Postgres");
            var tDataEx = GlobalScript.LoadListJson<List<DataExchangeSetting>>("DataExchangeInfo");
            var tUnit = GlobalScript.LoadListJson<List<UnitSetting>>("UnitInfo");
            var tAction = GlobalScript.LoadListJson<List<UnitActionSetting>>("ActionInfo");
            var tInner = GlobalScript.LoadListJson<List<InnerProcessSetting>>("InnerProcess");
            var tInternalDev = GlobalScript.LoadListJson<List<InternalDeviceSetting>>("InternalDevice");
            var tHidden = GlobalScript.LoadListJson<List<HiddenUnit>>("HiddenUnitInfo");
            var tChuck = GlobalScript.LoadListJson<List<ChuckUnitSetting>>("ChuckUnitInfo");
            var tRobot = GlobalScript.LoadListJson<List<RobotSetting>>("RobotInfo");
            var tPm = GlobalScript.LoadListJson<List<PlanarMotorSetting>>("PlanarMotorInfo");
            var tCv = GlobalScript.LoadListJson<List<ConveyerSetting>>("ConveyerInfo");
            var tWk = GlobalScript.LoadListJson<List<WorkCreateSetting>>("WorkCreateInfo");
            var tWkDel = GlobalScript.LoadListJson<List<WorkDeleteSetting>>("WorkDeleteInfo");
            var tWkTrans = GlobalScript.LoadListJson<List<WorkTransferSetting>>("WorkTransferInfo");
            var tWm = GlobalScript.LoadListJson<List<WorkModelSetting>>("WorkModelInfo");
            var tSensor = GlobalScript.LoadListJson<List<SensorSetting>>("SensorInfo");
            var tSuction = GlobalScript.LoadListJson<List<SuctionSetting>>("SuctionInfo");
            var tShape = GlobalScript.LoadListJson<List<ShapeSetting>>("ShapeInfo");
            var tExMech = GlobalScript.LoadListJson<List<ExMechSetting>>("ExMechInfo");
            var tBacket = GlobalScript.LoadListJson<List<BacketSetting>>("BacketInfo");
            var tPathInfo = GlobalScript.LoadListJson<List<PathInfoSetting>>("PathInfo");
            var tLinear = GlobalScript.LoadListJson<List<LinearSetting>>("LinearInfo");
            var tSwitch = GlobalScript.LoadListJson<List<SwitchSetting>>("SwitchInfo");
            var tTower = GlobalScript.LoadListJson<List<SignalTowerSetting>>("SignalTowerInfo");
            var tLed = GlobalScript.LoadListJson<List<LedSetting>>("LedInfo");
            var tPrefab = GlobalScript.LoadListJson<List<PrefabSetting>>("PrefabInfo");
            var tCardboard = GlobalScript.LoadListJson<List<CardboardSetting>>("CardboardInfo");
            var tChangeOver = GlobalScript.LoadListJson<List<ChangeOverSetting>>("ChangeOverInfo");
            var tDebug = GlobalScript.LoadListJson<List<DebugSetting>>("DebugInfo");
            var tBuildConfig = GlobalScript.LoadListJson<BuildConfig>("BuildConfig");
            var tActionTable = GlobalScript.LoadListJson<List<ActionTableData>>("ActionTableInfo");
            var tUseDevice = GlobalScript.LoadListJson<List<UseDeviceData>>("UseDeviceList");
            var tHmx = GlobalScript.LoadListJson<HmxLinkSetting>("HmxLink");
            var tMo = GlobalScript.LoadListJson<List<ManualOpData>>("ManualOpInfo");
            var tTimeChart = GlobalScript.LoadListJson<List<TimeChartData>>("TimeChartDataList");
            var tWebGl = GlobalScript.LoadListJson<WebGlSetting>("WebGlSetting");

            postgresSettings = (List<PostgresSetting>)await tPostgres;
            dataExSettings = (List<DataExchangeSetting>)await tDataEx;
            unitSettings = (List<UnitSetting>)await tUnit;
            // ユニット名→DB/機番 の解決用に公開（ComRos2 等の可搬な連携で使用）。Database は後段(295行付近)で充填。
            GlobalScript.unitSettings = unitSettings;
            actionSettings = (List<UnitActionSetting>)await tAction;
            innerSettings = (List<InnerProcessSetting>)await tInner;
            // InternalDevice.json は新規・任意ファイル。未生成プロジェクトでもロードを壊さないよう、欠損/パース失敗は空扱い。
            try { internalDeviceSettings = (List<InternalDeviceSetting>)await tInternalDev; }
            catch { internalDeviceSettings = new List<InternalDeviceSetting>(); }
            hiddenSettings = (List<HiddenUnit>)await tHidden;
            chuckUnitSettings = (List<ChuckUnitSetting>)await tChuck;
            robotSettings = (List<RobotSetting>)await tRobot;
            pmSettings = (List<PlanarMotorSetting>)await tPm;
            cvSettings = (List<ConveyerSetting>)await tCv;
            wkSettings = (List<WorkCreateSetting>)await tWk;
            wkDeleteSettings = (List<WorkDeleteSetting>)await tWkDel;
            wkTransferSettings = (List<WorkTransferSetting>)await tWkTrans;
            wmSettings = (List<WorkModelSetting>)await tWm;
            sensorSettings = (List<SensorSetting>)await tSensor;
            suctionSettings = (List<SuctionSetting>)await tSuction;
            shapeSettings = (List<ShapeSetting>)await tShape;
            exMechSettings = (List<ExMechSetting>)await tExMech;
            backetSettings = (List<BacketSetting>)await tBacket;
            // PathInfo.json は新規・任意ファイル。未生成プロジェクトでもロードを壊さないよう、欠損/パース失敗は空扱い。
            try { pathInfoSettings = (List<PathInfoSetting>)await tPathInfo; }
            catch { pathInfoSettings = new List<PathInfoSetting>(); }
            if (pathInfoSettings == null)
            {
                pathInfoSettings = new List<PathInfoSetting>();
            }
            linearSettings = (List<LinearSetting>)await tLinear;
            switchSettings = (List<SwitchSetting>)await tSwitch;
            towerSettings = (List<SignalTowerSetting>)await tTower;
            ledSettings = (List<LedSetting>)await tLed;
            prefabSettings = (List<PrefabSetting>)await tPrefab;
            cardboardSettings = (List<CardboardSetting>)await tCardboard;
            // 段ボールのユニットを登録する。テンプレートの生成は親モデルの存在が条件で、
            // 無い場合は実行中にワークが生成されるまで実体が現れないため、設定側で先に押さえる
            CardboardScript.RegisterUnits(cardboardSettings);
            changeOverSettings = (List<ChangeOverSetting>)await tChangeOver;
            debugSettings = (List<DebugSetting>)await tDebug;
            GlobalScript.buildConfig = (BuildConfig)await tBuildConfig;
            // 言語初期化（辞書ロード。UIテキストの置換はロード完了時に行う）
            await Lang.Initialize(GlobalScript.buildConfig != null ? GlobalScript.buildConfig.language : "auto");
            actionTableDatas = (List<ActionTableData>)await tActionTable;
            GlobalScript.useDeviceDatas = (List<UseDeviceData>)await tUseDevice;
            try
            {
                // hmx-link（デジタルツイン）設定。無ければ既定(無効)のまま
                var hmx = await tHmx;
                if (hmx != null)
                {
                    GlobalScript.hmxLink = (HmxLinkSetting)hmx;
                }
            }
            catch { }
            try
            {
                // WebGL 専用設定（フレームレート等）。無ければ既定値のまま。
                var wg = await tWebGl;
                if (wg != null)
                {
                    GlobalScript.webGlSetting = (WebGlSetting)wg;
                }
            }
            catch { }
            // ロボットの定義（KMX に同梱。派生ロボットをコードを直さずに登録するためのもの）
            await RobotDefinitions.LoadAsync();
            // プラットフォームで enabled を上書き。WebGL以外は HmxLink.json の enabled を無視（＝無効）。
#if UNITY_WEBGL && !UNITY_EDITOR
            if (GlobalScript.hmxLink != null) { GlobalScript.hmxLink.enabled = true; }   // 実WebGL=有効
#elif UNITY_EDITOR
            // Editor は WebGLテストトグル(KMX_EditorWebGLMode)に追従。OFF＝WebGL以外なので enabled 無視（無効）。
            if (GlobalScript.hmxLink != null)
            {
                GlobalScript.hmxLink.enabled = UnityEditor.EditorPrefs.GetBool("KMX_EditorWebGLMode", false);
            }
#else
            if (GlobalScript.hmxLink != null) { GlobalScript.hmxLink.enabled = false; }  // Windows/Android=無効
#endif
            try
            {
                // 手動操作(JOG)定義。無ければ空のまま（手動操作なし）
                var mo = await tMo;
                if (mo != null)
                {
                    GlobalScript.manualOps = (List<ManualOpData>)mo;
                }
            }
            catch { }
            // DCS安全ゾーン（可視化・読むだけ）。ROS優先→未対応/失敗なら JSON→空。取得失敗でロードは止めない。
            safetyZoneSettings = await FetchSafetyZonesAsync();
            GlobalScript.timeChartDatas = (List<TimeChartData>)await tTimeChart;
        }

        /// <summary>
        /// ユニット設定をソートする
        /// </summary>
        /// <param name="unitNames"></param>
        /// <param name="unitSettings"></param>
        /// <param name="tmpUnits"></param>
        /// <returns></returns>
        private bool SortUnitSettings(List<string> unitNames, List<UnitSetting> unitSettings, ref List<UnitSetting> tmpUnits)
        {
            foreach (var unitSetting in unitSettings)
            {
                var u = unitSetting.children.FindAll(d => unitNames.Contains(d.name));
                if (u.Count == 0)
                {
                    // 登録可能
                    if (!tmpUnits.Contains(unitSetting))
                    {
                        tmpUnits.Add(unitSetting);
                    }
                }
                else
                {
                    // 子供検索
                    var tmp = new List<UnitSetting>();
                    foreach (var c in u)
                    {
                        var t = this.unitSettings.Find(d => d.name == c.name);
                        if (t != null)
                        {
                            tmp.Add(t);
                        }
                    }
                    SortUnitSettings(unitNames, tmp, ref tmpUnits);
                    // ソートしてから登録可能
                    if (!tmpUnits.Contains(unitSetting))
                    {
                        tmpUnits.Add(unitSetting);
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// グループ内にいるか？
        /// </summary>
        /// <param name="g"></param>
        /// <param name="group"></param>
        /// <returns></returns>
        private bool FindInGroup(List<GameObject> gameObjects, string group, ref GameObject g)
        {
            if ((group == null) || (group == ""))
            {
                if (gameObjects.Count > 0)
                {
                    g = gameObjects[0];
                    return true;
                }
            }
            else if (group[0] == '*')
            {
                group = group.Substring(1);
                g = gameObjects.Find(d => String.Join("\\", CommonFunction.GetScenePath(d).AsEnumerable().Reverse()).Contains(group));
            }
            else
            {
                /*
                foreach (var tmp in gameObjects)
                {
                    var p = tmp.transform.GetComponentsInParent<Transform>().ToList();
                    var t = p.Find(d => d.name == group);
                    if (t != null)
                    {
                        g = tmp;
                        return true;
                    }
                }
                */
                g = gameObjects.Find(d => CommonFunction.GetScenePath(d).Contains(group));
            }
            return g != null;
        }

        /// <summary>
        /// ロボットタイプを取得する
        /// </summary>
        /// <param name="unitSetting"></param>
        /// <returns></returns>
        private RobotType GetRobotType(UnitSetting unitSetting)
        {
            // ロボットの定義（Datas/Robots/RobotModels.json）で判別できればそれを使う
            var def = RobotDefinitions.Resolve(unitSetting);
            if ((def != null) && (def.RobotType != RobotType.UNDEFINED))
            {
                return def.RobotType;
            }
            var children = unitSetting.moveObject.GetComponentsInChildren<Transform>().ToList();
            // パラレルタイプ取得
            return children.Find(d => d.name.Contains("YF03N4_")) != null ? RobotType.YF03N4 :
                   children.Find(d => d.name.Contains("駆動部変則120度")) != null ? RobotType.MPX_PI :
                   children.Find(d => d.name.Contains("MPS2-3AS_")) != null ? RobotType.MPS2_3AS :
                   children.Find(d => d.name.Contains("MPS2-4AS_")) != null ? RobotType.MPS2_4AS : 
                   children.Find(d => d.name.Contains("W0809410-")) != null ? RobotType.MPX_R2 :
                   children.Find(d => d.name.Contains("W0250623-")) != null ? RobotType.MPX_R3 :
                   children.Find(d => d.name.Contains("W0282303-")) != null ? RobotType.MPX_R3S : // 小型
                   children.Find(d => d.name.Contains("W0578936-")) != null ? RobotType.MPX_R6 :
                   children.Find(d => d.name.Contains("W0652706-")) != null ? RobotType.MPX_R6 : // 逆勝手
                   children.Find(d => d.name.Contains("W0334624-")) != null ? RobotType.ARM :
                   children.Find(d => d.name.Contains("W0677866-")) != null ? RobotType.CEILING_ARM :
                   children.Find(d => d.name.Contains("CRX-30IA")) != null ? RobotType.CRX_30iA : 
                   children.Find(d => d.name.Contains("M-20ID25")) != null ? RobotType.M_20iD25 :
                   RobotType.UNDEFINED;
        }

        /// <summary>
        /// キャンバス追加
        /// </summary>
        private void CreateCanvas()
        {
            // キャンバス取得
            var canvasObjs = FindObjectsByType<GameObject>(FindObjectsSortMode.None).Where(d => d.name == "Canvas").ToList();
            canvaObj = canvasObjs.Count == 0 ? new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)) : canvasObjs[0];

            // プログレスバー
            var progress = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "ProgressSetting");
            if (progress.Count > 0)
            {
                uiProgress = Instantiate(progress[0]);
                uiProgress.transform.SetParent(canvaObj.transform, false);
                ((RectTransform)uiProgress.transform).anchoredPosition = new Vector2();
                // コンポネント取得
                prgSlider = uiProgress.GetComponentInChildren<Slider>();
                prgText = uiProgress.GetComponentsInChildren<TextMeshProUGUI>().ToList().Find(d => d.name == "prgText");
                prgText2 = uiProgress.GetComponentsInChildren<TextMeshProUGUI>().ToList().Find(d => d.name == "prgText2");
            }

            // メニュー表示
            var menu = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "InfoMenu");
            if (menu.Count > 0)
            {
                uiInfoMenu = Instantiate(menu[0]);
                uiInfoMenu.transform.SetParent(canvaObj.transform, false);
                menuInfoScript = uiInfoMenu.AddComponent<CanvasMenuInfoScript>();
                uiInfoMenu.AddComponent<WebGlHide>();   // WebGLビルドでは左下メニュー(InfoMenu)を自動非表示
            }

            // Prefab表示
            var prefab = GlobalScript.LoadPrefabObject("Prefabs/Canvas", "InfoPrefab");
            if (prefab.Count > 0)
            {
                uiInfoPrefab = Instantiate(prefab[0]);
                uiInfoPrefab.transform.SetParent(canvaObj.transform, false);
                prefabInfoScript = uiInfoPrefab.AddComponent<CanvasPrefabInfoScript>();
            }
        }

        /// <summary>
        /// プログレスバーセット
        /// </summary>
        /// <param name="value"></param>
        private bool SetProgress(int index, int max, float value)
        {
            if (index == max)
            {
                value = 1f;
            }
            else
            {
                value = (index + value) / max;
            }

            GlobalScript.loadProgress = value;   // ローディング画面(KmxLoadingScreen)へ進捗共有

            uiProgress.SetActive(value < 1);
            if (Math.Abs(prgSlider.value - value) * 100 > 3)
            {
                prgSlider.value = value;
                prgText.text = (value * 100).ToString("0.0") + "%";
                return true;
            }
            return false;
        }

        /// <summary>
        /// プログレスラベルセット 
        /// </summary>
        private void SetProgressLabel(string text)
        {
            prgText2.text = text;
            GlobalScript.loadLabel = text;   // ローディング画面(KmxLoadingScreen)へコメント共有
        }

        /// <summary>
        /// エラー時にUnityを終了させるラッパー
        /// </summary>
        private void EndApplication()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;//ゲームプレイ終了
#else
            Application.Quit();//ゲームプレイ終了
#endif
        }

        /// <summary>
        /// 外部AddressablesからPrefabをロード
        /// </summary>
        private IEnumerator LoadAddressablePrefabs(List<PrefabSetting> prefabSettings, List<GameObject> prefabs)
        {
            // 外部フォルダパスを指定
            string externalPath = "";
            if (Application.isEditor)
            {
                externalPath = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "../../ServerData"));
            }
            else
            {
                externalPath = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "../ServerData"));
            }
            var dirs = Directory.GetDirectories(externalPath);
            foreach (var dir in dirs)
            {
                string catalogPath = Path.GetFullPath(Path.Combine(dir, "catalog.bin"));
                if (!File.Exists(catalogPath))
                {
                    continue;
                }

                // 初期化
                yield return Addressables.InitializeAsync();

                // 外部カタログをロード
                Addressables.ClearResourceLocators();
                var catalogHandle = Addressables.LoadContentCatalogAsync(catalogPath);
                yield return catalogHandle;


                if (catalogHandle.Status != AsyncOperationStatus.Succeeded)
                {
                    Debug.LogError($"Failed to load catalog at {catalogPath}");
                    continue;
                }

                // Prefabラベルを持つアセットを探す
                var locationsHandle = Addressables.LoadResourceLocationsAsync("Prefab", typeof(GameObject));
                yield return locationsHandle;

                if (locationsHandle.Status != AsyncOperationStatus.Succeeded)
                {
                    Debug.LogError("Failed to load resource locations.");
                    continue;
                }

                // 一括ロード（測定モードでプレハブを絞った時だけ、読むプレハブを絞る）
                IList<UnityEngine.ResourceManagement.ResourceLocations.IResourceLocation> locations = locationsHandle.Result;
                if (KmxEval.HasFilter)
                {
                    locations = locations.Where(l => KmxEval.PrefabAllowed(l.PrimaryKey)).ToList();
                }
                KmxEval.SetBundles(dir, locations);
                int index = 0;
                var loadHandle = Addressables.LoadAssetsAsync<GameObject>(
                    locations,
                    obj =>
                    {
                        index++;
                        SetProgress(0, devMax, (float)index / Math.Max(1, locations.Count));
                        if (obj != null)
                        {
                            if (prefabSettings.Find(d => d.name.Contains(obj.name)) != null && KmxEval.PrefabAllowed(obj.name))
                            {
                                prefabs.Add(obj);
                            }
                            SetProgressLabel($"Loaded Prefab: {obj.name}");
//                            Debug.Log($"Loaded: {obj.name}.prefab");
                        }
                        else
                        {
                        }
                    }
                );
                yield return loadHandle;

                if (loadHandle.Status == AsyncOperationStatus.Succeeded)
                {
                    //                Debug.Log($"Loaded {prefabs.Count} prefabs from {dir}");
                }
                else
                {
                    //                Debug.LogError("Failed to load prefabs.");
                }
                locationsHandle.Result.Clear();
            }
        }

        /// <summary>
        /// コライダー作成
        /// </summary>
        /// <param name="root"></param>
        private void CreateBoxCollider(List<Renderer> meshRenderers, bool ignore = false)
        {
            int collisionFlipped = 0;
            var pickLayer = SetupPickLayer();
            int pickAssigned = 0;
            foreach (var mr in meshRenderers)
            {
                // Line / 特殊用途は除外
                if (mr.GetComponent<LineRenderer>() != null)
                    continue;

                // 既にBoxColliderがあるならスキップ
                if (mr.GetComponent<BoxCollider>() != null)
                    continue;

                // 既に親がBoxCollider があるならスキップ
                if (mr.GetComponentInParent<BoxCollider>() != null)
                    continue;

                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null)
                    continue;

                if (!GlobalScript.isXRPrefab)
                {
                    if (mr.GetComponent<Collider>() == null)
                    {
                        if (ignore)
                        {
                            // センサ当たり判定無視スクリプト追加
                            mr.gameObject.AddComponent<IgnoreCollisionScript>();
                        }
                        // ローカル bounds を使用
                        Bounds b = mf.sharedMesh.bounds;
                        var box = mr.gameObject.AddComponent<BoxCollider>();
                        box.center = b.center;
                        box.size = b.size;
                        box.isTrigger = true;
                        // 衝突あり(collision==1)ユニット配下のコライダーは実体化(isTrigger=false)する。
                        // OverlapSphere(QueryTriggerInteraction.Ignore) で拾わせ ROS2 障害物として送るため。
                        // 判定は配下ユニットの AxisMotionBase（collision=1ユニットには付与済）から行う。
                        // ★buildConfig.isCollision には依存させない(true でも障害物検知を維持)。isCollision 単独で効かせる。
                        {
                            var amb = mr.GetComponentInParent<AxisMotionBase>();
                            if (amb != null && amb.IsCollisionUnit)
                            {
                                box.isTrigger = false;
                                collisionFlipped++;
                            }
                        }
                        // クリック選択専用として残った isTrigger コライダーは Pick レイヤへ移す。
                        // Pick は全レイヤと衝突しない設定（SetupPickLayer）なので、ブロードフェーズの
                        // 重なりペア生成とトリガーイベント配送から丸ごと外れる。
                        // ※選択に使う Physics.RaycastAll はレイヤ衝突設定の影響を受けないため機能は不変。
                        // ※isTrigger=false に反転したもの（collision=1ユニット／ROS2障害物）は
                        //   実体として衝突させる必要があるため Default に残す。
                        // ※XRモードはインタラクタ側の挙動を変えないため対象外。
                        if (box.isTrigger && (pickLayer >= 0) && !GlobalScript.isXRMode)
                        {
                            mr.gameObject.layer = pickLayer;
                            pickAssigned++;
                        }
                        if (GlobalScript.isXRMode)
                        {
                            // XRモード時はインタラクタ追加
                            var cs = mr.gameObject.AddComponent<ColliderSurface>();
                            cs.InjectCollider(box);
                            var ray = mr.gameObject.AddComponent<RayInteractable>();
                            ray.InjectSurface(cs);
                        }
                    }
                }
            }
            if (collisionFlipped > 0)
            {
                Debug.Log($"[Collision] collision=1 ユニットの BoxCollider {collisionFlipped}個 を isTrigger=false（ignore={ignore}）");
            }
            if (pickAssigned > 0)
            {
                Debug.Log($"[Collision] クリック選択専用コライダー {pickAssigned}個 を Pick レイヤへ（衝突判定から除外）");
            }
        }

        /// <summary>
        /// Pick レイヤを解決し、全レイヤとの衝突を無効化する。
        /// クリック選択のためだけに付けている大量の isTrigger コライダーが、
        /// 毎サブステップで重なりペア計算とトリガーイベント配送のコストを払っていたため、
        /// 物理シミュレーションから完全に切り離す。
        /// Physics.IgnoreLayerCollision は Layer Collision Matrix と同じ設定を行うもので、
        /// Physics.Raycast 等のシーンクエリには影響しない（＝クリック選択は従来どおり動く）。
        /// </summary>
        /// <returns>Pick レイヤ番号。使用できない場合は -1</returns>
        /// <summary>
        /// Pick レイヤの既定番号（TagManager の User Layer 6）。
        /// 名前解決に失敗したときのフォールバックに使う
        /// </summary>
        private const int PickLayerFallback = 6;

        /// <summary>
        /// 実際に使用しているPickレイヤ番号。使用していない場合は -1。
        /// クリック選択のレイキャストマスクを組むために公開する
        /// </summary>
        public static int PickLayer { get; private set; } = -1;

        private static int SetupPickLayer()
        {
            var layer = LayerMask.NameToLayer("Pick");
            if (layer < 0)
            {
                // TagManager.asset を外部から書き換えても Unity は起動中に再読込しないため、
                // ファイルに 'Pick' があっても名前解決に失敗することがある。
                // レイヤは名前が無くても番号で機能するので、既定番号が空きなら番号で運用する。
                // ※名前解決に失敗したまま黙って性能対策が無効化されるのを防ぐのが目的
                var used = LayerMask.LayerToName(PickLayerFallback);
                if (!string.IsNullOrEmpty(used))
                {
                    Debug.LogWarning($"[Collision] Pick レイヤが未定義で、番号 {PickLayerFallback} は '{used}' が使用中のため衝突除外を行いません");
                    PickLayer = -1;
                    return -1;
                }
                layer = PickLayerFallback;
                Debug.LogWarning($"[Collision] Pick レイヤ名が未解決のため番号 {PickLayerFallback} で動作します"
                    + $"（Project Settings > Tags and Layers の User Layer {PickLayerFallback} に 'Pick' を設定すると解消）");
            }
            for (var i = 0; i < 32; i++)
            {
                Physics.IgnoreLayerCollision(layer, i, true);
            }
            PickLayer = layer;
            return layer;
        }

        #region ロード処理本体
        /// <summary>
        /// プレハブロード
        /// </summary>
        /// <returns></returns>
        private IEnumerator LoadPrefabModel()
        {
            var rootObjects = SceneManager.GetActiveScene().GetRootGameObjects().ToList();
            // 既にprefabがあるかチェック
            if (prefabs.Count == 0)
            {
                foreach (var prefab in prefabSettings)
                {
                    var data = rootObjects.Find(d => (d.name == Path.GetFileNameWithoutExtension(prefab.name)) || (d.name == Path.GetFileNameWithoutExtension(prefab.name) + "_VR"));
                    if (data != null)
                    {
                        GlobalScript.isXRPrefab = data.name.Contains("_VR");
                        if (GlobalScript.isXRPrefab)
                        {
                            data.name = data.name.Replace("_VR", "");
                        }
                        prefabs.Add(data);
                        rootObjects.Remove(data);
                        data.SetActive(false);
                        data.transform.parent = prePrefabObj.transform;
                    }
                }
            }
            if (KmxEval.HasFilter)
            {
                prefabs.RemoveAll(p => !KmxEval.PrefabAllowed(p.name));
            }
            if (prefabs.Count == 0)
            {
                //                    prefabs = GlobalScript.CreateInitialModel();
                KmxEval.SetLoadPath("addressables");
                KmxEval.Mark("read_start");
                yield return StartCoroutine(LoadAddressablePrefabs(prefabSettings, prefabs));
                KmxEval.Mark("read_end");
            }
            else
            {
                KmxEval.SetLoadPath("scene");
            }
            KmxEval.SetSourcePrefabs(prefabs);
            if (prefabs.Count == 0)
            {
                SetProgressLabel("Prefab Files Not Found");
                yield break;
            }
            // 機番ごとの初期位置・回転（プレハブ初期オフセット）
            BuildMechPoses();
            KmxEval.Mark("generate_start");
            foreach (var prefab in prefabs)
            {
                if (prefab.name[0] != '_')
                {
                    var prefabData = rootObjects.Find(d => d.name == prefab.name);
                    if (prefabData == null)
                    {
                        prefabData = Instantiate(prefab);
                        prefabData.SetActive(true);
                        prefabData.name = prefab.name;
                        PlacePrefab(prefabData);
                        prefabData.transform.parent = prefabObj.transform;
                    }
                    else
                    {
                        prefabData.name = prefab.name;
                        PlacePrefab(prefabData);
                        prefabData.transform.parent = prefabObj.transform;
                    }
                }
            }
            KmxEval.Mark("generate_end");
            // 設計パス（prefab内パス）をユニット再構成前に記録する
            // （再構成後のシーンパスはKMXToolのprefabツリーと一致しないため、
            //   アセンブリ表示のダブルクリックコピーはこちらを使う）
            GlobalScript.designPaths.Clear();
            foreach (Transform root in prefabObj.transform)
            {
                RecordDesignPaths(root, root.name);
            }
        }

        /// <summary>
        /// 機番の座標系（回転のある機番だけ）の入れ物
        /// </summary>
        private static GameObject mechFrameRoot;

        /// <summary>
        /// 機番ごとの初期位置・回転を PrefabInfo から作る（機番内の全プレハブ共通。最初に見つかった値を使う）
        /// </summary>
        private void BuildMechPoses()
        {
            GlobalScript.mechPoses.Clear();
            GlobalScript.mechFrames.Clear();
            if (mechFrameRoot != null)
            {
                Destroy(mechFrameRoot);
                mechFrameRoot = null;
            }
            foreach (var ps in prefabSettings)
            {
                if ((ps.mechId == null) || GlobalScript.mechPoses.ContainsKey(ps.mechId))
                {
                    continue;
                }
                var pos = ((ps.pos != null) && (ps.pos.Count >= 3)) ? new Vector3(ps.pos[0], ps.pos[1], ps.pos[2]) : Vector3.zero;
                var rotEuler = ((ps.rot != null) && (ps.rot.Count >= 3)) ? new Vector3(ps.rot[0], ps.rot[1], ps.rot[2]) : Vector3.zero;
                if ((pos == Vector3.zero) && (rotEuler == Vector3.zero))
                {
                    // オフセットなし（従来どおり原点）
                    continue;
                }
                var rot = Quaternion.Euler(rotEuler);
                GlobalScript.mechPoses[ps.mechId] = new Pose(pos, rot);
                if (rotEuler != Vector3.zero)
                {
                    if (mechFrameRoot == null)
                    {
                        mechFrameRoot = new GameObject("MechFrames");
                    }
                    var frame = new GameObject("#Frame_" + ps.mechId);
                    frame.transform.SetParent(mechFrameRoot.transform, false);
                    frame.transform.SetPositionAndRotation(pos, rot);
                    GlobalScript.mechFrames[ps.mechId] = frame.transform;
                }
                Debug.Log($"[プレハブ] 機番 {ps.mechId}: 初期オフセット 位置 ({pos.x * 1000f:0.#}, {pos.y * 1000f:0.#}, {pos.z * 1000f:0.#})mm" +
                          $" 回転 ({rotEuler.x:0.#}, {rotEuler.y:0.#}, {rotEuler.z:0.#})°");
            }
        }

        /// <summary>
        /// プレハブを機番の初期位置・回転に置く（オフセットなしは従来どおり原点。プレハブ自身の回転は残す）
        /// </summary>
        private void PlacePrefab(GameObject prefabData)
        {
            // PrefabInfo の名前はファイル名（拡張子付き）。Addressables の照合と同じく部分一致も許す
            var ps = prefabSettings.Find(d => Path.GetFileNameWithoutExtension(d.name) == prefabData.name)
                  ?? prefabSettings.Find(d => d.name.Contains(prefabData.name));
            var pose = GlobalScript.GetMechPose(ps?.mechId);
            prefabData.transform.SetPositionAndRotation(pose.position, pose.rotation * prefabData.transform.rotation);
        }

        /// <summary>
        /// prefab内の設計パスを再帰的に記録する（\区切り。KMXToolの*パス貼り付け形式に合わせる）
        /// </summary>
        private void RecordDesignPaths(Transform node, string path)
        {
            GlobalScript.designPaths[node.gameObject] = path;
            foreach (Transform child in node)
            {
                RecordDesignPaths(child, path + "\\" + child.name);
            }
        }

        /// <summary>
        /// デバッグ通信情報セット
        /// </summary>
        void SetDebugComInfo()
        {
            GlobalScript.actionTableDatas = actionTableDatas;
            GlobalScript.callbackTags.Clear();
            foreach (var setting in debugSettings)
            {
                var db = postgresSettings.Find(d => d.Name == setting.database);
                if (db != null)
                {
                    var tag = new GlobalScript.CallbackTag();
                    tag.database = setting.database;
                    tag.input = ScriptableObject.CreateInstance<GlobalScript.CbTagInfo>();
                    tag.input.Database = setting.database;
                    tag.input.MechId = setting.mechId;
                    tag.input.Tag = setting.input;
                    tag.output = ScriptableObject.CreateInstance<GlobalScript.CbTagInfo>();
                    tag.output.Database = setting.database;
                    tag.output.MechId = setting.mechId;
                    tag.output.Tag = setting.output;
                    tag.cntIn = ScriptableObject.CreateInstance<GlobalScript.CbTagInfo>();
                    tag.cntIn.Database = setting.database;
                    tag.cntIn.MechId = setting.mechId;
                    tag.cntIn.Tag = setting.inputCnt;
                    tag.cntOut = ScriptableObject.CreateInstance<GlobalScript.CbTagInfo>();
                    tag.cntOut.Database = setting.database;
                    tag.cntOut.MechId = setting.mechId;
                    tag.cntOut.Tag = setting.outputCnt;
                    tag.cycle = ScriptableObject.CreateInstance<TagInfo>();
                    tag.cycle.Database = setting.database;
                    tag.cycle.MechId = setting.mechId;
                    if (db.isInner)
                    {
                        tag.cycle.Tag = setting.cycle == "" ? "_innerCycle" : setting.cycle;
                    }
                    else
                    {
                        tag.cycle.Tag = setting.cycle == "" ? "" : setting.cycle;
                    }
                    GlobalScript.callbackTags.Add(tag);
                }
            }
        }

        /// <summary>
        /// データベース設定
        /// </summary>
        private void SetDatabaseSetting()
        {
            // ROS2 連携: トグル(Editor)/define(ビルド)が ON なら ComRos2 を自動アタッチ。
            //   Standalone のみ実通信（ComRos2 が WebGL/Android では自身を無効化）。
            //   タグは Ros2Info.json 駆動。DB/機番はユニット名から実行時解決される（可搬）。
            bool useRos2 = false;
#if UNITY_EDITOR
            // Editor は開発用トグル(EditorPrefs)で判定（dev利便性）。
            useRos2 = UnityEditor.EditorPrefs.GetBool("KMX_UseRos2", false);
#elif KMX_ROS2
            // ビルド(Standalone)は Ros2Info.json の enabled で最終ゲート。
            // 顧客/デモ用ビルド（Ros2Info.json 無し or enabled:false）では ROS 接続を一切行わない。
            try
            {
                var ros2Cfg = GlobalScript.LoadJson<ComRos2.Ros2Setting>("Ros2Info") as ComRos2.Ros2Setting;
                useRos2 = ros2Cfg != null && ros2Cfg.enabled;
            }
            catch
            {
                useRos2 = false;   // Ros2Info.json が無ければ無効
            }
#endif
            // ROS2 は WSL 上で動かす（接続先がこの PC の時）。WSL に ROS2 用のディストロが無い PC では、ROS 連携を無効にする。
            // （ROS の入っていない PC で ON のまま起動すると、パラメータ読み込み完了の時点で固まると報告があった）
            if (useRos2)
            {
                ComRos2.Ros2Setting ros2Check = null;
                try
                {
                    ros2Check = GlobalScript.LoadJson<ComRos2.Ros2Setting>("Ros2Info") as ComRos2.Ros2Setting;
                }
                catch
                {
                    ros2Check = null;
                }
                var rosIp = (ros2Check != null) && !string.IsNullOrEmpty(ros2Check.ip) ? ros2Check.ip.Trim() : "127.0.0.1";
                var isLocal = (rosIp == "127.0.0.1") || (rosIp == "::1") || string.Equals(rosIp, "localhost", StringComparison.OrdinalIgnoreCase);
                if (isLocal)
                {
                    var distro = ros2Check != null ? ros2Check.wslDistro : "";
                    if (ComRos2Launcher.IsWslDistroInstalled(distro, out var wslDetail))
                    {
                        Debug.Log($"[ROS2] ROS 連携を有効にします（{wslDetail}）");
                    }
                    else
                    {
                        useRos2 = false;
                        Debug.LogWarning($"[ROS2] この PC には ROS2（WSL）が無いため、ROS 連携を無効にします（{wslDetail}）");
                    }
                }
                else
                {
                    Debug.Log($"[ROS2] 接続先が別の PC（{rosIp}）のため、WSL の確認はしません");
                }
            }
            // 実機とROSで関節値の規約が異なる場合の場合分け用に公開（例: CRX-30iA arm3）。
            GlobalScript.useRos2 = useRos2;
            if (useRos2)
            {
                if (globalSetting.GetComponent<ComRos2>() == null)
                {
                    globalSetting.AddComponent<ComRos2>();
                }
                // 複数ロボットのレジストリ（計画可能ロボットの列挙・選択保持）。planner/obstacles/panel が参照。
                if (globalSetting.GetComponent<Ros2PlanTargetRegistry>() == null)
                {
                    globalSetting.AddComponent<Ros2PlanTargetRegistry>();
                }
                // 経路生成（始点/終点→MoveIt→軌道再生）。ComRos2 のマッピング/解決を再利用する。
                if (globalSetting.GetComponent<ComRos2PathPlanner>() == null)
                {
                    globalSetting.AddComponent<ComRos2PathPlanner>();
                }
                // 障害物送信（周辺Collider→MoveIt planning scene）。
                if (globalSetting.GetComponent<ComRos2Obstacles>() == null)
                {
                    globalSetting.AddComponent<ComRos2Obstacles>();
                }
                // ROS2 起動/停止/再起動（wsl.exe で WSL の bringup を制御）。Windows のみ動作。
                if (globalSetting.GetComponent<ComRos2Launcher>() == null)
                {
                    globalSetting.AddComponent<ComRos2Launcher>();
                }
                // 経路計画の実行時UI（ゴール設定/計画/計画中/成否/OK・NG）。ComRos2PathPlanner を使う。
                if (globalSetting.GetComponent<ComRos2PlanPanel>() == null)
                {
                    globalSetting.AddComponent<ComRos2PlanPanel>();
                }
            }

            // hmx-link(デジタルツイン)モードの判定:
            //   WebGL                  → 実PLC接続(ComMcProtocol等)不可のため常に ComHmi を使う（自動 true）
            //   Windows/Android/Editor → HmxLink.json の enabled 次第（既定 false）。Editorテスト時は true にする
            // enabled は LoadParameterFiles でプラットフォーム/Editorトグルにより設定済み（WebGL以外は無効）
            bool useHmx = GlobalScript.hmxLink != null && GlobalScript.hmxLink.enabled;
            if (useHmx)
            {
                string wsUrl = GlobalScript.hmxLink != null ? GlobalScript.hmxLink.wsUrl : "ws://localhost:8765";
                int hmxInterval = GlobalScript.hmxLink != null ? GlobalScript.hmxLink.interval : 200;
                foreach (var p in postgresSettings)
                {
                    if (p.isInner || p.isDirectMode)
                    {
                        var hmi = globalSetting.AddComponent<ComHmi>();
                        hmi.Setup(p.Name, wsUrl, hmxInterval);
                    }
                }
                return;
            }
#if UNITY_WEBGL && !UNITY_EDITOR
            // WebGL: 外部通信(PLC/DB)は socket/スレッド非対応のため生成不可。
            // 内部処理 ComInner のみ生成して、機械を内部シミュレーションで動作させる。
            // TODO(HMI): 将来 HMIバックエンド通信(WebSocket/HTTP)へ切替時は、ここで ComHmi 等を生成する。
            foreach (var p in postgresSettings)
            {
                if (p.isInner)
                {
                    var ex = dataExSettings.Find(d => d.dbNo == p.No);
                    var db = (ComInner)globalSetting.AddComponent<ComInner>();
                    db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex, innerSettings, actionSettings, internalDeviceSettings);
                }
            }
#else
            // MICKS エミュレータとの時間合わせは、接続先から決め直す（下で MICKS のエミュレータの接続があれば入れる）
            EmuTimeLink.SetAutoInstance(0);
            GlobalScript.SetTagMissLog(false);
            foreach (var p in postgresSettings)
            {
                var ex = dataExSettings.Find(d => d.dbNo == p.No);
                if (p.isPostgres)
                {
                    // Postgres
                    var db = (ComPostgres)globalSetting.AddComponent<ComPostgres>();
                    db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex);
                }
                else if (p.isMongo)
                {
                    // MongoDB
                    var db = (ComMongo)globalSetting.AddComponent<ComMongo>();
                    db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex);
                }
                else if (p.isMqtt)
                {
                    // MQTT
                    var db = (ComMqtt)globalSetting.AddComponent<ComMqtt>();
                    db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex);
                }
                else if (p.isRedis)
                {
                    // Redis
                    var db = (ComRedis)globalSetting.AddComponent<ComRedis>();
                    db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex);
                }
                else if (p.isInner)
                {
                    // 内部通信
                    var db = (ComInner)globalSetting.AddComponent<ComInner>();
                    db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex, innerSettings, actionSettings, internalDeviceSettings);
                }
                else if (p.isDirectMode)
                {
                    // 直接通信モード
                    foreach (var direct in p.directDatas)
                    {
                        // KMX の画面（Direct Com Info の Emu）で選んだ実機・エミュレータを当てる
                        DirectEmuSwitch.Apply(direct);
                        // データ取得（1 つの接続先を何個かの機番で使う時は、タグに書かれた機番のデータ交換も全部読む）
                        var exMechIds = new List<string> { direct.mechId };
                        foreach (var tag in direct.tags)
                        {
                            if (!string.IsNullOrEmpty(tag.mechId) && !exMechIds.Contains(tag.mechId))
                            {
                                exMechIds.Add(tag.mechId);
                            }
                        }
                        var exDatas = new List<DataEx>();
                        foreach (var mechId in exMechIds)
                        {
                            var setting = dataExSettings.Find(d => (d.dbNo == p.No) && (d.mechId == mechId));
                            if (setting?.datas == null)
                            {
                                continue;
                            }
                            foreach (var data in setting.datas)
                            {
                                data.mechId = mechId;
                                exDatas.Add(data);
                            }
                        }
                        ex = new DataExchangeSetting { dbNo = p.No, mechId = direct.mechId, datas = exDatas };
                        if (direct.isMcProtocol)
                        {
                            if (direct.isEmulator)
                            {
                                // PLC エミュレータ：MICKS エミュレータがいなければ、PLC の時計に合わせる（MICKS がいる時はそちらが優先）
                                EmuTimeLink.SetAutoInstanceIfNone(EmuTimeLink.InstanceFromMcPort(direct.PortNo));
                            }
                            var db = (ComMcProtocol)globalSetting.AddComponent<ComMcProtocol>();
                            db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex, direct);
                        }
                        else if (direct.isMicks)
                        {
                            if (direct.isEmulator)
                            {
                                // MICKS エミュレータ：同じエミュレータと時間を合わせる（PLC・MICKS・KMX を同じ時間軸で動かす）
                                // MICKS が何台もある時は、それぞれの配線の印を読み、一番小さい番号と時間を合わせる
                                EmuTimeLink.AddMicksInstance(EmuTimeLink.InstanceFromMicksPort(direct.PortNo));
                            }
                            var db = (ComMicks)globalSetting.AddComponent<ComMicks>();
                            db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex, direct);
                        }
                        else if (direct.isOpcUa)
                        {
                            var db = (ComOpcUa)globalSetting.AddComponent<ComOpcUa>();
                            db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex, direct);
                        }
                        else if (direct.isEtherNetIP)
                        {
                            var db = (ComEthernetIP)globalSetting.AddComponent<ComEthernetIP>();
                            db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex, direct);
                        }
                        else if (direct.isAds)
                        {
                            var db = (ComAds)globalSetting.AddComponent<ComAds>();
                            db.SetParameter(p.No, p.Cycle, p.Server, p.Port, p.Database, p.User, p.Password, p.isClientMode, ex, direct);
                        }
                    }
                }
            }
            // 通信がタグを登録し終わったので、ここからユニットが引いて見つからなかったタグをログに出す
            GlobalScript.SetTagMissLog(true);
#endif
        }

        /// <summary>
        /// 無視オブジェクト更新
        /// </summary>
        private void RenewHiddenObjs()
        {
            hiddenObjs.Clear();
            // 全GameObjectと名前を一度だけ取得（設定毎・mode毎の FindObjectsByType+ToList+.name の繰り返しを回避）
            var allObjs = FindObjectsByType<GameObject>(FindObjectsSortMode.None);
            var names = new string[allObjs.Length];
            for (int i = 0; i < allObjs.Length; i++)
            {
                names[i] = allObjs[i].name;   // .name は毎回string確保 → 1パスにまとめる
            }
            foreach (var m in hiddenSettings)
            {
                // カバーは線画の図を作るとき用（実行時は表示したまま）
                if (!m.isEnable || m.isCover)
                {
                    continue;
                }
                for (int i = 0; i < allObjs.Length; i++)
                {
                    string nm = names[i];
                    bool match =
                        m.mode == 0 ? nm == m.name :          // 一致
                        m.mode == 1 ? nm.StartsWith(m.name) :  // 前方一致
                        m.mode == 2 ? nm.EndsWith(m.name) :    // 後方一致
                        m.mode == 3 ? nm.Contains(m.name) :    // 含まれている
                        false;
                    if (!match)
                    {
                        continue;
                    }
                    var o = allObjs[i];
                    if ((m.parent == null) || (m.parent == "") || CommonFunction.GetScenePath(o).Contains(m.parent))
                    {
                        hiddenObjs.Add(o);
                    }
                }
            }
        }

        /// <summary>
        /// ワーク作成
        /// </summary>
        private void CreateWork()
        {
            multiObjectFactory.DeleteSetting();

            // ワークモデル設定（設計配置パス指定）を優先して登録する
            foreach (var wm in wmSettings)
            {
                if (wm.name == "")
                {
                    continue;
                }
                if ((wm.box != null) && (wm.box.length > 0f) && (wm.box.width > 0f))
                {
                    // 寸法から作る段ボール。パスの CAD モデルがあれば、その位置・外形に合わせて置く
                    var model = string.IsNullOrEmpty(wm.path) ? null : prefabObj.transform.Find(wm.path);
                    if (!string.IsNullOrEmpty(wm.path) && (model == null))
                    {
                        CommonFunction.DebugLog($"ワークモデル設定のパスが見つかりません（段ボールは原点に作ります）: {wm.name} ({wm.path})");
                    }
                    var boxObj = CardboardBoxScript.Build(wm.name, wm.box, model);
                    boxObj.SetActive(false);
                    var bw = works.Find(d => d.key == wm.name);
                    if (bw == null)
                    {
                        works.Add(new ObjEntry { key = wm.name, obj = boxObj });
                    }
                    else
                    {
                        if (bw.obj != null)
                        {
                            Destroy(bw.obj);
                        }
                        bw.obj = boxObj;
                    }
                    if (model != null)
                    {
                        // 設計位置はテンプレート（作った箱）の位置を使う（ワーク置き場へ移しても位置は保つ）。CAD モデルは隠す
                        GlobalScript.workModels[wm.name] = boxObj;
                        model.gameObject.SetActive(false);
                    }
                    continue;
                }
                if ((wm.path == null) || (wm.path == ""))
                {
                    continue;
                }
                var node = prefabObj.transform.Find(wm.path);
                if (node == null)
                {
                    CommonFunction.DebugLog($"ワークモデル設定のパスが見つかりません: {wm.name} ({wm.path})");
                    continue;
                }
                GlobalScript.workModels[wm.name] = node.gameObject;
                var w = works.Find(d => d.key == wm.name);
                if (w == null)
                {
                    w = new ObjEntry { key = wm.name };
                    works.Add(w);
                    w.obj = Instantiate(node.gameObject);
                    w.obj.name = wm.name;
                    w.obj.SetActive(false);
                }
                // 設計配置の元モデルはテンプレートとして非表示にする
                node.gameObject.SetActive(false);
            }

            // 名前→最初の1個を一度だけ辞書化（ループ毎の FindObjectsByType+ToList を回避）
            var byName = BuildNameLookup();
            foreach (var wk in wkSettings)
            {
                if (byName.TryGetValue(wk.work, out var src))
                {
                    var w = works.Find(d => d.key == wk.work);
                    if (w == null)
                    {
                        w = new ObjEntry { key = wk.work };
                        works.Add(w);
                        w.obj = Instantiate(src);
                        w.obj.SetActive(false);
                    }
                }
            }
        }

        /// <summary>
        /// シーン内 GameObject を 名前→最初の1個 で辞書化する。
        /// 元コードの FindObjectsByType().FindAll(d=>d.name==X)[0] と等価（出現順の先頭を保持）。
        /// </summary>
        private Dictionary<string, GameObject> BuildNameLookup()
        {
            var byName = new Dictionary<string, GameObject>();
            foreach (var g in FindObjectsByType<GameObject>(FindObjectsSortMode.None))
            {
                if (!byName.ContainsKey(g.name))
                {
                    byName[g.name] = g;
                }
            }
            return byName;
        }
        
        /// <summary>
        /// 段ボール作成
        /// </summary>
        private void CreateCardboard()
        {
            // 名前→最初の1個を一度だけ辞書化（ループ毎の FindObjectsByType+ToList を回避）
            var byName = BuildNameLookup();
            // 生成用段ボール保持
            foreach (var cb in cardboardSettings)
            {
                var unit = unitSettings.Find(d => (d.mechId == cb.mechId) && (d.name == cb.name));
                if (unit != null && byName.TryGetValue(unit.parent, out var cardboard))
                {
                    var c = works.Find(d => d.key == cb.name);
                    if ((c != null) && (c.obj == null))
                    {
                        // 前回ロードのモデルが破棄済み。作り直す
                        works.Remove(c);
                        c = null;
                    }
                    if (c == null)
                    {
                        cardboard.transform.parent = prefabObj.transform;
                        c = new ObjEntry { key = cb.name };
                        works.Add(c);
                        c.obj = Instantiate(cardboard);
                        var cbs = c.obj.AddComponent<CardboardScript>();
                        cbs.SetParameter(unit, cb);
                        c.obj.SetActive(false);
                    }
                    else
                    {
                        // 安全網。works はロード開始時に破棄されるため通常はここへ来ないが、
                        // 同一ロード内で再度呼ばれた場合に設定を取りこぼさないようにする
                        var cbs = c.obj.GetComponent<CardboardScript>();
                        if (cbs == null)
                        {
                            cbs = c.obj.AddComponent<CardboardScript>();
                        }
                        cbs.SetParameter(unit, cb);
                    }
                }
            }
        }

        /// <summary>
        /// ユニットオブジェクトを作成しておく
        /// </summary>
        private void CreateUnitObject()
        {
            movableObjs.Clear();
            undefinedUnits.Clear();
            // 段ボールはユニットは作成しない
            foreach (var cb in cardboardSettings)
            {
                // ユニットオブジェクトは作らないのでリストから外すが、ActUnitInfo で
                // 製函状態を見るために UnitSetting は退避しておく
                CardboardScript.RegisterUnitDefs(unitSettings.FindAll(d => d.name == cb.name));
                unitSettings.RemoveAll(d => d.name == cb.name);
            }
            foreach (var unitSetting in unitSettings)
            {
                unitSetting.unitObject = new GameObject(unitSetting.name);
                var movable = new GameObject(movableName + "_" + unitSetting.mechId);
                movable.transform.parent = unitSetting.unitObject.transform;
                // 機番と紐づけ
                if (movableObjs.Find(d => d.key == unitSetting.mechId) == null)
                {
                    movableObjs.Add(new ObjEntry { key = unitSetting.mechId, obj = new GameObject("#" + unitSetting.mechId) });
                    undefinedUnits.Add(new ObjEntry { key = unitSetting.mechId, obj = new GameObject("UndefinedUnits") });
                    undefinedUnits[undefinedUnits.Count - 1].obj.name = "UndefinedUnits";
                    undefinedUnits[undefinedUnits.Count - 1].obj.transform.parent = movableObjs[movableObjs.Count - 1].obj.transform;
                }
                // ゲームオブジェクト紐づけ
                if (unitSetting.isRoboTimeChart)
                {
                    // タイムチャート使用ユニット
                    unitSetting.moveObject = new GameObject("RoboTimeChart");
                    unitSetting.moveObject.transform.parent = unitSetting.unitObject.transform;
                    unitSetting.moveObject.transform.position = Vector3.zero;
                    unitSetting.path = "";
                    unitSetting.group = "";
                    unitSetting.parent = "";
                    unitSetting.children = new();
                    // モデル情報と
                }
                else if (unitSetting.path != "")
                {
                    var obj = prefabObj.transform.Find(unitSetting.path);
                    unitSetting.moveObject = obj != null ? obj.gameObject : null;
                }
                // 取付先モデル（親ユニット内の特定モデルに載せる場合。空=従来通り）
                if ((unitSetting.attachPath != null) && (unitSetting.attachPath != ""))
                {
                    var ao = prefabObj.transform.Find(unitSetting.attachPath);
                    unitSetting.attachObject = ao != null ? ao.gameObject : null;
                    if (unitSetting.attachObject == null)
                    {
                        Debug.LogWarning($"ユニット取付: {unitSetting.name} の取付先モデル\"{unitSetting.attachPath}\"が見つかりません");
                    }
                }
            }
            // 子供オブジェクト
            foreach (var unitSetting in unitSettings)
            {
                foreach (var child in unitSetting.children)
                {
                    if (!child.isUnit)
                    {
                        // ユニット以外
                        if (child.path != "")
                        {
                            var obj = prefabObj.transform.Find(child.path);
                            child.childObject = obj != null ? obj.gameObject : null;
                        }
                    }
                    else
                    {
                        // ユニット
                        var obj = unitSettings.Find(d => d.name == child.name);
                        child.childObject = obj != null ? obj.unitObject : null;
                    }
                }
            }
            // ユニット生成順ソート
            var unitNames = unitSettings.Select(d => d.name).ToList();
            var tmpUnits = new List<UnitSetting>();
            // チャックユニットは先に生成しておく
            foreach (var chuck in chuckUnitSettings)
            {
                foreach (var child in chuck.children)
                {
                    var c = unitSettings.Find(d => (d.mechId == chuck.mechId) && (d.name == child.name));
                    if ((c != null) && !tmpUnits.Contains(c))
                    {
                        tmpUnits.Add(c);
                    }
                }
            }
            // 拡張機構設定
            foreach (var ex in exMechSettings)
            {
                foreach(var data in ex.datas)
                {
                    if ((data.path != null) && (data.path != ""))
                    {
                        var obj = prefabObj.transform.Find(data.path);
                        data.gameObject = obj != null ? obj.gameObject : null;
                    }
                    // 子モデルはモデル本体の有無に関係なく解決する（モデル欄を空にして回転中心の位置参照だけ使うケースがある）
                    foreach (var child in data.children)
                    {
                        if ((child.path != null) && (child.path != ""))
                        {
                            var cobj = prefabObj.transform.Find(child.path);
                            child.gameObject = cobj != null ? cobj.gameObject : null;
                        }
                    }
                }
                // 主軸の子モデル（回転中心指定用。旧データはmainなし）
                if (ex.main != null)
                {
                    foreach (var child in ex.main.children)
                    {
                        if ((child.path != null) && (child.path != ""))
                        {
                            var cobj = prefabObj.transform.Find(child.path);
                            child.gameObject = cobj != null ? cobj.gameObject : null;
                        }
                    }
                }
            }
            // コンベア設定（ベルト面・ストッパー/ガイドのモデル解決）
            foreach (var cv in cvSettings)
            {
                if (!string.IsNullOrEmpty(cv.beltPath))
                {
                    var obj = prefabObj.transform.Find(cv.beltPath);
                    cv.beltObject = obj != null ? obj.gameObject : null;
                }
                if (cv.blockers == null)
                {
                    continue;
                }
                foreach (var blk in cv.blockers)
                {
                    if (!string.IsNullOrEmpty(blk.path))
                    {
                        var obj = prefabObj.transform.Find(blk.path);
                        blk.gameObject = obj != null ? obj.gameObject : null;
                    }
                }
            }
            // 経路設定（スプロケット/経由点のモデル解決）
            foreach (var pathInfo in pathInfoSettings)
            {
                foreach (var element in pathInfo.elements)
                {
                    if ((element.path != null) && (element.path != ""))
                    {
                        var obj = prefabObj.transform.Find(element.path);
                        element.gameObject = obj != null ? obj.gameObject : null;
                    }
                }
            }
            // バケット設定
            foreach (var backet in backetSettings)
            {
                if ((backet.path != null) && (backet.path != ""))
                {
                    var obj = prefabObj.transform.Find(backet.path);
                    backet.gameObject = obj != null ? obj.gameObject : null;
                }
                // プッシャー（複数、流れ方向/横方向）。旧形式（単一pusherPath）はpushersへ移行する
                if (backet.pushers == null)
                {
                    backet.pushers = new List<BacketSetting.BacketPusher>();
                }
                if ((backet.pushers.Count == 0) && !string.IsNullOrEmpty(backet.pusherPath))
                {
                    backet.pushers.Add(new BacketSetting.BacketPusher
                    {
                        model = backet.pusherModel,
                        group = backet.pusherGroup,
                        path = backet.pusherPath,
                        dir = 0,
                    });
                }
                foreach (var pusher in backet.pushers)
                {
                    if (string.IsNullOrEmpty(pusher.path))
                    {
                        continue;
                    }
                    var pobj = prefabObj.transform.Find(pusher.path);
                    pusher.gameObject = pobj != null ? pobj.gameObject : null;
                    if (pusher.gameObject == null)
                    {
                        Debug.LogWarning($"バケット設定: {backet.name} のプッシャーモデル\"{pusher.path}\"が見つかりません");
                    }
                }
                // 経路名参照の解決（同一機番の経路設定から要素を引き当てる）
                if ((backet.pathName != null) && (backet.pathName != ""))
                {
                    var pathInfo = pathInfoSettings.Find(d => (d.mechId == backet.mechId) && (d.name == backet.pathName));
                    if (pathInfo != null)
                    {
                        backet.pathElements = pathInfo.elements;
                        backet.loopLength = pathInfo.loopLength;
                        backet.loopScaling = pathInfo.loopScaling;
                        backet.loopCurveScaling = pathInfo.curveScaling;
                        backet.pathStartOffset = pathInfo.startOffset;
                        backet.pathReverse = pathInfo.reverse;
                    }
                    else
                    {
                        Debug.LogWarning($"バケット設定: {backet.name} の経路名\"{backet.pathName}\"が経路設定に見つかりません");
                    }
                }
                // 旧形式（バケット設定に直接埋め込まれた経路要素）のモデル解決
                else if (backet.pathElements != null)
                {
                    foreach (var element in backet.pathElements)
                    {
                        if ((element.path != null) && (element.path != ""))
                        {
                            var obj = prefabObj.transform.Find(element.path);
                            element.gameObject = obj != null ? obj.gameObject : null;
                        }
                    }
                }
            }
            // リニア設定（ユニットのモデル=ムーバー、ループ=経路設定）
            foreach (var linear in linearSettings)
            {
                if (!string.IsNullOrEmpty(linear.pathName))
                {
                    // 経路名参照の解決（同一機番の経路設定から要素を引き当てる）
                    var pathInfo = pathInfoSettings.Find(d => (d.mechId == linear.mechId) && (d.name == linear.pathName));
                    if (pathInfo != null)
                    {
                        linear.pathElements = pathInfo.elements;
                        linear.loopLength = pathInfo.loopLength;
                        linear.loopScaling = pathInfo.loopScaling;
                        linear.loopCurveScaling = pathInfo.curveScaling;
                        linear.pathStartOffset = pathInfo.startOffset;
                        linear.pathReverse = pathInfo.reverse;
                    }
                    else
                    {
                        Debug.LogWarning($"リニア設定: {linear.name} の経路名\"{linear.pathName}\"が経路設定に見つかりません");
                    }
                }
                else if (!string.IsNullOrEmpty(linear.path))
                {
                    // 旧形式（ユニットのモデル=軌道、pathのモデル=ムーバー）を新形式へ読み替える
                    // KMXToolは読み込み時に同じ変換をするが、旧ツールで出力したデータもそのまま動かすため
                    var obj = prefabObj.transform.Find(linear.path);
                    linear.gameObject = obj != null ? obj.gameObject : null;
                    var unit = unitSettings.Find(d => (d.mechId == linear.mechId) && (d.name == linear.name));
                    if ((unit != null) && (unit.moveObject != null) && (linear.gameObject != null))
                    {
                        linear.pathElements = new List<BacketSetting.PathElement>
                        {
                            new BacketSetting.PathElement { type = 2, gameObject = unit.moveObject }
                        };
                        linear.loopLength = linear.length;
                        // リニアは直線がそのままの長さで、周長との差はカーブで吸収する（エンコーダが外形より内側にあるため）
                        linear.loopScaling = true;
                        linear.loopCurveScaling = true;
                        unit.moveObject = linear.gameObject;
                        // 旧形式の子モデルは軌道に付いて静止していた。残すとムーバーごとに複製されて動くので外す
                        unit.children.RemoveAll(d => !d.isUnit);
                        Debug.Log($"リニア設定: {linear.name} は旧形式のため、ユニットのモデルをムーバーに読み替えました");
                    }
                    else
                    {
                        Debug.LogWarning($"リニア設定: {linear.name} の旧形式データを読み替えられません（ユニットまたはムーバーモデルが見つかりません）");
                    }
                }
            }
            SortUnitSettings(unitNames, unitSettings, ref tmpUnits);
            unitSettings = tmpUnits;
        }

        /// <summary>
        /// スイッチモデル作成
        /// </summary>
        /// <param name="existingNames">シーンに既存の GameObject 名の集合</param>
        private void CreateSwitchModel(HashSet<string> existingNames)
        {
            switchModel.Clear();
            if (switchPrefabs.Count > 0)
            {
                foreach (var sw in switchSettings)
                {
                    var unit = unitSettings.Find(d => (d.mechId == sw.mechId) && (d.name == sw.name));
                    if ((unit != null) && ((unit.group == null) || (unit.group == "")))
                    {
                        unit.parent = unit.parent == "" ? "_switch" + (switchSettings.IndexOf(sw) + 1) : unit.parent;
                        if (!existingNames.Contains(unit.parent))
                        {
                            // モデルが存在しないので作成
                            var obj = Instantiate(switchPrefabs[0]);
                            obj.name = unit.parent;
                            obj.transform.parent = deviceObj.transform;
                            // 機番の初期位置・回転を掛ける（DeviceObjects は原点にあり、位置は実質ワールド座標のため。
                            // 親ユニットの下へ移す時は親側のオフセットで打ち消され、親からの相対位置は従来と同じになる）
                            var swPose = GlobalScript.GetMechPose(sw.mechId);
                            obj.transform.localPosition = swPose.position + swPose.rotation * new Vector3(sw.pos[0], sw.pos[1], sw.pos[2]);
                            obj.transform.localRotation = swPose.rotation * Quaternion.Euler(sw.rot[0], sw.rot[1], sw.rot[2]);
                            switchModel.Add(obj);
                            // 動作オブジェクトセット
                            unit.moveObject = obj;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// シグナルタワー作成
        /// </summary>
        /// <param name="existingNames">シーンに既存の GameObject 名の集合</param>
        private void CreateSinalTowerModel(HashSet<string> existingNames)
        {
            towerModel.Clear();
            if (towerPrefabs.Count > 0)
            {
                foreach (var st in towerSettings)
                {
                    var unit = unitSettings.Find(d => (d.mechId == st.mechId) && (d.name == st.name));
                    if ((unit != null) && ((unit.group == null) || (unit.group == "")))
                    {
                        unit.parent = unit.parent == "" ? "_signalTower" + (towerSettings.IndexOf(st) + 1) : unit.parent;
                        if (!existingNames.Contains(unit.parent))
                        {
                            // モデルが存在しないので作成
                            var obj = Instantiate(towerPrefabs[st.type]);
                            obj.name = unit.parent;
                            obj.transform.parent = deviceObj.transform;
                            // 機番の初期位置・回転を掛ける（スイッチと同じ）
                            var stPose = GlobalScript.GetMechPose(st.mechId);
                            obj.transform.localPosition = stPose.position + stPose.rotation * new Vector3(st.pos[0], st.pos[1], st.pos[2]);
                            obj.transform.localRotation = stPose.rotation * Quaternion.Euler(st.rot[0], st.rot[1], st.rot[2]);
                            towerModel.Add(obj);
                            // 動作オブジェクトセット
                            unit.moveObject = obj;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// キーイベント
        /// </summary>
        /// <param name="key"></param>
        private void HandleKey(Key key, bool value, bool isCtrl, bool isShift)
        {
            if (value)
            {
                if (key == Key.F5)
                {
                    if (isShift)
                    {
                        // パラメータのみロード
                        ReloadActParameter();
                    }
                    else
                    {
                        // プレハブもロード
                        ReloadParameter(isCtrl);
                    }
                }
                else if (key == Key.F12)
                {
                    mtRoom.SetActive(!mtRoom.activeSelf);
                }
                else if (key == Key.L && isCtrl && isShift)
                {
                    OpenLogFile();
                }
                else if (key == Key.E && isCtrl && isShift)
                {
                    // ロボットの組み立ての値を Datas/RobotAssembly.json に、
                    // 拡張機構の動きの表を Datas/ExMechTable.json に書き出す（HMX の 3D 用）
                    RobotAssemblyExport.Export();
                    ExMechTableExport.Export();
                }
            }
        }

        /// <summary>
        /// ログファイル表示（Ctrl+Shift+L）：エディタ=Editor.log / ビルド=Player.log を既定アプリで開く。
        /// WebGL はログファイルが存在しないため対象外。
        /// </summary>
        private void OpenLogFile()
        {
            var path = Application.consoleLogPath;
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            {
                Debug.LogWarning($"ログファイルが見つかりません: {path}");
                return;
            }
            Application.OpenURL($"file:///{path.Replace('\\', '/')}");
        }
        #endregion ロード処理

        #region 各種処理
        /// <summary>
        /// 線更新
        /// </summary>
        private void RenewLines()
        {
            if (isLines != GlobalScript.isLiens)
            {
                foreach (Material mat in allLineMaterials)
                {
                    mat.SetFloat("_Alpha", GlobalScript.isLiens ? 0.5f : 0f);
                }
                isLines = GlobalScript.isLiens;
            }
        }

        /// <summary>
        /// 断面更新
        /// </summary>
        private void RenewDanmen()
        {
            if (clipInfo.isOn != GlobalScript.clipInfo.isOn)
            {
                if (GlobalScript.clipInfo.isOn)
                {
                    // シェーダー切り替え
                    foreach (Material mat in allMaterials)
                    {
                        if (mat.shader.name.Contains("Transparent"))
                        {
                            mat.shader = transparentDanmen;
                        }
                        else
                        {
                            mat.shader = opaqueDanmen;
                        }
                    }
                    slicePlane.transform.transform.localPosition = new Vector3(GlobalScript.clipInfo.x, GlobalScript.clipInfo.y, GlobalScript.clipInfo.z);
                }
                else
                {
                    // シェーダー通常
                    foreach (Material mat in allMaterials)
                    {
                        if (mat.shader.name.Contains("Transparent"))
                        {
                            mat.shader = transparentShader;
                        }
                        else
                        {
                            mat.shader = opaqueShader;
                        }
                    }
                    slicePlane.transform.transform.localPosition = Vector3.zero;
                    slicePlane.transform.localEulerAngles = Vector3.zero;
                    GlobalScript.clipInfo.mode = GlobalScript.ClipInfo.SlideMode.None;
                    clipInfo.mode = GlobalScript.clipInfo.mode;
                }
                clipInfo.isOn = GlobalScript.clipInfo.isOn;
            }
            if (clipInfo.isOn)
            {
                var isChange = false;
                if ((clipInfo.mode != GlobalScript.clipInfo.mode) || (clipInfo.isRvs != GlobalScript.clipInfo.isRvs))
                {
                    // スライスモード変更
                    if (GlobalScript.clipInfo.mode == GlobalScript.ClipInfo.SlideMode.X)
                    {
                        slicePlane.transform.localEulerAngles = new Vector3(0, 0, GlobalScript.clipInfo.isRvs ? -90 : 90);
                    }
                    else if (GlobalScript.clipInfo.mode == GlobalScript.ClipInfo.SlideMode.Y)
                    {
                        slicePlane.transform.localEulerAngles = new Vector3(GlobalScript.clipInfo.isRvs ? 180 : 0, 0, 0);
                    }
                    else if (GlobalScript.clipInfo.mode == GlobalScript.ClipInfo.SlideMode.Z)
                    {
                        slicePlane.transform.localEulerAngles = new Vector3(GlobalScript.clipInfo.isRvs ? 90 : -90, 0, 0);
                    }
                    clipInfo.mode = GlobalScript.clipInfo.mode;
                    clipInfo.isRvs = GlobalScript.clipInfo.isRvs;
                    isChange = true;
                }
                if (isChange || (clipInfo.value != GlobalScript.clipInfo.value))
                {
                    slicePlane.transform.transform.localPosition = new Vector3(GlobalScript.clipInfo.x, GlobalScript.clipInfo.y, GlobalScript.clipInfo.z);
                    clipInfo.x = GlobalScript.clipInfo.x;
                    clipInfo.y = GlobalScript.clipInfo.y;
                    clipInfo.z = GlobalScript.clipInfo.z;
                    clipInfo.value = GlobalScript.clipInfo.value;
                }
            }
        }
        #endregion 各種処理
    }
}
