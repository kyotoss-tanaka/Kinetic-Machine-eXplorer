using System;
using System.Collections.Generic;
using Kmx.Core.Math3D;
using Kmx.Core.Settings;
using Mathf = Kmx.Core.Math3D.KMath;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.Core.Motion
{
    /// <summary>
    /// 動作の曲線（1 ms ごとの進み。2026-12-13 Unity の MotionInternal.ActionCurveInfo から、動きを変えずに移した。動作の IO は呼ぶ側が持つ）
    /// </summary>
    public class ActionCurve
    {
        protected const float Thousand = MotionPlan.Thousand;
        protected const float Million = MotionPlan.Million;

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
        /// 連続動作
        /// </summary>
        public bool isContinue;

        /// <summary>
        /// 位置取得
        /// </summary>
        public bool getPosition(float time, ref float pos)
        {
            if (time >= actCurve.Count - 1)
            {
                pos = st;
                return true;
            }
            else if (time <= 0)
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
        public void CreateCurve(UnitAction action, Vector3 pos, float st, float v0 = 0f, bool timeMode = true)
        {
            startSpeed = 0f;
            endSpeed = 0f;
            this.st = st;
            startPos = pos;
            targetPos = action.targetPos;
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
    /// 内部の動作（MotionInternal）の位置の計算（エンジンに依らない所。2026-12-13 Unity の MotionInternal から、動きを変えずに移した）。
    /// 位置の表し方：innerPosition は直動がローカルの m、回転が °。動作の targetPos・startPos はどちらも設定の値 ÷ 1000（直動 m、回転 ° ÷ 1000）。
    /// タグ・通信・見た目に当てる所は呼ぶ側（Unity は MotionInternal）
    /// </summary>
    public static class MotionPlan
    {
        public const float Thousand = 1000f;
        public const float Million = 1000000f;

        /// <summary>
        /// 動作 1 つの、読み込みの後に決める値（RenewMoveDir の分）：目標・開始位置、加速・減速の時間、最高速度、加速度・減速度、時間設定に変えたか。
        /// armRadiusMm＝回転の軸の腕の長さ [mm]（回転で加速度が G の時だけ呼ぶ）。log・warn＝ログ（文は Unity と同じ）
        /// </summary>
        public static void Derive(UnitAction action, UnitActionSetting setting, string unitName, Vector3 moveDir, bool exModeChange, bool isRotate,
            Func<float> armRadiusMm, Action<string> log, Action<string> warn)
        {
            if (exModeChange)
            {
                // 出力モード変更時は拡張機構側で回転方向とオフセットが自動で計算
                action.targetPos = moveDir * action.target;
            }
            else
            {
                action.targetPos = moveDir * (action.target * action.dir + action.offset);
            }
            action.targetPos = action.targetPos / Thousand;
            // 開始位置（目標 − ストローク）。同じ向きに回り続ける軸は、前の動作の終わりではなくここから動く
            var startValue = action.target - action.stroke;
            action.startPos = (exModeChange ? moveDir * startValue : moveDir * (startValue * action.dir + action.offset)) / Thousand;

            // 基本動作設定
            if (setting.acl == 1)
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
                    warn?.Invoke($"[動作] {unitName}「{action.startName}→{action.endName}」: 加速 {action.acl}ms＋減速 {action.dcl}ms が動作時間 {moveMs:0}ms より長いため、" +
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
                if (setting.acl == 2)
                {
                    // 角加速度（deg/s²。直動は mm/s²）で指定（KMXTool のユニットの加減速の指定。図面の「Am=8639deg/s^2」）：そのまま使う
                    action.aclVal = action.acl;
                    action.dclVal = action.dcl;
                }
                else if (isRotate)
                {
                    // 回転の軸の加速度（G）は、腕の先の加速度とみなす（田中さん 12/7）。
                    // 角加速度 [°/s²] = G × 9800 mm/s² ÷ 腕の長さ [mm] × 180/π（腕の長さ＝回転の中心から、この軸で回る部品の一番遠い所まで）
                    var armMm = armRadiusMm != null ? armRadiusMm() : 0f;
                    if (armMm > 1f)
                    {
                        var toDeg = Mathf.Rad2Deg / armMm;
                        action.aclVal = action.acl * 9800 * toDeg;
                        action.dclVal = action.dcl * 9800 * toDeg;
                        if ((action.acl > 0) || (action.dcl > 0))
                        {
                            log?.Invoke($"[動作] {unitName}「{action.startName}→{action.endName}」: 回転の加速度 {action.acl}G・減速度 {action.dcl}G を腕の先（回転の中心から {armMm:0} mm）の加速度とみなし、" +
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
                            warn?.Invoke($"[動作] {unitName}: 回転の腕の長さが取れないので、加速度 {action.acl}G を使わず加減速なしで動かします");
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
                var invAcl = action.aclVal > 0 ? 1 / action.aclVal : 0f;
                var invDcl = action.dclVal > 0 ? 1 / action.dclVal : 0f;
                float a = -(invAcl + invDcl);
                float b = 2 * action.time;
                float c = -2 * Math.Abs(action.stroke);
                float discriminant = Discriminant(a, b, c);

                if ((invAcl == 0f) && (invDcl == 0f))
                {
                    // 加減速なし：全体を一定速度（ストローク÷時間）で動かす
                    action.velocity = action.time > 0 ? Math.Abs(action.stroke) / action.time : 0f;
                    action.aclTime = 0f;
                    action.dclTime = 0f;
                }
                else if (discriminant > 0)
                {
                    // 実数解
                    action.velocity = QuadraticFormulaReal(discriminant, a, b, c);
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
                        warn?.Invoke($"[動作] {unitName}「{action.startName}→{action.endName}」: 加速度 {action.acl}G / 減速度 {action.dcl}G では " +
                            $"{Math.Abs(action.stroke)}mm を {action.time * Thousand:0}ms で動けないため、加速 {action.aclTime:0}ms・減速 {action.dclTime:0}ms" +
                            $"（約 {action.aclVal / 9800f:0.00}G）で動かします");
                    }
                }
            }
        }

        /// <summary>判別式 b² − 4ac（Unity の CommonFunction.Discriminant と同じ）</summary>
        public static float Discriminant(float a, float b, float c)
        {
            float result = b * b - 4 * a * c;
            return result;
        }

        /// <summary>二次方程式のプラスの解（Unity の CommonFunction.QuadraticFormula_Real と同じ）</summary>
        public static float QuadraticFormulaReal(float discriminant, float a, float b, float c)
        {
            return (-b + Mathf.Sqrt(discriminant)) / (2 * a);
        }

        /// <summary>
        /// 位置（innerPosition と同じ表し方）のうち、動く向きの成分
        /// </summary>
        public static float ValueOf(Vector3 moveDir, Vector3 position)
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
        /// 連続動作で、前の動作の終わりの速度を保って始めるか（保つならその速度 [/ms]、保たないなら 0）。
        /// 前が減速 0（台形・MS）で、間に止まる時間が無く、同じ向きへ動く時だけ保つ（向きが変わる時は一度止まる）
        /// </summary>
        public static float HoldSpeed(int chainIndex, float prevEndSpeed, float prevSign, float st, UnitAction action)
        {
            if ((chainIndex == 0) || (prevEndSpeed <= 0f) || (action.stop > 0) || (st == 0f) || (Math.Sign(st) != (int)prevSign))
            {
                return 0f;
            }
            return prevEndSpeed;
        }

        /// <summary>
        /// index の動作（と続く連続動作）の曲線を作る（Unity の Generate_ST_Curve と同じ作り方。バケットは除く）。
        /// inner＝今の位置（innerPosition と同じ表し方）。isWrapAxis＝同じ向きに回り続ける直動の軸
        /// </summary>
        public static bool Chain(IReadOnlyList<UnitAction> actions, int index, Vector3 inner, bool isRotate, bool isWrapAxis, bool timeMode,
            out List<float> curve, out Vector3 startPos, out Vector3 targetPos)
        {
            curve = new List<float>();
            startPos = Vector3.zero;
            targetPos = Vector3.zero;
            var n = actions.Count;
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
                    targetPos = action.targetPos;
                    if (isRotate)
                    {
                        segStart = inner / Thousand;
                        var prvIndex = (index + n - 1) % n;
                        var diff = (segStart - actions[prvIndex].targetPos) * Thousand;
                        if ((int)Math.Round(diff.x + diff.y + diff.z) % 360 == 0)
                        {
                            segStart = actions[prvIndex].targetPos;
                        }
                    }
                    else if (isWrapAxis)
                    {
                        segStart = action.startPos;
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
                    segStart = isWrapAxis ? action.startPos : targetPos;
                    targetPos = action.targetPos;
                    st = Vector3.Distance(targetPos, segStart) * Thousand;
                }
                if (st <= 0.001)
                {
                    return false;
                }
                var direction = (action.targetPos - segStart).normalized;
                if (direction.x + direction.y + direction.z < 0)
                {
                    st = -st;
                }
                // 前の動作が減速 0 で、止まらずに同じ向きへ続く時は、その速度を保ったまま始める
                var hold = HoldSpeed(i, prevEndSpeed, prevSign, st, action);
                var c = new ActionCurve();
                c.CreateCurve(action, segStart, st, hold, timeMode);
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
        /// 動作設定どおりに動いたとして、1 サイクル分の位置（innerPosition と同じ表し方）を 1 ms 刻みで作る（2 サイクル作り、2 サイクル目を返す）。
        /// 各動作は開始時刻 trg で始まり、前の動作が終わっていなければ終わってから始める。cycleMs＝ユニットのサイクル（0 以下は呼ぶ側で除く）。
        /// spans に、2 サイクル目の中で動いている区間（[始まり ms, 終わり ms, 動作の番号]）を足す（null なら足さない）
        /// </summary>
        public static Vector3[] BuildCycle(IReadOnlyList<UnitAction> actions, int cycleMs, Vector3 inner, Vector3 moveDir, bool isRotate, bool isWrapAxis, bool timeMode,
            List<int[]> spans)
        {
            var positions = new Vector3[cycleMs];
            var moving = false;
            List<float> curve = null;
            Vector3 cStart = Vector3.zero, cTarget = Vector3.zero;
            long startT = 0;
            var pending = new Queue<int>();
            var movingIndex = -1;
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
                        if (Chain(actions, i, inner, isRotate, isWrapAxis, timeMode, out curve, out cStart, out cTarget))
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
            return positions;
        }

        /// <summary>
        /// 可動範囲（設定の位置の単位。直動 mm・回転 °）を位置の値（直動はローカルの m、回転は °）にする。目標位置と同じく、位置 × 向き ＋ オフセット。
        /// モード変更の軸は出力側（÷1000）。向き・オフセットは最初の動作の物（動作が無ければ設定の物）
        /// </summary>
        public static bool StrokeToPosition(UnitActionSetting s, float lo, float hi, bool exModeChange, bool isRotate, out float min, out float max)
        {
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
    }
}
