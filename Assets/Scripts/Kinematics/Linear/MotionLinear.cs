using NUnit.Framework;
using Org.BouncyCastle.Asn1.BC;
using Org.BouncyCastle.Ocsp;
using Parameters;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Unity.Mathematics;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.Experimental.AI;
using static MotionLinear;
using static Parameters.LinearSetting;
using static Unity.Burst.Intrinsics.X86.Sse4_2;
using static UnityEngine.Rendering.DebugUI;

public class MotionLinear : AxisMotionBase
{
    #region 列挙型定義
    /// <summary>
    /// ポイントタイプ
    /// </summary>
    public enum PointType
    {
        PP,
        BUFF,
        TP,
        TPE,
        MTP,
        MTPE
    }
    #endregion 列挙型定義

    #region クラス定義
    /// <summary>
    /// 動作ポイント
    /// </summary>
    public struct MotionPoint
    {
        public long time;       // 時間(ms)
        public float position;  // 位置
        public float velocity;  // 速度
        public float accel;     // 加速度
        public float jerk;      // ジャーク
    }

    /// <summary>
    /// 動作テーブル
    /// </summary>
    public class MotionTable
    {
        /// <summary>
        /// 動作中
        /// </summary>
        public bool act = false;
        /// <summary>
        /// 動作完了
        /// </summary>
        public bool fin = false;
        /// <summary>
        /// 衝突中
        /// </summary>
        public bool collision = false;
        /// <summary>
        /// 処理待ち
        /// </summary>
        public bool processwait = false;
        /// <summary>
        /// 処理中
        /// </summary>
        public bool processing = false;
        /// <summary>
        /// 処理完了
        /// </summary>
        public bool processed = false;
        /// <summary>
        /// 経過時間
        /// </summary>
        public long laps = 0;
        /// <summary>
        /// 時間オフセット
        /// </summary>
        public long lapsOffset = 0;
        /// <summary>
        /// 目標位置
        /// </summary>
        public float target = 0;
        /// <summary>
        /// 初期速度
        /// </summary>
        public float vf = 0;
        /// <summary>
        /// 最終速度
        /// </summary>
        public float ve = 0;
        /// <summary>
        /// 動作開始前位置
        /// </summary>
        public float start = 0;
        /// <summary>
        /// 動作位置
        /// </summary>
        public float pos = 0;
        /// <summary>
        /// 現在速度
        /// </summary>
        public float spd = 0;
        /// <summary>
        /// 定速移動
        /// </summary>
        public bool isEvenSpd;
        /// <summary>
        /// 動作テーブル
        /// </summary>
        public List<MotionPoint> table = new();
    }

    /// <summary>
    /// ムーバー情報
    /// </summary>
    public class MoverInfo : IDisposable
    {
        /// <summary>
        /// ムーバー状態
        /// </summary>
        public enum MoverStatus
        {
            None,
            Acl,
            Even,
            Dcl,
            ProcessWait,
            Processing,
            Processed,
            Collision
        }
        /// <summary>
        /// シャトルの状態（シャトル制御）
        /// </summary>
        public enum ShuttleStatus
        {
            /// <summary>まだ値を受け取っていない（経路の 0mm に置いておく）</summary>
            NotReceived,
            /// <summary>値を受け取れている（表示して動く）</summary>
            Receiving,
            /// <summary>通信が切れた（最後の位置で表示）</summary>
            Disconnected,
            /// <summary>タグが見つからない（経路の 0mm に置いておく）</summary>
            NoTag
        }
        /// <summary>
        /// ID
        /// </summary>
        public int id;
        /// <summary>
        /// シャトル制御のムーバーか（位置タグの値の所に置く。行き先の判断・干渉計算はしない）
        /// </summary>
        public bool isShuttle;
        /// <summary>
        /// シャトル名（シャトル制御）
        /// </summary>
        public string shuttleName = "";
        /// <summary>
        /// 位置タグ（シャトル制御）
        /// </summary>
        public string shuttleTag = "";
        /// <summary>
        /// 位置タグの情報（シャトル制御。見つかるまでは null）
        /// </summary>
        public TagInfo shuttleTagInfo;
        /// <summary>
        /// シャトルの状態（シャトル制御）
        /// </summary>
        public ShuttleStatus shuttleStatus = ShuttleStatus.NotReceived;
        /// <summary>
        /// 最後に受け取ったタグの値（シャトル制御）
        /// </summary>
        public double shuttleValue;
        /// <summary>
        /// 一度でも値を受け取ったか（シャトル制御。通信断のときに最後の位置で表示する）
        /// </summary>
        public bool shuttleHasValue;
        /// <summary>
        /// シャトルの状態の表示名
        /// </summary>
        public string txtShuttleStatus
        {
            get
            {
                switch (shuttleStatus)
                {
                    case ShuttleStatus.Receiving: return "受信中";
                    case ShuttleStatus.Disconnected: return "通信断";
                    case ShuttleStatus.NoTag: return "タグなし";
                    default: return "未受信";
                }
            }
        }
        /// <summary>
        /// オブジェクト
        /// </summary>
        public GameObject obj;
        /// <summary>
        /// ステータス表示用オブジェクト
        /// </summary>
        private GameObject statObj;
        /// <summary>
        /// ステータス表示用ステータス
        /// </summary>
        private Material statMat;
        /// <summary>
        /// 動作中ポイント番号
        /// </summary>
        public int pointno = -1;
        /// <summary>
        /// 現在位置
        /// </summary>
        public float pos = 0;
        /// <summary>
        /// ムーバーサイズ
        /// </summary>
        public float size = 50f;
        /// <summary>
        /// リニア長
        /// </summary>
        public float length = 50f;
        /// <summary>
        /// 後ろのムーバー
        /// </summary>
        public MoverInfo next;
        /// <summary>
        /// 前のムーバー
        /// </summary>
        public MoverInfo prv;
        /// <summary>
        /// モーションテーブル
        /// </summary>
        public MotionTable motion = new();
        /// <summary>
        /// サイクル
        /// </summary>
        public long cycle = 0;
        /// <summary>
        /// サイクル
        /// </summary>
        public long prvCycle = 0;
        /// <summary>
        /// 加速完了時間
        /// </summary>
        private int T1;
        /// <summary>
        /// 定速完了時間
        /// </summary>
        private int T2;
        /// <summary>
        /// 処理時間
        /// </summary>
        public int processTime;
        /// <summary>
        /// 処理時間
        /// </summary>
        public int processTimeMax;
        /// <summary>
        /// 前回からの時間
        /// </summary>
        public long laps
        {
            get
            {
                return cycle - prvCycle;
            }
        }
        /// <summary>
        /// 先頭フラグ
        /// </summary>
        public bool isHead
        {
            get
            {
                return id == 0;
            }
        }
        /// <summary>
        /// ムーバー状態
        /// </summary>
        public MoverStatus status
        {
            get
            {
                if (motion.act)
                {
                    // 動作中
                    if (motion.collision)
                    {
                        return MoverStatus.Collision;
                    }
                    else
                    {
                        if (motion.laps < T1)
                        {
                            return MoverStatus.Acl;
                        }
                        else if (motion.laps < T2)
                        {
                            return MoverStatus.Even;
                        }
                        else
                        {
                            return MoverStatus.Dcl;
                        }
                    }
                }
                else if (motion.processwait)
                {
                    return MoverStatus.ProcessWait;
                }
                else if (motion.processing)
                {
                    return MoverStatus.Processing;
                }
                else if (motion.processed)
                {
                    return MoverStatus.Processed;
                }
                else
                {
                    return MoverStatus.None;
                }
            }
        }
        /// <summary>
        /// ムーバー状態
        /// </summary>
        public string txtStatus
        {
            get
            {
                if (isShuttle)
                {
                    return txtShuttleStatus;
                }
                if (motion.act)
                {
                    // 動作中
                    if (motion.collision)
                    {
                        return "衝突中";
                    }
                    else
                    {
                        if (motion.laps < T1)
                        {
                            return "加速中";
                        }
                        else if (motion.laps < T2)
                        {
                            return "定速中";
                        }
                        else
                        {
                            return "減速中";
                        }
                    }
                }
                else if (motion.processwait)
                {
                    return "処理待ち";
                }
                else if (motion.processing)
                {
                    return "処理中";
                }
                else if (motion.processed)
                {
                    return "処理完了";
                }
                else
                {
                    return "待機中";
                }
            }
        }
        /// <summary>
        /// 処理時間状態
        /// </summary>
        public string txtPos
        {
            get
            {
                if (isShuttle)
                {
                    // 経路上の位置（mm）。値を受け取るまでは出さない
                    return shuttleHasValue ? $"{pos * 1000f:0.0}mm" : "---";
                }
                if (motion.act)
                {
                    return $"{motion.pos.ToString("0.000")} / {motion.target.ToString("0.000")}";
                }
                else
                {
                    return motion.pos.ToString("0.000");
                }
            }
        }
        /// <summary>
        /// 処理時間状態
        /// </summary>
        public string txtProcessTime
        {
            get
            {
                var ret = "---";
                if (isShuttle)
                {
                    // シャトル制御：処理時間の列にタグの値を出す
                    return shuttleHasValue ? shuttleValue.ToString("0.###") : ret;
                }
                if (motion.processing)
                {
                    ret = $"{processTime} / {processTimeMax}";
                }
                return ret;
            }
        }
        /// <summary>
        /// ステータス作成
        /// </summary>
        public void CreateStatus(Vector3 pos)
        {
            statObj = Instantiate((GameObject)Resources.Load("3DModel/Works/Sphere"), obj.transform);
            statObj.transform.localPosition = pos;
            statMat = statObj.GetComponent<MeshRenderer>().material;
        }
        /// <summary>
        /// ステータスセット
        /// </summary>
        public void SetStatus()
        {
            if (statMat != null)
            {
                var stat = status;
                if (stat == MoverStatus.Acl)
                {
                    statMat.SetColor("_BaseColor", UnityEngine.Color.yellow);
                }
                else if (stat == MoverStatus.Even)
                {
                    statMat.SetColor("_BaseColor", UnityEngine.Color.green);
                }
                else if (stat == MoverStatus.Dcl)
                {
                    statMat.SetColor("_BaseColor", UnityEngine.Color.orange);
                }
                else if (stat == MoverStatus.ProcessWait)
                {
                    statMat.SetColor("_BaseColor", UnityEngine.Color.purple);
                }
                else if (stat == MoverStatus.Processing)
                {
                    statMat.SetColor("_BaseColor", UnityEngine.Color.aquamarine);
                }
                else if (stat == MoverStatus.Processed)
                {
                    statMat.SetColor("_BaseColor", UnityEngine.Color.blue);
                }
                else if (stat == MoverStatus.Collision)
                {
                    statMat.SetColor("_BaseColor", UnityEngine.Color.red);
                }
                else
                {
                    statMat.SetColor("_BaseColor", UnityEngine.Color.gray);
                }
            }
        }
        /// <summary>
        /// モーションセット
        /// </summary>
        public void SetMotion(float target, float dist, SpeedInfo spdInfo)
        {
            motion.pos = 0;
            motion.target = target;
            motion.vf = motion.spd;
            motion.ve = spdInfo.ve;
            motion.start = pos;
            motion.table = GenerateProfile(dist, motion.vf, spdInfo.ve, spdInfo.vm, spdInfo.acl, spdInfo.dcl, ref T1, ref T2);
            motion.act = true;
            motion.fin = false;
            motion.collision = false;
            motion.isEvenSpd = (spdInfo.vf == spdInfo.vm) && (spdInfo.vf == spdInfo.ve);
            motion.lapsOffset = cycle;
        }
        /// <summary>
        /// 位置を更新
        /// </summary>
        public float RenewPosition()
        {
            var ret = pos;
            if (motion.act)
            {
                // 経過測定
                motion.laps = cycle - motion.lapsOffset;
                if (GetPosition(motion.laps, ref motion.pos, ref motion.spd))
                {
                    motion.act = false;
                    motion.fin = true;
                    if (motion.isEvenSpd)
                    {
                        pos += motion.ve * laps / 1000f;
                    }
                    else
                    {
                        pos = motion.pos;
                    }
                    ret = pos;
                }
                else
                {
                    ret = motion.pos + motion.start;
                }
                var dist = Mathf.Abs(prv.pos - ret + length) % length;
                if (dist <= size - 0.000001)
                {
                    // 1μm以上で接触
                    ret = ((prv.pos - size) + length) % length;
                    motion.pos = ((ret - motion.start) + length) % length;
                    var index = motion.table.FindIndex(d => d.position >= motion.pos);
                    if (index >= 0)
                    {
                        var t = motion.table[index];
                        motion.lapsOffset += (motion.laps - t.time);
                        // 動作中に戻す
                        motion.act = true;
                        motion.fin = false;
                    }
                    motion.collision = true;
                }
                else
                {
                    motion.collision = false;
                }
            }
            else if (motion.isEvenSpd)
            {
                // 定速移動
                ret += motion.ve * laps / 1000f;
                // 定速で進み続ける時も、前のムーバーを越えない（KMXTool の計算シミュレーションと同じ）。
                // 見ていないと、通過区間の先が埋まっている時にすり抜けて追い越し、行き先の手前を過ぎて 1 周していた
                var gap = Mathf.Abs(prv.pos - ret + length) % length;
                if (gap <= size - 0.000001)
                {
                    ret = ((prv.pos - size) + length) % length;
                    // 止められたので、次に動く時は止まった所から加速する
                    motion.spd = 0;
                    motion.collision = true;
                }
                else
                {
                    motion.collision = false;
                }
            }
            SetStatus();
            prvCycle = cycle;
            return ret;
        }
        /// <summary>
        /// テーブル位置取得
        /// </summary>
        /// <param name="time"></param>
        /// <param name="pos"></param>
        /// <returns></returns>
        public bool GetPosition(float time, ref float nextpos, ref float nextspd)
        {
            if (time >= motion.table.Count - 1)
            {
                nextpos = motion.target;
                nextspd = motion.ve;
                return true;
            }
            else if (time <= 0)
            {
                nextpos = 0;
                nextspd = motion.vf;
            }
            else
            {
                int t1 = (int)Math.Floor(time);
                float t2 = time - t1;
                float d1 = motion.table[t1].position;
                float d2 = motion.table[t1 + 1].position;
                float s1 = motion.table[t1].velocity;
                float s2 = motion.table[t1 + 1].velocity;
                nextpos = (d2 - d1) * t2 + d1;
                nextspd = (s2 - s1) * t2 + s1;
            }
            return false;
        }
        /// <summary>
        /// 削除時
        /// </summary>
        public void Dispose()
        {
            Destroy(statMat);
            Destroy(statObj);
        }
    }

