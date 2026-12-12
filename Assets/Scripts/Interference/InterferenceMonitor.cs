using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Parameters;
using UnityEngine;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;

namespace KMX.Interference
{
    /// <summary>
    /// 干渉チェックの設定。Application Settings で変え、PlayerPrefs に保存する（このPC・このアプリ単位。他の設定と同じ）。
    /// 動かすかどうかは Use Collision Detection（GlobalScript.isCollision）
    /// </summary>
    [Serializable]
    public class InterferenceSetting
    {
        /// <summary>余裕代 [mm]。クリアランスがこれより小さいと警告</summary>
        public float marginMm = 5f;
        /// <summary>この大きさ [mm]（一番長い辺）より小さい部品（ねじなど）は調べない</summary>
        public float minPartMm = 10f;
        /// <summary>凹んだ部品を分ける数の上限（1 なら分けない）</summary>
        public int maxPiecesPerPart = 8;
        /// <summary>切った後の凸包の体積の合計が、元のこの倍より小さくなる時だけ切る</summary>
        public float splitGain = 0.9f;
        /// <summary>この大きさ [mm] より小さくなる切り方はしない</summary>
        public float minPieceMm = 20f;
        /// <summary>調べる長さの上限 [ms]。サイクルの最小公倍数がこれより長い時は、ここまでだけ調べる</summary>
        public int maxSweepMs = 600000;
        /// <summary>組の絞り込みと、部品の動く速さを測るために姿勢を取る間隔 [ms]</summary>
        public int prepassStrideMs = 5;
        /// <summary>
        /// 1 フレームで計算に使う時間 [ms]（画面を止めないよう、残りは次のフレームに回す）。
        /// 8 ms だと、エディタの 1 フレームの方がずっと長く、姿勢を当てる段階（動く範囲・動作範囲）が待ち時間ばかりになった（12/10。150 秒近く）
        /// </summary>
        public float frameBudgetMs = 12f;
        /// <summary>ログに出す区間の数</summary>
        public int logIntervals = 50;
        /// <summary>Gizmo で描く物（0：描かない 1：警告・干渉の部品だけ 2：近づく組の部品 3：全部）</summary>
        public int gizmoMode = 2;
        /// <summary>凸包の描き方（0：線 1：半透明の塗り 2：塗りと線）</summary>
        public int hullStyle = 0;
        /// <summary>凸包を描く大きさ（0：形のまま 1：余裕代の半分だけ太らせる。表示だけで計算は変わらない）</summary>
        public int hullSize = 0;

        private const string Key = "kmx.interference.";

        /// <summary>保存してある値（無い物は既定値）</summary>
        public static InterferenceSetting Load()
        {
            var s = new InterferenceSetting();
            s.marginMm = PlayerPrefs.GetFloat(Key + nameof(marginMm), s.marginMm);
            s.minPartMm = PlayerPrefs.GetFloat(Key + nameof(minPartMm), s.minPartMm);
            s.maxPiecesPerPart = PlayerPrefs.GetInt(Key + nameof(maxPiecesPerPart), s.maxPiecesPerPart);
            s.minPieceMm = PlayerPrefs.GetFloat(Key + nameof(minPieceMm), s.minPieceMm);
            s.gizmoMode = PlayerPrefs.GetInt(Key + nameof(gizmoMode), s.gizmoMode);
            s.hullStyle = PlayerPrefs.GetInt(Key + nameof(hullStyle), s.hullStyle);
            s.hullSize = PlayerPrefs.GetInt(Key + nameof(hullSize), s.hullSize);
            s.Clamp();
            return s;
        }

        /// <summary>画面で変えられる値を保存する</summary>
        public void Save()
        {
            Clamp();
            PlayerPrefs.SetFloat(Key + nameof(marginMm), marginMm);
            PlayerPrefs.SetFloat(Key + nameof(minPartMm), minPartMm);
            PlayerPrefs.SetInt(Key + nameof(maxPiecesPerPart), maxPiecesPerPart);
            PlayerPrefs.SetFloat(Key + nameof(minPieceMm), minPieceMm);
            PlayerPrefs.SetInt(Key + nameof(gizmoMode), gizmoMode);
            PlayerPrefs.SetInt(Key + nameof(hullStyle), hullStyle);
            PlayerPrefs.SetInt(Key + nameof(hullSize), hullSize);
            PlayerPrefs.Save();
        }

        private void Clamp()
        {
            marginMm = Mathf.Clamp(marginMm, 0f, 1000f);
            minPartMm = Mathf.Clamp(minPartMm, 0f, 1000f);
            maxPiecesPerPart = Mathf.Clamp(maxPiecesPerPart, 1, 64);
            minPieceMm = Mathf.Clamp(minPieceMm, 1f, 1000f);
            gizmoMode = Mathf.Clamp(gizmoMode, 0, 3);
            hullStyle = Mathf.Clamp(hullStyle, 0, 2);
            hullSize = Mathf.Clamp(hullSize, 0, 1);
        }
    }

    /// <summary>
    /// 干渉・クリアランスのチェック（物理エンジンは使わない）。
    ///
    /// - 動き：各軸の動作設定から 1 ms 刻みで作った 1 サイクル分の位置（MotionInternal.TryBuildCycle）。
    ///   内部処理（ComInner）は全ユニットで同じ時計を使い、ユニットの位置は「時計 ÷ そのユニットのサイクル」の余りで決まる。
    ///   ユニットごとにサイクルが違うことがあるので、全部のサイクルの最小公倍数を 1 周とする。
    ///   ユニットのサイクルが 0 の時は機番のマスターサイクル（GlobalScript.UnitCycle）。
    ///   ロボット（時間割の軸 X・Y・Z から目標を受ける物）は、その軸の位置から目標を当てて関節を決める。
    /// - 形：ユニットの動作オブジェクト（ロボットは関節で動く部品）の下の、CAD の部品（メッシュ）ごとの凸包（PartShapeBuilder）。
    /// - 距離：凸包どうしの最短距離（GJK）。重なっている時は深さを求めず、少しだけ負の値にする。
    /// - 組：同じユニットどうし・どちらも動かない組・すぐ上に載っている組（親子）・同じチャックの元と爪や爪どうしは調べない。
    ///   1 周の間に動く範囲（箱）に余裕代を足しても重ならない組も外す。1 周ずっと重なっている組は、取付の関係と見て外す（ログに出す）。
    /// - 時刻：1 ms ごとが基本。組ごとに「すき間 ÷ 2 つの部品の速さの和」だけ先まで、その組は調べない
    ///   （0 と余裕代のどちらにも届かない間）。境目に近い間は 1 ms ごとに調べる。
    /// - 結果：クリアランスが 0 未満の区間を干渉、余裕代未満を警告。
    /// - 再生中：近づく組だけ、今の姿勢で距離を出して色を変える（Gizmo）。
    /// ロードのたびに作り直す。計算は数フレームに分け、フレームの終わりには見た目の姿勢を元に戻す。
    /// </summary>
    [DefaultExecutionOrder(10001)]
    public partial class InterferenceMonitor : MonoBehaviour
    {
        public static InterferenceMonitor Instance { get; private set; }

        #region 公開する結果
        public class Link
        {
            /// <summary>ユニット（機番/ユニット名）。同じユニットのリンクどうしは調べない</summary>
            public string Unit;
            public string Name;
            public Transform Body;
            /// <summary>すぐ上のリンク（これに載っている）</summary>
            public Link Parent;
            public readonly List<Part> Parts = new();
            public bool IsStatic;
            internal Bounds Box;
            internal int Stamp = -1;
            internal Matrix4x4 M;
            internal float Scale;
            /// <summary>動きの番号（動かす軸の 1 周の位置と時刻 0 の行列から。前の結果を探す鍵）</summary>
            internal ulong Sig;
        }

        public class Part
        {
            public Link Link;
            public PartShape Shape;
            /// <summary>0：余裕 1：警告 2：干渉（再生中の今の姿勢）</summary>
            public int Level;
            public bool IsStatic;
            /// <summary>近づく組に入っている（再生中に調べる）</summary>
            public bool Live;
            internal int Index;
            internal Bounds Box;
            internal Vector3[] World;
            internal Vector3 WCenter;
            internal float WRadius;
            internal int Stamp = -1;

            public string Label => $"{Link.Name}:{Shape.Name}";
        }

        public class Pair
        {
            public Part A, B;
            public float MinClearance = float.PositiveInfinity;
            public float TimeOfMin;
            internal Vector3 Dir;
            /// <summary>前の結果を探す鍵（2 つのリンクの動き・部品の形・1 周の長さ）</summary>
            internal ulong Key;
            public string Label => $"{A.Label} ↔ {B.Label}";
        }

        /// <summary>リンクの組でまとめた区間（部品の組の区間を、時間が重なる物どうしつないだ物）</summary>
        public struct LinkInterval
        {
            public Link A, B;
            public Severity Kind;
            public float Start, End, MinClearance, TimeOfMin;
            public int PartPairs;
            public Pair Worst;
        }

        public InterferenceSetting Setting { get; private set; } = new();
        /// <summary>計算中か</summary>
        public bool IsRunning => routine != null;
        public IReadOnlyList<Link> Links => links;
        public IReadOnlyList<Part> Parts => parts;
        public IReadOnlyList<Pair> Pairs => pairs;
        public IReadOnlyList<Interval> Intervals => intervals;
        public IReadOnlyList<LinkInterval> LinkIntervals => linkIntervals;
        /// <summary>調べた 1 周の長さ [ms]</summary>
        public long CycleMs { get; private set; }
        /// <summary>サイクルの最小公倍数 [ms]（上限で切った時は CycleMs より長い）</summary>
        public long FullCycleMs { get; private set; }
        /// <summary>余裕代（ワールドの長さ）</summary>
        public float Margin { get; private set; }
        public bool IsReady { get; private set; }
        public float Progress { get; private set; }
        public string Status
        {
            get => status;
            private set
            {
                if (status == value)
                {
                    return;
                }
                status = value;
                if (runStartedAt >= 0f)
                {
                    // 計算のどの段階で止まっているか分かるように、段階が変わる度に出す（画面には % しか出ないので）
                    Debug.Log($"{Tag} 計算：{value}（始めてから {Time.realtimeSinceStartup - runStartedAt:0.0} 秒）");
                }
            }
        }
        private string status = "";
        /// <summary>計算を始めた時刻（ログ用。計算していない時は −1）</summary>
        private float runStartedAt = -1f;
        /// <summary>再生中の今の姿勢で、一番すき間の小さい組とその点</summary>
        public Pair LiveWorst { get; private set; }
        public float LiveWorstClearance { get; private set; } = float.PositiveInfinity;
        public Vector3 LiveWorstOnA { get; private set; }
        public Vector3 LiveWorstOnB { get; private set; }
        #endregion

        private readonly List<Link> links = new();
        private readonly List<Part> parts = new();
        private readonly List<Pair> pairs = new();
        private readonly List<Pair> livePairs = new();
        private readonly List<Interval> intervals = new();
        private readonly List<LinkInterval> linkIntervals = new();
        private readonly List<Driver> drivers = new();
        private readonly HashSet<Transform> boundaries = new();
        private readonly List<string> skipped = new();
        private readonly List<string> shared = new();
        /// <summary>同じチャック（挟むユニット）のまとまり：ユニットのキー → 元のユニットのキー。元と爪・爪どうしは調べない</summary>
        private readonly Dictionary<string, string> chuckGroup = new();
        private bool wasLoading;
        /// <summary>形から除いたワーク（段ボール・流れる物）の数</summary>
        private int works;
        private Coroutine routine;
        private int stamp;
        /// <summary>別スレッドで計算中の物（作り直す時に止める）</summary>
        private Sweep currentSweep;

        private const string Tag = "[Interference]";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (Instance != null)
            {
                return;
            }
            var go = new GameObject(nameof(InterferenceMonitor));
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<InterferenceMonitor>();
            go.AddComponent<InterferencePanel>();
        }

        /// <summary>
        /// 再生中にスクリプトを直して読み直した時は static が空になり Boot も呼ばれないので、残っている自分を入れ直す
        /// </summary>
        private void OnEnable()
        {
            if (Instance == null)
            {
                Instance = this;
                // 読み直しで static の GlobalScript.isCollision が false に戻り、凸包を描かなくなっていた。
                // 保存してある干渉チェックの ON/OFF を入れ直す（画面のチェックは保存した値を見ているので ON のままに見える）
                GlobalScript.isCollision = AppSettings.UseCollision;
            }
        }

        private void Update()
        {
            // 計算は Calculate のボタンを押した時だけ。結果は残し、Use Collision Detection では表示を切り替えるだけ。
            // ロード（F5・Shift+F5）が始まったら、部品が作り直されるので結果を捨てる
            var loading = GlobalScript.isLoading;
            if (loading && !wasLoading)
            {
                // 部品が作り直されるので、見せている姿勢は戻さずにやめる
                EndPreview(false);
                Stop();
                ClearResults();
                Status = "未計算";
            }
            if (loading)
            {
                // ロードが始まったら、揃ったかを初めから見直す
                ResetReadiness();
            }
            wasLoading = loading;
            UpdateReadiness();
            TryLoadPrevious();
            UpdatePreview();
            if (IsReady && GlobalScript.isCollision)
            {
                var te = System.Diagnostics.Stopwatch.GetTimestamp();
                EvaluateLive();
                SlowLog("再生中の距離（EvaluateLive）", DiscoverMs(te), $"組 {livePairs.Count}");
            }
            var th = System.Diagnostics.Stopwatch.GetTimestamp();
            DrawHulls();
            SlowLog("凸包の表示（DrawHulls）", DiscoverMs(th), $"部品 {parts.Count}");
        }

        /// <summary>結果が変わるたびに増える番号（表を作り直すため）</summary>
        public int ResultVersion { get; private set; }

        /// <summary>計算した結果があるか（ロードで捨てるまで残る）</summary>
        public bool HasResult => IsReady;

