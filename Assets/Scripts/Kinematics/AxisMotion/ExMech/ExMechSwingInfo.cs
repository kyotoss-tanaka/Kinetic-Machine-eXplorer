using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 揺動機構：直動軸（シリンダ/直動モータ）の伸縮で揺動アームを振る機構。
/// 直動軸の根本が固定ピボット（首振り）、先端（リンク=連結点）が固定回転軸を持つアームに連結される。
/// 幾何解: 「本体回転中心Aから半径L（初期軸長＋ストローク）の円」と「アーム回転中心Cから半径R（アーム長）の円」の
/// 交点＝連結点J を解き、アーム=C→J方向、本体/ロッド=A→J方向に配置する。
/// スロット: axisInfos[0]=直動軸本体, [1]=揺動アーム, [2]=リンク（連結部品）。主軸(mainAxis)=直動軸の可動側（ロッド）。
/// 駆動: 動作テーブルの直動＋拡張機構モード変更（SetMovePosで目標ローカル位置を受ける）。
/// </summary>
public class ExMechSwingInfo : ExMechInfo
{

    private Vector3 pntA;        // 直動軸本体の回転中心（初期・ワールド。軸判定と定数算出用）
    private Vector3 pntC;        // 揺動アームの回転中心（初期・ワールド）
    private Vector3 dir0;        // 初期の軸方向（A→初期連結点J0）
    private float len0;          // 初期の軸長 |A→J0|（3D）
    private Vector3 planeN;      // アームの回転軸（初期・ワールド）
    // アーム角θの厳密解用（連結点J(θ)=C+R(θ)v0 と |J(θ)-A|=軸長 を直接解く。並行リンクと同じ「実回転軸まわりの回転」方式）
    // ※これらは長さ・内積のみに使うため、機械が剛体移動しても値は不変
    private Vector3 v0;          // C→初期連結点
    private Vector3 vPar;        // v0の軸方向成分
    private Vector3 vPerp;       // v0の軸直交成分
    private Vector3 nCrossVPerp; // 軸×v0直交成分
    private Vector3 wCA;         // A→C（固定）
    private float lastTheta;     // 前回のアーム角（枝の連続性用）

    /// <summary>回る軸の設定（ExMechSetting.swingAxis。0＝自動・1＝X・2＝Y・3＝Z。主軸基準）</summary>
    public int swingAxis;
    /// <summary>
    /// 1 回に解いて進むストローク（m）。毎回、初めの姿勢（ストローク 0・θ=0）から今のストロークまでこの刻みで、前回角に近い組み方を選びながら解く。
    /// 前の計算に左右されないので、処理落ちで大きく動いても・途中でおかしくなっても次の計算で戻る（2026-12-09。
    /// 以前は前回角に近い方を一度で選んでいて、大きく動くともう一方の組み方へ入れ替わって戻らなかった）
    /// </summary>
    private const float StepStroke = 0.002f;
    private bool solverReady;

    // 親ユニットの動きに追従するため、幾何はユニット追従フレーム（workSpace）ローカルで保持し、毎フレームワールドへ変換する
    private Transform frame;         // 基準フレーム（workSpace。ユニットと一緒に動く）
    private Vector3 aL;              // 本体回転中心（フレームローカル）
    private Vector3 cL;              // アーム回転中心（フレームローカル）
    private Vector3 v0L;             // C→初期連結点（フレームローカル）
    private Vector3 dir0L;           // 初期軸方向（フレームローカル）
    private Vector3 nL;              // 回転軸（フレームローカル）
    private Vector3 rodPosL;         // ロッド初期位置（フレームローカル）
    private Quaternion rotBodyRel;   // フレーム基準の初期姿勢（本体/アーム/ロッド/リンク）
    private Quaternion rotArmRel;
    private Quaternion rotRodRel;
    private Quaternion rotLinkRel;

    /// <summary>各スロットにモデル本体が登録されているか（falseなら回転中心指定の位置参照のみで、モデルは動かさない）</summary>
    private bool hasBodyModel;
    private bool hasArmModel;
    private bool hasLinkModel;

