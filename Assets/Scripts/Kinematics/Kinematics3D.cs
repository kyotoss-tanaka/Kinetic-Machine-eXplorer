using Parameters;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Unity.VisualScripting;
using UnityEngine;

public class Kinematics3D : KinematicsBase
{
    /// <summary>
    /// キャンバス表示
    /// </summary>
    protected override bool isCanvas { get { return true; } }

    #region プロパティ
    [SerializeField]
    protected TagInfo X;

    [SerializeField]
    protected TagInfo Y;

    [SerializeField]
    protected TagInfo Z;

    [SerializeField]
    protected Vector3 target;

    protected List<MotionInternal> tmActs { get; set; } = new();

    protected float offsetX;
    protected float offsetY;
    protected float offsetZ;

    /// <summary>
    /// 初期の目標（ツールオフセットを足す前）。型がモデルの初期姿勢の先端位置を求めて入れる（求めない型は 0）
    /// </summary>
    protected Vector3 initialTargetRaw = Vector3.zero;

    /// <summary>
    /// 初期の目標を型が求めたか（求めない型は従来どおり 0 を使う）
    /// </summary>
    protected bool hasInitialTarget = false;

    /// <summary>
    /// 初期の目標（ツールオフセット込み。タグが空の軸と、手動に切り替えた時の始めの値に使う）
    /// </summary>
    protected Vector3 InitialTarget
    {
        get
        {
            return hasInitialTarget ? FromRawTarget(initialTargetRaw) + new Vector3(offsetX, offsetY, offsetZ) : Vector3.zero;
        }
    }

    /// <summary>
    /// 座標の反転（RobotInfo.json の inverts）を使う型か。6軸多関節は使わない
    /// </summary>
    protected virtual bool CanInvert
    {
        get { return true; }
    }

    /// <summary>
    /// 目標の k 軸（0:X 1:Y 2:Z）を反転するか（RobotInfo.json の inverts [X, Y, Z]。無い・足りない軸は反転しない）。
    /// 置き方（天吊り・床置き・倒して置く）で座標の向きが変わるロボットに、機械ごとに指定する
    /// </summary>
    protected bool Invert(int k)
    {
        return CanInvert && (robo != null) && (robo.inverts != null) && (k < robo.inverts.Count) && robo.inverts[k];
    }

    /// <summary>k 軸の向き（反転なら -1）</summary>
    protected float InvertSign(int k)
    {
        return Invert(k) ? -1f : 1f;
    }

    /// <summary>
    /// 目標（オフセットを引いた値）→ SetTarget に渡す形。既定は inverts の軸の符号を反転するだけ
    /// </summary>
    protected virtual Vector3 ToRawTarget(Vector3 value)
    {
        return new Vector3(InvertSign(0) * value.x, InvertSign(1) * value.y, InvertSign(2) * value.z);
    }

    /// <summary>
    /// SetTarget に渡す形 → 目標（オフセットを引いた値）。ToRawTarget の逆
    /// </summary>
    protected virtual Vector3 FromRawTarget(Vector3 raw)
    {
        return new Vector3(InvertSign(0) * raw.x, InvertSign(1) * raw.y, InvertSign(2) * raw.z);
    }

    /// <summary>
    /// 型の目標の範囲（txMin～txMax など。SetTarget に渡す形で決めてある）を、目標の形で。反転する軸は符号を裏返す
    /// </summary>
    protected (float lo, float hi) TargetRange(int k)
    {
        var (lo, hi) = (k == 0) ? (txMin, txMax) : (k == 1) ? (tyMin, tyMax) : (tzMin, tzMax);
        return Invert(k) ? (-hi, -lo) : (lo, hi);
    }
    #endregion プロパティ

    #region 変数
    protected RobotSetting robo;
    protected float txMax = 0;
    protected float txMin = 0;
    protected float tyMax = 0;
    protected float tyMin = 0;
    protected float tzMax = 0;
    protected float tzMin = 0;
    #endregion 変数

