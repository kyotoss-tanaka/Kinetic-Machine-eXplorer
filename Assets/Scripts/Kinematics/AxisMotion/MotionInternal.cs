using Kmx.Core.Com;
using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using System.Diagnostics;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;

public class MotionInternal : AxisMotionBase
{
    /// <summary>
    /// キャンバス表示
    /// </summary>
    protected override bool isCanvas { get { return true; } }

    /// <summary>
    /// 動作関連I/O
    /// </summary>
    [Serializable]
    public class ActionIo
    {
        /// <summary>
        /// 開始IO
        /// </summary>
        [SerializeField]
        public TagInfo _StartInput;
        /// <summary>
        /// 完了IO
        /// </summary>
        [SerializeField]
        public TagInfo _EndOutput;
        /// <summary>
        /// 開始IO名
        /// </summary
        [SerializeField]
        public string start;
        /// <summary>
        /// 完了IO名
        /// </summary>
        [SerializeField]
        public string end;
        /// <summary>
        /// トリガ発生中フラグ
        /// </summary>
        public bool isTrigger;
        /// <summary>
        /// 入力反転
        /// </summary>
        public bool isInputRvs;
        /// <summary>
        /// 値
        /// </summary>
        private bool isValue;
        public void RenewTrigger(int value)
        {
            var isValue = (value == (isInputRvs ? 0 : 1));
            /*
            if (!isValue)
            {
                // 指令がOFFなら完了もOFFしておく
                GlobalScript.SetTagData(EndOutput, 0);
            }
            */
            isTrigger = isValue;// && !this.isValue;
            this.isValue = isValue;
        }
    }

    /// <summary>
    /// 動作曲線情報
    /// </summary>
    public class ActionCurveInfo
    {
        /// <summary>
        /// 開始位置
        /// </summary>
        public Vector3 startPos;
        /// <summary>
        /// 目標位置
        /// </summary>
        public Vector3 targetPos;
        /// <summary>
        /// ストローク
        /// </summary>
        public float st;
        /// <summary>
        /// オフセット
        /// </summary>
        public float offset;
        /// <summary>
        /// 動作方向
        /// </summary>
//        public int dir;
        /// <summary>
        /// 動作時間
        /// </summary>
        public float totalTime;
        /// <summary>
        /// 加速時間
        /// </summary>
        public float aclTime;
        /// <summary>
        /// 減速時間
        /// </summary>
        public float dclTime;
        /// <summary>
        /// 最大速度
        /// </summary>
        public float maxSpd;
        /// <summary>
        /// 始まりの速度 [/ms]（前の動作が減速 0 で、その速度を保ったまま続けて入った時。ふつうは 0）
        /// </summary>
        public float startSpeed;
        /// <summary>
        /// 終わりの速度 [/ms]（減速 0 の台形は最高速度のまま終わる。続く連続動作はこの速度から始める。ふつうは 0）
        /// </summary>
        public float endSpeed;
        /// <summary>
        /// 動作波形
        /// </summary>
        public List<float> actCurve = new List<float>();
        /// <summary>
        /// 動作IO
        /// </summary>
        public ActionIo actionIo;
        /// <summary>
        /// 連続動作
        /// </summary>
        public bool isContinue;
        /// <summary>
        /// 位置取得
        /// </summary>
        /// <param name="time"></param>
        /// <returns></returns>
        public bool getPosition(float time, ref float pos)
        {
            if (time >= actCurve.Count - 1)
            {
                pos = st;
                return true;
            }
            else if(time <= 0)
            {
                pos = 0;
            }
            else
            {
                int t1 = (int)Math.Floor(time);
                float t2 = time - t1;
                float d1 = actCurve[t1]; 
                float d2 = actCurve[t1 + 1];
                pos = (d2 - d1) * t2 + d1;
            }
            return false;
        }
        /// <summary>
        /// 変形正弦（MS）曲線の変位（T＝経過÷動作時間 0〜1 → 0〜1）。カム曲線の一つで、加速度が滑らかに変わる。
        /// 無次元の最大速度 1.76・最大加速度 5.53
        /// </summary>
        public static float ModifiedSine(float t)
        {
            t = Mathf.Clamp01(t);
            const float pi = Mathf.PI;
            var k = 1f / (4f + pi);
            if (t <= 0.125f)
            {
                return k * (pi * t - 0.25f * Mathf.Sin(4f * pi * t));
            }
            if (t <= 0.875f)
            {
                return k * (2f + pi * t - 2.25f * Mathf.Sin(pi / 3f + 4f * pi * t / 3f));
            }
            return k * (4f + pi * t - 0.25f * Mathf.Sin(4f * pi * t));
        }

        /// <summary>
        /// カーブ作成
        /// </summary>
        public void CreateCurve(UnitAction action, Vector3 pos, float st, ActionIo actionIo, float v0 = 0f, bool timeMode = true)
        {
            startSpeed = 0f;
            endSpeed = 0f;
            this.st = st;
            this.actionIo = actionIo;
            startPos = pos;
            targetPos = action.targetPos.ToUnity();
            actCurve = new List<float>();
            totalTime = action.time * Thousand;
            aclTime = action.aclTime;
            dclTime = action.dclTime;
            maxSpd = action.velocity / Thousand;
            float stroke = Math.Abs(action.stroke);
            float acc_Msec = action.aclVal / Million;
            float dcc_Msec = action.dclVal / Million;

            // 定数は事前計算しておく
            float mul_maxV_Msec_mTa = maxSpd * aclTime;
            float strokeA = mul_maxV_Msec_mTa / 2f;
            float mTe = totalTime - aclTime - dclTime;
            float mul_maxV_Msec_mTe = maxSpd * mTe;
            float sub_mTb_mMoveT = dclTime - totalTime;
            float sub_mMoveT_mTb = totalTime - dclTime;
            float strokeAB = strokeA + mul_maxV_Msec_mTe;
            float maxV_Msec_Double = 2 * maxSpd;
            float beforMMoveT = totalTime - 1;

            if (action.curve == 1)
            {
                // MS（変形正弦）：加速・減速を変形正弦の形にした台形（直動ユニット原動計算シートの速度パターンと同じ）
                if ((stroke > 0) && CreateRampCurve(action, st, v0, timeMode, true))
                {
                    return;
                }
                // 加速・減速がどちらも 0 などで作れない時は、動作時間の中を 1 本の変形正弦曲線で動かす
                for (int elapsedT = 0; elapsedT < totalTime; elapsedT++)
                {
                    actCurve.Add((stroke == 0) ? 0 : Mathf.Round(st * ModifiedSine(elapsedT / totalTime) * 100000f) / 100000f);
                }
                return;
            }

            // 前の動作の速度を保ったまま始める
            if ((v0 > 0f) && (stroke > 0) && CreateRampCurve(action, st, v0, timeMode, false))
            {
                return;
            }

            for (int elapsedT = 0; elapsedT < totalTime; elapsedT++)
            {
                if (stroke == 0)
                {
                    actCurve.Add(0);
                }
                else
                {
                    float move;
                    // tは台形左側の三角形内
                    if (elapsedT <= aclTime)
                    {
                        // 加速時間 0（加速度が無限大）の 0 ms 目は ∞×0＝NaN になるので 0
                        move = (elapsedT == 0) ? 0f : (acc_Msec * elapsedT * elapsedT) / 2f;
                        move = Mathf.Round(move * (st / stroke) * 100000f) / 100000f;
                    }
                    // 台形左側の三角形 + tは台形真ん中の四角形内
                    else if (elapsedT > aclTime && elapsedT <= sub_mMoveT_mTb)
                    {
                        move = strokeA + maxSpd * (elapsedT - aclTime);
                        move = Mathf.Round(move * (st / stroke) * 100000f) / 100000f;
                    }
                    // 台形左側の三角形 + 台形真ん中の四角形 + tは台形右側の三角形内
                    else if (sub_mMoveT_mTb < elapsedT && elapsedT != beforMMoveT)
                    {
                        move = strokeAB + (maxV_Msec_Double - dcc_Msec * (elapsedT + sub_mTb_mMoveT)) * (elapsedT + sub_mTb_mMoveT) / 2f;
                        move = Mathf.Round(move * (st / stroke) * 100000f) / 100000f;
                    }
                    // tは終点：台形自体の面積(全ストローク)
                    else
                    {
                        move = Mathf.Round(st * 100000f) / 100000f;
                    }
                    actCurve.Add(move);
                }
            }
            // 減速 0 の台形は最高速度のまま終わる
            if ((stroke > 0) && (dclTime <= 0f) && (maxSpd > 0f) && !float.IsInfinity(maxSpd))
            {
                endSpeed = maxSpd;
            }
        }

        /// <summary>
        /// MS の加速の部分で進む距離の割合（加速時間 × 速度の増分 に対して）。変形正弦の前半の平均速度 ÷ 最高速度 ＝ (4＋π)/(4π)
        /// </summary>
        private const float MsRampArea = (4f + Mathf.PI) / (4f * Mathf.PI);

        /// <summary>
        /// 加速の部分の形（τ＝加速の中の経過 0〜1 → 進む距離 ÷ (加速時間 × 速度の増分)）。
        /// 直線（台形）は τ²/2、MS は変形正弦の前半（MS 全体の 0〜1/2）を伸ばした物。τ＝1 で直線は 1/2、MS は MsRampArea
        /// </summary>
        private static float RampArea(float tau, bool ms)
        {
            tau = Mathf.Clamp01(tau);
            return ms ? 2f * MsRampArea * ModifiedSine(tau / 2f) : tau * tau / 2f;
        }

