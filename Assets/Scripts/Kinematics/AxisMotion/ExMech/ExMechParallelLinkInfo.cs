using KssColliderHullReducer;
using NUnit.Framework;
using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// レバー機構
/// </summary>
public class ExMechParallelLinkInfo : ExMechInfo
{
    /// <summary>
    /// ダブル並行リンク
    /// </summary>
    public bool isDouble;

    /// <summary>
    /// オフセット
    /// </summary>
    public List<Vector3> offsets = new();

    /// <summary>
    /// 回転方向
    /// </summary>
    public List<Vector3> dirs = new();

    /// <summary>主軸の初期姿勢（差分角の基準）</summary>
    private Quaternion initMainRot;

    /// <summary>アーム2・プレートの初期ローカル姿勢（軸回転の基準）</summary>
    private Quaternion initRotA1;
    private Quaternion initRotA4;

    /// <summary>四節リンク解析用（アーム2の回転面の法線と面内基底・半径・前回解）</summary>
    private Vector3 linkN;
    private Vector3 linkU;
    private Vector3 linkV;
    private float linkR;
    private Vector2 lastJ2;
    /// <summary>前回解いた時の主軸の姿勢（ここから今の姿勢まで StepDeg ずつ解いて進む）</summary>
    private Quaternion lastSolvedMainRot;
    private bool hasLastSolved;
    /// <summary>
    /// 1 回に解いて進む主軸の角度（度）。前回の解に近い組み方を選ぶので、処理落ちで主軸が大きく動いた時に
    /// 一度に解くともう一方の組み方へ入れ替わって戻らなかった（2026-12-09）。
    /// 初めの組み方の側に決めてしまうと、リンクが一直線になる所を動作の途中で通る機構（R8120 シート吸引L）で反対側へ飛ぶので、刻んで進む
    /// </summary>
    private const float StepDeg = 2f;

    /// <summary>
    /// 主軸の角度ごとの正しい解の表（読み込み時に作る）。初めの姿勢から ±180° を TableStep ずつ、前回の解に近い組み方を選びながら解いて覚える。
    /// 動いている時は、今の角度の表の値に近い方の解を選ぶ（前回の値を使わないので、処理落ちで飛んでも・途中でおかしくなっても次の計算で戻る。
    /// リンクが一直線になる所を通る機構も、表は連続して通った解なので正しい）
    /// </summary>
    private const float TableStep = 0.5f;
    private const int TableHalf = 360;
    /// <summary>角度ごとの連結点（アーム2の回転面内の座標）とプレートの角度。添字＝角度 / TableStep ＋ TableHalf</summary>
    private Vector2[] tableJ;
    private float[] tablePlate;
    private bool hasTable;
    /// <summary>初めの連結点（面内の座標）。書き出しの確かめ用</summary>
    private Vector2 initJ2;
    /// <summary>ロッド（アーム1の回転中心→リンク1）のアーム2の回転面内の長さ</summary>
    private float rodLenInPlane;
    private Quaternion initWorldRotA1;
    private bool linkSolverReady;

    /// <summary>アーム1の初期方向（回転中心→リンク1）と初期姿勢。向きの追従計算に使う</summary>
    private Vector3 initDir1;
    private Quaternion initRot1;

    /// <summary>アーム3の初期方向（回転中心→リンク2）と初期姿勢（ダブル構成）</summary>
    private Vector3 initDir3;
    private Quaternion initRot3;

    /// <summary>
    /// 従来（2026-08-31 より前）の動かし方にするか。
    /// リンク1がアーム1の回転中心の真上・真下（回転軸の方向のずれだけ）にある機構（例：R8120 横送りLアーム）は、
    /// 「回転中心→リンク1」の向きが回転軸と同じになり、アーム1の向きを決められない（決めようとすると水平な軸まわりに倒れてねじれる）。
    /// この形は、アーム1・アーム3を平行移動させ、アーム2・プレートを主軸と同じ角度で回す従来の動きが正しい
    /// </summary>
    private bool legacyMotion;

    /// <summary>
    /// 制御対象オブジェクト
    /// </summary>
    public GameObject pntObj0;
    public GameObject pntObj2_0;
    public GameObject pntObj2_1;
    public GameObject pntObj3;
    public GameObject pntObj4;
    public GameObject pntObj5_3;
    public GameObject pntObj5_4;

    /// <summary>必須モデル未割付の警告は一度だけ出す</summary>
    private bool _warnedMissing;

    /// <summary>軸 i に有効なモデルが割り付いているか（範囲外・null も安全に false）</summary>
    private bool HasModel(int i) => (i >= 0) && (i < axisInfos.Count) && (axisInfos[i] != null) && (axisInfos[i].model != null);

    /// <summary>
    /// この機構に必要なモデルが揃っているか。
    /// 単：アーム1(0)・アーム2/プレート(1)・リンク1(2)／ダブル：＋アーム3(3)・プレート(4)・リンク2(5)。
    /// Initialize/RenewPos はこれらの root を参照するため、欠けていると NRE になる（設定不備）。
    /// </summary>
    private bool RequiredModelsReady =>
        (mainAxis != null) && (mainAxis.model != null) &&
        HasModel(0) && HasModel(1) && HasModel(2) &&
        (!isDouble || (HasModel(3) && HasModel(4) && HasModel(5)));

    private void WarnMissingModelsOnce()
    {
        if (_warnedMissing) { return; }
        _warnedMissing = true;
        Debug.LogWarning("[ExMech] 並行リンク: 必須モデル（アーム1/アーム2/リンク1" +
            (isDouble ? "／アーム3/プレート/リンク2" : "") +
            "）が割り付けられていないため動作をスキップします。KMXTool の拡張機能（並行リンク）のモデル設定を確認してください。");
    }