    #region 関数

    // Start is called before the first frame update
    protected override void Start()
    {
        if (baseObject == null)
        {
            ModelRestruct();
        }
        // 初期の目標をモデルの初期姿勢にし、Inspector の目標にも入れておく（手動に切り替えた時にここから動き始める）
        InitModelPoseTarget();
        target = InitialTarget;
    }

    /// <summary>
    /// 型がモデルの初期姿勢から目標（SetTarget に渡す形＝ツールオフセットを引いた値）を求める。求められない型は false
    /// </summary>
    protected virtual bool TryModelPoseTarget(out Vector3 raw)
    {
        raw = Vector3.zero;
        return false;
    }

    /// <summary>
    /// 関節がすべて 0 の時の目標（オフセット前。順運動学で求められる型だけ true）。マニュアル操作の「原点位置」に使う
    /// </summary>
    protected virtual bool TryJointOriginTarget(out Vector3 raw)
    {
        raw = Vector3.zero;
        return false;
    }

    /// <summary>
    /// 関節の値の時の目標（オフセット前。順運動学で求められる型だけ true）。
    /// マニュアルで関節を直接動かしている時の X・Y・Z の表示に使う
    /// </summary>
    protected virtual bool TryJointsTarget(float[] q, out Vector3 raw)
    {
        raw = Vector3.zero;
        return false;
    }

    // ---- マニュアルで関節を直接動かす口。既定はモータ負荷の計算と同じ IJointProbe。
    //      IJointProbe を持たない型（モータ負荷の計算に加えたくない型）は、これを上書きして関節を出す ----

    /// <summary>マニュアルで直接動かせる関節の数（無ければ 0）</summary>
    protected virtual int ManualJointCount => (this is IJointProbe p) ? p.JointCount : 0;

    /// <summary>関節の名前</summary>
    protected virtual string ManualJointName(int j) => (this is IJointProbe p) ? p.JointName(j) : $"a{j}";

    /// <summary>回転の関節か</summary>
    protected virtual bool ManualJointRotary(int j) => (this is IJointProbe p) ? p.IsRotary(j) : true;

    /// <summary>関節の今の値</summary>
    protected virtual float GetManualJoint(int j) => (this is IJointProbe p) ? p.GetJoint(j) : 0f;

    /// <summary>関節の値を当てて部品を動かす</summary>
    protected virtual void PoseManualJoints(float[] q)
    {
        if (this is IJointProbe p)
        {
            p.PoseJoints(q);
        }
    }

    /// <summary>
    /// マニュアルで関節を直接動かしている時は、その関節の値から順運動学で解いた目標（ツールオフセット込み）。
    /// それ以外は今の目標
    /// </summary>
    private Vector3 ManualTarget()
    {
        if ((manualJoints != null) && TryJointsTarget(manualJoints, out var raw))
        {
            return FromRawTarget(raw) + new Vector3(offsetX, offsetY, offsetZ);
        }
        return target;
    }

    /// <summary>
    /// モータの原点の姿勢の目標（オフセット前）。ロボットの定義の joints に全部の関節のモータの原点がある時だけ。
    /// 計算上の角度の 0 は実機のモータの原点と関係が無く、そこへ動かすと混乱するので、未設定の型は原点位置を出さない（false）。
    /// 関節を直接動かせない型は TryJointOriginTarget（型の関節 0）
    /// </summary>
    private bool TryJointsOrigin(out Vector3 raw)
    {
        raw = Vector3.zero;
        if (ManualJointCount > 0)
        {
            var def = RobotDefinitions.Resolve(unitSetting);
            var q = new float[ManualJointCount];
            for (var j = 0; j < q.Length; j++)
            {
                var jd = def?.Joint(j);
                if (jd == null)
                {
                    return false;
                }
                q[j] = jd.origin;
            }
            return TryJointsTarget(q, out raw);
        }
        return TryJointOriginTarget(out raw);
    }

