using Kmx.Core.Mechanisms;
using KssColliderHullReducer;
using NUnit.Framework;
using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// 並行リンク機構。解き方・診断は Core の ParallelLinkSolver（エンジンに依らない。2026-12-12 動きを変えずに移した）。
/// ここは、主軸・アームのモデルに付ける点（GameObject）を作り、Transform の読み書き（Rig）を ParallelLinkSolver に渡す
/// </summary>
public class ExMechParallelLinkInfo : ExMechInfo
{
    /// <summary>
    /// ダブル並行リンク
    /// </summary>
    public bool isDouble;

    /// <summary>
    /// 制御対象オブジェクト（主軸・アームのモデルに付けた点）
    /// </summary>
    public GameObject pntObj0;
    public GameObject pntObj2_0;
    public GameObject pntObj2_1;
    public GameObject pntObj3;
    public GameObject pntObj4;
    public GameObject pntObj5_3;
    public GameObject pntObj5_4;

    /// <summary>解き方（Core）。必須モデルが揃った時だけ作る</summary>
    private ParallelLinkSolver solver;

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
        Debug.LogWarning("[ExMech] 並行リンク機構: 必須モデル（アーム1/アーム2/リンク1" +
            (isDouble ? "／アーム3/プレート/リンク2" : "") +
            "）が割り付けられていないため動作をスキップします。KMXTool の拡張機能（並行リンク機構）のモデル設定を確認してください。");
    }

    /// <summary>ParallelLinkSolver に渡す Transform の読み書き</summary>
    private sealed class Rig : IParallelLinkRig
    {
        private readonly ExMechParallelLinkInfo m;
        private readonly GameObject[] pts;
        private ExMechDiag.Saved saved;

        public Rig(ExMechParallelLinkInfo m)
        {
            this.m = m;
            pts = new[] { m.pntObj0, m.pntObj2_0, m.pntObj2_1, m.pntObj3, m.pntObj4, m.pntObj5_3, m.pntObj5_4 };
        }

        private Transform Root(int slot) => slot < 0 ? m.mainAxis.root : m.axisInfos[slot].root;
        private Transform Main => m.mainAxis.model.transform;

        public bool HasModel(int slot) => m.HasModel(slot);
        public Kmx.Core.Math3D.Vec3 Pos(int slot) => Root(slot).position.ToCore();
        public Kmx.Core.Math3D.Quat Rot(int slot) => Root(slot).rotation.ToCore();
        public Kmx.Core.Math3D.Quat LocalRot(int slot) => Root(slot).localRotation.ToCore();
        public Kmx.Core.Math3D.Vec3 LocalEuler(int slot) => Root(slot).localEulerAngles.ToCore();
        public void SetPos(int slot, Kmx.Core.Math3D.Vec3 p) => Root(slot).position = p.ToUnity();
        public void SetRot(int slot, Kmx.Core.Math3D.Quat q) => Root(slot).rotation = q.ToUnity();
        public void SetLocalRot(int slot, Kmx.Core.Math3D.Quat q) => Root(slot).localRotation = q.ToUnity();
        public void SetLocalEuler(int slot, Kmx.Core.Math3D.Vec3 e) => Root(slot).localEulerAngles = e.ToUnity();
        public Kmx.Core.Math3D.Vec3 Point(int pt) => pts[pt].transform.position.ToCore();

        public Kmx.Core.Math3D.Quat MainLocalRot
        {
            get => Main.localRotation.ToCore();
            set => Main.localRotation = value.ToUnity();
        }

        public Kmx.Core.Math3D.Quat MainRootLocalRot
        {
            get => m.mainAxis.root.localRotation.ToCore();
            set => m.mainAxis.root.localRotation = value.ToUnity();
        }

        public Kmx.Core.Math3D.Vec3 MainRootLocalEuler => m.mainAxis.root.localEulerAngles.ToCore();
        public Kmx.Core.Math3D.Vec3 MainAxisWorld => Main.TransformDirection(m.mainDir).normalized.ToCore();

        /// <summary>主軸の軸を、スロットの root のローカルの向きに直す（正規化する。スケールの掛かったモデルでは長さが 1 にならず、軸の判定が全て不成立になる）</summary>
        public Kmx.Core.Math3D.Vec3 MainAxisIn(int slot)
        {
            var obj = Root(slot);
            var pnt0 = obj.InverseTransformPoint(Main.TransformPoint(Vector3.zero));
            var pnt1 = obj.InverseTransformPoint(Main.TransformPoint(m.mainDir));
            return (pnt1 - pnt0).normalized.ToCore();
        }

        public void SavePoses() => saved = ExMechDiag.Save(m, Main, m.mainAxis.root);
        public void RestorePoses() => saved?.Restore();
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
        // 試験の数字の入力（書き出す所を選んだ時だけ。診断で動かす前に取る）
        var recIn = ParallelLinkTestRecord.Capture(this, isDouble);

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

        // 解く準備（初めの姿勢・回す軸・四節リンクの値・角度ごとの表）
        solver = new ParallelLinkSolver(new Rig(this), isDouble, mainDir.ToCore(), axisInfos.Count);
        report.Detail(solver.Initialize());

        // 診断だけ（動きは変えない）：可動範囲の試しと、回る軸の候補
        try
        {
            var (lo, hi, note) = DiagRange();
            solver.DiagnoseRange(lo, hi, note, report.Detail, report.Warn);
            solver.DiagnoseAxes(DiagFrames(), mainAxis.pivotSource != null ? mainAxis.pivotSource.transform.rotation.ToCore() : (Kmx.Core.Math3D.Quat?)null,
                mainAxis.model.transform.rotation.ToCore(), lo, hi, report.Detail);
        }
        catch (Exception e)
        {
            report.Warn($"診断で例外（動きには関係なし）：{e.Message}");
        }
        report.Finish($"並行リンク機構 {DiagUnitName}",
            $"{(isDouble ? "ダブル、" : "")}回る軸 {solver.diagAxisText}、{solver.diagRangeText}、{solver.MethodName}", true);
        if (recIn != null)
        {
            RecordTest(recIn);
        }
    }

    /// <summary>軸の候補の診断に使う、主軸・アーム・プレート・リンクのモデルと回転中心の部品の座標</summary>
    private List<(string part, Kmx.Core.Math3D.Quat rot, bool pivot)> DiagFrames()
    {
        var frames = new List<(string part, Quaternion rot, bool pivot)>();
        ExMechDiag.AddFrames(frames, "主軸", mainAxis);
        for (var i = 0; (i < axisInfos.Count) && (i < (isDouble ? 6 : 3)); i++)
        {
            ExMechDiag.AddFrames(frames, ParallelLinkSolver.PartName(i), axisInfos[i]);
        }
        return frames.Select(f => (f.part, f.rot.ToCore(), f.pivot)).ToList();
    }

    /// <summary>
    /// 試験の数字を書き出す（ログを出した後）：主軸を可動範囲の等分と ±180° の WideStep 刻みの角度に置き、
    /// 今の動きと同じ計算（表があれば表に近い組み方なので、置く順に左右されない）で各部を置いた時の root の位置・姿勢を取る。
    /// Transform と計算の値は、診断と同じく終わったら初めに戻す
    /// </summary>
    private void RecordTest(ParallelLinkTestRecord.Input recIn)
    {
        var s0 = solver;
        var ans = new ParallelLinkTestRecord.Answer
        {
            solver = s0.legacyMotion ? "legacy" : (s0.linkSolverReady ? "fourBar" : "sameAngle"),
            linkN = s0.linkN.ToUnity(),
            linkU = s0.linkU.ToUnity(),
            linkV = s0.linkV.ToUnity(),
            linkR = s0.linkR,
            rodLenInPlane = s0.rodLenInPlane,
            initJ2 = new Vector2(s0.initJ2.x, s0.initJ2.y),
            initDir1 = s0.initDir1.ToUnity(),
            initDir3 = s0.initDir3.ToUnity(),
            dirs = s0.dirs.Select(v => v.ToUnity()).ToList(),
            offsets = s0.offsets.Select(v => v.ToUnity()).ToList(),
            logLine = report.LastLine,
            logFull = report.LastFull,
        };
        (ans.lo, ans.hi, ans.rangeNote) = DiagRange();
        for (var i = 0; i < axisInfos.Count; i++)
        {
            ans.parentSlots.Add(HasModel(i) ? ParallelLinkTestRecord.ParentSlot(this, axisInfos[i].root) : -1);
        }
        if (s0.hasTable)
        {
            ans.tableStep = ParallelLinkSolver.TableStep;
            ans.tableJ.AddRange(s0.tableJ.Select(j => new Vector2(j.x, j.y)));
            ans.tablePlate.AddRange(s0.tablePlate);
        }
        var angles = new List<float>();
        for (var i = 0; i <= ParallelLinkTestRecord.RangeSamples; i++)
        {
            angles.Add(ans.lo + ((ans.hi - ans.lo) * i / ParallelLinkTestRecord.RangeSamples));
        }
        for (var a = -180f; a <= 180f + 1e-3f; a += ParallelLinkTestRecord.WideStep)
        {
            angles.Add(a);
        }
        if (mainDir != Vector3.zero)
        {
            s0.Trial(() =>
            {
                foreach (var a in angles)
                {
                    s0.PlaceAt(a);
                    var s = new ParallelLinkTestRecord.Sample { angle = a, ok = s0.solveOk, roots = new List<ParallelLinkTestRecord.Pose>() };
                    for (var i = 0; i < axisInfos.Count; i++)
                    {
                        s.roots.Add(HasModel(i) ? ParallelLinkTestRecord.Pose.Of(axisInfos[i].root) : new ParallelLinkTestRecord.Pose());
                    }
                    s.dev1 = Vector3.Distance(pntObj2_0.transform.position, pntObj2_1.transform.position);
                    s.dev2 = isDouble ? Vector3.Distance(pntObj5_3.transform.position, pntObj5_4.transform.position) : 0f;
                    ans.samples.Add(s);
                }
            });
            solveOk = true;
        }
        ParallelLinkTestRecord.Write(DiagUnitName, recIn, ans);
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
        return (-ParallelLinkSolver.DiagFallbackRange, ParallelLinkSolver.DiagFallbackRange,
            $"動作表・可動範囲から取れないので ±{ParallelLinkSolver.DiagFallbackRange:0}°" + (string.IsNullOrEmpty(diagRangeSource) ? "" : $"［{diagRangeSource}］"));
    }

    /// <summary>
    /// 位置更新
    /// </summary>
    public override void RenewPos()
    {
        solveOk = true;
        // 必須モデルが欠けている設定では axisInfos[i].root 参照で NRE になるためスキップ（設定不備）
        if (!RequiredModelsReady || (solver == null))
        {
            WarnMissingModelsOnce();
            return;
        }
        base.RenewPos();
        solver.Renew();
        solveOk = solver.solveOk;
    }

    /// <summary>
    /// 書き出しの確かめ用：並行リンクの計算が使っている値
    /// </summary>
    public override void AddCheckValues(Dictionary<string, object> d, Func<Vector3, Vector3> toMm, Func<Vector3, Vector3> toDir)
    {
        base.AddCheckValues(d, toMm, toDir);
        if (!RequiredModelsReady || (solver == null))
        {
            d["solver"] = "必須モデルなし（動かない）";
            return;
        }
        var s = solver;
        d["solver"] = s.legacyMotion ? "legacy" : (s.linkSolverReady ? "fourBar" : "sameAngle");
        d["solverNote"] = s.legacyMotion
            ? "従来の動かし方：アーム1・3は位置だけ、アーム2・プレートは主軸と同じ角度（連結点が合わなければ逆向き）"
            : (s.linkSolverReady
                ? "四節の解：アーム2の回転面内で、アーム2中心・半径 linkR の円とアーム1回転中心・半径 rodLenInPlaneMm（面内の長さ）の円の交点（前回に近い方）。" +
                  "ダブルのプレートも、プレートの回転面内でプレート中心・半径＝リンク2までの面内距離の円とアーム3回転中心・半径＝ロッド3の面内の長さの円の交点（前回の角度に近い方）"
                : "リンク1なし：アーム2は主軸と同じ角度");
        d["isDouble"] = isDouble;
        var linkN = s.linkN.ToUnity();
        var initDir1 = s.initDir1.ToUnity();
        d["rodLenMm"] = initDir1.magnitude * 1000f;
        if (linkN != Vector3.zero)
        {
            d["rodLenInPlaneMm"] = Vector3.ProjectOnPlane(initDir1, linkN).magnitude * 1000f;
        }
        d["linkRMm"] = s.linkR * 1000f;
        d["linkN"] = V(toDir(linkN));
        d["linkU"] = V(toDir(s.linkU.ToUnity()));
        d["linkV"] = V(toDir(s.linkV.ToUnity()));
        d["initJointInPlaneMm"] = new List<float> { s.initJ2.x * 1000f, s.initJ2.y * 1000f };
        if (isDouble)
        {
            d["rod3LenMm"] = s.initDir3.ToUnity().magnitude * 1000f;
        }
        // 各スロットの回転軸（root の local）と初めの localEulerAngles
        d["rotationAxesLocal"] = s.dirs.Select(v => V(v.ToUnity())).ToList();
        d["initLocalEulerAngles"] = s.offsets.Select(v => V(v.ToUnity())).ToList();
    }

    private static List<float> V(Vector3 v) => new List<float> { v.x, v.y, v.z };
}
