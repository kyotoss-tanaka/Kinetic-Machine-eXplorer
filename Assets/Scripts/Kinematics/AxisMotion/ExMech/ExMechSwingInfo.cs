using System.Collections.Generic;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// 揺動機構：直動軸（シリンダ/直動モータ）の伸縮で揺動アームを振る機構。
/// 解き方・回る軸の決め方は Core の SwingSolver（エンジンに依らない）。ここは Transform を読み、SwingSolver に渡し、答えで Transform を動かす。
/// スロット: axisInfos[0]=直動軸本体, [1]=揺動アーム, [2]=リンク（連結部品）。主軸(mainAxis)=直動軸の可動側（ロッド）。
/// 駆動: 指令はダミー（commandModel）の localPosition（直動の mm）。
/// 回る軸は手で決めない（2026-12-12）。古いデータの swingAxis は読まない（1〜3 ならログに出すだけ）。
/// </summary>
public class ExMechSwingInfo : ExMechInfo
{
    /// <summary>1 回に解いて進むストローク（m）。SwingSolver と同じ</summary>
    public const float StepStroke = SwingSolver.StepStroke;

    /// <summary>試しの合格：ロッドの先と連結点のずれ（m）</summary>
    public const float TipTolerance = SwingSolver.TipTolerance;

    /// <summary>試しの合格：1 刻みあたりの角度の変化の上限（度）</summary>
    public const float MaxStepAngle = SwingSolver.MaxStepAngle;

    /// <summary>可動範囲が取れない時に試す範囲（初期軸長に対する割合。±）</summary>
    public const float FallbackRangeRatio = SwingSolver.FallbackRangeRatio;

    /// <summary>同じ向き・直交・純軸とみなす角度（度）</summary>
    public const float SameAngle = SwingSolver.SameAngle;

    /// <summary>古いデータの回る軸の設定（ExMechSetting.swingAxis）。使わない（1〜3 が入っていたらログに出すだけ）</summary>
    public int swingAxis;

    /// <summary>可動範囲を決める指令の位置（commandModel の localPosition。動作表の目標・開始、可動範囲の上下限）。ExMechScript が入れる</summary>
    public List<Vector3> rangeLocal = new();

    /// <summary>指令のダミーの動作の軸（ダミーの親のローカル。MotionInternal の moveDir＝X/Y/Z の単位ベクトル）。ExMechScript が入れる。ロッドの動く向きになる</summary>
    public Vector3 driveAxisLocal = Vector3.right;

    /// <summary>rangeLocal をどこから取ったか（ログ用）</summary>
    public string rangeSource = "";

    /// <summary>試験の数字の入力（書き出す所を選んだ時だけ。ExMechTestRecord.Capture）</summary>
    private string recInput;

    private bool solverReady;

    // 親ユニットの動きに追従するため、幾何はユニット追従フレーム（workSpace）ローカルで保持し、毎フレームワールドへ変換する
    private Transform frame;         // 基準フレーム（workSpace。ユニットと一緒に動く）
    private Vector3 aL;              // 本体回転中心（フレームローカル）
    private Vector3 cL;              // アーム回転中心（フレームローカル）
    private Vector3 j0L;             // 初期連結点（フレームローカル）
    private Vector3 nL;              // 回転軸（フレームローカル）
    private Vector3 dL;              // ロッドの動く向き（フレームローカル）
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
    /// 可動範囲（ストローク m。0 を含む）。指令の位置（rangeLocal）を、Update と同じ見方（ダミーの動き→ワールド→直動の向きへの射影）でストロークにする。
    /// 取れなければ 初期軸長の ±FallbackRangeRatio
    /// </summary>
    private (float lo, float hi, string note) StrokeRange(Vector3 dir0w)
    {
        var lo = 0f;
        var hi = 0f;
        if ((commandModel != null) && (rangeLocal != null) && (rangeLocal.Count > 0))
        {
            var parent = commandModel.transform.parent;
            foreach (var p in rangeLocal)
            {
                var deltaLocal = p - initExPos;
                var world = parent != null ? parent.TransformVector(deltaLocal) : deltaLocal;
                var s = Vector3.Dot(world, dir0w);
                lo = Mathf.Min(lo, s);
                hi = Mathf.Max(hi, s);
            }
            if (hi - lo > 1e-5f)
            {
                return (lo, hi, $"{rangeSource}（ストローク {lo * 1000f:0.#}〜{hi * 1000f:0.#}mm）");
            }
        }
        var r = len0 * FallbackRangeRatio;
        return (-r, r, $"動作表・可動範囲から取れないので、軸長の ±{FallbackRangeRatio * 100f:0}%（±{r * 1000f:0.#}mm）" +
            (string.IsNullOrEmpty(rangeSource) ? "" : $"［{rangeSource}］"));
    }

    private float len0;