    /// <summary>
    /// 原点位置の目標（ツールオフセット込み）：モータがすべて 0° の姿勢。
    /// 関節を動かせる型でモータの原点が未設定なら出さない。関節を動かせない型はモデルの初期姿勢。どちらも無ければ false
    /// </summary>
    private bool TryOriginTarget(out Vector3 t)
    {
        if (TryJointsOrigin(out var raw))
        {
            t = FromRawTarget(raw) + new Vector3(offsetX, offsetY, offsetZ);
            return true;
        }
        if (ManualJointCount > 0)
        {
            t = Vector3.zero;
            return false;
        }
        t = InitialTarget;
        return hasInitialTarget;
    }

    /// <summary>
    /// 初期の目標をモデルの初期姿勢にする。求めた目標で一度 SetTarget を呼び、
    /// ロボットの全部品の向き・位置がモデルと一致することを確かめてから使う（一致しなければ部品を元に戻し、従来どおり 0）
    /// </summary>
    protected void InitModelPoseTarget()
    {
        if (hasInitialTarget || !TryModelPoseTarget(out var raw))
        {
            return;
        }
        if (VerifyModelPose(() => SetTarget(raw.x, raw.y, raw.z), out var error))
        {
            initialTargetRaw = raw;
            hasInitialTarget = true;
            Debug.Log($"[Robot] {unitSetting.name}: 初期の目標＝モデルの初期姿勢 ({raw.x:0.0}, {raw.y:0.0}, {raw.z:0.0})（オフセット前）");
        }
        else
        {
            Debug.LogWarning($"[Robot] {unitSetting.name}: モデルの初期姿勢を目標にできませんでした（{error}）。初期の目標は 0 のままにします");
        }
    }