        /// <summary>
        /// 加速・減速の部分を直線（台形）か変形正弦（MS）の形にして、始まりの速度 v0 [/ms] から動く曲線を作る。
        /// 加速は v0 から最高速度 vm まで（vm が v0 より小さければ減速）、等速のあと、減速は vm から 0 まで（減速 0 なら vm のまま終わり、続く連続動作がその速度から始まる）。
        /// c＝加速の部分の距離の割合（台形 1/2、MS (4＋π)/(4π)）、e＝1−c として
        /// 時間設定：加速・減速時間はそのまま、vm = (S − v0·ta·e) ÷ (T − (ta＋td)·e)。
        /// 加速度設定：加速度は最大の値（MS は平均の π/2 倍）として ta＝(vm−v0)·p/A・td＝vm·p/D（台形 p＝1、MS p＝π/2）、
        /// e(iA＋iD)·vm² − (T＋2e·v0·iA)·vm ＋ (S＋e·v0²·iA) = 0 の小さい方の解。作れなければ false
        /// </summary>
        private bool CreateRampCurve(UnitAction action, float st, float v0, bool timeMode, bool ms)
        {
            var S = Math.Abs(st);
            var T = totalTime;
            if ((T <= 1f) || (S <= 0f))
            {
                return false;
            }
            v0 = Math.Max(0f, v0);
            var c = ms ? MsRampArea : 0.5f;
            var e = 1f - c;
            float ta, td, vm;
            if (timeMode)
            {
                ta = Math.Max(0f, aclTime);
                td = Math.Max(0f, dclTime);
                if (ms && (ta <= 0f) && (td <= 0f))
                {
                    return false;
                }
                var den = T - (ta + td) * e;
                if (den <= 0f)
                {
                    return false;
                }
                vm = (S - v0 * ta * e) / den;
            }
            else
            {
                var pk = ms ? Mathf.PI / 2f : 1f;
                var A = action.aclVal / Million;   // [/ms²]
                var D = action.dclVal / Million;
                var iA = (A > 0f && !float.IsInfinity(A)) ? pk / A : 0f;
                var iD = (D > 0f && !float.IsInfinity(D)) ? pk / D : 0f;
                if (ms && (iA <= 0f) && (iD <= 0f))
                {
                    return false;
                }
                var qa = e * (iA + iD);
                var qb = -(T + 2f * e * v0 * iA);
                var qc = S + e * v0 * v0 * iA;
                if (qa <= 1e-12f)
                {
                    vm = -qc / qb;
                }
                else
                {
                    var disc = qb * qb - 4f * qa * qc;
                    if (disc < 0f)
                    {
                        return false;
                    }
                    vm = (-qb - (float)Math.Sqrt(disc)) / (2f * qa);
                }
                ta = Math.Abs(vm - v0) * iA;
                td = vm * iD;
            }
            if (float.IsNaN(vm) || float.IsInfinity(vm) || (vm <= 0f) || (ta + td > T + 0.5f))
            {
                return false;
            }
            var sign = (st < 0f) ? -1f : 1f;
            var xa = v0 * ta + (vm - v0) * ta * c;           // 加速の終わりまでの距離
            var tb = T - td;                                   // 減速の始まり
            var xb = xa + vm * (tb - ta);                      // 減速の始まりまでの距離
            var last = (int)Math.Ceiling(T) - 1;
            for (int t = 0; t <= last; t++)
            {
                float x;
                if ((t == last) && (td > 0f))
                {
                    // 終点
                    actCurve.Add(Mathf.Round(st * 100000f) / 100000f);
                    continue;
                }
                if (t <= ta)
                {
                    x = (ta > 0f) ? v0 * t + (vm - v0) * ta * RampArea(t / ta, ms) : vm * t;
                }
                else if (t <= tb)
                {
                    x = xa + vm * (t - ta);
                }
                else
                {
                    // 減速は加速の形を時間で裏返した物
                    var u = t - tb;
                    x = xb + vm * td * (c - RampArea(1f - u / td, ms));
                }
                actCurve.Add(Mathf.Round(sign * x * 100000f) / 100000f);
            }
            startSpeed = v0;
            maxSpd = vm;
            aclTime = ta;
            dclTime = td;
            endSpeed = (td <= 0f) ? vm : 0f;
            return true;
        }
    }

    /// <summary>
    /// 位置カムポジ
    /// </summary>
    private class CamPosInfo
    {
        /// <summary>
        /// 目標位置
        /// </summary>
        public float Target;
        /// <summary>
        /// 位置
        /// </summary>
        public Vector3 Position;
        /// <summary>
        /// 完了IO名
        /// </summary>
        public string end;
        /// <summary>
        /// 完了IO
        /// </summary>
        public TagInfo _EndOutput;
        /// <summary>
        /// 進角指令
        /// </summary>
        public bool AdvanceAngle;
    }

    /// <summary>
    /// 動作関連I/O
    /// </summary>
    [SerializeField]
    private List<ActionIo> actionIos;

    /// <summary>
    /// 動作曲線情報
    /// </summary>
    [SerializeField]
    private List<ActionCurveInfo> actionCurveInfos = new List<ActionCurveInfo>();

    /// <summary>
    /// 動作中曲線
    /// </summary>
    [SerializeField]
    public ActionCurveInfo actionCurve = new ActionCurveInfo();

    /// <summary>
    /// 動作曲線情報
    /// </summary>
    [SerializeField]
    private List<CamPosInfo> camPosInfos = new List<CamPosInfo>();

    /// <summary>
    /// 定数
    /// </summary>
    [SerializeField]
    private bool isMoving = false;

    /// <summary>
    /// 動作を始めた時刻（Stopwatch.GetTimestamp）
    /// </summary>
    private long startTs;

    /// <summary>
    /// 判定（Tick）と状態を守るロック。外部通信のシリンダは通信スレッドからも判定するため
    /// </summary>
    private readonly object logicLock = new object();

    /// <summary>
    /// 最後の判定の始めに動作中だったか（バケットの見た目に使う）
    /// </summary>
    private bool tickWasMoving;

    /// <summary>
    /// 最後の判定の波形上の位置（バケットの見た目に使う）
    /// </summary>
    private float tickPos;

    /// <summary>
    /// バケットか（判定用。RenewMoveDir で決める）
    /// </summary>
    private bool isBacketLogic;

    /// <summary>
    /// 見た目に反映した位置（変わった時だけ Transform に書く）
    /// </summary>
    private Vector3 appliedPosition;

    /// <summary>
    /// 判定を登録した通信（外部通信のシリンダ）
    /// </summary>
    private ComProtocolBase comTickerCom;

    /// <summary>
    /// 通信へ登録した判定
    /// </summary>
    private Action<long> comTicker;

    /// <summary>
    /// 通信へ登録するかを確認済みか
    /// </summary>
    private bool comTickerChecked;

    /// <summary>
    /// 通信スレッドが最後に判定した時刻（Stopwatch.GetTimestamp）
    /// </summary>
    private long lastComTickTs;

    /// <summary>
    /// 通信遅れ時間
    /// </summary>
    private float delayTime;

    /// <summary>
    /// 外部通信の応答遅れの計測（開始IOを受けてから完了IOを送るまで）
    /// </summary>
    private class ResponseLog
    {
        /// <summary>開始IOの通信先</summary>
        public ComProtocolBase startCom;
        /// <summary>完了IOの通信先</summary>
        public ComProtocolBase endCom;
        /// <summary>開始IOを取り込んだ受信の開始時刻</summary>
        public long recvTs;
        /// <summary>開始IOに気づいた時刻</summary>
        public long detectTs;
        /// <summary>完了IOをONにした時刻（0=まだ）</summary>
        public long onTs;
        /// <summary>開始から完了IOをONにするまでの予定時間(ms)＝動作時間－通信遅れ時間</summary>
        public float expectedMs;
        /// <summary>計測中の FixedUpdate の最大間隔(ms)</summary>
        public float maxGapMs;
        /// <summary>開始IO名</summary>
        public string start;
        /// <summary>完了IO名</summary>
        public string end;
    }

    /// <summary>
    /// 計測中の応答遅れ
    /// </summary>
    private ResponseLog responseLog;

    /// <summary>
    /// 前回の FixedUpdate の時刻（Stopwatch.GetTimestamp）
    /// </summary>
    private long prvFixedTs;

    /// <summary>
    /// 応答遅れをログに出す閾値(ms)。予定より これ以上遅れた時だけ出す
    /// </summary>
    private const float ResponseLogThresholdMs = ResponseStats.LateThresholdMs;

    /// <summary>
    /// 現在位置
    /// </summary>
    private float nowSpd;

    /// <summary>
    /// 現在速度
    /// </summary>
    private float nowPos;

    /// <summary>
    /// 前回速度
    /// </summary>
    private float prvPos;

    /// <summary>
    /// 現在時間
    /// </summary>
    [SerializeField]
    private long nowTime;

    /// <summary>
    /// 前回時間
    /// </summary>
    [SerializeField]
    private long prvTime;

    /// <summary>
    /// 時間オフセット
    /// </summary>
    private long timeOffset;

    /// <summary>
    /// 浮動小数点の誤差が乗るので別に持たせておく
    /// </summary>
    private Vector3 innerPosition = Vector3.zero;

    /// <summary>
    /// 回り続ける軸（全部の動作が連続＝動作がサイクル一杯つながっているバケット）。
    /// 全部が連続だと内部タイムチャートは開始タグを一度も ON にしない（連続の動作は前の動作の続きとして飛ばす）。
    /// また先頭だけ開始にしても、動作の長さがサイクルと同じため次の開始が前の受け渡し中に来て1サイクルおきに取りこぼす。
    /// そこで開始タグを待たず、PLC と同じく各動作を trg の時刻に始めるものとして、サイクル時刻から位置を決める
    /// </summary>
    private bool isLoopAxis;

    /// <summary>
    /// 回り続ける軸の動作ごとの波形（開始位置 0 から、その動作のストロークまで）
    /// </summary>
    private List<ActionCurveInfo> loopCurves = new List<ActionCurveInfo>();

    /// <summary>
    /// 回り続ける軸のサイクル(ms)
    /// </summary>
    private long loopCycle;

    /// <summary>
    /// 回り続ける軸の1サイクルの進み(mm)
    /// </summary>
    private double loopStrokeSum;

    /// <summary>
    /// サイクルタグが無い時の時刻
    /// </summary>
    private SimStopwatch loopSw = new SimStopwatch();

    /// <summary>
    /// 回り続ける軸の前回の進み(mm・周長で割る前)と時刻（速度表示用）
    /// </summary>
    private double loopPrvTravel;
    private long loopPrvTime;

    /// <summary>
    /// 現在位置(外部タイムチャート参照時)
    /// </summary>
    public float nowValue
    {
        get
        {
            return ValueOf(innerPosition);
        }
    }

    #region モータの負荷の計算用（1 サイクル分を 1 ms 刻みで作る。実際の動作には触らない）
    /// <summary>
    /// 位置（innerPosition と同じ表し方）のうち、動く向きの成分（nowValue と同じ）
    /// </summary>
    public float ValueOf(Vector3 position)
    {
        if ((moveDir == Vector3.right) || (moveDir == Vector3.left))
        {
            return position.x;
        }
        else if ((moveDir == Vector3.up) || (moveDir == Vector3.down))
        {
            return position.y;
        }
        return position.z;
    }

    /// <summary>
    /// 動作設定どおりに動いたとして、1 サイクル分の位置（innerPosition と同じ表し方）を 1 ms 刻みで作る。
    /// 各動作は開始時刻 trg で始まり、前の動作が終わっていなければ終わってから始める（ComInner と同じ決まり）。
    /// 動きは Generate_ST_Curve・Tick と同じ作り方。周期的な動きなので 2 サイクル分作り、2 サイクル目を返す。
    /// 実際の動作の状態は変えない。回り続ける軸・バケット・拡張機構のモード変更・動作の無いユニットは作らない（false）。
    /// サイクルは ComInner と同じく、ユニットのサイクルが 0 なら機番のマスターサイクル（それも 0 なら内部処理で動かないので false）
    /// </summary>
    public bool TryBuildCycle(out Vector3[] positions, out int cycleMs) => TryBuildCycle(out positions, out cycleMs, false);

    /// <summary>動作曲線の上で進んだ距離（mm、回転は °）。TakeTravel で取り出すまでためる</summary>
    private float travelAccum;
    /// <summary>前に判定した時の動作曲線の位置</summary>
    private float travelLastPos;

    /// <summary>
    /// 前に呼んでから、動作曲線の上で進んだ距離（mm、回転は °。向きは見ない）を取り出す。
    /// コンベアの送りをこのユニットに合わせる時に使う（ユニットは内部処理の時計で動くので Stop・Next にそのまま合う）
    /// </summary>
    public float TakeTravel()
    {
        lock (logicLock)
        {
            var t = travelAccum;
            travelAccum = 0f;
            return t;
        }
    }

    /// <summary>
    /// 今の速さ（mm/s、回転は °/s。動作の曲線の傾き。止まっている時は 0。向きは見ない）。
    /// コンベアの速度をこのユニットに合わせる時に使う（曲線は通信スレッドで作り直すことがあるので、読めない時は前の値）
    /// </summary>
    public float CurrentSpeed
    {
        get
        {
            try
            {
                var c = actionCurve?.actCurve;
                if (!isMoving || (c == null) || (c.Count < 2))
                {
                    lastSpeed = 0f;
                    return 0f;
                }
                var i = (int)Math.Max(0, Math.Min(nowTime, c.Count - 2));
                lastSpeed = Math.Abs(c[i + 1] - c[i]) * Thousand;
            }
            catch (ArgumentOutOfRangeException)
            {
            }
            return lastSpeed;
        }
    }
    private float lastSpeed;

