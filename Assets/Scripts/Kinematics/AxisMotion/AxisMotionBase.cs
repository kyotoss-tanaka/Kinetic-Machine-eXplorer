using Parameters;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.VisualScripting;
using UnityEngine;
using static UnityEngine.GraphicsBuffer;
using System.Reflection;
using UnityEngine.UI;
//using static OVRPlugin;
using Pipelines.Sockets.Unofficial.Arenas;
using MongoDB.Driver;
using ChuckUnitSetting = Kmx.Core.Settings.ChuckUnitSetting<Parameters.UnitSetting>;
using ChuckUnit = Kmx.Core.Settings.ChuckUnit<Parameters.UnitSetting>;

public class AxisMotionBase : KinematicsBase
{
    /// <summary>
    /// バケット情報
    /// </summary>
    public class BacketInfo
    {
        public GameObject obj;
        public float offset;
        public int backetno = -1;
        /// <summary>所属ユニット（ワークの論理紐づけ用）</summary>
        public AxisMotionBase unit;
        /// <summary>現在の経路位置(mm・経路開始基準)。MoveBacketで更新</summary>
        public float pathMm;
    }

    /// <summary>
    /// 頂点情報
    /// </summary>
    public class VerticeInfo
    {
        public int id;
        public int meshId;
        public Vector3 vertice;
        public Vector3 normal;
    }

    /// <summary>
    /// 定数
    /// </summary>
    protected const float Thousand = 1000f;
    protected const float Million = 1000000f;

    /// <summary>
    /// チャックユニット設定
    /// </summary>
    protected ChuckUnitSetting chuckSetting;

    /// <summary>
    /// リニア設定
    /// </summary>
    protected LinearSetting linearSetting;

    /// <summary>
    /// 動作対象オブジェクト
    /// </summary>
    protected GameObject moveObject;

    /// <summary>
    /// 動作対象のチャックオブジェクト
    /// </summary>
    protected List<GameObject> chuckObjects = new List<GameObject>();

    /// <summary>
    /// 動作方向
    /// </summary>
    protected Vector3 moveDir;

    /// <summary>
    /// 動作用
    /// </summary>
    protected Rigidbody rb;

    /// <summary>
    /// サイクルタグ
    /// </summary>
    protected TagInfo cycleTag;

    /// <summary>
    /// 拡張機構スクリプト
    /// </summary>
    public ExMechScript exScript;

    /// <summary>
    /// 拡張機構モード変更
    /// </summary>
    protected bool exModeChange;

    #region バケット関連
    /// <summary>
    /// ループライン
    /// </summary>
    protected List<Vector3> loopPathPoints = new List<Vector3>();

    /// <summary>
    /// 経路の各区間がカーブ（要素の外形に沿う区間）か。loopPathPoints[i]→[i+1] の区間に対応（要素数=点数-1）
    /// 外形ラップで作った経路だけが持つ。空=区別なし（カーブ吸収は均等配分に戻る）
    /// </summary>
    protected List<bool> loopPathArc = new List<bool>();

    /// <summary>
    /// バケットのカーブ吸収の換算表（null=均等配分またはスケーリングなし）
    /// </summary>
    private LoopScaler backetScaler;

    /// <summary>
    /// バケット情報
    /// </summary>
    private List<BacketInfo> backets = new List<BacketInfo>();

    /// <summary>
    /// バケット中心
    /// </summary>
    private Vector3 backetCenter;

    /// <summary>
    /// バケット動作方向
    /// </summary>
    private Vector3 backetDir;

    /// <summary>
    /// バケット経路のローカル単位→ワールド(m)換算スケール
    /// </summary>
    private float backetScale = 1f;

    /// <summary>
    /// 設計位置（元モデル位置）に最も近い経路点での姿勢（バケットの向きの基準）
    /// </summary>
    private Quaternion backetBaseRot = Quaternion.identity;

    /// <summary>
    /// 設計位置に最も近い経路点（moveObjectローカル）。モデル原点と経路の取付オフセットの基準
    /// </summary>
    private Vector3 backetBasePos = Vector3.zero;

    /// <summary>
    /// 幾何経路の全長（moveObjectローカル単位）。周長指定時の名目距離→経路距離の換算に使用
    /// </summary>
    private float backetPathLength;

    /// <summary>
    /// バケット長
    /// </summary>
    private float backetPitch;

    /// <summary>
    /// バケットオフセット
    /// </summary>
    private float backetOffset;

    /// <summary>
    /// バケットループ長
    /// </summary>
    private float backetLength;

    /// <summary>
    /// バケット位置
    /// </summary>
    private float backetPos;

    /// <summary>
    /// バケット動作カウンタ
    /// </summary>
    private int backetCounter;

    /// <summary>
    /// 駆動値リセット（1サイクルで0に戻る軸）で確定した累積移動距離(mm)
    /// </summary>
    private float backetAccum;

    /// <summary>
    /// 最大バケット数
    /// </summary>
    private int backetCountMax;

    /// <summary>
    /// バケット動作方向
    /// </summary>
    private bool isBacketMoveRvs;

    /// <summary>
    /// バケット逆転
    /// </summary>
    private bool isBacketRvs;

    /// <summary>
    /// バケット表示設定
    /// </summary>
    private bool backetVisible;
    #endregion バケット関連
    /// <summary>
    /// 動作あり
    /// </summary>
    public bool isAction
    {
        get
        {
            return (unitSetting != null) && (unitSetting.actionSetting != null);
        }
    }

    /// <summary>
    /// オブジェクト形状あり
    /// </summary>
    public bool isShape
    {
        get
        {
            return (unitSetting != null) && (unitSetting.shapeSetting != null);
        }
    }

    /// <summary>
    /// 衝突あり(collision==1)ユニットか。形状設定ユニットは ShapeScript が担うため除く。
    /// ROS2 障害物として送るため、CreateBoxCollider がこの配下のコライダーを実体化(isTrigger=false)する。
    /// </summary>
    public bool IsCollisionUnit
    {
        get
        {
            return (unitSetting != null) && unitSetting.isCollision && !isShape;
        }
    }

    /// <summary>
    /// 吸引あり
    /// </summary>
    public bool isSuction
    {
        get
        {
            return (unitSetting != null) && (unitSetting.suctionSetting != null);
        }
    }

    /// <summary>
    /// ワーク生成あり
    /// </summary>
    public bool isWorkCreate
    {
        get
        {
            return (unitSetting != null) && (unitSetting.workSettings.Count > 0);
        }
    }

    /// <summary>
    /// ワーク削除あり
    /// </summary>
    public bool isWorkDelete
    {
        get
        {
            return (unitSetting != null) && (unitSetting.workDeleteSettings.Count > 0);
        }
    }

    /// <summary>
    /// スイッチ
    /// </summary>
    public bool isSwitch
    {
        get
        {
            return (unitSetting != null) && (unitSetting.switchSetting != null);
        }
    }

    /// <summary>
    /// シグナルタワー
    /// </summary>
    public bool isSignalTower
    {
        get
        {
            return (unitSetting != null) && (unitSetting.towerSetting != null);
        }
    }

    /// <summary>
    /// LED
    /// </summary>
    public bool isLed
    {
        get
        {
            return (unitSetting != null) && (unitSetting.ledSetting != null);
        }
    }

    /// <summary>
    /// 機構拡張設定
    /// </summary>
    public bool isExMech
    {
        get
        {
            return (unitSetting != null) && (unitSetting.exMechSetting != null) && (unitSetting.exMechSetting.datas.Count > 0);
        }
    }

    /// <summary>
    /// バケット設定
    /// </summary>
    public bool isBacket
    {
        get
        {
            return (unitSetting != null) && (unitSetting.backetSetting != null) &&
                   ((unitSetting.backetSetting.gameObject != null) ||
                    ((unitSetting.backetSetting.pathElements != null) && (unitSetting.backetSetting.pathElements.Count >= 2)));
        }
    }

    /// <summary>
    /// 回転動作
    /// </summary>
    public bool isRotate
    {
        get
        {
            return exModeChange ? (unitSetting.actionSetting.mode == 2 || unitSetting.actionSetting.mode == 4) : (unitSetting.actionSetting.mode == 1 || unitSetting.actionSetting.mode == 3);
        }
    }

    protected override void Start()
    {
        base.Start();
        if (unitSetting != null)
        {
            // ユニット情報更新
            RenewMoveDir();

            /*
            // 動作用Rigitbodyセット
            rb = unitSetting.moveObject.GetComponent<Rigidbody>();
            if (rb == null)
            {
                rb = unitSetting.moveObject.transform.AddComponent<Rigidbody>();
                rb.isKinematic = true;
                rb.useGravity = false;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
            }
            */
        }
    }

    /// <summary>
    /// パラメータロードスクリプトからの情報に基づきモデル再構築
    /// </summary>
    protected virtual void PreModelRestruct()
    {
        // ユニット名のオブジェクト作成
        var unit = unitSetting.unitObject;
        // 親子関係作成
        unit.transform.parent = moveObject.transform.parent;
        unit.transform.localPosition = moveObject.transform.localPosition;
        unit.transform.localEulerAngles = moveObject.transform.localEulerAngles;
        moveObject.transform.parent = unit.transform;
        moveObject.transform.localPosition = new Vector3(0, 0, 0);
        moveObject.transform.localEulerAngles = new Vector3(0, 0, 0);
        // 子オブジェクトを
        foreach (var child in unitSetting.childrenObject)
        {
            // 子オブジェクト移動
            child.transform.parent = moveObject.transform;
            // 子オブジェクトのチャックユニットも移動する必要がある
            var motion = child.GetComponent<AxisMotionBase>();
            if (motion != null)
            {
                motion.SetChuckParent();
                // スイッチとシグナルタワーの座標は親からのオフセットに変更（プレハブ生成デバイスのみ）。
                // ※既存モデル流用のモデルスイッチ（SwitchMain 無し・group 設定）は、モデルが既に正しい位置に
                //   置かれているため補正しない（補正すると親位置ぶん二重にずれる）。
                bool isSwitchDev = motion.moveObject.GetComponent<SwitchScript>() != null;
                bool isTowerDev = motion.moveObject.GetComponent<SignalTowerScript>() != null;
                if (isSwitchDev || isTowerDev)
                {
                    bool isModelSwitch = false;
                    if (isSwitchDev)
                    {
                        isModelSwitch = true;
                        foreach (var t in motion.moveObject.GetComponentsInChildren<Transform>(true))
                        {
                            if (t.name == "SwitchMain") { isModelSwitch = false; break; }
                        }
                    }
                    if (!isModelSwitch)
                    {
                        child.transform.localPosition += unit.transform.localPosition;
                        child.transform.localEulerAngles += unit.transform.localEulerAngles;
                    }
                }
            }
        }
        // チャックオブジェクト設定
        if (chuckSetting != null)
        {
            // オブジェクト取得
            var objectFactory = GameObject.FindObjectsByType<MultiObjectFactoryScript>(FindObjectsSortMode.None)[0];
            foreach (var chuck in chuckSetting.children)
            {
                // 一旦ユニットの親子関係を生成
                if (chuck.setting.moveObject != null)
                {
                    chuck.setting.unitObject.transform.parent = chuck.setting.moveObject.transform.parent;
                    chuck.setting.unitObject.transform.localPosition = chuck.setting.moveObject.transform.localPosition;
                    chuck.setting.unitObject.transform.localEulerAngles = chuck.setting.moveObject.transform.localEulerAngles;

                    // 動作オブジェクトを移動
                    chuck.setting.moveObject.transform.parent = chuck.setting.unitObject.transform;
                    chuck.setting.moveObject.transform.localPosition = new Vector3(0, 0, 0);
                    chuck.setting.moveObject.transform.localEulerAngles = new Vector3(0, 0, 0);
                    foreach (var child in chuck.setting.childrenObject)
                    {
                        // 子オブジェクト移動
                        child.transform.parent = chuck.setting.moveObject.transform;
                    }
                    SetCollision(chuck.setting);

                    // ワーク生成設定
                    if (chuck.setting.workSettings.Count > 0)
                    {
                        // ワーク生成設定あり
                        foreach (var wk in chuck.setting.workSettings)
                        {
                            objectFactory.SetObjectParameter(chuck.setting, wk);
                        }
                    }
                    // ワーク削除設定
                    if (chuck.setting.workDeleteSettings.Count > 0)
                    {
                        foreach (var wk in chuck.setting.workDeleteSettings)
                        {
                            objectFactory.SetObjectParameter(chuck.setting, wk);
                        }
                    }

                    // ユニット削除
                    //                Destroy(chuck.setting.unitObject);
                }
                else
                {
                }
            }
        }
        if (isBacket)
        {
            // バケットクリア
            foreach (var backet in backets)
            {
                Destroy(backet.obj);
            }
            backets.Clear();

            // バケット設定あり
            CreateBacketPathPoints();

            // バケットオブジェクト作成
            CreateBacketObject();
        }
    }

#if UNITY_EDITOR
    void OnDrawGizmos()
    {
        if (loopPathPoints == null || loopPathPoints.Count < 2) return;
        Gizmos.color = Color.yellow;
        for (int i = 0; i < loopPathPoints.Count; i++)
        {
            Vector3 p0 = moveObject.transform.transform.TransformPoint(loopPathPoints[i]);
            if (i + 1 >= loopPathPoints.Count)
            {
                Gizmos.DrawSphere(p0, 0.001f);
            }
            else
            {
                Vector3 p1 = moveObject.transform.transform.TransformPoint(loopPathPoints[i + 1]);
                Gizmos.DrawLine(p0, p1);
                Gizmos.DrawSphere(p0, 0.001f);
                // 番号を表示
                UnityEditor.Handles.Label(p0, i.ToString());
            }
        }
    }
#endif

    /// <summary>
    /// ユニット設定から動作設定更新
    /// </summary>
    public virtual void RenewMoveDir()
    {
        if (isAction)
        {
            switch (unitSetting.actionSetting.axis)
            {
                /*
                case 0:
                    // X
                    moveDir = Vector3.right;
                    break;
                case 1:
                    // Y
                    moveDir = Vector3.forward;
                    break;

                case 2:
                    // Z
                    moveDir = Vector3.up;
                    break;
                */
                case 0:
                    // X
                    moveDir = Vector3.right;
                    break;
                case 1:
                    // Y
                    moveDir = Vector3.up;
                    break;

                case 2:
                    // Z
                    moveDir = Vector3.forward;
                    break;
            }
        }
    }

    /// <summary>
    /// 衝突された
    /// </summary>
    /// <param name="other"></param>
    protected override void OnCollisionEnter(Collision other)
    {
        base.OnCollisionEnter(other);
    }

    protected override void OnTriggerEnter(Collider other)
    {
        base.OnTriggerEnter(other);
    }

    /// <summary>
    /// 当たり判定追加
    /// </summary>
    protected override void SetCollision(UnitSetting unitSetting)
    {
        base.SetCollision(unitSetting);

        // 物体形状設定
        if (!isShape)
        {
            // isCollision ユニットは BoxCollider を実体化(isTrigger=false)。
            // ★これが ROS2 障害物検知(OverlapSphere は trigger を無視)に必須。buildConfig.isCollision には依存させない。
            // ★重い MeshCollider(GlobalScript.CreateCollider/SAColliderBuilder)は廃止。
            //   機械干渉の可視化は MachineInterferenceChecker(メッシュ直読み)で行う。
            if (unitSetting.isCollision)
            {
                foreach (var bc in this.GetComponentsInChildren<BoxCollider>())
                {
                    bc.isTrigger = false;
                }
            }
        }

        if (unitSetting.moveObject != null)
        {
            rb = unitSetting.moveObject.GetComponent<Rigidbody>();
            if (rb == null)
            {
                rb = unitSetting.moveObject.transform.AddComponent<Rigidbody>();
            }
            if (unitSetting.isCollision || GlobalScript.buildConfig.isCollision)
            {
                unitSetting.moveObject.transform.AddComponent<WorkCollisionScript>();
            }
        }
        else
        {
            rb = this.AddComponent<Rigidbody>();
        }
        if (rb != null)
        {
            rb.useGravity = false;
            rb.isKinematic = true;
            //            rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
            //            rb.interpolation = RigidbodyInterpolation.Interpolate;
        }
    }

    /// <summary>
    /// チャックユニットの親を設定する
    /// </summary>
    public void SetChuckParent()
    {
        // チャックオブジェクト設定
        if (chuckSetting != null)
        {
            foreach (var chuck in chuckSetting.children)
            {
                // 自分と同じ親に
                if (chuck.setting.unitObject != null)
                {
                    chuck.setting.unitObject.transform.parent = transform.parent;
                }
            }
        }
    }

    /// <summary>
    /// チャック設定を行う
    /// </summary>
    /// <summary>
    /// この軸に合わせて動く同期ユニット（ChuckUnitInfo の子。動作オブジェクトのある物）
    /// </summary>
    public IEnumerable<UnitSetting> ChuckChildUnits =>
        (chuckSetting?.children == null)
            ? Enumerable.Empty<UnitSetting>()
            : chuckSetting.children.Where(c => (c?.setting != null) && (c.setting.moveObject != null)).Select(c => c.setting);