    /// <summary>
    /// apply を実行して、ロボットの全部品の向き・位置がモデルの初期姿勢と一致するかを確かめる。
    /// 一致しなければ部品を元に戻す
    /// </summary>
    protected bool VerifyModelPose(System.Action apply, out string error)
    {
        error = "";
        var root = (unitSetting != null) ? unitSetting.moveObject : null;
        if (root == null)
        {
            error = "モデルが無い";
            return false;
        }
        var parts = root.GetComponentsInChildren<Transform>(true);
        var rots = new Quaternion[parts.Length];
        var poss = new Vector3[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            rots[i] = parts[i].localRotation;
            poss[i] = parts[i].localPosition;
        }
        try
        {
            apply();
        }
        catch (System.Exception ex)
        {
            error = ex.Message;
        }
        var maxAngle = 0f;
        var maxMove = 0f;
        var worst = "";
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i] == null)
            {
                continue;
            }
            var a = Quaternion.Angle(rots[i], parts[i].localRotation);
            var m = Vector3.Distance(poss[i], parts[i].localPosition) * 1000f;
            if ((a > maxAngle) || (m > maxMove))
            {
                worst = parts[i].name;
            }
            maxAngle = Mathf.Max(maxAngle, float.IsNaN(a) ? 999f : a);
            maxMove = Mathf.Max(maxMove, float.IsNaN(m) ? 999f : m);
        }
        var ok = (error == "") && (maxAngle < 0.05f) && (maxMove < 0.05f);
        if (!ok)
        {
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] != null)
                {
                    parts[i].localRotation = rots[i];
                    parts[i].localPosition = poss[i];
                }
            }
            if (error == "")
            {
                error = $"部品のずれ 最大 {maxAngle:0.000}° / {maxMove:0.000}mm（{worst}）";
            }
        }
        return ok;
    }

    /// <summary>
    /// マニュアルで Z（ヘッドの回転）を動かせるか（ヘッドを回す軸が無い型は false）
    /// </summary>
    protected virtual bool HasManualZ
    {
        get { return true; }
    }

    /// <summary>
    /// マニュアルの Z の単位（型で決まる。MPX-RX はヘッドの回転で °、パラレルリンクは高さで mm）
    /// </summary>
    protected virtual bool ManualZRotary
    {
        get { return true; }
    }

    /// <summary>
    /// 目標の軸 k（0=X・1=Y・2=Z）が回転（°）か。時間割の軸で動くロボットはその軸の種類、ほかは型で決まる（X・Y は mm）
    /// </summary>
    private bool AxisRotary(int k)
    {
        if (UsesTimeChartAxes && (k < tmActs.Count) && (tmActs[k] != null))
        {
            return tmActs[k].isRotate;
        }
        return (k == 2) && ManualZRotary;
    }

    /// <summary>
    /// 目標の値 ÷ 表示の値。時間割の軸で動くロボットは目標 = 軸の値 × 1000 なので、回転の軸（°）は 1000（MPX-RX の SetTarget で 1000 で割る）
    /// </summary>
    private float AxisScale(int k)
    {
        return (UsesTimeChartAxes && (k < tmActs.Count) && (tmActs[k] != null) && tmActs[k].isRotate) ? 1000f : 1f;
    }

    /// <summary>
    /// マニュアルで動かせる軸（目標の X・Y・Z。単位は軸ごとに mm か °）
    /// </summary>
    public override List<ManualAxis> GetManualAxes()
    {
        // X・Y・Z を動かしたら、関節を直接動かしている状態をやめて逆解に戻す
        // 時間割の軸で動くロボットは、X・Y・Z の範囲を時間割の軸から（可動範囲があればそれ、無ければ 1 サイクルで通る範囲）
        // 時間割の軸で動かないロボットは、型の目標の範囲（txMin〜txMax など。入っていない型は無制限）
        // （反転する軸は TargetRange で符号を裏返す）
        (float lo, float hi) TypeRange(int k) => TargetRange(k);
        float Lo(int k) => TryTimeChartRange(k, out var lo, out _, out _) ? lo / AxisScale(k)
            : (!UsesTimeChartAxes && (TypeRange(k).hi > TypeRange(k).lo)) ? TypeRange(k).lo : float.NegativeInfinity;
        float Hi(int k) => TryTimeChartRange(k, out _, out var hi, out _) ? hi / AxisScale(k)
            : (!UsesTimeChartAxes && (TypeRange(k).hi > TypeRange(k).lo)) ? TypeRange(k).hi : float.PositiveInfinity;
        ManualAxis Target(int k, string name)
        {
            var rotary = AxisRotary(k);
            var scale = AxisScale(k);
            return new ManualAxis
            {
                name = name,
                unit = rotary ? "°" : "mm",
                // 関節を直接動かしている時は、関節の値から順運動学で解いた位置を出す
                get = () => ManualTarget()[k] / scale,
                set = v =>
                {
                    // 関節を直接動かしていた時は、その姿勢の目標から X・Y・Z を動かす（ほかの成分が前の目標に戻らないように）
                    target = ManualTarget();
                    manualJoints = null;
                    target[k] = v * scale;
                },
                dragStep = rotary ? 0.5f : 1f,
                min = Lo(k),
                max = Hi(k),
                // 原点位置：モータがすべて 0° の姿勢の目標（一旦出さない。下の関節の行と一緒にコメントを外す）
                // origin = TryOriginTarget(out var ot) ? ot[k] / scale : null,
            };
        }
        var axes = new List<ManualAxis> { Target(0, "X"), Target(1, "Y") };
        if (HasManualZ)
        {
            axes.Add(Target(2, "Z"));
        }
        // 関節（a0・a1 など）を直接動かす（関節の向き・回転中心の設定を確かめる用。モータの負荷の計算と同じ IJointProbe を使う）
        // ※計算上の角度は実機のモータの原点と違い混乱するので、一旦出さない（12/8）。出す時は下のコメントを外す。
        //   X・Y・Z の原点位置（上の origin）も同じく一旦出さない
        // if (ManualJointCount > 0)
        // {
        //     // 関節の行は実機のモータの角度で出す（ロボットの定義の joints にモータの原点・回る向きがある関節だけ。無い関節は計算上の角度）
        //     var def = RobotDefinitions.Resolve(unitSetting);
        //     for (var j = 0; j < ManualJointCount; j++)
        //     {
        //         var jj = j;
        //         var rotary = ManualJointRotary(jj);
        //         var jd = def?.Joint(jj);
        //         var sign = ((jd != null) && (jd.sign < 0)) ? -1f : 1f;
        //         var org = (jd != null) ? jd.origin : 0f;
        //         float ToMotor(float calc) => (jd == null) ? calc : rotary ? Mathf.DeltaAngle(0f, sign * (calc - org)) : sign * (calc - org);
        //         float ToCalc(float motor) => (jd == null) ? motor : org + sign * motor;
        //         axes.Add(new ManualAxis
        //         {
        //             name = ((jd != null) && !string.IsNullOrEmpty(jd.name)) ? jd.name : ManualJointName(jj),
        //             unit = rotary ? "°" : "mm",
        //             note = (jd == null) ? "モータの原点・回る向きが未設定のため、計算上の角度です（RobotModels.json の joints）" : null,
        //             get = () => ToMotor(((manualJoints != null) && (jj < manualJoints.Length)) ? manualJoints[jj] : GetManualJoint(jj)),
        //             set = m =>
        //             {
        //                 var v = ToCalc(m);
        //                 if ((manualJoints == null) || (manualJoints.Length != ManualJointCount))
        //                 {
        //                     // 今の関節の値から始める
        //                     manualJoints = new float[ManualJointCount];
        //                     for (var k = 0; k < manualJoints.Length; k++)
        //                     {
        //                         manualJoints[k] = GetManualJoint(k);
        //                     }
        //                 }
        //                 manualJoints[jj] = v;
        //             },
        //             dragStep = rotary ? 0.5f : 1f,
        //             // 原点位置はモータの 0°（モータの原点の姿勢の目標を求められる型だけ。X・Y・Z はその目標になる）。
        //             // 逆解ではなく関節を直接当てる（R6 は r1＝r2 で関節 0 が折りたたんだ特異点になり、逆解では戻らない）
        //             origin = TryJointsOrigin(out _) ? 0f : null,
        //         });
        //     }
        // }
        return axes;
    }

    /// <summary>マニュアルで関節を直接動かしている時の関節の値（null＝X・Y・Z の目標から逆解で決める）</summary>
    private float[] manualJoints;

    /// <summary>マニュアルの値をすぐ姿勢に当てる（MyFixedUpdate のマニュアルの所と同じ）</summary>
    public override void ApplyManualNow()
    {
        if (!isManual)
        {
            return;
        }
        if ((manualJoints != null) && (ManualJointCount == manualJoints.Length))
        {
            PoseManualJoints(manualJoints);
        }
        else
        {
            manualJoints = null;
            setTarget(target);
        }
    }

    protected override void MyFixedUpdate()
    {
        if (isManual)
        {
            if ((manualJoints != null) && (ManualJointCount == manualJoints.Length))
            {
                PoseManualJoints(manualJoints);
            }
            else
            {
                manualJoints = null;
                setTarget(target);
            }
        }
        else
        {
            manualJoints = null;
            if (robo.isTm)
            {
                // タイムチャートからタグ取得
                if (tmActs.Count > 0)
                {
                    var x = tmActs[0] != null ? tmActs[0].nowValue : 0;
                    var y = tmActs[1] != null ? tmActs[1].nowValue : 0;
                    var z = tmActs[2] != null ? tmActs[2].nowValue : 0;
                    // mm単位系に変換
                    target.x = x * 1000f;
                    target.y = y * 1000f;
                    target.z = z * 1000f;
                    setTarget(target);
                }
            }
            else
            {
                // タグからデータ取得
                if (robo.tags.Count >= 3)
                {
                    // タグが空の軸は 0 ではなく初期の目標（モデルの初期姿勢）を使う
                    // （以前は 0 になり、範囲を持たない型ではアームを根元に折りたたんだ姿勢になっていた）
                    var initial = InitialTarget;
                    var x = string.IsNullOrEmpty(robo.tags[0]) ? initial.x : GetTagValueF(robo.tags[0], ref X) / (robo.rates[0] == 0 ? 1000f : robo.rates[0] / 1000f);
                    var y = string.IsNullOrEmpty(robo.tags[1]) ? initial.y : GetTagValueF(robo.tags[1], ref Y) / (robo.rates[1] == 0 ? 1000f : robo.rates[1] / 1000f);
                    var z = string.IsNullOrEmpty(robo.tags[2]) ? initial.z : GetTagValueF(robo.tags[2], ref Z) / (robo.rates[2] == 0 ? 1000f : robo.rates[2] / 1000f);
                    // mm単位系に変換済み
                    target.x = CheckRangeF(x, TargetRange(0).lo, TargetRange(0).hi);
                    target.y = CheckRangeF(y, TargetRange(1).lo, TargetRange(1).hi);
                    target.z = CheckRangeF(z, TargetRange(2).lo, TargetRange(2).hi);
                    setTarget(target);
                }
            }
        }
    }

    /// <summary>
    /// 今の目標（mm。モータの負荷の計算で、仮に動かした後に戻すのに使う）
    /// </summary>
    public Vector3 CurrentTarget => target;

    /// <summary>
    /// 目標を時間割の軸（MotionInternal の nowValue × 1000 → X・Y・Z）から受けているか
    /// </summary>
    public bool UsesTimeChartAxes => (robo != null) && robo.isTm && (tmActs != null) && (tmActs.Count >= 3);

    /// <summary>時間割の軸ごとの範囲（目標の値 = 軸の値 × 1000）。SetParameter で作り直す</summary>
    private (bool ok, float lo, float hi, bool stroke)[] tmRanges;

    /// <summary>
    /// 時間割の軸 k（0=X・1=Y・2=Z）の範囲を、目標と同じ値（軸の値 × 1000）で返す。
    /// KMXTool でその軸（ロボットの下のタイムチャートのユニット）に可動範囲を入れていればそれ（stroke = true）、
    /// 無ければ動作設定どおりの 1 サイクルで通る範囲。時間割の軸で動かないロボット・作れない軸は false
    /// </summary>
    public bool TryTimeChartRange(int k, out float lo, out float hi, out bool stroke)
    {
        lo = hi = 0f;
        stroke = false;
        if (!UsesTimeChartAxes || (k < 0) || (k >= tmActs.Count))
        {
            return false;
        }
        if ((tmRanges == null) || (tmRanges.Length != tmActs.Count))
        {
            tmRanges = new (bool, float, float, bool)[tmActs.Count];
            for (var i = 0; i < tmActs.Count; i++)
            {
                var mi = tmActs[i];
                if (mi == null)
                {
                    continue;
                }
                if (mi.TryStrokeRange(out _, out var a, out var b))
                {
                    tmRanges[i] = (true, a * 1000f, b * 1000f, true);
                }
                else if (mi.TryBuildCycle(out var pos, out _) && (pos != null) && (pos.Length > 0))
                {
                    var vs = pos.Select(p => mi.ValueOf(p) * 1000f).ToList();
                    var l = vs.Min();
                    var h = vs.Max();
                    tmRanges[i] = (h > l, l, h, false);
                }
            }
        }
        var r = tmRanges[k];
        lo = r.lo;
        hi = r.hi;
        stroke = r.stroke;
        return r.ok;
    }

    /// <summary>
    /// 目標を受けている時間割の軸（X・Y・Z。無い軸は null）
    /// </summary>
    public IReadOnlyList<MotionInternal> TimeChartAxes => tmActs;

    /// <summary>
    /// 使用しているタグを取得する
    /// </summary>
    /// <returns></returns>
    public override List<TagInfo> GetUseTags()
    {
        return new List<TagInfo> { X, Y, Z };
    }

    /// <summary>
    /// 目標位置セット
    /// </summary>
    /// <param name="target"></param>
    public virtual void setTarget(Vector3 target)
    {
        var raw = ToRawTarget(new Vector3(target.x - offsetX, target.y - offsetY, target.z - offsetZ));
        SetTarget(raw.x, raw.y, raw.z);
    }

    /// <summary>
    /// 目標位置セット
    /// </summary>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <param name="z"></param>
    public virtual void SetTarget(float x, float y, float z)
    {
    }

    /// <summary>
    /// 当たり判定追加
    /// </summary>
    protected override void SetCollision()
    {
        /*
        // 当たり判定追加
        foreach (var mesh in this.GetComponentsInChildren<MeshRenderer>())
        {
            var mf = mesh.GetComponentsInChildren<MeshFilter>();
            int polygonCount = 0;
            foreach (var m in mf)
            {
                polygonCount += m.sharedMesh.triangles.Length / 3;
            }
            if (polygonCount < 256)
            {
                var col = mesh.AddComponent<MeshCollider>();
                col.convex = true;
                col.isTrigger = true;
            }
            else
            {
                var col = mesh.AddComponent<MeshCollider>();
                col.convex = true;
                col.isTrigger = true;
            }
        }
        */
        /*
        // 当たり判定追加
        foreach (var mesh in this.GetComponentsInChildren<MeshFilter>())
        {
            if (mesh.GetComponentInChildren<Collider>() == null)
            {
                var col = mesh.AddComponent<MeshCollider>();
                col.convex = true;
                col.isTrigger = true;
            }
        }
        var rigi = this.AddComponent<Rigidbody>();
        if (rigi != null)
        {
            rigi.useGravity = false;
            rigi.isKinematic = true;
            if (IsCollision)
            {
                this.AddComponent<CollisionScript>();
            }
        }
        */
    }

    /// <summary>
    /// パラメータセット
    /// </summary>
    /// <param name="components"></param>
    /// <param name="scriptables"></param>
    /// <param name="kssInstanceIds"></param>
    /// <param name="root"></param>
    public override void SetParameter(List<Component> components, List<KssPartsBase> scriptables, List<KssInstanceIds> kssInstanceIds, JsonElement root)
    {
        base.SetParameter(components, scriptables, kssInstanceIds, root);
        X = GetTagInfoFromPrm(scriptables, kssInstanceIds, root, "X");
        Y = GetTagInfoFromPrm(scriptables, kssInstanceIds, root, "Y");
        Z = GetTagInfoFromPrm(scriptables, kssInstanceIds, root, "Z");
    }

    /// <summary>
    /// パラメータセット
    /// </summary>
    /// <param name="unitSetting"></param>
    /// <param name="robo"></param>
    public override void SetParameter(UnitSetting unitSetting, object obj)
    {
        robo = (RobotSetting)obj;
        base.SetParameter(unitSetting, robo);
        tmActs = new();
        tmRanges = null;
        foreach (var tm in robo.tmUnits)
        {
            if ((tm != null) && (tm.unitObject != null))
            {
                tmActs.Add(tm.unitObject.GetComponent<MotionInternal>());
            }
            else
            {
                tmActs.Add(null);
            }
        }
        // ツールオフセット
        offsetX = 0;
        offsetY = 0;
        offsetZ = 0;
        if (robo.offset != null)
        {
            offsetX = robo.offset.Count < 1 ? 0:  robo.offset[0];
            offsetY = robo.offset.Count < 2 ? 0 : robo.offset[1];
            offsetZ = robo.offset.Count < 3 ? 0 : robo.offset[2];
        }
    }
    #endregion 関数
}