    /// <summary>
    /// 初期化
    /// </summary>
    public override void Initialize()
    {
        base.Initialize();

        // 必須モデルが欠けている設定では root 参照で NRE になるため初期化を中断（RenewPos もスキップ）
        if (!RequiredModelsReady)
        {
            WarnMissingModelsOnce();
            return;
        }

        // 制御対象オブジェクトを作成
        // ※位置はroot（回転中心指定があればピボット）で取る。RenewPosがrootをこの点へ動かすため、
        //   モデル原点で取ると回転中心指定モデルが初期状態からズレる
        pntObj0 = new GameObject("Point0");
        pntObj0.transform.parent = mainAxis.model.transform;
        pntObj0.transform.position = axisInfos[0].root.position;
        pntObj2_0 = new GameObject("Point2_0");
        pntObj2_0.transform.parent = axisInfos[0].model.transform;
        pntObj2_0.transform.position = axisInfos[2].root.position;
        pntObj2_1 = new GameObject("Point2_1");
        pntObj2_1.transform.parent = axisInfos[1].model.transform;
        pntObj2_1.transform.position = axisInfos[2].root.position;
        if (isDouble)
        {
            pntObj3 = new GameObject("Point3");
            pntObj3.transform.parent = axisInfos[1].model.transform;
            pntObj3.transform.position = axisInfos[3].root.position;
            pntObj4 = new GameObject("Point4");
            pntObj4.transform.parent = axisInfos[0].model.transform;
            pntObj4.transform.position = axisInfos[4].root.position;
            pntObj5_3 = new GameObject("Point5_3");
            pntObj5_3.transform.parent = axisInfos[3].model.transform;
            pntObj5_3.transform.position = axisInfos[5].root.position;
            pntObj5_4 = new GameObject("Point5_4");
            pntObj5_4.transform.parent = axisInfos[4].model.transform;
            pntObj5_4.transform.position = axisInfos[5].root.position;
        }
        // 主軸の初期姿勢（以後は初期姿勢からの差分回転角で従動側を回す）
        initMainRot = mainAxis.model.transform.localRotation;
        lastSolvedMainRot = initMainRot;
        hasLastSolved = true;
        initRotA1 = axisInfos[1].root.localRotation;
        if (isDouble && (axisInfos[4].model != null))
        {
            initRotA4 = axisInfos[4].root.localRotation;
        }

        // アーム1の向きの基準（回転中心→リンク1の初期方向）
        if (axisInfos[2].model != null)
        {
            initDir1 = axisInfos[2].root.position - axisInfos[0].root.position;
            initRot1 = axisInfos[0].root.rotation;
        }
        if (isDouble && (axisInfos[5].model != null))
        {
            initDir3 = axisInfos[5].root.position - axisInfos[3].root.position;
            initRot3 = axisInfos[3].root.rotation;
        }

        // 回転方向取得と初期角度オフセット（回転を適用するroot基準）
        for (var i = 0; i < axisInfos.Count; i++)
        {
            offsets.Add(new());
            dirs.Add(new());
            if (axisInfos[i].model != null)
            {
                dirs[i] = GetRotationAxis(axisInfos[i].root);
                offsets[i] = axisInfos[i].root.localEulerAngles;
            }
        }

        // 四節リンク解析の準備（アーム2の回転面内で、リンク1連結点を円と円の交点で解く）
        if (axisInfos[2].model != null)
        {
            var c = axisInfos[1].root.position;
            var j0 = axisInfos[2].root.position - c;
            linkN = (axisInfos[1].root.rotation * dirs[1]).normalized;
            linkU = Vector3.ProjectOnPlane(j0, linkN).normalized;
            linkV = Vector3.Cross(linkN, linkU);
            linkR = Vector3.ProjectOnPlane(j0, linkN).magnitude;
            lastJ2 = new Vector2(Vector3.Dot(j0, linkU), Vector3.Dot(j0, linkV));
            initJ2 = lastJ2;
            // ロッドの面内の長さ（円の交点はアーム2の回転面内で解くので、面内の長さを使う）。
            // リンク1 がアーム1の回転中心から軸の方向にずれている機構（R8120 横送りLアームは 48mm）で、
            // 立体の長さを使うと主軸 0° でも連結点が 9.5mm ずれ、ダブルのプレートが大きく傾いていた（2026-11-25）。
            // 面内にある機構（軸の方向のずれ 0）は立体の長さと同じなので動きは変わらない
            rodLenInPlane = Vector3.ProjectOnPlane(initDir1, linkN).magnitude;
            initWorldRotA1 = axisInfos[1].root.rotation;
            linkSolverReady = (linkR > 1e-6f) && (initDir1.magnitude > 1e-6f);
            // リンク1がアーム1の回転中心の真上・真下（面内のずれ 0.1mm 未満）なら従来の動かし方
            var mechAxis = mainAxis.model.transform.TransformDirection(mainDir).normalized;
            legacyMotion = Vector3.ProjectOnPlane(initDir1, mechAxis).magnitude < 0.0001f;
        }
        if (!legacyMotion && linkSolverReady)
        {
            BuildTable();
        }
        Debug.Log($"[ExMech] 並行リンク{(isDouble ? "（ダブル）" : "")}: {(legacyMotion ? "リンク1がアーム1の回転中心の真上・真下にあるため、従来の動かし方（アーム1・3は平行移動、アーム2・プレートは主軸と同じ角度）" : "四節リンクの機構解")}");

        // 診断だけ（動きは変えない）：可動範囲の試しと、回る軸の候補
        try
        {
            DiagnoseRange();
            DiagnoseAxes();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"並行リンク: [{DiagUnitName}] 診断で例外（動きには関係なし）：{e.Message}");
        }
    }

    // ───────── 診断（2026-12-11。揺動と同じ作り方にするかを決めるため。動きは変えない） ─────────

    /// <summary>診断の刻み（度）</summary>
    private const float DiagStep = 1f;

    /// <summary>診断で範囲が取れない時の範囲（±度）</summary>
    private const float DiagFallbackRange = 90f;

    /// <summary>診断の跳び：1 刻みあたりの角度の変化がこれ（と刻みの 5 倍）を超えたら跳び（度）</summary>
    private const float DiagJumpAngle = 10f;

    /// <summary>
    /// 可動範囲の全体で主軸を 0 から両端へ DiagStep ずつ回し、今の RenewPos と同じ計算で各部を置いて、
    /// 連結点のずれ（リンク1：pntObj2_0⇔pntObj2_1、リンク2：pntObj5_3⇔pntObj5_4）・アーム2/プレートの跳び・解けない刻みを測る。
    /// Transform と計算の状態は、終わったら必ず初めに戻す
    /// </summary>
    private void DiagnoseRange()
    {
        if (mainDir == Vector3.zero)
        {
            return;
        }
        var (lo, hi, note) = DiagRange();

        var main = mainAxis.model.transform;
        // 揺動の解き方（今の軸 mainDir を n として面の中で解く）を、同じ刻みで並べて解き、今の RenewPos の角度と比べる
        var nowAxis = main.TransformDirection(mainDir).normalized;
        var sim = new LinkSim(this, nowAxis);
        var arm2Rot0 = axisInfos[1].root.rotation;
        var plateRot0 = isDouble ? axisInfos[4].root.rotation : Quaternion.identity;
        float maxDiffArm2 = 0f, atDiffArm2 = 0f, maxDiffPlate = 0f, atDiffPlate = 0f;
        var simFail = "";
        var saved = ExMechDiag.Save(this, main);
        float max1 = 0f, at1 = 0f, max2 = 0f, at2 = 0f;
        var jumps = new List<string>();
        var unsolved = new List<float>();
        var steps = 0;
        try
        {
            foreach (var end in new[] { hi, lo })
            {
                if (Mathf.Abs(end) < 1e-4f)
                {
                    continue;
                }
                // 0 から片側ずつ（RenewPos と同じく、前回の解に近い組み方で進む）
                lastJ2 = initJ2;
                lastPlateAngle = 0f;
                main.localRotation = initMainRot;
                PlaceForDiag();
                var prevA1 = axisInfos[1].root.rotation;
                var prevA4 = isDouble ? axisInfos[4].root.rotation : Quaternion.identity;
                var n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(end) / DiagStep));
                var jumpLimit = Mathf.Max(DiagJumpAngle, (Mathf.Abs(end) / n) * 5f);
                sim.Reset();
                for (var i = 1; i <= n; i++)
                {
                    var a = end * i / n;
                    steps++;
                    main.localRotation = initMainRot * Quaternion.AngleAxis(a, mainDir.normalized);
                    solveOk = true;
                    PlaceForDiag();
                    if (!solveOk)
                    {
                        unsolved.Add(a);
                    }
                    // 揺動の解き方との差（アーム2・プレートの、今の軸まわりの角度）
                    if (sim.Valid && sim.Step(a) && (simFail == ""))
                    {
                        var cur2 = SignedAngleAbout(axisInfos[1].root.rotation * Quaternion.Inverse(arm2Rot0), nowAxis);
                        var d2a = Mathf.Abs(Mathf.DeltaAngle(cur2, sim.th));
                        if (d2a > maxDiffArm2) { maxDiffArm2 = d2a; atDiffArm2 = a; }
                        if (isDouble)
                        {
                            var curP = SignedAngleAbout(axisInfos[4].root.rotation * Quaternion.Inverse(plateRot0), nowAxis);
                            var dP = Mathf.Abs(Mathf.DeltaAngle(curP, sim.chi));
                            if (dP > maxDiffPlate) { maxDiffPlate = dP; atDiffPlate = a; }
                        }
                    }
                    else if (simFail == "")
                    {
                        simFail = sim.Valid ? $"{a:0.#}° で解けない" : "解けない形";
                    }
                    var d1 = Vector3.Distance(pntObj2_0.transform.position, pntObj2_1.transform.position);
                    if (d1 > max1)
                    {
                        max1 = d1;
                        at1 = a;
                    }
                    if (isDouble)
                    {
                        var d2 = Vector3.Distance(pntObj5_3.transform.position, pntObj5_4.transform.position);
                        if (d2 > max2)
                        {
                            max2 = d2;
                            at2 = a;
                        }
                    }
                    var j1 = Quaternion.Angle(prevA1, axisInfos[1].root.rotation);
                    if (j1 > jumpLimit)
                    {
                        jumps.Add($"アーム2 {j1:0.#}°（{a:0.#}°）");
                    }
                    prevA1 = axisInfos[1].root.rotation;
                    if (isDouble)
                    {
                        var j4 = Quaternion.Angle(prevA4, axisInfos[4].root.rotation);
                        if (j4 > jumpLimit)
                        {
                            jumps.Add($"プレート {j4:0.#}°（{a:0.#}°）");
                        }
                        prevA4 = axisInfos[4].root.rotation;
                    }
                }
            }
            // プレートの差を詳しく見る（2026-12-12。7603 シート吸引L で主軸 31° 付近だけプレートが LinkSim と 0.5° 違う）
            if (isDouble && !legacyMotion)
            {
                DiagnosePlateDetail(main, sim, nowAxis, plateRot0, lo, hi);
            }
        }
        finally
        {
            // 初めに戻す（Transform の姿勢と、lastJ2 などの計算の値）
            saved.Restore();
            solveOk = true;
        }

        var method = legacyMotion ? "従来" : (linkSolverReady ? "四節リンク" : "主軸と同じ角度（リンク1なし）");
        var text = $"並行リンク: [{DiagUnitName}] 可動範囲 {lo:0.#}〜{hi:0.#}° の試し（{note}・刻み {DiagStep:0.#}°・{steps} 刻み）：" +
            $"リンク1 のずれ最大 {max1 * 1000f:0.00}mm（{at1:0.#}°）" +
            (isDouble ? $"、リンク2 最大 {max2 * 1000f:0.00}mm（{at2:0.#}°）" : "") +
            $"、跳び {(jumps.Count == 0 ? "なし" : string.Join("・", jumps.Take(5)) + (jumps.Count > 5 ? $" ほか {jumps.Count - 5}" : ""))}" +
            $"、解けない刻み {(unsolved.Count == 0 ? "なし" : $"{unsolved.Count}（{unsolved.Min():0.#}〜{unsolved.Max():0.#}°）")}" +
            $"、方式＝{method}";
        if ((max1 > 0.001f) || (max2 > 0.001f) || (jumps.Count > 0) || (unsolved.Count > 0))
        {
            Debug.LogWarning(text);
        }
        else
        {
            Debug.Log(text);
        }
        Debug.Log($"並行リンク: [{DiagUnitName}] 揺動の解き方との差（今の軸 {nowAxis:F2} で面の中で解いた角度 − 今の RenewPos の角度）：" +
            (simFail != "" ? $"揺動の解き方が {simFail}・" : "") +
            $"アーム2 最大 {maxDiffArm2:0.00}°（{atDiffArm2:0.#}°）" +
            (isDouble ? $"、プレート 最大 {maxDiffPlate:0.00}°（{atDiffPlate:0.#}°）" : ""));
    }

    // 診断用の値（SolveCurrent・TryTable・SolvePlate が入れる。動きには使わない）
    private bool diagUsedTable;
    private float diagTableA, diagTableB, diagTableT;
    private bool diagSolved;
    private float diagTh1, diagTh2, diagH2, diagRodIn;

    /// <summary>プレートを詳しく見る範囲（主軸の角度）と刻み</summary>
    private const float DetailFrom = 25f;
    private const float DetailTo = 37f;
    private const float DetailStep = 0.5f;

    /// <summary>
    /// プレートの差の詳しい診断（動きは変えない。呼ぶ側で Transform と値を戻す）：主軸 DetailFrom〜DetailTo を DetailStep 刻みで、
    /// 今の RenewPos と LinkSim のプレートの角度・その差、表から読んだか（前後の値・補間）、SolvePlate の 2 つの解と選んだ方・h2、
    /// ロッド3 の面の中の長さ（両方）、リンク2 の連結点のずれ（両方）を 1 行ずつ出す。
    /// 頭に、比べる側の主軸の回る中心（モデルの原点）と mainAxis.root.position の距離を出す
    /// </summary>
    private void DiagnosePlateDetail(Transform main, LinkSim sim, Vector3 nowAxis, Quaternion plateRot0, float lo, float hi)
    {
        if ((hi < DetailFrom) || (lo > DetailTo))
        {
            return;
        }
        var lines = new List<string>();
        var centerGap = Vector3.Distance(main.position, mainAxis.root.position);
        // 0 から DetailTo まで DetailStep ずつ進む（LinkSim は前回に近い方を選ぶので、0 から刻む）
        lastJ2 = initJ2;
        lastPlateAngle = 0f;
        main.localRotation = initMainRot;
        PlaceForDiag();
        sim.Reset();
        var to = Mathf.Min(DetailTo, hi);
        var nStep = Mathf.CeilToInt(to / DetailStep);
        for (var i = 1; i <= nStep; i++)
        {
            var a = i * DetailStep;
            main.localRotation = initMainRot * Quaternion.AngleAxis(a, mainDir.normalized);
            solveOk = true;
            PlaceForDiag();
            var simOk = sim.Step(a);
            if (a < DetailFrom - 1e-4f)
            {
                continue;
            }
            var cur = SignedAngleAbout(axisInfos[4].root.rotation * Quaternion.Inverse(plateRot0), nowAxis);
            var d2 = Vector3.Distance(pntObj5_3.transform.position, pntObj5_4.transform.position);
            var table = diagUsedTable
                ? $"表（前 {diagTableA:0.000}・後 {diagTableB:0.000}・補間 t={diagTableT:0.00}→ {diagTableA + Mathf.DeltaAngle(diagTableA, diagTableB) * diagTableT:0.000}・選ぶ基準 {refPlateAngle:0.000}）"
                : $"表なし（選ぶ基準＝前回 {refPlateAngle:0.000}）";
            var solve = diagSolved
                ? $"SolvePlate th1 {diagTh1:0.000}・th2 {diagTh2:0.000}・選んだ {(Mathf.Abs(Mathf.DeltaAngle(diagTh1, refPlateAngle)) <= Mathf.Abs(Mathf.DeltaAngle(diagTh2, refPlateAngle)) ? "th1" : "th2")}・h2 {diagH2 * 1e6f:0.0}mm²"
                : "SolvePlate で解けず（従来の ± から選んだ）";
            lines.Add($"{a:0.0}°：今 {cur:0.000}°・LinkSim {(simOk ? $"{sim.chi:0.000}" : "解けない")}°・差 {(simOk ? Mathf.Abs(Mathf.DeltaAngle(cur, sim.chi)) : float.NaN):0.000}°／" +
                $"{table}／{solve}／ロッド3 面の中 今 {diagRodIn * 1000f:0.00}mm・LinkSim {sim.Rod3In * 1000f:0.00}mm／" +
                $"リンク2 ずれ 今 {d2 * 1000f:0.00}mm・LinkSim {(simOk ? sim.dev2 * 1000f : float.NaN):0.00}mm");
        }
        Debug.Log($"並行リンク: [{DiagUnitName}] プレートの詳しい試し（主軸 {DetailFrom:0}〜{to:0.#}°・{DetailStep}° 刻み。" +
            $"比べる側の主軸の回る中心（モデルの原点）と root の距離 {centerGap * 1000f:0.00}mm）\n  " + string.Join("\n  ", lines));
    }

    /// <summary>診断の可動範囲（初めの姿勢からの主軸の角度）。MotionInternal は主軸に localEulerAngles＝軸×値 を書くので、初めの値はその軸まわりの角度</summary>
    private (float lo, float hi, string note) DiagRange()
    {
        var initValue = SignedAngleAbout(mainAxis.root.localRotation, mainDir);
        var lo = 0f;
        var hi = 0f;
        foreach (var v in diagRangeValues)
        {
            var a = Mathf.DeltaAngle(initValue, v);
            lo = Mathf.Min(lo, a);
            hi = Mathf.Max(hi, a);
        }
        if (hi - lo > 1e-3f)
        {
            return (lo, hi, $"{diagRangeSource}・初めの主軸 {initValue:0.#}°");
        }
        return (-DiagFallbackRange, DiagFallbackRange,
            $"動作表・可動範囲から取れないので ±{DiagFallbackRange:0}°" + (string.IsNullOrEmpty(diagRangeSource) ? "" : $"［{diagRangeSource}］"));
    }

    /// <summary>
    /// 揺動の形の解き方（診断用。Transform は使わず、初めの点だけで計算する）：
    /// 全部の部品が軸 n のまわりに回るとして、n に直交する面に写して解く。点は root（回転中心の指定があればピボット）の位置。
    /// 主軸（中心 M）が φ 回ると、アーム1の回転中心 P0 は M のまわりに回る。アーム2（中心 C2）の角度 θ は、
    /// リンク1 の点 J1(θ) と P0(φ) の面の中の距離が、初めの面の中の長さ（ロッド長）になる角度（円と円の交点で、前回に近い方）。
    /// アーム1は P0 のまわりに、面の中で P0→J1 の向きに合わせて回る（ψ1）。
    /// ダブルの時、プレートの中心 Pp はアーム1に付いて動き、アーム3の回転中心 A3 はアーム2に付いて動く。
    /// プレートの角度 χ は、リンク2 の点 J2(χ) と A3(θ) の面の中の距離が、初めの面の中の長さになる角度。
    /// 連結点のずれ：アーム1（アーム3）に付いたリンクの点と、アーム2（プレート）に付いたリンクの点の差（立体。軸の向きの変化も入る）
    /// </summary>
    private sealed class LinkSim
    {
        private readonly Vector3 n, M, P0, C2, J1, Pp, A3, J2;
        private readonly bool dbl;
        private readonly float rodIn, rod3In;
        public float Rod3In => rod3In;
        public float th, chi, dev1, dev2;
        private float lastTh, lastChi;
        public bool Valid;

        private Vector3 P(Vector3 v) => Vector3.ProjectOnPlane(v, n);
        private Vector3 R(float deg, Vector3 v) => Quaternion.AngleAxis(deg, n) * v;

        public LinkSim(ExMechParallelLinkInfo m, Vector3 axis)
        {
            n = axis.normalized;
            M = m.mainAxis.root.position;
            P0 = m.axisInfos[0].root.position;
            C2 = m.axisInfos[1].root.position;
            J1 = m.axisInfos[2].root.position;
            rodIn = P(J1 - P0).magnitude;
            dbl = m.isDouble;
            Valid = (n != Vector3.zero) && (rodIn > 1e-6f) && (P(J1 - C2).sqrMagnitude > 1e-10f);
            if (dbl)
            {
                Pp = m.axisInfos[4].root.position;
                A3 = m.axisInfos[3].root.position;
                J2 = m.axisInfos[5].root.position;
                rod3In = P(J2 - A3).magnitude;
                Valid &= (rod3In > 1e-6f) && (P(J2 - Pp).sqrMagnitude > 1e-10f);
            }
        }

        public void Reset()
        {
            lastTh = 0f;
            lastChi = 0f;
        }

        /// <summary>点 center＋R(θ)v と fixedPnt の面の中の距離が L になる θ（前回に近い方）。届かない時 false</summary>
        private bool SolveRot(Vector3 center, Vector3 v, Vector3 fixedPnt, float L, ref float last, out float result)
        {
            var w = P(center - fixedPnt);
            var vp = P(v);
            var alpha = Vector3.Dot(w, vp);
            var beta = Vector3.Dot(w, Vector3.Cross(n, vp));
            var k = (L * L - w.sqrMagnitude - vp.sqrMagnitude) / 2f;
            var mag = Mathf.Sqrt(alpha * alpha + beta * beta);
            result = last;
            if ((mag < 1e-9f) || (Mathf.Abs(k / mag) > 1f + 1e-5f))
            {
                return false;
            }
            var phi = Mathf.Atan2(beta, alpha) * Mathf.Rad2Deg;
            var delta = Mathf.Acos(Mathf.Clamp(k / mag, -1f, 1f)) * Mathf.Rad2Deg;
            var t1 = phi + delta;
            var t2 = phi - delta;
            var t = Mathf.Abs(Mathf.DeltaAngle(last, t1)) <= Mathf.Abs(Mathf.DeltaAngle(last, t2)) ? t1 : t2;
            result = last + Mathf.DeltaAngle(last, t);
            last = result;
            return true;
        }

        /// <summary>主軸の角度 φ（度）で解く。届かない時 false</summary>
        public bool Step(float phiDeg)
        {
            var p0 = M + R(phiDeg, P0 - M);
            if (!SolveRot(C2, J1 - C2, p0, rodIn, ref lastTh, out th))
            {
                return false;
            }
            var j1 = C2 + R(th, J1 - C2);
            var psi1 = Vector3.SignedAngle(P(J1 - P0), P(j1 - p0), n);
            dev1 = ((j1 - p0) - R(psi1, J1 - P0)).magnitude;
            if (!dbl)
            {
                return true;
            }
            var pp = p0 + R(psi1, Pp - P0);
            var a3 = C2 + R(th, A3 - C2);
            if (!SolveRot(pp, J2 - Pp, a3, rod3In, ref lastChi, out chi))
            {
                return false;
            }
            var j2 = pp + R(chi, J2 - Pp);
            var psi3 = Vector3.SignedAngle(P(J2 - A3), P(j2 - a3), n);
            dev2 = ((j2 - a3) - R(psi3, J2 - A3)).magnitude;
            return true;
        }
    }

    /// <summary>
    /// 軸の候補ごとの試し（揺動の形にした時に、どの軸が選ばれるか）：候補を回る軸 n として、可動範囲を DiagStep ずつ LinkSim で解く。
    /// 合格は揺動と同じ（全部の刻みで解ける・跳ばない・連結点のずれ 1mm 以内）。
    /// 選ぶ順は揺動から直交を除いた物：部位の数 → 主軸の回転中心の軸 → 主軸の軸 → 3 点（P0・C2・J1）の面の向き
    /// </summary>
    private void DiagnoseAxisTrial(List<(string part, Quaternion rot, bool pivot)> frames)
    {
        var (lo, hi, _) = DiagRange();
        var total = frames.Select(f => f.part).Distinct().Count();
        var cosSame = Mathf.Cos(ExMechDiag.SameAngle * Mathf.Deg2Rad);
        var cands = ExMechDiag.Candidates(frames);
        bool IsPure(Transform t, Vector3 d) => (t != null) && new[] { t.right, t.up, t.forward }.Any(e => Mathf.Abs(Vector3.Dot(e, d)) >= cosSame);
        var pivotT = mainAxis.pivotSource != null ? mainAxis.pivotSource.transform : null;
        var modelT = mainAxis.model.transform;
        var nPlane = Vector3.Cross(axisInfos[1].root.position - axisInfos[0].root.position, axisInfos[2].root.position - axisInfos[0].root.position);
        nPlane = nPlane.sqrMagnitude > 1e-18f ? nPlane.normalized : Vector3.zero;

        var results = new List<(Vector3 dir, string label, int count, bool pass, string text)>();
        foreach (var c in cands)
        {
            var label = ExMechDiag.Label(frames, c, out var count);
            var sim = new LinkSim(this, c);
            var pass = sim.Valid;
            var reason = sim.Valid ? "" : "解けない形（連結点が軸の上）";
            var maxDev = 0f;
            if (sim.Valid)
            {
                foreach (var end in new[] { hi, lo })
                {
                    if ((Mathf.Abs(end) < 1e-4f) || !pass)
                    {
                        continue;
                    }
                    sim.Reset();
                    float prevTh = 0f, prevChi = 0f;
                    var nStep = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(end) / DiagStep));
                    var jumpLimit = Mathf.Max(DiagJumpAngle, (Mathf.Abs(end) / nStep) * 5f);
                    for (var i = 1; i <= nStep; i++)
                    {
                        var a = end * i / nStep;
                        if (!sim.Step(a))
                        {
                            pass = false;
                            reason = $"{a:0.#}° で届かない";
                            break;
                        }
                        if ((Mathf.Abs(sim.th - prevTh) > jumpLimit) || (isDouble && (Mathf.Abs(sim.chi - prevChi) > jumpLimit)))
                        {
                            pass = false;
                            reason = $"{a:0.#}° で跳ぶ";
                            break;
                        }
                        prevTh = sim.th;
                        prevChi = sim.chi;
                        maxDev = Mathf.Max(maxDev, Mathf.Max(sim.dev1, isDouble ? sim.dev2 : 0f));
                    }
                }
                if (pass && (maxDev > 0.001f))
                {
                    pass = false;
                    reason = $"連結点が {maxDev * 1000f:0.0}mm 外れる";
                }
            }
            var text = $"{label}（{count}/{total}・ワールド {c:F2}）：{(pass ? $"合格（ずれ最大 {maxDev * 1000f:0.00}mm）" : $"不合格（{reason}）")}";
            results.Add((c, label, count, pass, text));
        }
        var ordered = results
            .OrderByDescending(r => r.count)
            .ThenByDescending(r => IsPure(pivotT, r.dir))
            .ThenByDescending(r => IsPure(modelT, r.dir))
            .ThenByDescending(r => nPlane != Vector3.zero ? Mathf.Abs(Vector3.Dot(r.dir, nPlane)) : 0f)
            .ToList();
        var pick = ordered.FirstOrDefault(r => r.pass);
        var nowAxis = modelT.TransformDirection(mainDir).normalized;
        Debug.Log($"並行リンク: [{DiagUnitName}] 軸の試し（可動範囲 {lo:0.#}〜{hi:0.#}°・刻み {DiagStep:0.#}°・揺動の解き方）：" + string.Join("／", ordered.Select(r => r.text)));
        Debug.Log($"並行リンク: [{DiagUnitName}] 揺動の並べ方（部位の数 → 主軸の回転中心の軸 → 主軸の軸 → 3 点の面の向き）で選ばれる軸＝" +
            (pick.label != null
                ? $"{pick.label}（ワールド {pick.dir:F2}）・今の軸 {nowAxis:F2} と{(Mathf.Abs(Vector3.Dot(pick.dir, nowAxis)) >= cosSame ? "同じ" : "違う")}"
                : "合格なし"));
    }

    /// <summary>診断で、今の主軸の姿勢に各部を置く（RenewPos と同じ計算。刻みは呼ぶ側で進める）</summary>
    private void PlaceForDiag()
    {
        if (legacyMotion)
        {
            // 従来の動かし方は主軸の root の localEulerAngles を読むので、root も同じだけ回す
            mainAxis.root.localRotation = mainAxis.model.transform.localRotation;
            RenewPosLegacy();
            return;
        }
        SolveCurrent();
    }

    /// <summary>
    /// 回る軸の候補の診断（揺動と同じ考え方。使う軸は変えない）：
    /// 主軸・アーム1〜3・プレート・リンクのモデルと回転中心の部品のローカルの X/Y/Z を集め（2° 以内は 1 つ）、
    /// 各候補がローカルの純軸（2° 以内）になっている部位を数える。今使っている軸（mainDir をワールドに直した物）が何部位の純軸かも出す
    /// </summary>
    private void DiagnoseAxes()
    {
        var partNames = new[] { "アーム1", "アーム2", "リンク1", "アーム3", "プレート", "リンク2" };
        var frames = new List<(string part, Quaternion rot, bool pivot)>();
        ExMechDiag.AddFrames(frames, "主軸", mainAxis);
        for (var i = 0; (i < axisInfos.Count) && (i < (isDouble ? 6 : 3)); i++)
        {
            ExMechDiag.AddFrames(frames, partNames[i], axisInfos[i]);
        }
        var total = frames.Select(f => f.part).Distinct().Count();
        var nowAxis = mainAxis.model.transform.TransformDirection(mainDir).normalized;
        var nowLabel = ExMechDiag.Label(frames, nowAxis, out var nowCount);
        var lines = ExMechDiag.CandidateLines(frames, nowAxis, 4);
        Debug.Log($"並行リンク: [{DiagUnitName}] 回る軸＝{nowLabel}（{nowCount}/{total} 部位・ワールド {nowAxis:F2}・今使っている軸＝主軸の mainDir）／候補：" +
            string.Join("、", lines));
        DiagnoseAxisTrial(frames);
    }

    /// <summary>
    /// 従来（2026-08-31 より前）の動かし方。8/31 より前のコードとまったく同じ計算にする。
    /// アーム1・アーム3は位置だけ追従（平行移動）、アーム2・プレートは主軸のオイラー角の成分だけ
    /// localEulerAngles の該当軸を回す（連結点が合わなければ逆向き）。回転軸の符号は見ない（従来どおり）。
    /// ※クォータニオンの「回転軸×角度」に置き換えると、回転軸が部品の座標で下向き(0,-1,0)の時に回る向きが逆になり、
    ///   動かすとリンクが外れた（値0では一致するので気づきにくい）
    /// </summary>
    private void RenewPosLegacy()
    {
        // 主軸に回転中心を指定した時は、回すのはピボット（root）なので、そちらの角度を読む（指定が無ければ root=モデル）
        var ang = GetMaskAngle(mainAxis.root.localEulerAngles, mainDir);

        // 姿勢保持のため位置だけ
        axisInfos[0].root.position = pntObj0.transform.position;
        axisInfos[1].root.localEulerAngles = GetNextAngle(offsets[1], ang, dirs[1]);
        if (Vector3.Distance(pntObj2_0.transform.position, pntObj2_1.transform.position) > 0.001f)
        {
            // 1mm以上誤差があれば角度反転
            axisInfos[1].root.localEulerAngles = GetNextAngle(offsets[1], -ang, dirs[1]);
        }
        if (isDouble)
        {
            axisInfos[3].root.position = pntObj3.transform.position;
            axisInfos[4].root.localEulerAngles = GetNextAngle(offsets[4], ang, dirs[4]);
            axisInfos[4].root.position = pntObj4.transform.position;
            if (Vector3.Distance(pntObj5_3.transform.position, pntObj5_4.transform.position) > 0.001f)
            {
                // 1mm以上誤差があれば角度反転
                axisInfos[4].root.localEulerAngles = GetNextAngle(offsets[4], -ang, dirs[4]);
            }
        }
    }

    /// <summary>
    /// 動作軸取得
    /// </summary>
    /// <param name="obj"></param>
    /// <returns></returns>
    public Vector3 GetRotationAxis(Transform obj)
    {
        var pnt0 = obj.InverseTransformPoint(mainAxis.model.transform.TransformPoint(Vector3.zero));
        var pnt1 = obj.InverseTransformPoint(mainAxis.model.transform.TransformPoint(mainDir));
        // 正規化する（スケールの掛かったモデルでは長さが1にならず、軸判定が全て不成立になる）
        var ret = (pnt1 - pnt0).normalized;
        return ret;
    }

    /// <summary>
    /// 有効角度取得
    /// </summary>
    /// <param name="point"></param>
    /// <param name="dir"></param>
    /// <returns></returns>
    public float GetMaskAngle(Vector3 point, Vector3 dir)
    {
        var tmp = Vector3.Scale(point, dir);
        return tmp.x + tmp.y + tmp.z;
    }

    /// <summary>
    /// 位置更新
    /// </summary>
    public override void RenewPos()
    {
        solveOk = true;
        // 必須モデルが欠けている設定では axisInfos[i].root 参照で NRE になるためスキップ（設定不備）
        if (!RequiredModelsReady)
        {
            WarnMissingModelsOnce();
            return;
        }
        base.RenewPos();
        if (legacyMotion)
        {
            RenewPosLegacy();
            return;
        }
        // 前回解いた主軸の姿勢から今の姿勢まで、StepDeg ずつ解いて進む（前回の解に近い組み方を選ぶので、刻めば一直線になる所も連続して通れる）。
        // 角度ごとの表がある時は、表の値に近い方を選ぶので刻まない
        var main = mainAxis.model.transform;
        var now = main.localRotation;
        if (hasLastSolved && !hasTable)
        {
            var span = Quaternion.Angle(lastSolvedMainRot, now);
            if (span > StepDeg)
            {
                var steps = Mathf.Min(Mathf.CeilToInt(span / StepDeg), 720);
                for (var k = 1; k < steps; k++)
                {
                    main.localRotation = Quaternion.Slerp(lastSolvedMainRot, now, (float)k / steps);
                    SolveCurrent();
                }
                main.localRotation = now;
                solveOk = true;
            }
        }
        SolveCurrent();
        lastSolvedMainRot = now;
        hasLastSolved = true;
    }

    /// <summary>
    /// 主軸の角度ごとの正しい解の表を作る（Initialize の最後。主軸は初めの姿勢）。終わったら主軸と各部品を元の姿勢に戻す
    /// </summary>
    private void BuildTable()
    {
        var main = mainAxis.model.transform;
        var axis = mainDir.normalized;
        if (axis == Vector3.zero)
        {
            return;
        }
        var saved = main.localRotation;
        var n = (TableHalf * 2) + 1;
        tableJ = new Vector2[n];
        tablePlate = new float[n];
        hasTable = false;
        foreach (var dir in new[] { 1, -1 })
        {
            // 初めの姿勢から片側ずつ、前回の解に近い組み方で進む
            lastJ2 = initJ2;
            lastPlateAngle = 0f;
            main.localRotation = initMainRot;
            SolveCurrent();
            tableJ[TableHalf] = lastJ2;
            tablePlate[TableHalf] = lastPlateAngle;
            for (var i = 1; i <= TableHalf; i++)
            {
                main.localRotation = initMainRot * Quaternion.AngleAxis(dir * i * TableStep, axis);
                SolveCurrent();
                tableJ[TableHalf + (dir * i)] = lastJ2;
                tablePlate[TableHalf + (dir * i)] = lastPlateAngle;
            }
        }
        // 元の姿勢に戻す
        lastJ2 = initJ2;
        lastPlateAngle = 0f;
        hasTable = true;
        main.localRotation = saved;
        SolveCurrent();
        solveOk = true;
        lastSolvedMainRot = saved;
    }

    /// <summary>表の今の角度の連結点とプレートの角度（前後の点の間は補間）。表が無い・範囲の外は false</summary>
    private bool TryTable(float ang, out Vector2 j, out float plate)
    {
        j = Vector2.zero;
        plate = 0f;
        if (!hasTable)
        {
            return false;
        }
        var f = (ang / TableStep) + TableHalf;
        if ((f < 0f) || (f > TableHalf * 2))
        {
            return false;
        }
        var i0 = Mathf.Min(Mathf.FloorToInt(f), TableHalf * 2);
        var i1 = Mathf.Min(i0 + 1, TableHalf * 2);
        var t = f - i0;
        j = Vector2.Lerp(tableJ[i0], tableJ[i1], t);
        plate = tablePlate[i0] + (Mathf.DeltaAngle(tablePlate[i0], tablePlate[i1]) * t);
        // 診断用（動きには使わない）
        diagTableA = tablePlate[i0];
        diagTableB = tablePlate[i1];
        diagTableT = t;
        return true;
    }

    /// <summary>
    /// 今の主軸の姿勢で、アーム・リンク・プレートを解いて置く（表があれば表の値に近い組み方、無ければ前回の解に近い組み方を選ぶ）
    /// </summary>
    private void SolveCurrent()
    {
        // 主軸の初期姿勢からの実回転角（オイラー角の1成分だと回転軸が親ローカル軸とズレた機械で角度が一致しない）
        var dq = Quaternion.Inverse(initMainRot) * mainAxis.model.transform.localRotation;
        dq.ToAngleAxis(out var dAng, out var dAxis);
        if (dAng > 180f)
        {
            dAng -= 360f;
        }
        // 回転方向の符号は主軸方向との内積で決める
        var ang = dAng * Mathf.Sign(Vector3.Dot(dAxis, mainDir));
        // 選ぶ基準：表の今の角度の値（無ければ前回の解）
        var useTable = TryTable(ang, out var tableJNow, out var tablePlateNow);
        diagUsedTable = useTable;
        diagSolved = false;
        var refJ = useTable ? tableJNow : lastJ2;
        refPlateAngle = useTable ? tablePlateNow : lastPlateAngle;

        // アーム1の位置（主軸連結点に追従。回転中心=root）
        axisInfos[0].root.position = pntObj0.transform.position;
        // 面内で解くので面内の長さ（軸の方向のずれの分を除く）
        var rodLen = rodLenInPlane;
        if (linkSolverReady)
        {
            // 四節リンク解析：アーム2の回転面内で、
            // 「アーム2中心から半径linkR（アーム2長）の円」と「アーム1回転中心（クランクピン）から半径ロッド長の円」の交点＝連結点を解く
            // （主軸と同角度回転では、腕の長さが等しい平行四辺形以外でロッドが伸び縮みしてしまう）
            var c = axisInfos[1].root.position;
            var pv = axisInfos[0].root.position - c;
            var p2 = new Vector2(Vector3.Dot(pv, linkU), Vector3.Dot(pv, linkV));
            var d = p2.magnitude;
            if (d > 1e-6f)
            {
                var a = (d * d + linkR * linkR - rodLen * rodLen) / (2f * d);
                var h2 = linkR * linkR - a * a;
                var h = h2 > 0f ? Mathf.Sqrt(h2) : 0f;   // 交点なし（リンク伸び切り）は直線状とみなす
                if (h2 < -1e-7f)
                {
                    solveOk = false;
                }
                var basePnt = p2 * (a / d);
                var perp = new Vector2(-p2.y, p2.x) / d;
                var j1 = basePnt + perp * h;
                var j2 = basePnt - perp * h;
                // 表の値（無ければ前回解）に近い側を採用
                var J = (Vector2.Distance(j1, refJ) <= Vector2.Distance(j2, refJ)) ? j1 : j2;
                lastJ2 = J;
                // アーム2角度＝初期連結点（角度0）からの回転角
                var th = Mathf.Atan2(J.y, J.x) * Mathf.Rad2Deg;
                axisInfos[1].root.rotation = Quaternion.AngleAxis(th, linkN) * initWorldRotA1;
            }
        }
        else
        {
            // リンク1未登録時：主軸と同角度回転（従来の平行リンク動作）＋連結点一致チェックで反転
            axisInfos[1].root.localRotation = initRotA1 * Quaternion.AngleAxis(-ang, dirs[1]);
            if (Vector3.Distance(pntObj2_0.transform.position, pntObj2_1.transform.position) > 0.001f)
            {
                axisInfos[1].root.localRotation = initRotA1 * Quaternion.AngleAxis(ang, dirs[1]);
            }
        }
        if (axisInfos[2].model != null)
        {
            // リンク1（連結部品）はアーム2側の連結点へ追従（アーム2が動けば付いてくる）
            axisInfos[2].root.position = pntObj2_1.transform.position;
            // アーム1の向き＝「アーム1の回転中心→リンク1」の、主軸の軸に直交する面の中の向きで決める（主軸の軸まわりにだけ回す）
            var nowDir = pntObj2_1.transform.position - axisInfos[0].root.position;
            if ((initDir1 != Vector3.zero) && (nowDir != Vector3.zero))
            {
                axisInfos[0].root.rotation = TurnAboutMainAxis(initDir1, nowDir) * initRot1;
            }
        }
        if (isDouble)
        {
            axisInfos[3].root.position = pntObj3.transform.position;
            var rod3Len = initDir3.magnitude;
            axisInfos[4].root.localRotation = initRotA4 * Quaternion.AngleAxis(-ang, dirs[4]);
            axisInfos[4].root.position = pntObj4.transform.position;
            if ((axisInfos[5].model != null) && (rod3Len > 0f) && SolvePlate(rod3Len))
            {
                // プレートの向きを四節の解で決めた（ロッド3の長さが保たれ、向きが連続して変わる）
            }
            else if ((axisInfos[5].model != null) && (rod3Len > 0f))
            {
                // 解けない時（交点なし・面内の半径0）だけ、従来の「主軸と同角度の ±」から選ぶ
                // （回転方向はアーム3回転中心⇔リンク2の距離＝ロッド長が保たれる側）
                axisInfos[4].root.localRotation = initRotA4 * Quaternion.AngleAxis(-ang, dirs[4]);
                var errM = Mathf.Abs(Vector3.Distance(pntObj5_4.transform.position, axisInfos[3].root.position) - rod3Len);
                if (errM > 0.001f)
                {
                    axisInfos[4].root.localRotation = initRotA4 * Quaternion.AngleAxis(ang, dirs[4]);
                    var errP = Mathf.Abs(Vector3.Distance(pntObj5_4.transform.position, axisInfos[3].root.position) - rod3Len);
                    if (errM < errP)
                    {
                        axisInfos[4].root.localRotation = initRotA4 * Quaternion.AngleAxis(-ang, dirs[4]);
                    }
                }
            }
            else if (Vector3.Distance(pntObj5_3.transform.position, pntObj5_4.transform.position) > 0.001f)
            {
                // リンク2未登録時は従来の連結点一致チェック
                axisInfos[4].root.localRotation = initRotA4 * Quaternion.AngleAxis(ang, dirs[4]);
            }
            if (axisInfos[5].model != null)
            {
                // リンク2（連結部品）はプレート側の連結点へ追従
                axisInfos[5].root.position = pntObj5_4.transform.position;
                // アーム3の向き＝「アーム3の回転中心→リンク2」の、主軸の軸に直交する面の中の向きで決める（主軸の軸まわりにだけ回す）
                var nowDir = pntObj5_4.transform.position - axisInfos[3].root.position;
                if ((initDir3 != Vector3.zero) && (nowDir != Vector3.zero))
                {
                    axisInfos[3].root.rotation = TurnAboutMainAxis(initDir3, nowDir) * initRot3;
                }
            }
        }
    }

    /// <summary>
    /// アーム1・アーム3 の向き：主軸の軸 n（mainDir をワールドに直した物）のまわりに、
    /// 初めの向き from から今の向き to へ、n に直交する面に写した角度だけ回す回転（2026-12-12）。
    /// 以前は FromToRotation(from, to) で、リンクが回転中心から軸の向きにずれている機構（R8120 横送りLアームは 48mm）では
    /// 最小回転の軸が n から傾き、アームが斜めに回って、アームに付いたプレートの回転中心がずれていた（7603 でプレート 0.5°）
    /// </summary>
    private Quaternion TurnAboutMainAxis(Vector3 from, Vector3 to)
    {
        var n = mainAxis.model.transform.TransformDirection(mainDir).normalized;
        var p0 = Vector3.ProjectOnPlane(from, n);
        var p1 = Vector3.ProjectOnPlane(to, n);
        if ((n == Vector3.zero) || (p0.sqrMagnitude < 1e-12f) || (p1.sqrMagnitude < 1e-12f))
        {
            return Quaternion.identity;
        }
        return Quaternion.AngleAxis(Vector3.SignedAngle(p0, p1, n), n);
    }

    /// <summary>
    /// ダブル構成の 2 段目（プレート）の向きを四節リンクの解で決める（2026-11-25）。
    /// プレートは自分の回転中心（アーム1 上の点）まわりに回り、その上のリンク2の点と
    /// アーム3の回転中心（アーム2 上の点）の距離がロッド3の長さになる角度を求める。
    /// プレートの回転面内で「プレート中心・半径＝リンク2までの面内距離」の円と
    /// 「アーム3回転中心・半径＝ロッド3の面内の長さ」の円の交点を取り、前回の角度に近い方を採る。
    /// ロッド3の面内の長さは、軸の方向のずれ（その時の値）を引いて求める（立体の長さが保たれる）。
    /// 以前は「主軸と同角度の ±」の近い方を選んでいたため、R8120 横送りLアームで 23°→24° の間に向きが 47° 跳んでいた。
    /// 解けた時 true（プレートの localRotation を設定済み）
    /// </summary>
    private bool SolvePlate(float rod3Len)
    {
        var plate = axisInfos[4].root;
        // 角度 0（初めの向き）でのリンク2の点
        plate.localRotation = initRotA4;
        var p = plate.position;
        var n = (plate.rotation * dirs[4]).normalized;
        if (n == Vector3.zero)
        {
            return false;
        }
        var r0 = pntObj5_4.transform.position - p;
        var a = axisInfos[3].root.position - p;
        var r0In = Vector3.ProjectOnPlane(r0, n);
        var radius = r0In.magnitude;
        if (radius < 1e-6f)
        {
            return false;
        }
        // ロッド3の面内の長さ（軸の方向のずれの分を引く）
        var axial = Vector3.Dot(r0, n) - Vector3.Dot(a, n);
        var rodIn2 = rod3Len * rod3Len - axial * axial;
        var rodIn = rodIn2 > 0f ? Mathf.Sqrt(rodIn2) : 0f;
        // 面内の座標（u＝初めのリンク2の向き）
        var u = r0In / radius;
        var v = Vector3.Cross(n, u);
        var a2 = new Vector2(Vector3.Dot(a, u), Vector3.Dot(a, v));
        var d = a2.magnitude;
        if (d < 1e-6f)
        {
            return false;
        }
        // 円（中心 0・半径 radius）と円（中心 a2・半径 rodIn）の交点
        var k = (d * d + radius * radius - rodIn * rodIn) / (2f * d);
        var h2 = radius * radius - k * k;
        var h = h2 > 0f ? Mathf.Sqrt(h2) : 0f;   // 交点なし（伸び切り）は直線状とみなす
        if (h2 < -1e-7f)
        {
            solveOk = false;
        }
        var basePnt = a2 * (k / d);
        var perp = new Vector2(-a2.y, a2.x) / d;
        var j1 = basePnt + perp * h;
        var j2 = basePnt - perp * h;
        var th1 = Mathf.Atan2(j1.y, j1.x) * Mathf.Rad2Deg;
        var th2 = Mathf.Atan2(j2.y, j2.x) * Mathf.Rad2Deg;
        // 表の値（無ければ前回の角度）に近い方
        var th = Mathf.Abs(Mathf.DeltaAngle(th1, refPlateAngle)) <= Mathf.Abs(Mathf.DeltaAngle(th2, refPlateAngle)) ? th1 : th2;
        // 診断用（動きには使わない）
        diagTh1 = th1;
        diagTh2 = th2;
        diagH2 = h2;
        diagRodIn = rodIn;
        diagSolved = true;
        lastPlateAngle = th;
        // 面内の回転（n まわり）を local の回転軸に直して掛ける（n＝プレートの初めの向きで dirs[4] を回したもの）
        plate.localRotation = initRotA4 * Quaternion.AngleAxis(th, dirs[4]);
        return true;
    }

    /// <summary>プレートの前回の角度（初めの向きから。度）。SolvePlate の枝の連続性に使う</summary>
    private float lastPlateAngle;
    /// <summary>SolvePlate が選ぶ基準の角度（表の今の角度の値、無ければ前回の角度）。SolveCurrent が入れる</summary>
    private float refPlateAngle;

    /// <summary>
    /// 書き出しの確かめ用：並行リンクの計算が使っている値
    /// </summary>
    public override void AddCheckValues(Dictionary<string, object> d, Func<Vector3, Vector3> toMm, Func<Vector3, Vector3> toDir)
    {
        base.AddCheckValues(d, toMm, toDir);
        if (!RequiredModelsReady)
        {
            d["solver"] = "必須モデルなし（動かない）";
            return;
        }
        d["solver"] = legacyMotion ? "legacy" : (linkSolverReady ? "fourBar" : "sameAngle");
        d["solverNote"] = legacyMotion
            ? "従来の動かし方：アーム1・3は位置だけ、アーム2・プレートは主軸と同じ角度（連結点が合わなければ逆向き）"
            : (linkSolverReady
                ? "四節の解：アーム2の回転面内で、アーム2中心・半径 linkR の円とアーム1回転中心・半径 rodLenInPlaneMm（面内の長さ）の円の交点（前回に近い方）。" +
                  "ダブルのプレートも、プレートの回転面内でプレート中心・半径＝リンク2までの面内距離の円とアーム3回転中心・半径＝ロッド3の面内の長さの円の交点（前回の角度に近い方）"
                : "リンク1なし：アーム2は主軸と同じ角度");
        d["isDouble"] = isDouble;
        d["rodLenMm"] = initDir1.magnitude * 1000f;
        if (linkN != Vector3.zero)
        {
            d["rodLenInPlaneMm"] = Vector3.ProjectOnPlane(initDir1, linkN).magnitude * 1000f;
        }
        d["linkRMm"] = linkR * 1000f;
        d["linkN"] = V(toDir(linkN));
        d["linkU"] = V(toDir(linkU));
        d["linkV"] = V(toDir(linkV));
        d["initJointInPlaneMm"] = new List<float> { initJ2.x * 1000f, initJ2.y * 1000f };
        if (isDouble)
        {
            d["rod3LenMm"] = initDir3.magnitude * 1000f;
        }
        // 各スロットの回転軸（root の local）と初めの localEulerAngles
        d["rotationAxesLocal"] = dirs.Select(v => V(v)).ToList();
        d["initLocalEulerAngles"] = offsets.Select(v => V(v)).ToList();
    }

    private static List<float> V(Vector3 v) => new List<float> { v.x, v.y, v.z };

    /// <summary>
    /// 次の角度を取得
    /// </summary>
    /// <param name="offset"></param>
    /// <param name="ang"></param>
    /// <param name="dir"></param>
    /// <returns></returns>
    private Vector3 GetNextAngle(Vector3 offset, float ang, Vector3 dir)
    {
        // 成分が最大の軸を回転軸とする（完全一致の比較だと軸が僅かに傾いたモデルで判定できない）
        var ax = Mathf.Abs(dir.x);
        var ay = Mathf.Abs(dir.y);
        var az = Mathf.Abs(dir.z);
        if ((ax >= ay) && (ax >= az))
        {
            offset.x -= ang;
        }
        else if (ay >= az)
        {
            offset.y -= ang;
        }
        else
        {
            offset.z -= ang;
        }
        return offset;
    }
}