    /// <summary>
    /// 停止ポイント
    /// </summary>
    public class StopPoint
    {
        /// <summary>
        /// ポイントID
        /// </summary>
        public int pointId;
        /// <summary>
        /// 停止ポイントID
        /// </summary>
        public int stopId;
        /// <summary>
        /// プロセスポイント
        /// </summary>
        public bool isPP;
        /// <summary>
        /// 通過開始ポイント
        /// </summary>
        public bool isTP;
        /// <summary>
        /// 通過開始ポイント
        /// </summary>
        public bool isMTP;
        /// <summary>
        /// 通過終了ポイント
        /// </summary>
        public bool isTPE;
        /// <summary>
        /// 通過終了ポイント
        /// </summary>
        public bool isMTPE;
#nullable enable
        /// <summary>
        /// 割当ムーバー
        /// </summary>
        public MoverInfo? mover = null;
        /// <summary>
        /// 通過ポイント
        /// </summary>
        public StopPoint? tp = null;
        /// <summary>
        /// 通過ポイント
        /// </summary>
        public StopPoint? mtp = null;
#nullable disable
        /// <summary>
        /// 通過終了ポイントへ移動中
        /// </summary>
        public bool isMoveToTPE = false;
        /// <summary>
        /// 通過終了ポイントへ移動中
        /// </summary>
        public bool isMoveToMTPE = false;
        /// <summary>
        /// 目標位置
        /// </summary>
        public float target;
        /// <summary>
        /// 次のポイント
        /// </summary>
        public StopPoint next;
        /// <summary>
        /// ムーバー動作可能
        /// </summary>
        public bool isReady
        {
            get
            {
                return mover != null && !mover.motion.act && mover.motion.fin;
            }
        }
        /// <summary>
        /// 動作中
        /// </summary>
        public bool isMoving
        {
            get
            {
                return mover != null && mover.motion.act;
            }
        }
    }

    /// <summary>
    /// 目標を通り過ぎていても「着いた」扱いにする距離（m）。
    /// 等速で通る TP は入口に着いても止まらずに進み続けるので、通過距離（待機時間の欄）が 1 フレームの移動
    /// （1000mm/s × 1/60 秒 ≒ 17mm）より短いと、出口を目標にした時にはもう通り過ぎていて、前にしか進めないため 1 周しに行っていた
    /// （S1820 ﾈｰﾑﾗﾍﾞﾙ貼付検査：通過距離 10mm）。前にしか進まないので、目標がすぐ後ろにあるのは行き過ぎの時だけ。KMXTool の計算も同じ
    /// </summary>
    private const float OvershootTolerance = 0.2f;

    /// <summary>
    /// ポイント情報
    /// </summary>
    public class PointInfo
    {
        /// <summary>
        /// ID
        /// </summary>
        public int id;
        /// <summary>
        /// 名前
        /// </summary>
        public string name;
        /// <summary>
        /// 初期復帰位置
        /// </summary>
        public bool isInit;
        /// <summary>
        /// ループ長
        /// </summary>
        public float totalLength;
        /// <summary>
        /// 設定位置
        /// </summary>
        public float pos;
        /// <summary>
        /// ポイントタイプ
        /// </summary>
        public PointType type;
        /// <summary>
        /// 動作タグ（未設定は ""。null だとタグの読み取りで落ちる）
        /// </summary>
        public string actTag = "";
        /// <summary>
        /// 処理開始タグ（未設定は ""。通過区間の終わり TPE/MTPE は設定しないので、初期値が無いと null になり、
        /// ユニット情報の画面がポイント一覧を作る途中で落ちて、何も出なくなっていた）
        /// </summary>
        public string processTag = "";
        /// <summary>
        /// 完了タグ（未設定は ""）
        /// </summary>
        public string finTag = "";
        /// <summary>
        /// 処理時間
        /// </summary>
        public int processTime;
        /// <summary>
        /// 停止可能位置
        /// </summary>
        public List<StopPoint> stopPoints = new();
        /// <summary>
        /// 次のプロセスポイント
        /// </summary>
        public PointInfo nextPP;
        /// <summary>
        /// 次のマルチ通過ポイント
        /// </summary>
        public PointInfo nextMTP;
        /// <summary>
        /// 次のポイント
        /// </summary>
        public PointInfo next;
        /// <summary>
        /// 前のポイント
        /// </summary>
        public PointInfo prv;
        /// <summary>
        /// 次の停止可能位置
        /// </summary>
        public StopPoint nextStopPoint;
        /// <summary>
        /// 速度情報
        /// </summary>
        public SpeedInfo spdInfo;
        /// <summary>
        /// 経過時間
        /// </summary>
        public long laps = 0;
        /// <summary>
        /// 時間オフセット
        /// </summary>
        public long lapsOffset = 0;
        /// <summary>
        /// 時間
        /// </summary>
        public long cycle = 0;
        /// <summary>
        /// 処理中か
        /// </summary>
        public bool isProcess = false;
        /// <summary>
        /// 処理完了
        /// </summary>
        public bool isProcessed = false;
        /// <summary>
        /// サイクルラプス
        /// </summary>
        public long cycleLaps = 0;
        /// <summary>
        /// サイクルタイム
        /// </summary>
        public long cycleTime = 0;
        /// <summary>
        /// サイクルタイム(履歴)
        /// </summary>
        public List<long> cycleTimes = new List<long>();
        /// <summary>
        /// 補給までの回数（0 なら補給しない。処理開始タグが無い PP だけ）。
        /// この回数だけ処理したら、最後の処理が終わった時（完了タグ ON）から補給時間の間、次の処理を始めない（ムーバーの入れ替えとは同時に進む）
        /// </summary>
        public int refillCount;
        /// <summary>
        /// 補給時間（ms）
        /// </summary>
        public int refillTime;
        /// <summary>
        /// 補給までの残りの回数
        /// </summary>
        public int refillRest;
        /// <summary>
        /// 補給が終わる時刻（cycle と同じ ms）
        /// </summary>
        public long refillUntil = long.MinValue;
        /// <summary>
        /// 補給中か
        /// </summary>
        public bool isRefilling => (refillCount > 0) && (cycle < refillUntil);
        /// <summary>
        /// 空か？
        /// </summary>
        public bool isBlank
        {
            get
            {
                return restCount == stopPoints.Count;
            }
        }
        /// <summary>
        /// 通過開始ポイントか？
        /// </summary>
        public bool isTP
        {
            get
            {
                return type == PointType.TP;
            }
        }
        /// <summary>
        /// 通過開始ポイントか？
        /// </summary>
        public bool isMTP
        {
            get
            {
                return type == PointType.MTP;
            }
        }
        /// <summary>
        /// 通過終了ポイントか？
        /// </summary>
        public bool isTPE
        {
            get
            {
                return type == PointType.TPE;
            }
        }
        /// <summary>
        /// 通過終了ポイントか？
        /// </summary>
        public bool isMTPE
        {
            get
            {
                return type == PointType.MTPE;
            }
        }
        /// <summary>
        /// 通過開始ポイント完了
        /// </summary>
        public StopPoint tpFinPoint
        {
            get
            {
                return stopPoints.Find(sp => !sp.isMoveToTPE && (sp.mover != null) && sp.mover.motion.fin);
            }
        }
        /// <summary>
        /// 通過終了ポイント完了
        /// </summary>
        public StopPoint tpeFinPoint
        {
            get
            {
                return stopPoints.Find(sp => (sp.mover != null) && sp.mover.motion.fin);
            }
        }
        /// <summary>
        /// 通過開始ポイント完了
        /// </summary>
        public StopPoint mtpFinPoint
        {
            get
            {
                return stopPoints.Find(sp => !sp.isMoveToMTPE && (sp.mover != null) && sp.mover.motion.fin);
            }
        }
        /// <summary>
        /// 通過終了ポイント完了
        /// </summary>
        public StopPoint mtpeFinPoint
        {
            get
            {
                return stopPoints.Find(sp => (sp.mover != null) && sp.mover.motion.fin);
            }
        }
        /// <summary>
        /// 動作中か
        /// </summary>
        public bool isAct
        {
            get
            {
                var ret = false;
                foreach (var sp in stopPoints)
                {
                    if (sp.mover != null)
                    {
                        ret |= sp.mover.motion.act;
                    }
                }
                return ret;
            }
        }
        /// <summary>
        /// 動作完了か
        /// </summary>
        public bool isFin
        {
            get
            {
                var ret = true;
                foreach (var sp in stopPoints)
                {
                    if (sp.mover == null)
                    {
                        return false;
                    }
                    ret &= sp.mover.motion.fin;
                }
                return ret;
            }
        }
        /// <summary>
        /// 処理可能か
        /// </summary>
        public bool isEnableProcess
        {
            get
            {
                var ret = true;
                foreach (var sp in stopPoints)
                {
                    if (sp.mover == null)
                    {
                        return false;
                    }
                    ret &= sp.mover.motion.fin && !sp.mover.motion.processed;
                }
                return ret;
            }
        }
        /// <summary>
        /// 全ムーバー処理完了状態
        /// </summary>
        public bool isAllProcessed
        {
            get
            {
                var ret = true;
                foreach (var sp in stopPoints)
                {
                    if (sp.mover == null)
                    {
                        return false;
                    }
                    ret &= sp.mover.motion.fin && sp.mover.motion.processed;
                }
                return ret;
            }
        }
        /// <summary>
        /// 動作可能か
        /// </summary>
        public bool isEnableMove
        {
            get
            {
                var ret = false;
                if (type == PointType.PP)
                {
                    foreach (var sp in stopPoints)
                    {
                        if (sp.mover == null)
                        {
                            continue;
                        }
                        ret |= sp.mover.motion.fin;
                    }
                }
                return ret;
            }
        }
        /// <summary>
        /// 受け入れ可能残り数
        /// </summary>
        public int restCount
        {
            get
            {
                return stopPoints.Count(d => d.mover == null);
            }
        }
        /// <summary>
        /// 受け入れ可能ムーバー
        /// </summary>
        public StopPoint nextMover
        {
            get
            {
                return stopPoints.FirstOrDefault(d => d.mover == null);
            }
        }
        /// <summary>
        /// サイクル表示
        /// </summary>
        public string txtCycle
        {
            get
            {
                var ret = "---";
                if ((type == PointType.PP) && (cycleTimes.Count > 0))
                {
                    ret = $"{cycleTime} / {(int)cycleTimes.Average()}";
                }
                return ret;
            }
        }
        /// <summary>
        /// 能力の表示（個/分＝停止数×60000÷動作サイクル。今回 / 直近 10 回の平均）
        /// </summary>
        public string txtCycleEx
        {
            get
            {
                if ((type == PointType.PP) && (cycleTimes.Count > 0) && (cycleTime > 0) && (stopPoints.Count > 0))
                {
                    var avg = cycleTimes.Average();
                    return $"{stopPoints.Count * 60000.0 / cycleTime:0.0} / {(avg > 0 ? stopPoints.Count * 60000.0 / avg : 0):0.0}";
                }
                return "---";
            }
        }
        /// <summary>
        /// ムーバーをセットする
        /// </summary>
        /// <param name="mover"></param>
        public void SetMover(MoverInfo mover)
        {
            var next = nextMover;
            if (next != null)
            {
                var dist = (next.target + totalLength - mover.pos) % totalLength;
                // 初期位置に置いたムーバーは、計算の誤差でほんの少し先にいても 1 周させない
                if (totalLength - dist < OvershootTolerance)
                {
                    dist = 0f;
                }
                next.mover = mover;
                mover.SetMotion(next.target, dist, spdInfo);
                mover.motion.processed = true;
            }
        }
        /// <summary>
        /// ムーバーをセットする
        /// </summary>
        /// <param name="mover"></param>
        public void SetMover(StopPoint nowPoint, StopPoint nextPoint)
        {
            var mover = nowPoint.mover;
            var next = nextPoint == null ? nextMover : nextPoint;
            if (next != null)
            {
                var dist = (next.target + totalLength - mover.pos) % totalLength;
                // 目標を少し通り過ぎている時は着いている扱い（1 周しに行かない）
                if (totalLength - dist < OvershootTolerance)
                {
                    dist = 0f;
                }
                next.mover = mover;
                mover.SetMotion(next.target, dist, spdInfo);
                if (next.isPP)
                {
                    if (nowPoint.pointId != nextPoint.pointId)
                    {
                        mover.motion.processed = false;
                    }
                }
                else
                {
                    mover.motion.processed = true;
                }
            }
        }

