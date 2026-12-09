using Parameters;
using System.Collections;
using System.Collections.Generic;
using System.Text.Json;
using Unity.VisualScripting;
using UnityEngine;

public class Kinematics6D : Kinematics3D, IRos2PlanTarget
{
    /// <summary>6軸多関節は座標の反転（RobotInfo.json の inverts）を使わない</summary>
    protected override bool CanInvert
    {
        get { return false; }
    }

    #region プロパティ
    [SerializeField]
    protected TagInfo RX;

    [SerializeField]
    protected TagInfo RY;

    [SerializeField]
    protected TagInfo RZ;

    [SerializeField]
    protected Vector3 rotate;

    [SerializeField]
    protected GameObject HeadObject;

    #endregion プロパティ

    #region 変数
    protected float trxMax = 0;
    protected float trxMin = 0;
    protected float tryMax = 0;
    protected float tryMin = 0;
    protected float trzMax = 0;
    protected float trzMin = 0;
    #endregion 変数

    #region 関数

    // Start is called before the first frame update
    protected override void Start()
    {
        if (baseObject == null)
        {
            ModelRestruct();
        }
        // 初期の目標（関節角）をモデルの初期姿勢にし、Inspector の目標にも入れておく（手動に切り替えた時にここから動き始める）
        InitModelPoseJoints();
        target = initialTargetRaw;
        rotate = initialRotateRaw;
    }

    /// <summary>
    /// 初期の回転側の関節角（J4～J6。モデルの初期姿勢）
    /// </summary>
    protected Vector3 initialRotateRaw = Vector3.zero;

    /// <summary>
    /// 型がモデルの初期姿勢から関節角（SetTarget に渡す形）を求める。求められない型は false
    /// </summary>
    protected virtual bool TryModelPoseJoints(out Vector3 joints, out Vector3 rotates)
    {
        joints = Vector3.zero;
        rotates = Vector3.zero;
        return false;
    }