    /// <summary>
    /// 同じ向きに回り続ける直動の軸か（フィーダーなど。KMXTool の「周回」）。
    /// 動作ごとにその動作の開始位置から動く（充填位置 110+L まで行ったら、次は箱立位置 0 から。2 つは同じ所）
    /// </summary>
    private bool IsWrapAxis => !isRotate && !isBacketLogic && (unitSetting?.actionSetting != null) && (unitSetting.actionSetting.loopLength > 0);

    /// <summary>拡張機構のモード変更（動作設定の値が機構の出力側。主軸は機構が決める）か</summary>
    public bool IsExModeChange => exModeChange;

    /// <summary>
    /// allowExModeChange＝true の時は、拡張機構のモード変更の軸も作る（値は ExMechScript.SetExTarget に渡す出力側の値。
    /// PoseAt では当てられないので、使う側が機構に渡す）
    /// </summary>
    public bool TryBuildCycle(out Vector3[] positions, out int cycleMs, bool allowExModeChange) => TryBuildCycle(out positions, out cycleMs, allowExModeChange, null);

    /// <summary>
    /// spans に、2 サイクル目の中で動いている区間（[始まり ms, 終わり ms, 動作の番号]。終わりは位置が目標に着いた ms）を足す（試験の数字用。null なら足さない）
    /// </summary>
    private bool TryBuildCycle(out Vector3[] positions, out int cycleMs, bool allowExModeChange, List<int[]> spans)
    {
        positions = null;
        cycleMs = 0;
        var setting = unitSetting?.actionSetting;
        if ((setting == null) || (setting.actions == null) || (setting.actions.Count == 0) || (actionIos == null) || (actionIos.Count != setting.actions.Count)
            || isLoopAxis || isBacket || isBacketLogic || (exModeChange && !allowExModeChange) || (moveObject == null))
        {
            return false;
        }
        var actions = setting.actions;
        cycleMs = GlobalScript.UnitCycle(setting.mechId, setting.cycle);
        if (cycleMs <= 0)
        {
            return false;
        }
        var inner = innerPosition;
        var moving = false;
        List<float> curve = null;
        Vector3 cStart = Vector3.zero, cTarget = Vector3.zero;
        long startT = 0;
        var pending = new Queue<int>();
        var movingIndex = -1;
        positions = new Vector3[cycleMs];
        for (long t = 0; t < 2L * cycleMs; t++)
        {
            var inCycle = (int)(t % cycleMs);
            for (var i = 0; i < actions.Count; i++)
            {
                // 連続動作は前の動作に続けて動く（開始 IO は出ない）
                if (!actions[i].isContinue && (((actions[i].trg % cycleMs) + cycleMs) % cycleMs == inCycle))
                {
                    pending.Enqueue(i);
                }
            }
            if (!moving)
            {
                while (pending.Count > 0)
                {
                    var i = pending.Dequeue();
                    if (SimChain(i, inner, out curve, out cStart, out cTarget))
                    {
                        moving = true;
                        startT = t;
                        movingIndex = i;
                        break;
                    }
                }
            }
            if (moving)
            {
                var el = t - startT;
                if (el >= curve.Count - 1)
                {
                    inner = isRotate ? cTarget * Thousand : cTarget;
                    moving = false;
                    if ((spans != null) && (t >= cycleMs))
                    {
                        spans.Add(new[] { (int)(startT - cycleMs), (int)(t - cycleMs), movingIndex });
                    }
                }
                else
                {
                    var pos = curve[(int)el];
                    inner = isRotate ? cStart * Thousand + pos * moveDir : cStart + pos * moveDir / Thousand;
                }
            }
            if (t >= cycleMs)
            {
                positions[t - cycleMs] = inner;
            }
        }
        return true;
    }

    /// <summary>
    /// Generate_ST_Curve と同じ作り方で、index の動作（と続く連続動作）の曲線を作る（実際の動作の状態は変えない）
    /// </summary>
    private bool SimChain(int index, Vector3 inner, out List<float> curve, out Vector3 startPos, out Vector3 targetPos)
    {
        curve = new List<float>();
        startPos = Vector3.zero;
        targetPos = Vector3.zero;
        var actions = unitSetting.actionSetting.actions;
        var n = actionIos.Count;
        var timeMode = unitSetting.actionSetting.acl == 1;
        float prevEndSpeed = 0f, prevSign = 0f, chainEnd = 0f;
        for (var i = 0; i < n; i++)
        {
            var nowIndex = (index + i) % n;
            var nextIndex = (index + i + 1) % n;
            var action = actions[nowIndex];
            float st;
            Vector3 segStart;
            if (i == 0)
            {
                targetPos = action.targetPos.ToUnity();
                if (isRotate)
                {
                    segStart = inner / Thousand;
                    var prvIndex = (index + n - 1) % n;
                    var diff = (segStart - actions[prvIndex].targetPos.ToUnity()) * Thousand;
                    if ((int)Math.Round(diff.x + diff.y + diff.z) % 360 == 0)
                    {
                        segStart = actions[prvIndex].targetPos.ToUnity();
                    }
                }
                else if (IsWrapAxis)
                {
                    segStart = action.startPos.ToUnity();
                }
                else
                {
                    segStart = inner;
                }
                st = Vector3.Distance(targetPos, segStart) * Thousand;
                if (isRotate)
                {
                    st = (int)Math.Round(st) % 360;
                }
                startPos = segStart;
            }
            else
            {
                segStart = IsWrapAxis ? action.startPos.ToUnity() : targetPos;
                targetPos = action.targetPos.ToUnity();
                st = Vector3.Distance(targetPos, segStart) * Thousand;
            }
            if (st <= 0.001)
            {
                return false;
            }
            var direction = (action.targetPos.ToUnity() - segStart).normalized;
            if (direction.x + direction.y + direction.z < 0)
            {
                st = -st;
            }
            // 前の動作が減速 0 で、止まらずに同じ向きへ続く時は、その速度を保ったまま始める
            var hold = HoldSpeed(i, prevEndSpeed, prevSign, st, action);
            var c = new ActionCurveInfo();
            c.CreateCurve(action, segStart, st, actionIos[nowIndex], hold, timeMode);
            if (i == 0)
            {
                curve.AddRange(c.actCurve);
                chainEnd = st;
            }
            else
            {
                // 速度を保つ時は、前の動作の正確な終点から続ける（減速 0 の最後の点は終点の 1 ms 手前の位置）
                var endPoint = (hold > 0f) ? chainEnd : curve[curve.Count - 1];
                chainEnd = endPoint + st;
                for (var j = 0; j < action.stop * Thousand; j++)
                {
                    curve.Add(endPoint);
                }
                foreach (var tmp in c.actCurve)
                {
                    curve.Add(tmp + endPoint);
                }
            }
            prevEndSpeed = c.endSpeed;
            prevSign = Math.Sign(st);
            if (!actions[nextIndex].isContinue)
            {
                break;
            }
        }
        return curve.Count > 0;
    }

    /// <summary>
    /// 連続動作で、前の動作の終わりの速度を保って始めるか（保つならその速度 [/ms]、保たないなら 0）。
    /// 前が減速 0（台形・MS）で、間に止まる時間が無く、同じ向きへ動く時だけ保つ（向きが変わる時は一度止まる）
    /// </summary>
    private static float HoldSpeed(int chainIndex, float prevEndSpeed, float prevSign, float st, UnitAction action)
    {
        if ((chainIndex == 0) || (prevEndSpeed <= 0f) || (action.stop > 0) || (st == 0f) || (Math.Sign(st) != (int)prevSign))
        {
            return 0f;
        }
        return prevEndSpeed;
    }

    /// <summary>
    /// 可動範囲（KMXTool で入れた機械の端）を、位置の値（直動はローカルの m、回転は °）にする。
    /// 目標位置と同じく、位置 × 向き ＋ オフセット。モード変更の軸や、入れていない時は false
    /// </summary>
    public bool TryStrokeRange(out int comp, out float min, out float max)
    {
        var s = unitSetting?.actionSetting;
        comp = Mathf.Clamp(s?.axis ?? 0, 0, 2);
        min = max = 0f;
        StrokeSource = null;
        StrokeWarning = null;
        if (s == null)
        {
            return false;
        }
        float lo, hi;
        if (s.useStroke && !exModeChange)
        {
            lo = s.strokeMin;
            hi = s.strokeMax;
            StrokeSource = "KMXTool の値";
        }
        else if (!AppSettings.UseEstimatedStroke || !TryEstimatedStroke(s, out lo, out hi))
        {
            return false;
        }
        var first = (s.actions != null) && (s.actions.Count > 0) ? s.actions[0] : null;
        var dir = (first != null) ? first.dir : ((s.dir == 0) ? 1 : s.dir);
        var offset = (first != null) ? first.offset : s.offset;
        float Conv(float v)
        {
            if (exModeChange)
            {
                // モード変更の値は出力側（向きとオフセットは拡張機構が持つ。動作設定の位置 ÷ 1000）
                return v / Thousand;
            }
            var x = v * dir + offset;
            return isRotate ? x : x / Thousand;
        }
        var a = Conv(lo);
        var b = Conv(hi);
        min = Mathf.Min(a, b);
        max = Mathf.Max(a, b);
        return max > min;
    }

    /// <summary>可動範囲をどこから出したか（KMXTool の値・CAD のシリンダの型式から推定。無ければ null）。TryStrokeRange の後に読む</summary>
    public string StrokeSource { get; private set; }

    /// <summary>推定した可動範囲と動作設定が合わない時の知らせ（シリンダのストロークと位置の幅が違うなど。無ければ null）。TryStrokeRange の後に読む</summary>
    public string StrokeWarning { get; private set; }