        /// <summary>
        /// 処理更新
        /// </summary>
        public void RenewProcess(long cycle, bool processTag)
        {
            this.cycle = cycle;
            if (type == PointType.PP)
            {
                // プロセスポイントの場合
                // 補給中は処理を始めない（KMXTool の計算シミュレーションと同じ）
                processTag &= !isRefilling;
                if (isEnableProcess)
                {
                    // 処理可能状態
                    if (!isProcess)
                    {
                        //　動作完了初回
                        if (processTag)
                        {
                            // 処理開始
                            isProcess = true;
                            lapsOffset = cycle;
                            if (refillCount > 0)
                            {
                                refillRest--;
                            }
                            cycleTime = cycle - cycleLaps;
                            if (cycleTimes.Count >= 10)
                            {
                                cycleTimes.RemoveAt(0);
                            }
                            cycleTimes.Add(cycleTime);
                            cycleLaps = cycle;
                        }
                        // 処理待ち状態セット
                        foreach (var sp in stopPoints)
                        {
                            sp.mover.motion.processwait = !processTag;
                            sp.mover.processTime = 0;
                            sp.mover.processTimeMax = processTime;
                        }
                        isProcessed = false;
                    }
                    else
                    {
                        var time = (int)(cycle - lapsOffset);
                        isProcess = (processTime > cycle - lapsOffset);
                        // 処理完了
                        foreach (var sp in stopPoints)
                        {
                            sp.mover.motion.processing = isProcess;
                            sp.mover.motion.processed = !isProcess;
                            sp.mover.processTime = time;
                        }
                        isProcessed = !isProcess;
                        if (!isProcess && (refillCount > 0) && (refillRest <= 0))
                        {
                            // 補給までの回数の最後の処理が終わった（完了タグ ON）：ここから補給
                            refillUntil = cycle + refillTime;
                            refillRest = refillCount;
                        }
                    }
                }
                else
                {
                    isProcessed = false;
                }
            }
            else if (type == PointType.TP)
            {
                isProcessed = tpFinPoint != null;
            }
            else if (type == PointType.TPE)
            {
                isProcessed = tpeFinPoint != null;
            }
            else if (type == PointType.MTP)
            {
                isProcessed = mtpFinPoint != null;
            }
            else if (type == PointType.MTPE)
            {
                isProcessed = mtpeFinPoint != null;
            }
            else
            {
                isProcessed = true;
            }
        }
    }

    /// <summary>
    /// 速度情報
    /// </summary>
    public class SpeedInfo
    {
        public float vm;
        public float vf;
        public float ve;
        public float acl;
        public float dcl;
        public float jerkA;
        public float jerkD;
    }

    /// <summary>
    /// タグ情報
    /// </summary>
    protected  class TagStatus
    {
        public TagInfo tag;
        public int data;
        public bool value
        {
            get
            {
                return data == 1;
            }
        }
    }
    #endregion クラス定義

    #region メンバー定義
    /// <summary>
    /// バケット情報
    /// </summary>
    public List<MoverInfo> movers = new List<MoverInfo>();

    /// <summary>
    /// ポイント情報
    /// </summary>
    public List<PointInfo> points = new List<PointInfo>();

    /// <summary>
    /// タグ情報
    /// </summary>
    protected Dictionary<string, TagStatus> tags = new Dictionary<string, TagStatus>();

    /// <summary>
    /// 周長（名目、m）。ムーバーとポイントの位置はこの長さの中で扱う
    /// </summary>
    private float totalLength;

    /// <summary>
    /// 経路の幾何長（moveObjectローカル単位）
    /// </summary>
    private float pathLength;

    /// <summary>
    /// 経路のローカル単位→ワールド(m)換算スケール
    /// </summary>
    private float linearScale = 1f;

    /// <summary>
    /// ムーバーピッチ
    /// </summary>
    private float moverPitch;

    /// <summary>
    /// 初期位置オフセット
    /// </summary>
    private float moverOffsetPos;

    /// <summary>
    /// ループ面の法線（moveObjectローカル）。経路に沿った回転の軸
    /// </summary>
    private Vector3 loopNormal = Vector3.up;

    /// <summary>
    /// 設計位置（ムーバーモデル原点）に最も近い経路上の点（moveObjectローカル）
    /// ムーバーはこの点との位置関係を保って経路上を移動する
    /// </summary>
    private Vector3 moverBasePos;

    /// <summary>
    /// 設計位置での経路の進行方向（moveObjectローカル）。ムーバーの向きの基準
    /// </summary>
    private Vector3 moverBaseDir;

    /// <summary>
    /// 経路確認ライン（Ctrl+Shift押下中のみ表示）
    /// </summary>
    private GameObject pathLineObj;

    /// <summary>
    /// カーブ吸収の換算表（null=均等配分またはスケーリングなし）
    /// </summary>
    private LoopScaler linearScaler;

    /// <summary>
    /// タイマー
    /// </summary>
    public SimStopwatch sw = new();

    /// <summary>
    /// 前回サイクル
    /// </summary>
    private long prvCycle;

    /// <summary>
    /// 衝突検知用に決まった時間以上は分割処理
    /// </summary>
    private const long cycleMax = 30;

    /// <summary>
    /// シャトル制御か（LinearInfo.json の mode が "Tag"）。位置タグの値の所にムーバーを置くだけで、ポイントの処理はしない
    /// </summary>
    private bool isShuttleMode;

    /// <summary>
    /// 最後に受信できてから、この時間（秒）を過ぎたら通信断とする
    /// </summary>
    private const double ShuttleRecvTimeoutSec = 1.0;

    /// <summary>
    /// 見つからない位置タグを探し直す間隔（秒）
    /// </summary>
    private const float ShuttleTagRetrySec = 0.5f;

    /// <summary>
    /// 起動してから、タグが見つからない警告を出すまでの時間（秒。通信がタグを登録し終わるのを待つ）
    /// </summary>
    private const float ShuttleTagWarnSec = 5f;

    /// <summary>
    /// 次に位置タグを探し直す時刻（Time.unscaledTime）
    /// </summary>
    private float shuttleTagRetryAt;

    /// <summary>
    /// シャトル制御を始めた時刻（Time.unscaledTime）
    /// </summary>
    private float shuttleStartAt;

    /// <summary>
    /// タグが見つからない警告を出したシャトル（同じものは 1 回だけ出す）
    /// </summary>
    private readonly HashSet<int> shuttleTagWarned = new();
    #endregion メンバー定義

    #region 関数定義
    /// <summary>
    /// サイクル処理
    /// </summary>
    protected override void FixedUpdate()
    {
        // シャトル制御：位置タグの値の所にムーバーを置くだけ（ポイント処理・完了タグの出力・干渉計算はしない）
        if (isShuttleMode)
        {
            UpdateShuttles();
            // ワークを運ぶ（ムーバーを置いた後）
            UpdateCarry();
            return;
        }
        // サイクルタグ設定（未解決のときだけ探す）
        // ※解決後も毎フレーム Find していたため、ラムダのクロージャ割り当てと線形探索の
        //   コストを無駄に払っていた。結果は cycleTag が null のときしか使われないので挙動は同一
        if (cycleTag == null)
        {
            var tag = GlobalScript.callbackTags.Find(d => d.database == unitSetting.Database);
            cycleTag = tag == null ? null : (tag.cycle.Tag == "" ? null : tag.cycle);
        }
        // タグ更新
        foreach (var t in tags)
        {
            t.Value.data = GetTagValue(t.Key, ref t.Value.tag);
        }
        var cycle = cycleTag == null ? sw.ElapsedMilliseconds : GlobalScript.GetTagData(cycleTag);
        var difCycle = cycle - prvCycle;
        // 時間分割処理
        for (long c = 0; c < difCycle; c += cycleMax)
        {
            if (c == 0)
            {
                // 初回
                c = cycleMax;
            }
            if (c > difCycle)
            {
                c = difCycle;
            }
            // ポイント更新
            foreach (var point in points)
            {
                // ポイント処理
                point.RenewProcess(cycle, ((point.processTag == null) || (point.processTag == "")) ? true : tags[point.processTag].value);
                // ポイント判定)
                if (!point.isBlank && (point.isProcessed || point.isEnableMove))
                {
                    var isPP = point.nextPP == null ? false : tags.ContainsKey(point.nextPP.actTag) ? tags[point.nextPP.actTag].value : true;
                    if (point.isTP)
                    {
                        var sp = point.tpFinPoint;
                        // 通過中保持
                        point.nextPP.nextMover.tp = sp;
                        // 通過終了ポイントへ
                        point.nextPP.SetMover(sp, point.nextPP.nextMover);
                        sp.isMoveToTPE = true;
                    }
                    else if (point.isTPE)
                    {
                        // 次のポイントへ
                        StopPoint target = null;
                        var sp = point.tpeFinPoint;
                        for (var p = sp.next; p.pointId != point.nextPP.next.id; p = p.next)
                        {
                            if (sp.pointId != p.pointId)
                            {
                                if (p.mover == null)
                                {
                                    target = p;
                                }
                                else
                                {
                                    break;
                                }
                            }
                        }
                        if (target != null)
                        {
                            // 目標位置移動可能
                            var np = points.Find(d => d.id == target.pointId);
                            np.SetMover(sp, target);
                            sp.mover = null;
                            sp.tp.mover = null;
                            sp.tp.isMoveToTPE = false;
                            sp.tp = null;
                        }
                    }
                    else if (point.isMTP)
                    {
                        var sp = point.mtpFinPoint;
                        // 通過中保持
                        point.nextPP.nextMover.mtp = sp;
                        // 通過終了ポイントへ
                        point.nextPP.SetMover(sp, point.nextPP.nextMover);
                        sp.isMoveToMTPE = true;
                    }
                    else if (point.isMTPE)
                    {
                        // 次のポイントへ
                        StopPoint target = null;
                        var sp = point.mtpeFinPoint;
                        for (var p = sp.next; p.pointId != point.nextPP.next.id; p = p.next)
                        {
                            if ((sp.pointId != p.pointId) && !p.isMTP && !p.isMTPE)
                            {
                                if (p.mover == null)
                                {
                                    target = p;
                                }
                                else
                                {
                                    break;
                                }
                            }
                        }
                        if (target != null)
                        {
                            // 自分の前のムーバーの目標座標より前なら無効
                            if (sp.mtp.mover.prv.motion.target < target.target)
                            {
                            }
                            else
                            {
                                // 目標位置移動可能
                                var np = points.Find(d => d.id == target.pointId);
                                np.SetMover(sp, target);
                                sp.mover = null;
                                sp.mtp.mover = null;
                                sp.mtp.isMoveToMTPE = false;
                                sp.mtp = null;
                            }
                        }
                    }
                    else if (IsWaitingGroupMove(point))
                    {
                        // 次の PP に組の全員分の空きができるまで、処理済みの組のまま待つ
                    }
                    else
                    {
                        foreach (var sp in point.stopPoints)
                        {
                            // 動作可能
                            StopPoint target = null;
                            int endId = -1;
                            if (sp.isReady)
                            {
                                // 検索終了ID
                                endId = sp.mover.motion.processed ? (isPP ? point.nextPP.next.id : point.nextPP.id) : point.next.id;
                            }
                            else if (sp.isMoving)
                            {
                                // 動作中。PP へ処理しに向かっている（まだ処理していない）ムーバーは、その PP の中でだけ行き先を決め直す
                                // （PP の先まで探すと、同じ PP の別の停止位置に先に着いたムーバーがいる時に、PP を飛ばして先へ行っていた。
                                //   組のまま次の PP へ移す IsWaitingGroupMove で、奥の停止位置へ向かうムーバーが後から着いて起きた）
                                endId = (!sp.mover.motion.processed && (point.type != PointType.PP)) ? (isPP ? point.nextPP.next.id : point.nextPP.id) : point.next.id;
                            }
                            if (endId >= 0)
                            {
                                for (var p = sp.next; p.pointId != endId; p = p.next)
                                {
                                    if (p.mover == null)
                                    {
                                        var count = 1;
                                        if (p.isMTP)
                                        {
                                            // 複数通過の場合は前の通過が使えるかチェック
                                            for (var m = p.next.next; m.isMTP; m = m.next.next)
                                            {
                                                if (p.next.isMTPE)
                                                {
                                                    if (m.mover == null)
                                                    {
                                                        p = m;
                                                    }
                                                    else
                                                    {
                                                        // 既に動作中の通過ムーバー
                                                        count++;
                                                    }
                                                }
                                            }
                                        }
                                        // 通過後のポイントがあるかチェック
                                        if (p.isMTP || p.isTP)
                                        {
                                            // 前のポイントに空きがあるかチェック
                                            // 探す範囲は、通過ポイントの先の最初の PP まで。通過ポイント（TP/TPE/MTP/MTPE）が続くとき
                                            // （例：TP の通過区間の終わりのすぐ先に次の TP）も、全部を越えた先の PP まで見る。
                                            // 通過ポイントが一つなら、以前の point.nextPP.nextPP.nextPP.next と同じ
                                            var pass = points.Find(d => d.id == p.pointId);
                                            var after = pass.nextPP;
                                            for (var i = 0; (i < points.Count) && (after != null) &&
                                                 (after.isTP || after.isTPE || after.isMTP || after.isMTPE); i++)
                                            {
                                                after = after.nextPP;
                                            }
                                            var endPPId = (after ?? point.nextPP.nextPP.nextPP).next.id;
                                            StopPoint esp = null;
                                            var start = false;
                                            for (var e = p.next; e.pointId != endPPId; e = e.next)
                                            {
                                                if (!e.isTP && !e.isTPE && !e.isMTP && !e.isMTPE && (e.mover == null))
                                                {
                                                    // 次のポイントがあるので動作可能
                                                    count--;
                                                    if (count == 0)
                                                    {
                                                        esp = p;
                                                        break;
                                                    }
                                                    start = true;
                                                }
                                                else if (start)
                                                {
                                                    break;
                                                }
                                            }
                                            if (p.isMTP)
                                            {
                                                target = esp;
                                                break;
                                            }
                                            if (esp == null)
                                            {
                                                // 通過の先に空きが無いので、まだ通過ポイントへは入らない
                                                // （以前は p が null のまま次へ進み、NullReferenceException で毎フレーム止まっていた）
                                                break;
                                            }
                                            p = esp;
                                        }
                                        target = p;
                                    }
                                    else
                                    {
                                        if (!p.isTP && !p.isTPE && !p.isMTP && !p.isMTPE)
                                        {
                                            break;
                                        }
                                        else
                                        {
                                        }
                                    }
                                }
                                if (target != null)
                                {
                                    // 目標位置移動可能
                                    var np = points.Find(d => d.id == target.pointId);
                                    np.SetMover(sp, target);
                                    sp.mover = null;
                                }
                            }
                        }
                    }
                }
            }
            // ポイント出力更新
            if (!GlobalScript.isSystemRecorder)
            {
                foreach (var point in points)
                {
                    if ((point.type == PointType.PP) && (point.finTag != ""))
                    {
                        SetTagValue(point.finTag, ref tags[point.finTag].tag, point.isAllProcessed ? 1 : 0);
                    }
                }
            }
            // ムーバー位置更新
            foreach (var mover in movers)
            {
                mover.cycle = prvCycle + c;
                mover.pos = mover.RenewPosition() % totalLength;
                // 表示は最終データのみ
                if (c == difCycle)
                {
                    RenewMover(mover);
                }
            }
        }
        prvCycle = cycle;
        // ワークを運ぶ（ムーバーを動かした後）
        UpdateCarry();
    }