    public void RenewChuckSetting(ChuckUnitSetting chuckSetting)
    {
        if ((chuckSetting != null) && (this.chuckSetting != null))
        {
            foreach (var child in this.chuckSetting.children)
            {
                var tmp = chuckSetting.children.Find(d => d.name == child.name);
                if (tmp != null)
                {
                    child.offset = tmp.offset;
                    child.dir = tmp.dir;
                    child.rate = tmp.rate;
                }
            }
        }
    }

    /// <summary>
    /// 機構拡張設定
    /// </summary>
    private void SetExMechSetting()
    {
        // 腕に付いているのに CAD では組立の直下にある部品（継手・配管など）を、どの腕に付けるか先に決めておく
        // （腕を拡張機構の入れ物へ移す前に、組立の中で見る）。付け替えはこの関数の終わり
        var loosePlan = ExMechLooseParts.Make(unitSetting, (unitSetting.moveObject != null) ? unitSetting.moveObject.transform : null);
        // 主軸の回転中心指定（主軸タブの種別=回転中心の子モデル）があれば、動作部モデルをピボット空間で包んで差し替える。
        // 主軸はMotionInternalがmoveObjectを直接回すため、moveObject自体をピボットにする必要がある。
        var mainPivotNote = "";
        var mainPivot = unitSetting.exMechSetting.main?.children?.Find(d => (d.type >= 1) && (d.gameObject != null));
        if (mainPivot != null)
        {
            // 回転中心＝指定モデルの原点（KMXの共通規約。原点が関節/軸中心にあるノードを指定する）
            var center = mainPivot.gameObject.transform.position;
            var pivotGo = new GameObject(unitSetting.moveObject.name + "_Pivot");
            pivotGo.transform.SetParent(unitSetting.moveObject.transform.parent, false);
            // 元モデルと同じローカル姿勢で挿入する（既存のlocalEulerAngles指定の動作コードがそのまま効く）
            pivotGo.transform.localRotation = unitSetting.moveObject.transform.localRotation;
            pivotGo.transform.localScale = Vector3.one;
            pivotGo.transform.position = center;
            unitSetting.moveObject.transform.SetParent(pivotGo.transform, true);
            mainPivotNote = $"主軸の回転中心を {mainPivot.gameObject.name} の原点 {center} に設定";
            unitSetting.moveObject = pivotGo;
            moveObject = pivotGo;
        }
        // ユニット追加
        var exObj = new GameObject(unitSetting.name + "(ExMech)");
        exObj.transform.parent = unitSetting.unitObject.transform;
        exObj.transform.localPosition = Vector3.zero;
        exObj.transform.localEulerAngles = Vector3.zero;
        exObj.transform.localScale = new(1, 1, 1);
        exScript = unitSetting.exMechSetting.datas[0].gameObject.AddComponent<ExMechScript>();
        exScript.SetParameter(unitSetting, unitSetting.exMechSetting);
        // 読み込みの細かい行は機構の report へ（うまく行けば出さない。ExMechReport）
        var exReport = exScript.MechInfo?.report;
        exReport?.Detail(mainPivotNote);
        // 揺動機構は機構側が主軸モデル（ロッド）の位置・姿勢を毎フレーム書き換えるため、
        // 主軸をそのまま動作指令の入力に使えない（自分の出力を読み返すことになる）。
        // 指令だけを受ける空のダミーを作って moveObject をすり替え、機構はそれを読む。
        // ダミーはロッドと同じ親・同じ初期ローカル姿勢で作るので、
        // 動作テーブルの数値の意味（零点・親空間）は一切変わらない。
        // ※ SetParameter の後に行う。先にすり替えると機構の主軸(mainAxis)がダミーになり、
        //   ロッドを動かせなくなる
        if (unitSetting.exMechSetting.type == 4)
        {
            var rod = unitSetting.moveObject;
            var command = new GameObject(rod.name + "_Command");
            command.transform.SetParent(rod.transform.parent, false);
            command.transform.localPosition = rod.transform.localPosition;
            command.transform.localRotation = rod.transform.localRotation;
            command.transform.localScale = Vector3.one;
            unitSetting.moveObject = command;
            moveObject = command;
            exScript.SetCommandModel(command);
            exReport?.Detail($"動作指令を {command.name} に分離（ロッド={rod.name}）");
        }
        else if (unitSetting.exMechSetting.type == 5)
        {
            // ピストンクランク機構はロッド（主軸）を書き換えない（コンロッド・クランク・連結ピンだけ動かす）ので、指令はロッドそのものから読む
            exScript.SetCommandModel(unitSetting.moveObject);
        }
        // 親子関係チェック
        var datas = unitSetting.exMechSetting.datas.Where(d => d.gameObject != null).ToList();
        foreach (var data in datas)
        {
            data.isChild = datas.Find(d => (d != data) && data.gameObject.transform.IsChildOf(d.gameObject.transform)) != null;
        }
        // 親子関係設定
        foreach (var data in datas)
        {
            if (!data.isChild)
            {
                data.gameObject.transform.parent = exObj.transform;
                foreach (var child in data.children)
                {
                    if ((child.gameObject == null) || (child.type == 2))
                    {
                        // 回転中心(位置のみ)は回る中心の位置だけ使う（親子は変えない）
                        continue;
                    }
                    child.gameObject.transform.parent = data.gameObject.transform;
                }
            }
        }
        // 拡張機構なら子供は拡張機構の動作端へ
        if (exScript.parentModel != null)
        {
            foreach (var child in unitSetting.childrenObject)
            {
                // 子オブジェクト移動
                var isUnit = false;
                for (int i = 0; i < child.transform.childCount; i++)
                {
                    if (child.transform.GetChild(i).name.StartsWith("MovableObject_"))
                    {
                        isUnit = true;
                        break;
                    }
                }
                if (isUnit)
                {
                    // ユニットなら動作端へ
                    child.transform.parent = exScript.parentModel.transform;
                }
            }
        }
        // 組立の直下で腕に入っていない部品を、触れている腕に付ける
        ExMechLooseParts.Apply(unitSetting, loosePlan, exReport);
    }

    /// <summary>
    /// ユニット情報を外部から設定する
    /// </summary>
    /// <param name="unitSetting"></param>
    public void SetUnitSettings(UnitSetting unitSetting, ChuckUnitSetting chuckSetting, LinearSetting linearSetting = null)
    {
        this.unitSetting = unitSetting;
        this.chuckSetting = chuckSetting;
        this.linearSetting = linearSetting;

        moveObject = unitSetting.moveObject;
        if (moveObject == null)
        {
            return;
        }
        // 初回モデル再構築
        PreModelRestruct();

        // 衝突セット
        SetCollision(unitSetting);

        // ユニット設定
        RenewUnitSetting();
    }

    /// <summary>DCS安全ゾーンの可視化(SafetyZonesコンテナ配下)かどうか。祖先に "SafetyZones" があれば true。</summary>
    private static bool IsUnderSafetyZones(Transform t)
    {
        for (var p = t; p != null; p = p.parent)
        {
            if (p.name == "SafetyZones") { return true; }
        }
        return false;
    }

    /// <summary>
    /// 動作設定
    /// </summary>
    /// <param name="unitSetting"></param>

    public virtual void RenewUnitSetting(bool reload = false)
    {
        // オブジェクト取得
        var objectFactory = GameObject.FindObjectsByType<MultiObjectFactoryScript>(FindObjectsSortMode.None)[0];

        // コライダーの2登録回避のため削除
        {
            if (isShape)
            {
                var sset = unitSetting.shapeSetting;
                // auto: メッシュ(レンダラー)の起動時 Collider を削除（ShapeScript が mesh-bounds で張り直す）
                if (sset.auto)
                {
                    foreach (var r in unitSetting.moveObject.GetComponentsInChildren<Renderer>())
                    {
                        // DCS安全ゾーンの可視化(SafetyZones配下)はロボットのシェイプ管理外。Collider を消さない。
                        if (IsUnderSafetyZones(r.transform)) { continue; }
                        foreach (var c in r.GetComponents<Collider>())
                        {
                            Destroy(c);
                        }
                    }
                }
                // create が全て ON のシェイプは、初期設定の Collider を残したいので削除しない
                bool allCreate = (sset.datas != null) && (sset.datas.Count > 0)
                                 && sset.datas.TrueForAll(d => d.create);
                if (!allCreate)
                {
                    var instance = unitSetting.moveObject.GetComponent<ShapeScript>();
                    if (instance != null)
                    {
                        foreach (var c in instance.GetComponents<Collider>())
                        {
                            Destroy(c);
                        }
                    }
                }
            }
            if (isSuction)
            {
                var instance = unitSetting.moveObject.GetComponent<SuctionScript>();
                if (instance != null)
                {
                    foreach (var c in instance.GetComponents<Collider>())
                    {
                        Destroy(c);
                    }
                }
            }
        }
        // 形状設定
        if (isShape)
        {
            var instance = unitSetting.moveObject.GetComponent<ShapeScript>();
            if (instance != null)
            {
                Destroy(instance);
            }
            instance = unitSetting.moveObject.AddComponent<ShapeScript>();
            instance.SetParameter(unitSetting, unitSetting.shapeSetting);
            if (isBacket)
            {
                foreach (var backet in backets)
                {
                    instance = backet.obj.GetComponent<ShapeScript>();
                    if (instance != null)
                    {
                        Destroy(instance);
                    }
                    instance = backet.obj.AddComponent<ShapeScript>();
                    instance.SetParameter(unitSetting, unitSetting.shapeSetting);
                }
            }
        }
        // 吸引設定
        if (isSuction)
        {
            var instance = unitSetting.moveObject.GetComponent<SuctionScript>();
            if (instance != null)
            {
                Destroy(instance);
            }
            instance = unitSetting.moveObject.AddComponent<SuctionScript>();
            instance.SetParameter(unitSetting, unitSetting.suctionSetting);
        }
        // ワーク生成設定
        if (isWorkCreate)
        {
            if (isBacket)
            {
                foreach (var backet in backets)
                {
                    foreach (var wk in unitSetting.workSettings)
                    {
                        objectFactory.SetObjectParameter(unitSetting, wk, backet);
                    }
                }
            }
            else
            {
                // ワーク生成設定あり
                foreach (var wk in unitSetting.workSettings)
                {
                    objectFactory.SetObjectParameter(unitSetting, wk);
                }
            }
        }
        // ワーク削除設定
        if (isWorkDelete)
        {
            if (isBacket)
            {
                // 発動位置（経路開始＋バケット番号×ピッチ＋オフセットの固定点）を先に算出しておく
                // （判定・確認表示ともこの固定点を使う。トリガ時のバケット現在位置はスロット内で最大1ピッチ動くため使わない）
                foreach (var wk in unitSetting.workDeleteSettings)
                {
                    wk.isFixedPos = TryGetBacketDeletePoint(wk, out var fixedPos, out _);
                    wk.fixedWorldPos = fixedPos;
                }
                foreach (var backet in backets)
                {
                    foreach (var wk in unitSetting.workDeleteSettings)
                    {
                        objectFactory.SetObjectParameter(unitSetting, wk, backet);
                    }
                }
                // 削除範囲の確認表示：発動位置の固定点に1個だけ生成する
                foreach (var wk in unitSetting.workDeleteSettings)
                {
                    CreateBacketDeleteZone(wk);
                }
            }
            else
            {
                // ワーク生成設定あり
                foreach (var wk in unitSetting.workDeleteSettings)
                {
                    objectFactory.SetObjectParameter(unitSetting, wk);
                }
            }
        }
        // ワーク受渡設定
        if ((unitSetting.workTransferSettings != null) && (unitSetting.workTransferSettings.Count > 0))
        {
            foreach (var wk in unitSetting.workTransferSettings)
            {
                objectFactory.SetObjectParameter(unitSetting, wk);
            }
        }
        // スイッチ設定
        if (isSwitch)
        {
            // スイッチ
            var sw = unitSetting.moveObject.GetComponent<SwitchScript>();
            if (sw != null)
            {
                Destroy(sw);
            }
            sw = unitSetting.moveObject.AddComponent<SwitchScript>();
            sw.SetParameter(unitSetting, unitSetting.switchSetting);
        }
        // シグナルタワー設定
        if (isSignalTower)
        {
            // シグナルタワー
            var st = unitSetting.moveObject.GetComponent<SignalTowerScript>();
            if (st != null)
            {
                Destroy(st);
            }
            st = unitSetting.moveObject.AddComponent<SignalTowerScript>();
            st.SetParameter(unitSetting, unitSetting.towerSetting);
        }
        // LED設定
        if (isLed)
        {
            // LED
            var led = unitSetting.moveObject.GetComponent<LedScript>();
            if (led != null)
            {
                Destroy(led);
            }
            led = unitSetting.moveObject.AddComponent<LedScript>();
            led.SetParameter(unitSetting, unitSetting.ledSetting);
        }
        exModeChange = false;
        if (!reload)
        {
            // 機構拡張設定
            if (isExMech)
            {
                // 機構拡張
                exModeChange = unitSetting.actionSetting.exModeChange;
                // 揺動機構は指令をダミーの moveObject に載せ、機構がそれを読む方式にした。
                // exModeChange（回転⇔直動の反転）は一方向の機構である揺動には無関係なので無視する。
                // ※既存データは以前の実装の名残で true が入っている（KMXToolが強制ONしていた）。
                //   ここで無視しないと MotionInternal が注入経路のまま transform を書かず、
                //   ダミーに指令が載らないため機構が動かない
                if (unitSetting.exMechSetting.type == 4)
                {
                    exModeChange = false;
                }
                else if (unitSetting.exMechSetting.type == 5)
                {
                    // ピストンクランク機構は外部タグの値もロッドの直動（mm）のまま受ける。モード変更は使わない
                    if (exModeChange)
                    {
                        Debug.LogWarning($"{unitSetting.name}: ピストンクランク機構ではモード変更を使いません");
                    }
                    exModeChange = false;
                }
                SetExMechSetting();
            }
            // センサ生成設定
            if (this.transform.parent != null)
            {
                foreach (var sensor in unitSetting.sensorSettings)
                {
                    if (sensor.isCreate)
                    {
                        // センサ形状生成
                        var o = GlobalScript.CreateSensor(this.transform.parent.gameObject, sensor, "CvSensor");
                        o.transform.parent = unitSetting.unitObject.transform;
                        o.transform.localPosition = new Vector3
                        {
                            x = sensor.pos[0] * transform.localScale.x,
                            y = sensor.pos[2] * transform.localScale.y,
                            z = sensor.pos[1] * transform.localScale.z
                        };
                        o.transform.localEulerAngles = new Vector3
                        {
                            x = sensor.rot[0] * transform.localScale.x,
                            y = sensor.rot[2] * transform.localScale.y,
                            z = sensor.rot[1] * transform.localScale.z
                        };
                        var ss = o.AddComponent<SensorScript>();
                        ss.SetParameter(unitSetting, sensor);
                    }
                    else
                    {
                        // 形状をそのまま使用
                        var ss = unitSetting.moveObject.AddComponent<SensorScript>();
                        ss.SetParameter(unitSetting, sensor);
                        break;
                    }
                }
            }
        }
    }
    #region バケット関連
    /// <summary>
    /// バケットループのポイント作成
    /// </summary>
    private void CreateBacketPathPoints()
    {
        loopPathPoints.Clear();
        loopPathArc.Clear();
        var elements = unitSetting.backetSetting.pathElements;
        if ((elements != null) && (elements.Count >= 2))
        {
            // スプロケット/経由点から経路を自動生成（ベルトモデル不要）
            // 機番に回転があればその座標系でループ面を決める（ワールドの軸だと斜めに置いた機番で面を取り違える）
            CreatePathPointsFromElements(elements, unitSetting.backetSetting.pathReverse, GlobalScript.GetMechFrame(unitSetting.mechId));
            return;
        }
        if (unitSetting.backetSetting.gameObject != null)
        {
            MeshFilter[] meshFilters = unitSetting.backetSetting.gameObject.GetComponentsInChildren<MeshFilter>();
            if (meshFilters.Length > 0)
            {
                if (meshFilters.Length == 1)
                {
                    // ベルト系
                    var vertices = meshFilters[0].sharedMesh.vertices.ToList();
                    var normals = meshFilters[0].sharedMesh.normals.ToList();
                    loopPathPoints.AddRange(ClusterToCenterLine(vertices, normals).Select(v => meshFilters[0].transform.TransformPoint(v)).Select(v => moveObject.transform.InverseTransformPoint(v)));
                    if (loopPathPoints.Count > 4)
                    {
                        var x = loopPathPoints[1].x - loopPathPoints[0].x;
                        var y = loopPathPoints[1].y - loopPathPoints[0].y;
                        var z = loopPathPoints[1].z - loopPathPoints[0].z;
                        var mx = loopPathPoints.Max(d => d.x) - loopPathPoints.Min(d => d.x);
                        var my = loopPathPoints.Max(d => d.y) - loopPathPoints.Min(d => d.y);
                        var mz = loopPathPoints.Max(d => d.z) - loopPathPoints.Min(d => d.z);
                        if ((Math.Abs(x) > Math.Abs(y)) && (Math.Abs(x) > Math.Abs(z)))
                        {
                            // 流れ面がX方向
                            backetDir = x > 0 ? Vector3.right : Vector3.left;
                            if (my > mz)
                            {
                                // 高さ方向がY
                                loopPathPoints = loopPathPoints.Select(v => new Vector3(v.x, v.y, 0)).ToList();
                            }
                            else
                            {
                                // 高さ方向がZ
                                loopPathPoints = loopPathPoints.Select(v => new Vector3(v.x, 0, v.z)).ToList();
                            }
                        }
                        else if ((Math.Abs(y) > Math.Abs(x)) && (Math.Abs(y) > Math.Abs(z)))
                        {
                            // 流れ面がY方向
                            backetDir = y > 0 ? Vector3.up : Vector3.down;
                            if (mx > mz)
                            {
                                // 高さ方向がX
                                loopPathPoints = loopPathPoints.Select(v => new Vector3(v.x, v.y, 0)).ToList();
                            }
                            else
                            {
                                // 高さ方向がZ
                                loopPathPoints = loopPathPoints.Select(v => new Vector3(0, v.y, v.z)).ToList();
                            }
                        }
                        else
                        {
                            // 流れ面がZ方向
                            backetDir = z > 0 ? Vector3.forward : Vector3.back;
                            if (mx > my)
                            {
                                // 高さ方向がX
                                loopPathPoints = loopPathPoints.Select(v => new Vector3(v.x, 0, v.z)).ToList();
                            }
                            else
                            {
                                // 高さ方向がY
                                loopPathPoints = loopPathPoints.Select(v => new Vector3(0, v.y, v.z)).ToList();
                            }
                        }
                    }
                    loopPathPoints.Add(loopPathPoints[0]);
                }
            }
        }
    }