    /// <summary>
    /// KMXTool で可動範囲を入れていない時、CAD から可動範囲を推定して、タイムチャートの位置と同じ基準の範囲にする。
    /// - シリンダ・ロータリアクチュエータ：端から端まで動くので、型式のストローク（回転角）と位置の幅は一致しているはず。
    ///   一致すればその範囲、一致しなければ使わずに StrokeWarning で知らせる（図面・設定の確かめ）
    /// - モータの直動：LM ガイドのレールとブロック（無ければベルトのプーリ）の端（StrokeEstimator.GuideOf）
    /// </summary>
    private bool TryEstimatedStroke(UnitActionSetting s, out float lo, out float hi)
    {
        lo = hi = 0f;
        StrokeWarning = null;
        if ((s.actions == null) || (s.actions.Count == 0))
        {
            return false;
        }
        var pmin = float.PositiveInfinity;
        var pmax = float.NegativeInfinity;
        foreach (var d in s.actions)
        {
            pmin = Mathf.Min(pmin, d.target);
            pmax = Mathf.Max(pmax, d.target);
        }
        var span = pmax - pmin;
        if (exModeChange)
        {
            // 拡張機構のモード変更：値は出力側なので、機構が解ける範囲だけ
            return TryExMechStroke(s, pmin, pmax, out lo, out hi);
        }
        var est = StrokeEstimator.CylinderOf(unitSetting);
        if (est != null)
        {
            if (est.rotary != isRotate)
            {
                return false;
            }
            var tol = isRotate ? 1f : 0.5f;
            if (Mathf.Abs(span - est.value) > tol)
            {
                var u = isRotate ? "°" : "mm";
                StrokeWarning = $"{(est.rotary ? "回転角" : "ストローク")} {est.value:0.#}{u} ≠ 位置の幅 {span:0.#}{u}（{est.code}）";
                if (!strokeMismatchLogged)
                {
                    strokeMismatchLogged = true;
                    UnityEngine.Debug.LogWarning($"可動範囲の推定（{unitSetting.name}）：{StrokeWarning}");
                }
                return false;
            }
            lo = pmin;
            hi = pmax;
            StrokeSource = $"推定：{est.code}";
            return true;
        }
        // 拡張機構：主軸を動かして、機構が解ける（リンクが届く）範囲
        if ((exScript != null) && TryExMechStroke(s, pmin, pmax, out lo, out hi))
        {
            return true;
        }
        if (!string.IsNullOrEmpty(StrokeWarning))
        {
            return false;
        }
        // モータの直動：LM ガイド・プーリの端（今の姿勢で測った、今の位置からの前後の余裕）
        if (isRotate || (moveObject == null) || (moveDir.sqrMagnitude < 1e-12f))
        {
            return false;
        }
        var guide = StrokeEstimator.GuideOf(unitSetting, moveObject.transform, moveDir);
        if (guide == null)
        {
            return false;
        }
        var first = s.actions[0];
        var dir = (first.dir == 0) ? 1 : first.dir;
        // 位置（ローカルの m）→ テーブルの値：x[m] = (v × dir ＋ offset) / 1000
        float ToTable(float x) => (x * Thousand - first.offset) / dir;
        var a = ToTable(guide.minPos);
        var b = ToTable(guide.maxPos);
        lo = Mathf.Min(a, b);
        hi = Mathf.Max(a, b);
        StrokeSource = $"推定：{guide.note}";
        if ((pmin < lo - 0.5f) || (pmax > hi + 0.5f))
        {
            StrokeWarning = $"位置 {pmin:0.#}〜{pmax:0.#}mm が可動範囲の外";
        }
        return hi > lo;
    }

    private bool strokeMismatchLogged;

    /// <summary>拡張機構の推定（1 回だけ。機構を刻んで動かすので重い）</summary>
    private bool exMechEstimated;
    private StrokeEstimator.ExMechResult exMechRange;

    private static readonly string[] ExMechNames = { "スライダークランク機構", "ゼネバ機構", "レバー機構", "並行リンク機構", "揺動機構", "ピストンクランク機構" };