        /// <summary>
        /// 今の設定で計算する（Application Settings の Calculate。ロード中は何もしない）
        /// </summary>
        public void Recalculate()
        {
            if (GlobalScript.isLoading || !GlobalScript.isLoaded)
            {
                return;
            }
            // ユニットと部品が揃う前に計算すると、リンク・凸包が空の結果になるので待つ
            if (!IsSceneReady(out var reason))
            {
                if (!waitLogged)
                {
                    waitLogged = true;
                    Debug.Log($"{Tag} 部品が揃うまで Calculate を待ちました（{reason}）");
                }
                return;
            }
            Restart();
        }

        #region 揃ったか
        /// <summary>揃ったかを数え直す間隔 [s]（毎フレームは重いので）</summary>
        private const float ReadyCheckInterval = 0.25f;
        /// <summary>数が変わらずに続いたら揃ったとみなす時間 [s]（ユニットや Prefab の部品は読み込みの後から出てくる）</summary>
        private const float ReadyStableSeconds = 1f;
        private float nextReadyCheck;
        private int readyUnits = -1;
        private int readyMeshes = -1;
        private float readyStableSince;
        /// <summary>揃っていない理由（揃ったら空）</summary>
        private string readyReason = "読み込み中です";
        /// <summary>揃ったか（揃ったら次のロードまで数え直さない）</summary>
        private bool sceneReady;
        /// <summary>待った時のログを 1 回だけ出す</summary>
        private bool waitLogged;

        /// <summary>
        /// ユニットと部品が揃って、Calculate を押してよいか。揃っていなければ reason に理由。
        /// 揃った＝読み込みが終わり、動作部（moveObject）のあるユニットが 1 つ以上、PrefabObjects の下に有効な MeshRenderer が 1 つ以上あり、
        /// その 2 つの数が 1 秒続けて変わっていない
        /// </summary>
        public bool IsSceneReady(out string reason)
        {
            UpdateReadiness();
            reason = sceneReady ? "" : readyReason;
            return sceneReady;
        }

        /// <summary>ロードが始まった時：揃ったかを初めから見直す</summary>
        private void ResetReadiness()
        {
            sceneReady = false;
            readyUnits = -1;
            readyMeshes = -1;
            readyReason = "読み込み中です";
            waitLogged = false;
            previousTried = false;
        }

        /// <summary>揃ったかを数え直す（ReadyCheckInterval おき。揃ったら次のロードまでは数えない）</summary>
        private void UpdateReadiness()
        {
            if (sceneReady)
            {
                return;
            }
            var now = Time.unscaledTime;
            if (now < nextReadyCheck)
            {
                return;
            }
            nextReadyCheck = now + ReadyCheckInterval;
            if (GlobalScript.isLoading || !GlobalScript.isLoaded)
            {
                readyUnits = -1;
                readyMeshes = -1;
                readyReason = "読み込み中です";
                return;
            }
            var units = 0;
            foreach (var u in GlobalScript.unitSettings)
            {
                if ((u != null) && (u.moveObject != null))
                {
                    units++;
                }
            }
            var root = GameObject.Find("PrefabObjects");
            var meshes = 0;
            if (root != null)
            {
                foreach (var r in root.GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (r.enabled)
                    {
                        meshes++;
                    }
                }
            }
            if ((units != readyUnits) || (meshes != readyMeshes))
            {
                readyUnits = units;
                readyMeshes = meshes;
                readyStableSince = now;
            }
            if (units == 0)
            {
                readyReason = "ユニットを読み込んでいます";
            }
            else if (meshes == 0)
            {
                readyReason = "部品（Prefab）を読み込んでいます";
            }
            else if (now - readyStableSince < ReadyStableSeconds)
            {
                readyReason = "部品が揃うのを待っています";
            }
            else
            {
                readyReason = "";
                sceneReady = true;
            }
        }
        #endregion

        /// <summary>結果を捨てる（部品が作り直された時）</summary>
        private void ClearResults()
        {
            links.Clear();
            chuckGroup.Clear();
            parts.Clear();
            pairs.Clear();
            livePairs.Clear();
            intervals.Clear();
            linkIntervals.Clear();
            potentials.Clear();
            linkAxis.Clear();
            linkExtra.Clear();
            drivers.Clear();
            ClearLineMeshes();
            ResultVersion++;
        }

        private void Stop()
        {
            EndPreview(!GlobalScript.isLoading);
            if (routine != null)
            {
                StopCoroutine(routine);
                routine = null;
            }
            if (currentSweep != null)
            {
                currentSweep.Cancel = true;
                currentSweep = null;
            }
            IsReady = false;
            LiveWorst = null;
            LiveWorstClearance = float.PositiveInfinity;
            Progress = 0f;
        }

        #region 起動時に前の結果を読む
        /// <summary>前の結果だけで出す計算か（起動時・F5 の後。前の結果に無い所があればやめる）</summary>
        private bool cacheOnly;
        /// <summary>前の結果だけで出す計算で、前の結果に無かった物（動作範囲の所で入れる。無ければ null）</summary>
        private string cacheMiss;
        /// <summary>このロードで、前の結果を読むのを試したか</summary>
        private bool previousTried;

        /// <summary>
        /// 部品が揃ったら、前の結果（InterferenceCache.bin）だけで結果を出す。
        /// 部品の形・動く範囲・1 周・動作範囲が全部前の結果にあれば、重い計算をせずに結果が出る。
        /// どこか 1 つでも無ければ（部品やタイムチャートを変えた）、そこでやめて「未計算」にする（重い計算は Calculate の時だけ）
        /// </summary>
        private void TryLoadPrevious()
        {
            if (previousTried || !sceneReady || (routine != null) || IsReady)
            {
                return;
            }
            previousTried = true;
            cachePath ??= Path.Combine(Application.persistentDataPath, "InterferenceCache.bin");
            if (!File.Exists(cachePath))
            {
                return;
            }
            Debug.Log($"{Tag} 前の結果を読んでいます（前の結果に無い所があれば、やめて未計算にします）");
            Stop();
            ResultVersion++;
            Setting = InterferenceSetting.Load();
            cacheOnly = true;
            runStartedAt = Time.realtimeSinceStartup;
            routine = StartCoroutine(Guard(Run()));
        }

        /// <summary>前の結果だけで出す計算で、前の結果に無い所があった：やめて未計算にする</summary>
        private void CacheOnlyMissed(string what)
        {
            Debug.Log($"{Tag} 前の結果と違う所があるので、前の結果は出しませんでした（{what}）。Calculate で計算してください");
            cacheOnly = false;
            runStartedAt = -1f;
            routine = null;
            Progress = 0f;
            IsReady = false;
            ClearResults();
            Status = "未計算";
        }
        #endregion

        private void Restart()
        {
            Stop();
            ResultVersion++;
            Setting = InterferenceSetting.Load();
            cacheOnly = false;
            runStartedAt = Time.realtimeSinceStartup;
            routine = StartCoroutine(Guard(Run()));
        }

        /// <summary>
        /// 計算のコルーチンを回し、途中で例外が出たら止める。
        /// （そのままだと例外でコルーチンが止まっても routine が残り、「Calculating 0%」のまま進まなかった。
        ///   姿勢は Run の finally で戻る）
        /// </summary>
        private IEnumerator Guard(IEnumerator run)
        {
            while (true)
            {
                object current;
                try
                {
                    if (!run.MoveNext())
                    {
                        yield break;
                    }
                    current = run.Current;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    Status = "計算で例外";
                    Debug.LogWarning($"{Tag} 計算の途中で例外が出たので止めました（{e.GetType().Name}：{e.Message}）。Calculate でやり直せます");
                    if (currentSweep != null)
                    {
                        currentSweep.Cancel = true;
                        currentSweep = null;
                    }
                    Progress = 0f;
                    runStartedAt = -1f;
                    routine = null;
                    yield break;
                }
                yield return current;
            }
        }

        #region 動かし方（1 ms ごとの姿勢を当てる）
        private abstract class Driver
        {
            public int Cycle;
            /// <summary>動かす物（この下のリンクが動く）</summary>
            public readonly List<Transform> Moves = new();
            /// <summary>動きの中身の番号（ComputeHash で作る）</summary>
            public ulong Hash;
            public abstract void Apply(long t);
            public abstract void Restore();
            public abstract void ComputeHash();
        }

        /// <summary>
        /// 1 つの値で動く軸（直動は位置、回転は角度）。ストロークの端から端まで動かして調べるのに使う。
        /// 値は 1 周の位置と同じ表し方（直動は m、回転は °）。範囲は 1 周で通る位置の最小〜最大（動作設定の端）
        /// </summary>
        private abstract class ValueAxis : Driver
        {
            public string Name;
            public bool Rotary;
            /// <summary>動く向きの成分（0:x 1:y 2:z）</summary>
            public int Comp;
            public float Min, Max;
            protected int last = -1;

            /// <summary>1 周の中の時刻 t での値</summary>
            public abstract float ValueAt(long t);
            /// <summary>値 v の姿勢を当てる（Restore で戻す）</summary>
            public abstract void ApplyValue(float v);

            /// <summary>表に出す値（直動は mm、回転は °）</summary>
            public float Display(float v) => Rotary ? v : v * 1000f;
            public string Unit => Rotary ? "°" : "mm";
            /// <summary>範囲を番号にする時の刻み（推定した範囲は測った姿勢で少しずつ変わるので、直動 10 µm・回転 0.001° に丸める）</summary>
            protected float RangeQ => Rotary ? 1e-3f : 1e-5f;

            /// <summary>可動範囲（KMXTool で入れた機械の端）を使っているか</summary>
            public bool StrokeRange;

            protected void SetRange(IEnumerable<Vector3> values)
            {
                Min = float.PositiveInfinity;
                Max = float.NegativeInfinity;
                foreach (var p in values)
                {
                    Min = Mathf.Min(Min, p[Comp]);
                    Max = Mathf.Max(Max, p[Comp]);
                }
            }

            /// <summary>可動範囲が入っていれば、動作範囲をそれにする（1 周で通る範囲の代わりに、機械の端から端まで調べる）</summary>
            protected void UseStroke(MotionInternal motion)
            {
                StrokeRange = false;
                if ((motion != null) && motion.TryStrokeRange(out var c, out var mn, out var mx) && (c == Comp))
                {
                    Min = mn;
                    Max = mx;
                    StrokeRange = true;
                }
            }
        }

        private class AxisDriver : ValueAxis
        {
            public MotionInternal Motion;
            public Vector3[] Pos;
            /// <summary>見た目を動かすか（ロボットの時間割の軸は、ロボットの目標に使うだけで動かさない）</summary>
            public bool Pose = true;

            public Vector3 At(long t) => Pos[(int)(t % Cycle)];

            /// <summary>Motion・Pos を入れた後に呼ぶ（向きの成分と範囲）</summary>
            public void Init()
            {
                Rotary = Motion.isRotate;
                Comp = (Motion.ValueOf(Vector3.right) != 0f) ? 0 : (Motion.ValueOf(Vector3.up) != 0f) ? 1 : 2;
                SetRange(Pos);
                UseStroke(Motion);
            }

            public override float ValueAt(long t) => At(t)[Comp];

            public override void Apply(long t)
            {
                if (!Pose)
                {
                    return;
                }
                var i = (int)(t % Cycle);
                if (i != last)
                {
                    Motion.PoseAt(Pos[i]);
                    last = i;
                }
            }

            public override void ApplyValue(float v)
            {
                var p = Pos[0];
                p[Comp] = v;
                Motion.PoseAt(p);
                last = -2;
            }

            public override void ComputeHash()
            {
                var h = Hasher.New();
                h.Add("A");
                h.Add(Name);
                h.Add(Cycle);
                h.Add(Pose);
                h.Add(Rotary);
                h.Add(Pos);
                // 可動範囲（動作範囲の計算に使う）
                h.Add(Min, RangeQ);
                h.Add(Max, RangeQ);
                Hash = h.Value;
            }

            public override void Restore()
            {
                if (last != -1)
                {
                    Motion.RestorePose();
                }
                last = -1;
            }
        }

        /// <summary>動作テーブル（ActionTableInfo.json）で動く軸。1 ms ごとのローカルの位置・角度を前もって作っておく</summary>
        private class TableDriver : ValueAxis
        {
            public Transform Body;
            public Vector3[] Local;
            private Vector3 keepPos;
            private Quaternion keepRot;

            /// <summary>Local を入れた後に呼ぶ（一番変わる成分を動く向きとし、範囲を出す）</summary>
            public void Init()
            {
                var lo = Vector3.positiveInfinity;
                var hi = Vector3.negativeInfinity;
                foreach (var p in Local)
                {
                    lo = Vector3.Min(lo, p);
                    hi = Vector3.Max(hi, p);
                }
                var d = hi - lo;
                Comp = (d.x >= d.y && d.x >= d.z) ? 0 : (d.y >= d.z) ? 1 : 2;
                SetRange(Local);
            }

            public override float ValueAt(long t) => Local[(int)(t % Cycle)][Comp];

            private void Keep()
            {
                if (last == -1)
                {
                    keepPos = Body.localPosition;
                    keepRot = Body.localRotation;
                }
            }

            private void Set(Vector3 p)
            {
                if (Rotary)
                {
                    Body.localEulerAngles = p;
                }
                else
                {
                    Body.localPosition = p;
                }
            }

            public override void Apply(long t)
            {
                var i = (int)(t % Cycle);
                if (i == last)
                {
                    return;
                }
                Keep();
                Set(Local[i]);
                last = i;
            }

            public override void ApplyValue(float v)
            {
                Keep();
                var p = Local[0];
                p[Comp] = v;
                Set(p);
                last = -2;
            }

            public override void ComputeHash()
            {
                var h = Hasher.New();
                h.Add("T");
                h.Add(Name);
                h.Add(Cycle);
                h.Add(Rotary);
                h.Add(Local);
                Hash = h.Value;
            }