    /// <summary>
    /// 初期化処理
    /// </summary>
    public override void Initialize()
    {
        // 試験の数字の入力（書き出す所を選んだ時だけ。何も動かす前に取る）
        recInput = ExMechTestRecord.Capture(this);
        if (axisInfos.Count < 3)
        {
            report.Fail($"揺動機構: [{DiagUnitName}] 直動軸本体/揺動アーム/リンクの3スロットが必要です");
            return;
        }
        if (commandModel == null)
        {
            report.Fail($"揺動機構: [{DiagUnitName}] 指令モデル（ダミー）が未設定です（直動指令が機構に届きません）");
            return;
        }
        // 駆動値（ローカル位置）の基準。
        // 指令はダミー（commandModel）に載る。主軸モデルは下の RenewPos で機構が姿勢を
        // 書き換えるため、指令の入力には使えない（自分の出力を読み返してしまう）
        initExPos = commandModel.transform.localPosition;

        // 各スロットの基準点（モデル本体のroot、またはモデル未登録なら回転中心指定部品の中心＝位置参照のみ）。
        // 位置参照のみのスロットは、他ユニット・他機構が管理しているモデルの回転中心だけを借り、モデルは一切動かさない
        if (!TryGetSlotPoint(axisInfos[0], out var pntA, out hasBodyModel))
        {
            report.Fail($"揺動機構: [{DiagUnitName}] 直動軸本体のモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[1], out var pntC, out hasArmModel))
        {
            report.Fail($"揺動機構: [{DiagUnitName}] 揺動アームのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!TryGetSlotPoint(axisInfos[2], out var j0, out hasLinkModel))
        {
            report.Fail($"揺動機構: [{DiagUnitName}] リンクのモデル、または子グリッドの回転中心指定が必要です");
            return;
        }
        if (!hasBodyModel || !hasArmModel || !hasLinkModel)
        {
            report.Detail($"位置参照のみのスロット → 本体={!hasBodyModel} アーム={!hasArmModel} リンク={!hasLinkModel}（該当スロットのモデルは動かさない）");
        }
        var unitName = workSpace.transform.parent != null ? workSpace.transform.parent.name : workSpace.name;
        len0 = (j0 - pntA).magnitude;
        if (len0 < 1e-6f)
        {
            report.Fail($"揺動機構: [{unitName}] 直動軸本体の回転中心と連結点が同じ所にあり、解けません");
            return;
        }
        // 直動の向き d＝ロッドが本当に動く向き：指令のダミーの動作の軸を、ダミーの親でワールドに直した物。
        // A→J は使わない（本体の回転中心の部品の原点は、ロッドの中心線の上に無いことがある。7603 では 4.3° ずれていた）
        var cmdParent = commandModel.transform.parent;
        var dWorld = cmdParent != null ? cmdParent.TransformDirection(driveAxisLocal) : driveAxisLocal;
        if (dWorld.sqrMagnitude < 1e-12f)
        {
            report.Fail($"揺動機構: [{unitName}] 指令のダミーの動作の軸が取れません");
            return;
        }
        var dir0 = dWorld.normalized;
        var (lo, hi, rangeNote) = StrokeRange(dir0);

        // 回る 3 部位の、モデルと回転中心の部品の座標
        var partFrames = new List<PartFrame>();
        for (var p = 0; p < 3; p++)
        {
            var ax = axisInfos[p];
            if (ax.model != null)
            {
                partFrames.Add(new PartFrame(p, ax.model.transform.rotation.ToCore(), false));
            }
            if (ax.pivotSource != null)
            {
                partFrames.Add(new PartFrame(p, ax.pivotSource.transform.rotation.ToCore(), true));
            }
        }

        // 回る軸は手で決めない（2026-12-12 田中さん）。古いデータの swingAxis は読まない
        if ((swingAxis >= 1) && (swingAxis <= 3))
        {
            report.Note($"回る軸の設定（{"XYZ"[swingAxis - 1]}）は使わず、自動で決めます", false);
        }

        // 回る軸を決める（Core。計算だけで Transform は動かさない）
        var choice = SwingSolver.ChooseAxis(pntA.ToCore(), pntC.ToCore(), j0.ToCore(), dir0.ToCore(), lo, hi, partFrames);
        SwingTestRecord.Write(unitName, pntA, pntC, j0, dir0, lo, hi, partFrames, choice);
        if (choice.fail != null)
        {
            report.Fail($"揺動機構: [{unitName}] {choice.fail}");
            return;
        }
        report.Detail($"回る軸の試し（ロッドの向き {dir0:F2}・A→J と {choice.ajAngle:0.0}°／可動範囲：{rangeNote}・刻み {StepStroke * 1000f:0.#}mm・合格はずれ {TipTolerance * 1000f:0.#}mm 以内）\n  " + string.Join("\n  ", choice.lines));
        foreach (var note in choice.notes)
        {
            report.Note(note);
        }
        foreach (var w in choice.warns)
        {
            report.Warn(w);
        }

        var geom = new SwingSolver.Geom(pntA.ToCore(), pntC.ToCore(), j0.ToCore(), choice.axis, dir0.ToCore());
        if (!geom.Valid)
        {
            report.Fail($"揺動機構: [{unitName}] 連結点がアーム回転軸上にあり解けません（リンク/アーム回転中心の指定を確認してください）");
            return;
        }

        // 幾何・初期姿勢をユニット追従フレーム（workSpace）ローカルで保持する
        // （親ユニットに載っている場合、ワールド固定だと親の動きを打ち消してしまうため）
        frame = workSpace.transform;
        aL = frame.InverseTransformPoint(pntA);
        cL = frame.InverseTransformPoint(pntC);
        j0L = frame.InverseTransformPoint(j0);
        nL = frame.InverseTransformDirection(geom.n.ToUnity());
        dL = frame.InverseTransformDirection(geom.dir0.ToUnity());
        rodPosL = frame.InverseTransformPoint(mainAxis.model.transform.position);
        var frameRotInv = Quaternion.Inverse(frame.rotation);
        rotBodyRel = hasBodyModel ? frameRotInv * axisInfos[0].root.rotation : Quaternion.identity;
        rotArmRel = hasArmModel ? frameRotInv * axisInfos[1].root.rotation : Quaternion.identity;
        rotLinkRel = hasLinkModel ? frameRotInv * axisInfos[2].root.rotation : Quaternion.identity;
        rotRodRel = frameRotInv * mainAxis.model.transform.rotation;

        solverReady = true;
        report.Detail($"初期化 基準＝{choice.ChosenName}（ワールド {geom.n:F3}） ロッドの向き={geom.dir0:F3} 面の中の軸長={geom.u0.magnitude * 1000f:F1}mm アーム半径={geom.ArmRadius * 1000f:F1}mm 本体中心={pntA} アーム中心={pntC}");
        report.Finish($"揺動機構 {unitName}", $"回る軸 {ExMechLog.WorldAxis(geom.n.ToUnity())}（{choice.pick.Label}）、{SwingSolver.RangeText(choice.trial, lo, hi)}", choice.trial.pass);

        // 試験の数字に、置いた後の各スロットの様子を足して書き直す（ログを出した後。ストロークごとに今の RenewPos で置き、初めに戻す）
        if (recInput != null)
        {
            var pose = ExMechTestRecord.StrokePose(this, recInput, geom.dir0.ToUnity(), lo, hi);
            solveOk = true;
            SwingTestRecord.Write(unitName, pntA, pntC, j0, dir0, lo, hi, partFrames, choice, pose);
        }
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
        var g = new SwingSolver.Geom(frame.TransformPoint(aL).ToCore(), frame.TransformPoint(cL).ToCore(), frame.TransformPoint(j0L).ToCore(),
            frame.TransformDirection(nL).ToCore(), frame.TransformDirection(dL).ToCore());
        var A = g.A.ToUnity();
        var n = g.n.ToUnity();
        var dir0 = g.dir0.ToUnity();

        // ストローク（初期位置からの直動量・ワールドm。初期軸方向への射影なので符号も自動で決まる）
        // 指令は MotionInternal / MotionExternal がダミー（commandModel）の localPosition に書く。
        // ダミーは機構が一切書き換えないので、読み返しても指令値そのものが得られる
        var stroke = 0f;
        if (commandModel != null)
        {
            var parent = commandModel.transform.parent;
            var deltaLocal = commandModel.transform.localPosition - initExPos;
            var world = parent != null ? parent.TransformVector(deltaLocal) : deltaLocal;
            stroke = Vector3.Dot(world, dir0);
        }
        var th = g.SolveFromStart(stroke, out var thOk);
        if (float.IsNaN(th))
        {
            solveOk = false;
            return;
        }
        solveOk = thOk;
        var rot = Quaternion.AngleAxis(th, n);
        var J = g.Joint(th).ToUnity();

        // アーム：回転軸まわりの回転（初期姿勢=角度0）※位置参照のみのスロットは動かさない
        if (hasArmModel)
        {
            axisInfos[1].root.rotation = rot * (frame.rotation * rotArmRel);
        }

        // 本体・ロッド：アームと同じ軸 n のまわりに、ロッドの線が J を通る角度だけ回す（FromToRotation は使わない＝ほかの軸へ倒れない）。
        // ロッドはさらにロッドの線の向きへストローク分並進
        var q = Quaternion.AngleAxis(g.BodyAngle(stroke, J.ToCore()), n);
        if (hasBodyModel)
        {
            axisInfos[0].root.rotation = q * (frame.rotation * rotBodyRel);
        }
        mainAxis.model.transform.rotation = q * (frame.rotation * rotRodRel);
        mainAxis.model.transform.position = A + q * (frame.TransformPoint(rodPosL) - A) + (q * dir0) * stroke;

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