    /// <summary>
    /// 拡張機構の可動範囲：主軸（モード変更なら出力）を動かして機構を解き、解ける（リンク・ロッドが届く）範囲を、
    /// 動作設定の位置と同じ値（直動 mm・回転 °）で返す。
    /// 全周回れる回転・端が見つからない時は false（StrokeSource に知らせを入れる）。
    /// タイムチャートの位置で解けない時は false で StrokeWarning
    /// </summary>
    private bool TryExMechStroke(UnitActionSetting s, float pmin, float pmax, out float lo, out float hi)
    {
        lo = hi = 0f;
        var ex = exScript;
        if ((ex == null) || (ex.MechInfo == null) || (s.actions == null) || (s.actions.Count == 0))
        {
            return false;
        }
        // 値の表し方：モード変更は出力側（主軸が回転なら直動、直動なら回転）
        var rotary = exModeChange ? !isRotate : isRotate;
        var name = ((ex.MechType >= 0) && (ex.MechType < ExMechNames.Length)) ? ExMechNames[ex.MechType] : "拡張機構";
        if (!exMechEstimated)
        {
            exMechEstimated = true;
            var first = s.actions[0];
            var dir = (first.dir == 0) ? 1 : first.dir;
            Func<float, bool> apply;
            var start = float.NaN;
            if (exModeChange)
            {
                apply = v =>
                {
                    ex.SetExTarget(moveDir * (v / Thousand));
                    ex.RenewNow();
                    return ex.MechInfo.solveOk;
                };
            }
            else
            {
                apply = v =>
                {
                    ex.WriteMainValue(v * dir + first.offset);
                    ex.RenewNow();
                    return ex.MechInfo.solveOk;
                };
                start = (ex.ReadMainValue() - first.offset) / dir;
                if (rotary)
                {
                    // 読み返しは -180〜180 なので、タイムチャートの範囲に近い同じ角度にする
                    start = pmin + Mathf.DeltaAngle(pmin, start);
                }
            }
            var roots = new List<Transform>();
            if (unitSetting.unitObject != null)
            {
                roots.Add(unitSetting.unitObject.transform);
            }
            if (moveObject != null)
            {
                roots.Add(moveObject.transform);
            }
            var step = rotary ? 1f : 0.5f;
            var reach = rotary ? 360f : Mathf.Max(1000f, 5f * (pmax - pmin));
            try
            {
                exMechRange = StrokeEstimator.ExMechRange(ex, apply, start, pmin, pmax, step, reach, roots);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"拡張機構の可動範囲の推定（{unitSetting.name}）：{e.Message}");
                exMechRange = null;
            }
        }
        var r = exMechRange;
        if (r == null)
        {
            return false;
        }
        var u = rotary ? "°" : "mm";
        if (r.chartFailed)
        {
            StrokeWarning = $"位置 {r.chartFailAt:0.#}{u} で{name}が解けない";
            return false;
        }
        if (!r.loLimited && !r.hiLimited)
        {
            StrokeSource = (rotary && !exModeChange) ? $"推定：{name}は全周回れる" : $"推定：{name}は端なし";
            return false;
        }
        // 端の見つからない側はタイムチャートの端まで
        lo = r.loLimited ? r.lo : pmin;
        hi = r.hiLimited ? r.hi : pmax;
        var side = (r.loLimited && r.hiLimited) ? "" : (r.loLimited ? "・上側は端なし" : "・下側は端なし");
        StrokeSource = $"推定：{name}が解ける範囲{side}";
        return hi > lo;
    }

    private float armRadiusMm = -1f;

    /// <summary>
    /// 回転の軸の腕の長さ [mm]：回転の中心（動作オブジェクトの原点）から、この軸で回る部品（動作オブジェクトの下のメッシュ）の
    /// 一番遠い所までの、回転軸からの距離（メッシュの箱の角で測る）。部品が無ければ 0
    /// </summary>
    private float ArmRadiusMm()
    {
        if (armRadiusMm >= 0f)
        {
            return armRadiusMm;
        }
        armRadiusMm = 0f;
        if (moveObject == null)
        {
            return 0f;
        }
        var tr = moveObject.transform;
        var axis = ((tr.parent != null) ? tr.parent.TransformDirection(moveDir) : moveDir).normalized;
        var c = tr.position;
        var r = 0f;
        foreach (var mf in tr.GetComponentsInChildren<MeshFilter>(true))
        {
            var mesh = mf.sharedMesh;
            if (mesh == null)
            {
                continue;
            }
            var m = mf.transform.localToWorldMatrix;
            var b = mesh.bounds;
            for (var i = 0; i < 8; i++)
            {
                var p = m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                var d = p - c;
                r = Mathf.Max(r, (d - Vector3.Dot(d, axis) * axis).magnitude);
            }
        }
        armRadiusMm = r * Thousand;
        return armRadiusMm;
    }

    /// <summary>
    /// 作った位置を見た目に仮に当てる（計算のため。終わったら RestorePose で戻す）
    /// </summary>
    public void PoseAt(Vector3 position)
    {
        if (moveObject == null)
        {
            return;
        }
        if (isRotate)
        {
            moveObject.transform.localEulerAngles = position;
        }
        else
        {
            moveObject.transform.localPosition = position;
        }
        ApplyChuckChildren(position);
    }

    /// <summary>
    /// 仮に当てた位置を、今の見た目の位置に戻す
    /// </summary>
    public void RestorePose()
    {
        PoseAt(appliedPosition);
    }

    /// <summary>
    /// マニュアルで入れた位置（動作設定の位置と同じ表し方：直動 mm・回転 °。NaN＝入れていない＝タイムチャートの位置）
    /// </summary>
    private float manualPos = float.NaN;

    /// <summary>マニュアルを入れた時：今の位置をマニュアルの位置にして、そこで止める（バケットは経路で動くので対象外）</summary>
    protected override void OnManualStart()
    {
        if (!isBacket && (moveObject != null))
        {
            manualPos = PositionToManual(appliedPosition);
        }
    }

    /// <summary>
    /// マニュアルで入れた位置をすぐ見た目に当てる（Stop 中は FixedUpdate が回らないため。モード変更・バケットは次の FixedUpdate で）
    /// </summary>
    public override void ApplyManualNow()
    {
        if (!isManual || float.IsNaN(manualPos) || isBacket || exModeChange || (moveObject == null))
        {
            return;
        }
        var position = ManualToPosition(manualPos);
        if (position == appliedPosition)
        {
            return;
        }
        appliedPosition = position;
        if (isRotate)
        {
            moveObject.transform.localEulerAngles = position;
        }
        else
        {
            moveObject.transform.localPosition = position;
        }
        ApplyChuckChildren(position);
    }

    /// <summary>動作設定の位置 → 見た目の位置（innerPosition と同じ表し方）</summary>
    private Vector3 ManualToPosition(float v)
    {
        if (exModeChange)
        {
            return moveDir * (v / Thousand);
        }
        var first = FirstAction();
        var x = v * ((first == null || first.dir == 0) ? 1 : first.dir) + (first?.offset ?? 0f);
        return moveDir * (isRotate ? x : x / Thousand);
    }

    /// <summary>見た目の位置 → 動作設定の位置</summary>
    private float PositionToManual(Vector3 p)
    {
        var c = Vector3.Dot(p, moveDir);
        if (exModeChange)
        {
            return c * Thousand;
        }
        if (isRotate)
        {
            c = Mathf.DeltaAngle(0f, c);
        }
        else
        {
            c *= Thousand;
        }
        var first = FirstAction();
        var v = (c - (first?.offset ?? 0f)) / ((first == null || first.dir == 0) ? 1 : first.dir);
        return isRotate ? Mathf.DeltaAngle(0f, v) : v;
    }

    private UnitAction FirstAction()
    {
        var a = unitSetting?.actionSetting?.actions;
        return (a != null) && (a.Count > 0) ? a[0] : null;
    }

    /// <summary>
    /// マニュアルで動かせる軸（位置。動作設定の位置と同じ値：直動 mm・回転 °）。
    /// 可動範囲（シリンダの型式・KMXTool の値・LM ガイド・拡張機構）があればその範囲の中だけ。
    /// 無ければ、回転は ±180°（角度を確かめられるように）、直動はタイムチャートの範囲。
    /// 回り続ける軸・バケットは対応しない（null）
    /// </summary>
    public override List<ManualAxis> GetManualAxes()
    {
        var s = unitSetting?.actionSetting;
        if ((s == null) || (s.actions == null) || (s.actions.Count == 0) || (moveObject == null) || isLoopAxis || isBacket || isBacketLogic)
        {
            return null;
        }
        // 値の表し方：モード変更は出力側（主軸が回転なら直動、直動なら回転）
        var rotary = exModeChange ? !isRotate : isRotate;
        var u = rotary ? "°" : "mm";
        var pmin = float.PositiveInfinity;
        var pmax = float.NegativeInfinity;
        var names = new List<string>();
        var seen = new HashSet<float>();
        foreach (var d in s.actions)
        {
            pmin = Mathf.Min(pmin, d.target);
            pmax = Mathf.Max(pmax, d.target);
            if (seen.Add(d.target))
            {
                names.Add($"{(string.IsNullOrEmpty(d.endName) ? "" : d.endName + " ")}{d.target:0.#}{u}");
            }
        }
        float lo, hi;
        string range;
        if (TryStrokeRange(out _, out var a, out var b))
        {
            // 可動範囲（見た目の位置）→ 動作設定の位置（TryStrokeRange の換算の逆。角度は -180〜180 に直さない）
            float Back(float x)
            {
                if (exModeChange)
                {
                    return x * Thousand;
                }
                var f = FirstAction();
                var dir = (f == null || f.dir == 0) ? 1 : f.dir;
                return ((isRotate ? x : x * Thousand) - (f?.offset ?? 0f)) / dir;
            }
            var va = Back(a);
            var vb = Back(b);
            lo = Mathf.Min(va, vb);
            hi = Mathf.Max(va, vb);
            range = $"可動範囲 {lo:0.#}〜{hi:0.#}{u}（{StrokeSource}）";
        }
        else if (rotary)
        {
            lo = Mathf.Min(-180f, pmin);
            hi = Mathf.Max(180f, pmax);
            range = $"範囲 {lo:0.#}〜{hi:0.#}{u}（{(string.IsNullOrEmpty(StrokeSource) ? "可動範囲なし" : StrokeSource)}）";
        }
        else
        {
            lo = pmin;
            hi = pmax;
            range = $"範囲 {lo:0.#}〜{hi:0.#}{u}（タイムチャートの範囲）";
        }
        if (!(hi > lo))
        {
            lo = float.NegativeInfinity;
            hi = float.PositiveInfinity;
        }
        var note = $"{range}\n位置：{string.Join("・", names)}"
            + (string.IsNullOrEmpty(StrokeWarning) ? "" : $"\n注意：{StrokeWarning}");
        return new List<ManualAxis>
        {
            new ManualAxis
            {
                name = "位置",
                unit = u,
                get = () => float.IsNaN(manualPos) ? PositionToManual(appliedPosition) : manualPos,
                set = v => manualPos = v,
                dragStep = rotary ? 0.5f : 1f,
                min = lo,
                max = hi,
                note = note,
                // 原点位置：動かす量 0（モデルの姿勢のまま）になる動作設定の位置
                origin = PositionToManual(Vector3.zero),
            },
        };
    }
    #endregion

    /// 開始処理
    /// </summary>
    protected override void Start()
    {
        base.Start();
    }

    /// <summary>
    /// ユニット設定から動作設定更新
    /// </summary>
    public override void RenewMoveDir()
    {
        // 通信スレッドの判定と重ならないようにロックし、登録は作り直してからやり直す（EnsureComTicker）
        lock (logicLock)
        {
            RemoveComTicker();
            RenewMoveDirCore();
            appliedPosition = innerPosition;
            // 判定は通信スレッドからも呼ぶので、Unity の比較を含む isBacket はここで決めておく
            isBacketLogic = isBacket;
        }
        // 試験の数字（書き出す所を選んだ時だけ。動きには触らない）
        if (MotionTestRecord.Enabled)
        {
            WriteTestRecord();
        }
    }

    #region 試験の数字（2026-12-12。計算を Core に移す前の答え。書き出す所を選んだ時だけ）
    /// <summary>
    /// motion_internal_*.json を書く。
    /// input：動作設定（KMXTool の値。RenewMoveDir が決めた値も同じ物に入っている）・動作ごとの値・moveDir・回転か・初めの位置・サイクル・腕の長さ・動かす物の姿勢。
    /// answer：動作ごとに RenewMoveDir が決めた値（targetPos・startPos・aclTime・dclTime・velocity・aclVal・dclVal・isChanged）、
    /// 動作ごとの曲線（初めの位置から SimChain で作った物。1 ms ごと）、1 サイクルの位置（TryBuildCycle の ValueOf。1 ms ごと）と動いている区間、可動範囲（TryStrokeRange）
    /// </summary>
    private void WriteTestRecord()
    {
        var s = unitSetting?.actionSetting;
        if ((s == null) || (s.actions == null))
        {
            return;
        }
        try
        {
            string F(float f) => MotionTestRecord.F(f);
            string V(Vector3 v) => MotionTestRecord.V3(v);
            string S(string x) => MotionTestRecord.S(x);
            string B(bool b) => b ? "true" : "false";
            var sb = new System.Text.StringBuilder();
            var cycleMs = GlobalScript.UnitCycle(s.mechId, s.cycle);
            var arm = isRotate ? ArmRadiusMm() : 0f;
            sb.Append("  \"input\": {\n");
            sb.Append($"    \"setting\": {MotionTestRecord.Props(s)},\n");
            sb.Append($"    \"actions\": [\n      {string.Join(",\n      ", s.actions.Select(a => MotionTestRecord.Props(a)))}\n    ],\n");
            sb.Append($"    \"moveDir\": {V(moveDir)}, \"isRotate\": {B(isRotate)}, \"exModeChange\": {B(exModeChange)}, \"isBacket\": {B(isBacketLogic)}, " +
                $"\"isLoopAxis\": {B(isLoopAxis)}, \"isWrapAxis\": {B(IsWrapAxis)},\n");
            sb.Append($"    \"innerPosition\": {V(innerPosition)}, \"cycleMs\": {cycleMs}, \"armRadiusMm\": {F(arm)}, \"delay\": {F(delayTime)},\n");
            sb.Append($"    \"moveObject\": {ExMechTestRecord.Pose(moveObject != null ? moveObject.transform : null)}\n");
            sb.Append("  },\n");
            sb.Append("  \"answer\": {\n");
            // RenewMoveDir が決めた値
            sb.Append("    \"derived\": [\n      " + string.Join(",\n      ", s.actions.Select(a =>
                $"{{ \"targetPos\": {V(a.targetPos.ToUnity())}, \"startPos\": {V(a.startPos.ToUnity())}, \"aclTime\": {F(a.aclTime)}, \"dclTime\": {F(a.dclTime)}, " +
                $"\"velocity\": {F(a.velocity)}, \"aclVal\": {F(a.aclVal)}, \"dclVal\": {F(a.dclVal)}, \"isChanged\": {B(a.isChanged)} }}")) + "\n    ],\n");
            // 動作ごとの曲線（初めの位置から）
            var curves = new List<string>();
            if ((actionIos != null) && (actionIos.Count == s.actions.Count))
            {
                for (var i = 0; i < s.actions.Count; i++)
                {
                    var ok = SimChain(i, innerPosition, out var curve, out var cs, out var ct);
                    curves.Add($"{{ \"index\": {i}, \"ok\": {B(ok)}, \"startPos\": {V(cs)}, \"targetPos\": {V(ct)}, \"count\": {curve.Count}, \"curve\": {MotionTestRecord.Floats(curve)} }}");
                }
            }
            sb.Append("    \"curves\": [\n      " + string.Join(",\n      ", curves) + "\n    ],\n");
            // 1 サイクル
            var spans = new List<int[]>();
            var okCycle = TryBuildCycle(out var positions, out var cm, exModeChange, spans);
            sb.Append($"    \"cycle\": {{ \"ok\": {B(okCycle)}, \"cycleMs\": {cm}, \"spans\": [{string.Join(", ", spans.Select(x => $"[{x[0]}, {x[1]}, {x[2]}]"))}], " +
                $"\"values\": {(okCycle ? MotionTestRecord.Floats(positions.Select(p => ValueOf(p))) : "[]")} }},\n");
            // 可動範囲
            var okStroke = TryStrokeRange(out var comp, out var min, out var max);
            sb.Append($"    \"stroke\": {{ \"ok\": {B(okStroke)}, \"comp\": {comp}, \"min\": {F(min)}, \"max\": {F(max)}, \"source\": {S(StrokeSource)}, \"warning\": {S(StrokeWarning)} }},\n");
            sb.Append($"    \"valueOfInner\": {F(ValueOf(innerPosition))}\n");
            sb.Append("  }\n");
            MotionTestRecord.Write("motion_internal", "動作（内部）", unitSetting.name, sb.ToString());
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning($"[動作（内部）] {unitSetting?.name}: 試験の数字を作れません：{ex.Message}");
        }
    }
    #endregion

    /// <summary>
    /// ユニット設定から動作設定更新（本体）
    /// </summary>
    private void RenewMoveDirCore()
    {
        base.RenewMoveDir();

        // データ初期化
        if (actionIos == null)
        {
            actionIos = new();
        }
        foreach (var actionIo in actionIos)
        {
            actionIo._StartInput = null;
            actionIo._EndOutput = null;
        }
        actionIos.Clear();
        isMoving = false;

        // サイクルタグ設定
        var tag = GlobalScript.callbackTags.Find(d => d.database == unitSetting.Database);
        cycleTag = tag == null ? null : (tag.cycle.Tag == "" ? null : tag.cycle);

        // 通信遅れ時間
        delayTime = unitSetting.actionSetting.delay;

        // カムポジ情報作り直し
        camPosInfos = new List<CamPosInfo>();

        // 現在位置保持
        if (isBacket)
        {
        }
        else
        {
            innerPosition = exModeChange ? Vector3.zero : (isRotate ? moveObject.transform.localEulerAngles : moveObject.transform.localPosition);
        }
        // 初期位置保持
        foreach (var action in unitSetting.actionSetting.actions)
        {
            var actionIo = new ActionIo();
            // 動作トリガ
            if ((action.start != "") && (action.start[0] == '-'))
            {
                actionIo.start = action.start.Substring(1);
                actionIo.isInputRvs = true;
            }
            else
            {
                actionIo.start = action.start;
                actionIo.isInputRvs = false;
            }

            // 動作完了
            actionIo.end = action.end;
            actionIos.Add(actionIo);
            if (exModeChange)
            {
                // 出力モード変更時は拡張機構側で回転方向とオフセットが自動で計算
                action.targetPos = (moveDir * action.target).ToCore();
            }
            else
            {
                action.targetPos = (moveDir * (action.target * action.dir + action.offset)).ToCore();
            }
            action.targetPos = (action.targetPos.ToUnity() / Thousand).ToCore();
            // 開始位置（目標 − ストローク）。同じ向きに回り続ける軸は、前の動作の終わりではなくここから動く
            var startValue = action.target - action.stroke;
            action.startPos = ((exModeChange ? moveDir * startValue : moveDir * (startValue * action.dir + action.offset)) / Thousand).ToCore();

            // カムポジ作成
            if (camPosInfos.Find(d => d.Target == action.target) == null)
            {
                camPosInfos.Add(new CamPosInfo
                {
                    Target = action.target,
                    Position = action.targetPos.ToUnity(),
                    end = actionIo.end
                });
            }

            // 基本動作設定
            if (unitSetting.actionSetting.acl == 1)
            {
                // 時間設定（KMXTool のタイムチャート設定の表は msec。以前は秒として ×1000 しており、
                // 100（ms）が 100 秒になって台形が途中までしか進まず、動作の終わりで目標位置へ飛んでいた）
                action.aclTime = Math.Max(0f, action.acl);
                action.dclTime = Math.Max(0f, action.dcl);
                var moveMs = action.time * Thousand;
                if ((moveMs > 0) && (action.aclTime + action.dclTime > moveMs))
                {
                    // 加速＋減速が動作時間より長いと台形にならない（終わりで位置が飛ぶ）ので、比を保って動作時間に収める
                    var k = moveMs / (action.aclTime + action.dclTime);
                    UnityEngine.Debug.LogWarning($"[動作] {unitSetting.name}「{action.startName}→{action.endName}」: 加速 {action.acl}ms＋減速 {action.dcl}ms が動作時間 {moveMs:0}ms より長いため、" +
                        $"加速 {action.aclTime * k:0}ms・減速 {action.dclTime * k:0}ms で動かします");
                    action.aclTime *= k;
                    action.dclTime *= k;
                }
                // 最大速度を計算して最大速度リストに加える
                action.velocity = Math.Abs((2 * action.stroke) / (2 * action.time * Thousand - action.aclTime - action.dclTime)) * Thousand;

                // 加減速度を計算して動作設定に格納する
                action.aclVal = action.velocity / action.aclTime * Thousand;
                action.dclVal = action.velocity / action.dclTime * Thousand;
            }
            else
            {
                // 加速度設定
                if (unitSetting.actionSetting.acl == 2)
                {
                    // 角加速度（deg/s²。直動は mm/s²）で指定（KMXTool のユニットの加減速の指定。図面の「Am=8639deg/s^2」）：そのまま使う
                    action.aclVal = action.acl;
                    action.dclVal = action.dcl;
                }
                else if (isRotate)
                {
                    // 回転の軸の加速度（G）は、腕の先の加速度とみなす（田中さん 12/7）。
                    // 角加速度 [°/s²] = G × 9800 mm/s² ÷ 腕の長さ [mm] × 180/π（腕の長さ＝回転の中心から、この軸で回る部品の一番遠い所まで）
                    var armMm = ArmRadiusMm();
                    if (armMm > 1f)
                    {
                        var toDeg = Mathf.Rad2Deg / armMm;
                        action.aclVal = action.acl * 9800 * toDeg;
                        action.dclVal = action.dcl * 9800 * toDeg;
                        if ((action.acl > 0) || (action.dcl > 0))
                        {
                            UnityEngine.Debug.Log($"[動作] {unitSetting.name}「{action.startName}→{action.endName}」: 回転の加速度 {action.acl}G・減速度 {action.dcl}G を腕の先（回転の中心から {armMm:0} mm）の加速度とみなし、" +
                                $"角加速度 {action.aclVal:0}°/s²・角減速度 {action.dclVal:0}°/s² で動かします");
                        }
                    }
                    else
                    {
                        // 腕の長さが取れない（回る部品が無い）時は、今までどおり加減速なし
                        action.aclVal = 0;
                        action.dclVal = 0;
                        if ((action.acl > 0) || (action.dcl > 0))
                        {
                            UnityEngine.Debug.LogWarning($"[動作] {unitSetting.name}: 回転の腕の長さが取れないので、加速度 {action.acl}G を使わず加減速なしで動かします");
                        }
                    }
                }
                else
                {
                    action.aclVal = action.acl * 9800;
                    action.dclVal = action.dcl * 9800;
                }
                // 解の公式における判別式の計算を行う。
                // 加速度・減速度が 0 は「加減速なし」（瞬時に速度が出る）なので、その側の項（1/加速度）は 0 にする。
                // （以前は 1/0=∞ で解なしになり、時間設定（加速・減速を半分ずつ）に切り替わって、一定速度で動かなかった）
                var invAcl = action.aclVal > 0 ? 1 / action.aclVal : 0f;
                var invDcl = action.dclVal > 0 ? 1 / action.dclVal : 0f;
                float a = -(invAcl + invDcl);
                float b = 2 * action.time;
                float c = -2 * Math.Abs(action.stroke);
                float discriminant = CommonFunction.Discriminant(a, b, c);

                if ((invAcl == 0f) && (invDcl == 0f))
                {
                    // 加減速なし：全体を一定速度（ストローク÷時間）で動かす。
                    // ★回転で腕の長さが取れない時は上で加速度を 0 にしているので、ここを通る。
                    //   以前は !isRotate で除外しており、その場合 a=0 の二次方程式で velocity=NaN となって
                    //   aclTime/dclTime=NaN → CreateCurve が全区間ストローク値（終端else）になり、
                    //   回転軸（および回転が主軸の拡張機構）が開始→終了へ一気に飛んで途中波形が出なかった。
                    action.velocity = action.time > 0 ? Math.Abs(action.stroke) / action.time : 0f;
                    action.aclTime = 0f;
                    action.dclTime = 0f;
                }
                else if (discriminant > 0)
                {
                    // 実数解
                    action.velocity = CommonFunction.QuadraticFormula_Real(discriminant, a, b, c);
                    // 加減速時間を計算して動作設定に格納する（0 の側は加減速なし＝時間 0。v/0＝∞ にしない）
                    action.aclTime = (action.aclVal > 0) ? action.velocity / action.aclVal * Thousand : 0f;
                    action.dclTime = (action.dclVal > 0) ? action.velocity / action.dclVal * Thousand : 0f;
                }
                else
                {
                    // 虚数解のため時間設定に変更
                    action.isChanged = true;
                    action.aclTime = action.time / 2 * Thousand;
                    action.dclTime = action.time / 2 * Thousand;
                    // 最大速度を計算して最大速度リストに加える
                    action.velocity = Math.Abs((2 * action.stroke) / (2 * action.time * Thousand - action.aclTime - action.dclTime)) * Thousand;

                    // 加減速度を計算して動作設定に格納する
                    action.aclVal = action.velocity / action.aclTime * Thousand;
                    action.dclVal = action.velocity / action.dclTime * Thousand;
                    if (!isRotate)
                    {
                        UnityEngine.Debug.LogWarning($"[動作] {unitSetting.name}「{action.startName}→{action.endName}」: 加速度 {action.acl}G / 減速度 {action.dcl}G では " +
                            $"{Math.Abs(action.stroke)}mm を {action.time * Thousand:0}ms で動けないため、加速 {action.aclTime:0}ms・減速 {action.dclTime:0}ms" +
                            $"（約 {action.aclVal / 9800f:0.00}G）で動かします");
                    }
                }
            }
        }

        // 回り続ける軸の判定と波形作成
        SetupLoopAxis();

        if (!GlobalScript.isSystemRecorder)
        {
            // 起動時OFF
            foreach (var campos in camPosInfos)
            {
                SetTagValue(campos.end, ref campos._EndOutput, 0);
            }
        }
    }

    /// <summary>
    /// 回り続ける軸（全部の動作が連続のバケット）の判定と、動作ごとの波形作成
    /// </summary>
    private void SetupLoopAxis()
    {
        var actions = unitSetting.actionSetting.actions;
        isLoopAxis = isBacket && !exModeChange && (actions.Count > 0);
        foreach (var action in actions)
        {
            if (!action.isContinue)
            {
                isLoopAxis = false;
                break;
            }
        }
        loopCurves.Clear();
        if (!isLoopAxis)
        {
            return;
        }
        loopCycle = unitSetting.actionSetting.cycle;
        if (loopCycle <= 0)
        {
            // サイクル未設定なら最後の動作の終わりまで
            foreach (var action in actions)
            {
                loopCycle = Math.Max(loopCycle, action.trg + (long)Math.Round(action.time * Thousand));
            }
        }
        loopStrokeSum = 0;
        var outside = 0;
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            // 向きは外部動作と同じく dir を掛けない（バケットは基本が正転。ストロークの符号だけ見る）
            var st = action.stroke < 0 ? -Math.Abs(action.stroke) : Math.Abs(action.stroke);
            var curve = new ActionCurveInfo();
            curve.CreateCurve(action, Vector3.zero, st, actionIos[i]);
            loopCurves.Add(curve);
            if (action.trg < loopCycle)
            {
                loopStrokeSum += st;
            }
            else
            {
                outside++;
            }
        }
        loopSw.Restart();
        loopPrvTravel = 0;
        loopPrvTime = 0;
        UnityEngine.Debug.Log($"[動作] {unitSetting.name}: 全部の動作が連続のため、サイクル時刻に合わせて回し続けます" +
            $"（サイクル {loopCycle}ms・動作 {actions.Count - outside}個・1サイクル {loopStrokeSum:0.#}mm" +
            (outside > 0 ? $"・trg がサイクル以上の {outside}個は使いません" : "") + "）");
    }

    /// <summary>
    /// 回り続ける軸の更新。サイクル時刻から、このサイクルで trg を過ぎた動作の進みを足して位置を決める
    /// （開始タグは待たない。ComInner と同じ時刻を使うので他の動作と同期する。時刻が戻れば位置も戻る）
    /// </summary>
    private void LoopAxisUpdate()
    {
        long time = GlobalScript.isSystemRecorder ? GlobalScript.sysRecMilliseconds : (cycleTag == null ? loopSw.ElapsedMilliseconds : GlobalScript.GetTagData(cycleTag));
        if (time < 0)
        {
            time = 0;
        }
        var cycleNo = time / loopCycle;
        var inCycle = time - cycleNo * loopCycle;
        var actions = unitSetting.actionSetting.actions;
        double travel = 0;
        var moving = false;
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            if (action.trg >= loopCycle)
            {
                continue;
            }
            var t = inCycle - action.trg;
            if (t < 0)
            {
                continue;
            }
            var curve = loopCurves[i];
            float pos = 0;
            if (!curve.getPosition(t, ref pos))
            {
                moving = true;
            }
            travel += pos;
            // 通信遅れ時間込みで終了IOをON（動作の終わりの delay 前から）
            var count = curve.actCurve.Count;
            if ((t >= count - delayTime) && (t < count))
            {
                var campos = camPosInfos.Find(d => d.end == actionIos[i].end);
                if (campos != null)
                {
                    campos.AdvanceAngle = true;
                }
            }
        }
        // 周長で割った余りで渡す（長時間運転でも精度が落ちないよう double で計算）
        var total = cycleNo * loopStrokeSum + travel;
        var loopMm = BacketLoopMm;
        var posMm = total;
        if (loopMm > 0.001f)
        {
            posMm %= loopMm;
            if (posMm < 0)
            {
                posMm += loopMm;
            }
        }
        SetBacketPosition((float)posMm);

        // 表示用
        isMoving = moving;
        nowTime = inCycle;
        nowPos = (float)posMm;
        if (time != loopPrvTime)
        {
            nowSpd = (float)((total - loopPrvTravel) / (time - loopPrvTime) * 1000);
        }
        loopPrvTravel = total;
        loopPrvTime = time;

        // 出力処理（終了IOは動作の終わりだけ ON）
        if (!GlobalScript.isSystemRecorder)
        {
            foreach (var campos in camPosInfos)
            {
                SetTagValue(campos.end, ref campos._EndOutput, campos.AdvanceAngle ? 1 : 0);
                campos.AdvanceAngle = false;
            }
        }
    }

    /// <summary>FixedUpdate
    /// タイマー処理。
    /// 判定（開始・完了IO）は Tick にまとめ、外部通信のシリンダは通信スレッドから呼ぶ（描画が止まっても PLC への応答が遅れない）。
    /// ここでは通信スレッドが動いていない時だけ Tick を呼び、判定が決めた位置を見た目に反映する
    /// </summary>
    // Update is called once per frame