            public override void Restore()
            {
                if (last != -1)
                {
                    Body.localPosition = keepPos;
                    Body.localRotation = keepRot;
                }
                last = -1;
            }
        }
        /// <summary>
        /// 拡張機構（四節リンク・揺動など）で動く軸。主軸（モード変更の時は出力側）の 1 ms ごとの値を機構に入れて解き（ExMechScript.RenewNow）、
        /// 機構が動かす部品（腕など）をその姿勢にする。値は 1 周の位置と同じ表し方（直動は m、回転は °）
        /// </summary>
        private class ExMechDriver : ValueAxis
        {
            public MotionInternal Motion;
            public ExMechScript Ex;
            public Vector3[] Pos;
            /// <summary>動作設定の値が機構の出力側（モード変更）。主軸は機構が決める</summary>
            public bool ModeChange;
            /// <summary>機構が動かす物の一番上（元に戻すため、この下の姿勢を全部取っておく）</summary>
            public readonly List<Transform> Roots = new();
            private readonly List<(Transform tr, Vector3 p, Quaternion r)> saved = new();
            /// <summary>機構が覚えている値（前回の解など）。戻さないと次に本当に動かした時に反対側の解を選ぶ</summary>
            private ExMechState state;
            /// <summary>最後に機構に入れた主軸の値（Pos と同じ表し方。モード変更では使わない）</summary>
            private float lastMain;
            /// <summary>大きく飛ばす時にたどる刻み（回転 2°・直動 2mm）。四節リンクは前回の解に近い方を選ぶので、一度に飛ばすと反対側の解になることがある</summary>
            private const float MaxStepDeg = 2f;
            private const float MaxStepM = 0.002f;

            /// <summary>Pos を入れた後に呼ぶ（一番変わる成分を動く向きとし、範囲を出す）</summary>
            public void Init()
            {
                // モード変更の値は出力側：主軸が回転なら直動、直動なら回転
                Rotary = ModeChange ? !Motion.isRotate : Motion.isRotate;
                var lo = Vector3.positiveInfinity;
                var hi = Vector3.negativeInfinity;
                foreach (var p in Pos)
                {
                    lo = Vector3.Min(lo, p);
                    hi = Vector3.Max(hi, p);
                }
                var d = hi - lo;
                Comp = (d.x >= d.y && d.x >= d.z) ? 0 : (d.y >= d.z) ? 1 : 2;
                SetRange(Pos);
                // 可動範囲（モード変更は出力側の、機構が解ける範囲）
                UseStroke(Motion);
            }

            public override float ValueAt(long t) => Pos[(int)(t % Cycle)][Comp];

            private void Keep()
            {
                if (last != -1)
                {
                    return;
                }
                saved.Clear();
                var seen = new HashSet<Transform>();
                foreach (var r in Roots.Concat(ExMechState.MovedRoots(Ex.MechInfo)))
                {
                    if (r == null)
                    {
                        continue;
                    }
                    foreach (var tr in r.GetComponentsInChildren<Transform>(true))
                    {
                        if (seen.Add(tr))
                        {
                            saved.Add((tr, tr.localPosition, tr.localRotation));
                        }
                    }
                }
                var dt = Ex.DriveTransform;
                if ((dt != null) && seen.Add(dt))
                {
                    saved.Add((dt, dt.localPosition, dt.localRotation));
                }
                state = ExMechState.Capture(Ex);
                // 今の主軸の値（ここから目標までたどる）
                if (!ModeChange)
                {
                    var v = Ex.ReadMainValue();
                    lastMain = Rotary ? v : v / 1000f;
                }
            }

            private void Drive(Vector3 p)
            {
                if (ModeChange)
                {
                    Ex.SetExTarget(p);
                    Ex.RenewNow();
                    return;
                }
                // 主軸を大きく動かす時は、刻みごとに機構を解いてたどる（解の枝を取り違えないように）
                var target = p[Comp];
                var diff = Rotary ? Mathf.DeltaAngle(lastMain, target) : target - lastMain;
                var stepMax = Rotary ? MaxStepDeg : MaxStepM;
                var steps = Mathf.Min(360, Mathf.CeilToInt(Mathf.Abs(diff) / stepMax));
                for (var k = 1; k < steps; k++)
                {
                    var q = p;
                    q[Comp] = lastMain + diff * k / steps;
                    Motion.PoseAt(q);
                    Ex.RenewNow();
                }
                Motion.PoseAt(p);
                Ex.RenewNow();
                lastMain = target;
            }

            public override void Apply(long t)
            {
                var i = (int)(t % Cycle);
                if (i == last)
                {
                    return;
                }
                Keep();
                Drive(Pos[i]);
                last = i;
            }

            public override void ApplyValue(float v)
            {
                Keep();
                var p = Pos[0];
                p[Comp] = v;
                Drive(p);
                last = -2;
            }

            public override void ComputeHash()
            {
                var h = Hasher.New();
                // 版：機構の値の戻し・刻みでたどるを入れた時に 2 にした（前の結果を使い回さない）
                h.Add("E2");
                h.Add(Name);
                h.Add(Cycle);
                h.Add(Rotary);
                h.Add(ModeChange);
                h.Add(Pos);
                h.Add(Min, RangeQ);
                h.Add(Max, RangeQ);
                Hash = h.Value;
            }

            public override void Restore()
            {
                if (last != -1)
                {
                    if (!ModeChange)
                    {
                        Motion.RestorePose();
                    }
                    foreach (var (tr, p, r) in saved)
                    {
                        if (tr != null)
                        {
                            tr.localPosition = p;
                            tr.localRotation = r;
                        }
                    }
                    state?.Restore();
                }
                last = -1;
            }
        }

        /// <summary>
        /// 時間割の軸で動くロボットの、目標の X・Y・Z の 1 つ（動作範囲の計算用。drivers には入れない）。
        /// 値は時間割の軸の値（直動 m・回転 °）で、目標はその × 1000（Kinematics3D と同じ）。範囲は時間割の軸の範囲（可動範囲があればそれ）
        /// </summary>
        private class RobotAxis : ValueAxis
        {
            public RobotDriver Robot;
            public int K;
            public AxisDriver Src;

            public override float ValueAt(long t) => Src.ValueAt(t);
            public override void ApplyValue(float v) => Robot.ApplyComp(K, v);
            public override void Apply(long t)
            {
            }
            public override void Restore() => Robot.Restore();
            public override void ComputeHash()
            {
                Hash = Src.Hash ^ (0x9E3779B97F4A7C15UL * (ulong)(K + 1));
            }
        }

        /// <summary>当てる順（拡張機構は載っている軸の後、ロボットは最後）</summary>
        private static int ApplyOrder(Driver d) => (d is RobotDriver) ? 2 : (d is ExMechDriver) ? 1 : 0;

        private class RobotDriver : Driver
        {
            public string Name;
            public Kinematics3D Kin;
            /// <summary>X・Y・Z の時間割の軸（作れなかった軸は null。その軸は今の目標のまま）</summary>
            public AxisDriver[] Axes;
            private Vector3 keep;
            private bool kept;
            private Vector3 last;
            private bool has;

            public override void Apply(long t)
            {
                if (!kept)
                {
                    keep = Kin.CurrentTarget;
                    kept = true;
                }
                float V(int k, float fallback) => (Axes[k] != null) ? Axes[k].Motion.ValueOf(Axes[k].At(t)) * 1000f : fallback;
                var target = new Vector3(V(0, keep.x), V(1, keep.y), V(2, keep.z));
                if (!has || (target != last))
                {
                    Kin.setTarget(target);
                    last = target;
                    has = true;
                }
            }

            public override void Restore()
            {
                if (kept)
                {
                    Kin.setTarget(keep);
                }
                kept = false;
                has = false;
                hasCur = false;
            }

            /// <summary>動作範囲の計算で、目標の X・Y・Z のうち k だけを値 v（軸の値。目標は × 1000）にする（ほかは前に入れた値・無ければ今の目標）</summary>
            private Vector3 cur;
            private bool hasCur;

            public void ApplyComp(int k, float v)
            {
                if (!kept)
                {
                    keep = Kin.CurrentTarget;
                    kept = true;
                }
                if (!hasCur)
                {
                    cur = keep;
                    hasCur = true;
                }
                cur[k] = v * 1000f;
                Kin.setTarget(cur);
                last = cur;
                has = true;
            }

            public override void ComputeHash()
            {
                var h = Hasher.New();
                h.Add("R");
                // 動作範囲の計算にロボットを入れた版（前の結果の「ロボットは調べない」を使わない）
                h.Add("range-xyz");
                h.Add(Name);
                h.Add(Cycle);
                foreach (var a in Axes)
                {
                    h.Add(a?.Hash ?? 0UL);
                }
                if (Axes.Any(a => a == null))
                {
                    // 作れなかった軸は今の目標のまま
                    h.Add(Kin.CurrentTarget, 1e-4f);
                }
                Hash = h.Value;
            }
        }

        private void ApplyAll(long t)
        {
            for (var order = 0; order <= 2; order++)
            {
                foreach (var d in drivers)
                {
                    if (ApplyOrder(d) == order)
                    {
                        d.Apply(t);
                    }
                }
            }
            stamp++;
        }