    /// <summary>
    /// セグメント系の種別か（2=リニア：名前で探して展開、3=セグメント：登録モデルをそのまま使う）
    /// どちらも回転させず、ループ面は全セグメントの広がり、中心は外形の中心で決める
    /// </summary>
    protected static bool IsSegmentType(int type)
    {
        return (type == 2) || (type == 3);
    }

    /// <summary>
    /// 種別「リニア」の要素で探すセグメント名（部分一致）。リニアの種類を持つユニットが返す
    /// </summary>
    /// <returns>null=リニアの種類を持たない</returns>
    protected virtual List<string> GetLinearSegmentNames()
    {
        return null;
    }

    /// <summary>
    /// 種別「リニア」の要素を、登録モデル配下（登録モデル自身を含む）の名前が一致するセグメントへ展開する
    /// 展開したセグメントはループ面上の角度順に並べる（外形ラップはループを一周する順を前提にするため）
    /// </summary>
    private List<BacketSetting.PathElement> ExpandLinearElements(List<BacketSetting.PathElement> source, Transform planeFrame)
    {
        var result = new List<BacketSetting.PathElement>();
        foreach (var element in source)
        {
            if (element.type != 2)
            {
                result.Add(element);
                continue;
            }
            if (element.gameObject == null)
            {
                Debug.LogWarning($"リニア経路: {name} 種別「リニア」の要素のモデルが見つかりません");
                continue;
            }
            // 登録モデル（軌道全体）はPrefab非表示時にも表示を維持する
            // （経路に使うのはカーブのセグメントだけだが、直線部も含めて軌道として見せる）
            BacketPathOverlay.KeepVisibleModels.Add(element.gameObject.transform);
            var names = GetLinearSegmentNames();
            if ((names == null) || (names.Count == 0))
            {
                Debug.LogWarning($"リニア経路: {name} リニアの種類に対応するセグメント名がありません（{element.gameObject.name}）");
                continue;
            }
            var matched = element.gameObject.GetComponentsInChildren<Transform>(true)
                .Where(t => names.Any(n => t.name.Contains(n)))
                .ToList();
            // 一致したセグメントの子孫も名前が一致することがある。重複して包まないよう最上位だけ残す
            var matchedSet = new HashSet<Transform>(matched);
            var segments = matched.Where(t =>
            {
                for (var p = t.parent; (p != null) && (p != element.gameObject.transform.parent); p = p.parent)
                {
                    if (matchedSet.Contains(p))
                    {
                        return false;
                    }
                }
                return true;
            }).ToList();
            // 外形の中心（ループ面の座標系）。メッシュのバウンズ8隅から求める
            var centers = new List<Vector3>();
            var all = new Bounds();
            var first = true;
            var valid = new List<Transform>();
            foreach (var seg in segments)
            {
                var b = new Bounds();
                var has = false;
                foreach (var mf in seg.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null)
                    {
                        continue;
                    }
                    var mb = mf.sharedMesh.bounds;
                    for (var k = 0; k < 8; k++)
                    {
                        var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                        var w = mf.transform.TransformPoint(corner);
                        if (planeFrame != null)
                        {
                            w = planeFrame.InverseTransformPoint(w);
                        }
                        if (!has)
                        {
                            b = new Bounds(w, Vector3.zero);
                            has = true;
                        }
                        else
                        {
                            b.Encapsulate(w);
                        }
                    }
                }
                if (!has)
                {
                    continue;
                }
                valid.Add(seg);
                centers.Add(b.center);
                if (first)
                {
                    all = b;
                    first = false;
                }
                else
                {
                    all.Encapsulate(b);
                }
            }
            if (valid.Count == 0)
            {
                Debug.LogWarning($"リニア経路: {name} {element.gameObject.name} の配下にセグメント（{string.Join(",", names)}）が見つかりません");
                continue;
            }
            // 全体の広がりが最小の軸をループ面の法線として、面内の角度順（反時計回り）に並べる
            var size = all.size;
            var axis = ((size.x <= size.y) && (size.x <= size.z)) ? 0 : (size.y <= size.z ? 1 : 2);
            var c2 = To2D(all.center, axis);
            var order = Enumerable.Range(0, valid.Count)
                .OrderBy(i =>
                {
                    var p = To2D(centers[i], axis) - c2;
                    return Mathf.Atan2(p.y, p.x);
                }).ToList();
            foreach (var i in order)
            {
                result.Add(new BacketSetting.PathElement
                {
                    type = 2,
                    path = element.path,
                    offset = element.offset,
                    pos = element.pos,
                    gameObject = valid[i].gameObject,
                });
            }
            Debug.Log($"リニア経路: {name} {element.gameObject.name} からセグメント{valid.Count}個を検出 " +
                      string.Join(" ", order.Select(i => valid[i].name)));
        }
        return result;
    }

    /// <summary>
    /// 経路要素（スプロケット/経由点）から循環経路を生成する
    /// 登録順の中心点を結び、各要素を半径の円弧（外周側）で回る角丸多角形の閉ループを作る
    /// スプロケット2個なら直線2本＋半円2つのスタジアム形になる
    /// 種別「リニア」の要素は登録モデル配下のセグメントへ展開してから同じ方法で包む
    /// </summary>
    /// <param name="sourceElements">経路要素（経路設定の登録順）</param>
    /// <param name="reverse">逆回り</param>
    /// <param name="planeFrame">ループ面を決める座標系（null=ワールド）。リニアは軌道モデルの座標系を渡す</param>
    protected void CreatePathPointsFromElements(List<BacketSetting.PathElement> sourceElements, bool reverse, Transform planeFrame = null)
    {
        // 外形ラップ方式：各要素のメッシュ外形（ループ面に投影した2D凸包）に張ったチェーンとして経路を作る
        // 計算はループ面の座標系（既定はワールド座標(m)）で行い、最後にmoveObjectローカルへ変換する
        // ※ループ面は座標系の軸に平行な面に限る。軌道が斜めに置かれても崩れないよう、リニアは軌道モデルの座標系で計算する
        Vector3 ToFrame(Vector3 w) => planeFrame != null ? planeFrame.InverseTransformPoint(w) : w;
        Vector3 FromFrame(Vector3 f) => planeFrame != null ? planeFrame.TransformPoint(f) : f;
        // 要素の半径オフセット(m)をループ面の座標系の単位へ換算する
        var frameScale = planeFrame != null ? Mathf.Max(planeFrame.lossyScale.x, 1e-9f) : 1f;

        // 種別「リニア」はセグメントへ展開する（スプロケット駆動の登録キーは元のリストのまま使う）
        var elements = ExpandLinearElements(sourceElements, planeFrame);
        if (elements.Count == 0)
        {
            Debug.LogWarning($"経路生成: {name} 有効な経路要素がありません");
            return;
        }

        // 要素ごとの頂点（ワールド）と代表点を収集し、ループ面の法線軸を決める
        var vertsList = new List<List<Vector3>>();
        var repPoints = new List<Vector3>();
        var depthAxis = -1;
        foreach (var element in elements)
        {
            List<Vector3> verts = null;
            var rep = Vector3.zero;
            if (element.gameObject != null)
            {
                var meshFilters = element.gameObject.GetComponentsInChildren<MeshFilter>();
                var bounds = new Bounds();
                var first = true;
                verts = new List<Vector3>();
                foreach (var mf in meshFilters)
                {
                    if (mf.sharedMesh == null)
                    {
                        continue;
                    }
                    foreach (var v in mf.sharedMesh.vertices)
                    {
                        var w = ToFrame(mf.transform.TransformPoint(v));
                        verts.Add(w);
                        if (first)
                        {
                            bounds = new Bounds(w, Vector3.zero);
                            first = false;
                        }
                        else
                        {
                            bounds.Encapsulate(w);
                        }
                    }
                }
                if (verts.Count == 0)
                {
                    verts = null;
                    rep = ToFrame(element.gameObject.transform.position);
                }
                else
                {
                    // 中心はモデルの原点を使う（KMXの共通規約。外形中心は使わない）
                    // ただしセグメント（リニア/セグメント）は原点が回転中心ではないため外形の中心を使う
                    rep = IsSegmentType(element.type) ? bounds.center : ToFrame(element.gameObject.transform.position);
                    if ((depthAxis < 0) && (element.type == 0))
                    {
                        // スプロケットの最薄軸=回転軸=ループ面の法線
                        var size = bounds.size;
                        depthAxis = ((size.x <= size.y) && (size.x <= size.z)) ? 0 : (size.y <= size.z ? 1 : 2);
                    }
                }
            }
            else
            {
                // 手入力座標（KMX座標系X,Y,Z→Unity X,Z,Y。動作部モデル位置からのオフセット）。
                // 軸は機番の軸（機番の初期回転で回す。回転なしは従来どおりワールド軸）
                rep = ToFrame(moveObject.transform.position + GlobalScript.GetMechPose(unitSetting.mechId).rotation * new Vector3(element.pos[0], element.pos[2], element.pos[1]));
            }
            vertsList.Add(verts);
            repPoints.Add(rep);
            // 経路で参照しているモデルはPrefab非表示時にも表示を維持する
            if (element.gameObject != null)
            {
                BacketPathOverlay.KeepVisibleModels.Add(element.gameObject.transform);
            }
        }
        if (depthAxis < 0)
        {
            // セグメントは1個ずつだと最薄軸が法線とは限らないため、全セグメントを合わせた広がりが最小の軸を法線とする
            var linearVerts = vertsList.Where((v, i) => IsSegmentType(elements[i].type) && (v != null)).SelectMany(v => v).ToList();
            if (linearVerts.Count > 0)
            {
                var ex = linearVerts.Max(d => d.x) - linearVerts.Min(d => d.x);
                var ey = linearVerts.Max(d => d.y) - linearVerts.Min(d => d.y);
                var ez = linearVerts.Max(d => d.z) - linearVerts.Min(d => d.z);
                depthAxis = ((ex <= ey) && (ex <= ez)) ? 0 : (ey <= ez ? 1 : 2);
            }
        }
        if (depthAxis < 0)
        {
            // スプロケットモデルがない場合は代表点の広がりが最小の軸を法線とする
            var ex = repPoints.Max(d => d.x) - repPoints.Min(d => d.x);
            var ey = repPoints.Max(d => d.y) - repPoints.Min(d => d.y);
            var ez = repPoints.Max(d => d.z) - repPoints.Min(d => d.z);
            depthAxis = ((ez <= ex) && (ez <= ey)) ? 2 : (((ex <= ey) && (ex <= ez)) ? 0 : 1);
        }
        // ループ面の深さ位置は代表点の平均を維持する
        var depth = depthAxis == 0 ? repPoints.Average(d => d.x) : (depthAxis == 1 ? repPoints.Average(d => d.y) : repPoints.Average(d => d.z));

        // 要素ごとの外形（2D凸包）を作り、オフセットで膨張/収縮する
        var outlines = new List<List<Vector2>>();
        var centroids = new List<Vector2>();
        for (var i = 0; i < elements.Count; i++)
        {
            List<Vector2> outline;
            if (vertsList[i] != null)
            {
                outline = ConvexHull2D(vertsList[i].Select(v => To2D(v, depthAxis)).ToList());
            }
            else
            {
                outline = new List<Vector2> { To2D(repPoints[i], depthAxis) };
            }
            if ((outline.Count == 1) && (elements[i].offset > 1e-6f))
            {
                // 1点要素に丸め半径指定があれば円形の外形にする
                var c = outline[0];
                outline = new List<Vector2>();
                for (var k = 0; k < 36; k++)
                {
                    var ang = k * Mathf.PI * 2f / 36f;
                    outline.Add(c + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * (elements[i].offset / frameScale));
                }
            }
            else if ((outline.Count > 2) && (Math.Abs(elements[i].offset) > 1e-6f))
            {
                // 半径オフセットの膨張/収縮はモデル原点を放射中心にする
                outline = OffsetOutline(outline, elements[i].offset / frameScale, To2D(repPoints[i], depthAxis));
            }
            outlines.Add(outline);
            // 要素の中心はモデル原点（外形重心は使わない）
            centroids.Add(To2D(repPoints[i], depthAxis));
        }
        Debug.Log($"バケット経路生成: {name} 要素数={elements.Count} 法線軸={"XYZ"[depthAxis]} 深さ={depth:F3} " +
                  string.Join(" ", outlines.Select((o, i) => $"[{i}]外形点数={o.Count}/重心={centroids[i]:F3}/幅={(o.Max(p => p.x) - o.Min(p => p.x)):F3}x{(o.Max(p => p.y) - o.Min(p => p.y)):F3}")));

        // 巻き方向（外形重心の符号付き面積。2要素では0になるので正扱い）
        var n = outlines.Count;
        var area = 0f;
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            area += centroids[i].x * centroids[j].y - centroids[j].x * centroids[i].y;
        }
        var winding = area >= 0f ? 1 : -1;

        // スプロケット回転の登録（搬送に同期して見た目を回す）
        // 同一経路を複数ユニットが参照する場合（前爪/後爪・同期ユニット等）は先勝ちで1本化する
        sprockets.Clear();
        var staleDrivers = sprocketDrivers.Where(kv => (kv.Value == null) || (kv.Value == this)).Select(kv => kv.Key).ToList();
        foreach (var key in staleDrivers)
        {
            sprocketDrivers.Remove(key);
        }
        if (!sprocketDrivers.TryGetValue(sourceElements, out var spDriver) || (spDriver == null))
        {
            sprocketDrivers[sourceElements] = this;
            // 2D平面のCCW回転が対応するワールド軸まわりの符号（(x,z)平面のCCWは-Y回り）
            var axisSign = depthAxis == 1 ? -1f : 1f;
            var axisWorld = depthAxis == 0 ? Vector3.right : (depthAxis == 1 ? Vector3.up : Vector3.forward);
            if (planeFrame != null)
            {
                axisWorld = planeFrame.TransformDirection(axisWorld);
            }
            for (var i = 0; i < elements.Count; i++)
            {
                if ((elements[i].type != 0) || (elements[i].gameObject == null) || (outlines[i].Count < 3))
                {
                    continue;
                }
                // ピッチ円半径 = 外形ラップ点の重心からの平均距離（チェーンが乗る半径）
                var radius = outlines[i].Average(p => Vector2.Distance(p, centroids[i]));
                if (radius < 1e-4f)
                {
                    continue;
                }
                var t = elements[i].gameObject.transform;
                sprockets.Add(new SprocketInfo
                {
                    obj = elements[i].gameObject,
                    centerLocal = moveObject.transform.InverseTransformPoint(FromFrame(To3D(centroids[i], depthAxis, depth))),
                    axisLocal = moveObject.transform.InverseTransformDirection(axisWorld),
                    radius = radius,
                    sign = winding * axisSign,
                    basePosLocal = moveObject.transform.InverseTransformPoint(t.position),
                    baseRotLocal = Quaternion.Inverse(moveObject.transform.rotation) * t.rotation,
                });
            }
        }

        // 隣接要素間の共通接線（進行方向に対し両外形が内側に来る接線）を求める
        var tOutIdx = new int[n];
        var tInIdx = new int[n];
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            if (n == 1)
            {
                // 要素1個（ループ全体が1つのセグメント等）は外形を一周する
                var cnt1 = outlines[0].Count;
                tInIdx[0] = 0;
                tOutIdx[0] = ((-winding) % cnt1 + cnt1) % cnt1;
                break;
            }
            if (!FindTangent(outlines[i], outlines[j], winding, out var ai, out var bj))
            {
                // 接線が見つからない（外形同士が重なっている等）場合は相手側重心に最も近い頂点で代用
                ai = NearestIndex(outlines[i], centroids[j]);
                bj = NearestIndex(outlines[j], centroids[i]);
                Debug.LogWarning($"バケット経路生成: {name} 要素{i}→{j}の接線が見つからないため近似します（外形が重なっていないか確認してください）");
            }
            tOutIdx[i] = ai;
            tInIdx[j] = bj;
        }

        // 到着接点→出発接点まで外形の縁に沿って歩く（要素間の直線は隣接する縁の端点間で自動的にできる）
        var points = new List<Vector2>();
        // 各点がどの要素の外形上か（同じ要素の点同士の区間=カーブ、要素をまたぐ区間=直線）
        var pointElems = new List<int>();
        for (var i = 0; i < n; i++)
        {
            var outline = outlines[i];
            var cnt = outline.Count;
            var idx = tInIdx[i];
            for (var guard = 0; guard <= cnt; guard++)
            {
                points.Add(outline[idx]);
                pointElems.Add(i);
                if (idx == tOutIdx[i])
                {
                    break;
                }
                idx = (idx + winding + cnt) % cnt;
            }
        }

        // 経路の内訳（直線=要素間の接線、カーブ=要素の外形に沿って回る区間）。周長設定・オフセット調整の目安
        {
            var mm = frameScale * 1000f;
            var arcTexts = new List<string>();
            var lineTexts = new List<string>();
            var arcSum = 0f;
            var lineSum = 0f;
            for (var i = 0; i < n; i++)
            {
                var outline = outlines[i];
                var cnt = outline.Count;
                var idx = tInIdx[i];
                var arc = 0f;
                for (var guard = 0; (guard < cnt) && (idx != tOutIdx[i]); guard++)
                {
                    var next = (idx + winding + cnt) % cnt;
                    arc += Vector2.Distance(outline[idx], outline[next]);
                    idx = next;
                }
                arcSum += arc;
                arcTexts.Add($"[{i}]={arc * mm:F1}");
                if (n > 1)
                {
                    var j = (i + 1) % n;
                    var line = Vector2.Distance(outline[tOutIdx[i]], outlines[j][tInIdx[j]]);
                    lineSum += line;
                    lineTexts.Add($"[{i}→{j}]={line * mm:F1}");
                }
            }
            Debug.Log($"経路内訳: {name} 直線 {string.Join(" ", lineTexts)} 計={lineSum * mm:F1}mm / " +
                      $"カーブ {string.Join(" ", arcTexts)} 計={arcSum * mm:F1}mm / 合計={(lineSum + arcSum) * mm:F1}mm");
        }

        // 3D（ワールド）に戻してmoveObjectローカルへ変換し、閉ループにする
        loopPathArc.Clear();
        var lastElem = -1;
        var firstElem = pointElems.Count > 0 ? pointElems[0] : -1;
        for (var k = 0; k < points.Count; k++)
        {
            var v = moveObject.transform.InverseTransformPoint(FromFrame(To3D(points[k], depthAxis, depth)));
            if ((loopPathPoints.Count == 0) || (Vector3.Distance(loopPathPoints[loopPathPoints.Count - 1], v) > 1e-6f))
            {
                if (loopPathPoints.Count > 0)
                {
                    loopPathArc.Add(lastElem == pointElems[k]);
                }
                loopPathPoints.Add(v);
            }
            // 重なって省いた点でも所属は更新する（次の区間の種類は新しい要素側で決まる）
            lastElem = pointElems[k];
        }
        if (loopPathPoints.Count < 2)
        {
            loopPathPoints.Clear();
            loopPathArc.Clear();
            return;
        }
        // 流れ方向（最初の要素間直線の主軸）
        var dir3 = FromFrame(To3D(outlines[1 % n][tInIdx[1 % n]], depthAxis, depth)) - FromFrame(To3D(outlines[0][tOutIdx[0]], depthAxis, depth));
        if (dir3 == Vector3.zero)
        {
            dir3 = loopPathPoints[1] - loopPathPoints[0];
        }
        if ((Math.Abs(dir3.x) >= Math.Abs(dir3.y)) && (Math.Abs(dir3.x) >= Math.Abs(dir3.z)))
        {
            backetDir = dir3.x > 0 ? Vector3.right : Vector3.left;
        }
        else if (Math.Abs(dir3.y) >= Math.Abs(dir3.z))
        {
            backetDir = dir3.y > 0 ? Vector3.up : Vector3.down;
        }
        else
        {
            backetDir = dir3.z > 0 ? Vector3.forward : Vector3.back;
        }
        loopPathPoints.Add(loopPathPoints[0]);
        // 閉じる区間（末尾→先頭）。要素1個なら外形上、それ以外は最後の要素→最初の要素の直線
        loopPathArc.Add(lastElem == firstElem);
        if (reverse)
        {
            // 逆回り：点列を反転して進行方向を逆にする（閉ループなので先頭/末尾の一致は保たれる）
            loopPathPoints.Reverse();
            loopPathArc.Reverse();
            backetDir = -backetDir;
        }
    }

    /// <summary>
    /// ループ面の2D座標へ変換（depthAxis=法線軸 0:X 1:Y 2:Z）
    /// </summary>
    private static Vector2 To2D(Vector3 v, int depthAxis)
    {
        return depthAxis == 0 ? new Vector2(v.y, v.z) : (depthAxis == 1 ? new Vector2(v.x, v.z) : new Vector2(v.x, v.y));
    }

    /// <summary>
    /// 2D座標をループ面の3D座標へ戻す（深さ成分=depth）
    /// </summary>
    private static Vector3 To3D(Vector2 v, int depthAxis, float depth)
    {
        return depthAxis == 0 ? new Vector3(depth, v.x, v.y) : (depthAxis == 1 ? new Vector3(v.x, depth, v.y) : new Vector3(v.x, v.y, depth));
    }

    /// <summary>
    /// 2D凸包を求める（Andrewのmonotone chain、反時計回り）
    /// </summary>
    private static List<Vector2> ConvexHull2D(List<Vector2> pts)
    {
        var sorted = pts.OrderBy(p => p.x).ThenBy(p => p.y).ToList();
        // 同一点の除去
        var uniq = new List<Vector2>();
        foreach (var p in sorted)
        {
            if ((uniq.Count == 0) || (Vector2.Distance(uniq[uniq.Count - 1], p) > 1e-7f))
            {
                uniq.Add(p);
            }
        }
        if (uniq.Count <= 2)
        {
            return uniq;
        }
        var hull = new List<Vector2>();
        // 下側凸包
        foreach (var p in uniq)
        {
            while ((hull.Count >= 2) && (Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0f))
            {
                hull.RemoveAt(hull.Count - 1);
            }
            hull.Add(p);
        }
        // 上側凸包
        var lowerCount = hull.Count + 1;
        for (var i = uniq.Count - 2; i >= 0; i--)
        {
            var p = uniq[i];
            while ((hull.Count >= lowerCount) && (Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0f))
            {
                hull.RemoveAt(hull.Count - 1);
            }
            hull.Add(p);
        }
        hull.RemoveAt(hull.Count - 1);
        return hull;
    }

    /// <summary>
    /// 外積（o→a と o→b）
    /// </summary>
    private static float Cross(Vector2 o, Vector2 a, Vector2 b)
    {
        return (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
    }

    /// <summary>
    /// 外形頂点の重心
    /// </summary>
    private static Vector2 Centroid(List<Vector2> pts)
    {
        return new Vector2(pts.Average(p => p.x), pts.Average(p => p.y));
    }

    /// <summary>
    /// 外形をオフセットぶん膨張/収縮する（重心から放射方向へ移動する近似）
    /// </summary>
    private static List<Vector2> OffsetOutline(List<Vector2> outline, float offset, Vector2 center)
    {
        // 放射中心はモデル原点（呼び出し側から渡す。外形重心は使わない）
        var c = center;
        var result = new List<Vector2>();
        foreach (var p in outline)
        {
            var dir = p - c;
            var len = dir.magnitude;
            if (len < 1e-6f)
            {
                result.Add(p);
                continue;
            }
            result.Add(c + dir / len * Mathf.Max(0f, len + offset));
        }
        return result;
    }

    /// <summary>
    /// 凸外形A→Bの共通接線を求める（進行方向に対し両外形が内側=windingの側に来るもの）
    /// </summary>
    private static bool FindTangent(List<Vector2> a, List<Vector2> b, int winding, out int ai, out int bi)
    {
        ai = 0;
        bi = 0;
        var best = float.MaxValue;
        var found = false;
        for (var i = 0; i < a.Count; i++)
        {
            for (var j = 0; j < b.Count; j++)
            {
                var dir = b[j] - a[i];
                var len = dir.magnitude;
                if (len < 1e-9f)
                {
                    continue;
                }
                // 許容誤差：接線から0.1mmまでのはみ出しは無視
                var eps = len * 1e-4f;
                var ok = true;
                foreach (var p in a)
                {
                    if ((dir.x * (p.y - a[i].y) - dir.y * (p.x - a[i].x)) * winding < -eps)
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok)
                {
                    continue;
                }
                foreach (var p in b)
                {
                    if ((dir.x * (p.y - a[i].y) - dir.y * (p.x - a[i].x)) * winding < -eps)
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok && (len < best))
                {
                    best = len;
                    ai = i;
                    bi = j;
                    found = true;
                }
            }
        }
        return found;
    }

    /// <summary>
    /// 経路上の姿勢を作る（経路接線を前方、ループ中心から外向きの接線直交成分を上とする）
    /// </summary>
    private Quaternion PathRotation(Vector3 pos, Vector3 dir)
    {
        var up = pos - backetCenter;
        up -= dir * Vector3.Dot(up, dir);
        if (up.sqrMagnitude < 1e-12f)
        {
            up = Vector3.up;
        }
        return Quaternion.LookRotation(dir, up.normalized);
    }

    /// <summary>
    /// 指定点に最も近い外形頂点の番号
    /// </summary>
    private static int NearestIndex(List<Vector2> outline, Vector2 target)
    {
        var index = 0;
        var best = float.MaxValue;
        for (var i = 0; i < outline.Count; i++)
        {
            var d = Vector2.SqrMagnitude(outline[i] - target);
            if (d < best)
            {
                best = d;
                index = i;
            }
        }
        return index;
    }

    /// <summary>
    /// バケットオブジェクト作成
    /// </summary>
    private void CreateBacketObject()
    {
        // 再Setup時の残骸をクリア（紐づけワーク・手放し後ワーク・プッシャー状態）
        backetWorks.Clear();
        freeWorks.Clear();
        pusherPrevFront.Clear();
        pusherFlowSign.Clear();
        pusherPrevLat.Clear();
        pusherLatSign.Clear();
        pusherRefs.Clear();
        pushersResolved = false;
        pusherTracking = false;
        rendCache.Clear();
        mfCache.Clear();
        // 移管先探索用の登録簿へ登録（破棄済みの残骸も掃除）
        backetUnits.RemoveAll(d => d == null);
        if (!backetUnits.Contains(this))
        {
            backetUnits.Add(this);
        }
        // 既存の動作オブジェクトを無効化
        moveObject.SetActive(false);
        if (loopPathPoints.Count <= 4)
        {
            Debug.LogWarning($"バケット生成: {name} 経路点数が不足しています（{loopPathPoints.Count}点）");
        }
        if (loopPathPoints.Count > 4)
        {
            // パスの総距離を計算
            float totalLength = 0f;
            for (int i = 0; i < loopPathPoints.Count - 1; i++)
            {
                totalLength += Vector3.Distance(loopPathPoints[i], loopPathPoints[i + 1]);
            }
            // バケット間隔（経路点はmoveObjectローカル単位のため、スケールぶん換算する）
            backetScale = moveObject.transform.lossyScale.x;
            if (backetScale < 1e-9f)
            {
                backetScale = 1f;
            }
            backetPitch = unitSetting.backetSetting.pitch / 1000f / backetScale;
            backetOffset = unitSetting.backetSetting.offset / 1000f / backetScale;
            /*
            backetLength = unitSetting.backetSetting.count * unitSetting.backetSetting.pitch / 1000f;
            backetCountMax = (int)Math.Round(backetLength / backetPitch);
            */
            backetPathLength = totalLength;
            if (unitSetting.backetSetting.loopLength > 0f)
            {
                // 周長指定あり：この距離でちょうど1周して初期位置に戻る（幾何経路長との差は経路上に均等配分される）
                backetLength = unitSetting.backetSetting.loopLength / 1000f / backetScale;
                backetCountMax = (int)Math.Round(unitSetting.backetSetting.loopLength / unitSetting.backetSetting.pitch);
            }
            else
            {
                backetCountMax = (int)Math.Round(totalLength / backetPitch);
                backetLength = backetCountMax * backetPitch;
            }
            // カーブ吸収：直線はそのまま、周長との差をカーブ区間だけで吸収する換算表（作れなければ均等配分）
            backetScaler = null;
            if (unitSetting.backetSetting.loopScaling && unitSetting.backetSetting.loopCurveScaling && (unitSetting.backetSetting.loopLength > 0f))
            {
                backetScaler = LoopScaler.Build(loopPathPoints, loopPathArc, backetLength, name, backetScale);
            }
            backetCenter = new Vector3(loopPathPoints.Average(d => d.x), loopPathPoints.Average(d => d.y), loopPathPoints.Average(d => d.z));
            // 設計位置（moveObjectローカル原点）に最も近い経路上の点を探し、その姿勢を基準にする
            // （基準位置ではバケットが元モデルと同じ向きになり、経路に沿って回転していく）
            var accumulated = 0f;
            var bestDistance = float.MaxValue;
            var bestOffset = 0f;
            for (int i = 0; i < loopPathPoints.Count - 1; i++)
            {
                var a = loopPathPoints[i];
                var ab = loopPathPoints[i + 1] - a;
                var segLen = ab.magnitude;
                if (segLen > 1e-9f)
                {
                    var t = Mathf.Clamp01(Vector3.Dot(-a, ab) / (segLen * segLen));
                    var d = (a + ab * t).sqrMagnitude;
                    if (d < bestDistance)
                    {
                        bestDistance = d;
                        bestOffset = accumulated + segLen * t;
                    }
                }
                accumulated += segLen;
            }
            GetPositionOnPath(bestOffset, out Vector3 basePos, out Vector3 baseDir);
            backetBaseRot = baseDir != Vector3.zero ? PathRotation(basePos, baseDir) : Quaternion.identity;
            backetBasePos = basePos;
            var count = unitSetting.backetSetting.count == 0 ? backetCountMax : unitSetting.backetSetting.count;
            Debug.Log($"バケット生成: {name} 経路長={totalLength:F3} ピッチ={backetPitch:F3} スケール={backetScale:F4} 生成数={count}(最大{backetCountMax}) 表示={unitSetting.backetSetting.visible}");
            // 画面オーバーレイ（Ctrl+Shift押下中表示）へ幾何周長(mm)を登録：周長設定の値決めに使う
            // ※同期ユニットは同期元と同じ経路のため重複登録しない
            if (syncMasterSetting == null)
            {
                BacketPathOverlay.Register(name, unitSetting.backetSetting.pathName,
                    totalLength * backetScale * 1000f, unitSetting.backetSetting.loopLength);
            }
            if (count <= 0)
            {
                Debug.LogWarning($"バケット生成: {name} 生成数が0です（経路長とバケットピッチの設定を確認してください）");
            }
            for (var i = 0; i < count; i++)
            {
                var backet = new BacketInfo
                {
                    // 親を指定して複製する（親なし複製だと祖先のスケールが失われ、巨大なクローンになる）
                    obj = unitSetting.backetSetting.visible ? Instantiate(moveObject, moveObject.transform.parent) : new GameObject(),
                    offset = backetPitch * i,
                    unit = this,
                };
                if (!unitSetting.backetSetting.visible)
                {
                    backet.obj.transform.parent = moveObject.transform.parent;
                }
                else
                {
                    // クローンにも元モデルの設計パス（prefab内パス）を引き継ぐ
                    // （アセンブリ表示のダブルクリックコピーでKMXToolへ貼り付けられるように）
                    CopyDesignPaths(moveObject.transform, backet.obj.transform);
                }
                // パス上のその距離の位置を取得（経路点はmoveObjectローカルなのでmoveObject基準でワールドへ変換）
                GetPositionOnLoop(backet.offset, out Vector3 pos, out Vector3 dir);
                // 基準姿勢からの相対回転（常に上向き時は姿勢を変えない）
                var delta = ((dir != Vector3.zero) && !unitSetting.backetSetting.upright)
                    ? PathRotation(pos, dir) * Quaternion.Inverse(backetBaseRot)
                    : Quaternion.identity;
                // モデル原点と経路取付点のオフセット（設計位置での関係）を維持して配置する
                backet.obj.transform.position = moveObject.transform.TransformPoint(pos - delta * backetBasePos);
                backet.obj.transform.rotation = moveObject.transform.rotation * delta;
                backet.obj.SetActive(true);
                backets.Add(backet);
            }
            // 初期値セット
            MoveBacket(0);
            // 経路ライン（Ctrl+Shift押下中のみ表示）を生成：ビルド版でも経路を目視確認できるようにする
            // ※バケットのクローン生成後に作る（moveObjectの子にするため、先に作るとクローンへ複製されてしまう）
            // ※同期ユニットは同期元と同じ経路のため経路(黄)は生成しない（二重表示防止）。
            //   ただしワーク搬送区間(シアン)は同期ユニット側の設定なので、それだけは表示する
            CreatePathLine(carryOnly: syncMasterSetting != null);
        }
    }

    /// <summary>
    /// バケット向けワーク削除範囲の確認表示を、発動する経路上の固定位置に生成する。
    /// 位置＝経路開始（開始オフセット込み）からバケット番号×ピッチ進んだ地点のバケット基準位置＋設定オフセット。
    /// 実際の削除はその番号のスロットにいるバケット基準で発動するため、バケットはこの球の位置（〜1ピッチ先まで）で削除される。
    /// </summary>
    /// <summary>
    /// バケット削除の発動位置（経路上の固定点・ワールド）を算出する。
    /// 位置＝経路開始（開始オフセット込み）からバケット番号×ピッチ進んだスロット先頭のバケット基準位置＋設定オフセット（バケット姿勢基準・実寸m）。
    /// </summary>
    private bool TryGetBacketDeletePoint(WorkDeleteSetting wk, out Vector3 center, out Quaternion rot)
    {
        center = Vector3.zero;
        rot = Quaternion.identity;
        if ((loopPathPoints.Count < 2) || (backetPitch <= 0f))
        {
            return false;
        }
        if (UsesPusherFeed)
        {
            // プッシャー搬送方式: ワークはスロットに紐づかないため、削除位置は経路座標で指定する。
            // X=経路開始基準の弧長(実寸m。2000mmなら2)、Y/Z=その地点の接線フレーム基準オフセット(実寸m)
            var p = Mathf.Repeat(wk.pos[0] / backetScale, backetLength);
            GetPathFrame(p, out var fp, out var fr, out _);
            center = fp + fr * new Vector3(0f, wk.pos[1], wk.pos[2]);
            rot = fr;
            return true;
        }
        if (wk.backetno < 0)
        {
            Debug.LogWarning($"バケット削除: {name} バケット番号が未設定のため発動しません（タグ={wk.tag}）");
            return false;
        }
        // 指定スロット先頭の経路位置とバケット姿勢を求める（バケット配置と同じ計算）
        GetPositionOnLoop(wk.backetno * backetPitch, out Vector3 pos, out Vector3 dir);
        var delta = ((dir != Vector3.zero) && !unitSetting.backetSetting.upright)
            ? PathRotation(pos, dir) * Quaternion.Inverse(backetBaseRot)
            : Quaternion.identity;
        var basePos = moveObject.transform.TransformPoint(pos - delta * backetBasePos);
        rot = moveObject.transform.rotation * delta;
        center = basePos + rot * new Vector3(wk.pos[0], wk.pos[1], wk.pos[2]);
        return true;
    }

    private void CreateBacketDeleteZone(WorkDeleteSetting wk)
    {
        if ((wk.distance <= 0f) || !wk.isFixedPos)
        {
            return;
        }
        if (!TryGetBacketDeletePoint(wk, out var center, out var baseRot))
        {
            return;
        }
        var parent = moveObject.transform.parent;
        var zoneName = $"WorkDeleteZone_{unitSetting.name}_{wk.tag}_{wk.backetno}";
        var old = parent != null ? parent.Find(zoneName) : null;
        if (old != null)
        {
            Destroy(old.gameObject);
        }
        var zone = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        zone.name = zoneName;
        var col = zone.GetComponent<Collider>();
        if (col != null)
        {
            Destroy(col);
        }
        zone.transform.SetParent(parent, false);
        zone.transform.position = center;
        zone.transform.rotation = baseRot;
        // 親スケールを打ち消して実寸（直径=範囲×2）で表示する
        var ls = parent != null ? parent.lossyScale : Vector3.one;
        zone.transform.localScale = new Vector3(
            wk.distance * 2f / Mathf.Max(Mathf.Abs(ls.x), 1e-6f),
            wk.distance * 2f / Mathf.Max(Mathf.Abs(ls.y), 1e-6f),
            wk.distance * 2f / Mathf.Max(Mathf.Abs(ls.z), 1e-6f));
        var rend = zone.GetComponent<Renderer>();
        if (rend != null)
        {
            rend.sharedMaterial = SafetyZoneScript.MakeZoneMaterial(new Color(1f, 0.2f, 0.2f, 0.3f));
        }
        zone.SetActive(false);
        BacketPathOverlay.RegisterLine($"{zoneName}_{zone.GetInstanceID()}", zone);
    }

    /// <summary>経路確認ライン（表示切替はBacketPathOverlayが行う）</summary>
    private GameObject pathLineObj;

    /// <summary>
    /// 経路ラインを生成する（LineRenderer実描画。ギズモと違いビルド版でも見える）
    /// </summary>
    private void CreatePathLine(bool carryOnly = false)
    {
        if (pathLineObj != null)
        {
            Destroy(pathLineObj);
            pathLineObj = null;
        }
        if (loopPathPoints == null || loopPathPoints.Count < 2)
        {
            return;
        }
        var carryEndMm = unitSetting.backetSetting.carryEnd;
        var hasCarry = (carryEndMm > 0f) && (backetScale > 0f) && (backetLength > 0f);
        if (carryOnly && !hasCarry)
        {
            return;
        }
        pathLineObj = new GameObject($"BacketPathLine_{name}");
        // moveObject 本体はバケット生成時に無効化されるため、その親にぶら下げて
        // moveObject と同じローカル変換を複製する（経路点は moveObject ローカルのまま使える）
        pathLineObj.transform.SetParent(moveObject.transform.parent, false);
        pathLineObj.transform.localPosition = moveObject.transform.localPosition;
        pathLineObj.transform.localRotation = moveObject.transform.localRotation;
        pathLineObj.transform.localScale = moveObject.transform.localScale;
        if (!carryOnly)
        {
            var lr = pathLineObj.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.loop = false;   // 経路点は終端に始点を追加済み（閉ループ）のため不要
            lr.numCornerVertices = 0;
            lr.numCapVertices = 0;
            // 幅はワールド単位（useWorldSpace=falseでもtransformスケールは掛からない）：実寸約2mm
            lr.widthMultiplier = 0.002f;
            var mat = MakePathLineMaterial(Color.yellow);
            if (mat != null)
            {
                lr.sharedMaterial = mat;
                lr.startColor = Color.yellow;
                lr.endColor = Color.yellow;
            }
            lr.positionCount = loopPathPoints.Count;
            lr.SetPositions(loopPathPoints.ToArray());
        }
        // ワーク搬送終了位置（carryEnd mm）をシアンの球マーカーで表示する
        if (hasCarry)
        {
            var pEnd = Mathf.Repeat(carryEndMm / (backetScale * 1000f), backetLength);
            GetPositionOnLoop(pEnd, out var ep, out _);
            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "CarryEndMarker";
            Destroy(marker.GetComponent<Collider>());
            marker.transform.SetParent(pathLineObj.transform, false);
            marker.transform.localPosition = ep;
            // 直径はワールド実寸で約50mm（親のスケールを打ち消す）
            var ls = pathLineObj.transform.lossyScale;
            marker.transform.localScale = new Vector3(
                0.05f / Mathf.Max(Mathf.Abs(ls.x), 1e-6f),
                0.05f / Mathf.Max(Mathf.Abs(ls.y), 1e-6f),
                0.05f / Mathf.Max(Mathf.Abs(ls.z), 1e-6f));
            var cmat = MakePathLineMaterial(Color.cyan);
            if (cmat != null)
            {
                marker.GetComponent<Renderer>().sharedMaterial = cmat;
            }
        }
        pathLineObj.SetActive(false);
        BacketPathOverlay.RegisterLine(name, pathLineObj);
    }

    /// <summary>経路ライン用マテリアル（URP Unlit。安全ゾーンの枠線と同方式）</summary>
    protected static Material MakePathLineMaterial(Color col)
    {
        var sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (sh == null) { sh = Shader.Find("Sprites/Default"); }
        if (sh == null) { return null; }
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) { m.SetColor("_BaseColor", col); }
        if (m.HasProperty("_Color")) { m.SetColor("_Color", col); }
        return m;
    }

    /// <summary>
    /// コンベアライン算出(Y方向は無視)
    /// </summary>
    /// <param name="verts"></param>
    /// <param name="count"></param>
    /// <returns></returns>
    private List<Vector3> ClusterToCenterLine(List<Vector3> verts, List<Vector3> norms)
    {
        float minX = verts.Min(v => v.x);
        float maxX = verts.Max(v => v.x);
        float minZ = verts.Min(v => v.z);
        float maxZ = verts.Max(v => v.z);
        float tolerance = 0.0001f; // 許容誤差（必要に応じて調整）

        List<Vector3> tmpV = new List<Vector3>();
        List<Vector3> tmpN = new List<Vector3>(); // 対応する法線も一緒に取得

        var isXDirection = Mathf.Abs(maxX - minX) > Mathf.Abs(maxZ - minZ);

        for (int i = 0; i < verts.Count; i++)
        {
            if (isXDirection)
            {
                if (Mathf.Abs(verts[i].z - maxZ) < tolerance)
                {
                    tmpV.Add(verts[i]);
                    tmpN.Add(norms[i]);
                }
            }
            else
            {
                if (Mathf.Abs(verts[i].x - maxX) < tolerance)
                {
                    tmpV.Add(verts[i]);
                    tmpN.Add(norms[i]);
                }
            }
        }

        // 円弧の中心をvertsから算出
        Vector3 center = new Vector3(verts.Average(v => v.x), 0f, verts.Average(v => v.z));

        // 法線が中心から外向きの頂点だけ抽出
        var outerVerts = new List<Vector3>();
        for (int i = 0; i < tmpV.Count; i++)
        {
            // 中心→頂点の方向ベクトル（XZ平面）
            Vector3 toVertex = new Vector3(
                tmpV[i].x - center.x,
                0f,
                tmpV[i].z - center.z
            ).normalized;

            // 法線もXZ平面に投影
            Vector3 normal = new Vector3(tmpN[i].x, 0f, tmpN[i].z).normalized;

            // 内積が正 = 法線が外向き = 外側の頂点
            if (Vector3.Dot(toVertex, normal) > 0.5f)
            {
                outerVerts.Add(tmpV[i]);
            }
        }

        // 開始点取得
        var firstPoint = outerVerts.OrderBy(v => isXDirection ? (isBacketRvs ? Math.Abs(v.x) : v.x) : (isBacketRvs ? Math.Abs(v.z) : v.z)).OrderByDescending(v => v.y).First();
        center = new Vector3(isXDirection ? outerVerts.Average(v => v.x) : 0f, verts.Average(v => v.y), !isXDirection ? outerVerts.Average(v => v.z) : 0f);
        var result = isBacketRvs ? outerVerts.OrderBy(v => Mathf.Atan2(v.y - center.y, isXDirection ? v.x - center.x : v.z - center.z)).ToList() : outerVerts.OrderByDescending(v => Mathf.Atan2(v.y - center.y, isXDirection ? v.x - center.x : v.z - center.z)).ToList();

        var index = result.IndexOf(firstPoint);
        return result.Skip(index).Concat(result.Take(index)).ToList();
    }

    /// <summary>
    /// 周長基準の位置（名目）と経路距離（幾何）の換算表（カーブ吸収）
    /// 直線区間は1:1のまま、周長と経路長の差をカーブ区間（要素の外形に沿う区間）だけに配分する
    /// 単位は経路点の座標系（moveObjectローカル）
    /// </summary>
    protected class LoopScaler
    {
        /// <summary>区間の始点での累積名目距離（要素数=区間数+1）</summary>
        private float[] nomAcc;
        /// <summary>区間の始点での累積経路距離（要素数=区間数+1）</summary>
        private float[] geoAcc;

        /// <summary>
        /// 換算表を作る。区間の種類が分からない・カーブがない・周長が直線の合計以下のときは null（均等配分に戻す）
        /// </summary>
        /// <param name="points">閉ループの経路点（末尾=先頭）</param>
        /// <param name="arcs">各区間がカーブか（points[i]→[i+1]）</param>
        /// <param name="nominalTotal">周長（経路点の座標系の単位）</param>
        /// <param name="unitName">ログ用のユニット名</param>
        /// <param name="scale">経路点の座標系→ワールド(m)換算（ログ用）</param>
        public static LoopScaler Build(List<Vector3> points, List<bool> arcs, float nominalTotal, string unitName, float scale)
        {
            var segs = points.Count - 1;
            if ((segs < 1) || (arcs == null) || (arcs.Count != segs))
            {
                Debug.LogWarning($"カーブ吸収: {unitName} 区間の種類が分からない経路のため均等配分にします");
                return null;
            }
            var straight = 0f;
            var arc = 0f;
            for (var i = 0; i < segs; i++)
            {
                var len = Vector3.Distance(points[i], points[i + 1]);
                if (arcs[i])
                {
                    arc += len;
                }
                else
                {
                    straight += len;
                }
            }
            if (arc < 1e-9f)
            {
                Debug.LogWarning($"カーブ吸収: {unitName} カーブ区間がないため均等配分にします");
                return null;
            }
            var k = (nominalTotal - straight) / arc;
            if (k <= 0f)
            {
                Debug.LogWarning($"カーブ吸収: {unitName} 周長が直線部の合計（{straight * scale * 1000f:F1}mm）以下のため均等配分にします");
                return null;
            }
            var scaler = new LoopScaler
            {
                nomAcc = new float[segs + 1],
                geoAcc = new float[segs + 1],
            };
            for (var i = 0; i < segs; i++)
            {
                var len = Vector3.Distance(points[i], points[i + 1]);
                scaler.geoAcc[i + 1] = scaler.geoAcc[i] + len;
                scaler.nomAcc[i + 1] = scaler.nomAcc[i] + (arcs[i] ? len * k : len);
            }
            Debug.Log($"カーブ吸収: {unitName} 直線={straight * scale * 1000f:F1}mm カーブ(外形)={arc * scale * 1000f:F1}mm " +
                      $"→ カーブ(周長基準)={(nominalTotal - straight) * scale * 1000f:F1}mm 倍率={k:F4}");
            return scaler;
        }

        /// <summary>名目距離→経路距離</summary>
        public float ToGeom(float nominal)
        {
            return Map(nomAcc, geoAcc, nominal);
        }

        /// <summary>経路距離→名目距離</summary>
        public float ToNominal(float geom)
        {
            return Map(geoAcc, nomAcc, geom);
        }

        private static float Map(float[] from, float[] to, float v)
        {
            var total = from[from.Length - 1];
            v = Mathf.Repeat(v, total);
            // v を含む区間を二分探索
            var lo = 0;
            var hi = from.Length - 2;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (from[mid] <= v)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            var span = from[lo + 1] - from[lo];
            var t = span > 1e-12f ? (v - from[lo]) / span : 0f;
            return to[lo] + (to[lo + 1] - to[lo]) * t;
        }
    }

    /// <summary>
    /// ループ上のポイント取得
    /// 既定：名目距離（周長基準）をそのまま経路距離として使い、幾何経路長を超えたら先頭へ戻る
    /// 周長スケーリングON：周長と経路長の差を経路上に均等配分する（名目距離→経路距離を比例換算）
    /// </summary>
    private void GetPositionOnLoop(float distance, out Vector3 pos, out Vector3 dir)
    {
        float geom;
        if (unitSetting.backetSetting.loopScaling && (backetLength > 1e-9f))
        {
            geom = backetScaler != null ? backetScaler.ToGeom(distance) : distance / backetLength * backetPathLength;
        }
        else
        {
            geom = distance;
        }
        // 経路の開始位置オフセット（この経路を参照する全ユニットに効く）
        geom += unitSetting.backetSetting.pathStartOffset / backetScale;
        if (backetPathLength > 1e-9f)
        {
            geom %= backetPathLength;
            if (geom < 0f)
            {
                geom += backetPathLength;
            }
        }
        GetPositionOnPath(geom, out pos, out dir);
    }

    /// <summary>
    /// パス上のポイント取得
    /// </summary>
    /// <param name="path"></param>
    /// <param name="distance"></param>
    /// <param name="pos"></param>
    /// <param name="dir"></param>
    private void GetPositionOnPath(float distance, out Vector3 pos, out Vector3 dir)
    {
        float accumulated = 0f;

        for (int i = 0; i < loopPathPoints.Count - 1; i++)
        {
            float segLen = Vector3.Distance(loopPathPoints[i], loopPathPoints[i + 1]);

            if (accumulated + segLen >= distance)
            {
                float t = (distance - accumulated) / segLen;
                pos = Vector3.Lerp(loopPathPoints[i], loopPathPoints[i + 1], t);
                dir = (loopPathPoints[i + 1] - loopPathPoints[i]).normalized;
                if (!isBacketRvs)
                {
                    dir = -dir;
                }
                return;
            }

            accumulated += segLen;
        }

        // パスの終端
        pos = loopPathPoints[loopPathPoints.Count - 1];
        dir = (loopPathPoints[loopPathPoints.Count - 1] - loopPathPoints[loopPathPoints.Count - 2]).normalized;
        if (!isBacketRvs)
        {
            dir = -dir;
        }
    }

    /// <summary>
    /// スプロケット回転情報（バケット搬送に同期して見た目を回す）
    /// </summary>
    private class SprocketInfo
    {
        public GameObject obj;
        /// <summary>回転中心（moveObjectローカル）</summary>
        public Vector3 centerLocal;
        /// <summary>回転軸（moveObjectローカル）</summary>
        public Vector3 axisLocal;
        /// <summary>ピッチ円半径（ワールドm。外形ラップ半径の平均）</summary>
        public float radius;
        /// <summary>回転方向（経路の巻き方向から決定）</summary>
        public float sign;
        /// <summary>初期姿勢（moveObjectローカル）</summary>
        public Vector3 basePosLocal;
        public Quaternion baseRotLocal;
    }

    /// <summary>
    /// 回転させるスプロケット（経路のスプロケット要素でモデル指定のあるもの）
    /// </summary>
    private readonly List<SprocketInfo> sprockets = new List<SprocketInfo>();

    /// <summary>
    /// ユニットの外にあって、このユニットが動かす物（見るだけの履歴の記録対象）。
    /// スプロケットは経路の要素として登録されたモデルを直接回すため、ユニットの下にあるとは限らない
    /// </summary>
    public void CollectOutsideDriven(List<Transform> list)
    {
        foreach (var sp in sprockets)
        {
            if (sp.obj != null)
            {
                list.Add(sp.obj.transform);
            }
        }
    }

    /// <summary>
    /// 経路ごとのスプロケット駆動ユニット（同一経路を複数ユニットが参照する場合の二重回転防止。
    /// 経路名参照時はpathElementsのList実体が共有されるため、それをキーに先勝ちで1本化する）
    /// </summary>
    private static readonly Dictionary<object, AxisMotionBase> sprocketDrivers = new Dictionary<object, AxisMotionBase>();

    /// <summary>
    /// 同期元ユニット（同期機構＋バケット用）
    /// </summary>
    private UnitSetting syncMasterSetting;
    private AxisMotionBase syncMasterBase;
    /// <summary>同期設定のオフセット(mm)・倍率・方向</summary>
    private float syncOffset;
    private float syncRate = 1f;
    private int syncDir = 1;

    /// <summary>
    /// 同期元をセットする（同期ユニットがバケットを持つ場合、同期元のベルト送り量で爪を動かす）
    /// </summary>
    public void SetSyncMaster(UnitSetting master, ChuckUnit chuck = null)
    {
        syncMasterSetting = master;
        syncMasterBase = null;
        if (chuck != null)
        {
            syncOffset = chuck.offset;
            syncRate = chuck.rate == 0f ? 1f : chuck.rate;
            syncDir = chuck.dir == 0 ? 1 : chuck.dir;
        }
    }

    /// <summary>
    /// ベルト移動量(mm)。同期ユニットへのミラー用
    /// </summary>
    public float BacketTravelMm { get { return backetAccum + backetPos; } }

    /// <summary>
    /// 更新処理（同期機構のバケット: 同期元のベルト移動量をミラーして爪を動かす。
    /// 動作設定を持つユニットはMotionInternalが本メソッドをオーバーライドするため、ここは同期ユニット専用）
    /// </summary>
    protected override void MyFixedUpdate()
    {
        base.MyFixedUpdate();
        if ((syncMasterSetting == null) || !isBacket)
        {
            return;
        }
        if (syncMasterBase == null)
        {
            syncMasterBase = syncMasterSetting.unitObject != null ? syncMasterSetting.unitObject.GetComponent<AxisMotionBase>() : null;
            if (syncMasterBase == null)
            {
                return;
            }
        }
        // 同期設定のオフセット(mm)・倍率・方向を適用して同期元の送り量をミラーする
        backetAccum = syncMasterBase.BacketTravelMm * syncRate * syncDir + syncOffset;
        backetPos = 0f;
        MoveBacket(0f);
    }

    /// <summary>
    /// バケット経路の周長(mm)。周長設定があればその値、無ければ経路長から算出する
    /// （backetLength経由のfloat往復誤差を避けるため設定値を優先する）
    /// </summary>
    protected float BacketLoopMm
    {
        get
        {
            return unitSetting.backetSetting.loopLength > 0f
                ? unitSetting.backetSetting.loopLength
                : backetLength * backetScale * Thousand;
        }
    }

    /// <summary>
    /// バケットの経路上の絶対位置(mm)を直接指定する。
    /// 外部タグ（サーボの現在位置）のように「今どこに居るか」がそのまま得られる場合に使う。
    ///
    /// MoveBacket のリセット検出は差分の符号だけを見て大きさを問わないため、
    /// サーボのゲインによる微小な揺れ（±数カウント）でも折り返しと誤判定し、
    /// そのときの値を丸ごと積算へ繰り入れて経路上をワープしてしまう。
    /// 絶対位置が分かっているときは検出を通さずに与える。
    /// 同期スレーブのバケットが backetAccum へ代入して MoveBacket(0f) を呼ぶのと同じ形
    /// </summary>
    /// <param name="positionMm">経路上の位置(mm)</param>
    protected void SetBacketPosition(float positionMm)
    {
        backetAccum = positionMm;
        backetPos = 0f;
        MoveBacket(0f);
    }

    /// <summary>
    /// バケット移動
    /// </summary>
    /// <param name="pos"></param>
    protected void MoveBacket(float distance)
    {
        var length = distance - backetPos;
        if (Math.Abs(length) > 0.0001f)
        {
            // 動作中
            // 回転方向が変わってないかチェック（駆動値がリセットされる軸への対応）
            if (isBacketMoveRvs != (length < 0))
            {
                // 進んだ距離(mm)をそのまま積算する
                // （旧実装はピッチ単位の整数に丸めていたため、ピッチ未満のストローク軸では毎サイクル初期位置へ戻ってしまった）
                if (!isBacketMoveRvs)
                {
                    backetAccum += backetPos;
                }
                else
                {
                    backetAccum -= backetPos;
                }
                // 発散防止に周長で正規化しておく（位置は周長の剰余で決まるため挙動は不変）
                var loopMm = BacketLoopMm;
                if (loopMm > 0.001f)
                {
                    backetAccum %= loopMm;
                    if (backetAccum < 0f)
                    {
                        backetAccum += loopMm;
                    }
                }
            }
            else
            {
                isBacketMoveRvs = length < 0;
            }
        }
        backetPos = distance;
        //　動作オフセット（backetAccum/backetPosはmm。経路のローカル単位へ換算）
        var backetNext = (backetAccum + backetPos) / 1000f / backetScale + backetOffset;
        foreach (var backet in backets)
        {
            var p = (backet.offset + backetNext) % backetLength;
            backet.backetno = (int)(p / backetPitch);
            backet.pathMm = p * backetScale * 1000f;
            // パス上のその距離の位置を取得（経路点はmoveObjectローカルなのでmoveObject基準でワールドへ変換）
            GetPositionOnLoop(p, out Vector3 pos, out Vector3 dir);
            // 基準姿勢からの相対回転（常に上向き時は姿勢を変えない）
            var delta = ((dir != Vector3.zero) && !unitSetting.backetSetting.upright)
                ? PathRotation(pos, dir) * Quaternion.Inverse(backetBaseRot)
                : Quaternion.identity;
            // モデル原点と経路取付点のオフセット（設計位置での関係）を維持して配置する
            backet.obj.transform.position = moveObject.transform.TransformPoint(pos - delta * backetBasePos);
            backet.obj.transform.rotation = moveObject.transform.rotation * delta;
        }
        // スプロケットを搬送量に同期して回す（見た目のみ。機構計算には影響しない）
        RotateSprockets();
        // 経路搬送中のワークを爪に追従させる（論理紐づけ。搬送区間を抜けたら手放す）
        MoveBacketWorks();
        // プッシャー（登録爪）による手放し後ワークの押し
        // ※派生ユニットはMyFixedUpdateをbase呼び出しなしで上書きしているため、全ユニットが通るここで回す
        MovePusherWorks();
    }

    /// <summary>
    /// 経路搬送中のワーク（爪への論理紐づけ。Transform親子は使わない）
    /// </summary>
    private class BacketWork
    {
        public GameObject obj;
        public BacketInfo backet;
        /// <summary>爪の経路位置からワークの経路位置までの弧長オフセット（経路ローカル単位）</summary>
        public float pathOffset;
        /// <summary>ワーク経路位置の接線フレーム基準の残オフセット（実寸m）・相対回転</summary>
        public Vector3 offsetFrame;
        public Quaternion rotFrame;
        /// <summary>搬送区間に一度入ったか（生成位置が区間外でも即解放せず、区間通過後に手放すため）</summary>
        public bool entered;
    }

    /// <summary>
    /// 経路搬送中のワーク一覧
    /// </summary>
    private readonly List<BacketWork> backetWorks = new List<BacketWork>();

    /// <summary>
    /// 搬送終了で手放した後も経路上に留まるワーク（プッシャー＝別バケットの爪で押される対象）
    /// </summary>
    private class FreeWork
    {
        public GameObject obj;
        /// <summary>経路上の現在位置（名目パラメータ・ローカル単位）</summary>
        public float pathPos;
        /// <summary>接線フレーム基準の残オフセット（実寸m）・相対回転（紐づけ時のものを引き継ぐ）</summary>
        public Vector3 offsetFrame;
        public Quaternion rotFrame;
        /// <summary>ワークの経路方向半長（ローカル単位。プッシャー前面との隙間に使う）</summary>
        public float halfLen;
        /// <summary>搬送終了位置より手前に一度入ったか（生成位置が終了位置より先でも即除外しないため）</summary>
        public bool entered;
    }

    /// <summary>手放し後ワーク一覧</summary>
    private readonly List<FreeWork> freeWorks = new List<FreeWork>();
    /// <summary>全バケットユニットの登録簿（搬送終了ワークの移管先探索用）</summary>
    private static readonly List<AxisMotionBase> backetUnits = new List<AxisMotionBase>();
    /// <summary>プッシャー1件の解決結果</summary>
    private class PusherRef
    {
        public BacketSetting.BacketPusher data;
        /// <summary>爪がバケットクローンのユニット（null=単体モデル追跡。横吐き出しシリンダ等）</summary>
        public AxisMotionBase unit;
        /// <summary>クローン内の爪部品への相対パス（空=クローン全体）</summary>
        public string relPath = "";
        public bool resolved;
    }
    /// <summary>プッシャー一覧（設定のpushersを実行時解決したもの）</summary>
    private readonly List<PusherRef> pusherRefs = new List<PusherRef>();
    private bool pushersResolved;
    /// <summary>横方向プッシャーの前フレーム位置（対象オブジェクトごと・横軸座標m）と押し方向符号</summary>
    private readonly Dictionary<GameObject, float> pusherPrevLat = new Dictionary<GameObject, float>();
    private readonly Dictionary<GameObject, float> pusherLatSign = new Dictionary<GameObject, float>();
    /// <summary>押し手追跡が生きているか（自由ワーク0個の間は止めて負荷を掛けない）</summary>
    private bool pusherTracking;
    /// <summary>捕捉判定の次回時刻（毎フレームは重いため間引く）</summary>
    private float nextCaptureTime;
    /// <summary>レンダラ/メッシュフィルタのキャッシュ（GetComponentsInChildrenの毎フレームGC回避）</summary>
    private readonly Dictionary<GameObject, Renderer[]> rendCache = new Dictionary<GameObject, Renderer[]>();
    private readonly Dictionary<GameObject, MeshFilter[]> mfCache = new Dictionary<GameObject, MeshFilter[]>();

    /// <summary>レンダラ一覧（キャッシュ。確認表示の箱は除外）</summary>
    protected Renderer[] CachedRenderers(GameObject go)
    {
        if (!rendCache.TryGetValue(go, out var rends))
        {
            rends = System.Array.FindAll(go.GetComponentsInChildren<Renderer>(), d => !IsOverlayNode(d.gameObject));
            rendCache[go] = rends;
        }
        return rends;
    }

    /// <summary>メッシュフィルタ一覧（キャッシュ）</summary>
    private MeshFilter[] CachedMeshFilters(GameObject go)
    {
        if (!mfCache.TryGetValue(go, out var mfs))
        {
            mfs = System.Array.FindAll(go.GetComponentsInChildren<MeshFilter>(), d => !IsOverlayNode(d.gameObject));
            mfCache[go] = mfs;
        }
        return mfs;
    }
    /// <summary>プッシャー爪クローンごとの前フレーム前面位置（名目パラメータ）</summary>
    private readonly Dictionary<GameObject, float> pusherPrevFront = new Dictionary<GameObject, float>();
    /// <summary>プッシャー爪クローンごとの流れ符号（曲がり部の投影揺らぎで反転しないよう、確かな移動時のみ更新して保持）</summary>
    private readonly Dictionary<GameObject, float> pusherFlowSign = new Dictionary<GameObject, float>();
    /// <summary>押しの診断ログ回数（出しすぎ防止）</summary>
    private int pushLogCount;

    /// <summary>
    /// ワークを爪へ論理紐づけする（バケット生成時に呼ぶ。現在のワールド姿勢の相対関係を維持し、
    /// 以後は爪と一緒に経路の角度に沿って動く。Transform親子は使わないため他機構との二重制御が起きない）
    /// </summary>
    public void BindWorkToBacket(GameObject work, BacketInfo backet)
    {
        backetWorks.RemoveAll(d => (d.obj == null) || (d.obj == work));
        // 爪の経路位置と、そこからワークまでの接線方向距離（弧長オフセット）を求める
        var pBacket = backet.pathMm / 1000f / backetScale;
        GetPathFrame(pBacket, out var framePos, out var frameRot, out var tangentW);
        var ds = (tangentW != Vector3.zero)
            ? Vector3.Dot(work.transform.position - framePos, tangentW.normalized) / backetScale
            : 0f;
        // ワーク自身の経路位置の接線フレームで残オフセット（横・高さ方向）と相対回転を記録する
        var pWork = Mathf.Repeat(pBacket + ds, backetLength);
        GetPathFrame(pWork, out var workFramePos, out var workFrameRot, out _);
        backetWorks.Add(new BacketWork
        {
            obj = work,
            backet = backet,
            pathOffset = ds,
            offsetFrame = Quaternion.Inverse(workFrameRot) * (work.transform.position - workFramePos),
            rotFrame = Quaternion.Inverse(workFrameRot) * work.transform.rotation,
        });
        WorkOwnership.Claim(work, this);
    }

    /// <summary>
    /// 経路上の指定位置の接線フレーム（ワールド）を取得する。
    /// 位置＝経路点、回転＝接線方向の姿勢（バケット配置と同じPathRotation基準）、
    /// tangentW＝経路パラメータ増加方向のワールド接線（GetPositionOnPathのdir符号規約に依存しない前方差分）
    /// </summary>
    private void GetPathFrame(float p, out Vector3 pos, out Quaternion rot, out Vector3 tangentW)
    {
        GetPositionOnLoop(Mathf.Repeat(p, backetLength), out var lp, out var dir);
        pos = moveObject.transform.TransformPoint(lp);
        rot = moveObject.transform.rotation * ((dir != Vector3.zero) ? PathRotation(lp, dir) : Quaternion.identity);
        var eps = Mathf.Max(backetLength * 1e-4f, 1e-5f);
        GetPositionOnLoop(Mathf.Repeat(p + eps, backetLength), out var lpAhead, out _);
        tangentW = moveObject.transform.TransformPoint(lpAhead) - pos;
    }

    /// <summary>
    /// プッシャー搬送方式か（プッシャー爪モデルの設定あり）。
    /// この方式では生成ワークは爪にバインドせず、経路上に静止させて爪が届いたときに押す
    /// </summary>
    public bool UsesPusherFeed
    {
        get
        {
            return (unitSetting != null) && (unitSetting.backetSetting != null) &&
                   (unitSetting.backetSetting.pushers != null) && (unitSetting.backetSetting.pushers.Count > 0);
        }
    }

    /// <summary>
    /// ワークを経路上の自由ワーク（押され待ち）として登録する。
    /// 生成位置のまま静止し、プッシャー爪の押し面が届いたら経路に沿って押される
    /// </summary>
    public void RegisterFreeWork(GameObject work)
    {
        var p = Mathf.Repeat(NearestPathParam(work.transform.position, out _), backetLength);
        GetPathFrame(p, out var fp, out var fr, out _);
        // 搬送面高さ(0以外)が設定されていれば、ワーク底面を経路上の指定高さへスナップする
        var surfaceMm = unitSetting.backetSetting.carrySurface;
        if (Mathf.Abs(surfaceMm) > 1e-3f)
        {
            var upW = fr * Vector3.up;
            var bottom = WorkBottomAlong(work, fp, upW);
            if (bottom < float.MaxValue)
            {
                work.transform.position += upW * (surfaceMm / 1000f - bottom);
            }
        }
        // 落下中のワークを拾った場合は物理を止めてスナップする（コンベア捕捉と同じ思想: isKinematic=true で実質重力無効）
        var fall = work.GetComponent<ConveyorFallScript>();
        if (fall != null)
        {
            Destroy(fall);
        }
        var rigi = work.GetComponentInChildren<Rigidbody>();
        if ((rigi != null) && !rigi.isKinematic)
        {
            rigi.isKinematic = true;
        }
        freeWorks.RemoveAll(d => (d.obj == null) || (d.obj == work));
        freeWorks.Add(new FreeWork
        {
            obj = work,
            pathPos = p,
            offsetFrame = Quaternion.Inverse(fr) * (work.transform.position - fp),
            rotFrame = Quaternion.Inverse(fr) * work.transform.rotation,
            halfLen = WorkHalfLength(work, p),
        });
        // 押され待ち/押され中もこのユニットの管理下＝所有権を保持する
        // （無所有だと隣接コンベア等の捕捉に奪われる。手放すのは押し完了で移管先が無いときだけ）
        WorkOwnership.Claim(work, this);
    }

    /// <summary>
    /// ワーク底面の高さ（origin基準・up方向の最小射影。レンダラなしはfloat.MaxValue）
    /// </summary>
    private float WorkBottomAlong(GameObject work, Vector3 origin, Vector3 up)
    {
        var rends = CachedRenderers(work);
        var bottom = float.MaxValue;
        foreach (var rend in rends)
        {
            var b = rend.bounds;
            for (var ci = 0; ci < 8; ci++)
            {
                var corner = b.center + Vector3.Scale(b.extents, CornerSign(ci));
                bottom = Mathf.Min(bottom, Vector3.Dot(corner - origin, up));
            }
        }
        return bottom;
    }

    /// <summary>
    /// 搬送面の捕捉：無所有ワークが搬送面高さ±許容内（横方向も許容内）に入ったら自由ワークとして拾う（吸い付き）。
    /// 捕捉許容(carryMargin)が0のときは何もしない
    /// </summary>
    private void CaptureNearbyWorks()
    {
        var marginMm = unitSetting.backetSetting.carryMargin;
        if (marginMm <= 0f)
        {
            return;
        }
        var margin = marginMm / 1000f;
        var surface = unitSetting.backetSetting.carrySurface / 1000f;
        foreach (var w in MultiObjectFactoryScript.EnumerateActiveWorks())
        {
            if ((w == null) || !w.activeInHierarchy || WorkOwnership.IsOwned(w))
            {
                continue;
            }
            var p = NearestPathParam(w.transform.position, out var dist);
            if (dist > margin + 0.5f)
            {
                // 経路から明らかに遠いワークは除外（粗いふるい）
                continue;
            }
            GetPathFrame(Mathf.Repeat(p, backetLength), out var fp, out var fr, out var tangentW);
            var upW = fr * Vector3.up;
            var bottom = WorkBottomAlong(w, fp, upW);
            if (bottom >= float.MaxValue)
            {
                continue;
            }
            // 横方向（接線と上に直交する方向）のずれも許容内であること
            var latW = Vector3.Cross(upW, tangentW.normalized);
            var lat = latW.sqrMagnitude > 1e-9f
                ? Vector3.Dot(w.transform.position - fp, latW.normalized)
                : 0f;
            if ((Mathf.Abs(bottom - surface) <= margin) && (Mathf.Abs(lat) <= margin))
            {
                Debug.Log($"[Backet] {name} 捕捉: {w.name}（高さ差={(bottom - surface) * 1000f:F0}mm 横={lat * 1000f:F0}mm）");
                RegisterFreeWork(w);
            }
        }
    }

    /// <summary>
    /// 生成点の近傍に紐づけ済みワークがいるか（生成前の重複チェック用）。
    /// 判定半径＝バケット半ピッチ：生成条件ONの間に爪が動いても、前のワークが
    /// 半ピッチ離れるまで生成点を塞ぐ（次の爪は1ピッチ離れているので正常な生成は妨げない）
    /// </summary>
    public bool HasBoundWorkNear(BacketInfo backet, Vector3 worldPos)
    {
        var radius = Mathf.Max(0.001f, backetPitch * backetScale * 0.5f);
        foreach (var bw in backetWorks)
        {
            if ((bw.obj != null) && (Vector3.Distance(bw.obj.transform.position, worldPos) < radius))
            {
                return true;
            }
        }
        // 自由ワーク（押され待ち）も生成点を塞ぐ（プッシャー搬送方式の重ね生成防止）
        foreach (var fw in freeWorks)
        {
            if ((fw.obj != null) && (Vector3.Distance(fw.obj.transform.position, worldPos) < radius))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 経路搬送中のワークを爪に追従させる。搬送終了位置(carryEnd mm)を越えたら手放す
    /// （手放した後はコンベア捕捉・落下・削除範囲などに委ねる。0=全周追従）
    /// </summary>
    private void MoveBacketWorks()
    {
        if (backetWorks.Count == 0)
        {
            return;
        }
        var carryEnd = unitSetting.backetSetting.carryEnd;
        var hasCarry = carryEnd > 0f;
        for (var i = backetWorks.Count - 1; i >= 0; i--)
        {
            var bw = backetWorks[i];
            if ((bw.obj == null) || !bw.obj.activeInHierarchy || !WorkOwnership.IsOwner(bw.obj, this))
            {
                // 削除・プール返却・他機構へ移管済み
                if (bw.obj != null)
                {
                    WorkOwnership.Release(bw.obj, this);
                }
                backetWorks.RemoveAt(i);
                continue;
            }
            // ワーク自身の経路位置（爪の位置＋弧長オフセット）の接線フレームで配置する
            // （爪の姿勢コピーではなく、ワークがいる地点の経路角度に沿って動く）
            var pWork = Mathf.Repeat(bw.backet.pathMm / 1000f / backetScale + bw.pathOffset, backetLength);
            GetPathFrame(pWork, out var framePos, out var frameRot, out _);
            bw.obj.transform.position = framePos + frameRot * bw.offsetFrame;
            bw.obj.transform.rotation = frameRot * bw.rotFrame;
            var workMm = pWork * backetScale * 1000f;
            if (hasCarry)
            {
                // 終了位置より先で生成されたワークは即解放しない：
                // 一度手前側に入ってから、終了位置を越えたときに手放す
                if (workMm <= carryEnd)
                {
                    bw.entered = true;
                }
                else if (bw.entered)
                {
                    Debug.Log($"[Backet] {name} 手放し: {bw.obj.name} @ {workMm:F0}mm（終了={carryEnd:F0}mm）");
                    if (UsesPusherFeed)
                    {
                        // プッシャー搬送方式: 自由ワークとして管理を継続（所有権も保持したまま）
                        freeWorks.Add(new FreeWork
                        {
                            obj = bw.obj,
                            pathPos = pWork,
                            offsetFrame = bw.offsetFrame,
                            rotFrame = bw.rotFrame,
                            halfLen = WorkHalfLength(bw.obj, pWork),
                        });
                    }
                    else
                    {
                        // プッシャーなし: 手放して他機構（コンベア捕捉・落下等）に委ねる
                        WorkOwnership.Release(bw.obj, this);
                    }
                    backetWorks.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>AABBの8隅の符号（i=0..7）</summary>
    private static Vector3 CornerSign(int i)
    {
        return new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f);
    }

    /// <summary>メッシュ頂点キャッシュ（プッシャー押し面の実形状判定用。メッシュ単位で共有）</summary>
    private static readonly Dictionary<Mesh, Vector3[]> pusherMeshVerts = new Dictionary<Mesh, Vector3[]>();

    /// <summary>確認表示用オブジェクト（マゼンタ箱等）か。爪の形状計算（押し面・AABB）から除外する</summary>
    private static bool IsOverlayNode(GameObject go)
    {
        return go.name.StartsWith("PusherHighlight_");
    }

    /// <summary>
    /// プッシャー爪の押し面（流れ方向の最前位置）をメッシュ実頂点から求める。
    /// ワークの高さ帯[minY, maxY]に入る頂点のみ評価するため、L字爪の足先（ワークの下に潜る部分）は押し面にならない。
    /// 頂点が読めない場合はfloat.MinValueを返す（呼び出し側でAABBにフォールバック）
    /// </summary>
    private float PusherFrontByMesh(GameObject clone, Vector3 origin, Vector3 flowDir, float minY, float maxY)
    {
        var front = float.MinValue;
        foreach (var mf in CachedMeshFilters(clone))
        {
            var mesh = mf.sharedMesh;
            if (mesh == null)
            {
                continue;
            }
            if (!pusherMeshVerts.TryGetValue(mesh, out var verts))
            {
                try
                {
                    verts = mesh.vertices;
                }
                catch
                {
                    verts = new Vector3[0];   // 読み取り不可メッシュ
                }
                pusherMeshVerts[mesh] = verts;
            }
            var m = mf.transform.localToWorldMatrix;
            foreach (var v in verts)
            {
                var w = m.MultiplyPoint3x4(v);
                if ((w.y < minY) || (w.y > maxY))
                {
                    continue;
                }
                var d = Vector3.Dot(w - origin, flowDir);
                if (d > front)
                {
                    front = d;
                }
            }
        }
        return front;
    }

    /// <summary>rootから見たnodeの相対パス（Transform.Find形式）。node==rootなら空</summary>
    private static string RelativePath(Transform root, Transform node)
    {
        var names = new List<string>();
        for (var t = node; (t != null) && (t != root); t = t.parent)
        {
            names.Insert(0, t.name);
        }
        return string.Join("/", names);
    }

    /// <summary>
    /// クローン内のプッシャー爪部品を取得する（登録モデルが子部品ならその対応ノード、でなければクローン全体）
    /// </summary>
    private static GameObject GetPusherPart(GameObject clone, string relPath)
    {
        if (string.IsNullOrEmpty(relPath))
        {
            return clone;
        }
        var t = clone.transform.Find(relPath);
        return t != null ? t.gameObject : clone;
    }

    /// <summary>
    /// 元モデルの設計パス（prefab内パス）をクローンの対応ノードへ引き継ぐ（子は同順複製の前提でインデックス対応）
    /// </summary>
    private static void CopyDesignPaths(Transform source, Transform clone)
    {
        if (GlobalScript.designPaths.TryGetValue(source.gameObject, out var path))
        {
            GlobalScript.designPaths[clone.gameObject] = path;
        }
        var n = Mathf.Min(source.childCount, clone.childCount);
        for (var i = 0; i < n; i++)
        {
            CopyDesignPaths(source.GetChild(i), clone.GetChild(i));
        }
    }

    /// <summary>
    /// ワークの経路方向半長（ローカル単位）を求める（レンダラAABBを接線へ投影）
    /// </summary>
    private float WorkHalfLength(GameObject work, float pathPos)
    {
        GetPathFrame(pathPos, out _, out _, out var tangentW);
        var t = tangentW.normalized;
        var rends = CachedRenderers(work);
        if ((rends.Length == 0) || (t == Vector3.zero))
        {
            return 0.02f / backetScale;   // 既定20mm
        }
        var b = rends[0].bounds;
        for (var i = 1; i < rends.Length; i++)
        {
            b.Encapsulate(rends[i].bounds);
        }
        var e = b.extents;
        var half = e.x * Mathf.Abs(t.x) + e.y * Mathf.Abs(t.y) + e.z * Mathf.Abs(t.z);
        return Mathf.Max(half, 0.001f) / backetScale;
    }

    /// <summary>
    /// ワールド座標に最も近い経路上の点を探し、その名目パラメータ（GetPositionOnLoopの入力と同じ域）と
    /// 経路までの距離（ワールドm）を返す
    /// </summary>
    private float NearestPathParam(Vector3 worldPos, out float distance)
    {
        var lp = moveObject.transform.InverseTransformPoint(worldPos);
        var accumulated = 0f;
        var best = float.MaxValue;
        var bestGeom = 0f;
        for (var i = 0; i < loopPathPoints.Count - 1; i++)
        {
            var a = loopPathPoints[i];
            var ab = loopPathPoints[i + 1] - a;
            var segLen = ab.magnitude;
            if (segLen > 1e-9f)
            {
                var t = Mathf.Clamp01(Vector3.Dot(lp - a, ab) / (segLen * segLen));
                var d = (lp - (a + ab * t)).sqrMagnitude;
                if (d < best)
                {
                    best = d;
                    bestGeom = accumulated + segLen * t;
                }
            }
            accumulated += segLen;
        }
        distance = Mathf.Sqrt(best) * backetScale;
        // 幾何距離→名目パラメータへ逆変換（GetPositionOnLoopの写像の逆）
        var geom = bestGeom - unitSetting.backetSetting.pathStartOffset / backetScale;
        if (backetPathLength > 1e-9f)
        {
            geom = Mathf.Repeat(geom, backetPathLength);
        }
        if (unitSetting.backetSetting.loopScaling && (backetPathLength > 1e-9f))
        {
            return backetScaler != null ? backetScaler.ToNominal(geom) : geom / backetPathLength * backetLength;
        }
        return geom;
    }

    /// <summary>
    /// ワークの搬送記憶を全ユニットから消す（削除・プール返却時に呼ぶ）。
    /// プールで使い回されるため、紐づけ・自由ワーク登録・所有権が前の人生から残ると再利用時に誤動作する
    /// </summary>
    public static void ForgetWorkStatic(GameObject work)
    {
        if (work == null)
        {
            return;
        }
        foreach (var u in backetUnits)
        {
            if (u == null)
            {
                continue;
            }
            u.backetWorks.RemoveAll(d => d.obj == work);
            u.freeWorks.RemoveAll(d => d.obj == work);
        }
        // リニアのムーバーが運んでいるワークの台帳からも消す
        MotionLinear.ForgetCarriedStatic(work);
        WorkOwnership.Forget(work);
    }

    /// <summary>
    /// 搬送終了したワークを、位置が近い別バケット経路（プッシャー搬送方式のユニット）へ移管する。
    /// 移管先の自由ワークとして登録され、以後はそちらの爪に押される
    /// </summary>
    private AxisMotionBase HandOffFreeWork(GameObject work)
    {
        AxisMotionBase best = null;
        var bestDist = 0.15f;   // 移管先経路までの許容距離（実寸m）
        foreach (var u in backetUnits)
        {
            if ((u == null) || (u == this) || !u.UsesPusherFeed ||
                (u.loopPathPoints == null) || (u.loopPathPoints.Count < 2))
            {
                continue;
            }
            u.NearestPathParam(work.transform.position, out var dist);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = u;
            }
        }
        if (best != null)
        {
            best.RegisterFreeWork(work);
        }
        return best;
    }

    /// <summary>
    /// プッシャー一覧を解決する。爪がバケットユニットのモデル配下ならクローン追跡、
    /// そうでなければ単体モデル追跡（横吐き出しシリンダの押し板等）。
    /// あわせてCtrl+Shift確認表示（半透明マゼンタの箱）を生成する
    /// </summary>
    private void ResolvePushers()
    {
        if (pushersResolved)
        {
            return;
        }
        var list = unitSetting.backetSetting.pushers;
        if ((list == null) || (list.Count == 0))
        {
            pushersResolved = true;
            return;
        }
        if (pusherRefs.Count == 0)
        {
            foreach (var d in list)
            {
                pusherRefs.Add(new PusherRef { data = d });
            }
        }
        var allDone = true;
        for (var ri = 0; ri < pusherRefs.Count; ri++)
        {
            var r = pusherRefs[ri];
            if (r.resolved)
            {
                continue;
            }
            var po = r.data.gameObject;
            if (po == null)
            {
                r.resolved = true;
                if (!string.IsNullOrEmpty(r.data.path))
                {
                    Debug.LogWarning($"バケット設定: {name} プッシャーモデルが未解決です（path={r.data.path}）");
                }
                else if (!string.IsNullOrEmpty(r.data.model))
                {
                    Debug.LogWarning($"バケット設定: {name} プッシャーモデル\"{r.data.model}\"のパスが出力されていません（KMXToolの再出力が必要）");
                }
                continue;
            }
            // 登録モデル＝バケットユニットのモデル自身/配下ならクローン追跡
            AxisMotionBase found = null;
            foreach (var u in po.GetComponentsInParent<AxisMotionBase>(true))
            {
                if ((u.moveObject == po) ||
                    ((u.moveObject != null) && po.transform.IsChildOf(u.moveObject.transform)))
                {
                    found = u;
                    break;
                }
            }
            if ((found != null) && (found.backets.Count == 0))
            {
                if (!GlobalScript.isLoaded)
                {
                    // ロード中: クローン未生成の可能性 → 再試行
                    allDone = false;
                    continue;
                }
                // バケットを持たないユニットのモデル＝単体モデル追跡
                found = null;
            }
            r.unit = found;
            r.relPath = (found != null) && (found.moveObject != po)
                ? RelativePath(found.moveObject.transform, po.transform)
                : "";
            r.resolved = true;
            var dirName = r.data.dir == 0 ? "流れ方向" : "横方向";
            Debug.Log($"バケット設定: {name} プッシャー[{dirName}] = " +
                      (r.unit != null ? $"{r.unit.name} のクローン（爪モデル={po.name}）" : $"{po.name}（単体モデル）"));
            // Ctrl+Shift確認表示
            var ti = 0;
            foreach (var target in PusherTargets(r))
            {
                CreatePusherHighlight(target, $"{name}_pusher_{ri}_{ti++}");
            }
        }
        if (allDone)
        {
            pushersResolved = true;
        }
    }

    /// <summary>
    /// プッシャーの押し手オブジェクトを列挙する（クローン追跡なら各クローンの爪部品、単体なら登録モデル）
    /// </summary>
    private IEnumerable<GameObject> PusherTargets(PusherRef r)
    {
        if (r.unit != null)
        {
            foreach (var clone in r.unit.backets)
            {
                if ((clone.obj != null) && clone.obj.activeInHierarchy)
                {
                    yield return GetPusherPart(clone.obj, r.relPath);
                }
            }
        }
        else if (r.data.gameObject != null)
        {
            yield return r.data.gameObject;
        }
    }

    /// <summary>
    /// プッシャーの確認表示（半透明マゼンタの箱）を対象オブジェクトのローカルAABBで生成する
    /// （ワールドAABBだと解決時の傾きが箱に焼き付くためローカルで取る）
    /// </summary>
    private void CreatePusherHighlight(GameObject target, string key)
    {
        var mfs = target.GetComponentsInChildren<MeshFilter>();
        if (mfs.Length == 0)
        {
            return;
        }
        var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        var max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        foreach (var mf in mfs)
        {
            if ((mf.sharedMesh == null) || IsOverlayNode(mf.gameObject))
            {
                continue;
            }
            var mb = mf.sharedMesh.bounds;
            for (var ci = 0; ci < 8; ci++)
            {
                var corner = mb.center + Vector3.Scale(mb.extents, CornerSign(ci));
                var lp = target.transform.InverseTransformPoint(mf.transform.TransformPoint(corner));
                min = Vector3.Min(min, lp);
                max = Vector3.Max(max, lp);
            }
        }
        if (min.x > max.x)
        {
            return;
        }
        var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        box.name = $"PusherHighlight_{key}";
        Destroy(box.GetComponent<Collider>());
        box.transform.SetParent(target.transform, false);
        box.transform.localPosition = (min + max) * 0.5f;
        box.transform.localRotation = Quaternion.identity;
        box.transform.localScale = (max - min) * 1.02f;
        var mat = SafetyZoneScript.MakeZoneMaterial(new Color(1f, 0f, 1f, 0.35f));
        if (mat != null)
        {
            box.GetComponent<Renderer>().sharedMaterial = mat;
        }
        box.SetActive(false);
        BacketPathOverlay.RegisterLine(key, box);
    }

    /// <summary>
    /// プッシャー（別バケットの爪クローン）で手放し後のワークを経路に沿って押す。
    /// 前フレームの前面位置からの掃引に掛かったワークを前面＋半長の位置まで送る（前進時のみ）
    /// </summary>
    private void MovePusherWorks()
    {
        // プッシャー一覧の解決＋Ctrl+Shift確認表示の生成（初回のみ。ロード順による未生成時は再試行）
        ResolvePushers();
        // 手放し後ワークの掃除（破棄・非アクティブ・他機構へ移管・搬送終了位置の通過）
        var carryEndMm = unitSetting.backetSetting.carryEnd;
        var hasCarryEnd = carryEndMm > 0f;
        for (var i = freeWorks.Count - 1; i >= 0; i--)
        {
            var fw = freeWorks[i];
            if ((fw.obj == null) || !fw.obj.activeInHierarchy || WorkOwnership.IsOwnedByOther(fw.obj, this))
            {
                freeWorks.RemoveAt(i);
                continue;
            }
            if (hasCarryEnd)
            {
                // 搬送終了位置を越えたワークは押し対象から外す（次の爪が来ても持って行かない）
                var workMm = fw.pathPos * backetScale * 1000f;
                if (workMm <= carryEndMm)
                {
                    fw.entered = true;
                }
                else if (fw.entered)
                {
                    // この経路での押しは完了。近くを通る別バケット経路があれば移管する（次の爪が押し継ぐ）
                    var adopted = HandOffFreeWork(fw.obj);
                    if (adopted == null)
                    {
                        // 移管先なし＝ここで初めて手放す（以後は他機構の捕捉に委ねる）
                        WorkOwnership.Release(fw.obj, this);
                    }
                    Debug.Log($"[Backet] {name} 押し完了: {fw.obj.name} @ {workMm:F0}mm → " +
                              (adopted != null ? $"{adopted.name} へ移管" : "移管先なし（手放し）"));
                    freeWorks.RemoveAt(i);
                }
            }
        }
        // 搬送面の捕捉（吸い付き）: 無所有ワークが搬送面高さ±許容に入ったら自由ワークとして拾う
        // ※全ワーク×経路全周スキャンで重いため0.1秒間隔に間引く
        if ((unitSetting.backetSetting.carryMargin > 0f) && (Time.time >= nextCaptureTime))
        {
            nextCaptureTime = Time.time + 0.1f;
            CaptureNearbyWorks();
        }
        // 自由ワークが0個の間は押し手追跡を止める（毎フレームの走査負荷を掛けない）。
        // 追跡記憶をクリアしておくことで、次にワークが来たとき前回位置は初期化から始まり
        // （初回フレームは記録のみで押さない）、古い記憶による巨大な移動量→ワープは起きない
        if (freeWorks.Count == 0)
        {
            if (pusherTracking)
            {
                pusherPrevFront.Clear();
                pusherPrevLat.Clear();
                pusherTracking = false;
            }
            return;
        }
        pusherTracking = true;
        foreach (var r in pusherRefs)
        {
            if (!r.resolved)
            {
                continue;
            }
            foreach (var target in PusherTargets(r))
            {
                if (r.data.dir == 0)
                {
                    FlowPush(target, r.data.offset / 1000f);
                }
                else
                {
                    LateralPush(target, r.data.offset / 1000f);
                }
            }
        }
    }

    /// <summary>
    /// 流れ方向プッシャー: 押し手の前面（経路接線方向）が前進して掃引に掛かったワークを経路に沿って押す
    /// </summary>
    private void FlowPush(GameObject target, float offsetM)
    {
        var rends = CachedRenderers(target);
        if (rends.Length == 0)
        {
            return;
        }
        var b = rends[0].bounds;
        for (var i = 1; i < rends.Length; i++)
        {
            b.Encapsulate(rends[i].bounds);
        }
        // この経路への射影。経路から遠い押し手は無視（サイズ＋余裕）
        var sCenter = NearestPathParam(b.center, out var dist);
        if (dist > b.extents.magnitude + 0.05f)
        {
            pusherPrevFront.Remove(target);
            return;
        }
        // 前面＝AABB8隅のうち接線方向に最も進んだ位置（前進検知・掃引の対象絞り込み用）
        GetPathFrame(sCenter, out var fp, out _, out var tangentW);
        var t = tangentW.normalized;
        var maxAlong = float.MinValue;
        for (var ci = 0; ci < 8; ci++)
        {
            var corner = b.center + Vector3.Scale(b.extents, CornerSign(ci));
            maxAlong = Mathf.Max(maxAlong, Vector3.Dot(corner - fp, t));
        }
        var sFront = Mathf.Repeat(sCenter + maxAlong / backetScale, backetLength);
        if (pusherPrevFront.TryGetValue(target, out var prev))
        {
            // 移動量（周回またぎ対応の符号付き差分）。流れがパラメータ減少方向の経路もあるため、
            // 押し手自身の実際の移動方向から流れの符号を決める。
            // ※曲がり部（スプロケット）ではコーナー切替で前面位置が数mm逆行することがあるため、
            //   符号は3mm以上の確かな移動時のみ更新し、それ以外は前回の符号を保持する
            var adv = Mathf.Repeat(sFront - prev + backetLength * 0.5f, backetLength) - backetLength * 0.5f;
            var advMm = Mathf.Abs(adv) * backetScale * 1000f;
            if (advMm > 200f)
            {
                // 1フレームで200mm超は追跡の欠落（一時停止明け等）とみなし、位置だけ更新して押さない
                pusherPrevFront[target] = sFront;
                return;
            }
            if (advMm > 3f)
            {
                pusherFlowSign[target] = Mathf.Sign(adv);
            }
            var hasSign = pusherFlowSign.TryGetValue(target, out var flowSign);
            // 押し手が流れ方向に動いたときのみ押す（停止・逆行中は押さない）
            if (hasSign && (flowSign * adv > 1e-7f))
            {
                var tf = t * flowSign;   // 流れ方向のワールド接線
                var sweep = Mathf.Abs(adv);
                var margin = b.extents.magnitude / backetScale;
                foreach (var fw in freeWorks)
                {
                    // 前フレーム基準の掃引で対象を粗く絞る（余裕=ワーク全長＋押し手サイズぶん。正確な押し量は実形状で決める）
                    var rel = Mathf.Repeat(flowSign * (fw.pathPos - prev), backetLength);
                    if (rel > sweep + fw.halfLen * 2f + margin)
                    {
                        continue;
                    }
                    // 実形状で押す：ワークの高さ帯に実際に重なるパーツの前面と、
                    // ワーク後端との食い込み量ぶんだけ送る（足元の張り出し等、当たらない部分では押さない）
                    var wb = WorkBounds(fw.obj);
                    if (wb == null)
                    {
                        continue;
                    }
                    var front = PusherFace(target, rends, fp, tf, wb.Value);
                    if (front == float.MinValue)
                    {
                        continue;
                    }
                    front += offsetM;
                    // ワーク後端（流れ方向の最小＝上流側の端）
                    var rear = float.MaxValue;
                    for (var ci = 0; ci < 8; ci++)
                    {
                        var corner = wb.Value.center + Vector3.Scale(wb.Value.extents, CornerSign(ci));
                        rear = Mathf.Min(rear, Vector3.Dot(corner - fp, tf));
                    }
                    var push = front - rear;   // 食い込み量（ワールドm。正なら押し面がワーク後端を越えている）
                    // 押し量は押し手の前進量＋余裕20mmまでに制限する（曲がり部の投影乱れによるワープ防止）
                    push = Mathf.Min(push, Mathf.Abs(adv) * backetScale + 0.02f);
                    if (push > 0f)
                    {
                        if (pushLogCount < 30)
                        {
                            pushLogCount++;
                            Debug.Log($"[Backet] {name} 押し: {fw.obj.name} flowSign={flowSign} push={push * 1000f:F1}mm " +
                                      $"pathMm={fw.pathPos * backetScale * 1000f:F0}→{Mathf.Repeat(fw.pathPos + flowSign * push / backetScale, backetLength) * backetScale * 1000f:F0} " +
                                      $"adv={adv * backetScale * 1000f:F2}mm 押し手前面s={sFront * backetScale * 1000f:F0}mm");
                        }
                        fw.pathPos = Mathf.Repeat(fw.pathPos + flowSign * push / backetScale, backetLength);
                        GetPathFrame(fw.pathPos, out var wp, out var wr, out _);
                        fw.obj.transform.position = wp + wr * fw.offsetFrame;
                        fw.obj.transform.rotation = wr * fw.rotFrame;
                    }
                }
            }
        }
        pusherPrevFront[target] = sFront;
    }

    /// <summary>
    /// 横方向プッシャー: 押し手（吐き出しシリンダの押し板等）が経路の横方向へ前進したとき、
    /// 掛かったワークを横へ押し出す。経路レーン（捕捉許容、未設定時100mm）を外れたら手放す
    /// </summary>
    private void LateralPush(GameObject target, float offsetM)
    {
        var rends = CachedRenderers(target);
        if (rends.Length == 0)
        {
            return;
        }
        var b = rends[0].bounds;
        for (var i = 1; i < rends.Length; i++)
        {
            b.Encapsulate(rends[i].bounds);
        }
        // 経路から1m以内にいる押し手のみ対象
        var sCenter = NearestPathParam(b.center, out var dist);
        if (dist > 1.0f)
        {
            pusherPrevLat.Remove(target);
            return;
        }
        GetPathFrame(Mathf.Repeat(sCenter, backetLength), out var fp, out var fr, out var tangentW);
        var upW = fr * Vector3.up;
        var latW = Vector3.Cross(upW, tangentW.normalized);
        if (latW.sqrMagnitude < 1e-9f)
        {
            return;
        }
        latW.Normalize();
        var cLat = Vector3.Dot(b.center - fp, latW);
        if (pusherPrevLat.TryGetValue(target, out var prev))
        {
            var adv = cLat - prev;
            var advMm = Mathf.Abs(adv) * 1000f;
            if (advMm > 200f)
            {
                pusherPrevLat[target] = cLat;
                return;
            }
            if (advMm > 3f)
            {
                pusherLatSign[target] = Mathf.Sign(adv);
            }
            if (pusherLatSign.TryGetValue(target, out var sign) && (sign * adv > 1e-7f))
            {
                var pushAxis = latW * sign;
                for (var i = freeWorks.Count - 1; i >= 0; i--)
                {
                    var fw = freeWorks[i];
                    // 経路方向の距離で対象を粗く絞る（押し手サイズ＋ワーク半長＋余裕）
                    var dPath = Mathf.Abs(Mathf.Repeat(fw.pathPos - sCenter + backetLength * 0.5f, backetLength) - backetLength * 0.5f) * backetScale;
                    if (dPath > b.extents.magnitude + fw.halfLen * backetScale + 0.05f)
                    {
                        continue;
                    }
                    var wb = WorkBounds(fw.obj);
                    if (wb == null)
                    {
                        continue;
                    }
                    var face = PusherFace(target, rends, fp, pushAxis, wb.Value);
                    if (face == float.MinValue)
                    {
                        continue;
                    }
                    face += offsetM;
                    var rear = float.MaxValue;
                    for (var ci = 0; ci < 8; ci++)
                    {
                        var corner = wb.Value.center + Vector3.Scale(wb.Value.extents, CornerSign(ci));
                        rear = Mathf.Min(rear, Vector3.Dot(corner - fp, pushAxis));
                    }
                    var push = Mathf.Min(face - rear, Mathf.Abs(adv) + 0.02f);
                    if (push <= 0f)
                    {
                        continue;
                    }
                    // 横へ押し、経路フレーム基準の残オフセットを実位置から再計算する（横ズレを保持）
                    fw.obj.transform.position += pushAxis * push;
                    GetPathFrame(fw.pathPos, out var wfp, out var wfr, out var wtan);
                    fw.offsetFrame = Quaternion.Inverse(wfr) * (fw.obj.transform.position - wfp);
                    if (pushLogCount < 30)
                    {
                        pushLogCount++;
                        Debug.Log($"[Backet] {name} 横押し: {fw.obj.name} push={push * 1000f:F1}mm sign={sign}");
                    }
                    // 経路レーンを外れたら手放す（受け側のコンベア捕捉・削除範囲などに委ねる）
                    var wUp = wfr * Vector3.up;
                    var wLat = Vector3.Cross(wUp, wtan.normalized);
                    var latOff = wLat.sqrMagnitude > 1e-9f
                        ? Vector3.Dot(fw.obj.transform.position - wfp, wLat.normalized)
                        : 0f;
                    var laneLimit = (unitSetting.backetSetting.carryMargin > 0f ? unitSetting.backetSetting.carryMargin : 100f) / 1000f;
                    if (Mathf.Abs(latOff) > laneLimit)
                    {
                        Debug.Log($"[Backet] {name} 横吐き出し: {fw.obj.name}（横={latOff * 1000f:F0}mm）");
                        WorkOwnership.Release(fw.obj, this);
                        freeWorks.RemoveAt(i);
                    }
                }
            }
        }
        pusherPrevLat[target] = cLat;
    }

    /// <summary>ワークのワールドAABB（レンダラなしはnull）</summary>
    private Bounds? WorkBounds(GameObject work)
    {
        var rends = CachedRenderers(work);
        if (rends.Length == 0)
        {
            return null;
        }
        var wb = rends[0].bounds;
        for (var i = 1; i < rends.Length; i++)
        {
            wb.Encapsulate(rends[i].bounds);
        }
        return wb;
    }

    /// <summary>
    /// 押し面（指定軸方向の最前）。ワークの高さ帯に入るメッシュ実頂点で求め、
    /// 頂点が読めない場合は高さ帯に10mm以上重なるレンダラAABBで代用する。なければfloat.MinValue
    /// </summary>
    private float PusherFace(GameObject target, Renderer[] rends, Vector3 origin, Vector3 axis, Bounds wb)
    {
        var face = PusherFrontByMesh(target, origin, axis, wb.min.y + 0.002f, wb.max.y - 0.002f);
        if (face == float.MinValue)
        {
            foreach (var rend in rends)
            {
                var bb = rend.bounds;
                var overlapH = Mathf.Min(bb.max.y, wb.max.y) - Mathf.Max(bb.min.y, wb.min.y);
                if (overlapH < 0.01f)
                {
                    continue;
                }
                for (var ci = 0; ci < 8; ci++)
                {
                    var corner = bb.center + Vector3.Scale(bb.extents, CornerSign(ci));
                    face = Mathf.Max(face, Vector3.Dot(corner - origin, axis));
                }
            }
        }
        return face;
    }

    /// <summary>
    /// スプロケットをベルト送り量に同期して回転させる（角度=送り量÷ピッチ円半径。半径違いも正しい速度比になる）
    /// </summary>
    private void RotateSprockets()
    {
        if (sprockets.Count == 0)
        {
            return;
        }
        var travelM = (backetAccum + backetPos) / 1000f;   // 実寸m
        foreach (var sp in sprockets)
        {
            if (sp.obj == null)
            {
                continue;
            }
            var angle = sp.sign * travelM / sp.radius * Mathf.Rad2Deg;
            var axisW = moveObject.transform.TransformDirection(sp.axisLocal);
            var centerW = moveObject.transform.TransformPoint(sp.centerLocal);
            var q = Quaternion.AngleAxis(angle, axisW);
            var baseW = moveObject.transform.TransformPoint(sp.basePosLocal);
            sp.obj.transform.position = centerW + q * (baseW - centerW);
            sp.obj.transform.rotation = q * (moveObject.transform.rotation * sp.baseRotLocal);
        }
    }
    #endregion バケット関連
}