//    protected override void MyFixedUpdate()
    protected override void FixedUpdate()
    {
        if (moveObject == null)
        {
            return;
        }
        if (actionIos == null)
        {
            actionIos = new();
        }
        if ((actionIos.Count == 0) || (actionCurve.actCurve == null))// || (actionCurve.actionIo == null))
        {
            RenewMoveDir();
        }
        if (isLoopAxis)
        {
            // 回り続ける軸は開始タグを待たずにサイクル時刻で動かす
            LoopAxisUpdate();
            return;
        }
        EnsureComTicker();
        var now = Stopwatch.GetTimestamp();
        bool wasMoving;
        float pos;
        Vector3 position;
        lock (logicLock)
        {
            if (!IsComTickAlive(now))
            {
                // 内部通信・バケット・記録再生、または通信スレッドが動いていない時はここで判定する
                Tick(now, false);
            }
            wasMoving = tickWasMoving;
            pos = tickPos;
            position = innerPosition;
            TrackFrameGap(now);
        }
        if (!isManual)
        {
            // マニュアルをやめたら、入れた位置は忘れる（タイムチャートの位置へ戻る。次にマニュアルにした時は今の位置から）
            manualPos = float.NaN;
        }
        else if (!float.IsNaN(manualPos) && !isBacket)
        {
            // マニュアルで入れた位置（タイムチャートの判定・IO はそのまま進む。見た目だけ入れた位置にする）
            position = ManualToPosition(manualPos);
        }

        // 見た目への反映
        try
        {
            if (exModeChange)
            {
                // 拡張機構モード変更時（ロード完了前はexScript未生成のためスキップ）
                if ((exScript != null) && (position != appliedPosition))
                {
                    appliedPosition = position;
                    exScript.SetExTarget(position);
                    ApplyChuckChildren(position);
                }
            }
            else if (isBacket)
            {
                // バケットは経路上の進みで動かす（判定もメインスレッド）
                if (wasMoving)
                {
                    MoveBacket(pos);
                    ApplyChuckChildren(position);
                }
            }
            else if (position != appliedPosition)
            {
                appliedPosition = position;
                if (isRotate)
                {
                    // 回転動作
                    moveObject.transform.localEulerAngles = position;
                }
                else
                {
                    // 直線動作
                    moveObject.transform.localPosition = position;
                }
                ApplyChuckChildren(position);
            }
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.Log($"エラー：ユニット名「{unitSetting.name}」: {ex.Message}");
        }

        // 位置取得
        if (isRotate)
        {
            // 回転動作
            nowPos = Vector3.Distance(Vector3.zero, moveObject.transform.localEulerAngles);
        }
        else
        {
            // 直線動作
            nowPos = Vector3.Distance(Vector3.zero, moveObject.transform.localPosition) * Thousand;
        }
        // 速度算出
        if (nowTime - prvTime > 0)
        {
            nowSpd = (nowPos - prvPos) / (nowTime - prvTime) * 1000;
        }

        // 前回データ保持
        prvTime = nowTime;
        prvPos = nowPos;
    }

    /// <summary>動かせないチャックの子ユニットを知らせたか（1 回だけ出す）</summary>
    private bool chuckChildWarned;

    private void WarnChuckChild(ChuckUnit child)
    {
        if (chuckChildWarned)
        {
            return;
        }
        chuckChildWarned = true;
        var why = (child?.setting == null) ? "ユニットが見つかりません" : "動作部（moveObject）がありません";
        UnityEngine.Debug.LogWarning($"チャックの子ユニット {child?.name} を動かせないので飛ばします（{why}）。親：{name}");
    }

    /// <summary>
    /// チャックの子ユニットを動かす
    /// </summary>
    private void ApplyChuckChildren(Vector3 position)
    {
        if (chuckSetting?.children == null)
        {
            return;
        }
        if (isRotate)
        {
            // 回転動作
            foreach (var child in chuckSetting.children)
            {
                if (child?.setting?.moveObject == null)
                {
                    // 子ユニットが見つからない・動作部が無い（ChuckChildUnits と同じく飛ばす）
                    WarnChuckChild(child);
                    continue;
                }
                child.setting.moveObject.transform.localEulerAngles = (exModeChange ? position : moveObject.transform.localEulerAngles) * child.dir * child.rate + child.offset * moveDir;
            }
        }
        else
        {
            // 直線動作
            foreach (var child in chuckSetting.children)
            {
                if (child?.setting?.moveObject == null)
                {
                    // 子ユニットが見つからない・動作部が無い（ChuckChildUnits と同じく飛ばす）
                    WarnChuckChild(child);
                    continue;
                }
                child.setting.moveObject.transform.localPosition = (exModeChange ? position : moveObject.transform.localPosition) * child.dir * child.rate + child.offset * moveDir / Thousand;
            }
        }
    }

    /// <summary>
    /// 判定（開始・完了IO・位置）。logicLock の中で呼ぶ。
    /// メインスレッド（FixedUpdate）と通信スレッドのどちらから呼ばれても同じ処理（内部と外部で処理をそろえる）。
    /// 通信スレッドからは Unity の機能（Transform・タグの引き当て）を使わない
    /// </summary>
    /// <param name="now">呼んだ時刻（Stopwatch.GetTimestamp）</param>
    /// <param name="onComThread">通信スレッドからか</param>
    private void Tick(long now, bool onComThread)
    {
        // 動きの時刻（エミュレータと時間を合わせている間は仮想時間）。now は応答時間の計測（実時間）に使う
        var simNow = SimClock.Now;
        tickWasMoving = isMoving;
        if (!isMoving)
        {
            // 経過時間クリア
            nowTime = 0;
            // トリガ更新
            for (int i = 0; i < actionIos.Count; i++)
            {
                actionIos[i].RenewTrigger(ReadTag(actionIos[i].start, ref actionIos[i]._StartInput, onComThread));
            }
            // 入力I/Oチェック
            for (int i = 0; i < actionIos.Count; i++)
            {
                if (actionIos[i].isTrigger)
                {
                    // 動作開始トリガ検出中（開始時刻＝この判定の時刻。通信スレッドなら受信の直後）
                    startTs = simNow;
                    // 目標座標と現在座標の距離をストロークとして動作曲線を作成する
                    if (!Generate_ST_Curve(i))
                    {
                        // 到達済み
                        continue;
                    }
                    isMoving = true;
                    // 動作曲線は 0 から始まる
                    travelLastPos = 0f;
                    BeginResponseLog(now);
                    break;
                }
            }
            timeOffset = GlobalScript.isSystemRecorder ? GlobalScript.sysRecMilliseconds : (cycleTag == null ? 0 : GlobalScript.GetTagData(cycleTag));
        }
        else
        {
            // 経過測定
            nowTime = (GlobalScript.isSystemRecorder ? GlobalScript.sysRecMilliseconds : (cycleTag == null ? (simNow - startTs) * 1000 / SimClock.Frequency : GlobalScript.GetTagData(cycleTag))) - timeOffset;
            // 通信遅れ時間込みで終了IOをON
            if (nowTime >= actionCurve.actCurve.Count - delayTime)
            {
                // 進角指令
                var campos = camPosInfos.Find(d => d.end == actionCurve.actionIo.end);
                if (campos != null)
                {
                    campos.AdvanceAngle = true;
                }
                if ((responseLog != null) && (responseLog.onTs == 0))
                {
                    responseLog.onTs = now;
                }
            }
            // 位置取得
            float pos = 0;
            var isEnd = actionCurve.getPosition(nowTime, ref pos);
            // 動作曲線の上で進んだ距離をためる（コンベアの送り。見た目の位置の跳びは入れない）
            travelAccum += Math.Abs(pos - travelLastPos);
            travelLastPos = pos;
            if (isEnd)
            {
                // 動作終了
                if (actionCurve.isContinue)
                {
                    // 継続動作ならインターロック
                    isMoving = ReadTag(actionCurve.actionIo.end, ref actionCurve.actionIo._StartInput, onComThread) != 0;
                }
                else
                {
                    isMoving = false;
                }
            }
            // バケットは innerPosition を使わない（経路上の進みで動かす。拡張機構モード変更時は使う）
            if (exModeChange || !isBacketLogic)
            {
                if (isEnd)
                {
                    innerPosition = isRotate ? actionCurve.targetPos * Thousand : actionCurve.targetPos;
                }
                else
                {
                    innerPosition = isRotate ? actionCurve.startPos * Thousand + pos * moveDir : actionCurve.startPos + pos * moveDir / Thousand;
                }
            }
            tickPos = pos;
        }

        // 出力処理
        if (!GlobalScript.isSystemRecorder)
        {
            foreach (var campos in camPosInfos)
            {
                float dist = 0;
                if (isRotate)
                {
                    dist = Vector3.Distance(campos.Position * Thousand, innerPosition) % 360;
                }
                else
                {
                    dist = Vector3.Distance(campos.Position, innerPosition) * Thousand;
                }
                WriteTag(campos.end, ref campos._EndOutput, campos.AdvanceAngle ? 1 : (dist <= 1 ? 1 : 0), onComThread);
                campos.AdvanceAngle = false;
            }
        }
        CheckResponseLog(now);
    }

    /// <summary>
    /// タグを読む。通信スレッドからは引き当て済みのタグの値だけを読む（引き当て・破棄の確認は Unity の機能のため）
    /// </summary>
    private int ReadTag(string tag, ref TagInfo tagInfo, bool onComThread)
    {
        if (!onComThread)
        {
            return GetTagValue(tag, ref tagInfo);
        }
        // KssBaseScript.GetTagValue の、引き当て済みの時と同じ読み方。
        // TagInfo は ScriptableObject なので、== null（Unity の比較）は使わず参照で比べる
        bool hasBit = ParseBitNo(tag, out int bitNo, out int colon);
        if (!ReferenceEquals(tagInfo, null))
        {
            if (hasBit)
            {
                return (tagInfo.Value >> bitNo) & 1;
            }
            return tagInfo.isFloat ? (int)(tagInfo.fValue * 1000000f) : tagInfo.Value;
        }
        // 数値指定（常に ON 等）
        if (hasBit)
        {
            tag = tag.Substring(0, colon);
        }
        return int.TryParse(tag, out var value) ? value : 0;
    }

    /// <summary>
    /// タグに書く。通信スレッドからは引き当て済みのタグにだけ書く
    /// </summary>
    private void WriteTag(string tag, ref TagInfo tagInfo, int value, bool onComThread)
    {
        if (!onComThread)
        {
            SetTagValue(tag, ref tagInfo, value);
            return;
        }
        // KssBaseScript.SetTagValue の、引き当て済みの時と同じ書き方
        if (ReferenceEquals(tagInfo, null))
        {
            return;
        }
        if (ParseBitNo(tag, out int bitNo, out _))
        {
            SetTagBit(tagInfo, bitNo, value == 1);
        }
        else
        {
            tagInfo.Value = value;
        }
    }

    /// <summary>
    /// 外部通信のシリンダなら、判定を通信スレッドに登録する（メインスレッド）。
    /// 回り続ける軸・バケット（経路上の進みを差分で積むため、描画と一緒に回す）・記録再生は登録しない
    /// </summary>
    private void EnsureComTicker()
    {
        if ((comTickerCom != null) || comTickerChecked || !GlobalScript.isLoaded)
        {
            return;
        }
        comTickerChecked = true;
        if (isLoopAxis || (isBacket && !exModeChange) || GlobalScript.isSystemRecorder)
        {
            return;
        }
        lock (logicLock)
        {
            // 通信スレッドからはタグを引き当てられないので、ここで済ませておく（完了IOは RenewMoveDir で引き当て済み）
            ComProtocolBase com = null;
            foreach (var io in actionIos)
            {
                GetTagValue(io.start, ref io._StartInput);
                if ((com == null) && (io._StartInput != null))
                {
                    com = ComProtocolBase.FindByTag(io._StartInput);
                }
            }
            if (com == null)
            {
                // 内部通信（ComInner）等。今まで通り FixedUpdate で判定する
                return;
            }
            comTicker ??= TickFromComThread;
            comTickerCom = com;
            lastComTickTs = 0;
            com.AddTicker(comTicker);
        }
    }

    /// <summary>
    /// 通信スレッドへの登録を外す
    /// </summary>
    private void RemoveComTicker()
    {
        if ((comTickerCom != null) && (comTicker != null))
        {
            comTickerCom.RemoveTicker(comTicker);
        }
        comTickerCom = null;
        comTickerChecked = false;
        lastComTickTs = 0;
    }

    /// <summary>
    /// 通信スレッドから呼ばれる判定
    /// </summary>
    private void TickFromComThread(long now)
    {
        lock (logicLock)
        {
            if (comTickerCom == null)
            {
                // 登録を外した後に呼ばれた
                return;
            }
            lastComTickTs = now;
            Tick(now, true);
        }
    }

    /// <summary>
    /// 通信スレッドが判定を回しているか（最後に回してから 0.5 秒以内）。
    /// 未接続で接続待ちが長い時などは FixedUpdate 側で判定する（同じ判定なのでどちらが回しても結果は同じ）
    /// </summary>
    private bool IsComTickAlive(long now)
    {
        return (comTickerCom != null) && (lastComTickTs != 0) && ((now - lastComTickTs) < Stopwatch.Frequency / 2);
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        lock (logicLock)
        {
            RemoveComTicker();
        }
    }

    /// <summary>
    /// 応答遅れの計測開始（外部通信の開始IOで動き出した時。内部通信・記録再生では測らない）。logicLock の中で呼ぶ
    /// </summary>
    private void BeginResponseLog(long now)
    {
        responseLog = null;
        if (GlobalScript.isSystemRecorder)
        {
            return;
        }
        // 完了IOは判定と同じく、作った波形の動作IOで見る
        // 通信スレッドからも呼ぶので、Unity の == null は使わず参照で比べる
        var io = actionCurve.actionIo;
        if (io == null)
        {
            return;
        }
        var startCom = ReferenceEquals(io._StartInput, null) ? null : ComProtocolBase.FindByTag(io._StartInput);
        var campos = camPosInfos.Find(d => d.end == io.end);
        var endCom = ((campos == null) || ReferenceEquals(campos._EndOutput, null)) ? null : ComProtocolBase.FindByTag(campos._EndOutput);
        if ((startCom == null) || (endCom == null) || (startCom.lastRecvStartTs == 0))
        {
            return;
        }
        responseLog = new ResponseLog
        {
            startCom = startCom,
            endCom = endCom,
            recvTs = startCom.lastRecvStartTs,
            detectTs = now,
            expectedMs = Math.Max(0f, actionCurve.actCurve.Count - delayTime),
            start = io.start,
            end = io.end,
        };
    }

    /// <summary>
    /// FixedUpdate の間隔を記録する（応答遅れのログに出す）。logicLock の中で呼ぶ
    /// </summary>
    private void TrackFrameGap(long now)
    {
        var gapMs = prvFixedTs == 0 ? 0f : (float)((now - prvFixedTs) * 1000.0 / Stopwatch.Frequency);
        prvFixedTs = now;
        if (responseLog != null)
        {
            responseLog.maxGapMs = Math.Max(responseLog.maxGapMs, gapMs);
        }
    }

    /// <summary>
    /// 応答遅れの計測。完了IOを ON にした後の送信が終わったら、予定より遅れた分をログに出す。logicLock の中で呼ぶ
    /// </summary>
    private void CheckResponseLog(long now)
    {
        if ((responseLog == null) || (responseLog.onTs == 0))
        {
            return;
        }
        var com = responseLog.endCom;
        if (com.lastSendStartTs <= responseLog.onTs)
        {
            // まだ ON を送っていない（送信が無いまま 10 秒経ったらやめる）
            if ((now - responseLog.onTs) > Stopwatch.Frequency * 10)
            {
                responseLog = null;
            }
            return;
        }
        if (com.lastSendDoneTs < com.lastSendStartTs)
        {
            // 別の通信スレッドが送信の時刻を書き換えている途中（開始だけ新しい）。次の判定で測る
            return;
        }
        var log = responseLog;
        responseLog = null;
        double ToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        var totalMs = ToMs(com.lastSendDoneTs - log.recvTs);
        var lateMs = totalMs - log.expectedMs;
        // 画面（Direct Com Info）用に毎回足す。ログは遅れた時だけ
        ResponseStats.Add(unitSetting.name, log.end, log.expectedMs, (float)totalMs);
        if (lateMs < ResponseLogThresholdMs)
        {
            return;
        }
        var detectMs = ToMs(log.detectTs - log.recvTs);
        var onLateMs = ToMs(log.onTs - log.detectTs) - log.expectedMs;
        var sendMs = ToMs(com.lastSendDoneTs - log.onTs);
        UnityEngine.Debug.Log($"[応答遅れ] {unitSetting.name}: 開始IO「{log.start}」を受けてから完了IO「{log.end}」を送るまで {totalMs:0}ms" +
            $"（予定 {log.expectedMs:0}ms より {lateMs:0}ms 遅い。内訳：開始に気づくまで {detectMs:0}ms・完了ONの遅れ {onLateMs:0}ms・" +
            $"ONから送信完了まで {sendMs:0}ms・フレームの最大間隔 {log.maxGapMs:0}ms・判定 {(comTickerCom != null ? "通信スレッド" : "フレーム")}）");
    }

    /// <summary>
    /// STカーブ作成
    /// </summary>
    /// <param name="action"></param>
    bool Generate_ST_Curve(int index)
    {
        float st = 0;
        var startPos = Vector3.zero;
        var targetPos = Vector3.zero;
        var timeMode = unitSetting.actionSetting.acl == 1;
        float prevEndSpeed = 0f, prevSign = 0f, chainEnd = 0f;
        for(var i = 0; i < actionIos.Count; i++)
        {
            var nowIndex = (index + i) % actionIos.Count;
            var nextIndex = (index + i + 1) % actionIos.Count;
            var action = unitSetting.actionSetting.actions[nowIndex];
            var actionIo = actionIos[nowIndex];
            if (i == 0)
            {
                // 初回
                targetPos = action.targetPos.ToUnity();
                if (isRotate)
                {
                    // 回転動作
                    startPos = innerPosition / Thousand;
                    var prvIndex = (index + actionIos.Count - 1) % actionIos.Count;
                    var diff = (startPos - unitSetting.actionSetting.actions[prvIndex].targetPos.ToUnity()) * Thousand;
                    if ((int)Math.Round(diff.x + diff.y + diff.z) % 360 == 0)
                    {
                        // 前回の目標位置と一致しているので前回の目標位置を使用
                        startPos = unitSetting.actionSetting.actions[prvIndex].targetPos.ToUnity();
                    }
                }
                else if (IsWrapAxis)
                {
                    // 同じ向きに回り続ける直動（フィーダーなど）：動作の開始位置から（前の動作の終わりとは周回の長さだけ違う同じ所）
                    startPos = action.startPos.ToUnity();
                }
                else
                {
                    // 直線動作
                    startPos = innerPosition;
                }
                st = Vector3.Distance(targetPos, startPos) * Thousand;
                if (isBacketLogic)
                {
                    // バケットは周回するので、目標位置の差ではなく各動作のストローク（進む量）で動かす
                    st = Math.Abs(action.stroke);
                }
                if (isRotate)
                {
                    // 回転系は360°で正規化
                    st = (int)Math.Round(st) % 360;
                }
            }
            else
            {
                // 連続動作時（同じ向きに回り続ける直動は、動作の開始位置から）
                startPos = IsWrapAxis ? action.startPos.ToUnity() : targetPos;
                targetPos = action.targetPos.ToUnity();
                st = Vector3.Distance(targetPos, startPos) * Thousand;
                if (isBacketLogic)
                {
                    // バケットは周回するので各動作のストロークで動かす。
                    // （目標位置の差で測ると、同じ目標が続く連続動作（例：毎回 30mm 進む）が 0 になり、
                    //   下の「動作なし」で波形の作成ごと止まって全く動かなかった）
                    st = Math.Abs(action.stroke);
                }
            }
            if (st <= 0.001)
            {
                // 0.1m以下は動作なし
                return false;
            }
            var direction = (action.targetPos.ToUnity() - startPos).normalized;
            if (isBacketLogic)
            {
                // バケットの向きは外部動作と同じく dir を掛けない（基本が正転。ストロークの符号だけ見る）。
                // 目標位置は dir 込みなので、dir=-1 だと値が減り続け、MoveBacket が毎フレーム「折り返し」と
                // 判定して位置を積み上げてしまう（逆向きの判定が一度も成立しない）
                if (action.stroke < 0)
                {
                    st = -st;
                }
            }
            else if (direction.x + direction.y + direction.z < 0)
            {
                // 逆転
                st = -st;
            }
            // 前の動作が減速 0 で、止まらずに同じ向きへ続く時は、その速度を保ったまま始める
            var hold = HoldSpeed(i, prevEndSpeed, prevSign, st, action);
            var curve = actionCurveInfos.Find(d => d.startPos == startPos && d.targetPos == targetPos && d.startSpeed == hold);
            if (curve == null)
            {
                // 波形作成
                curve = new ActionCurveInfo();
                curve.CreateCurve(action, startPos, st, actionIo, hold, timeMode);
                actionCurveInfos.Add(curve);
            }
            if (i == 0)
            {
                actionCurve.isContinue = false;
                actionCurve.startPos = startPos;
                actionCurve.actionIo = actionIo;
                actionCurve.offset = exModeChange ? 0 : action.offset;
                actionCurve.actCurve.Clear();
                actionCurve.actCurve.AddRange(curve.actCurve);
                chainEnd = st;
            }
            else
            {
                // 速度を保つ時は、前の動作の正確な終点から続ける（減速 0 の最後の点は終点の 1 ms 手前の位置）
                var endPoint = (hold > 0f) ? chainEnd : actionCurve.actCurve[actionCurve.actCurve.Count - 1];
                chainEnd = endPoint + st;
                // 停止時間分追加
                for(var j = 0; j < action.stop * Thousand; j++)
                {
                    actionCurve.actCurve.Add(endPoint);
                }
                // 動作追加
                foreach (var tmp in curve.actCurve)
                {
                    actionCurve.actCurve.Add(tmp + endPoint);
                }
            }
            // 完了時に getPosition が返す最終位置(st)を複合カーブの終端値に合わせる
            // ※未設定(0)のままだと完了フレームで pos=0 が返り、バケット軸は最終サンプル〜終端の移動量を毎サイクル取りこぼして徐々にずれる
            actionCurve.st = actionCurve.actCurve[actionCurve.actCurve.Count - 1];
            actionCurve.targetPos = targetPos;
            prevEndSpeed = curve.endSpeed;
            prevSign = Math.Sign(st);
            if (!unitSetting.actionSetting.actions[nextIndex].isContinue)
            {
                break;
            }
            actionCurve.isContinue = true;
        }
        return true;
    }

    /// <summary>
    /// キャンバス表示用データ作成
    /// </summary>
    public override void RenewCanvasValues()
    {
        base.RenewCanvasValues();
        dctDispValue["Status"] = new CanvasValue
        {
            value = isMoving ? "Run" : "Stop"
        };
        dctDispValue["Time"] = new CanvasValue
        {
            value = nowTime,
            unit = "msec"
        };
        dctDispValue["Position"] = new CanvasValue
        {
            value = nowPos,
            format = "0.0",
            unit = "mm"
        };
        dctDispValue["Speed"] = new CanvasValue
        {
            value = nowSpd,
            format = "0.0",
            unit = "mm/sec"
        };
    }
}