        private void RestoreAll()
        {
            foreach (var d in drivers)
            {
                try
                {
                    d.Restore();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
            stamp++;
        }

        /// <summary>部品の凸包の頂点を、今の姿勢のワールド座標にする（同じ姿勢の間は 1 回だけ）</summary>
        private void EnsureWorld(Part p)
        {
            if (p.Stamp == stamp)
            {
                return;
            }
            var l = p.Link;
            if (l.Stamp != stamp)
            {
                l.M = l.Body.localToWorldMatrix;
                var s = l.Body.lossyScale;
                l.Scale = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
                l.Stamp = stamp;
            }
            var v = p.Shape.Verts;
            p.World ??= new Vector3[v.Length];
            for (var i = 0; i < v.Length; i++)
            {
                p.World[i] = l.M.MultiplyPoint3x4(v[i]);
            }
            p.WCenter = l.M.MultiplyPoint3x4(p.Shape.Center);
            p.WRadius = p.Shape.Radius * l.Scale;
            p.Stamp = stamp;
        }

        /// <summary>今の姿勢での組のクリアランス。球どうしで余裕代より離れているとわかる時は、その下限を返す（凸包の計算をしない）</summary>
        private float Clearance(Pair p, out bool exact)
        {
            EnsureWorld(p.A);
            EnsureWorld(p.B);
            var lower = (p.A.WCenter - p.B.WCenter).magnitude - p.A.WRadius - p.B.WRadius;
            if (lower > Margin)
            {
                exact = false;
                return lower;
            }
            exact = true;
            return InterferenceMath.Distance(p.A.World, p.B.World, ref p.Dir, out _, out _);
        }
        #endregion

        #region 組み立て
        private static T Comp<T>(UnitSetting us) where T : class
        {
            T c = null;
            if (us.unitObject != null)
            {
                c = us.unitObject.GetComponent<T>();
            }
            if (((c == null) || ((c is UnityEngine.Object o) && (o == null))) && (us.moveObject != null))
            {
                c = us.moveObject.GetComponent<T>();
            }
            return ((c is UnityEngine.Object u) && (u == null)) ? null : c;
        }

        /// <summary>拡張機構の設定にある部品（機構が 1 つずつ動かす物：腕・リンク・主軸の子など）</summary>
        private static HashSet<Transform> ExMechParts(UnitSetting us)
        {
            var set = new HashSet<Transform>();
            var es = us.exMechSetting;
            if (es == null)
            {
                return set;
            }
            void Add(ExMechChildren c)
            {
                if ((c != null) && (c.gameObject != null))
                {
                    set.Add(c.gameObject.transform);
                }
            }
            foreach (var d in es.datas ?? new List<ExMechModel>())
            {
                Add(d);
                foreach (var c in d.children ?? new List<ExMechChildren>())
                {
                    Add(c);
                }
            }
            foreach (var c in es.main?.children ?? new List<ExMechChildren>())
            {
                Add(c);
            }
            return set;
        }

        /// <summary>自分で動くユニットか（動作がある・ロボット・リニア・バケット・拡張機構）。それ以外は親と一緒に動く</summary>
        private static bool MovesOnItsOwn(UnitSetting us) =>
            ((us.actionSetting?.actions != null) && (us.actionSetting.actions.Count > 0))
            || ((us.actionSetting != null) && us.actionSetting.file)
            || (us.robotSetting != null) || (us.linearSetting != null) || (us.backetSetting != null)
            || ((us.exMechSetting != null) && (us.exMechSetting.type > 0));

        /// <summary>同じチャック（元のユニットと爪、爪どうし）のリンクか。リンクは「+」でつないだ複数のユニットのことがある</summary>
        private bool SameChuck(Link a, Link b)
        {
            if (chuckGroup.Count == 0)
            {
                return false;
            }
            foreach (var ua in a.Unit.Split('+'))
            {
                if (!chuckGroup.TryGetValue(ua, out var ga))
                {
                    continue;
                }
                foreach (var ub in b.Unit.Split('+'))
                {
                    if (chuckGroup.TryGetValue(ub, out var gb) && (ga == gb))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>リンクを足す（同じ動作オブジェクトのリンクがあれば、そこにまとめる）</summary>
        private void AddLink(string unit, string name, Transform body)
        {
            var same = links.Find(l => l.Body == body);
            if (same != null)
            {
                shared.Add($"{same.Name} と {name}（{body.name}）");
                same.Unit += "+" + unit;
                same.Name += "・" + name;
                return;
            }
            links.Add(new Link { Unit = unit, Name = name, Body = body });
        }

        #region 部品と動かし方を調べる時間（重い時に見る）
        private double discoverBuild, discoverInit;
        private long discoverStart;
        private readonly List<(string name, double build, double init)> discoverSlow = new();

        private static double DiscoverMs(long from) => (System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        /// <summary>部品と動かし方を調べた時間の内訳（1 ms 刻みの動きを作る・ストロークを調べる。時間の掛かった軸の上位）</summary>
        private void LogDiscover()
        {
            var total = DiscoverMs(discoverStart);
            var top = string.Join("、", discoverSlow.OrderByDescending(d => d.build + d.init).Take(8).Select(d => $"{d.name}（動き {d.build / 1000.0:0.0} 秒・ストローク {d.init / 1000.0:0.0} 秒）"));
            Debug.Log($"{Tag} 部品と動かし方を調べた時間 {total / 1000.0:0.0} 秒：1 ms 刻みの動きを作る {discoverBuild / 1000.0:0.0} 秒・ストロークを調べる {discoverInit / 1000.0:0.0} 秒（軸 {discoverSlow.Count} 個）。時間の掛かった軸：{top}");
        }
        #endregion

        /// <summary>動かし方とリンクを集める</summary>
        private void Discover()
        {
            links.Clear();
            chuckGroup.Clear();
            parts.Clear();
            linkAxis.Clear();
            linkExtra.Clear();
            ClearLineMeshes();
            pairs.Clear();
            livePairs.Clear();
            intervals.Clear();
            linkIntervals.Clear();
            drivers.Clear();
            boundaries.Clear();
            skipped.Clear();
            shared.Clear();

            var units = (GlobalScript.unitSettings ?? new List<UnitSetting>()).Where(d => (d != null) && (d.moveObject != null)).ToList();
            discoverBuild = 0;
            discoverInit = 0;
            discoverSlow.Clear();
            discoverStart = System.Diagnostics.Stopwatch.GetTimestamp();
            string Key(UnitSetting us) => $"{us.mechId}/{us.name}";

            // ロボットの時間割の軸（見た目は動かさず、ロボットの目標に使う）
            var robotAxes = new HashSet<MotionInternal>();
            foreach (var us in units.Where(d => d.robotSetting != null))
            {
                var kin = Comp<Kinematics3D>(us);
                if ((kin != null) && kin.UsesTimeChartAxes)
                {
                    foreach (var a in kin.TimeChartAxes)
                    {
                        if (a != null)
                        {
                            robotAxes.Add(a);
                        }
                    }
                }
            }

            // 時間割の軸
            var axisOf = new Dictionary<MotionInternal, AxisDriver>();
            foreach (var us in units.Where(d => d.robotSetting == null))
            {
                if (!MovesOnItsOwn(us))
                {
                    continue;
                }
                boundaries.Add(us.moveObject.transform);
                // 動作テーブルで動く軸（時刻 ÷ サイクルの余りでテーブルを引く）
                var table = Comp<MotionActionTable>(us);
                if (table != null)
                {
                    if (!table.HasTable)
                    {
                        skipped.Add($"{Key(us)}：動作テーブルが無い");
                        continue;
                    }
                    var tc = table.TableCycle;
                    var local = new Vector3[tc];
                    var idx = -1;
                    for (var k = 0; k < tc; k++)
                    {
                        local[k] = table.LocalAt(k, ref idx);
                    }
                    var td = new TableDriver { Name = us.name, Body = table.MovingTransform ?? us.moveObject.transform, Rotary = table.isRotate, Local = local, Cycle = tc };
                    td.Init();
                    td.Moves.Add(td.Body);
                    drivers.Add(td);
                    AddLink(Key(us), us.name, us.moveObject.transform);
                    SetLinkAxis(us.moveObject.transform, td);
                    continue;
                }
                var motion = Comp<MotionInternal>(us);
                if ((motion != null) && (us.exMechSetting != null) && (us.exMechSetting.type > 0) && (motion.exScript != null))
                {
                    // 拡張機構：主軸の値で機構を解いて腕などを動かす。機構が動かす部品は 1 つずつリンクにする（腕ごとに凸包が付いて動く）
                    if (GlobalScript.UnitCycle(us.actionSetting?.mechId ?? us.mechId, us.actionSetting?.cycle ?? 0) <= 0)
                    {
                        skipped.Add($"{Key(us)}：ユニットのサイクルもマスターサイクルも 0");
                        continue;
                    }
                    if (!motion.TryBuildCycle(out var epos, out var ecyc, true) || (ecyc <= 0) || (motion.exScript.MechInfo == null))
                    {
                        skipped.Add($"{Key(us)}：拡張機構の 1 ms 刻みの動きを作れない");
                        continue;
                    }
                    var ed = new ExMechDriver { Name = us.name, Motion = motion, Ex = motion.exScript, Pos = epos, Cycle = ecyc, ModeChange = motion.IsExModeChange };
                    ed.Init();
                    var exParts = ExMechParts(us).Where(p => p != null).ToList();
                    var exObj = (us.unitObject != null) ? us.unitObject.transform.Find(us.name + "(ExMech)") : null;
                    var roots = new List<Transform> { us.moveObject.transform };
                    if (exObj != null)
                    {
                        roots.Add(exObj);
                    }
                    roots.AddRange(exParts);
                    var drv = motion.exScript.DriveTransform;
                    if (drv != null)
                    {
                        roots.Add(drv);
                    }
                    roots = roots.Distinct().ToList();
                    ed.Roots.AddRange(roots.Where(r => !roots.Exists(o => (o != r) && r.IsChildOf(o))));
                    ed.Moves.AddRange(roots);
                    ed.Moves.AddRange(motion.ChuckChildUnits.Select(c => c.moveObject.transform));
                    drivers.Add(ed);
                    AddLink(Key(us), us.name, us.moveObject.transform);
                    SetLinkAxis(us.moveObject.transform, ed);
                    foreach (var p in exParts.Where(p => p != us.moveObject.transform))
                    {
                        boundaries.Add(p);
                        AddLink(Key(us), $"{us.name} {p.name}", p);
                        SetLinkAxis(p, ed);
                    }
                    foreach (var child in motion.ChuckChildUnits)
                    {
                        boundaries.Add(child.moveObject.transform);
                        AddLink(Key(child), child.name, child.moveObject.transform);
                        SetLinkAxis(child.moveObject.transform, ed);
                        chuckGroup[Key(us)] = Key(us);
                        chuckGroup[Key(child)] = Key(us);
                    }
                    continue;
                }
                if (motion == null)
                {
                    skipped.Add($"{Key(us)}：内部動作の軸ではない（リニア・バケット・拡張機構など）");
                    continue;
                }
                if (GlobalScript.UnitCycle(us.actionSetting?.mechId ?? us.mechId, us.actionSetting?.cycle ?? 0) <= 0)
                {
                    skipped.Add($"{Key(us)}：ユニットのサイクルもマスターサイクルも 0");
                    continue;
                }
                var tb0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var built = motion.TryBuildCycle(out var pos, out var cyc);
                discoverBuild += DiscoverMs(tb0);
                if (!built || (cyc <= 0))
                {
                    skipped.Add($"{Key(us)}：1 ms 刻みの動きを作れない（回り続ける軸・バケット・拡張機構のモード変更など）");
                    continue;
                }
                var d = new AxisDriver { Name = us.name, Motion = motion, Pos = pos, Cycle = cyc, Pose = !robotAxes.Contains(motion) };
                var ti0 = System.Diagnostics.Stopwatch.GetTimestamp();
                d.Init();
                var initMs = DiscoverMs(ti0);
                discoverInit += initMs;
                discoverSlow.Add((us.name, DiscoverMs(tb0) - initMs, initMs));
                if (d.Pose)
                {
                    d.Moves.Add(us.moveObject.transform);
                    d.Moves.AddRange(motion.ChuckChildUnits.Select(c => c.moveObject.transform));
                }
                drivers.Add(d);
                axisOf[motion] = d;
                if (d.Pose)
                {
                    AddLink(Key(us), us.name, us.moveObject.transform);
                    SetLinkAxis(us.moveObject.transform, d);
                    // 同期ユニット（ChuckUnitInfo の子。この軸の位置 × 倍率・向き＋オフセットで動く。PoseAt が一緒に動かす）
                    foreach (var child in motion.ChuckChildUnits)
                    {
                        boundaries.Add(child.moveObject.transform);
                        AddLink(Key(child), child.name, child.moveObject.transform);
                        SetLinkAxis(child.moveObject.transform, d);
                        chuckGroup[Key(us)] = Key(us);
                        chuckGroup[Key(child)] = Key(us);
                    }
                }
            }

            // ロボット
            foreach (var us in units.Where(d => d.robotSetting != null))
            {
                boundaries.Add(us.moveObject.transform);
                var kin = Comp<Kinematics3D>(us);
                var probe = (kin as IJointProbe) ?? Comp<IJointProbe>(us);
                if ((kin == null) || !kin.UsesTimeChartAxes)
                {
                    skipped.Add($"{Key(us)}：時間割の軸で動くロボットではない（外部・ROS など）");
                    continue;
                }
                if ((probe == null) || (probe.JointCount == 0))
                {
                    skipped.Add($"{Key(us)}：関節で動く部品が分からない（この型のロボットはまだ対応していない）");
                    continue;
                }
                var axes = new AxisDriver[3];
                for (var k = 0; k < 3; k++)
                {
                    var a = (k < kin.TimeChartAxes.Count) ? kin.TimeChartAxes[k] : null;
                    if ((a != null) && axisOf.TryGetValue(a, out var ad))
                    {
                        axes[k] = ad;
                    }
                }
                if (axes.All(a => a == null))
                {
                    skipped.Add($"{Key(us)}：時間割の軸の 1 ms 刻みの動きを作れない");
                    continue;
                }
                var rd = new RobotDriver { Name = Key(us), Kin = kin, Axes = axes, Cycle = axes.Where(a => a != null).Max(a => a.Cycle) };
                rd.Moves.AddRange(probe.MovingParts.Where(d => (d != null) && (d != us.moveObject.transform)).Distinct());
                drivers.Add(rd);
                AddLink(Key(us), $"{us.name} 台", us.moveObject.transform);
                foreach (var p in probe.MovingParts.Where(d => d != null).Distinct())
                {
                    boundaries.Add(p);
                    if (p != us.moveObject.transform)
                    {
                        AddLink(Key(us), $"{us.name} {p.name}", p);
                    }
                }
                // 動作範囲の計算：腕の部品は、一番大きく動く目標の軸を自分の軸に、残りを載っている先の軸と同じ扱いにする
                var names = new[] { "X", "Y", "Z" };
                var rAxes = new List<RobotAxis>();
                for (var k = 0; k < 3; k++)
                {
                    var src = axes[k];
                    if ((src != null) && (src.Max > src.Min))
                    {
                        rAxes.Add(new RobotAxis
                        {
                            Robot = rd, K = k, Src = src, Name = $"{us.name} {names[k]}", Rotary = src.Rotary,
                            Min = src.Min, Max = src.Max, StrokeRange = src.StrokeRange, Cycle = src.Cycle,
                        });
                    }
                }
                if (rAxes.Count > 0)
                {
                    var main = rAxes.OrderByDescending(a => a.Display(a.Max) - a.Display(a.Min)).First();
                    var extra = rAxes.Where(a => a != main).Cast<ValueAxis>().ToList();
                    foreach (var p in probe.MovingParts.Where(d => (d != null) && (d != us.moveObject.transform)).Distinct())
                    {
                        SetLinkAxis(p, main, extra);
                    }
                }
            }

            foreach (var l in links)
            {
                boundaries.Add(l.Body);
            }
            // 同期ユニットで、元の軸を動かせなかった物は、動かない部分に入れない（動く物を止まった形で調べないように）
            foreach (var us in units)
            {
                foreach (var child in Comp<AxisMotionBase>(us)?.ChuckChildUnits ?? Enumerable.Empty<UnitSetting>())
                {
                    if (boundaries.Add(child.moveObject.transform))
                    {
                        skipped.Add($"{Key(child)}：同期の元（{us.name}）を動かせない");
                    }
                }
            }
            // ワーク（段ボール・流れる物）は機械の部品ではないので形にしない（掴んでいる間はフィーダーなどの下に入る）
            works = 0;
            foreach (var w in FindObjectsByType<CardboardScript>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                boundaries.Add(w.transform);
                works++;
            }
            foreach (var w in FindObjectsByType<ObjectScript>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                boundaries.Add(w.transform);
                works++;
            }
            // すぐ上のリンク
            var byBody = links.ToDictionary(l => l.Body, l => l);
            foreach (var l in links)
            {
                for (var p = l.Body.parent; p != null; p = p.parent)
                {
                    if (byBody.TryGetValue(p, out var parent))
                    {
                        l.Parent = parent;
                        break;
                    }
                }
            }

            // 動かない部分（フレームなど）：全ユニットの共通の親の下で、どのユニット・ワークにも入らない部品。
            // 動く部品の動く範囲に近い物だけ形にする（Run）。どのリンクの「すぐ上」にもしない（載っている物とも調べ、1 周ずっと重なる組は取付と見て外す）
            frame = null;
            Transform root = null;
            foreach (var us in units)
            {
                var tr = us.moveObject.transform;
                if (root == null)
                {
                    root = tr.parent;
                    continue;
                }
                while ((root != null) && !tr.IsChildOf(root))
                {
                    root = root.parent;
                }
            }
            // ユニットの無いプレハブ（フレームだけ・隣の機械など）も当たる可能性があるので、読み込んだプレハブ全部（PrefabObjects）から探す
            var prefabs = GameObject.Find("PrefabObjects");
            if ((prefabs != null) && ((root == null) || root.IsChildOf(prefabs.transform)))
            {
                root = prefabs.transform;
            }
            if (root != null)
            {
                frame = new Link { Unit = "(動かない部分)", Name = "動かない部分", Body = root, IsStatic = true };
                links.Add(frame);
            }
        }

        /// <summary>
        /// 動く部品の動く範囲（1 周の箱に余裕代の 2 倍を足した物）に近くて調べる、動かない部品の一覧を
        /// StreamingAssets/Datas/InterferenceStaticNear.csv に書く（Excel で開けるよう BOM 付きの UTF-8）
        /// </summary>
        private static void WriteNearStaticCsv(List<(PartShapeBuilder.Item item, HashSet<string> links)> nearBy)
        {
            try
            {
                static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
                var sb = new StringBuilder();
                sb.AppendLine("部品,CAD のパス,近くを動くリンク");
                foreach (var (it, ls) in nearBy.OrderBy(d => d.item.Node != null ? d.item.Node.name : ""))
                {
                    var node = it.Node;
                    string path = null;
                    for (var n = node; (n != null) && (path == null); n = n.parent)
                    {
                        if (GlobalScript.designPaths.TryGetValue(n.gameObject, out var dp))
                        {
                            path = dp.Replace('\\', '/');
                        }
                    }
                    sb.AppendLine($"{Q(node != null ? node.name : it.Name)},{Q(path)},{Q(string.Join("・", ls.OrderBy(x => x)))}");
                }
                var file = Path.Combine(Application.streamingAssetsPath, "Datas", "InterferenceStaticNear.csv");
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
                Debug.Log($"{Tag} 動く範囲に近い動かない部品 {nearBy.Count} 個を {file} に書きました");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"{Tag} 動く範囲に近い動かない部品の一覧を書けませんでした：{ex.Message}");
            }
        }

        /// <summary>動かない部分のリンク（読み込んだプレハブ全部）</summary>
        private Link frame;

        private static long Gcd(long a, long b)
        {
            while (b != 0)
            {
                (a, b) = (b, a % b);
            }
            return a;
        }
        #endregion

        #region 計算（数フレームに分ける）
        private IEnumerator Run()
        {
            var total = System.Diagnostics.Stopwatch.StartNew();
            var work = new System.Diagnostics.Stopwatch();
            Progress = 0f;
            Status = "準備中";
            yield return null;

            // 前の結果：ファイルに書いている途中なら待つ。初めの 1 回はファイルから読む
            cachePath ??= Path.Combine(Application.persistentDataPath, "InterferenceCache.bin");
            while ((cacheIo != null) && !cacheIo.IsCompleted)
            {
                yield return null;
            }
            if (!cacheLoaded)
            {
                Status = "前の結果を読んでいます";
                var load = Task.Run(LoadCache);
                while (!load.IsCompleted)
                {
                    yield return null;
                }
                cacheLoaded = true;
            }
            generation++;
            PartShapeBuilder.PurgeMeshes();

            Status = "部品と動かし方を調べています";
            Discover();
            LogDiscover();
            Margin = Setting.marginMm / 1000f;
            var rec = RecordMargin(Margin);
            var budget = Math.Max(1f, Setting.frameBudgetMs);

            // 1 周＝全部のサイクルの最小公倍数
            long lcm = 1;
            foreach (var c in drivers.Select(d => (long)d.Cycle).Distinct())
            {
                lcm = lcm / Gcd(lcm, c) * c;
                if (lcm > int.MaxValue)
                {
                    break;
                }
            }
            FullCycleMs = drivers.Count > 0 ? lcm : 0;
            CycleMs = Math.Min(FullCycleMs, Math.Max(1, Setting.maxSweepMs));
            var cycles = string.Join("・", drivers.Select(d => d.Cycle).Distinct().OrderBy(c => c).Select(c => $"{c}"));
            // リンクの動きの番号（変わったリンクの組だけ計算し直す）
            Status = "動きの番号を作っています";
            ComputeLinkSigs();

            // 部品の形（メッシュを読むのはメインスレッド、凹んだ部品を分けて凸包を作るのは別スレッド）
            Status = "部品の形を作っています";
            var builder = new PartShapeBuilder
            {
                MinSize = Setting.minPartMm / 1000f,
                MaxPieces = Math.Max(1, Setting.maxPiecesPerPart),
                SplitGain = Setting.splitGain,
                MinPieceSize = Setting.minPieceMm / 1000f,
                Generation = generation,
            };
            var items = new List<PartShapeBuilder.Item>();
            work.Start();
            var frameItems = new List<PartShapeBuilder.Item>();
            foreach (var l in links)
            {
                builder.Collect(l.Body, boundaries, l, (l == frame) ? frameItems : items);
                if (work.Elapsed.TotalMilliseconds > budget)
                {
                    work.Stop();
                    yield return null;
                    work.Reset();
                    work.Start();
                }
            }
            work.Stop();
            var shapeTask = Task.Run(() => builder.Build(items));
            while (!shapeTask.IsCompleted)
            {
                yield return null;
            }
            if (shapeTask.IsFaulted)
            {
                Status = "形づくりで例外";
                Debug.LogException(shapeTask.Exception?.GetBaseException() ?? new Exception("形づくりで例外"));
                routine = null;
                yield break;
            }
            var flat = 0;
            foreach (var (owner, s) in shapeTask.Result)
            {
                if (s.Tris == null)
                {
                    flat++;
                }
                var l = (Link)owner;
                var p = new Part { Link = l, Shape = s, Index = parts.Count };
                l.Parts.Add(p);
                parts.Add(p);
            }
            var shapeMs = total.ElapsedMilliseconds;
            var stats = new Stats
            {
                Cycles = cycles, ShapeMs = shapeMs, SmallSkipped = builder.SkippedSmall, Flat = flat, Split = builder.SplitParts,
                ShapeReused = builder.Reused, ShapeBuilt = builder.Built,
            };

            if ((CycleMs <= 0) || (parts.Count < 2))
            {
                Status = "調べる物がありません";
                stats.TotalMs = total.ElapsedMilliseconds;
                Log(stats, new List<string>());
                routine = null;
                yield break;
            }

            // 1) 動く範囲（箱）と、部品の点の速さ（箱の 8 隅の動き。剛体の点の速さは箱の隅で一番大きい）
            Status = "動く範囲を調べています";
            var stride = Math.Max(1, Setting.prepassStrideMs);
            var prevCorners = parts.Select(p => new Vector3[8]).ToArray();
            var maxStep = new float[parts.Count];
            var computeMs = 0.0;
            // 動きと形が前と同じリンクは、前の箱を使う（どれか 1 つの部品でも無ければ、そのリンクは測り直す）
            var prepKeys = new ulong[parts.Count];
            var prepLinks = new List<Link>();
            foreach (var l in links)
            {
                if ((l == frame) || (l.Parts.Count == 0))
                {
                    continue;
                }
                var all = true;
                foreach (var p in l.Parts)
                {
                    prepKeys[p.Index] = PrepKey(l, p, stride);
                    if (prepCache.TryGetValue(prepKeys[p.Index], out var e))
                    {
                        p.Box = e.Box;
                        maxStep[p.Index] = e.Step;
                        e.Gen = generation;
                    }
                    else
                    {
                        all = false;
                    }
                }
                if (!all)
                {
                    prepLinks.Add(l);
                }
            }
            if (cacheOnly && (prepLinks.Count > 0))
            {
                CacheOnlyMissed($"動く範囲 {prepLinks.Count} リンク");
                yield break;
            }
            stats.PrepLinks = links.Count(l => (l != frame) && (l.Parts.Count > 0));
            stats.PrepMeasured = prepLinks.Count;
            var prepDrivers = DriversFor(prepLinks);
            long t = 0;
            var first = true;
            while ((t < CycleMs) && (prepLinks.Count > 0))
            {
                work.Restart();
                try
                {
                    while ((t < CycleMs) && (work.Elapsed.TotalMilliseconds < budget))
                    {
                        ApplySome(t, prepDrivers);
                        foreach (var l in prepLinks)
                        {
                            var lm = l.Body.localToWorldMatrix;
                            foreach (var p in l.Parts)
                            {
                                var i = p.Index;
                                var pc = prevCorners[i];
                                for (var k = 0; k < 8; k++)
                                {
                                    var w = lm.MultiplyPoint3x4(p.Shape.Corners[k]);
                                    if (first && (k == 0))
                                    {
                                        p.Box = new Bounds(w, Vector3.zero);
                                    }
                                    else
                                    {
                                        p.Box.Encapsulate(w);
                                    }
                                    if (!first)
                                    {
                                        var step = (w - pc[k]).magnitude;
                                        if (step > maxStep[i])
                                        {
                                            maxStep[i] = step;
                                        }
                                    }
                                    pc[k] = w;
                                }
                            }
                        }
                        first = false;
                        t += stride;
                    }
                }
                finally
                {
                    RestoreAll();
                }
                computeMs += work.Elapsed.TotalMilliseconds;
                Progress = 0.2f * t / CycleMs;
                yield return null;
            }
            foreach (var l in prepLinks)
            {
                foreach (var p in l.Parts)
                {
                    prepCache[prepKeys[p.Index]] = new LinkPrep { Box = p.Box, Step = maxStep[p.Index], Gen = generation };
                }
            }
            for (var i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                p.IsStatic = maxStep[i] <= 1e-6f;
                // 1 回の間隔で動いた分は箱の外へ出ることがあるので、その分広げる
                p.Box.Expand(2f * maxStep[i]);
            }
            // 1') 動かない部分：動く部品の動く範囲（箱）に近い部品だけ形にする（遠いフレーム・カバーは調べても当たらない）
            if ((frame != null) && (frameItems.Count > 0))
            {
                Status = "動かない部分の形を作っています";
                work.Restart();
                var moving = parts.Where(p => !p.IsStatic).Select(p => { var b = p.Box; b.Expand(2f * Margin); return (box: b, link: p.Link); }).ToList();
                var fm = frame.Body.localToWorldMatrix;
                var near = new List<PartShapeBuilder.Item>();
                var nearBy = new List<(PartShapeBuilder.Item item, HashSet<string> links)>();
                foreach (var it in frameItems)
                {
                    var wb = it.WorldBounds(fm);
                    HashSet<string> hit = null;
                    foreach (var (b, ml) in moving)
                    {
                        if (b.Intersects(wb))
                        {
                            hit ??= new HashSet<string>();
                            hit.Add(ml.Name);
                        }
                    }
                    if (hit != null)
                    {
                        near.Add(it);
                        nearBy.Add((it, hit));
                    }
                }
                WriteNearStaticCsv(nearBy);
                computeMs += work.Elapsed.TotalMilliseconds;
                var frameBuilder = new PartShapeBuilder
                {
                    MinSize = builder.MinSize,
                    MaxPieces = builder.MaxPieces,
                    SplitGain = builder.SplitGain,
                    MinPieceSize = builder.MinPieceSize,
                    Generation = generation,
                };
                var frameTask = Task.Run(() => frameBuilder.Build(near));
                while (!frameTask.IsCompleted)
                {
                    yield return null;
                }
                if (frameTask.IsFaulted)
                {
                    Status = "形づくりで例外";
                    Debug.LogException(frameTask.Exception?.GetBaseException() ?? new Exception("形づくりで例外"));
                    routine = null;
                    yield break;
                }
                foreach (var (_, s) in frameTask.Result)
                {
                    if (s.Tris == null)
                    {
                        stats.Flat++;
                    }
                    var p = new Part { Link = frame, Shape = s, Index = parts.Count, IsStatic = true };
                    p.Box = new Bounds(fm.MultiplyPoint3x4(s.Corners[0]), Vector3.zero);
                    foreach (var c in s.Corners)
                    {
                        p.Box.Encapsulate(fm.MultiplyPoint3x4(c));
                    }
                    frame.Parts.Add(p);
                    parts.Add(p);
                }
                stats.FrameItems = frameItems.Count;
                stats.FrameNear = near.Count;
                stats.SmallSkipped += frameBuilder.SkippedSmall;
                stats.Split += frameBuilder.SplitParts;
                stats.ShapeReused += frameBuilder.Reused;
                stats.ShapeBuilt += frameBuilder.Built;
            }

            foreach (var l in links)
            {
                l.IsStatic = l.Parts.All(p => p.IsStatic);
                if (l.Parts.Count > 0)
                {
                    l.Box = l.Parts[0].Box;
                    foreach (var p in l.Parts)
                    {
                        l.Box.Encapsulate(p.Box);
                    }
                }
            }

            // 2) 組の絞り込み（リンクの箱 → 部品の箱）
            Status = "組を絞っています";
            var mounted = 0;
            var chuckSkipped = 0;
            for (var i = 0; i < links.Count; i++)
            {
                for (var j = i + 1; j < links.Count; j++)
                {
                    var A = links[i];
                    var B = links[j];
                    if ((A.Parts.Count == 0) || (B.Parts.Count == 0) || (A.Unit == B.Unit) || (A.IsStatic && B.IsStatic))
                    {
                        continue;
                    }
                    if ((A.Parent == B) || (B.Parent == A))
                    {
                        mounted++;
                        continue;
                    }
                    if (SameChuck(A, B))
                    {
                        chuckSkipped++;
                        continue;
                    }
                    var la = A.Box;
                    la.Expand(2f * Margin);
                    if (!la.Intersects(B.Box))
                    {
                        continue;
                    }
                    stats.LinkPairs++;
                    foreach (var pa in A.Parts)
                    {
                        var ba = pa.Box;
                        ba.Expand(2f * Margin);
                        foreach (var pb in B.Parts)
                        {
                            if (pa.IsStatic && pb.IsStatic)
                            {
                                continue;
                            }
                            stats.Candidates++;
                            if (ba.Intersects(pb.Box))
                            {
                                pairs.Add(new Pair { A = pa, B = pb });
                            }
                        }
                    }
                }
            }
            stats.Mounted = mounted;
            stats.ChuckSkipped = chuckSkipped;
            yield return null;

            // 3) 1 ms ごと。前の結果を使えない組だけ計算する（2 つのリンクの動き・部品の形・1 周の長さが同じで、余裕代を出し直せる組は使い回す）。
            //    姿勢を当ててリンクの行列を記録するのはメインスレッド、距離の計算は別スレッド
            //    （区切りごとに、記録 → 計算 を繰り返す。計算の間も画面は止まらない）
            Status = "1 ms ごとに調べています";
            var n = pairs.Count;
            stats.Checked = n;
            var results = new PairResult[n];
            var todo = new List<int>();
            for (var k = 0; k < n; k++)
            {
                pairs[k].Key = PairKey(pairs[k].A, pairs[k].B);
                if (pairCache.TryGetValue(pairs[k].Key, out var r) && Usable(r))
                {
                    r.Gen = generation;
                    results[k] = r;
                }
                else
                {
                    todo.Add(k);
                }
            }
            stats.PairsReused = n - todo.Count;
            if (cacheOnly && (todo.Count > 0))
            {
                CacheOnlyMissed($"1 周 {todo.Count} 組");
                yield break;
            }
            if (todo.Count > 0)
            {
                var subPairs = todo.Select(k => pairs[k]).ToList();
                var subLinks = subPairs.SelectMany(p => new[] { p.A.Link, p.B.Link }).Distinct().ToList();
                var subDrivers = DriversFor(subLinks);
                var m = subLinks.Count;
                var linkIndex = new Dictionary<Link, int>();
                for (var j = 0; j < m; j++)
                {
                    linkIndex[subLinks[j]] = j;
                }
                var sweep = new Sweep(Margin, rec, subPairs.Count);
                currentSweep = sweep;
                sweep.Prepare(parts, subPairs, linkIndex);

                // 行列の記録は 1 区切り 256 MB まで
                var segLen = (int)Math.Max(1000, Math.Min(CycleMs, 256L * 1024 * 1024 / (Math.Max(1, m) * 68L)));
                var mats = new Matrix4x4[segLen * m];
                var scales = new float[segLen * m];
                for (long seg = 0; seg < CycleMs; seg += segLen)
                {
                    var segN = (int)Math.Min(segLen, CycleMs - seg);
                    var i = 0;
                    while (i < segN)
                    {
                        work.Restart();
                        try
                        {
                            while ((i < segN) && (work.Elapsed.TotalMilliseconds < budget))
                            {
                                ApplySome(seg + i, subDrivers);
                                for (var j = 0; j < m; j++)
                                {
                                    var b = subLinks[j].Body;
                                    mats[i * m + j] = b.localToWorldMatrix;
                                    var s = b.lossyScale;
                                    scales[i * m + j] = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
                                }
                                i++;
                            }
                        }
                        finally
                        {
                            RestoreAll();
                        }
                        computeMs += work.Elapsed.TotalMilliseconds;
                        Progress = 0.2f + 0.6f * (seg + i * 0.5f) / CycleMs;
                        yield return null;
                    }
                    var calc = System.Diagnostics.Stopwatch.StartNew();
                    var segStart = seg;
                    var task = Task.Run(() => sweep.Run(segStart, segN, mats, scales, m));
                    while (!task.IsCompleted)
                    {
                        Progress = 0.2f + 0.6f * (seg + segN * (0.5f + 0.5f * sweep.Done / Math.Max(1, segN))) / CycleMs;
                        yield return null;
                    }
                    stats.ThreadMs += calc.Elapsed.TotalMilliseconds;
                    if (task.IsFaulted)
                    {
                        Status = "計算で例外";
                        Debug.LogException(task.Exception?.GetBaseException() ?? new Exception("計算で例外"));
                        currentSweep = null;
                        routine = null;
                        yield break;
                    }
                }
                currentSweep = null;
                stats.Evaluations = sweep.Evaluations;
                stats.Exact = sweep.Exact;
                stats.RecordDropped = sweep.DroppedCount;
                for (var j = 0; j < todo.Count; j++)
                {
                    var r = sweep.Result(j, CycleMs, FullCycleMs);
                    r.Gen = generation;
                    results[todo[j]] = r;
                    pairCache[pairs[todo[j]].Key] = r;
                }
            }
            stats.ComputeMs = computeMs;

            // 4) 区間をまとめる（前の結果で余裕代が違う組は、残したすき間から出し直す）
            var always = new List<(Pair p, float min)>();
            var kept = new List<Pair>();
            var perPair = new List<List<Interval>>();
            for (var k = 0; k < n; k++)
            {
                var pr = pairs[k];
                var r = results[k];
                pr.MinClearance = r.MinC;
                pr.TimeOfMin = r.TMin;
                pr.Dir = r.Dir;
                if (r.AllNeg)
                {
                    always.Add((pr, pr.MinClearance));
                    continue;
                }
                kept.Add(pr);
                perPair.Add(IntervalsFor(r));
            }
            pairs.Clear();
            pairs.AddRange(kept);
            for (var k = 0; k < kept.Count; k++)
            {
                foreach (var iv in perPair[k])
                {
                    var v = iv;
                    v.Pair = k;
                    intervals.Add(v);
                }
            }
            intervals.Sort((x, y) => x.Start.CompareTo(y.Start));
            BuildLinkIntervals();

            // 5) 動作範囲（ストロークの端から端まで）で当たる可能性のある組と、当たる範囲（PLC のインターロック・カムポジ用）
            Status = "動作範囲で当たる可能性を調べています";
            cacheMiss = null;
            var ranges = RunRanges(budget, stats);
            while (ranges.MoveNext())
            {
                yield return ranges.Current;
            }
            if (cacheMiss != null)
            {
                CacheOnlyMissed(cacheMiss);
                yield break;
            }

            // 再生中に調べる組（1 周の中で、余裕代の 3 倍より近づく組）
            foreach (var pr in pairs.Where(d => d.MinClearance < Margin * 3f))
            {
                livePairs.Add(pr);
                pr.A.Live = true;
                pr.B.Live = true;
            }

            Progress = 1f;
            IsReady = true;
            ResultVersion++;
            Status = "完了";
            runStartedAt = -1f;
            stats.TotalMs = total.ElapsedMilliseconds;
            Log(stats, AlwaysByLink(always));
            routine = null;
            // 次の計算・次の起動で使えるよう、結果をファイルに書く（別スレッド）
            if (cacheOnly)
            {
                // 前の結果だけで出した：書き直す物は無い
                Debug.Log($"{Tag} 前の結果を読みました（Calculate を押さなくても結果を出しています。部品やタイムチャートを変えた時は Calculate で計算し直してください）");
                cacheOnly = false;
            }
            else
            {
                SaveCacheAsync();
            }
        }

        /// <summary>部品の組の区間を、リンクの組・種類ごとに、時間が重なる物どうしつなぐ</summary>
        private void BuildLinkIntervals()
        {
            foreach (var g in intervals.GroupBy(d => (pairs[d.Pair].A.Link, pairs[d.Pair].B.Link, d.Kind)))
            {
                LinkInterval? cur = null;
                foreach (var iv in g.OrderBy(d => d.Start))
                {
                    if ((cur != null) && (iv.Start <= cur.Value.End))
                    {
                        var c = cur.Value;
                        c.End = Mathf.Max(c.End, iv.End);
                        c.PartPairs++;
                        if (iv.MinClearance < c.MinClearance)
                        {
                            c.MinClearance = iv.MinClearance;
                            c.TimeOfMin = iv.TimeOfMin;
                            c.Worst = pairs[iv.Pair];
                        }
                        cur = c;
                        continue;
                    }
                    if (cur != null)
                    {
                        linkIntervals.Add(cur.Value);
                    }
                    cur = new LinkInterval
                    {
                        A = g.Key.Item1, B = g.Key.Item2, Kind = g.Key.Kind,
                        Start = iv.Start, End = iv.End, MinClearance = iv.MinClearance, TimeOfMin = iv.TimeOfMin,
                        PartPairs = 1, Worst = pairs[iv.Pair],
                    };
                }
                if (cur != null)
                {
                    linkIntervals.Add(cur.Value);
                }
            }
            linkIntervals.Sort((x, y) => x.Start.CompareTo(y.Start));
        }

        private static List<string> AlwaysByLink(List<(Pair p, float min)> always)
        {
            return always.GroupBy(d => (d.p.A.Link, d.p.B.Link))
                .Select(g => $"{g.Key.Item1.Name} ↔ {g.Key.Item2.Name}：部品の組 {g.Count()}（例 {g.First().p.A.Shape.Name} ↔ {g.First().p.B.Shape.Name}）")
                .ToList();
        }
        #endregion

        #region 再生中
        /// <summary>今の姿勢で、近づく組の距離を出して色を決める</summary>
        private void EvaluateLive()
        {
            foreach (var p in parts)
            {
                p.Level = 0;
            }
            stamp++;
            Pair worst = null;
            var best = float.PositiveInfinity;
            foreach (var p in livePairs)
            {
                if ((p.A.Link.Body == null) || (p.B.Link.Body == null))
                {
                    continue;
                }
                var c = Clearance(p, out _);
                var lv = (c < 0f) ? 2 : (c < Margin) ? 1 : 0;
                p.A.Level = Math.Max(p.A.Level, lv);
                p.B.Level = Math.Max(p.B.Level, lv);
                if (c < best)
                {
                    best = c;
                    worst = p;
                }
            }
            LiveWorst = worst;
            LiveWorstClearance = best;
            if (worst != null)
            {
                InterferenceMath.Distance(worst.A.World, worst.B.World, ref worst.Dir, out var oa, out var ob);
                LiveWorstOnA = oa;
                LiveWorstOnB = ob;
            }
        }

        /// <summary>重い処理の時間を、5 ms を超えた時だけ出す（同じ物は 2 秒に 1 回まで）</summary>
        private readonly Dictionary<string, float> slowLogAt = new();

        private void SlowLog(string what, double ms, string detail)
        {
            if (ms <= 5.0)
            {
                return;
            }
            var now = Time.realtimeSinceStartup;
            if (slowLogAt.TryGetValue(what, out var at) && (now - at < 2f))
            {
                return;
            }
            slowLogAt[what] = now;
            Debug.Log($"{Tag} {what} に {ms:0.0} ms 掛かりました（{detail}）");
        }

        private void OnDrawGizmos()
        {
            var tg = System.Diagnostics.Stopwatch.GetTimestamp();
            DrawGizmoHulls();
            SlowLog("Gizmos（OnDrawGizmos）", DiscoverMs(tg), $"部品 {parts.Count}");
        }

        private void DrawGizmoHulls()
        {
            var mode = Setting.gizmoMode;
            if ((mode <= 0) || !IsReady)
            {
                return;
            }
            foreach (var p in parts)
            {
                if ((p.Link.Body == null) || ((mode == 1) && (p.Level == 0)) || ((mode == 2) && !p.Live && (p.Level == 0)))
                {
                    continue;
                }
                Gizmos.color = (p.Level == 2) ? Color.red : (p.Level == 1) ? new Color(1f, 0.6f, 0f) : new Color(0.2f, 0.6f, 1f, 0.6f);
                DrawHull(p);
            }
            if ((LiveWorst != null) && (LiveWorstClearance < Margin))
            {
                Gizmos.color = (LiveWorstClearance < 0f) ? Color.red : new Color(1f, 0.6f, 0f);
                Gizmos.DrawLine(LiveWorstOnA, LiveWorstOnB);
            }
        }

        #region 凸包の表示（Use Collision Detection が ON で結果がある間。ビルドでも見える。描く物は Hull View）
        // 3D の表示の中で描く（メインのカメラだけ。メニューなどの UI はその上に重なる）。部品に隠れても見えるよう一番手前に描く
        private Material[] lineMaterials;
        private readonly Dictionary<PartShape, Mesh> lineMeshes = new();

        private static readonly Color HullBlue = new(0.2f, 0.6f, 1f, 0.6f);
        private static readonly Color HullOrange = new(1f, 0.6f, 0f, 1f);
        private static readonly Color HullRed = new(1f, 0.1f, 0.1f, 1f);

        // 半透明の塗り（Hull Style が Fill・Fill + Line の時）
        private Material[] fillMaterials;
        private readonly Dictionary<PartShape, Mesh> fillMeshes = new();
        private static readonly Color FillBlue = new(0.2f, 0.6f, 1f, 0.18f);
        private static readonly Color FillOrange = new(1f, 0.6f, 0f, 0.35f);
        private static readonly Color FillRed = new(1f, 0.1f, 0.1f, 0.4f);

        private void DrawHulls()
        {
            var mode = Setting.gizmoMode;
            if ((mode <= 0) || !IsReady || !GlobalScript.isCollision)
            {
                return;
            }
            // ロード（F5）などで材質が消されていたら作り直す（消えたまま描かないで終わらないように）
            if ((lineMaterials == null) || lineMaterials.Any(x => x == null))
            {
                // 線：部品に隠れても見えるよう、奥行きを見ずに一番手前に描く
                lineMaterials = new[] { HullBlue, HullOrange, HullRed }
                    .Select(c => HullMaterial(c, UnityEngine.Rendering.CompareFunction.Always, UnityEngine.Rendering.CullMode.Off, 4000)).ToArray();
            }
            if ((fillMaterials == null) || fillMaterials.Any(x => x == null))
            {
                // 塗り：部品の奥行きに合わせて描く（部品に隠れる所は描かない）
                fillMaterials = new[] { FillBlue, FillOrange, FillRed }
                    .Select(c => HullMaterial(c, UnityEngine.Rendering.CompareFunction.LessEqual, UnityEngine.Rendering.CullMode.Back, 3100)).ToArray();
            }
            if (lineMaterials.Any(m => m == null) || fillMaterials.Any(m => m == null))
            {
                return;
            }
            RenderParams Rp(Material m) => new(m)
            {
                // 全部のカメラに描く（Camera.main だけにすると、F5 の後などに映っているカメラと違って見えないことがあった）
                camera = null,
                layer = 0,
                shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = false,
            };
            var rps = lineMaterials.Select(Rp).ToArray();
            var fps = fillMaterials.Select(Rp).ToArray();
            var style = Setting.hullStyle;
            var drawLine = style != 1;
            var drawFill = style != 0;
            // 太らせる量 [m]（+Margin/2：計算に使った余裕代の半分。2 つの部品の太らせた形が重なる所＝すき間が余裕代未満）
            var inflate = (Setting.hullSize == 1) ? Margin * 0.5f : 0f;
            if (!Mathf.Approximately(inflate, meshInflate))
            {
                // 太らせる量が変わったら作り直す
                ClearLineMeshes();
                meshInflate = inflate;
            }
            foreach (var p in parts)
            {
                if ((p.Link.Body == null) || ((mode == 1) && (p.Level == 0)) || ((mode == 2) && !p.Live && (p.Level == 0)))
                {
                    continue;
                }
                var level = Mathf.Clamp(p.Level, 0, 2);
                var m = p.Link.Body.localToWorldMatrix;
                // 凸包の点はリンクの座標なので、太らせる量もリンクの縮尺で割る
                var d = 0f;
                if (inflate > 0f)
                {
                    var sc = p.Link.Body.lossyScale;
                    var avg = (Mathf.Abs(sc.x) + Mathf.Abs(sc.y) + Mathf.Abs(sc.z)) / 3f;
                    d = (avg > 1e-6f) ? inflate / avg : inflate;
                }
                // 平たい部品は塗る面が無いので、塗りだけの時も線で描く
                var fill = drawFill ? FillMesh(p.Shape, d) : null;
                if (fill != null)
                {
                    Graphics.RenderMesh(fps[level], fill, 0, m);
                }
                if (drawLine || (fill == null))
                {
                    Graphics.RenderMesh(rps[level], LineMesh(p.Shape, d), 0, m);
                }
            }
            if ((LiveWorst != null) && (LiveWorstClearance < Margin))
            {
                // 一番近い 2 点を結ぶ線（ワールド座標の線のメッシュ）
                if (worstLine == null)
                {
                    worstLine = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                }
                worstLine.SetVertices(new[] { LiveWorstOnA, LiveWorstOnB });
                worstLine.SetColors(new[] { Color.white, Color.white });
                worstLine.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
                worstLine.RecalculateBounds();
                Graphics.RenderMesh(rps[(LiveWorstClearance < 0f) ? 2 : 1], worstLine, 0, Matrix4x4.identity);
            }
        }

        private Mesh worstLine;

        /// <summary>
        /// 凸包を描く半透明の材質。URP の Unlit を半透明にして使う（Hidden/Internal-Colored を Graphics.RenderMesh で描くと、
        /// URP では見えないことがあった）。URP が無ければ Hidden/Internal-Colored
        /// </summary>
        private static Material HullMaterial(Color c, UnityEngine.Rendering.CompareFunction zTest, UnityEngine.Rendering.CullMode cull, int queue)
        {
            Material m;
            var urp = Shader.Find("Universal Render Pipeline/Unlit");
            if (urp != null)
            {
                m = new Material(urp) { hideFlags = HideFlags.HideAndDontSave };
                m.SetColor("_BaseColor", c);
                m.SetFloat("_Surface", 1f);     // 半透明
                m.SetFloat("_Blend", 0f);       // アルファ
                m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
                m.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.SetFloat("_ZTest", (float)zTest);
                m.SetFloat("_Cull", (float)cull);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.SetOverrideTag("RenderType", "Transparent");
            }
            else
            {
                var sh = Shader.Find("Hidden/Internal-Colored") ?? Shader.Find("Sprites/Default");
                if (sh == null)
                {
                    return null;
                }
                m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, color = c };
                m.SetInt("_ZTest", (int)zTest);
                m.SetInt("_ZWrite", 0);
                m.SetInt("_Cull", (int)cull);
                m.SetFloat("_ZBias", -1f);
                m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            }
            m.renderQueue = queue;
            return m;
        }

        /// <summary>凸包の辺の線のメッシュ（リンクの座標。三角形の辺の重なりは除く。平たい部品は点を順に結ぶ）</summary>
        private Mesh LineMesh(PartShape s, float inflate)
        {
            // 消されたメッシュ（F5 など）は作り直す
            if (lineMeshes.TryGetValue(s, out var mesh) && (mesh != null))
            {
                return mesh;
            }
            var set = new HashSet<(int, int)>();
            if (s.Tris != null)
            {
                for (var i = 0; i + 2 < s.Tris.Length; i += 3)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        int a = s.Tris[i + k], b = s.Tris[i + (k + 1) % 3];
                        set.Add((Math.Min(a, b), Math.Max(a, b)));
                    }
                }
            }
            else
            {
                for (var i = 0; i + 1 < s.Verts.Length; i++)
                {
                    set.Add((i, i + 1));
                }
            }
            var idx = new int[set.Count * 2];
            var n = 0;
            foreach (var (a, b) in set)
            {
                idx[n++] = a;
                idx[n++] = b;
            }
            mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(Inflated(s, inflate));
            // 色はマテリアルで付ける（頂点の色は白。頂点の色を掛けるシェーダのため）
            mesh.SetColors(Enumerable.Repeat(Color.white, s.Verts.Length).ToArray());
            mesh.SetIndices(idx, MeshTopology.Lines, 0);
            mesh.RecalculateBounds();
            lineMeshes[s] = mesh;
            return mesh;
        }

        /// <summary>
        /// 凸包の面のメッシュ（リンクの座標）。表の面が外を向くよう三角形の向きをそろえる（裏の面は描かず、塗りが二重に濃くならないように）。
        /// 平たい部品は null
        /// </summary>
        private Mesh FillMesh(PartShape s, float inflate)
        {
            // 平たい物は null を覚えている。消されたメッシュ（F5 など）は作り直す
            if (fillMeshes.TryGetValue(s, out var mesh) && ((mesh != null) || ReferenceEquals(mesh, null)))
            {
                return mesh;
            }
            if ((s.Tris == null) || (s.Tris.Length < 3))
            {
                fillMeshes[s] = null;
                return null;
            }
            var center = Vector3.zero;
            foreach (var v in s.Verts)
            {
                center += v;
            }
            center /= s.Verts.Length;
            var idx = new int[s.Tris.Length - (s.Tris.Length % 3)];
            for (var i = 0; i < idx.Length; i += 3)
            {
                int a = s.Tris[i], b = s.Tris[i + 1], c = s.Tris[i + 2];
                Vector3 pa = s.Verts[a], pb = s.Verts[b], pc = s.Verts[c];
                // Unity は時計回り（cross(b-a, c-a) が見る側を向く）を表とする
                if (Vector3.Dot(Vector3.Cross(pb - pa, pc - pa), (pa + pb + pc) / 3f - center) < 0f)
                {
                    (b, c) = (c, b);
                }
                idx[i] = a;
                idx[i + 1] = b;
                idx[i + 2] = c;
            }
            mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            if (s.Verts.Length > 65535)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            mesh.SetVertices(Inflated(s, inflate));
            mesh.SetColors(Enumerable.Repeat(Color.white, s.Verts.Length).ToArray());
            mesh.SetIndices(idx, MeshTopology.Triangles, 0);
            mesh.RecalculateBounds();
            fillMeshes[s] = mesh;
            return mesh;
        }

        /// <summary>描いているメッシュを太らせた量 [m]（Hull Size が +Margin/2 の時。変わったらメッシュを作り直す）</summary>
        private float meshInflate;

        /// <summary>
        /// 凸包の点を外へ d だけ太らせた点（表示用。計算には使わない）。
        /// 点ごとに、まわりの面の外向きの向きを平均した向きへ動かす。角でも各面が d 以上離れるよう、
        /// 平均の向きと面の向きのなす角の分だけ長くする（とがった角は伸びすぎないよう 3 倍まで）。平たい部品はそのまま
        /// </summary>
        private static Vector3[] Inflated(PartShape s, float d)
        {
            if ((d <= 0f) || (s.Tris == null) || (s.Tris.Length < 3))
            {
                return s.Verts;
            }
            var center = Vector3.zero;
            foreach (var v in s.Verts)
            {
                center += v;
            }
            center /= s.Verts.Length;
            var sum = new Vector3[s.Verts.Length];
            var faces = new List<Vector3>[s.Verts.Length];
            for (var i = 0; i + 2 < s.Tris.Length; i += 3)
            {
                int a = s.Tris[i], b = s.Tris[i + 1], c = s.Tris[i + 2];
                Vector3 pa = s.Verts[a], pb = s.Verts[b], pc = s.Verts[c];
                var n = Vector3.Cross(pb - pa, pc - pa);
                if (n.sqrMagnitude < 1e-20f)
                {
                    continue;
                }
                n.Normalize();
                if (Vector3.Dot(n, (pa + pb + pc) / 3f - center) < 0f)
                {
                    n = -n;
                }
                foreach (var k in new[] { a, b, c })
                {
                    sum[k] += n;
                    (faces[k] ??= new List<Vector3>()).Add(n);
                }
            }
            var result = new Vector3[s.Verts.Length];
            for (var i = 0; i < result.Length; i++)
            {
                var dir = sum[i];
                if ((faces[i] == null) || (dir.sqrMagnitude < 1e-12f))
                {
                    // 面に入っていない点は中心から外へ
                    dir = s.Verts[i] - center;
                    result[i] = s.Verts[i] + ((dir.sqrMagnitude > 1e-12f) ? dir.normalized * d : Vector3.zero);
                    continue;
                }
                dir.Normalize();
                var minDot = 1f;
                foreach (var n in faces[i])
                {
                    minDot = Mathf.Min(minDot, Vector3.Dot(dir, n));
                }
                result[i] = s.Verts[i] + dir * (d / Mathf.Max(minDot, 1f / 3f));
            }
            return result;
        }

        private void ClearLineMeshes()
        {
            foreach (var m in lineMeshes.Values.Concat(fillMeshes.Values))
            {
                if (m != null)
                {
                    Destroy(m);
                }
            }
            lineMeshes.Clear();
            fillMeshes.Clear();
        }
        #endregion

        private static void DrawHull(Part p)
        {
            var m = p.Link.Body.localToWorldMatrix;
            var v = p.Shape.Verts;
            var tris = p.Shape.Tris;
            if (tris != null)
            {
                for (var i = 0; i + 2 < tris.Length; i += 3)
                {
                    var a = m.MultiplyPoint3x4(v[tris[i]]);
                    var b = m.MultiplyPoint3x4(v[tris[i + 1]]);
                    var c = m.MultiplyPoint3x4(v[tris[i + 2]]);
                    Gizmos.DrawLine(a, b);
                    Gizmos.DrawLine(b, c);
                    Gizmos.DrawLine(c, a);
                }
                return;
            }
            // 平たくて凸包を作れなかった部品は、点を順に結ぶ
            for (var i = 0; i + 1 < v.Length; i++)
            {
                Gizmos.DrawLine(m.MultiplyPoint3x4(v[i]), m.MultiplyPoint3x4(v[i + 1]));
            }
        }
        #endregion

        private class Stats
        {
            public string Cycles;
            public int SmallSkipped, Flat, LinkPairs, Mounted, ChuckSkipped, Checked, Split;
            /// <summary>動かない部分の部品の数と、そのうち動く範囲に近くて形にした数</summary>
            public int FrameItems, FrameNear;
            public long PotentialMs;
            /// <summary>動作範囲の、姿勢を当てて行列を取った時間・距離を出した時間 [ms]</summary>
            public long PotentialSampleMs, PotentialScanMs;
            /// <summary>動作範囲で動かしたリンクの数・載っている先の軸で動くため調べなかった組の数</summary>
            public int RangeLinks, RangeNested;
            public long Candidates, Evaluations, Exact;
            public long ShapeMs, TotalMs;
            public double ComputeMs, ThreadMs;
            /// <summary>前の結果を使い回した数：形（部品）・動く範囲（リンク）・1 周（部品の組）・動作範囲（リンクの組）</summary>
            public int ShapeReused, ShapeBuilt, PrepLinks, PrepMeasured, PairsReused, RangeGroups, RangeReused, RecordDropped;
        }

        /// <summary>
        /// 1 ms ごとの距離の計算（別スレッドで動かす。Unity の API は使わない）。
        /// 区切りごとに、メインスレッドで記録したリンクの行列を受け取り、全部の組のクリアランスと区間の状態を進める。
        /// 余裕代を変えた時に計算し直さなくて済むよう、rec より小さいすき間を 1 ms ごとに残す（同じ値が続く所は 1 つ。1 µm に丸める）
        /// </summary>
        private sealed class Sweep
        {
            private readonly float margin;
            private readonly float rec;
            private readonly int n;
            private int[] pa, pb, partLink;
            private Vector3[][] verts;
            private Vector3[] center;
            private float[] radius;

            public volatile bool Cancel;
            public volatile int Done;
            public long Evaluations, Exact;
            public readonly float[] PrevC;
            public readonly bool[,] Inside;
            public readonly float[,] Start, Mn, Tmn;
            public readonly bool[] AllNeg;
            public readonly float[] MinC, TMin;
            public readonly Vector3[] Dir;
            public readonly List<Interval>[] Raw;

            // 残すすき間
            private readonly List<Seg>[] segs;
            private readonly List<float>[] curV;
            private readonly List<int>[] curN;
            private readonly int[] curStart;
            private readonly float[] curPrev;
            private readonly bool[] dropped;
            private long runs;

            /// <summary>多すぎて、すき間を残さなかった組の数</summary>
            public int DroppedCount => dropped.Count(d => d);

            public Sweep(float margin, float rec, int count)
            {
                this.margin = margin;
                this.rec = rec;
                n = count;
                PrevC = new float[n];
                Inside = new bool[n, 2];
                Start = new float[n, 2];
                Mn = new float[n, 2];
                Tmn = new float[n, 2];
                AllNeg = Enumerable.Repeat(true, n).ToArray();
                MinC = Enumerable.Repeat(float.PositiveInfinity, n).ToArray();
                TMin = new float[n];
                Dir = new Vector3[n];
                Raw = new List<Interval>[n];
                segs = new List<Seg>[n];
                curV = new List<float>[n];
                curN = new List<int>[n];
                curStart = new int[n];
                curPrev = new float[n];
                dropped = new bool[n];
                for (var k = 0; k < n; k++)
                {
                    Raw[k] = new List<Interval>();
                    segs[k] = new List<Seg>();
                }
            }

            /// <summary>組の部品だけ用意する（linkIndex は、記録する行列の並び）</summary>
            public void Prepare(List<Part> parts, List<Pair> pairs, Dictionary<Link, int> linkIndex)
            {
                var np = parts.Count;
                partLink = Enumerable.Repeat(-1, np).ToArray();
                verts = new Vector3[np][];
                center = new Vector3[np];
                radius = new float[np];
                foreach (var p in pairs.SelectMany(d => new[] { d.A, d.B }).Distinct())
                {
                    var i = p.Index;
                    partLink[i] = linkIndex[p.Link];
                    verts[i] = p.Shape.Verts;
                    center[i] = p.Shape.Center;
                    radius[i] = p.Shape.Radius;
                }
                pa = pairs.Select(d => d.A.Index).ToArray();
                pb = pairs.Select(d => d.B.Index).ToArray();
            }

            /// <summary>
            /// 並べて計算する 1 本分（組の番号 k0〜k1−1）。部品の位置の作業場所はこの中だけで使う
            /// （組ごとの記録は組ごとに別なので、組を分ければ並べて計算できる）
            /// </summary>
            private sealed class Lane
            {
                public int k0, k1;
                public Vector3[][] world;
                public Vector3[] wc;
                public float[] wr;
                public long[] stampC, stampV;
            }

            private Lane[] lanes;
            /// <summary>並べた全部の本で済んだ行の数（進み具合）</summary>
            private long rowsDone;

            private Lane NewLane(int k0, int k1)
            {
                var np = verts.Length;
                return new Lane
                {
                    k0 = k0,
                    k1 = k1,
                    world = new Vector3[np][],
                    wc = new Vector3[np],
                    wr = new float[np],
                    stampC = Enumerable.Repeat(-1L, np).ToArray(),
                    stampV = Enumerable.Repeat(-1L, np).ToArray(),
                };
            }

            private void Centre(Lane lane, int p, long t, int row, Matrix4x4[] mats, float[] scales, int m)
            {
                if (lane.stampC[p] == t)
                {
                    return;
                }
                var idx = row * m + partLink[p];
                lane.wc[p] = mats[idx].MultiplyPoint3x4(center[p]);
                lane.wr[p] = radius[p] * scales[idx];
                lane.stampC[p] = t;
            }

            private Vector3[] Points(Lane lane, int p, long t, int row, Matrix4x4[] mats, int m)
            {
                var v = verts[p];
                var w = lane.world[p] ??= new Vector3[v.Length];
                if (lane.stampV[p] == t)
                {
                    return w;
                }
                var mat = mats[row * m + partLink[p]];
                for (var i = 0; i < v.Length; i++)
                {
                    w[i] = mat.MultiplyPoint3x4(v[i]);
                }
                lane.stampV[p] = t;
                return w;
            }

            /// <summary>
            /// 1 区切り（segN ms）を計算する。組を何本かに分けて、CPU のコアで並べて計算する
            /// （1 本だけだと、大きいプロジェクトで距離の計算に 100 秒以上掛かった）
            /// </summary>
            public void Run(long segStart, int segN, Matrix4x4[] mats, float[] scales, int m)
            {
                Done = 0;
                rowsDone = 0;
                if (lanes == null)
                {
                    // 組の重さはばらつくので、コアの数より多めに分けて、空いたコアから取っていく
                    var count = Math.Max(1, Math.Min(n, Environment.ProcessorCount * 4));
                    lanes = new Lane[count];
                    for (var i = 0; i < count; i++)
                    {
                        lanes[i] = NewLane((int)((long)n * i / count), (int)((long)n * (i + 1) / count));
                    }
                }
                // 優先度を下げた専用のスレッドで回す（画面の処理を先にする。スレッドプールで全部のコアを使うと、計算中の画面が 3 fps まで落ちた）
                var workers = Math.Max(1, Math.Min(lanes.Length, Environment.ProcessorCount - 2));
                var next = -1;
                Exception error = null;
                var threads = new Thread[workers];
                for (var i = 0; i < workers; i++)
                {
                    threads[i] = new Thread(() =>
                    {
                        try
                        {
                            int li;
                            while (((li = Interlocked.Increment(ref next)) < lanes.Length) && !Cancel)
                            {
                                RunLane(lanes[li], segStart, segN, mats, scales, m);
                            }
                        }
                        catch (Exception e)
                        {
                            error = e;
                            Cancel = true;
                        }
                    })
                    {
                        IsBackground = true,
                        Priority = System.Threading.ThreadPriority.BelowNormal,
                        Name = "InterferenceSweep",
                    };
                    threads[i].Start();
                }
                foreach (var th in threads)
                {
                    th.Join();
                }
                if (error != null)
                {
                    throw new Exception("干渉の距離の計算で例外", error);
                }
            }

            private void RunLane(Lane lane, long segStart, int segN, Matrix4x4[] mats, float[] scales, int m)
            {
                long evaluations = 0, exact = 0;
                for (var row = 0; row < segN; row++)
                {
                    if (Cancel)
                    {
                        break;
                    }
                    var t = segStart + row;
                    var tf = (float)t;
                    for (var k = lane.k0; k < lane.k1; k++)
                    {
                        int a = pa[k], b = pb[k];
                        Centre(lane, a, t, row, mats, scales, m);
                        Centre(lane, b, t, row, mats, scales, m);
                        var c = (lane.wc[a] - lane.wc[b]).magnitude - lane.wr[a] - lane.wr[b];
                        if (c <= rec)
                        {
                            var wa = Points(lane, a, t, row, mats, m);
                            var wb = Points(lane, b, t, row, mats, m);
                            c = InterferenceMath.Distance(wa, wb, ref Dir[k], out _, out _);
                            exact++;
                        }
                        evaluations++;
                        if (c >= 0f)
                        {
                            AllNeg[k] = false;
                        }
                        if (c < MinC[k])
                        {
                            MinC[k] = c;
                            TMin[k] = tf;
                        }
                        for (var s = 0; s < 2; s++)
                        {
                            var th = (s == 0) ? 0f : margin;
                            var below = c < th;
                            if (below && !Inside[k, s])
                            {
                                Inside[k, s] = true;
                                Start[k, s] = (t == 0) ? 0f : InterferenceMath.Cross(tf - 1f, tf, PrevC[k], c, th);
                                Mn[k, s] = float.PositiveInfinity;
                            }
                            if (below)
                            {
                                if (c < Mn[k, s])
                                {
                                    Mn[k, s] = c;
                                    Tmn[k, s] = tf;
                                }
                            }
                            else if (Inside[k, s])
                            {
                                Inside[k, s] = false;
                                Raw[k].Add(new Interval
                                {
                                    Pair = k,
                                    Kind = (s == 0) ? Severity.Interference : Severity.Warning,
                                    Start = Start[k, s],
                                    End = InterferenceMath.Cross(tf - 1f, tf, PrevC[k], c, th),
                                    MinClearance = Mn[k, s],
                                    TimeOfMin = Tmn[k, s],
                                });
                            }
                        }
                        Record(k, t, c);
                        PrevC[k] = c;
                    }
                    Done = (int)(Interlocked.Increment(ref rowsDone) / lanes.Length);
                }
                Interlocked.Add(ref Evaluations, evaluations);
                Interlocked.Add(ref Exact, exact);
            }

            /// <summary>rec より小さいすき間を残す</summary>
            private void Record(int k, long t, float c)
            {
                if (dropped[k])
                {
                    return;
                }
                if (c < rec)
                {
                    var q = Mathf.Round(c * 1e6f) * 1e-6f;
                    if (curV[k] == null)
                    {
                        curV[k] = new List<float>();
                        curN[k] = new List<int>();
                        curStart[k] = (int)t;
                        curPrev[k] = (t == 0) ? float.NaN : PrevC[k];
                    }
                    var lv = curV[k];
                    if ((lv.Count > 0) && (lv[lv.Count - 1] == q))
                    {
                        curN[k][lv.Count - 1]++;
                        return;
                    }
                    lv.Add(q);
                    curN[k].Add(1);
                    if (Interlocked.Increment(ref runs) > MaxRecordedRuns)
                    {
                        // 多すぎる：この組は残さない（今の余裕代の区間だけ残す）
                        dropped[k] = true;
                        Interlocked.Add(ref runs, -(segs[k].Sum(d => d.V.Length) + lv.Count));
                        segs[k] = null;
                        curV[k] = null;
                        curN[k] = null;
                    }
                }
                else if (curV[k] != null)
                {
                    Close(k, c);
                }
            }

            private void Close(int k, float next)
            {
                segs[k].Add(new Seg { Start = curStart[k], Prev = curPrev[k], Next = next, V = curV[k].ToArray(), N = curN[k].ToArray() });
                curV[k] = null;
                curN[k] = null;
            }

            /// <summary>組 k の結果（全部の区切りが終わった後に呼ぶ）</summary>
            public PairResult Result(int k, long cycleMs, long fullMs)
            {
                if (!dropped[k] && (curV[k] != null))
                {
                    Close(k, float.NaN);
                }
                var inside = new[] { Inside[k, 0], Inside[k, 1] };
                var ivs = CloseIntervals(Raw[k], inside, new[] { Start[k, 0], Start[k, 1] }, new[] { Mn[k, 0], Mn[k, 1] }, new[] { Tmn[k, 0], Tmn[k, 1] }, cycleMs, fullMs);
                return new PairResult
                {
                    Margin = margin,
                    Rec = rec,
                    MinC = MinC[k],
                    TMin = TMin[k],
                    Dir = Dir[k],
                    AllNeg = AllNeg[k],
                    Intervals = ivs.ToArray(),
                    Segs = dropped[k] ? null : segs[k].ToArray(),
                };
            }
        }

        private static string Mm(float c) => (c <= InterferenceMath.Penetrating * 0.5f) ? "めり込み" : $"{c * 1000f:0.##} mm";

        private void Log(Stats s, List<string> always)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{Tag} リンク {links.Count} 個・凸包 {parts.Count} 個（凹んでいて分けた部品 {s.Split}・動かない物 {parts.Count(p => p.IsStatic)}・{Setting.minPartMm} mm より小さくて除いた {s.SmallSkipped}・平たい {s.Flat}）・動かし方 {drivers.Count} 個・除いたワーク {works} 個");
            sb.AppendLine($"  動かない部分：部品 {s.FrameItems} 個のうち、動く範囲に近くて調べた {s.FrameNear} 個（凸包 {frame?.Parts.Count ?? 0} 個）");
            sb.AppendLine($"  前の結果を使い回した：形 {s.ShapeReused}/{s.ShapeReused + s.ShapeBuilt} 部品・動く範囲 {s.PrepLinks - s.PrepMeasured}/{s.PrepLinks} リンク・"
                + $"1 周 {s.PairsReused:N0}/{s.Checked:N0} 組・動作範囲 {s.RangeReused}/{s.RangeGroups} 組（余裕代 {Setting.marginMm} mm）"
                + ((s.RecordDropped > 0) ? $"。すき間が多すぎて残さなかった組 {s.RecordDropped}（余裕代を変えるとこの組は計算し直す）" : ""));
            var potHit = potentials.Count(d => d.Kind == Severity.Interference);
            sb.AppendLine($"  動作範囲で当たる可能性：当たる {potHit} 組（うち 1 周では当たらない＝インターロックの候補 {potentials.Count(d => (d.Kind == Severity.Interference) && !d.HitInCycle)} 組）・近づく {potentials.Count - potHit} 組"
                + $"（ストロークの端から端まで動かしたリンク {s.RangeLinks} 個・載っている先の軸で動くため調べなかった組 {s.RangeNested}・{s.PotentialMs / 1000.0:0.0} 秒＝姿勢 {s.PotentialSampleMs / 1000.0:0.0} 秒＋距離 {s.PotentialScanMs / 1000.0:0.0} 秒）");
            foreach (var p in potentials.Where(d => d.Kind == Severity.Interference).Take(Math.Max(0, Setting.logIntervals)))
            {
                foreach (var r in p.Regions)
                {
                    sb.AppendLine($"    当たる {p.A.Name} {RangeText(r.A0, r.A1, p.UnitA)}" + (p.HasB ? $" × {p.B.Name} {RangeText(r.B0, r.B1, p.UnitB)}" : $" × {p.B.Name}")
                        + $"（1 周では{(p.HitInCycle ? "干渉" : p.WarnInCycle ? "警告" : "なし")}）");
                }
            }
            sb.AppendLine($"  1 周 {FullCycleMs} ms（サイクル {s.Cycles} ms の最小公倍数）" +
                ((CycleMs < FullCycleMs) ? $"。上限 {CycleMs} ms を超えるので、最初の {CycleMs} ms だけ調べた（maxSweepMs）" : ""));
            sb.AppendLine($"  組：近いリンクの組 {s.LinkPairs}（親子で除いた {s.Mounted}・同じチャックで除いた {s.ChuckSkipped}）・部品の組の候補 {s.Candidates:N0}・調べた {s.Checked:N0}・1 周ずっと重なっていて除いた {s.Checked - pairs.Count:N0}");
            sb.AppendLine($"  距離 {s.Evaluations:N0} 回（凸包で計算 {s.Exact:N0} 回）・姿勢の記録 {s.ComputeMs / 1000.0:0.00} 秒（メインスレッド）・距離 {s.ThreadMs / 1000.0:0.00} 秒（別スレッド）・形づくりまで {s.ShapeMs / 1000.0:0.00} 秒・全体 {s.TotalMs / 1000.0:0.0} 秒");
            sb.AppendLine($"  余裕代 {Setting.marginMm} mm：干渉 {linkIntervals.Count(d => d.Kind == Severity.Interference)} 区間・警告 {linkIntervals.Count(d => d.Kind == Severity.Warning)} 区間（リンクの組でまとめた数）");
            foreach (var iv in linkIntervals.OrderBy(d => d.Kind == Severity.Interference ? 0 : 1).ThenBy(d => d.MinClearance).Take(Math.Max(0, Setting.logIntervals)))
            {
                sb.AppendLine($"    {(iv.Kind == Severity.Interference ? "干渉" : "警告")} {iv.Start:0.#}〜{iv.End:0.#} ms 最小 {Mm(iv.MinClearance)}（{iv.TimeOfMin:0} ms）{iv.A.Name} ↔ {iv.B.Name}" +
                    $"　部品の組 {iv.PartPairs}・一番近い {iv.Worst.A.Shape.Name} ↔ {iv.Worst.B.Shape.Name}");
            }
            if (always.Count > 0)
            {
                sb.AppendLine("  1 周ずっと重なっている部品の組（取付の関係と見て除いた）：");
                foreach (var a in always.Take(50))
                {
                    sb.AppendLine("    " + a);
                }
            }
            if (shared.Count > 0)
            {
                sb.AppendLine("  同じ動作オブジェクトのユニット（1 つのリンクにまとめた）：");
                foreach (var a in shared)
                {
                    sb.AppendLine("    " + a);
                }
            }
            if (skipped.Count > 0)
            {
                sb.AppendLine($"  対象外のユニット {skipped.Count} 個：");
                foreach (var a in skipped)
                {
                    sb.AppendLine("    " + a);
                }
            }
            Debug.Log(sb.ToString());
        }
    }
}