    /// <summary>
    /// スロットの基準点を取得する。モデル本体があればroot（回転中心指定があればその中心）、
    /// モデル未登録なら回転中心指定部品の「原点」（位置参照のみ＝モデルは動かさない）。
    /// ※位置参照のみの場合、ロッドエンド等の非対称部品ではバウンズ中心が関節中心とずれるため原点を使う。
    /// 　原点が関節中心にあるノードを参照すること（Ctrl+クリック選択で出る軸表示の位置＝原点）。
    /// </summary>
    private static bool TryGetSlotPoint(ExMechAxisInfo axis, out Vector3 point, out bool hasModel)
    {
        if ((axis != null) && (axis.model != null))
        {
            point = axis.root.position;
            hasModel = true;
            return true;
        }
        if ((axis != null) && (axis.pivotSource != null))
        {
            point = axis.pivotSource.transform.position;
            hasModel = false;
            return true;
        }
        point = Vector3.zero;
        hasModel = false;
        return false;
    }

    /// <summary>警告ログの抑制用（1秒ごと）</summary>
    private float lastLogTime = float.MinValue;

    /// <summary>
    /// 初期化処理
    /// </summary>
    public override void Initialize()
    {
        if (axisInfos.Count < 3)
        {
            Debug.LogWarning($"揺動機構: 直動軸本体/揺動アーム/リンクの3スロットが必要です");
            return;
        }
        if (commandModel == null)
        {
            Debug.LogWarning($"揺動機構: 指令モデル（ダミー）が未設定です（直動指令が機構に届きません）");
            return;
        }
        // 駆動値（ローカル位置）の基準。
        // 指令はダミー（commandModel）に載る。主軸モデルは下の RenewPos で機構が姿勢を
        // 書き換えるため、指令の入力には使えない（自分の出力を読み返してしまう）
        initExPos = commandModel.transform.localPosition;

        // 各スロットの基準点（モデル本体のroot、またはモデル未登録なら回転中心指定部品の中心＝位置参照のみ）。
        // 位置参照のみのスロットは、他ユニット・他機構が管理しているモデルの回転中心だけを借り、モデルは一切動かさない
        if (!TryGetSlotPoint(axisInfos[0], out pntA, out hasBodyModel))
        {
            Debug.LogWarning($"揺動機構: 直動軸本体のモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[1], out pntC, out hasArmModel))
        {
            Debug.LogWarning($"揺動機構: 揺動アームのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[2], out var j0, out hasLinkModel))
        {
            Debug.LogWarning($"揺動機構: リンクのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!hasBodyModel || !hasArmModel || !hasLinkModel)
        {
            Debug.Log($"揺動機構: 位置参照のみのスロット → 本体={!hasBodyModel} アーム={!hasArmModel} リンク={!hasLinkModel}（該当スロットのモデルは動かさない）");
        }
        var axis0 = j0 - pntA;
        len0 = axis0.magnitude;
        dir0 = len0 > 1e-9f ? axis0 / len0 : Vector3.forward;

        // 回転軸の決定：本体回転中心・アーム回転中心・連結点（リンク）の3点は揺動面内に並ぶため、
        // 3点が張る面の法線＝回転軸となる。ただし原点の採り方で 3 点が同じ面に無いことがあるので、
        // 回転軸は直動の向き（A→J）と必ず直交することも使って選ぶ（ChooseAxis）。
        // ※判定は「主軸基準の座標系」（主軸モデルの親＝動作方向X/Y/Zが定義される座標系）で行う。
        //   使うのは各部品の原点（＝回転中心）のみで部品のローカル軸は信用しない。
        //   据え付けが斜めでも親座標系ごと傾くため、この座標系では機構の軸が純軸に揃う。
        //   採用した軸は親座標系の純軸にスナップし、ワールドへ変換して使う（計測オフセットの影響を受けないように）。
        var frameRot = mainAxis.model.transform.parent != null
            ? mainAxis.model.transform.parent.rotation
            : Quaternion.identity;
        var frameInv = Quaternion.Inverse(frameRot);
        var aF = frameInv * pntA;
        var cF = frameInv * pntC;
        var jF = frameInv * j0;
        // 3原点が張る平面の実法線（主軸基準）と直動の向きから純軸を選ぶ（ChooseAxis）
        // （角度は親座標系の純軸なので採寸オフセットに影響されない）
        var unitName = workSpace.transform.parent != null ? workSpace.transform.parent.name : workSpace.name;
        var dirF = (jF - aF).normalized;
        var nF = Vector3.Cross(cF - aF, jF - aF);
        var hasPlane = nF.magnitude >= 1e-9f;
        if (hasPlane)
        {
            nF.Normalize();
        }

        // 1. 設定（swingAxis 1〜3）があれば、その純軸を使う（3 点の面の向きは使わない。並行リンクが主軸の設定から軸を取るのと同じ考え方）。
        //    原点の位置だけでは決められないデータ（アームの原点が回る軸の向きに大きくずれている等）のため。
        //    設定した軸が直動の向きとほぼ平行（|cos| > OrthoTol）なら、回れないので警告して自動に戻す
        var axisIndex = -1;
        string normalSrc = null;
        if ((swingAxis >= 1) && (swingAxis <= 3))
        {
            var set = swingAxis - 1;
            if (Mathf.Abs(dirF[set]) > OrthoTol)
            {
                Debug.LogWarning($"揺動機構: [{unitName}] 設定の回転の向き（{"XYZ"[set]}）が直動の向き {dirF:F2} とほぼ平行なので使えません。自動で決めます" +
                    "（KMXTool の拡張機構（揺動）で回転の向きを確かめてください）");
            }
            else
            {
                axisIndex = set;
                normalSrc = $"回転の向き＝設定（{"XYZ"[set]}）・主軸基準（直動の向き={dirF:F2}" + (hasPlane ? $"・3 点の面の向き={nF:F2}）" : "）");
            }
        }

        // 2. 自動（0、または設定が使えない時）：3 つの原点の面の向きと直動の向きから選ぶ（ChooseAxis）
        if (axisIndex < 0)
        {
            if (!hasPlane)
            {
                Debug.LogWarning($"揺動機構: [{unitName}] 3つの回転中心がほぼ一直線/同一点にあり回転軸を決定できません" +
                    "（KMXTool の拡張機構（揺動）で回転の向きを設定してください）");
                return;
            }
            axisIndex = ChooseAxis(nF, dirF, out var byDir, out var tie);
            var name = "XYZ"[axisIndex];
            normalSrc = $"主軸基準{name}軸・自動（実法線={nF:F2}・直動の向き={dirF:F2}）";
            const string AskSetting = "KMXTool の拡張機構（揺動）で回転の向きを設定してください";
            // 選んだ軸と実法線が 10° より離れていれば、3 つの原点が同じ面に無い（採り方のずれ）。軸の向きのずれ量をログに出す
            if (Mathf.Abs(nF[axisIndex]) < Mathf.Cos(10f * Mathf.Deg2Rad))
            {
                var along = new[] { aF[axisIndex], cF[axisIndex], jF[axisIndex] };
                var spread = (Mathf.Max(along) - Mathf.Min(along)) * 1000f;
                Debug.LogWarning($"揺動機構: [{unitName}] 3 つの原点が同じ面にありません（回転軸の向きに {spread:F0}mm ずれ）。" +
                    (byDir ? $"軸は直動の向きと直交する {name} にしました" : $"軸は面の向きに近い {name} にしました") +
                    $"。違う時は{AskSetting}（{normalSrc}）");
            }
            else if (tie)
            {
                // 直動と直交する軸が 2 つあり、面の向きで決めた（面はきれいでも、原点の採り方で入れ替わることがある）
                Debug.LogWarning($"揺動機構: [{unitName}] 直動の向きと直交する軸が 2 つあり、面の向きで {name} にしました。違う時は{AskSetting}（{normalSrc}）");
            }
        }
        // 軸の ±：自動の時は面の向きの符号（前と同じ）。設定の時は符号を持たない（＋）。回る向きは前回の角度に近い方の解で決まる
        var sign = (hasPlane && (nF[axisIndex] < 0f)) ? -1f : 1f;
        if ((swingAxis >= 1) && (swingAxis <= 3) && (axisIndex == swingAxis - 1))
        {
            sign = 1f;
        }
        var axisF = PureAxis(axisIndex) * sign;
        planeN = frameRot * axisF;
        // θ解析用の分解（投影は使わず、実際の回転円 J(θ)=C+R(θ)v0 で解く）
        v0 = j0 - pntC;
        vPar = planeN * Vector3.Dot(v0, planeN);
        vPerp = v0 - vPar;
        nCrossVPerp = Vector3.Cross(planeN, vPerp);
        wCA = pntC - pntA;
        lastTheta = 0f;
        if (vPerp.sqrMagnitude < 1e-10f)
        {
            Debug.LogWarning($"揺動機構: 連結点がアーム回転軸上にあり解けません（リンク/アーム回転中心の指定を確認してください）");
            return;
        }

        // 幾何・初期姿勢をユニット追従フレーム（workSpace）ローカルで保持する
        // （親ユニットに載っている場合、ワールド固定だと親の動きを打ち消してしまうため）
        frame = workSpace.transform;
        aL = frame.InverseTransformPoint(pntA);
        cL = frame.InverseTransformPoint(pntC);
        v0L = frame.InverseTransformVector(v0);
        dir0L = frame.InverseTransformDirection(dir0);
        nL = frame.InverseTransformDirection(planeN);
        rodPosL = frame.InverseTransformPoint(mainAxis.model.transform.position);
        var frameRotInv = Quaternion.Inverse(frame.rotation);
        rotBodyRel = hasBodyModel ? frameRotInv * axisInfos[0].root.rotation : Quaternion.identity;
        rotArmRel = hasArmModel ? frameRotInv * axisInfos[1].root.rotation : Quaternion.identity;
        rotLinkRel = hasLinkModel ? frameRotInv * axisInfos[2].root.rotation : Quaternion.identity;
        rotRodRel = frameRotInv * mainAxis.model.transform.rotation;

        solverReady = len0 > 1e-6f;
        Debug.Log($"揺動機構: [{workSpace.transform.parent.name}] 初期化 回転軸={normalSrc} 軸長={len0 * 1000f:F1}mm アーム半径={vPerp.magnitude * 1000f:F1}mm 本体中心={pntA} アーム中心={pntC}");
    }

    /// <summary>面の向き（実法線）がこれ以上純軸に近く、その軸が直動の向きと直交していれば、今までどおり面の向きで決める（約 18°）</summary>
    private const float CleanSnap = 0.95f;

    /// <summary>直動の向きと「直交している」とみなす |cos|（約 78°〜90°）</summary>
    private const float OrthoTol = 0.2f;

    /// <summary>直交の度合いの差がこれより小さい 2 軸は、直動の向きでは決めきれない（面の向きで決める）</summary>
    private const float AmbiguousGap = 0.1f;

    /// <summary>0=X・1=Y・2=Z の純軸</summary>
    private static Vector3 PureAxis(int i) => i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward);

    /// <summary>
    /// 回転軸に使う純軸（主軸基準の 0=X・1=Y・2=Z）を選ぶ。nF＝3 つの原点が張る面の法線、dirF＝直動の向き（A→J）。どちらも単位ベクトル。
    /// 回転軸は直動の向きと必ず直交する（直動軸は揺動面の中で伸び縮みする）ことを使う：
    ///   1. 3 つの原点が純軸の面にきれいに並んでいる（|nF| の一番大きい成分 ≥ CleanSnap）うえ、その軸が直動の向きと直交していれば
    ///      （|dot(e, dirF)| ≤ OrthoTol）、今までどおりその軸にする（今まで正しく動いていたデータは変わらない）
    ///   2. そうでなければ、直動の向きといちばん直交する軸（|dot(e, dirF)| が一番小さい軸）にする。
    ///      2 番目との差が AmbiguousGap より小さい時（直動の向きが 3 つ目の軸に沿っていて、2 つの軸がどちらも直交する時）は、
    ///      その 2 つのうち面の向き（|nF| の成分）に近い方にする
    /// 例（7603 R8120-B0「シート上側ストッパー」。アームの回転中心の原点が、ほかの 2 つより回転軸の向き X に 5〜9cm ずれている）：
    ///   A≈(−0.047, 0.375, −0.008)・C≈(0.045, 0.101, −0.013)・J≈(−0.037, 0.084, −0.060)
    ///   nF≈(0.46, 0.17, −0.87) で、面の向きだけで選ぶと Z（横に倒れる）。
    ///   dirF≈(0.03, −0.98, −0.17) → |dot| は X 0.03・Y 0.98・Z 0.17。1 は Z が 0.87＜0.95 で当たらず、2 で X（差 0.14）
    /// 決めきれない形（2 の同点）の例（同じ 7603 シート上側ストッパーの、主軸基準の別の見え方）：直動の向きが X で、Y・Z とも直交する。
    ///   面の向き≈(0.02, 0.46, 0.88) で Z になるが、正しいのは Y（アームの原点が回る軸の向きに、面の中の距離の約 2 倍ずれている）。
    ///   原点の位置だけでは決められないので、設定（ExMechSetting.swingAxis）で軸を決める
    /// </summary>
    /// <param name="byDir">直動の向きで決めたか（2 の場合）</param>
    /// <param name="tie">直動と直交する軸が 2 つあり、面の向きで決めたか（2 の同点）</param>
    public static int ChooseAxis(Vector3 nF, Vector3 dirF, out bool byDir, out bool tie)
    {
        tie = false;
        var byNormal = 0;
        for (var i = 1; i < 3; i++)
        {
            if (Mathf.Abs(nF[i]) > Mathf.Abs(nF[byNormal]))
            {
                byNormal = i;
            }
        }
        if ((Mathf.Abs(nF[byNormal]) >= CleanSnap) && (Mathf.Abs(dirF[byNormal]) <= OrthoTol))
        {
            byDir = false;
            return byNormal;
        }
        // 直動の向きと直交する順（|dot(e, dirF)|＝dirF の成分の大きさが小さい順）
        var order = new[] { 0, 1, 2 };
        Array.Sort(order, (a, b) => Mathf.Abs(dirF[a]).CompareTo(Mathf.Abs(dirF[b])));
        var first = order[0];
        var second = order[1];
        if (Mathf.Abs(dirF[second]) - Mathf.Abs(dirF[first]) >= AmbiguousGap)
        {
            byDir = true;
            return first;
        }
        byDir = false;
        tie = true;
        return Mathf.Abs(nF[first]) >= Mathf.Abs(nF[second]) ? first : second;
    }

    /// <summary>
    /// ストロークからアーム角θを解く（前回角に近い組み方。lastTheta を進める）。解けない形（NaN）は lastTheta を変えない
    /// </summary>
    private float SolveTheta(float stroke, out bool ok)
    {
        // アーム角θの厳密解：連結点 J(θ)=C+R(θ)v0 が |J(θ)-A|=軸長 を満たすθを解く（投影なし・3Dのまま）
        // |J-A|² = |v0|² + |w|² + 2 w・R(θ)v0,  w=C-A
        // w・R(θ)v0 = w・v∥ + cosθ(w・v⊥) + sinθ(w・(n×v⊥)) → αcosθ + βsinθ = k の標準形
        var len3d = len0 + stroke;
        var alpha = Vector3.Dot(wCA, vPerp);
        var beta = Vector3.Dot(wCA, nCrossVPerp);
        var k = (len3d * len3d - v0.sqrMagnitude - wCA.sqrMagnitude) / 2f - Vector3.Dot(wCA, vPar);
        var mag = Mathf.Sqrt(alpha * alpha + beta * beta);
        if (mag < 1e-9f)
        {
            ok = false;
            return float.NaN;
        }
        // リンクが届かない（伸び切り・縮み切り）と解が無い
        ok = Mathf.Abs(k / mag) <= 1f + 1e-5f;
        var ratio = Mathf.Clamp(k / mag, -1f, 1f);   // 範囲外（リンク伸び切り）は端でクランプ
        var phi = Mathf.Atan2(beta, alpha) * Mathf.Rad2Deg;
        var delta = Mathf.Acos(ratio) * Mathf.Rad2Deg;
        var th1 = phi + delta;
        var th2 = phi - delta;
        // 前回角に近い側を採用（枝の連続性）
        var th = (Mathf.Abs(Mathf.DeltaAngle(lastTheta, th1)) <= Mathf.Abs(Mathf.DeltaAngle(lastTheta, th2))) ? th1 : th2;
        th = lastTheta + Mathf.DeltaAngle(lastTheta, th);
        lastTheta = th;
        return th;
    }

    /// <summary>
    /// 位置更新処理
    /// </summary>
    public override void RenewPos()
    {
        solveOk = true;
        if (!solverReady)
        {
            if (Time.unscaledTime - lastLogTime > 1f)
            {
                lastLogTime = Time.unscaledTime;
                Debug.LogWarning($"揺動機構: ソルバ未準備のため停止中（初期化ログ/警告を確認してください）");
            }
            return;
        }
        // 現在のフレーム姿勢からワールドの基準点・軸を再構成する（親ユニットの動きに追従）
        var A = frame.TransformPoint(aL);
        var C = frame.TransformPoint(cL);
        var n = frame.TransformDirection(nL);
        var dir0w = frame.TransformDirection(dir0L);

        // ストローク（初期位置からの直動量・ワールドm。初期軸方向への射影なので符号も自動で決まる）
        // 指令は MotionInternal / MotionExternal がダミー（commandModel）の localPosition に書く。
        // ダミーは機構が一切書き換えないので、読み返しても指令値そのものが得られる
        var stroke = 0f;
        if (commandModel != null)
        {
            var parent = commandModel.transform.parent;
            var deltaLocal = commandModel.transform.localPosition - initExPos;
            var world = parent != null ? parent.TransformVector(deltaLocal) : deltaLocal;
            stroke = Vector3.Dot(world, dir0w);
        }
        // アーム角θの厳密解：連結点 J(θ)=C+R(θ)v0 が |J(θ)-A|=軸長 を満たすθを解く（投影なし・3Dのまま）
        // |J-A|² = |v0|² + |w|² + 2 w・R(θ)v0,  w=C-A
        // w・R(θ)v0 = w・v∥ + cosθ(w・v⊥) + sinθ(w・(n×v⊥)) → αcosθ + βsinθ = k の標準形
        // 初めの姿勢（ストローク 0・θ=0）から今のストロークまで、StepStroke ずつ解いて進む（毎回初めから進むので、前の計算に左右されない）
        lastTheta = 0f;
        var steps = Mathf.Min(Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(stroke) / StepStroke)), 5000);
        for (var s = 1; s < steps; s++)
        {
            SolveTheta(stroke * s / steps, out _);
        }
        var th = SolveTheta(stroke, out var thOk);
        if (float.IsNaN(th))
        {
            solveOk = false;
            return;
        }
        solveOk = thOk;
        var rot = Quaternion.AngleAxis(th, n);
        var J = frame.TransformPoint(cL + Quaternion.AngleAxis(th, nL) * v0L);

        // アーム：回転軸まわりの回転（初期姿勢=角度0）※位置参照のみのスロットは動かさない
        if (hasArmModel)
        {
            axisInfos[1].root.rotation = rot * (frame.rotation * rotArmRel);
        }

        // 本体・ロッド：Aを中心に軸をA→Jへ向ける。ロッドはさらに軸方向へストローク分並進
        var dirNow = (J - A).normalized;
        var q = Quaternion.FromToRotation(dir0w, dirNow);
        if (hasBodyModel)
        {
            axisInfos[0].root.rotation = q * (frame.rotation * rotBodyRel);
        }
        mainAxis.model.transform.rotation = q * (frame.rotation * rotRodRel);
        mainAxis.model.transform.position = A + q * (frame.TransformPoint(rodPosL) - A) + dirNow * stroke;

        // リンク（連結部品）：連結点に配置（姿勢はアームと共回り。アーム先端に付いて一緒に振れる部品）
        // ※位置参照のみ（モデル未登録・回転中心指定だけ）の場合は動かさない
        if (hasLinkModel)
        {
            axisInfos[2].root.rotation = rot * (frame.rotation * rotLinkRel);
            axisInfos[2].root.position = J;
        }

        // 表示用
        nowPos = new Vector3(stroke * 1000f, 0, 0);
        nowAngle = new Vector3(0, 0, th);

    }
}