    /// <summary>
    /// PP の処理済みの組を、次の PP へまとめて移すために待たせるか。
    /// すぐ次のポイントが PP の時、処理済みで止まっているムーバーは、次の PP に全員分（次の PP の停止数まで）の空きができてから移る。
    /// （1 台ずつ空きへ移すと組が分かれ、処理済みの 1 台が残った PP は、次の組が着いても処理を始められなかった。
    ///   S1820 ﾈｰﾑﾗﾍﾞﾙ貼付→ﾈｰﾑﾗﾍﾞﾙ圧着：貼付は圧着の 1.4 秒を毎回待っていた。組のまま移ると、圧着の処理中に貼付が次の組を処理できる）
    /// あいだにバッファや TP がある時・処理中や移動中のムーバーがいる時は待たない（今までどおり 1 台ずつ）。
    /// KMXTool の計算（LinearSimulator）も同じにしている
    /// </summary>
    private static bool IsWaitingGroupMove(PointInfo point)
    {
        if ((point.type != PointType.PP) || (point.next == null) || (point.next == point) || (point.next.type != PointType.PP))
        {
            return false;
        }
        var count = 0;
        foreach (var sp in point.stopPoints)
        {
            if (sp.mover == null)
            {
                continue;
            }
            if (!sp.isReady || !sp.mover.motion.processed)
            {
                return false;
            }
            count++;
        }
        if (count == 0)
        {
            return false;
        }
        return point.next.restCount < Mathf.Min(count, point.next.stopPoints.Count);
    }

    /// <summary>
    /// 削除時
    /// </summary>
    protected override void OnDisable()
    {
        base.OnDisable();
        // 運んでいるワークを手放す（ムーバーが消えるため）
        ClearCarried();
        linearUnits.Remove(this);
        foreach (var mover in movers)
        {
            mover.Dispose();
            Destroy(mover.obj);
        }
    }

    /// <summary>
    /// ムーバーの位置を更新
    /// </summary>
    /// <param name="mover"></param>
    private void RenewMover(MoverInfo mover)
    {
        GetMoverPose(mover.pos, out Vector3 pos, out Quaternion rot);
        mover.obj.transform.SetPositionAndRotation(pos, rot);
    }

    /// <summary>
    /// モデル再構築
    /// ユニットのモデル=ムーバー、ループ=経路設定（種別「リニア」はリニアの種類ごとの名前でセグメントを探す）
    /// </summary>
    protected override void PreModelRestruct()
    {
        base.PreModelRestruct();

        // ワークを運ぶ：読み込み直しで台帳とムーバーの箱を作り直す。運ぶ設定のユニットだけ登録簿に入れる
        ClearCarried();
        carryBoxReady = false;
        carryBoxWarned = false;
        moverCarriers.Clear();
        nextCarryCaptureTime = 0f;
        linearUnits.RemoveAll(d => d == null);
        linearUnits.Remove(this);
        if ((linearSetting != null) && linearSetting.carry)
        {
            linearUnits.Add(this);
        }

        if ((linearSetting != null) && (linearSetting.pathElements != null) && (linearSetting.pathElements.Count > 0))
        {
            // リニアパス作成
            CreateLinearPathPoints();

            if (linearSetting.isShuttleMode)
            {
                isShuttleMode = true;
                // 経路の 0mm（原点の球）を合わせるオフセット（ポイント制御と同じ）
                moverOffsetPos = linearSetting.offset / 1000f;
                // シャトル制御：シャトル表の順にムーバーを作る（設定がおかしければ警告して作らない）
                if (CheckShuttleSetting())
                {
                    CreateShuttleMovers();
                }
                // 経路ライン・ポイントの位置の目安（Ctrl+Shift押下中のみ表示）
                CreateLinearPathLine();
                CreateShuttleMarkers();
                sw.Restart();
                return;
            }

            // ムーバー作成
            CreateMoverObject();

            // 経路ライン（Ctrl+Shift押下中のみ表示）。ムーバーの複製後に作る（元モデルの子にすると複製されるため）
            CreateLinearPathLine();

            // ポイント作成
            CreatePointInfo();

            // PP の位置（Ctrl+Shift押下中のみ表示）。経路ラインの子にするので、ラインと一緒に出し入れされる
            CreatePointMarkers();

            // 処理タイマー開始
            sw.Restart();
        }
        else if (linearSetting != null)
        {
            Debug.LogWarning($"リニア: {name} 経路が設定されていません（経路名\"{linearSetting.pathName}\"）");
        }
    }

    /// <summary>
    /// 種別「リニア」の経路要素で探すセグメント名（部分一致）
    /// </summary>
    protected override List<string> GetLinearSegmentNames()
    {
        if (linearSetting == null)
        {
            return null;
        }
        switch (linearSetting.type)
        {
            case "XTS":
                return new List<string> { "081434", "AT2050" };
            default:
                // SuperTrak/AcoposTrak は名前未定
                return new List<string>();
        }
    }

    #region ワークを運ぶ
    /// <summary>
    /// ムーバーが運んでいるワーク（台帳の 1 件）
    /// </summary>
    private class LinearWork
    {
        /// <summary>ワーク</summary>
        public GameObject obj;
        /// <summary>載っているムーバー</summary>
        public MoverInfo mover;
        /// <summary>載せる物（ヘッドがあればムーバーの複製の中のヘッド、無ければムーバー本体）</summary>
        public Transform carrier;
        /// <summary>載せる物からの位置（載せる物の姿勢基準・実寸 m）</summary>
        public Vector3 offPos;
        /// <summary>載せる物からの回転</summary>
        public Quaternion offRot;
        /// <summary>拾った時の親（変わったら、ほかの物が持っていったとみなして手放す）</summary>
        public Transform parent;
        /// <summary>物理（拾う間は止める）</summary>
        public Rigidbody rigi;
        /// <summary>拾う前の isKinematic（手放す時に戻す）</summary>
        public bool wasKinematic;
        /// <summary>拾う前の useGravity（手放す時に戻す）</summary>
        public bool wasGravity;
    }

    /// <summary>
    /// 拾う・手放すのログを出すか（調べる時だけ true にする）
    /// </summary>
    public static bool logCarry = false;

    /// <summary>
    /// ワークを運ぶ設定のリニアの登録簿（プールへ返すワークを台帳から消すため）
    /// </summary>
    private static readonly List<MotionLinear> linearUnits = new();

    /// <summary>
    /// 運んでいるワークの台帳
    /// </summary>
    private readonly List<LinearWork> carriedWorks = new();

    /// <summary>
    /// 拾う判定の間隔（秒。全ワーク×全ムーバーを見るため毎回はしない。バケットの捕捉と同じ）
    /// </summary>
    private const float CarryCaptureInterval = 0.1f;

    /// <summary>
    /// 次に拾う判定をする時刻
    /// </summary>
    private float nextCarryCaptureTime;

    /// <summary>
    /// 載せる物（ムーバーの元モデルの中での場所と形）。
    /// ヘッド（子ユニット）があればヘッドごとに 1 件、無ければムーバー本体の 1 件
    /// </summary>
    private class CarryTarget
    {
        /// <summary>表示名（ログ用）</summary>
        public string name = "";
        /// <summary>ムーバー（元モデル）から載せる物までの、子の番号の並び（空＝ムーバー本体）</summary>
        public int[] path = new int[0];
        /// <summary>載せる物の箱（載せる物の姿勢基準・実寸 m）</summary>
        public Vector3 boxMin;
        public Vector3 boxMax;

        /// <summary>箱の隅（i=0..7）</summary>
        public Vector3 Corner(int i)
        {
            return new Vector3((i & 1) == 0 ? boxMin.x : boxMax.x, (i & 2) == 0 ? boxMin.y : boxMax.y, (i & 4) == 0 ? boxMin.z : boxMax.z);
        }
    }

    /// <summary>
    /// 載せる物の一覧（元モデルから 1 回だけ求める）
    /// </summary>
    private readonly List<CarryTarget> carryTargets = new();

    /// <summary>
    /// ムーバーごとの載せる物の Transform（carryTargets と同じ順。複製の中を一度だけ引く）
    /// </summary>
    private readonly Dictionary<MoverInfo, Transform[]> moverCarriers = new();

    private bool carryBoxReady;
    private bool carryBoxWarned;

    /// <summary>
    /// ワークを運ぶ（毎フレーム、ムーバーを動かした後）：載っているワークをムーバーと一緒に動かし、間をあけて新しく載ったワークを拾う。
    /// 運ばない設定では何もしない
    /// </summary>
    private void UpdateCarry()
    {
        if ((linearSetting == null) || !linearSetting.carry)
        {
            return;
        }
        MoveCarriedWorks();
        if (Time.time >= nextCarryCaptureTime)
        {
            nextCarryCaptureTime = Time.time + CarryCaptureInterval;
            CaptureCarryWorks();
        }
    }

    /// <summary>
    /// 運んでいるワークをムーバーの所へ置く。
    /// ほかの機構が持っていった（所有者が変わった・親が変わった）・消えたワークは台帳から外す
    /// </summary>
    private void MoveCarriedWorks()
    {
        for (var i = carriedWorks.Count - 1; i >= 0; i--)
        {
            var cw = carriedWorks[i];
            if (cw.obj == null)
            {
                carriedWorks.RemoveAt(i);
                continue;
            }
            if (!WorkOwnership.IsOwner(cw.obj, this))
            {
                // ほかの機構（ロボットのアタッチ・バケットなど）が持っていった。物理はそちらが決めるので触らない
                LogCarry($"手放す（ほかの機構が持っていった）: {cw.obj.name} {MoverName(cw.mover)}");
                carriedWorks.RemoveAt(i);
                continue;
            }
            if (!cw.obj.activeInHierarchy)
            {
                LogCarry($"手放す（ワークが消えた）: {cw.obj.name} {MoverName(cw.mover)}");
                ReleaseCarried(cw);
                carriedWorks.RemoveAt(i);
                continue;
            }
            if (cw.obj.transform.parent != cw.parent)
            {
                // 所有者を名乗らずに親子付けで持っていく物（吸盤など）。物理は持っていった側が決めるので触らず、所有権だけ返す
                LogCarry($"手放す（親が変わった）: {cw.obj.name} {MoverName(cw.mover)}");
                WorkOwnership.Release(cw.obj, this);
                carriedWorks.RemoveAt(i);
                continue;
            }
            if ((cw.mover == null) || (cw.mover.obj == null) || (cw.carrier == null))
            {
                LogCarry($"手放す（ムーバーが無い）: {cw.obj.name}");
                ReleaseCarried(cw);
                carriedWorks.RemoveAt(i);
                continue;
            }
            // 載せる物の今の姿勢で置く（ヘッドが上下・回転すればワークも一緒に動く）
            var t = cw.carrier;
            cw.obj.transform.SetPositionAndRotation(t.position + t.rotation * cw.offPos, t.rotation * cw.offRot);
        }
    }