    /// <summary>
    /// 1軸だけで回っている部品の角度（度）。axis: 0=x, 1=y, 2=z
    /// </summary>
    protected static float AxisAngle(Transform t, int axis)
    {
        var q = t.localRotation;
        var c = (axis == 0) ? q.x : ((axis == 1) ? q.y : q.z);
        return Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(c, q.w) * Mathf.Rad2Deg);
    }

    /// <summary>
    /// 初期の関節角をモデルの初期姿勢にする（求めた値で一度 SetTarget を呼び、全部品が一致する時だけ使う）
    /// </summary>
    protected void InitModelPoseJoints()
    {
        if (hasInitialTarget || !TryModelPoseJoints(out var j, out var r))
        {
            return;
        }
        if (VerifyModelPose(() => SetTarget(j.x, j.y, j.z, r.x, r.y, r.z), out var error))
        {
            initialTargetRaw = j;
            initialRotateRaw = r;
            hasInitialTarget = true;
            Debug.Log($"[Robot] {unitSetting.name}: 初期の関節角＝モデルの初期姿勢 ({j.x:0.0}, {j.y:0.0}, {j.z:0.0}, {r.x:0.0}, {r.y:0.0}, {r.z:0.0})");
        }
        else
        {
            Debug.LogWarning($"[Robot] {unitSetting.name}: モデルの初期姿勢を関節角にできませんでした（{error}）。初期値は 0 のままにします");
        }
    }

    protected override void MyFixedUpdate()
    {
        if (isManual)
        {
            setTarget(target, rotate);
        }
        else
        {
            if (robo.tags.Count >= 6)
            {
                // タグが空の軸は 0 ではなく初期の関節角（モデルの初期姿勢）を使う
                float Axis(int i, ref TagInfo tag, float initial)
                {
                    return string.IsNullOrEmpty(robo.tags[i]) ? initial : GetTagValueF(robo.tags[i], ref tag) / (robo.rates[i] == 0 ? 1000f : robo.rates[i]);
                }
                target.x = CheckRangeF(Axis(0, ref X, initialTargetRaw.x), txMin, txMax);
                target.y = CheckRangeF(Axis(1, ref Y, initialTargetRaw.y), tyMin, tyMax);
                target.z = CheckRangeF(Axis(2, ref Z, initialTargetRaw.z), tzMin, tzMax);
                rotate.x = CheckRangeF(Axis(3, ref RX, initialRotateRaw.x), trxMin, trxMax);
                rotate.y = CheckRangeF(Axis(4, ref RY, initialRotateRaw.y), tryMin, tryMax);
                rotate.z = CheckRangeF(Axis(5, ref RZ, initialRotateRaw.z), trzMin, trzMax);
                setTarget(target, rotate);
            }
        }
    }

    /// <summary>
    /// 使用しているタグを取得する
    /// </summary>
    /// <returns></returns>
    public override List<TagInfo> GetUseTags()
    {
        return new List<TagInfo> { X, Y, Z, RX, RY, RZ };
    }

    /// <summary>
    /// ヘッド(ツール)オブジェクト。6軸目(arm6)の子として付く。
    /// ROS2 連携でツール形状を planning scene へ attach するために取得する。
    /// </summary>
    public GameObject GetHeadObject()
    {
        return HeadObject;
    }

    // --- IRos2PlanTarget（機種非依存の計画対象契約） ---
    /// <summary>ユニット名（UnitSetting.name）。無ければ GameObject 名。</summary>
    public string UnitName => (unitSetting != null && !string.IsNullOrEmpty(unitSetting.name)) ? unitSetting.name : name;

    /// <summary>機種キー（robot_id 自動生成・機種別既定の索引）。サブクラスで上書き。既定は "robot"。</summary>
    public virtual string ModelKey => "robot";

    /// <summary>コントローラIP（RobotInfo.json robotIp）。ロボット切替時の bringup 接続先。無ければ空。</summary>
    public string ControllerIp => (robo != null && !string.IsNullOrEmpty(robo.robotIp)) ? robo.robotIp : "";

    private static readonly string[] DefaultJointNames = { "J1", "J2", "J3", "J4", "J5", "J6" };
    /// <summary>関節名（機種の既定。サブクラスで上書き可）。既定は J1..J6。</summary>
    public virtual string[] JointNames => DefaultJointNames;
    /// <summary>関節数。</summary>
    public int JointCount => JointNames.Length;

    /// <summary>経路計画ステップ列（RobotInfo.json robotSteps）。robo 未設定なら null。</summary>
    public IReadOnlyList<Ros2RobotStep> PlanSteps => robo != null ? robo.robotSteps : null;

    /// <summary>現在の関節角(度)。既定はゼロ（arm 逆算はサブクラスで実装）。</summary>
    public virtual double[] GetCurrentJointsDeg() => new double[JointCount];

    /// <summary>ロボット基準(arm チェーンのルート) Transform。既定は null（サブクラスで実装）。</summary>
    public virtual Transform GetBaseTransform() => null;

    /// <summary>DCS World 原点(0,0,0)に対応する world 位置。既定は base の位置（サブクラスで真の原点を上書き）。</summary>
    public virtual Vector3 GetRobotOriginWorldPosition()
    {
        var b = GetBaseTransform();
        return b != null ? b.position : Vector3.zero;
    }

    /// <summary>現在の TCP(先端) world 姿勢。既定は未対応（サブクラスで実装）。</summary>
    public virtual bool GetTcpPoseWorld(out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero; rot = Quaternion.identity; return false;
    }

    /// <summary>数値IK: TCP world 姿勢→関節角(度)。既定は未対応（サブクラスで実装）。</summary>
    public virtual bool TrySolveIkWorld(Vector3 targetPos, Quaternion targetRot, double[] seedDeg, out double[] result)
    {
        result = seedDeg; return false;
    }

    /// <summary>
    /// ヘッド(ツール)オフセットを tip の向きで適用した TCP world 位置（Cartesian JOG/IK の TCP 定義用）。
    /// offset は RobotSetting.offset 由来(offsetX/Y/Z)。6D は mm 規約とし /1000 で m に。TransformPoint ではなく
    /// position + rotation*offset で親スケールに依らず「長さ量」として加算する。offset=0 なら tip.position と一致（後方互換）。
    /// ★Cartesian 層専用。関節経路(6Dの SetTarget=関節角FK)には足さない（意味が壊れる）。
    /// </summary>
    protected Vector3 TcpWorldPos(Transform tip)
    {
        return tip.position + tip.rotation * (new Vector3(offsetX, offsetY, offsetZ) / 1000f);
    }

    /// <summary>現在姿勢のボディコライダー（他ロボを障害物として送る用）。プレビュー用ゴースト複製は除外。</summary>
    public virtual IReadOnlyList<Collider> GetBodyColliders()
    {
        var b = GetBaseTransform();
        if (b == null)
        {
            return System.Array.Empty<Collider>();
        }
        var list = new List<Collider>();
        foreach (var c in b.GetComponentsInChildren<Collider>(true))
        {
            bool underGhost = false;
            for (var p = c.transform; p != null; p = p.parent)
            {
                if (p.name.IndexOf("_Ghost", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    underGhost = true;
                    break;
                }
            }
            if (!underGhost)
            {
                list.Add(c);
            }
        }
        return list;
    }

    /// <summary>
    /// 与えた関節角セット列(度・J1..J6順)での「先端(ツール/フランジ)」世界位置列を返す（経路プレビュー用）。
    /// 実装(サブクラス)は現在姿勢を保存→各点で pose→先端位置を記録→復元する（1コール内で完結＝表示は乱れない）。
    /// 既定は何もしない（先端不明）。
    /// </summary>
    public virtual void SampleTipWorld(IReadOnlyList<double[]> jointsDeg, List<Vector3> outWorld)
    {
        outWorld.Clear();
    }

    /// <summary>
    /// マニュアルで動かせる軸（J1～J6 の関節角（°））
    /// </summary>
    public override List<ManualAxis> GetManualAxes()
    {
        return new List<ManualAxis>
        {
            // 原点位置は各関節 0°
            new ManualAxis { name = "J1", unit = "°", get = () => target.x, set = v => target.x = v, dragStep = 0.5f, origin = 0f },
            new ManualAxis { name = "J2", unit = "°", get = () => target.y, set = v => target.y = v, dragStep = 0.5f, origin = 0f },
            new ManualAxis { name = "J3", unit = "°", get = () => target.z, set = v => target.z = v, dragStep = 0.5f, origin = 0f },
            new ManualAxis { name = "J4", unit = "°", get = () => rotate.x, set = v => rotate.x = v, dragStep = 0.5f, origin = 0f },
            new ManualAxis { name = "J5", unit = "°", get = () => rotate.y, set = v => rotate.y = v, dragStep = 0.5f, origin = 0f },
            new ManualAxis { name = "J6", unit = "°", get = () => rotate.z, set = v => rotate.z = v, dragStep = 0.5f, origin = 0f },
        };
    }

    /// <summary>手動モードか（true=上位指令を無視して target/rotate で表示）。</summary>
    public bool IsManual => isManual;

    /// <summary>マニュアルの関節角をすぐ姿勢に当てる（MyFixedUpdate のマニュアルの所と同じ）</summary>
    public override void ApplyManualNow()
    {
        if (isManual)
        {
            setTarget(target, rotate);
        }
    }

    /// <summary>手動モードの ON/OFF（ゴール姿勢を画面で作るときに ON）。</summary>
    public void SetManual(bool on)
    {
        isManual = on;
    }

    /// <summary>手動姿勢を J1..J6(度) で設定（isManual 時に表示へ反映）。rates=1 前提の素の度。</summary>
    public void SetManualJointsDeg(double[] j)
    {
        if (j == null || j.Length < 6)
        {
            return;
        }
        target = new Vector3((float)j[0], (float)j[1], (float)j[2]);
        rotate = new Vector3((float)j[3], (float)j[4], (float)j[5]);
    }

    // --- 経路プレビュー用ゴースト（半透明複製。実機モデルは動かさず複製だけ動かす） ---
    /// <summary>ロボットの半透明複製(ゴースト)を生成して返す。既定は未対応(null)。サブクラスで実装。</summary>
    public virtual GameObject CreateGhost()
    {
        return null;
    }

    /// <summary>ゴーストを J1..J6(度) の姿勢にする。</summary>
    public virtual void PoseGhostDeg(double[] j16)
    {
    }

    /// <summary>ゴーストを破棄する。</summary>
    public virtual void DestroyGhost()
    {
    }

    /// <summary>
    /// 目標位置セット
    /// </summary>
    /// <param name="target"></param>
    public virtual void setTarget(Vector3 targe, Vector3 rotate)
    {
        SetTarget(target.x, target.y, target.z, rotate.x, rotate.y, rotate.z);
    }

    /// <summary>
    /// 目標位置セット
    /// </summary>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <param name="z"></param>
    /// <param name="rx"></param>
    /// <param name="ry"></param>
    /// <param name="rz"></param>
    public virtual void SetTarget(float x, float y, float z, float rx, float ry, float rz)
    {
    }

    /// <summary>
    /// 当たり判定追加
    /// </summary>
    protected override void SetCollision()
    {
    }

    /// <summary>
    /// パラメータセット
    /// </summary>
    /// <param name="unitSetting"></param>
    /// <param name="robo"></param>
    public override void SetParameter(UnitSetting unitSetting, object obj)
    {
        base.SetParameter(unitSetting, obj);
    }

    /// <summary>
    /// モデル再構築
    /// </summary>
    /// <param name="instance"></param>
    protected override void ModelRestructProcess()
    {
        if (robo.headUnit != null)
        {
            HeadObject = robo.headUnit.unitObject;
        }
    }
    #endregion 関数
}
