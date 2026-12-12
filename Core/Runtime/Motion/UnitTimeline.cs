using System;
using System.Collections.Generic;
using Kmx.Core.Math3D;
using Kmx.Core.Settings;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.Core.Motion
{
    /// <summary>
    /// 内部の動作（Unity の MotionInternal）の位置を、可動部のローカルの値にする（2026-12-14。Unity と Godot で同じ計算にするため）。
    /// 計算の丸め方は MotionPlan と同じ（Fp。2 つ以上の演算がある式は明示の double、入れる所に (float)）
    /// </summary>
    public static class UnitPose
    {
        /// <summary>
        /// 動作の軸（UnitActionSetting.axis）→ 動く向き（AxisMotionBase.RenewMoveDir と同じ。0＝X、1＝Y（上）、2＝Z（前）。
        /// ほかの値は Unity では前の向きのまま変えないが、ここでは zero）
        /// </summary>
        public static Vector3 MoveDirOf(int axis)
        {
            switch (axis)
            {
                case 0:
                    return Vector3.right;
                case 1:
                    return Vector3.up;
                case 2:
                    return Vector3.forward;
                default:
                    return Vector3.zero;
            }
        }

        /// <summary>
        /// 位置（innerPosition と同じ表し方）を可動部に当てる時のローカルの値。
        /// 回転の軸は localEulerAngles＝position（度。ローカルの位置は変えない）、直動の軸は localPosition＝position（m。ローカルの回転は変えない）
        /// </summary>
        public readonly struct Local
        {
            /// <summary>回転の軸か（true なら Euler・Rotation を当てる、false なら Position を当てる）</summary>
            public readonly bool isRotate;
            /// <summary>直動の軸の localPosition [m]</summary>
            public readonly Vector3 position;
            /// <summary>回転の軸の localEulerAngles [度]（Unity はこれをそのまま入れる）</summary>
            public readonly Vector3 euler;
            /// <summary>
            /// 回転の軸の localRotation（Quat.Euler(euler)。Unity の Quaternion.Euler は Unity の中（C++）の計算なので、ビットまでは同じとは限らない。
            /// 差は float の丸めの程度）
            /// </summary>
            public readonly Quat rotation;

            public Local(bool isRotate, Vector3 position, Vector3 euler, Quat rotation)
            {
                this.isRotate = isRotate;
                this.position = position;
                this.euler = euler;
                this.rotation = rotation;
            }
        }

        /// <summary>位置を可動部のローカルの値にする（MotionInternal.FixedUpdate の「見た目への反映」と同じ）</summary>
        public static Local LocalOf(bool isRotate, Vector3 position)
        {
            return isRotate
                ? new Local(true, Vector3.zero, position, Quat.Euler(position))
                : new Local(false, position, Vector3.zero, Quat.identity);
        }

        /// <summary>
        /// 回転の軸に localEulerAngles を入れてから読み返した値（0〜360°。Unity は入れた値を Quaternion にして持ち、読む時に角度に戻す）。
        /// チャックの子は、親の可動部のこの値から作る（exModeChange の時を除く）。
        /// Unity の読み返しは Unity の中（C++）の計算なので、Quat.eulerAngles とビットまで同じとは限らない。
        /// Unity で使う時は、Transform から読んだ値をそのまま ChuckChild に渡す
        /// </summary>
        public static Vector3 ReadBack(bool isRotate, Vector3 position)
        {
            return isRotate ? Quat.Euler(position).eulerAngles : position;
        }

        /// <summary>
        /// チャックの子（ChuckUnitInfo.json の子のユニット）の可動部のローカルの値（MotionInternal.ApplyChuckChildren と同じ）。
        /// 回転：(exModeChange ? position : 親の localEulerAngles) × dir × rate ＋ offset × moveDir（度）。
        /// 直動：(exModeChange ? position : 親の localPosition) × dir × rate ＋ offset × moveDir ÷ 1000（m。offset は mm）。
        /// parentLocal＝親の可動部から読んだ今の値（回転は ReadBack と同じ 0〜360° の値）。掛ける順は Unity と同じ（左から 1 つずつ）
        /// </summary>
        public static Vector3 ChuckChild(Vector3 parentLocal, Vector3 position, int dir, float rate, int offset, Vector3 moveDir, bool isRotate, bool exModeChange)
        {
            var v = exModeChange ? position : parentLocal;
            if (isRotate)
            {
                return v * dir * rate + offset * moveDir;
            }
            return v * dir * rate + offset * moveDir / MotionPlan.Thousand;
        }

        /// <summary>
        /// Unity の Vector3 の == と同じ（差の長さの 2 乗が 1e-10 より小さければ同じ）。
        /// Unity は位置が変わった時だけ可動部に当てる（MotionInternal.appliedPosition）ので、わずかな動きは当てない
        /// </summary>
        public static bool SameAsUnity(Vector3 a, Vector3 b)
        {
            float dx = (float)(a.x - b.x);
            float dy = (float)(a.y - b.y);
            float dz = (float)(a.z - b.z);
            return (double)dx * dx + (double)dy * dy + (double)dz * dz < (double)(Vec3.kEpsilon * Vec3.kEpsilon);
        }
    }

    /// <summary>
    /// 内部の時計（ComInner）で動く時の、1 つの機番のユニットの位置を、物理の 1 ステップごとに進める（2026-12-14）。
    /// Unity の ComInner.RenewData（時刻・I/O のタイミング・動作の開始タグと完了タグのやり取り）と、
    /// MotionInternal.Tick（開始タグを見て曲線を作る・曲線の経過時間・完了タグ）を、そのまま写した物。
    /// 再生を始めた時からの実際の動き（1 サイクル目の、予定の時刻の後の最初のステップで始まる所も）を同じに出す。
    ///
    /// 刻み：Unity と同じく、1 ステップで fixedDeltaTime × 1000 × timeRate ms を足し、整数 ms で進める（端数は持ち越す）。
    /// 時間のメニューと同じ操作：timeRate（速さ）・isStop（止める）・step（Prev／Next。次の Step で時刻に足す ms。負で戻す）は、Step の間でいつ変えてもよい。
    /// 意味は ComInner.RenewData と同じ（step がある時はそのステップだけ端数を足さない・端数はそのまま。止めてもユニットの判定は回る。時刻が戻った時は予定の時刻を決め直す）。
    /// 今の KMX は fixedDeltaTime ≒ 0.02（20 ms）。1 ms にするなら 0.001 を渡す。
    ///
    /// 順：Unity では ComInner と各ユニットの FixedUpdate の順が決めてない（[DefaultExecutionOrder] が無い）。
    /// ComInner が先なら、開始タグが ON になったステップでユニットが見つける。ユニットが先なら次のステップで見つけ、曲線が 1 ステップ遅れる。
    /// 7603 の記録（2026-12-14。timeline_R8120.json）では、32 ユニットの動き始め 193 回すべてが「ComInner が先」だった。
    /// 同じ順位どうしの順は Unity の中で決まり、読み込みの順・シーンで変わり得るので、再生のたびに同じとは言えない（そのために選べるようにしてある）。
    ///
    /// 1 サイクル目：ComInner は動作設定の並びの 0 番から順に始める（次の動作は前の動作の後）。並びの初めの物より前の時刻（trg）の動作が後ろにあると
    /// （例：a0 が 2950、a1 が 4050＝次のサイクルの 50）、1 サイクル目ではその動作は前の動作の後になる。MotionPlan.BuildCycle（1 サイクル目から全部の動作を trg で始める）
    /// とはここだけ違い、2 サイクル目からは同じになる。KMX の決まりのほう（ここ）を正とする（2026-12-14 決めた。干渉の見張り・モータ負荷は 2 サイクル目を使うので影響しない）。
    ///
    /// 扱うのは内部の動作（mode 0・1 で動作テーブルでない物）の、回り続ける軸（バケット）でない物だけ。手で動かす・記録の再生は扱わない。
    /// 計算の丸め方は MotionPlan と同じ（Fp）
    /// </summary>
    public sealed class UnitTimeline
    {
        /// <summary>1 ステップの中の、ComInner と各ユニットの順</summary>
        public enum StepOrder
        {
            /// <summary>ComInner の後にユニット（7603 の記録はこれ）</summary>
            ComFirst,
            /// <summary>ユニットの後に ComInner（ユニットは前のステップの時刻・タグを読む）</summary>
            UnitFirst,
        }

        /// <summary>曲線の経過時間をどこから数えるか</summary>
        public enum TimeBase
        {
            /// <summary>
            /// 今の KMX：開始タグを見つけたステップの時刻から（予定の時刻の後の最初のステップ。刻みの分だけ遅れ、遅れ方はユニットごとに違う）。
            /// 見つけたステップでは、まだ動かない
            /// </summary>
            StepTime,
            /// <summary>
            /// 予定の時刻（ComInner の due）から（2026-12-14 田中さんが決めた形 C。刻みが 20 ms でも、どのステップの位置も 1 ms 刻みの理想の動き
            /// （MotionPlan.BuildCycle）をその時刻で読んだ値になる）。見つけたステップから動く。初めの予定は時刻 0 から決める
            /// （読み込みの後の最初のステップより前の予定（trg が 0〜19 ms）も 1 サイクル目に入る）。
            /// 違いが残る所：完了タグ → 次の動作の開始タグは刻みの粒で進むので、前の動作の終わり（完了タグが ON になったステップ）より
            /// 次の予定が前か同じステップにある時は、次の動作は開始タグが ON になったステップで見つかり、予定の時刻から数えるので曲線の途中から始まる
            /// （理想の動きは前の動作の終わりの次の 1 ms から始める）。動作どうしが重ならない設定なら起きない
            /// </summary>
            Due,
        }

        /// <summary>内部の I/O のタイミング 1 つ（InnerProcess.json の 1 行。サイクル 0 は機番のマスターサイクル）</summary>
        public sealed class IoTiming
        {
            public string tag;
            public int cycle;
            public int on;
            public int off;
        }

        /// <summary>動作の開始タグ・完了タグ（ActionIo）。cache＝Unity の _StartInput（タグを引き当てた名前）</summary>
        internal sealed class Io
        {
            public string start;
            public string end;
            public bool isInputRvs;
            public bool isTrigger;
            public string startCache;
        }

        /// <summary>位置のカムポジ（目標ごとに 1 つ。着いていれば完了タグを ON）</summary>
        internal sealed class CamPos
        {
            public float target;
            public Vector3 position;
            public string end;
            public string endCache;
            public bool advanceAngle;
        }

        /// <summary>ComInner の動作 1 つ（ユニットの動作設定 1 つ）</summary>
        private sealed class Act
        {
            public string name;
            public int cycle;
            public UnitAction[] timings;
            public int no;
            public long due = -1;
        }

        /// <summary>1 つのユニット（MotionInternal 1 つ）</summary>
        public sealed class Unit
        {
            /// <summary>ユニット名</summary>
            public readonly string name;
            /// <summary>動作設定（Derive で目標位置などを入れた物）</summary>
            public readonly UnitActionSetting setting;
            public readonly bool isRotate;
            public readonly bool isWrapAxis;
            public readonly bool exModeChange;
            /// <summary>動く向き（MoveDirOf）</summary>
            public readonly Vector3 moveDir;
            /// <summary>位置（innerPosition と同じ表し方。回転は度、直動は m）</summary>
            public Vector3 inner;
            /// <summary>可動部に当てた位置（Unity は SameAsUnity で違う時だけ当てる）</summary>
            public Vector3 applied;
            /// <summary>動いているか</summary>
            public bool isMoving;
            /// <summary>曲線の経過時間 [ms]（止まっている時は 0）</summary>
            public long nowTime;

            internal readonly Io[] ios;
            internal readonly List<CamPos> camPos = new List<CamPos>();
            internal readonly float delayTime;
            internal readonly bool timeMode;
            /// <summary>今の曲線（Unity の actionCurve。続く動作をつないだ物）</summary>
            internal readonly ActionCurve curve = new ActionCurve();
            internal Io curveIo;
            internal long timeOffset;
            /// <summary>作った曲線の写し（Unity の actionCurveInfos。開始位置・目標位置・始まりの速度が同じなら使い回す）</summary>
            internal readonly List<ActionCurve> made = new List<ActionCurve>();

            internal Unit(UnitActionSetting setting, Vector3 inner, bool isRotate, bool exModeChange)
            {
                name = setting.name;
                this.setting = setting;
                this.isRotate = isRotate;
                this.exModeChange = exModeChange;
                isWrapAxis = !isRotate && (setting.loopLength > 0);
                moveDir = UnitPose.MoveDirOf(setting.axis);
                delayTime = setting.delay;
                timeMode = setting.acl == 1;
                this.inner = exModeChange ? Vector3.zero : inner;
                applied = this.inner;
                ios = new Io[setting.actions.Count];
                for (var i = 0; i < ios.Length; i++)
                {
                    var action = setting.actions[i];
                    var io = new Io();
                    if ((action.start != "") && (action.start[0] == '-'))
                    {
                        io.start = action.start.Substring(1);
                        io.isInputRvs = true;
                    }
                    else
                    {
                        io.start = action.start;
                    }
                    io.end = action.end;
                    ios[i] = io;
                    if (camPos.Find(d => d.target == action.target) == null)
                    {
                        camPos.Add(new CamPos { target = action.target, position = action.targetPos, end = io.end });
                    }
                }
            }
        }

        private readonly string mechId;
        private readonly StepOrder order;
        private readonly TimeBase timeBase;
        /// <summary>開始タグ → ON にした時の予定の時刻（TimeBase.Due の時だけ）</summary>
        private readonly Dictionary<string, long> dueOf = new Dictionary<string, long>();
        private readonly float fixedDeltaTime;
        /// <summary>速さの倍率（ComInner.timeRate。時間のメニューのスライダー）</summary>
        public float timeRate { get; set; }
        /// <summary>止める（ComInner.isStop。時刻は進まないが、ユニットの判定・完了タグは回る）</summary>
        public bool isStop { get; set; }
        /// <summary>次の Step で時刻に足す ms（ComInner.step。Prev は負・Next は正。使うと 0 に戻る。そのステップは端数を足さない）</summary>
        public int step { get; set; }
        /// <summary>通しの時刻 [ms]（ComInner.elapsedMilliseconds。time はこれを int にした物）</summary>
        private long elapsedMs;
        private readonly Dictionary<string, int> tags = new Dictionary<string, int>();
        private readonly List<IoTiming> timings = new List<IoTiming>();
        private readonly List<Act> acts = new List<Act>();
        private readonly HashSet<string> internalInputs;
        private readonly List<Unit> units = new List<Unit>();
        private double virtualCarryMs;
        private long prevRenewTime = -1;
        private bool primed;

        /// <summary>今の時刻 [ms]（ComInner.time。サイクルタグ _innerCycle の値）</summary>
        public long time { get; private set; }

        /// <summary>ユニット（AddUnit の順）</summary>
        public IReadOnlyList<Unit> Units => units;

        /// <summary>
        /// actionSettings＝この機番の動作設定の全部（ActionInfo.json の並び。ComInner が時間割にする。ロボット・コンベアなど内部の動作でない物も入れる）。
        /// masterCycle＝機番のマスターサイクル [ms]（サイクル 0 の動作・I/O が使う）。
        /// ioTimings＝内部の I/O のタイミング（InnerProcess.json のこの機番の行。null なら無し）。
        /// internalInputs＝内部デバイスのタグ名（InternalDevice.json。開始タグがこれなら ComInner は動かさない。null なら無し）。
        /// fixedDeltaTime・timeRate＝1 ステップの長さ [s] と速さの倍率（ComInner と同じ計算で時刻を進める）。
        /// order＝1 ステップの中の ComInner とユニットの順。timeBase＝曲線の経過時間をどこから数えるか
        /// </summary>
        public UnitTimeline(string mechId, IReadOnlyList<UnitActionSetting> actionSettings, int masterCycle,
            IEnumerable<IoTiming> ioTimings, IEnumerable<string> internalInputs, float fixedDeltaTime, float timeRate = 1f, StepOrder order = StepOrder.ComFirst, TimeBase timeBase = TimeBase.StepTime)
        {
            this.mechId = mechId;
            this.order = order;
            this.timeBase = timeBase;
            this.fixedDeltaTime = fixedDeltaTime;
            this.timeRate = timeRate;
            this.internalInputs = new HashSet<string>(internalInputs ?? Array.Empty<string>());
            // I/O のタイミング（サイクル 0 で ON・OFF が同じ行は使わない）
            if (ioTimings != null)
            {
                foreach (var t in ioTimings)
                {
                    if ((t.cycle == 0) && (t.on == t.off))
                    {
                        continue;
                    }
                    var cycle = (t.cycle > 0) ? t.cycle : masterCycle;
                    if (cycle <= 0)
                    {
                        continue;
                    }
                    tags[t.tag] = 0;
                    timings.Add(new IoTiming { tag = t.tag, cycle = cycle, on = t.on, off = t.off });
                }
            }
            // 動作（ユニットのサイクル 0 は機番のマスターサイクル）
            foreach (var s in actionSettings)
            {
                if (s.mechId != mechId)
                {
                    continue;
                }
                foreach (var a in s.actions)
                {
                    tags[a.start] = 0;
                    tags[a.end] = 0;
                }
                var cycle = (s.cycle > 0) ? s.cycle : masterCycle;
                if ((s.actions.Count > 0) && (cycle > 0))
                {
                    acts.Add(new Act { name = s.name, cycle = cycle, timings = s.actions.ToArray() });
                }
            }
        }

        /// <summary>
        /// ユニットを足す。setting の動作は、先に MotionPlan.Derive で目標位置などを入れておく（Unity の RenewMoveDir と同じ）。
        /// inner＝読み込みの後の可動部の値（回転は localEulerAngles の読み返し、直動は localPosition）。exModeChange なら使わない（0）
        /// </summary>
        public Unit AddUnit(UnitActionSetting setting, Vector3 inner, bool isRotate, bool exModeChange)
        {
            var u = new Unit(setting, inner, isRotate, exModeChange);
            units.Add(u);
            return u;
        }

        /// <summary>タグの値（無いタグは 0）</summary>
        public int Tag(string name) => tags.TryGetValue(name, out var v) ? v : 0;

        /// <summary>1 ステップ進める（物理の 1 ステップ。全部の FixedUpdate の後の様子になる）</summary>
        public void Step()
        {
            if (!primed)
            {
                // 読み込みの間も、ユニットは止まったまま判定を回して完了タグを書いている（ComInner はまだ動かない）
                primed = true;
                foreach (var u in units)
                {
                    Tick(u, 0);
                }
            }
            if (order == StepOrder.ComFirst)
            {
                ComStep();
                foreach (var u in units)
                {
                    Tick(u, time);
                    Apply(u);
                }
            }
            else
            {
                var prev = time;
                foreach (var u in units)
                {
                    Tick(u, prev);
                    Apply(u);
                }
                ComStep();
            }
        }

        // ---- ComInner.RenewData ----

        private static long NextOccurrence(long now, int trg, int cycle)
        {
            if (cycle <= 0)
            {
                return now;
            }
            var baseTime = now - (now % cycle);
            var t = baseTime + trg;
            return (t < now) ? t + cycle : t;
        }

        private static bool Crossed(long prev, long now, int on, int cycle)
        {
            if ((cycle <= 0) || (prev < 0) || (now <= prev))
            {
                return false;
            }
            return FloorDiv(now - on, cycle) > FloorDiv(prev - on, cycle);
        }

        private static long FloorDiv(long a, long b)
        {
            var q = a / b;
            return ((a % b != 0) && ((a < 0) != (b < 0))) ? q - 1 : q;
        }

        private void ComStep()
        {
            // 仮想時間（1 ステップの分だけ進める。端数は持ち越す。Prev／Next はそのステップだけ step を足す）
            if (step != 0)
            {
                elapsedMs += step;
                step = 0;
            }
            else
            {
                virtualCarryMs += isStop ? 0.0 : fixedDeltaTime * 1000.0 * timeRate;
                var whole = (long)Math.Floor(virtualCarryMs + 1e-6);
                virtualCarryMs -= whole;
                elapsedMs += whole;
            }
            var elapsed = elapsedMs;
            time = (int)elapsed;
            // I/O のタイミング（ON の間をステップの間に飛び越した時も、そのステップは ON）
            foreach (var t in timings)
            {
                var now = time % t.cycle;
                var value = 0;
                if (t.on < t.off)
                {
                    if ((now >= t.on) && (now < t.off))
                    {
                        value = 1;
                    }
                }
                else if ((now >= t.on) || (now < t.off))
                {
                    value = 1;
                }
                if ((value == 0) && Crossed(prevRenewTime, elapsed, t.on, t.cycle))
                {
                    value = 1;
                }
                tags[t.tag] = value;
            }
            // 動作の開始タグ（予定の時刻を過ぎたら ON、完了タグが ON なら OFF にして次のタイミングへ）
            var onTags = new List<string>();
            var offTags = new List<string>();
            foreach (var act in acts)
            {
                var input = act.timings[act.no].start;
                var output = act.timings[act.no].end;
                if ((input == "") || (output == ""))
                {
                    continue;
                }
                if (internalInputs.Contains(input))
                {
                    continue;
                }
                if ((act.due < 0) || (elapsed < prevRenewTime))
                {
                    // 形 C は、初めの予定を時刻 0 から決める（読み込みの後の最初のステップより前の予定も 1 サイクル目に入れる）
                    var from = ((timeBase == TimeBase.Due) && (prevRenewTime < 0)) ? 0 : elapsed;
                    act.due = NextOccurrence(from, act.timings[act.no].trg, act.cycle);
                }
                if (tags[input] == 1)
                {
                    if (tags[output] == 1)
                    {
                        offTags.Add(input);
                        Advance(act);
                    }
                }
                else if (act.timings[act.no].isContinue)
                {
                    Advance(act);
                }
                else if (elapsed >= act.due)
                {
                    var late = elapsed - act.due;
                    if ((late > act.cycle) && (act.cycle > 0))
                    {
                        act.due = elapsed - (elapsed - act.due) % act.cycle;
                    }
                    onTags.Add(input);
                    if (timeBase == TimeBase.Due)
                    {
                        dueOf[input] = act.due;
                    }
                }
            }
            prevRenewTime = elapsed;
            foreach (var t in onTags)
            {
                tags[t] = 1;
            }
            foreach (var t in offTags)
            {
                tags[t] = 0;
                dueOf.Remove(t);
            }
        }

        private static void Advance(Act act)
        {
            var oldTrg = act.timings[act.no].trg;
            act.no = (act.no + 1) % act.timings.Length;
            var delta = (long)act.timings[act.no].trg - oldTrg;
            if ((delta <= 0) && (act.cycle > 0))
            {
                delta += act.cycle;
            }
            if (act.due >= 0)
            {
                act.due += delta;
            }
        }

        // ---- タグの読み書き（KssBaseScript.GetTagValue・SetTagValue と同じ。引き当てたタグは cache に覚え、次からは名前を見ない） ----

        private static bool ParseBitNo(string tag, out int bitNo, out int colon)
        {
            bitNo = 0;
            colon = (tag == null) ? -1 : tag.LastIndexOf(':');
            if ((colon < 0) || (colon >= tag.Length - 1))
            {
                return false;
            }
            var n = 0;
            for (var i = colon + 1; i < tag.Length; i++)
            {
                var c = tag[i];
                if ((c < '0') || (c > '9'))
                {
                    return false;
                }
                n = n * 10 + (c - '0');
            }
            bitNo = n;
            return true;
        }

        private int ReadTag(string tag, ref string cache)
        {
            var hasBit = ParseBitNo(tag, out var bitNo, out var colon);
            if (cache != null)
            {
                var v = tags[cache];
                return hasBit ? (v >> bitNo) & 1 : v;
            }
            if (hasBit)
            {
                tag = tag.Substring(0, colon);
            }
            if (tag == "")
            {
                return 0;
            }
            if (int.TryParse(tag, out var value))
            {
                return value;
            }
            if (!tags.TryGetValue(tag, out var got))
            {
                return 0;
            }
            cache = tag;
            return hasBit ? (got >> bitNo) & 1 : got;
        }

        private void WriteTag(string tag, ref string cache, int value)
        {
            var hasBit = ParseBitNo(tag, out var bitNo, out var colon);
            if (cache == null)
            {
                if (hasBit)
                {
                    tag = tag.Substring(0, colon);
                }
                if ((tag == "") || !tags.ContainsKey(tag))
                {
                    return;
                }
                cache = tag;
            }
            if (hasBit)
            {
                tags[cache] = (value == 1) ? (tags[cache] | (1 << bitNo)) : (tags[cache] & ~(1 << bitNo));
            }
            else
            {
                tags[cache] = value;
            }
        }

        // ---- MotionInternal.Tick ----

        private void Tick(Unit u, long cycleTag)
        {
            var started = false;
            if (!u.isMoving)
            {
                u.nowTime = 0;
                foreach (var io in u.ios)
                {
                    var value = ReadTag(io.start, ref io.startCache);
                    io.isTrigger = value == (io.isInputRvs ? 0 : 1);
                }
                for (var i = 0; i < u.ios.Length; i++)
                {
                    if (u.ios[i].isTrigger)
                    {
                        if (!MakeCurve(u, i))
                        {
                            // 目標にもう居る
                            continue;
                        }
                        u.isMoving = true;
                        started = true;
                        break;
                    }
                }
                u.timeOffset = cycleTag;
                if (started && (timeBase == TimeBase.Due) && dueOf.TryGetValue(u.curveIo.start, out var due))
                {
                    // 形 C：予定の時刻から数え、見つけたステップから動かす
                    u.timeOffset = due;
                    Move(u, cycleTag);
                }
            }
            else
            {
                Move(u, cycleTag);
            }
            // 着いている目標の完了タグを ON（そうでなければ OFF）
            foreach (var c in u.camPos)
            {
                float dist;
                if (u.isRotate)
                {
                    dist = (float)(Fp.Distance(c.position * MotionPlan.Thousand, u.inner) % 360f);
                }
                else
                {
                    dist = (float)(Fp.Distance(c.position, u.inner) * MotionPlan.Thousand);
                }
                WriteTag(c.end, ref c.endCache, c.advanceAngle ? 1 : ((dist <= 1) ? 1 : 0));
                c.advanceAngle = false;
            }
        }

        /// <summary>動いている時の 1 ステップ（MotionInternal.Tick の動いている時の分）</summary>
        private void Move(Unit u, long cycleTag)
        {
            u.nowTime = cycleTag - u.timeOffset;
            // 通信遅れ時間込みで完了タグを ON
            if (u.nowTime >= u.curve.actCurve.Count - u.delayTime)
            {
                var c = u.camPos.Find(d => d.end == u.curveIo.end);
                if (c != null)
                {
                    c.advanceAngle = true;
                }
            }
            float pos = 0;
            var isEnd = u.curve.getPosition(u.nowTime, ref pos);
            if (isEnd)
            {
                // 続く動作は、完了の後も開始タグ（Unity は完了タグの名前で、開始タグを引き当てた所を読む）が ON の間は止まらない
                u.isMoving = u.curve.isContinue && (ReadTag(u.curveIo.end, ref u.curveIo.startCache) != 0);
                u.inner = u.isRotate ? u.curve.targetPos * MotionPlan.Thousand : u.curve.targetPos;
            }
            else
            {
                u.inner = u.isRotate
                    ? u.curve.startPos * MotionPlan.Thousand + pos * u.moveDir
                    : u.curve.startPos + pos * u.moveDir / MotionPlan.Thousand;
            }
        }

        private static void Apply(Unit u)
        {
            if (!UnitPose.SameAsUnity(u.inner, u.applied))
            {
                u.applied = u.inner;
            }
        }

        /// <summary>
        /// index の動作（と続く連続動作）の曲線を作る（MotionInternal.Generate_ST_Curve と同じ。MotionPlan.Chain と違い、
        /// Unity と同じく作った曲線を開始位置・目標位置・始まりの速度で使い回す）
        /// </summary>
        private static bool MakeCurve(Unit u, int index)
        {
            var actions = u.setting.actions;
            var n = u.ios.Length;
            float st = 0;
            var startPos = Vector3.zero;
            var targetPos = Vector3.zero;
            float prevEndSpeed = 0f, prevSign = 0f, chainEnd = 0f;
            var compound = u.curve;
            for (var i = 0; i < n; i++)
            {
                var nowIndex = (index + i) % n;
                var nextIndex = (index + i + 1) % n;
                var action = actions[nowIndex];
                if (i == 0)
                {
                    targetPos = action.targetPos;
                    if (u.isRotate)
                    {
                        startPos = u.inner / MotionPlan.Thousand;
                        var prvIndex = (index + n - 1) % n;
                        var diff = (startPos - actions[prvIndex].targetPos) * MotionPlan.Thousand;
                        if ((int)Math.Round((double)diff.x + diff.y + diff.z) % 360 == 0)
                        {
                            startPos = actions[prvIndex].targetPos;
                        }
                    }
                    else if (u.isWrapAxis)
                    {
                        startPos = action.startPos;
                    }
                    else
                    {
                        startPos = u.inner;
                    }
                    st = (float)(Fp.Distance(targetPos, startPos) * MotionPlan.Thousand);
                    if (u.isRotate)
                    {
                        st = (int)Math.Round(st) % 360;
                    }
                }
                else
                {
                    startPos = u.isWrapAxis ? action.startPos : targetPos;
                    targetPos = action.targetPos;
                    st = (float)(Fp.Distance(targetPos, startPos) * MotionPlan.Thousand);
                }
                if (st <= 0.001)
                {
                    return false;
                }
                var direction = Fp.Normalized(action.targetPos - startPos);
                if ((double)direction.x + direction.y + direction.z < 0)
                {
                    st = -st;
                }
                var hold = MotionPlan.HoldSpeed(i, prevEndSpeed, prevSign, st, action);
                var sp = startPos;
                var tp = targetPos;
                var curve = u.made.Find(d => UnitPose.SameAsUnity(d.startPos, sp) && UnitPose.SameAsUnity(d.targetPos, tp) && (d.startSpeed == hold));
                if (curve == null)
                {
                    curve = new ActionCurve();
                    curve.CreateCurve(action, startPos, st, hold, u.timeMode);
                    u.made.Add(curve);
                }
                if (i == 0)
                {
                    compound.isContinue = false;
                    compound.startPos = startPos;
                    u.curveIo = u.ios[nowIndex];
                    compound.offset = u.exModeChange ? 0 : action.offset;
                    compound.actCurve.Clear();
                    compound.actCurve.AddRange(curve.actCurve);
                    chainEnd = st;
                }
                else
                {
                    var endPoint = (hold > 0f) ? chainEnd : compound.actCurve[compound.actCurve.Count - 1];
                    chainEnd = (float)(endPoint + st);
                    for (var j = 0; j < action.stop * MotionPlan.Thousand; j++)
                    {
                        compound.actCurve.Add(endPoint);
                    }
                    foreach (var tmp in curve.actCurve)
                    {
                        compound.actCurve.Add((float)(tmp + endPoint));
                    }
                }
                compound.st = compound.actCurve[compound.actCurve.Count - 1];
                compound.targetPos = targetPos;
                prevEndSpeed = curve.endSpeed;
                prevSign = Math.Sign(st);
                if (!actions[nextIndex].isContinue)
                {
                    break;
                }
                compound.isContinue = true;
            }
            return true;
        }
    }
}