    /// <summary>
    /// 新しく載ったワークを拾う。
    /// 拾うのは、誰も持っていない・ほかのユニットの子でないワークで、
    /// 下面が載せる物（ヘッドがあればヘッド、無ければムーバー本体）の上面から拾う距離以内、
    /// かつ中心が載せる物の箱の上（流れ方向・横方向の範囲内）にあるもの。
    /// 当てはまる載せる物が 1 台のムーバーに複数あれば、上面が一番高い物に載せる
    /// </summary>
    private void CaptureCarryWorks()
    {
        if (movers.Count == 0)
        {
            return;
        }
        if (!EnsureCarryBox())
        {
            return;
        }
        var margin = Mathf.Max(0f, linearSetting.carryMargin) / 1000f;
        var up = Vector3.up;
        foreach (var w in MultiObjectFactoryScript.EnumerateActiveWorks())
        {
            if ((w == null) || !w.activeInHierarchy || WorkOwnership.IsOwned(w))
            {
                continue;
            }
            if (!IsFreeWorkParent(w.transform.parent))
            {
                continue;
            }
            if (!TryGetCarryWorkBounds(w, out var wb))
            {
                continue;
            }
            // ワークの下面（形の範囲の一番低い所）
            var bottom = wb.min.y;
            var workReach = wb.extents.magnitude + margin;
            foreach (var mover in movers)
            {
                if ((mover.obj == null) || !mover.obj.activeInHierarchy)
                {
                    continue;
                }
                // シャトル制御で位置をまだ受け取っていないムーバー（経路の 0mm に仮置き）は拾わない
                if (mover.isShuttle && !mover.shuttleHasValue)
                {
                    continue;
                }
                var carriers = GetMoverCarriers(mover);
                Transform best = null;
                var bestTop = float.MinValue;
                var bestGap = 0f;
                var bestName = "";
                for (var k = 0; k < carryTargets.Count; k++)
                {
                    var t = carriers[k];
                    if ((t == null) || !t.gameObject.activeInHierarchy)
                    {
                        continue;
                    }
                    var target = carryTargets[k];
                    var cp = t.position;
                    // 粗いふるい：載せる物の原点から箱の対角＋ワークの大きさ＋拾う距離より遠いワークは見ない
                    var sieve = Mathf.Max(target.boxMin.magnitude, target.boxMax.magnitude) + workReach;
                    if ((wb.center - cp).sqrMagnitude > sieve * sieve)
                    {
                        continue;
                    }
                    // 載せる物の上面（今の姿勢での箱の 8 隅の一番高い所）
                    var cr = t.rotation;
                    var top = float.MinValue;
                    for (var ci = 0; ci < 8; ci++)
                    {
                        top = Mathf.Max(top, (cp + cr * target.Corner(ci)).y);
                    }
                    var gap = bottom - top;
                    if ((Mathf.Abs(gap) > margin) || (top <= bestTop))
                    {
                        continue;
                    }
                    // ワークの中心が箱の上にあるか（上向きに一番近い箱の軸を除いた 2 軸＝流れ方向と横方向で見る）
                    var inv = Quaternion.Inverse(cr);
                    var lc = inv * (wb.center - cp);
                    var upL = inv * up;
                    var upAxis = (Mathf.Abs(upL.x) >= Mathf.Abs(upL.y)) && (Mathf.Abs(upL.x) >= Mathf.Abs(upL.z)) ? 0 : (Mathf.Abs(upL.y) >= Mathf.Abs(upL.z) ? 1 : 2);
                    var inside = true;
                    for (var a = 0; a < 3; a++)
                    {
                        if ((a != upAxis) && ((lc[a] < target.boxMin[a]) || (lc[a] > target.boxMax[a])))
                        {
                            inside = false;
                            break;
                        }
                    }
                    if (!inside)
                    {
                        continue;
                    }
                    best = t;
                    bestTop = top;
                    bestGap = gap;
                    bestName = target.name;
                }
                if (best != null)
                {
                    CaptureCarryWork(w, mover, best, bestName, bestGap * up);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// ムーバーの複製の中の、載せる物の Transform（carryTargets と同じ順。見つからない物は null）
    /// </summary>
    private Transform[] GetMoverCarriers(MoverInfo mover)
    {
        if (moverCarriers.TryGetValue(mover, out var list) && (list.Length == carryTargets.Count))
        {
            return list;
        }
        list = new Transform[carryTargets.Count];
        for (var k = 0; k < carryTargets.Count; k++)
        {
            Transform t = mover.obj.transform;
            foreach (var index in carryTargets[k].path)
            {
                if ((t == null) || (index >= t.childCount))
                {
                    t = null;
                    break;
                }
                t = t.GetChild(index);
            }
            list[k] = t;
            if (t == null)
            {
                Debug.LogWarning($"リニア: {name} {MoverName(mover)} の中に載せる物「{carryTargets[k].name}」が見つかりません");
            }
        }
        moverCarriers[mover] = list;
        return list;
    }

    /// <summary>
    /// ワークを拾う：物理を止め、下面を載せる物の上面に合わせ、載せる物からの位置と回転を覚えて所有者になる
    /// </summary>
    /// <param name="carrier">載せる物（ヘッドまたはムーバー本体）</param>
    /// <param name="carrierName">載せる物の名前（ログ用）</param>
    /// <param name="snap">下面を載せる物の上面へ合わせるために引く量（ワールド）</param>
    private void CaptureCarryWork(GameObject w, MoverInfo mover, Transform carrier, string carrierName, Vector3 snap)
    {
        // 落下中のワークを拾った時は落下を止める（バケットの捕捉と同じ）
        var fall = w.GetComponent<ConveyorFallScript>();
        if (fall != null)
        {
            Destroy(fall);
        }
        var rigi = w.GetComponentInChildren<Rigidbody>();
        var cw = new LinearWork
        {
            obj = w,
            mover = mover,
            carrier = carrier,
            parent = w.transform.parent,
            rigi = rigi,
            wasKinematic = (rigi != null) && rigi.isKinematic,
            wasGravity = (rigi == null) || rigi.useGravity,
        };
        if (rigi != null)
        {
            rigi.isKinematic = true;
            rigi.useGravity = false;
        }
        w.transform.position -= snap;
        var inv = Quaternion.Inverse(carrier.rotation);
        cw.offPos = inv * (w.transform.position - carrier.position);
        cw.offRot = inv * w.transform.rotation;
        carriedWorks.RemoveAll(d => (d.obj == null) || (d.obj == w));
        carriedWorks.Add(cw);
        WorkOwnership.Claim(w, this);
        LogCarry($"拾う: {w.name} {MoverName(mover)} {carrierName}（すき間={Vector3.Dot(snap, Vector3.up) * 1000f:F1}mm）");
    }

    /// <summary>
    /// 自分で手放す：物理を拾う前に戻し、所有権を返す（ほかの機構が持っている時は触らない）
    /// </summary>
    private void ReleaseCarried(LinearWork cw)
    {
        if ((cw.obj == null) || WorkOwnership.IsOwnedByOther(cw.obj, this))
        {
            return;
        }
        RestoreCarriedPhysics(cw);
        WorkOwnership.Release(cw.obj, this);
    }

    /// <summary>
    /// 物理を拾う前に戻す
    /// </summary>
    private static void RestoreCarriedPhysics(LinearWork cw)
    {
        if (cw.rigi != null)
        {
            cw.rigi.isKinematic = cw.wasKinematic;
            cw.rigi.useGravity = cw.wasGravity;
        }
    }

    /// <summary>
    /// 運んでいるワークを全部手放して台帳を空にする（読み込み直し・ユニットが無くなる時）
    /// </summary>
    private void ClearCarried()
    {
        foreach (var cw in carriedWorks)
        {
            ReleaseCarried(cw);
        }
        carriedWorks.Clear();
    }

    /// <summary>
    /// ワークを全リニアの台帳から消す（削除・プールへ返す時。AxisMotionBase.ForgetWorkStatic から呼ぶ）。
    /// プールで使い回すので、物理は拾う前に戻しておく（所有権は呼ぶ側で消す）
    /// </summary>
    public static void ForgetCarriedStatic(GameObject work)
    {
        if (work == null)
        {
            return;
        }
        foreach (var u in linearUnits)
        {
            if (u == null)
            {
                continue;
            }
            for (var i = u.carriedWorks.Count - 1; i >= 0; i--)
            {
                var cw = u.carriedWorks[i];
                if (cw.obj == work)
                {
                    u.LogCarry($"手放す（削除）: {work.name} {MoverName(cw.mover)}");
                    RestoreCarriedPhysics(cw);
                    u.carriedWorks.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>
    /// 拾ってよい置き場所か（親なし・ワークの生成先・固定位置の生成先だけ。
    /// ほかの物の子＝吸盤などが親子付けで持っているワークは拾わない）
    /// </summary>
    private static bool IsFreeWorkParent(Transform parent)
    {
        if (parent == null)
        {
            return true;
        }
        if (parent.GetComponent<MultiObjectFactoryScript>() != null)
        {
            return true;
        }
        return (parent.name == "ObjectFactory") || parent.name.StartsWith("FixedCreate_");
    }

    /// <summary>
    /// ワークの形の範囲（ワールド。レンダラが無ければ false）
    /// </summary>
    private bool TryGetCarryWorkBounds(GameObject w, out Bounds bounds)
    {
        bounds = default;
        var has = false;
        foreach (var rend in CachedRenderers(w))
        {
            if (rend == null)
            {
                continue;
            }
            if (!has)
            {
                bounds = rend.bounds;
                has = true;
            }
            else
            {
                bounds.Encapsulate(rend.bounds);
            }
        }
        return has;
    }

    /// <summary>
    /// 載せる物の一覧と箱を求める（1 回だけ。ムーバーの元モデルから）。
    /// ムーバーの元モデルの中にヘッド（子ユニット）があれば、ヘッドの動く物（子ユニットのモデル）ごとに 1 件。
    /// 無ければムーバー本体の 1 件。箱は載せる物の形（ほかの子ユニット・ワーク・生成先は除く）の 8 隅を、
    /// 載せる物の姿勢基準（実寸 m）にして囲む。複製したムーバーは同じ形・同じ並びなので、どのムーバーにも使える
    /// </summary>
    private bool EnsureCarryBox()
    {
        if (carryBoxReady)
        {
            return true;
        }
        if (carryBoxWarned || (moveObject == null))
        {
            return false;
        }
        carryTargets.Clear();
        moverCarriers.Clear();
        var root = moveObject.transform;
        // ヘッド（子ユニット）を探す：ユニットの子のうち、ユニットで、ムーバーの元モデルの下にある物
        if (unitSetting?.children != null)
        {
            foreach (var child in unitSetting.children)
            {
                if (!child.isUnit || (child.childObject == null) || !child.childObject.transform.IsChildOf(root) || (child.childObject.transform == root))
                {
                    continue;
                }
                // 動く物＝子ユニットのモデル（moveObject）。見つからなければ子ユニットの入れ物そのもの
                var headUnit = child.childObject.transform;
                var headMove = child.childObject.GetComponent<KssBaseScript>()?.unitSetting?.moveObject;
                var carrier = ((headMove != null) && headMove.transform.IsChildOf(headUnit)) ? headMove.transform : headUnit;
                AddCarryTarget(carrier, root, $"ヘッド「{child.name}」");
            }
        }
        if (carryTargets.Count == 0)
        {
            // ヘッドが無い：ムーバー本体
            AddCarryTarget(root, root, "本体");
        }
        if (carryTargets.Count == 0)
        {
            carryBoxWarned = true;
            Debug.LogWarning($"リニア: {name} ムーバーのモデルに形が無いため、ワークを拾えません");
            return false;
        }
        carryBoxReady = true;
        foreach (var target in carryTargets)
        {
            var size = (target.boxMax - target.boxMin) * 1000f;
            LogCarry($"載せる物 {target.name} の箱 {size.x:F0}×{size.y:F0}×{size.z:F0}mm 拾う距離={linearSetting.carryMargin:F1}mm");
        }
        return true;
    }

    /// <summary>
    /// 載せる物を 1 件足す（形が無ければ足さない）
    /// </summary>
    /// <param name="carrier">載せる物（元モデルの中）</param>
    /// <param name="root">ムーバーの元モデル</param>
    private void AddCarryTarget(Transform carrier, Transform root, string label)
    {
        var inv = Quaternion.Inverse(carrier.rotation);
        var min = Vector3.positiveInfinity;
        var max = Vector3.negativeInfinity;
        var has = false;
        var stack = new Stack<Transform>();
        stack.Push(carrier);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            // ほかの子ユニット（ユニットのスクリプトが付いた入れ物）・ワーク・ワークの生成先は載せる物の形に入れない
            if ((node != carrier) &&
                ((node.GetComponent<KssBaseScript>() != null) || (node.GetComponent<ObjectScript>() != null) || (node.name == "ObjectFactory")))
            {
                continue;
            }
            var mf = node.GetComponent<MeshFilter>();
            if ((mf != null) && (mf.sharedMesh != null))
            {
                var b = mf.sharedMesh.bounds;
                for (var ci = 0; ci < 8; ci++)
                {
                    var corner = b.center + Vector3.Scale(b.extents, new Vector3((ci & 1) == 0 ? -1f : 1f, (ci & 2) == 0 ? -1f : 1f, (ci & 4) == 0 ? -1f : 1f));
                    var local = inv * (mf.transform.TransformPoint(corner) - carrier.position);
                    min = Vector3.Min(min, local);
                    max = Vector3.Max(max, local);
                    has = true;
                }
            }
            for (var i = 0; i < node.childCount; i++)
            {
                stack.Push(node.GetChild(i));
            }
        }
        if (!has)
        {
            Debug.LogWarning($"リニア: {name} 載せる物 {label} に形が無いため、そこには載せません");
            return;
        }
        // ムーバーの元モデルから載せる物までの子の番号の並び（複製の中で同じ物を引くため）
        var path = new List<int>();
        for (var t = carrier; (t != null) && (t != root); t = t.parent)
        {
            path.Insert(0, t.GetSiblingIndex());
        }
        carryTargets.Add(new CarryTarget
        {
            name = label,
            path = path.ToArray(),
            boxMin = min,
            boxMax = max,
        });
    }

    /// <summary>
    /// ログに出すムーバーの名前
    /// </summary>
    private static string MoverName(MoverInfo mover)
    {
        if (mover == null)
        {
            return "";
        }
        return mover.isShuttle ? $"シャトル「{mover.shuttleName}」" : $"ムーバー{mover.id + 1}";
    }

    /// <summary>
    /// 拾う・手放すのログ（logCarry が true の時だけ）
    /// </summary>
    private void LogCarry(string message)
    {
        if (logCarry)
        {
            Debug.Log($"[Linear] {name} {message}");
        }
    }
    #endregion ワークを運ぶ

    #region シャトル制御
    /// <summary>
    /// シャトル制御の設定を検査する（ロード時に 1 回）。おかしければ警告して false（ムーバーを作らない）
    /// </summary>
    private bool CheckShuttleSetting()
    {
        var ok = true;
        if (linearSetting.posRate <= 0)
        {
            Debug.LogWarning($"リニア: {name} シャトル制御の単位系（posRate={linearSetting.posRate}）が正しくないため、ムーバーを作りません");
            ok = false;
        }
        if ((linearSetting.shuttles == null) || (linearSetting.shuttles.Count == 0))
        {
            Debug.LogWarning($"リニア: {name} シャトル制御のシャトルが 1 台もないため、ムーバーを作りません");
            ok = false;
        }
        if (totalLength <= 0f)
        {
            Debug.LogWarning($"リニア: {name} 経路の周長が 0 のため、シャトルのムーバーを作りません");
            ok = false;
        }
        if ((loopPathPoints == null) || (loopPathPoints.Count <= 4))
        {
            Debug.LogWarning($"リニア: {name} 経路が作成できないため、シャトルのムーバーを作りません");
            ok = false;
        }
        if (ok)
        {
            Debug.Log($"リニア: {name} シャトル制御 {linearSetting.shuttles.Count} 台 posRate={linearSetting.posRate} posDir={ShuttleDir}");
        }
        return ok;
    }

    /// <summary>
    /// 方向（1：正／-1：逆。それ以外は 1）
    /// </summary>
    private int ShuttleDir => linearSetting.posDir == -1 ? -1 : 1;

    /// <summary>
    /// シャトルのムーバーを作る（シャトル表の順に、ユニットのモデルを複製する）。
    /// 値を受け取るまでは経路の 0mm に表示しておく（隠すと、読み込みの後で付くクリック選択用の当たり判定が付かず、Ctrl+クリックできない）。
    /// 干渉は計算しないので、前後のつながりは持たない
    /// </summary>
    private void CreateShuttleMovers()
    {
        // ムーバーの元モデルを無効化
        moveObject.SetActive(false);
        foreach (var shuttle in linearSetting.shuttles)
        {
            var mover = new MoverInfo
            {
                id = movers.Count,
                // 親を指定して複製する（親なし複製だと祖先のスケールが失われる）
                obj = Instantiate(moveObject, moveObject.transform.parent),
                pointno = -1,
                pos = 0f,
                length = totalLength,
                isShuttle = true,
                shuttleName = string.IsNullOrEmpty(shuttle.name) ? $"SH{movers.Count + 1:00}" : shuttle.name,
                shuttleTag = (shuttle.tag ?? "").Trim(),
                shuttleStatus = MoverInfo.ShuttleStatus.NotReceived,
            };
            mover.obj.name = $"{moveObject.name}_{mover.shuttleName}";
            RenewMover(mover);
            mover.obj.SetActive(true);
            movers.Add(mover);
        }
        shuttleStartAt = Time.unscaledTime;
        shuttleTagRetryAt = 0f;
        shuttleTagWarned.Clear();
    }

    /// <summary>
    /// ポイントの位置の目安（Ctrl+Shift押下中のみ）。
    /// ポイントは処理に使わず、ポイント設定の位置に球と「ポイント名 位置mm」を出す（色はポイント制御と同じ）
    /// </summary>
    private void CreateShuttleMarkers()
    {
        var labels = new List<(Transform anchor, Func<string> text, UnityEngine.Color color)>();
        if ((pathLineObj != null) && (totalLength > 0f) && (linearSetting.points != null))
        {
            var orange = new UnityEngine.Color(1f, 0.55f, 0f);
            var mats = new Dictionary<UnityEngine.Color, Material>();
            // 直径はワールド実寸で約20mm（親のスケールを打ち消す）
            var ls = pathLineObj.transform.lossyScale;
            var size = new Vector3(
                0.02f / Mathf.Max(Mathf.Abs(ls.x), 1e-6f),
                0.02f / Mathf.Max(Mathf.Abs(ls.y), 1e-6f),
                0.02f / Mathf.Max(Mathf.Abs(ls.z), 1e-6f));
            foreach (var point in linearSetting.points)
            {
                if (string.IsNullOrWhiteSpace(point.name))
                {
                    continue;
                }
                var color = point.type == "PP" ? UnityEngine.Color.cyan
                          : point.type == "BUFF" ? UnityEngine.Color.green
                          : orange;
                if (!mats.TryGetValue(color, out var mat))
                {
                    mat = MakePathLineMaterial(color);
                    mats[color] = mat;
                }
                var target = (point.pos / 1000f) % totalLength;
                if (target < 0f)
                {
                    target += totalLength;
                }
                GetPositionOnLoop(target + moverOffsetPos, out var p, out _);
                var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                marker.name = $"PointMarker_{point.name}";
                Destroy(marker.GetComponent<Collider>());
                marker.transform.SetParent(pathLineObj.transform, false);
                marker.transform.localPosition = p;
                marker.transform.localScale = size;
                if (mat != null)
                {
                    marker.GetComponent<Renderer>().sharedMaterial = mat;
                }
                var text = $"{point.name}\n{target * 1000f:0.#}mm";
                labels.Add((marker.transform, () => text, color));
            }
        }
        // シャトルの名前・位置・状態は 3D に出さない（全台に付くと見にくい）。Ctrl+クリックで開くユニット情報の表で見る
        BacketPathOverlay.RegisterLabels(name, labels);
    }

    /// <summary>
    /// シャトルのムーバーを置く（毎フレーム）：状態を決め、受け取れていれば位置を計算して経路の上に置く。
    /// 補間はせず、最後に受け取った値で置く。KMX からは書き込まない
    /// </summary>
    private void UpdateShuttles()
    {
        if ((movers.Count == 0) || (totalLength <= 0f))
        {
            return;
        }
        // 見つからない位置タグは、間をあけて探し直す（通信が後からタグを登録することがある）
        var retry = Time.unscaledTime >= shuttleTagRetryAt;
        if (retry)
        {
            shuttleTagRetryAt = Time.unscaledTime + ShuttleTagRetrySec;
        }
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var mover in movers)
        {
            // ④ 状態
            if (mover.shuttleTagInfo == null)
            {
                if (retry && (mover.shuttleTag != ""))
                {
                    TagInfo info = null;
                    GetTagValue(mover.shuttleTag, ref info);
                    mover.shuttleTagInfo = info;
                }
                if (mover.shuttleTagInfo == null)
                {
                    mover.shuttleStatus = MoverInfo.ShuttleStatus.NoTag;
                    mover.shuttleHasValue = false;
                    if ((Time.unscaledTime - shuttleStartAt >= ShuttleTagWarnSec) && shuttleTagWarned.Add(mover.id))
                    {
                        Debug.LogWarning($"リニア: {name} シャトル「{mover.shuttleName}」の位置タグ「{mover.shuttleTag}」が見つかりません（機番 {unitSetting.mechId}）");
                    }
                    // 置き場所が分からないので 0mm のまま
                    continue;
                }
            }
            var received = IsShuttleTagReceived(mover.shuttleTagInfo, now);
            if (received)
            {
                mover.shuttleStatus = MoverInfo.ShuttleStatus.Receiving;
                mover.shuttleHasValue = true;
                // ⑤ 位置：値 ÷ posRate（m）× 方向。⑥ 周長で折り返す（負なら周長を足す）
                var info = mover.shuttleTagInfo;
                mover.shuttleValue = info.isFloat ? info.fValue : info.Value;
                var m = (float)(mover.shuttleValue / linearSetting.posRate * ShuttleDir) % totalLength;
                if (m < 0f)
                {
                    m += totalLength;
                }
                mover.pos = m;
            }
            else
            {
                // 受け取ったことがあれば通信断（最後の位置で表示）、無ければ未受信（表示しない）
                mover.shuttleStatus = mover.shuttleHasValue ? MoverInfo.ShuttleStatus.Disconnected : MoverInfo.ShuttleStatus.NotReceived;
            }
            if (received)
            {
                RenewMover(mover);
            }
        }
    }

    /// <summary>
    /// 位置タグの値を受け取れているか。
    /// 直接通信のタグは、接続していて、最後に受信できてから ShuttleRecvTimeoutSec 以内なら受け取れている。
    /// 内部デバイス・記録の再生・直接通信でないタグは、いつも受け取れている
    /// </summary>
    private static bool IsShuttleTagReceived(TagInfo info, long now)
    {
        if (GlobalScript.isSystemRecorder)
        {
            return true;
        }
        if (!(info.Owner is ComProtocolBase com))
        {
            return true;
        }
        if ((com == null) || !com.Connected || (com.lastRecvStartTs == 0))
        {
            return false;
        }
        var age = (now - com.lastRecvStartTs) / (double)System.Diagnostics.Stopwatch.Frequency;
        return age <= ShuttleRecvTimeoutSec;
    }
    #endregion シャトル制御

    #region リニアパス作成
    /// <summary>
    /// リニアループのポイント作成
    /// </summary>
    private void CreateLinearPathPoints()
    {
        loopPathPoints.Clear();
        loopPathArc.Clear();
        // 基準の座標系は先頭の種別「リニア」「セグメント」の登録モデル（旧形式ではユニットのモデル=軌道）。ループ面・原点・向きをこの座標系で決める
        var frameObj = linearSetting.pathElements.FirstOrDefault(d => IsSegmentType(d.type) && (d.gameObject != null))?.gameObject;
        var frame = frameObj != null ? frameObj.transform : moveObject.transform;
        // 経路の形はバケットと共通の外形ラップで作る（逆回りは下で原点・向きと一緒に扱う）
        CreatePathPointsFromElements(linearSetting.pathElements, false, frame);
        if (loopPathPoints.Count < 4)
        {
            Debug.LogWarning($"リニア経路: {name} 経路点数が不足しています（{loopPathPoints.Count}点）");
            loopPathPoints.Clear();
            loopPathArc.Clear();
            return;
        }
        // 閉ループの末尾（先頭と同じ点）を外して扱う
        var pts = loopPathPoints.Take(loopPathPoints.Count - 1).ToList();
        // 区間の種類（arcs[i]=pts[i]→pts[i+1]、末尾は閉じる区間）。点列と同じ並べ替えをする
        var arcs = (loopPathArc.Count == pts.Count) ? new List<bool>(loopPathArc) : null;

        // 原点位置と向きは従来の定義に合わせる
        var fp = pts.Select(v => frame.InverseTransformPoint(moveObject.transform.TransformPoint(v))).ToList();
        var ext = new float[3];
        for (var k = 0; k < 3; k++)
        {
            ext[k] = fp.Max(v => v[k]) - fp.Min(v => v[k]);
        }
        // 奥行=広がり最小、流れ=最大、高さ=残り
        var dirD = ext.ToList().IndexOf(ext.Min());
        var dirL = ext.ToList().IndexOf(ext.Max());
        if (dirL == dirD)
        {
            dirL = (dirD + 1) % 3;
        }
        var dirH = 3 - dirL - dirD;
        var ls = fp.Select(v => v[dirL]).ToList();
        var hs = fp.Select(v => v[dirH]).ToList();
        var cl = (ls.Max() + ls.Min()) / 2f;

        // 向き：流れ-高さ面で時計回りが正転、動作反転で反時計回り（経路設定の逆回りでさらに反転）
        var area = 0f;
        for (var i = 0; i < pts.Count; i++)
        {
            var j = (i + 1) % pts.Count;
            area += ls[i] * hs[j] - ls[j] * hs[i];
        }
        var wantCcw = linearSetting.rvs ^ linearSetting.pathReverse;
        if ((area > 0f) != wantCcw)
        {
            pts.Reverse();
            if (arcs != null)
            {
                // 反転後の区間 i は元の区間 m-2-i（閉じる区間 m-1 はそのまま）
                var m = arcs.Count;
                arcs = Enumerable.Range(0, m).Select(i => i < m - 1 ? arcs[m - 2 - i] : arcs[m - 1]).ToList();
            }
            ls.Reverse();
            hs.Reverse();
        }

        // 原点：四隅（流れ方向の－側/＋側それぞれで高さ最大/最小の点）から選ぶ
        //   0=－側の上 1=＋側の上 2=＋側の下 3=－側の下
        // 高さが同じ点が複数あるときは流れ方向の中央に近い方（直線部の端）を採る
        int PickCorner(bool plusSide, bool top)
        {
            var best = -1;
            for (var i = 0; i < pts.Count; i++)
            {
                if (plusSide ? (ls[i] <= cl) : (ls[i] >= cl))
                {
                    continue;
                }
                if (best < 0)
                {
                    best = i;
                    continue;
                }
                var d = top ? (hs[i] - hs[best]) : (hs[best] - hs[i]);
                if ((d > 1e-5f) || ((Mathf.Abs(d) <= 1e-5f) && (Mathf.Abs(ls[i] - cl) < Mathf.Abs(ls[best] - cl))))
                {
                    best = i;
                }
            }
            return best < 0 ? 0 : best;
        }
        var org = Mathf.Clamp(linearSetting.org, 0, 3);
        var start = org == 0 ? PickCorner(false, true) :
                    org == 1 ? PickCorner(true, true) :
                    org == 2 ? PickCorner(true, false) : PickCorner(false, false);
        pts = pts.Skip(start).Concat(pts.Take(start)).ToList();
        if (arcs != null)
        {
            arcs = arcs.Skip(start).Concat(arcs.Take(start)).ToList();
        }
        pts.Add(pts[0]);
        loopPathPoints = pts;
        loopPathArc = arcs ?? new List<bool>();

        // 経路長・スケール・周長
        pathLength = 0f;
        for (var i = 0; i < loopPathPoints.Count - 1; i++)
        {
            pathLength += Vector3.Distance(loopPathPoints[i], loopPathPoints[i + 1]);
        }
        linearScale = moveObject.transform.lossyScale.x;
        if (linearScale < 1e-9f)
        {
            linearScale = 1f;
        }
        totalLength = linearSetting.loopLength > 0f ? linearSetting.loopLength / 1000f : pathLength * linearScale;
        // カーブ吸収：直線はそのまま、周長との差をカーブ区間だけで吸収する換算表（作れなければ均等配分）
        linearScaler = null;
        if (linearSetting.loopScaling && linearSetting.loopCurveScaling && (linearSetting.loopLength > 0f))
        {
            linearScaler = LoopScaler.Build(loopPathPoints, loopPathArc, totalLength / linearScale, name, linearScale);
        }

        // ループ面の法線（Newell法）
        var normal = Vector3.zero;
        for (var i = 0; i < loopPathPoints.Count - 1; i++)
        {
            normal += Vector3.Cross(loopPathPoints[i], loopPathPoints[i + 1]);
        }
        loopNormal = normal.sqrMagnitude > 1e-12f ? normal.normalized : Vector3.up;

        // 設計位置（moveObjectローカル原点）に最も近い経路上の点を基準にする
        var accumulated = 0f;
        var bestDistance = float.MaxValue;
        var bestOffset = 0f;
        for (var i = 0; i < loopPathPoints.Count - 1; i++)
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
        GetLinearPositionOnPath(bestOffset, out moverBasePos, out moverBaseDir);

        Debug.Log($"リニア経路: {name} 経路点={loopPathPoints.Count} 経路長={pathLength * linearScale * 1000f:F1}mm " +
                  $"周長={totalLength * 1000f:F1}mm スケーリング={(!linearSetting.loopScaling ? "なし" : (linearScaler != null ? "カーブ吸収" : "均等"))} 原点={org} 反転={linearSetting.rvs} " +
                  $"設計位置と経路の距離={Mathf.Sqrt(bestDistance) * linearScale * 1000f:F1}mm");
    }
    #endregion リニアパス作成

    #region ムーバー作成
    /// <summary>
    /// ムーバーオブジェクト作成（ユニットのモデルを複製する。子ユニットは共通処理でモデルの下へ移っているので一緒に複製される）
    /// </summary>
    private void CreateMoverObject()
    {
        // ムーバーの元モデルを無効化
        moveObject.SetActive(false);
        if (loopPathPoints.Count > 4)
        {
            moverPitch = linearSetting.pitch / 1000f;
            moverOffsetPos = linearSetting.offset / 1000f;
            // 初期位置（init）の先頭から後ろへピッチずつ並べる。init はムーバーが最初に並ぶバッファなので、最初からそこに置く。
            // （0mm から並べていた時は、init を 0mm より後ろ（例 -40 → 12960mm）にすると、前にしか進めないので 1 周回って init へ行っていた）
            var initPos = InitPosition();
            for (var i = 0; i < linearSetting.count; i++)
            {
                var mover = new MoverInfo
                {
                    id = i,
                    // 親を指定して複製する（親なし複製だと祖先のスケールが失われる）
                    obj = Instantiate(moveObject, moveObject.transform.parent),
                    pointno = -1,
                    pos = (totalLength + (initPos - moverPitch * i)) % totalLength,
                    size = moverPitch,
                    length = totalLength
                };
                if (linearSetting.stat && linearSetting.statPos.Count >= 3)
                {
                    mover.CreateStatus(new Vector3(linearSetting.statPos[0] / 1000f, linearSetting.statPos[1] / 1000f, linearSetting.statPos[2] / 1000f));
                }
                RenewMover(mover);
                mover.obj.SetActive(true);
                movers.Add(mover);
            }
            // ポインタセット
            for (var i = 0; i < movers.Count; i++)
            {
                if (i == 0)
                {
                    movers[i].prv = movers[movers.Count - 1];
                }
                else
                {
                    movers[i].prv = movers[i - 1];
                }
                if (i == movers.Count - 1)
                {
                    movers[i].next = movers[0];
                }
                else
                {
                    movers[i].next = movers[i + 1];
                }
            }
        }
        else
        {
            Debug.LogWarning($"リニア: {name} 経路が作成できないためムーバーを生成しません");
        }
    }

    /// <summary>
    /// 経路確認ライン（バケットと同じくCtrl+Shift押下中のみ表示）
    /// 黄=経路、マゼンタの球=原点（位置0）。画面左上に幾何周長と周長設定の差も出す
    /// </summary>
    private void CreateLinearPathLine()
    {
        if (pathLineObj != null)
        {
            Destroy(pathLineObj);
            pathLineObj = null;
        }
        if ((loopPathPoints == null) || (loopPathPoints.Count < 2))
        {
            return;
        }
        pathLineObj = new GameObject($"LinearPathLine_{name}");
        // moveObject（ムーバーの元モデル）は無効化されているため、その親にぶら下げて同じローカル変換を複製する
        // （経路点は moveObject ローカルのまま使える）
        pathLineObj.transform.SetParent(moveObject.transform.parent, false);
        pathLineObj.transform.localPosition = moveObject.transform.localPosition;
        pathLineObj.transform.localRotation = moveObject.transform.localRotation;
        pathLineObj.transform.localScale = moveObject.transform.localScale;
        var lr = pathLineObj.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.loop = false;   // 経路点は終端に始点を追加済み（閉ループ）
        lr.numCornerVertices = 0;
        lr.numCapVertices = 0;
        // 幅はワールド単位：実寸約2mm
        lr.widthMultiplier = 0.002f;
        var mat = MakePathLineMaterial(UnityEngine.Color.yellow);
        if (mat != null)
        {
            lr.sharedMaterial = mat;
            lr.startColor = UnityEngine.Color.yellow;
            lr.endColor = UnityEngine.Color.yellow;
        }
        lr.positionCount = loopPathPoints.Count;
        lr.SetPositions(loopPathPoints.ToArray());
        // 原点（位置0＝初期オフセット・開始オフセット込みの経路上の点）
        GetPositionOnLoop(moverOffsetPos, out var op, out _);
        var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        marker.name = "OriginMarker";
        Destroy(marker.GetComponent<Collider>());
        marker.transform.SetParent(pathLineObj.transform, false);
        marker.transform.localPosition = op;
        // 直径はワールド実寸で約30mm（親のスケールを打ち消す）
        var ls = pathLineObj.transform.lossyScale;
        marker.transform.localScale = new Vector3(
            0.03f / Mathf.Max(Mathf.Abs(ls.x), 1e-6f),
            0.03f / Mathf.Max(Mathf.Abs(ls.y), 1e-6f),
            0.03f / Mathf.Max(Mathf.Abs(ls.z), 1e-6f));
        var omat = MakePathLineMaterial(UnityEngine.Color.magenta);
        if (omat != null)
        {
            marker.GetComponent<Renderer>().sharedMaterial = omat;
        }
        pathLineObj.SetActive(false);
        BacketPathOverlay.RegisterLine(name, pathLineObj);
        // 周長オーバーレイ（幾何周長と周長設定の差。オフセット調整の目安）
        BacketPathOverlay.Register(name, linearSetting.pathName, pathLength * linearScale * 1000f, linearSetting.loopLength);
    }

    /// <summary>
    /// 名前の入ったポイントの位置の確認表示（Ctrl+Shift押下中のみ）：球と「ポイント名 位置mm」の文字。
    /// 色は種類別：PP=水色、BUFF=緑、TP/MTP=オレンジ（文字も同じ色）。
    /// PP は停止数が複数なら、ピッチで並ぶ停止位置ごとに出す（名前の後ろに -1, -2 …）。
    /// BUFF は全ムーバー分の停止位置があり得るので、先頭の位置だけ出して台数を添える。
    /// PP が処理中のときは、文字の上に「処理中 経過 / 処理時間 s」を出す（ポイント単位なので先頭の停止位置にだけ）。
    /// 出さない物：名前が空、自動で足した init（設定に無い物）、通過区間の終わり（TPE/MTPE。設定の 1 行ではない）。
    /// 球は経路ライン上（ムーバーが止まるときの経路上の基準点）。経路ラインの子なので表示の切替もラインと同じ
    /// </summary>
    private void CreatePointMarkers()
    {
        var labels = new List<(Transform anchor, Func<string> text, UnityEngine.Color color)>();
        if (pathLineObj != null)
        {
            var orange = new UnityEngine.Color(1f, 0.55f, 0f);
            var mats = new Dictionary<UnityEngine.Color, Material>();
            // 直径はワールド実寸で約20mm（親のスケールを打ち消す）
            var ls = pathLineObj.transform.lossyScale;
            var size = new Vector3(
                0.02f / Mathf.Max(Mathf.Abs(ls.x), 1e-6f),
                0.02f / Mathf.Max(Mathf.Abs(ls.y), 1e-6f),
                0.02f / Mathf.Max(Mathf.Abs(ls.z), 1e-6f));
            var named = new HashSet<string>(linearSetting.points.Select(d => d.name ?? ""));
            foreach (var point in points)
            {
                if (string.IsNullOrWhiteSpace(point.name) || !named.Contains(point.name) ||
                    (point.type == PointType.TPE) || (point.type == PointType.MTPE) || (point.stopPoints.Count == 0))
                {
                    continue;
                }
                var color = point.type == PointType.PP ? UnityEngine.Color.cyan
                          : point.type == PointType.BUFF ? UnityEngine.Color.green
                          : orange;
                if (!mats.TryGetValue(color, out var mat))
                {
                    mat = MakePathLineMaterial(color);
                    mats[color] = mat;
                }
                var isBuff = point.type == PointType.BUFF;
                var count = isBuff ? 1 : point.stopPoints.Count;
                for (var j = 0; j < count; j++)
                {
                    var target = point.stopPoints[j].target;
                    // ムーバーの配置（GetMoverPose）と同じく、開始オフセットを足して経路上の点を出す
                    GetPositionOnLoop(target + moverOffsetPos, out var p, out _);
                    var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    marker.name = $"PointMarker_{point.name}_{j + 1}";
                    Destroy(marker.GetComponent<Collider>());
                    marker.transform.SetParent(pathLineObj.transform, false);
                    marker.transform.localPosition = p;
                    marker.transform.localScale = size;
                    if (mat != null)
                    {
                        marker.GetComponent<Renderer>().sharedMaterial = mat;
                    }
                    var label = isBuff
                        ? (point.stopPoints.Count > 1 ? $"{point.name}（{point.stopPoints.Count}台）" : point.name)
                        : (count > 1 ? $"{point.name}-{j + 1}" : point.name);
                    var text = $"{label}\n{target * 1000f:0.#}mm";
                    if ((point.type == PointType.PP) && (j == 0))
                    {
                        // 名前の上に経過時間 / 処理時間（秒）を常に出す（RenewProcess と同じ数え方）。処理していない時は「--- / 2.0s」。
                        // 行数を変えないので、処理の始め・終わりで文字が上下に動かない。
                        // 処理時間はポイント単位で一括なので、先頭の停止位置（-1）にだけ出す
                        var pp = point;
                        var total = $"{pp.processTime / 1000f:0.0}s";
                        // 補給のある PP は、残りの回数と補給中の経過も出す（行数は同じ）
                        string Refill() => pp.refillCount <= 0 ? "" : $"・残り {Math.Max(0, pp.refillRest)}";
                        labels.Add((marker.transform, () => pp.isRefilling && !pp.isProcess
                            ? $"補給中 {Mathf.Clamp(pp.cycle - (pp.refillUntil - pp.refillTime), 0, pp.refillTime) / 1000f:0.0} / {pp.refillTime / 1000f:0.0}s\n{text}"
                            : pp.isProcess
                            ? $"処理中 {Mathf.Clamp(pp.cycle - pp.lapsOffset, 0, pp.processTime) / 1000f:0.0} / {total}{Refill()}\n{text}"
                            : $"--- / {total}{Refill()}\n{text}", color));
                    }
                    else
                    {
                        labels.Add((marker.transform, () => text, color));
                    }
                }
            }
        }
        BacketPathOverlay.RegisterLabels(name, labels);
    }
    #endregion ムーバー作成

    #region ポイント作成
    /// <summary>
    /// 初期位置（init）の位置（m。0～全周の手前）。init が無ければ 0（CreatePointInfo が 0mm に足すのと同じ）
    /// </summary>
    private float InitPosition()
    {
        var init = linearSetting.points.Find(d => d.name == "init");
        if ((init == null) || (totalLength <= 0f))
        {
            return 0f;
        }
        var pos = (init.pos / 1000f) % totalLength;
        return pos < 0f ? pos + totalLength : pos;
    }

    /// <summary>
    /// ポイント作成
    /// </summary>
    private void CreatePointInfo()
    {
        // 位置がマイナスなら全周を足した位置にする（位置の順に並べるので、マイナスのままだと先頭に来てしまう）
        foreach (var p in linearSetting.points)
        {
            while ((totalLength > 0f) && (p.pos < 0f))
            {
                p.pos += totalLength * 1000f;
            }
        }
        var points = linearSetting.points.OrderBy(d => d.pos).ToList();
        var init = points.Find(d => d.name == "init");
        if (init == null)
        {
            init = new LinearSetting.PointInfo
            {
                name = "init",
                pos = 0,
                count = 0,
                type = "BUFF",
            };
            points.Add(init);
            points = points.OrderBy(d => d.pos).ToList();
        }
        else
        {
            init.count = 0;
            init.type = "BUFF";
        }
        for (var i = 0; i < points.Count; i++)
        {
            var spd = linearSetting.spds.Count > points[i].spd ? linearSetting.spds[points[i].spd] : new LinearSetting.SpdInfo();
            var point = new PointInfo
            {
                name = points[i].name,
                id = this.points.Count,
                pos = points[i].pos / 1000f,
                totalLength = totalLength,
                // タグ未設定はnullで来ることがある（自動生成したinit等）。以降の判定は空文字前提なのでそろえる
                actTag = points[i].tagAct ?? "",
                processTag = points[i].tagProcess ?? "",
                finTag = points[i].tagFin ?? "",
                type = points[i].type == "PP" ? PointType.PP : 
                       points[i].type == "BUFF" ? PointType.BUFF : 
                       points[i].type == "TP" ? PointType.TP : PointType.MTP,
                processTime = points[i].wait,
                // 補給は処理開始タグが無い PP だけ（I/O で動かす時は相手の機器が決める）。始めは補給済み
                refillCount = (points[i].type == "PP") && string.IsNullOrEmpty(points[i].tagProcess) ? Math.Max(0, points[i].refillCount) : 0,
                refillTime = Math.Max(0, points[i].refillTime),
                refillRest = (points[i].type == "PP") && string.IsNullOrEmpty(points[i].tagProcess) ? Math.Max(0, points[i].refillCount) : 0,
                spdInfo = new SpeedInfo
                {
                    vm = spd.vm / 1000f,
                    vf = spd.vf / 1000f,
                    ve = spd.ve / 1000f,
                    acl = spd.acl * 9.8f,
                    dcl = spd.dcl * 9.8f,
                    jerkA = spd.jerkA,
                    jerkD = spd.jerkD,
                }
            };
            // タグ作成
            if (point.actTag != "")
            {
                if (!tags.ContainsKey(point.actTag))
                {
                    tags.Add(point.actTag, new TagStatus());
                }
            }
            if (point.processTag != "")
            {
                if (!tags.ContainsKey(point.processTag))
                {
                    tags.Add(point.processTag, new TagStatus());
                }
            }
            if (point.finTag != "")
            {
                if (!tags.ContainsKey(point.finTag))
                {
                    tags.Add(point.finTag, new TagStatus());
                }
            }
            if (init == points[i])
            {
                // 初期位置
                point.isInit = true;
                point.type = PointType.BUFF;
            }
            // ポイント数
            var count = points[i].count;
            if ((point.type == PointType.BUFF) && (count == 0))
            {
                // 全ムーバー停止出来るように
                count = linearSetting.count;
            }
            else if (point.type == PointType.MTP)
            {
                // 複数通過なら1
                count = 1;
            }
            // このポイントの整列ピッチ：PPのみ points[i].pitch(mm) が全体ピッチより大きければ採用（BUFF等は従来どおり moverPitch）
            var alignPitch = (point.type == PointType.PP)
                ? Mathf.Max(moverPitch, points[i].pitch / 1000f)
                : moverPitch;
            for (var j = 0; j < count; j++)
            {
                var pos = point.type == PointType.TP ? point.pos : (totalLength + (point.pos - alignPitch * j)) % totalLength;
                point.stopPoints.Add(new StopPoint
                {
                    pointId = this.points.Count,
                    stopId = j,
                    isPP = point.type == PointType.PP,
                    isTP = point.type == PointType.TP,
                    isMTP = point.type == PointType.MTP,
                    target = pos
                });
            }
            this.points.Add(point);
            // ポイントタイプ別処理
            if ((point.type == PointType.TP) || (point.type == PointType.MTP))
            {
                // 通過区間はその速度設定の終速（ve）で進む。0 だと通過ポイントで止まったまま進まない
                if (spd.ve <= 0f)
                {
                    Debug.LogWarning($"リニア: {name} 通過ポイント「{points[i].name}」の速度（速度{points[i].spd + 1}）の終速が 0 です。" +
                                     "通過区間は終速で進むので、通過ポイントから先へ進みません。通過する速さを終速に入れた速度を選んでください");
                }
                // 通過ポイントならポイント到着後の終了ポイント作成
                point = new PointInfo
                {
                    id = this.points.Count,
                    name = points[i].name + "(通過区間)",
                    pos = points[i].pos / 1000f + points[i].wait / 1000f,
                    totalLength = totalLength,
                    actTag = points[i].tagAct ?? "",
                    finTag = points[i].tagFin ?? "",
                    type = point.type == PointType.TP ? PointType.TPE : PointType.MTPE,
                    spdInfo = new SpeedInfo
                    {
                        vm = spd.ve / 1000f,
                        vf = spd.ve / 1000f,
                        ve = spd.ve / 1000f,
                        acl = spd.acl * 9.8f,
                        dcl = spd.dcl * 9.8f,
                        jerkA = spd.jerkA,
                        jerkD = spd.jerkD,
                    }
                };
                // 複数通過ポイントなら1固定
                for (var j = 0; j < count; j++)
                {
                    var pos = point.pos;
                    point.stopPoints.Add(new StopPoint
                    {
                        pointId = this.points.Count,
                        stopId = j,
                        isTPE = point.type == PointType.TPE,
                        isMTPE = point.type == PointType.MTPE,
                        target = pos
                    });
                }
                this.points.Add(point);
            }
        }

        // ポインタセット
        StopPoint sp = null;
        StopPoint spf = null;
        for (var i = 0; i < this.points.Count; i++)
        {
            foreach (var p in Enumerable.Reverse(this.points[i].stopPoints))
            {
                if (sp != null)
                {
                    sp.next = p;
                }
                else
                {
                    spf = p;
                }
                sp = p;
            }
            if (i == 0)
            {
                this.points[i].prv = this.points[this.points.Count - 1];
            }
            else
            {
                this.points[i].prv = this.points[i - 1];
            }
            if (i == this.points.Count - 1)
            {
                sp.next = spf;
                this.points[i].next = this.points[0];
            }
            else
            {
                this.points[i].next = this.points[i + 1];
            }
        }
        foreach(var point in this.points)
        {
            var p = point.next;
            for (var i = 0; i < this.points.Count; i++, p = p.next)
            {
                if (point.isMTPE)
                {
                    if ((p.type == PointType.PP) ||
                        (p.type == PointType.TP))
                    {
                        point.nextPP = p;
                        break;
                    }
                }
                else
                {
                    if ((p.type == PointType.PP) ||
                        (p.type == PointType.TP) ||
                        (p.type == PointType.TPE) ||
                        (p.type == PointType.MTP) ||
                        (p.type == PointType.MTPE))
                    {
                        point.nextPP = p;
                        break;
                    }
                }
            }
        }
        // 初期位置設定
        var initPoint = this.points.Find(d => d.isInit);
        if (movers.Count > 0)
        {
            var mover = movers[0];
            do
            {
                initPoint.SetMover(mover);
                mover = mover.next;
            } while (!mover.isHead);
        }
    }
    #endregion ポイント作成

    #region 位置算出
    /// <summary>
    /// ムーバーの姿勢（ワールド）
    /// 設計位置での「経路上の基準点→モデル原点」の関係を、経路の向きに合わせて回して保つ
    /// </summary>
    /// <param name="distance">周長基準の位置(m)</param>
    private void GetMoverPose(float distance, out Vector3 pos, out Quaternion rot)
    {
        GetPositionOnLoop(distance + moverOffsetPos, out Vector3 p, out Vector3 dir);
        var delta = (dir != Vector3.zero)
            ? Quaternion.AngleAxis(Vector3.SignedAngle(moverBaseDir, dir, loopNormal), loopNormal)
            : Quaternion.identity;
        pos = moveObject.transform.TransformPoint(p - delta * moverBasePos);
        rot = moveObject.transform.rotation * delta;
    }

    /// <summary>
    /// ループ上のポイント取得
    /// スケーリングON：周長と経路長の差を経路上に均等配分する（周長基準の位置→経路距離を比例換算）
    /// スケーリングOFF：周長基準の位置をそのまま経路距離として使う
    /// </summary>
    /// <param name="distance">周長基準の位置(m)</param>
    private void GetPositionOnLoop(float distance, out Vector3 pos, out Vector3 dir)
    {
        float geom;
        if (linearSetting.loopScaling && (totalLength > 1e-9f))
        {
            geom = linearScaler != null ? linearScaler.ToGeom(distance / linearScale) : distance / totalLength * pathLength;
        }
        else
        {
            geom = distance / linearScale;
        }
        // 経路の開始位置オフセット（この経路を参照する全ユニットに効く）
        geom += linearSetting.pathStartOffset / linearScale;
        if (pathLength > 1e-9f)
        {
            geom %= pathLength;
            if (geom < 0f)
            {
                geom += pathLength;
            }
        }
        GetLinearPositionOnPath(geom, out pos, out dir);
    }

    /// <summary>
    /// パス上のポイント取得（moveObjectローカル）
    /// </summary>
    /// <param name="distance">経路距離（moveObjectローカル単位）</param>
    /// <param name="pos">位置</param>
    /// <param name="dir">進行方向</param>
    private void GetLinearPositionOnPath(float distance, out Vector3 pos, out Vector3 dir)
    {
        var accumulated = 0f;
        for (var i = 0; i < loopPathPoints.Count - 1; i++)
        {
            var segLen = Vector3.Distance(loopPathPoints[i], loopPathPoints[i + 1]);
            if ((segLen > 1e-9f) && (accumulated + segLen >= distance))
            {
                var t = (distance - accumulated) / segLen;
                pos = Vector3.Lerp(loopPathPoints[i], loopPathPoints[i + 1], t);
                dir = (loopPathPoints[i + 1] - loopPathPoints[i]).normalized;
                return;
            }
            accumulated += segLen;
        }
        // パスの終端
        pos = loopPathPoints[loopPathPoints.Count - 1];
        dir = (loopPathPoints[loopPathPoints.Count - 1] - loopPathPoints[loopPathPoints.Count - 2]).normalized;
    }
    #endregion 位置算出

    #region 速度カーブ作成
    /// <summary>
    /// 速度カーブ作成
    /// </summary>
    /// <param name="distance"></param>
    /// <param name="startVel"></param>
    /// <param name="endVel"></param>
    /// <param name="maxVel"></param>
    /// <param name="maxAccel"></param>
    /// <param name="maxDecel"></param>
    /// <returns></returns>
    public static List<MotionPoint> GenerateProfile(
        float distance,
        float startVel,
        float endVel,
        float maxVel,
        float maxAccel,
        float maxDecel,
        ref int tmAcl,
        ref int tmEven
    )
    {
        var table = new List<MotionPoint>();

        // 加速フェーズ時間・距離
        float t_accel = (maxVel - startVel) / maxAccel;
        float d_accel = (startVel + maxVel) * t_accel * 0.5f;

        // 減速フェーズ時間・距離
        float t_decel = (maxVel - endVel) / maxDecel;
        float d_decel = (maxVel + endVel) * t_decel * 0.5f;

        // 最大速度に達しない場合の補正
        if (d_accel + d_decel > distance)
        {
            // 加速・減速が異なる場合の到達可能最大速度
            // v^2 = startVel^2 + 2*a*d_a = endVel^2 + 2*d*d_d
            // d_a + d_d = distance を連立して解く
            maxVel = Mathf.Sqrt(
                (2f * maxAccel * maxDecel * distance + maxDecel * startVel * startVel + maxAccel * endVel * endVel)
                / (maxAccel + maxDecel)
            );
            t_accel = (maxVel - startVel) / maxAccel;
            d_accel = (startVel + maxVel) * t_accel * 0.5f;
            t_decel = (maxVel - endVel) / maxDecel;
            d_decel = (maxVel + endVel) * t_decel * 0.5f;
        }

        // 定速フェーズ
        float d_const = distance - d_accel - d_decel;
        float t_const = d_const / maxVel;

        // フェーズ境界時間
        float T1 = t_accel;
        float T2 = T1 + t_const;
        float T3 = T2 + t_decel;

        int totalMs = Mathf.CeilToInt(T3 * 1000f);

        for (int ms = 0; ms <= totalMs; ms++)
        {
            float t = ms * 0.001f;
            float pos, vel, acc;

            if (t <= T1) // 加速フェーズ
            {
                float dt = t;
                acc = maxAccel;
                vel = startVel + maxAccel * dt;
                pos = startVel * dt + 0.5f * maxAccel * dt * dt;
            }
            else if (t <= T2) // 定速フェーズ
            {
                float dt = t - T1;
                acc = 0f;
                vel = maxVel;
                pos = d_accel + maxVel * dt;
            }
            else // 減速フェーズ
            {
                float dt = t - T2;
                acc = -maxDecel;
                vel = maxVel - maxDecel * dt;
                pos = d_accel + d_const + maxVel * dt - 0.5f * maxDecel * dt * dt;
            }
            table.Add(new MotionPoint
            {
                time = ms,
                position = pos,
                velocity = vel,
                accel = acc,
                jerk = 0f
            });
        }
        // ループの最後に最終点を補正
        if (table.Count > 0)
        {
            var last = table[table.Count - 1];
            table[table.Count - 1] = new MotionPoint
            {
                time = last.time,
                position = distance,  // 正確に目標距離に設定
                velocity = endVel,    // 正確に終了速度に設定
                accel = 0f,
                jerk = 0f
            };
        }
        tmAcl = (int)(T1 * 1000);
        tmEven = (int)(T2 * 1000);
        return table;
    }
    #endregion 速度カーブ作成
    #endregion 関数定義
}