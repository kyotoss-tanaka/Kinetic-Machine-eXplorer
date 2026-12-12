using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Parameters;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using PixyzMetadata = UnityEngine.Pixyz.UnitySDK.Components.Metadata;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;

/// <summary>
/// サーボの軸ごとに、モータの回転数・トルク・推定負荷率を KMX の動きから出す（Ctrl+Shift+T で表）。
///
/// - 動く部分の質量・重心・慣性：CAD 部品の Metadata（KSSSW質量 g・KSSSW重心 mm・KSSSW慣性モーメント g·mm²）。
///   ユニットの動作オブジェクトの下を見て、質量のある節はその値を使い（下は見ない）、無い節は下を合計する。
///   質量のある組立から別の所へ移された部品（子ユニットなど）は、二重に数えないよう引く。
/// - モータ・減速機・プーリ・ねじ：CAD の購入品（KSS購入品品名・型式）。ユニットの元の CAD の親を 3 段上までたどり、
///   最初にサーボモータが見つかった組立の部品を使う。自分やほかのユニットの動く部分の中の部品は除く（親ユニットの中は使う）。
///   モータが何台もあるなど、どれか決められない軸は表に出さず、理由をログに出す。
/// - 計算：ユニットの位置（直動 m・回転 rad）を FixedUpdate ごとに動作と同じ時計（SimClock）の時刻つきで取り、
///   7 点に 2 次式を当てはめて速度・加速度にする（FixedUpdate はまとめて呼ばれることがあり、間隔は一定ではない）。
///   直動：F = M (a − g)·u、回転：τ = I_軸 α − Σ (r × m g)·k。モータ：T = F·k/η（回生は ×η）＋ J_m α_m、k＝出力の 1 rad あたりの送り。
///   ロボット（IJointProbe）は関節を少し動かしてヤコビアンを測り、仮想仕事で関節ごとに出す。
///   摩擦・外力は入れていない。減速機の慣性は Datas/ReducerSpecs.json にある型式だけ入れる。
/// - 値と波形はユニットのサイクル時間ごとの 1 サイクル分（拡張機構は次の段階）。
/// </summary>
[DefaultExecutionOrder(10000)]   // 各ユニット・ロボットが FixedUpdate で位置を決めた後に読む
public partial class MotorLoadMonitor : MonoBehaviour
{
    private const string PropMass = "KSSSW質量";
    private static readonly string[] PropCog = { "KSSSW重心X", "KSSSW重心Y", "KSSSW重心Z" };
    private static readonly string[] PropInertia =
    {
        "KSSSW慣性モーメントXX", "KSSSW慣性モーメントXY", "KSSSW慣性モーメントYY",
        "KSSSW慣性モーメントYZ", "KSSSW慣性モーメントZX", "KSSSW慣性モーメントZZ",
    };
    private const string PropBuyName = "KSS購入品品名";
    private const string PropBuyCode = "KSS購入品型式";

    /// <summary>モータを探す段数（ユニットの元の親から上へ）</summary>
    private const int SearchLevels = 3;

    /// <summary>速度・加速度を出す点数（2 次式の当てはめ・7 点）</summary>
    private const int Window = 7;

    private static MotorLoadMonitor instance;

    /// <summary>動く部分のかたまり（質量のある 1 つの節）</summary>
    private class Blob
    {
        public Transform node;
        /// <summary>質量 [kg]</summary>
        public float mass;
        /// <summary>重心（部品の CAD 座標）[m]</summary>
        public Vector3 cogCad;
        /// <summary>重心まわりの慣性 XX,XY,YY,YZ,ZX,ZZ（部品の CAD 座標）[kg·m²]</summary>
        public float[] inertia;
        /// <summary>+1＝足す、−1＝別の所へ移された分を引く</summary>
        public float sign = 1;
    }

    /// <summary>1 本のサーボの軸</summary>
    private class Track
    {
        public UnitSetting unit;
        public string name;
        public bool rotary;
        public Transform move;
        public Vector3 axisLocal;
        public Quaternion rot0;
        public float prevAngle;
        public float angleSum;

        public string motorCode;
        public DriveCatalog.MotorSpec motor;
        public float ratio = 1;
        /// <summary>同じ軸を一緒に回すモータの台数（1 台あたりの負荷・慣性は台数で割る）</summary>
        public int motorCount = 1;
        /// <summary>減速機だけの減速比（ベルトの減速を含まない。0 は ratio と同じ）</summary>
        public float reducerRatio;
        /// <summary>自動で割り付けた部品（どこを探して、どの部品を使ったか。表の行を選んだ時に出す）</summary>
        public string assigned;
        /// <summary>割り付けた部品の節（3D で色を付ける）</summary>
        public List<(DriveCatalog.Kind kind, GameObject go)> assignedObjs;
        public float leadMm;
        /// <summary>減速機の慣性（モータ軸換算 [kg·m²]。表に無ければ 0）</summary>
        public float reducerInertia;
        public string reducerCode;
        /// <summary>減速機の表の値（無ければ null）</summary>
        public DriveCatalog.ReducerSpec reducer;
        /// <summary>減速機の効率（摩擦トルクに使う。減速機なしは 1、表に無ければ 0.9）</summary>
        public float reducerEta = 1f;
        /// <summary>送りの効率（ボールねじ 0.9・台形ねじ 0.4。ベルトとプーリは計算シートと同じく 1）</summary>
        public float feedEta = 1f;
        /// <summary>回転部の慣性（減速機の出力軸と同じ速さで回るプーリ・ねじの軸など。出力軸まわり [kg·m²]。計算シートの「回転部慣性モーメント」）</summary>
        public float jRotOut;
        /// <summary>回転部の説明（ログ用）</summary>
        public string rotNote;
        /// <summary>回転数の上限（モータの最高と減速機の最大入力の小さい方）</summary>
        public float speedLimit;
        /// <summary>ピークトルクの許容（定格の何倍か。min(3, 減速機の瞬間最大÷減速比, モータ最大)。判定はこの 70%）</summary>
        public float peakLimitRatio;
        /// <summary>伝達機構の説明（型式つき。ログ用）</summary>
        public string drive;
        /// <summary>送り機構の短い説明（表用。プーリ 30T 300mm/rev・ボールねじ リード 10mm・直結）</summary>
        public string feed = "直結";
        /// <summary>ロボットの関節の時、そのロボット（関節の計算はロボットごとにまとめて行う）</summary>
        public RobotGroup robot;
        public int joint = -1;
        /// <summary>内部動作（動作設定から 1 サイクル分を 1 ms 刻みで作る元）</summary>
        public MotionInternal motion;
        /// <summary>動作テーブル（テーブルの補間から 1 サイクル分を 1 ms 刻みで作る元）</summary>
        public MotionActionTable table;
        /// <summary>拡張機構（主軸の値から機構を解いて、リンクで動く部品の動きを出す）</summary>
        public ExMechScript exMech;
        /// <summary>拡張機構で動く物の一番上（動作部と、拡張機構の入れ物）</summary>
        public List<Transform> exRoots;
        /// <summary>動作設定から 1 ms 刻みで作った 1 サイクルの値を持っている（動かした時の値は拾わない）</summary>
        public bool offline;
        /// <summary>モータ 1 rad あたりの出力（直動 m・回転 rad）</summary>
        public float k;

        public List<Blob> blobs = new();
        public float massKg;

        public readonly float[] q = new float[Window];
        public readonly Vector3[] p = new Vector3[Window];
        /// <summary>各点の時刻 [s]（動作と同じ時計 SimClock。点の間隔は一定とは限らない）</summary>
        public readonly double[] tw = new double[Window];
        public int samples;

        // 今の値
        public float rpm;
        public float torque;
        public float load;       // 直動 N・回転 N·m（出力側）
        public float jRatio;

        // 1 サイクル（ユニットのサイクル時間。サイクルの切れ目から次の切れ目まで）ごとの記録
        /// <summary>サイクル時間 [ms]（ユニットに無ければ NoCycleMs）</summary>
        public int cycleMs;
        public bool cycleFromUnit;
        /// <summary>記録中のサイクルの番号（内部処理の時刻 ÷ サイクル時間）</summary>
        public long cycleIndex = -1;
        /// <summary>記録中のサイクルを始まりから記録しているか（最初の途中からのサイクルは使わない）</summary>
        public bool cycleFromStart;
        public readonly List<float> curRpm = new();
        public readonly List<float> curTorque = new();
        /// <summary>出力の位置（直動 mm・回転 °）</summary>
        public readonly List<float> curPos = new();
        public float[] cyclePos;
        /// <summary>各点のサイクルの中の位置（0〜1）と、その点が受け持つ時間 [s]</summary>
        public readonly List<float> curPhase = new();
        public readonly List<float> curDt = new();
        public float[] cyclePhase;
        public float curMaxJ;

        // 直近の 1 サイクルの値と波形（サイクルが終わるたびに写し取る）
        public bool hasCycle;
        public int cycleCount;
        public float[] cycleRpm;
        public float[] cycleTorque;
        public float maxRpm;
        public float peakTorque;
        public float rmsTorque;
        public float maxJRatio;

        /// <summary>
        /// 動作設定から 1 ms 刻みで作った 1 サイクルの値を持たせる（等間隔なので、実効トルクは 2 乗の平均の平方根）
        /// </summary>
        public void SetCycle(float[] rpmArr, float[] torqueArr, float[] jr, float[] posArr)
        {
            var n = rpmArr.Length;
            cycleRpm = rpmArr;
            cycleTorque = torqueArr;
            cyclePos = posArr;
            cyclePhase = new float[n];
            maxRpm = 0;
            peakTorque = 0;
            maxJRatio = 0;
            double sum = 0;
            for (var i = 0; i < n; i++)
            {
                cyclePhase[i] = (float)i / n;
                maxRpm = Mathf.Max(maxRpm, Mathf.Abs(rpmArr[i]));
                peakTorque = Mathf.Max(peakTorque, Mathf.Abs(torqueArr[i]));
                maxJRatio = Mathf.Max(maxJRatio, jr[i]);
                sum += (double)torqueArr[i] * torqueArr[i];
            }
            rmsTorque = (n > 0) ? (float)Math.Sqrt(sum / n) : 0f;
            cycleMs = n;
            hasCycle = true;
            cycleCount = 1;
            offline = true;
        }

        /// <summary>
        /// 記録中のサイクルを、直近の 1 サイクルとして写し取る
        /// </summary>
        public void CloseCycle()
        {
            if (!cycleFromStart || (curRpm.Count < 3))
            {
                return;
            }
            cycleRpm = curRpm.ToArray();
            cycleTorque = curTorque.ToArray();
            cyclePhase = curPhase.ToArray();
            cyclePos = curPos.ToArray();
            maxRpm = 0;
            peakTorque = 0;
            double sum = 0, wsum = 0;
            for (var i = 0; i < cycleRpm.Length; i++)
            {
                maxRpm = Mathf.Max(maxRpm, Mathf.Abs(cycleRpm[i]));
                peakTorque = Mathf.Max(peakTorque, Mathf.Abs(cycleTorque[i]));
                sum += (double)cycleTorque[i] * cycleTorque[i] * curDt[i];
                wsum += curDt[i];
            }
            // 1 サイクルの実効トルク（点の間隔はそろっていないので、時間の重み付きの 2 乗の平均の平方根）
            rmsTorque = (wsum > 0) ? (float)Math.Sqrt(sum / wsum) : 0f;
            maxJRatio = curMaxJ;
            hasCycle = true;
            cycleCount++;
        }
    }

    /// <summary>サイクル時間が無いユニット（外部入力など）を 1 サイクルとみなす長さ [ms]</summary>
    private const int NoCycleMs = 10000;

    /// <summary>内部処理（サイクルの時刻のもと。無ければ実行の時刻）</summary>
    private ComInner comInner;

    private readonly List<Track> tracks = new();
    private readonly List<string> skipped = new();
    /// <summary>シリンダの軸（見なくてよい。ユニット名とシリンダの型式）</summary>
    private readonly List<string> cylinderAxes = new();
    /// <summary>モータもシリンダも見つからない軸</summary>
    private readonly List<string> unknownAxes = new();

    /// <summary>軸の分け方</summary>
    private enum AxisClass
    {
        /// <summary>動作設定の無いユニット（軸ではない）</summary>
        NotAxis,
        /// <summary>モータは見つかったが、決められない・表に無いなどで計算できない</summary>
        MotorUndecided,
        /// <summary>シリンダ（モータより近くにある）</summary>
        Cylinder,
        /// <summary>モータもシリンダも見つからない</summary>
        Unknown,
        /// <summary>DriveOverrides.json で対象外にした軸</summary>
        Excluded,
    }

    #region 手で直す割り付け（Datas/DriveOverrides.json）
    /// <summary>
    /// 1 本の軸の割り付けを手で直す設定。空・0 の項目は自動で見つけた値を使う。
    /// motor を入れると、自動の割り付けをせず、ここに書いた値だけで軸を作る
    /// </summary>
    [Serializable]
    private class DriveOverride
    {
        public string mechId = "";
        public string name = "";
        /// <summary>true＝表に出さない（フィーダーのように、今の動作設定が実機の動きと違う軸など）</summary>
        public bool exclude;
        /// <summary>モータの型式（Datas/MotorSpecs.json か組み込みの表にある物）</summary>
        public string motor = "";
        /// <summary>同じ軸を一緒に回すモータの台数（負荷を台数で割る）</summary>
        public int motorCount;
        /// <summary>減速機の型式（無ければ空）</summary>
        public string reducer = "";
        /// <summary>モータから出力までの全体の減速比（ベルトの減速も含む。0＝減速機の型式から）</summary>
        public float ratio;
        /// <summary>直動の軸：出力軸（プーリ・ねじ）1 回転あたりの送り [mm]</summary>
        public float leadMm;
        /// <summary>送り：belt（ベルト・プーリ）・ballscrew（ボールねじ）・trapezoid（台形ねじ）・direct（直結）。空＝自動か belt</summary>
        public string feed = "";
        /// <summary>メモ（対象外の理由など。対象外の軸の一覧に出す）</summary>
        public string note = "";
    }

    [Serializable]
    private class DriveOverrideFile
    {
        public List<DriveOverride> axes = new();
    }

    private readonly Dictionary<string, DriveOverride> overrides = new();
    private readonly List<string> excludedAxes = new();
    /// <summary>軸ごとの今の状態（表に出ている・計算できない など）と詳しいこと（割り付けた部品・理由）</summary>
    private readonly Dictionary<UnitSetting, (string status, string detail)> axisInfo = new();

    /// <summary>今の設定を Datas/DriveOverrides.json に書く</summary>
    private void SaveOverrides()
    {
        var path = Path.Combine(Application.streamingAssetsPath, "Datas", "DriveOverrides.json");
        var file = new DriveOverrideFile
        {
            axes = overrides.Values.OrderBy(d => d.mechId, StringComparer.Ordinal).ThenBy(d => d.name, StringComparer.Ordinal).ToList(),
        };
        File.WriteAllText(path, JsonUtility.ToJson(file, true), new UTF8Encoding(false));
        Debug.Log($"[MotorLoad] 割り付けの設定 {file.axes.Count} 件を {path} に書きました");
    }

    private static string OverrideKey(string mechId, string name) => $"{mechId}/{name}";

    private void LoadOverrides()
    {
        overrides.Clear();
        var path = Path.Combine(Application.streamingAssetsPath, "Datas", "DriveOverrides.json");
        if (!File.Exists(path))
        {
            return;
        }
        try
        {
            var file = JsonUtility.FromJson<DriveOverrideFile>(File.ReadAllText(path));
            foreach (var o in file?.axes ?? new List<DriveOverride>())
            {
                if (!string.IsNullOrEmpty(o?.name))
                {
                    overrides[OverrideKey(o.mechId ?? "", o.name)] = o;
                }
            }
            Debug.Log($"[MotorLoad] {path} から割り付けの直しを {overrides.Count} 件読みました");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MotorLoad] {path} を読めませんでした：{ex.Message}");
        }
    }

    private DriveOverride FindOverride(UnitSetting us)
    {
        if (overrides.TryGetValue(OverrideKey(us.mechId ?? "", us.name ?? ""), out var o))
        {
            return o;
        }
        // 機番を書かなかった時は名前だけで
        return overrides.TryGetValue(OverrideKey("", us.name ?? ""), out o) ? o : null;
    }
    #endregion
    private bool wasLoading;
    private bool built;
    private bool keyRegistered;
    private static bool showTable;
    private bool showSkipped;
    private bool tableDirty = true;

    /// <summary>
    /// 表を出しているか（アプリケーションの設定の「Motor Load」のボタン・Ctrl+Shift+T で切り替える）
    /// </summary>
    public static bool TableVisible
    {
        get => showTable;
        set => showTable = value;
    }

    // 重心の向き（CAD 座標 → Unity の部品の座標）。0〜7：Y と Z を入れ替えるか × どの軸を反転するか
    private static int cogMap;
    private static string cogMapNote = "";

    // CSV の記録
    private StringBuilder csv;
    private int csvRows;
    private const int CsvRowMax = 500000;
    private float csvStartTime;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (instance != null)
        {
            return;
        }
        var go = new GameObject(nameof(MotorLoadMonitor));
        DontDestroyOnLoad(go);
        instance = go.AddComponent<MotorLoadMonitor>();
    }

    private void Update()
    {
        if (!keyRegistered && (InputManager.Instance != null))
        {
            InputManager.Instance.RegisterKey(Key.T, HandleKey);
            keyRegistered = true;
        }
        // ロード（F5・Shift+F5）が終わったら作り直す。表は閉じない（ほかのメニューと同じく、開いたまま中身だけ新しくする）
        var loading = GlobalScript.isLoading;
        if ((wasLoading && !loading && GlobalScript.isLoaded) || (!built && GlobalScript.isLoaded && !loading))
        {
            built = true;
            try
            {
                Rebuild();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }
        wasLoading = loading;
        UpdatePanel();
        UpdatePartHighlight();
    }

    #region 選んだ軸の部品を 3D で示す
    // 表で選んだ軸の、割り付けたモータ・減速機・プーリ・ねじに色を付ける（選択の強調と同じ _Color の書き換え。元の色は変えない）
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int AlphaId = Shader.PropertyToID("_Alpha");
    public static readonly Color MotorColor = new(1f, 0.15f, 0.15f);
    public static readonly Color ReducerColor = new(1f, 0.6f, 0f);
    public static readonly Color FeedColor = new(0.15f, 0.85f, 0.35f);
    private MaterialPropertyBlock partMpb;
    private Track highlightedTrack;
    private readonly List<Renderer> highlightedRenderers = new();

    /// <summary>隠れていたので出した節・切れていたので入れた描画（色を戻す時に元へ戻す）</summary>
    private readonly List<GameObject> shownObjects = new();
    private readonly List<Renderer> enabledRenderers = new();
    /// <summary>ほかのモデルに隠れても見えるよう、一番手前に半透明で重ねて描くメッシュ</summary>
    private readonly List<(Mesh mesh, int sub, Transform tr, int kind)> overlayMeshes = new();
    private Material[] overlayMaterials;

    private void UpdatePartHighlight()
    {
        var want = (showTable && (selected >= 0) && (selected < tracks.Count)) ? tracks[selected] : null;
        if (want != highlightedTrack)
        {
            ClearPartHighlight();
            highlightedTrack = want;
            if ((want != null) && (want.assignedObjs != null))
            {
                ApplyPartHighlight(want);
            }
        }
        DrawPartOverlay();
    }

    private void ApplyPartHighlight(Track want)
    {
        partMpb ??= new MaterialPropertyBlock();
        ShowHiddenAncestors(want);
        foreach (var (kind, go) in want.assignedObjs)
        {
            if (go == null)
            {
                continue;
            }
            // 部品の中で非表示の物は、選んでいる間だけ出す。部品より上（アセンブリごと隠している時）は出さない
            // （ほかの部品まで出てしまうため。その時も下の重ねる表示で見える）
            var color = kind switch
            {
                DriveCatalog.Kind.Servo => MotorColor,
                DriveCatalog.Kind.Reducer => ReducerColor,
                _ => FeedColor,
            };
            var k = (kind == DriveCatalog.Kind.Servo) ? 0 : (kind == DriveCatalog.Kind.Reducer) ? 1 : 2;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (r is LineRenderer)
                {
                    continue;
                }
                for (var t = r.transform; (t != null) && (t != go.transform.parent); t = t.parent)
                {
                    if (!t.gameObject.activeSelf)
                    {
                        t.gameObject.SetActive(true);
                        shownObjects.Add(t.gameObject);
                    }
                }
                if (!r.enabled)
                {
                    r.enabled = true;
                    enabledRenderers.Add(r);
                }
                r.GetPropertyBlock(partMpb);
                partMpb.SetColor(ColorId, color);
                partMpb.SetFloat(AlphaId, 1f);
                r.SetPropertyBlock(partMpb);
                highlightedRenderers.Add(r);
                var mf = r.GetComponent<MeshFilter>();
                if ((mf != null) && (mf.sharedMesh != null))
                {
                    for (var s = 0; s < mf.sharedMesh.subMeshCount; s++)
                    {
                        overlayMeshes.Add((mf.sharedMesh, s, r.transform, k));
                    }
                }
            }
        }
    }

    /// <summary>選んでいる間だけ隠した節（非表示の親を出した時の、ほかの部品）</summary>
    private readonly List<GameObject> hiddenForHighlight = new();

    /// <summary>
    /// 部品より上が非表示（非表示モデル・アセンブリごと隠している）なら、選んでいる間だけ出す。
    /// 出した親の中のほかの部品は隠し、割り付けた部品だけが見えるようにする（戻す時は元の状態へ）
    /// </summary>
    private void ShowHiddenAncestors(Track want)
    {
        // 割り付けた部品と、その祖先（この節は隠さない）
        var keep = new HashSet<Transform>();
        foreach (var (_, go) in want.assignedObjs)
        {
            for (var t = (go != null) ? go.transform : null; t != null; t = t.parent)
            {
                keep.Add(t);
            }
        }
        var parts = new HashSet<Transform>(want.assignedObjs.Where(a => a.go != null).Select(a => a.go.transform));
        // 非表示の祖先（割り付けた部品そのものは除く。部品の中は ApplyPartHighlight で出す）
        var inactive = keep.Where(t => !t.gameObject.activeSelf && !parts.Contains(t)).ToList();
        if (inactive.Count == 0)
        {
            return;
        }
        foreach (var t in inactive)
        {
            t.gameObject.SetActive(true);
            shownObjects.Add(t.gameObject);
        }
        // 出した祖先から割り付けた部品までの途中の全部の段で、ほかの部品を隠す（見えるのは割り付けた部品だけ）
        bool BelowShown(Transform t)
        {
            for (var p = t; p != null; p = p.parent)
            {
                if (inactive.Contains(p))
                {
                    return true;
                }
            }
            return false;
        }
        foreach (var t in keep.Where(t => !parts.Contains(t) && BelowShown(t)).ToList())
        {
            foreach (Transform c in t)
            {
                if (!keep.Contains(c) && c.gameObject.activeSelf)
                {
                    c.gameObject.SetActive(false);
                    hiddenForHighlight.Add(c.gameObject);
                }
            }
        }
    }

    /// <summary>
    /// 選んだ部品を、ほかのモデルより手前に半透明で重ねて描く（メインのカメラだけ。メニューなどの UI はその上）
    /// </summary>
    private void DrawPartOverlay()
    {
        if (overlayMeshes.Count == 0)
        {
            return;
        }
        var cam = Camera.main;
        if (cam == null)
        {
            return;
        }
        if (overlayMaterials == null)
        {
            var sh = Shader.Find("Hidden/Internal-Colored") ?? Shader.Find("Sprites/Default");
            if (sh == null)
            {
                return;
            }
            overlayMaterials = new[] { MotorColor, ReducerColor, FeedColor }.Select(c =>
            {
                var m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, color = new Color(c.r, c.g, c.b, 0.45f) };
                m.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                m.SetInt("_ZWrite", 0);
                m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
                m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.renderQueue = 4000;
                return m;
            }).ToArray();
        }
        var rps = overlayMaterials.Select(m => new RenderParams(m)
        {
            camera = cam,
            layer = 0,
            shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
            receiveShadows = false,
        }).ToArray();
        foreach (var (mesh, sub, tr, kind) in overlayMeshes)
        {
            if ((mesh != null) && (tr != null))
            {
                Graphics.RenderMesh(rps[kind], mesh, sub, tr.localToWorldMatrix);
            }
        }
    }

    private void ClearPartHighlight()
    {
        foreach (var r in highlightedRenderers)
        {
            if (r != null)
            {
                r.SetPropertyBlock(null);
            }
        }
        highlightedRenderers.Clear();
        foreach (var r in enabledRenderers)
        {
            if (r != null)
            {
                r.enabled = false;
            }
        }
        enabledRenderers.Clear();
        // 出した順の逆に戻す（子から先に）
        for (var i = shownObjects.Count - 1; i >= 0; i--)
        {
            if (shownObjects[i] != null)
            {
                shownObjects[i].SetActive(false);
            }
        }
        shownObjects.Clear();
        foreach (var o in hiddenForHighlight)
        {
            if (o != null)
            {
                o.SetActive(true);
            }
        }
        hiddenForHighlight.Clear();
        overlayMeshes.Clear();
        highlightedTrack = null;
    }
    #endregion

    private void OnDestroy()
    {
        ClearPartHighlight();
        if (keyRegistered && (InputManager.Instance != null))
        {
            InputManager.Instance.UnregisterKey(Key.T, HandleKey);
        }
    }

    private void HandleKey(Key key, bool value, bool isCtrl, bool isShift)
    {
        if (value && (key == Key.T) && isCtrl && isShift)
        {
            showTable = !showTable;
        }
    }

    #region 作り直し
    private Dictionary<GameObject, Dictionary<string, string>> props;
    private string[] massPaths;
    private GameObject[] massObjs;
    /// <summary>購入品（モータ・減速機・プーリ・ねじ）の CAD のパス → 節</summary>
    private readonly Dictionary<string, GameObject> buyObjs = new();

    private Dictionary<string, string> PropsOf(GameObject go)
    {
        if ((go == null) || (props == null))
        {
            return null;
        }
        return props.TryGetValue(go, out var p) ? p : null;
    }

    /// <summary>
    /// ユニットとモータの組を作り直す（ロードのたび）
    /// </summary>
    private void Rebuild()
    {
        StopCsv();
        ClearPartHighlight();
        // 1 ms 刻みの計算の途中で作り直す時（割り付けの設定を保存した時など）は、計算のために仮に当てた姿勢を戻してから止める
        // （StopCoroutine では計算の finally が走らない）
        if (simRoutine != null)
        {
            StopCoroutine(simRoutine);
            simRoutine = null;
            foreach (var t in tracks)
            {
                t.motion?.RestorePose();
                t.exMech?.RenewNow();
            }
        }
        tracks.Clear();
        skipped.Clear();
        axisInfo.Clear();
        DriveCatalog.Reload();

        // CAD の部品のプロパティ（元の prefab の全部の節）
        props = new Dictionary<GameObject, Dictionary<string, string>>();
        buyObjs.Clear();
        var buys = new List<(string path, DriveCatalog.Kind kind, string code)>();
        var mass = new List<(string path, GameObject go)>();
        foreach (var kv in GlobalScript.designPaths)
        {
            if (kv.Key == null)
            {
                continue;
            }
            var md = kv.Key.GetComponent<PixyzMetadata>();
            if (md == null)
            {
                continue;
            }
            Dictionary<string, string> p;
            try
            {
                p = md.getProperties();
            }
            catch
            {
                continue;
            }
            if (p == null)
            {
                continue;
            }
            props[kv.Key] = p;
            var path = kv.Value.Replace('\\', '/');
            if (TryFloat(p, PropMass, out var m) && (m > 0))
            {
                mass.Add((path, kv.Key));
            }
            p.TryGetValue(PropBuyName, out var name);
            p.TryGetValue(PropBuyCode, out var code);
            var kind = DriveCatalog.Classify(name, code);
            if (kind != DriveCatalog.Kind.None)
            {
                buys.Add((path, kind, code ?? ""));
                buyObjs[path] = kv.Key;
            }
        }
        // 同じ部品の下の節にも同じプロパティが付くことがあるので、型式ごとに一番上の節だけにする
        buys.Sort((a, b) => a.path.Length.CompareTo(b.path.Length));
        var topBuys = new List<(string path, DriveCatalog.Kind kind, string code)>();
        foreach (var b in buys)
        {
            if (!topBuys.Exists(t => (t.code == b.code) && b.path.StartsWith(t.path + "/", StringComparison.Ordinal)))
            {
                topBuys.Add(b);
            }
        }
        mass.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
        massPaths = mass.Select(d => d.path).ToArray();
        massObjs = mass.Select(d => d.go).ToArray();

        DetectCogMap(mass.Select(d => d.go).ToList());

        var unitPaths = GlobalScript.unitSettings.Where(d => !string.IsNullOrEmpty(d.path)).Select(d => d.path.Replace('\\', '/')).ToList();
        robots.Clear();
        cylinderAxes.Clear();
        unknownAxes.Clear();
        excludedAxes.Clear();
        LoadOverrides();
        // ロボットのタイムチャートの軸（X・Y・Z の時間設定のユニット）は、ロボットの目標を作るだけの仮の軸なので行にしない
        var robotAxes = new HashSet<MotionInternal>();
        foreach (var rus in GlobalScript.unitSettings.Where(d => d.robotSetting != null))
        {
            var kin = ((rus.moveObject != null) ? rus.moveObject.GetComponent<Kinematics3D>() : null)
                ?? ((rus.unitObject != null) ? rus.unitObject.GetComponent<Kinematics3D>() : null);
            if ((kin != null) && kin.UsesTimeChartAxes)
            {
                foreach (var a in kin.TimeChartAxes.Where(d => d != null))
                {
                    robotAxes.Add(a);
                }
            }
        }
        foreach (var us in GlobalScript.unitSettings)
        {
            try
            {
                var asAxis = ((us.unitObject != null) ? us.unitObject.GetComponent<MotionInternal>() : null)
                    ?? ((us.moveObject != null) ? us.moveObject.GetComponent<MotionInternal>() : null);
                if ((asAxis != null) && robotAxes.Contains(asAxis))
                {
                    continue;
                }
                if (us.robotSetting != null)
                {
                    // ロボット：関節ごとの行（関節の計算はロボットごとにまとめる）
                    var reasonRobot = TryMakeRobot(us, topBuys);
                    if (reasonRobot != null)
                    {
                        skipped.Add($"{us.mechId} {us.name}：{reasonRobot}");
                    }
                    continue;
                }
                var made = TryMakeTrack(us, topBuys, unitPaths, out var track, out var reason, out var cls);
                // 割り付けの設定の窓で、軸ごとに今の状態を出す
                if (made)
                {
                    axisInfo[us] = ("表に出ている", track.assigned ?? "");
                }
                else if (cls != AxisClass.NotAxis)
                {
                    var status = cls switch
                    {
                        AxisClass.Cylinder => "シリンダ",
                        AxisClass.Unknown => "型式が分からない",
                        AxisClass.Excluded => "対象外にしている",
                        _ => "計算できない",
                    };
                    axisInfo[us] = (status, (reason ?? "") + ((cls == AxisClass.MotorUndecided) && (lastAssigned != null) ? "\n" + lastAssigned : ""));
                }
                if (!made)
                {
                    switch (cls)
                    {
                        case AxisClass.Cylinder:
                            cylinderAxes.Add($"{us.mechId} {us.name}（{reason}）");
                            break;
                        case AxisClass.Unknown:
                            unknownAxes.Add($"{us.mechId} {us.name}");
                            break;
                        case AxisClass.Excluded:
                            excludedAxes.Add($"{us.mechId} {us.name}" + (string.IsNullOrEmpty(reason) ? "" : $"（{reason}）"));
                            break;
                        case AxisClass.MotorUndecided:
                            skipped.Add($"{us.mechId} {us.name}：{reason}" + ((lastAssigned != null) ? $"\n    {lastAssigned.Replace("\n", "\n    ")}" : ""));
                            break;
                    }
                    continue;
                }
                ApplyReducer(track);
                tracks.Add(track);
            }
            catch (Exception ex)
            {
                skipped.Add($"{us.mechId} {us.name}：例外 {ex.Message}");
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"[MotorLoad] サーボの軸 {tracks.Count} 本（重心の向き {cogMapNote}）");
        foreach (var t in tracks)
        {
            sb.AppendLine($"  {t.unit.mechId} {t.name}：{(t.rotary ? "回転" : "直動")} {t.motorCode}（定格 {t.motor.ratedTorque} N·m・最大 {t.motor.maxTorque} N·m・J {t.motor.rotorInertia * 1e4f:0.###}×10⁻⁴）" +
                $" {t.drive} → モータ 1 回転 {(t.rotary ? $"{t.k * 2 * Mathf.PI * Mathf.Rad2Deg:0.###}°" : $"{t.k * 2 * Mathf.PI * 1000:0.###}mm")}・減速機 η {t.reducerEta:0.###}・J {t.reducerInertia * 1e4f:0.###}×10⁻⁴{((t.reducerCode != null) && (t.reducer == null) ? "（表に無い）" : "")}・送り η {t.feedEta:0.##}" +
                $"・上限 {t.speedLimit:0} r/min・ピーク許容 {t.peakLimitRatio * 70:0}%" +
                $"・回転部 J {t.jRotOut * 1e4f:0.###}×10⁻⁴（{t.rotNote ?? "なし"}）" +
                $"・動く部分 {t.massKg:0.###} kg（{t.blobs.Count(d => d.sign > 0)} 節、引いた {t.blobs.Count(d => d.sign < 0)} 節）");
            if (!string.IsNullOrEmpty(t.assigned))
            {
                sb.AppendLine("    " + t.assigned.Replace("\n", "\n    "));
            }
        }
        if (skipped.Count > 0)
        {
            sb.AppendLine($"  モータは見つかったが計算できない軸 {skipped.Count} 本：");
            foreach (var s in skipped)
            {
                sb.AppendLine("    " + s);
            }
        }
        sb.AppendLine($"  型式が分からない軸 {unknownAxes.Count} 本：{string.Join("、", unknownAxes)}");
        sb.Append($"  シリンダの軸（見なくてよい） {cylinderAxes.Count} 本：{string.Join("、", cylinderAxes)}");
        Debug.Log(sb.ToString());
        selected = -1;
        tableDirty = true;
        shownGraphTrack = null;
        comInner = FindAnyObjectByType<ComInner>();
        if (simRoutine != null)
        {
            StopCoroutine(simRoutine);
        }
        simRoutine = StartCoroutine(SimulateAll());
    }

    /// <summary>最後に調べたユニットの、探した所と見つかった部品（計算できなかった時に対象外の軸へ出す）</summary>
    private string lastAssigned;

    /// <summary>ユニットが動かす範囲（ユニットのパスと、ユニットでない子のパス。区切りは /）</summary>
    private static List<string> MovedPaths(UnitSetting u)
    {
        var list = new List<string> { u.path.Replace('\\', '/') };
        if (u.children != null)
        {
            list.AddRange(u.children.Where(c => !c.isUnit && !string.IsNullOrEmpty(c.path)).Select(c => c.path.Replace('\\', '/')));
        }
        return list;
    }

    /// <summary>KMX のユニットの親（子の設定にこのユニットを持つユニット。無ければ null）</summary>
    private static UnitSetting ParentUnit(UnitSetting u)
    {
        return GlobalScript.unitSettings.FirstOrDefault(p => (p != u) && (p.mechId == u.mechId) && !string.IsNullOrEmpty(p.path)
            && (p.children != null) && p.children.Any(c => c.isUnit && (c.name == u.name)));
    }

    /// <summary>2 つのパスの共通の段の数</summary>
    private static int CommonDepth(string a, string b)
    {
        var sa = a.Split('/');
        var sb = b.Split('/');
        var n = 0;
        while ((n < sa.Length) && (n < sb.Length) && (sa[n] == sb[n]))
        {
            n++;
        }
        return n;
    }

    /// <summary>
    /// 割り付けた部品の文（探した所と、モータ・減速機・プーリ・ねじの型式と場所。場所はユニットのパスとの共通部分から下）
    /// </summary>
    private static string AssignedText(List<(string path, DriveCatalog.Kind kind, string code)> found, string unitPath, string searched)
    {
        if (found == null)
        {
            return null;
        }
        string Label(DriveCatalog.Kind k) => k switch
        {
            DriveCatalog.Kind.Servo => "モータ",
            DriveCatalog.Kind.Reducer => "減速機",
            DriveCatalog.Kind.Pulley => "プーリ",
            DriveCatalog.Kind.Screw => "ねじ",
            DriveCatalog.Kind.Cylinder => "シリンダ",
            _ => k.ToString(),
        };
        string Where(string p)
        {
            var s = p.Split('/');
            var n = CommonDepth(p, unitPath);
            // 共通の段の 1 つ上から（どのアセンブリの中かが分かるように）
            return string.Join("/", s.Skip(Math.Max(0, n - 1)));
        }
        var lines = found.OrderBy(d => d.kind).Select(d => $"{Label(d.kind)} {d.code}（{Where(d.path)}）");
        return $"探した所：{searched}\n" + string.Join("\n", lines);
    }

    /// <summary>
    /// 1 つのユニットのサーボの軸を作る（サーボが無ければ reason＝null で false、決められなければ理由つきで false）
    /// </summary>
    private bool TryMakeTrack(UnitSetting us, List<(string path, DriveCatalog.Kind kind, string code)> buys, List<string> unitPaths, out Track track, out string reason, out AxisClass cls)
    {
        track = null;
        reason = null;
        cls = AxisClass.NotAxis;
        lastAssigned = null;
        if ((us.moveObject == null) || (us.actionSetting == null) || string.IsNullOrEmpty(us.path))
        {
            return false;
        }
        cls = AxisClass.MotorUndecided;
        var path = us.path.Replace('\\', '/');

        // 手で直す設定（DriveOverrides.json）
        var ov = FindOverride(us);
        if ((ov != null) && ov.exclude)
        {
            cls = AxisClass.Excluded;
            reason = ov.note;
            return false;
        }
        if ((ov != null) && !string.IsNullOrEmpty(ov.motor))
        {
            return TryMakeManualTrack(us, ov, buys, path, out track, out reason);
        }

        // ユニットごとの動く範囲（ユニットのパスと、ユニットでない子のパス）
        var moved = GlobalScript.unitSettings.Where(u => !string.IsNullOrEmpty(u.path))
            .Select(u => (unit: u, paths: MovedPaths(u))).ToList();
        bool Under(string p, string a) => (p == a) || p.StartsWith(a + "/", StringComparison.Ordinal);
        List<(string path, DriveCatalog.Kind kind, string code)> found = null;
        string searched = null;

        // 1) 親のユニットが動かす部分の中から探す（モータは、そのユニットを載せて動く親の側に付いている）。
        //    自分とほかのユニット（兄弟・子）の動く範囲の中は除く
        var parentUnit = ParentUnit(us);
        if (parentUnit != null)
        {
            var region = MovedPaths(parentUnit);
            var others = moved.Where(m => m.unit != parentUnit).SelectMany(m => m.paths).ToList();
            // ほかのユニットの動く範囲は、親の範囲の中にある物だけ除く（親の範囲を含む外側の物＝親を載せて動く祖先の範囲は除かない）
            bool Excluded(string p, string r) => others.Exists(x => (x.Length > r.Length) && Under(x, r) && Under(p, x));
            var c = buys.Where(b => region.Exists(r => Under(b.path, r) && !Excluded(b.path, r))).ToList();
            // 一番近い（パスの共通部分が長い）モータかシリンダで決める
            var nearest = c.Where(d => (d.kind == DriveCatalog.Kind.Servo) || (d.kind == DriveCatalog.Kind.Cylinder))
                .OrderByDescending(d => CommonDepth(d.path, path)).FirstOrDefault();
            if (nearest.kind == DriveCatalog.Kind.Cylinder)
            {
                cls = AxisClass.Cylinder;
                reason = string.Join(", ", c.Where(d => d.kind == DriveCatalog.Kind.Cylinder).Select(d => d.code).Distinct());
                return false;
            }
            if (nearest.kind == DriveCatalog.Kind.Servo)
            {
                found = c;
                searched = $"親ユニット「{parentUnit.name}」の動く部分";
            }
        }

        // 2) 見つからなければ、自分のパスから上へ 1 段ずつ（ほかのユニットの動く範囲の中は除く。自分の祖先のユニットの中は使う）
        var excl = moved.SelectMany(m => m.paths).Where(d => (d == path) || !path.StartsWith(d + "/", StringComparison.Ordinal)).ToList();
        var segs = path.Split('/');
        for (var level = 1; (found == null) && (level <= SearchLevels) && (segs.Length - level > 0); level++)
        {
            var anc = string.Join("/", segs.Take(segs.Length - level)) + "/";
            var c = buys.Where(b => b.path.StartsWith(anc, StringComparison.Ordinal)
                && !excl.Exists(x => (b.path == x) || b.path.StartsWith(x + "/", StringComparison.Ordinal))).ToList();
            if (c.Exists(d => d.kind == DriveCatalog.Kind.Servo))
            {
                found = c;
                searched = $"自分のパスから {level} 段上（{segs[segs.Length - level - 1]}）";
                if (parentUnit != null)
                {
                    // 親ユニットがあるのに、親の動く部分にモータが無かった：モータが親と一緒に動くなら、KMXTool で親ユニットの子に登録が要る
                    searched += $"\n注意：親ユニット「{parentUnit.name}」の動く部分にモータが無い。モータが親と一緒に動くなら、KMXTool で親ユニットの子に登録してください（登録しないと、モータは動かず設計の位置に残ります）";
                }
                break;
            }
            // モータより近くにシリンダがある：シリンダの軸（上の段のモータは、隣のユニットの物を拾ってしまうので探さない）
            if (c.Exists(d => d.kind == DriveCatalog.Kind.Cylinder))
            {
                cls = AxisClass.Cylinder;
                reason = string.Join(", ", c.Where(d => d.kind == DriveCatalog.Kind.Cylinder).Select(d => d.code).Distinct());
                return false;
            }
        }
        if (found == null)
        {
            cls = AxisClass.Unknown;
            reason = "モータもシリンダも CAD の購入品に見つからない";
            return false;
        }
        string List(DriveCatalog.Kind k) => string.Join(", ", found.Where(d => d.kind == k).GroupBy(d => d.code).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key));
        // 計算できない時も、どこを探してどの部品が見つかったかを対象外の軸に出す
        lastAssigned = AssignedText(found, path, searched);

        // 拡張機構の軸は、主軸を回すモータとして普通の軸と同じに作る（1 ms 刻みの計算で機構を解く。SimulateExMech）
        if ((us.robotSetting != null) || (us.linearSetting != null) || (us.backetSetting != null))
        {
            reason = $"ロボット・リニア・バケット（次の段階で対応）。見つかったモータ {List(DriveCatalog.Kind.Servo)}";
            return false;
        }
        var servos = found.Where(d => d.kind == DriveCatalog.Kind.Servo).ToList();
        var reducersFound = found.Where(d => d.kind == DriveCatalog.Kind.Reducer).ToList();
        var motorCount = 1;
        if (servos.Count > 1)
        {
            // 同じ型のモータが何台かあり、減速機も無いか同じ型が同じ台数なら、何台かで 1 つの軸を回す（ガントリーなど）とみなす。
            // 違う時は DriveOverrides.json で直す
            var sameMotor = servos.Select(d => d.code).Distinct().Count() == 1;
            var sameReducer = (reducersFound.Count == 0) || ((reducersFound.Count == servos.Count) && (reducersFound.Select(d => d.code).Distinct().Count() == 1));
            var wanted = (ov != null) && (ov.motorCount == servos.Count);
            if ((sameMotor && sameReducer) || wanted)
            {
                motorCount = servos.Count;
                searched += $"\n同じ型のモータ {servos.Count} 台で 1 つの軸を回すとみなした（違う時は DriveOverrides.json で直す）";
            }
            else
            {
                reason = $"モータが {servos.Count} 台あり決められない（{List(DriveCatalog.Kind.Servo)}。DriveOverrides.json で指定できる）";
                return false;
            }
        }
        var motorCode = servos[0].code;
        var motor = DriveCatalog.FindMotor(motorCode);
        if (motor == null)
        {
            reason = $"モータ {motorCode} の値が表に無い（Datas/MotorSpecs.json に足す）";
            return false;
        }
        var reducers = reducersFound;
        if ((motorCount > 1) && (reducers.Count == motorCount))
        {
            // モータごとに同じ減速機が 1 台ずつ
            reducers = reducers.Take(1).ToList();
        }
        if (reducers.Count > 1)
        {
            reason = $"減速機が {reducers.Count} 台あり決められない（{List(DriveCatalog.Kind.Reducer)}）";
            return false;
        }
        var ratio = 1f;
        var feedEta = 1f;
        var drive = new List<string>();
        string reducerCodeFound = null;
        DriveCatalog.ReducerSpec reducerSpec = null;
        if (reducers.Count == 1)
        {
            reducerSpec = DriveCatalog.FindReducer(reducers[0].code, motorCode);
            ratio = ((reducerSpec != null) && (reducerSpec.ratio > 0)) ? reducerSpec.ratio : DriveCatalog.ReducerRatio(reducers[0].code);
            if (ratio <= 0)
            {
                reason = $"減速機 {reducers[0].code} の減速比が読めない";
                return false;
            }
            drive.Add($"減速 1/{ratio:0.##}（{reducers[0].code}{((reducerSpec != null) ? "" : "・表に無い")}）");
            reducerCodeFound = reducers[0].code;
        }
        var pulleys = found.Where(d => d.kind == DriveCatalog.Kind.Pulley).ToList();
        var screws = found.Where(d => d.kind == DriveCatalog.Kind.Screw).ToList();
        var rotary = (us.actionSetting.mode == 1) || (us.actionSetting.mode == 3);
        var leadMm = 0f;
        var feed = "直結";
        var pulleyKinds = pulleys.Select(d => d.code).Distinct().Count();
        // 回転の軸は、2 種類のプーリ（駆動側と従動側）までベルトの減速として読む
        if ((pulleyKinds > 2) || ((pulleyKinds == 2) && !rotary))
        {
            reason = $"プーリが何種類もあり、比が決められない（{List(DriveCatalog.Kind.Pulley)}）";
            return false;
        }
        if (screws.Select(d => d.code).Distinct().Count() > 1)
        {
            reason = $"ねじが何種類もあり決められない（{List(DriveCatalog.Kind.Screw)}）";
            return false;
        }
        if (!rotary)
        {
            if ((pulleys.Count > 0) && (screws.Count > 0))
            {
                reason = $"プーリとねじの両方があり決められない（{List(DriveCatalog.Kind.Pulley)} / {List(DriveCatalog.Kind.Screw)}）";
                return false;
            }
            if (pulleys.Count > 0)
            {
                leadMm = DriveCatalog.PulleyLead(pulleys[0].code, out var teeth);
                if ((leadMm <= 0) && (ov != null) && (ov.leadMm > 0))
                {
                    leadMm = ov.leadMm;
                }
                if (leadMm <= 0)
                {
                    reason = $"プーリ {pulleys[0].code} の歯数・ピッチが読めない（DriveOverrides.json の leadMm で入れられる）";
                    return false;
                }
                drive.Add($"プーリ {teeth} 歯 {leadMm:0.##}mm/回転（{pulleys[0].code}）");
                feed = $"プーリ {teeth}T（{leadMm:0.##}mm/rev）";
            }
            else if (screws.Count > 0)
            {
                leadMm = DriveCatalog.ScrewLead(screws[0].code);
                if (leadMm <= 0)
                {
                    // 型式から読めなければ、部品のカスタムプロパティ（メーカーの CAD データの「BS = B20 : 20mm」など）から
                    leadMm = PropLead(screws[0].path);
                }
                if ((leadMm <= 0) && (ov != null) && (ov.leadMm > 0))
                {
                    leadMm = ov.leadMm;
                }
                if (leadMm <= 0)
                {
                    reason = $"ねじ {screws[0].code} のリードが読めない（DriveOverrides.json の leadMm で入れられる）";
                    return false;
                }
                // 台形ねじは効率が低い（すべりねじ）。ボールねじ・アクチュエータは 0.9
                var trapezoid = DriveCatalog.Normalize(screws[0].code).StartsWith("MTS");
                feedEta = trapezoid ? 0.4f : 0.9f;
                drive.Add($"{(trapezoid ? "台形ねじ" : "ねじ")} リード {leadMm:0.##}mm（{screws[0].code}）");
                feed = $"{(trapezoid ? "台形ねじ" : "ボールねじ")} リード {leadMm:0.##}mm";
            }
            else
            {
                reason = $"直動に変える部品（プーリ・ねじ）が CAD の購入品に無い。モータ {motorCode}・{string.Join(" ", drive)}";
                return false;
            }
        }
        else if (screws.Count > 0)
        {
            reason = $"回転の軸にねじがあり決められない（{List(DriveCatalog.Kind.Screw)}）";
            return false;
        }
        else if (pulleyKinds == 2)
        {
            // 駆動側＝モータに近い（パスの共通部分が長い）方。比＝従動側の歯数 ÷ 駆動側の歯数
            var byNear = pulleys.GroupBy(d => d.code).Select(g => g.First()).OrderByDescending(d => CommonDepth(d.path, servos[0].path)).ToList();
            DriveCatalog.PulleyLead(byNear[0].code, out var tDrive);
            DriveCatalog.PulleyLead(byNear[1].code, out var tDriven);
            if ((tDrive <= 0) || (tDriven <= 0))
            {
                reason = $"プーリ {byNear[0].code} / {byNear[1].code} の歯数が読めない";
                return false;
            }
            var belt = (float)tDriven / tDrive;
            ratio *= belt;
            drive.Add($"プーリ {tDrive}→{tDriven} 歯 1/{belt:0.##}（{byNear[0].code} → {byNear[1].code}）");
            feed = $"プーリ {tDrive}:{tDriven}";
        }
        else if (pulleys.Count > 0)
        {
            // 同じプーリ 2 つなら 1:1
            drive.Add($"プーリ 1:1（{pulleys[0].code}）");
            feed = "プーリ 1:1";
        }

        // 手で直した値（DriveOverrides.json に motor が無く、減速比・送り・台数だけ書いた時）
        if (ov != null)
        {
            if (ov.ratio > 0)
            {
                ratio = ov.ratio;
                drive.Add($"全体の減速比 1/{ratio:0.##}（DriveOverrides.json）");
            }
            if (ov.leadMm > 0)
            {
                leadMm = ov.leadMm;
                feed = $"{FeedName(ov.feed, feed)}（{leadMm:0.##}mm/rev）";
                feedEta = FeedEta(ov.feed, feedEta);
            }
            if (ov.motorCount > 0)
            {
                motorCount = ov.motorCount;
            }
        }
        if (motorCount > 1)
        {
            drive.Add($"モータ {motorCount} 台で 1 軸");
        }
        track = FinishTrack(us, rotary, motorCode, motor, motorCount, ratio, leadMm, string.Join("・", drive), feed, feedEta, reducerCodeFound, reducerSpec,
            AssignedText(found, path, searched),
            found.Where(d => (d.kind != DriveCatalog.Kind.Cylinder) && buyObjs.ContainsKey(d.path)).Select(d => (d.kind, buyObjs[d.path])).ToList(),
            pulleys, screws);
        return true;
    }

    /// <summary>
    /// DriveOverrides.json に motor を書いた軸：自動の割り付けをせず、書いた値だけで作る。
    /// 3D で色を付ける部品は、同じ型式の購入品のうち CAD のパスが近い物（モータは台数分）
    /// </summary>
    private bool TryMakeManualTrack(UnitSetting us, DriveOverride ov, List<(string path, DriveCatalog.Kind kind, string code)> buys, string path, out Track track, out string reason)
    {
        track = null;
        reason = null;
        var motor = DriveCatalog.FindMotor(ov.motor);
        if (motor == null)
        {
            reason = $"DriveOverrides.json のモータ {ov.motor} の値が表に無い（Datas/MotorSpecs.json に足す）";
            return false;
        }
        var count = Math.Max(1, ov.motorCount);
        var rotary = (us.actionSetting.mode == 1) || (us.actionSetting.mode == 3);
        var drive = new List<string> { "DriveOverrides.json で指定" };
        string reducerCode = null;
        DriveCatalog.ReducerSpec reducerSpec = null;
        var ratio = 1f;
        if (!string.IsNullOrEmpty(ov.reducer))
        {
            reducerCode = ov.reducer;
            reducerSpec = DriveCatalog.FindReducer(reducerCode, ov.motor);
            ratio = ((reducerSpec != null) && (reducerSpec.ratio > 0)) ? reducerSpec.ratio : DriveCatalog.ReducerRatio(reducerCode);
            drive.Add($"減速機 {reducerCode}{((reducerSpec != null) ? "" : "・表に無い")}");
        }
        if (ov.ratio > 0)
        {
            ratio = ov.ratio;
        }
        if (ratio <= 0)
        {
            reason = $"DriveOverrides.json の減速機 {reducerCode} の減速比が読めない（ratio に書く）";
            return false;
        }
        drive.Add($"全体の減速比 1/{ratio:0.##}");
        var leadMm = 0f;
        var feed = "直結";
        var feedEta = FeedEta(ov.feed, 1f);
        if (!rotary)
        {
            if (ov.leadMm <= 0)
            {
                reason = "DriveOverrides.json：直動の軸は leadMm（出力軸 1 回転あたりの送り mm）が要る";
                return false;
            }
            leadMm = ov.leadMm;
            feed = $"{FeedName(string.IsNullOrEmpty(ov.feed) ? "belt" : ov.feed, "")}（{leadMm:0.##}mm/rev）";
        }
        if (count > 1)
        {
            drive.Add($"モータ {count} 台で 1 軸");
        }
        // 3D で色を付ける部品
        var norm = DriveCatalog.Normalize(ov.motor);
        var motors = buys.Where(b => (b.kind == DriveCatalog.Kind.Servo) && DriveCatalog.Normalize(b.code).StartsWith(norm, StringComparison.Ordinal))
            .OrderByDescending(b => CommonDepth(b.path, path)).Take(count).ToList();
        var parts = new List<(string path, DriveCatalog.Kind kind, string code)>(motors);
        if (reducerCode != null)
        {
            var rn = DriveCatalog.Normalize(reducerCode);
            parts.AddRange(buys.Where(b => (b.kind == DriveCatalog.Kind.Reducer) && DriveCatalog.Normalize(b.code).StartsWith(rn, StringComparison.Ordinal))
                .OrderByDescending(b => CommonDepth(b.path, path)).Take(count));
        }
        var assigned = AssignedText(parts, path, "DriveOverrides.json で指定（3D の部品は、同じ型式でパスが近い物）");
        var objs = parts.Where(d => buyObjs.ContainsKey(d.path)).Select(d => (d.kind, buyObjs[d.path])).ToList();
        var none = new List<(string path, DriveCatalog.Kind kind, string code)>();
        track = FinishTrack(us, rotary, ov.motor, motor, count, ratio, leadMm, string.Join("・", drive), feed, feedEta, reducerCode, reducerSpec,
            assigned, objs, none, none);
        if (!string.IsNullOrEmpty(ov.note))
        {
            track.assigned += $"\nメモ：{ov.note}";
        }
        return true;
    }

    /// <summary>
    /// 購入品のカスタムプロパティからねじのリード [mm] を読む（読めなければ 0）。
    /// メーカーの CAD データ（CADENAS）の「BS = B20 : 20mm」（THK のアクチュエータ）や、名前に LEAD・リードを含む項目の「20mm」「20」
    /// </summary>
    private float PropLead(string path)
    {
        if (!buyObjs.TryGetValue(path, out var go) || (go == null))
        {
            return 0f;
        }
        var p = PropsOf(go);
        if (p == null)
        {
            return 0f;
        }
        foreach (var kv in p)
        {
            var key = (kv.Key ?? "").Trim().ToUpperInvariant();
            var isLead = (key == "BS") || key.Contains("LEAD") || key.Contains("リード") || key.Contains("ﾘｰﾄﾞ");
            if (!isLead || string.IsNullOrEmpty(kv.Value))
            {
                continue;
            }
            // 「B20 : 20mm」は mm の付いた数を、ほかは最初の数を使う
            var m = System.Text.RegularExpressions.Regex.Match(kv.Value, @"(\d+(?:\.\d+)?)\s*mm", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success && (key != "BS"))
            {
                m = System.Text.RegularExpressions.Regex.Match(kv.Value, @"(\d+(?:\.\d+)?)");
            }
            if (m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lead) && (lead > 0))
            {
                return lead;
            }
        }
        return 0f;
    }

    /// <summary>送りの種類の表の名前（feed が空なら今の名前）</summary>
    private static string FeedName(string feed, string current) => (feed ?? "").ToLowerInvariant() switch
    {
        "belt" => "プーリ",
        "ballscrew" => "ボールねじ",
        "trapezoid" => "台形ねじ",
        "direct" => "直結",
        _ => string.IsNullOrEmpty(current) || (current == "直結") ? "送り" : current.Split('（')[0],
    };

    /// <summary>送りの効率（ボールねじ 0.9・台形ねじ 0.4・ベルト 1。feed が空なら今の値）</summary>
    private static float FeedEta(string feed, float current) => (feed ?? "").ToLowerInvariant() switch
    {
        "belt" => 1f,
        "ballscrew" => 0.9f,
        "trapezoid" => 0.4f,
        "direct" => 1f,
        _ => current,
    };

    /// <summary>
    /// 決めた駆動の値から軸を作る（動く部分の質量・回転部の慣性・動作の元を集める）
    /// </summary>
    private Track FinishTrack(UnitSetting us, bool rotary, string motorCode, DriveCatalog.MotorSpec motor, int motorCount, float ratio, float leadMm,
        string driveText, string feed, float feedEta, string reducerCodeFound, DriveCatalog.ReducerSpec reducerSpec,
        string assigned, List<(DriveCatalog.Kind kind, GameObject go)> assignedObjs,
        List<(string path, DriveCatalog.Kind kind, string code)> pulleys, List<(string path, DriveCatalog.Kind kind, string code)> screws)
    {
        var axisLocal = us.actionSetting.axis switch
        {
            0 => Vector3.right,
            1 => Vector3.up,
            _ => Vector3.forward,
        };
        var move = us.moveObject.transform;
        var track = new Track
        {
            unit = us,
            name = us.name,
            rotary = rotary,
            move = move,
            axisLocal = axisLocal,
            rot0 = move.localRotation,
            motorCode = motorCode,
            motor = motor,
            ratio = ratio,
            leadMm = leadMm,
            drive = driveText,
            feed = feed,
            feedEta = feedEta,
            motorCount = Math.Max(1, motorCount),
            reducerCode = reducerCodeFound,
            reducerRatio = (reducerCodeFound != null) ? ((reducerSpec != null) && (reducerSpec.ratio > 0) ? reducerSpec.ratio : DriveCatalog.ReducerRatio(reducerCodeFound)) : 0f,
            assigned = assigned,
            assignedObjs = assignedObjs,
        };
        // モータ 1 rad あたりの出力
        track.k = rotary ? 1f / ratio : (leadMm / 1000f) / ratio / (2 * Mathf.PI);
        // 回転部の慣性：プーリ（全部同じ型式＝同じ速さで回る）と台形ねじの軸。ボールねじ（アクチュエータ）は本体ごとの値なので入れない
        var rotParts = new List<string>();
        foreach (var pl in pulleys)
        {
            // ピッチ円の半径＝1 回転の送り ÷ 2π（回転の軸の 1:1 プーリは送りが無いので半径は分からない）
            var r = (leadMm > 0) ? leadMm / 1000f / (2 * Mathf.PI) : 0f;
            track.jRotOut += PartSpinInertia(pl.path, r, true, out var how);
            rotParts.Add($"プーリ {pl.code} {how}");
        }
        foreach (var sc in screws.Where(d => DriveCatalog.Normalize(d.code).StartsWith("MTS")))
        {
            track.jRotOut += PartSpinInertia(sc.path, 0f, false, out var how);
            rotParts.Add($"台形ねじ {sc.code} {how}");
        }
        track.rotNote = (rotParts.Count > 0) ? string.Join("、", rotParts) : "なし";
        CollectBlobs(move, track.blobs);
        track.massKg = track.blobs.Sum(d => d.sign * d.mass);
        track.motion = ((us.unitObject != null) ? us.unitObject.GetComponent<MotionInternal>() : null) ?? us.moveObject.GetComponent<MotionInternal>();
        if (track.motion == null)
        {
            track.table = ((us.unitObject != null) ? us.unitObject.GetComponent<MotionActionTable>() : null) ?? us.moveObject.GetComponent<MotionActionTable>();
        }
        else if (track.motion.exScript != null)
        {
            // 拡張機構：リンクで動く部品は動作部の外（拡張機構の入れ物）に移されているので、そこも部品ごとに数える
            track.exMech = track.motion.exScript;
            track.exRoots = ExMechRoots(us, move);
            var articulated = ExMechParts(us);
            articulated.Add(move);
            track.blobs.Clear();
            foreach (var r in track.exRoots)
            {
                CollectBlobs(r, track.blobs, articulated);
            }
            track.massKg = track.blobs.Sum(d => d.sign * d.mass);
        }
        track.cycleFromUnit = us.actionSetting.cycle > 0;
        track.cycleMs = track.cycleFromUnit ? us.actionSetting.cycle : NoCycleMs;
        return track;
    }

    /// <summary>
    /// 動く部分のかたまりを集める（質量のある節はそこで止める）
    /// </summary>
    private void CollectBlobs(Transform t, List<Blob> list, HashSet<Transform> articulated = null)
    {
        var p = PropsOf(t.gameObject);
        // 下に関節で動く部品がある組立は、組立の質量で 1 つにまとめず、下を部品ごとに数える
        var hasMoving = (articulated != null) && articulated.Any(d => (d != t) && d.IsChildOf(t));
        if (!hasMoving && (p != null) && TryFloat(p, PropMass, out var g) && (g > 0))
        {
            list.Add(MakeBlob(t, p, 1));
            SubtractMovedOut(t, list);
            return;
        }
        foreach (Transform c in t)
        {
            CollectBlobs(c, list, articulated);
        }
    }

    /// <summary>
    /// 質量のある組立から別の所へ移された、質量のある部品を引く（組立の質量に入っているので）
    /// </summary>
    private void SubtractMovedOut(Transform node, List<Blob> list)
    {
        if (!GlobalScript.designPaths.TryGetValue(node.gameObject, out var dp))
        {
            return;
        }
        var prefix = dp.Replace('\\', '/') + "/";
        var i = Array.BinarySearch(massPaths, prefix, StringComparer.Ordinal);
        if (i < 0)
        {
            i = ~i;
        }
        var taken = new List<string>();
        for (; (i < massPaths.Length) && massPaths[i].StartsWith(prefix, StringComparison.Ordinal); i++)
        {
            var go = massObjs[i];
            if ((go == null) || go.transform.IsChildOf(node))
            {
                continue;
            }
            // 一番上の物だけ（その下は、その物の質量に入っている）
            if (taken.Exists(d => massPaths[i].StartsWith(d + "/", StringComparison.Ordinal)))
            {
                continue;
            }
            taken.Add(massPaths[i]);
            list.Add(MakeBlob(go.transform, PropsOf(go), -1));
        }
    }

    /// <summary>
    /// 購入品の、自分の回転の軸まわりの慣性 [kg·m²]。CAD の慣性モーメント（重心まわり）の主軸の値から、
    /// 円盤（プーリ）は一番大きい値、細長い軸（ねじ）は一番小さい値を使う。慣性が無く質量と半径 r があれば m r²/2
    /// </summary>
    private float PartSpinInertia(string path, float r, bool disc, out string how)
    {
        how = "値なし";
        if (!buyObjs.TryGetValue(path, out var go) || (go == null))
        {
            return 0f;
        }
        // 質量はその節、無ければ下の一番上の節
        var p = PropsOf(go);
        if ((p == null) || !TryFloat(p, PropMass, out var g0) || (g0 <= 0))
        {
            p = null;
            var prefix = path + "/";
            var i = Array.BinarySearch(massPaths, prefix, StringComparer.Ordinal);
            if (i < 0)
            {
                i = ~i;
            }
            if ((i < massPaths.Length) && massPaths[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                p = PropsOf(massObjs[i]);
            }
        }
        if (p == null)
        {
            return 0f;
        }
        var b = MakeBlob(go.transform, p, 1);
        var pm = PrincipalMoments(b.inertia);
        var j = disc ? pm.z : pm.x;
        if (j > 0)
        {
            how = $"{b.mass:0.###}kg J {j * 1e4f:0.####}×10⁻⁴";
            return j;
        }
        if ((b.mass > 0) && (r > 0))
        {
            j = 0.5f * b.mass * r * r;
            how = $"{b.mass:0.###}kg J {j * 1e4f:0.####}×10⁻⁴（m r²/2）";
            return j;
        }
        how = $"{b.mass:0.###}kg・慣性なし";
        return 0f;
    }

    /// <summary>重心まわりの慣性 XX,XY,YY,YZ,ZX,ZZ の主軸の値（小さい順に x・y・z）</summary>
    private static Vector3 PrincipalMoments(float[] i6)
    {
        double a = i6[0], d = i6[1], b = i6[2], e = i6[3], f = i6[4], c = i6[5];
        // 対称 3×3 [[a,d,f],[d,b,e],[f,e,c]] の固有値（三角関数の式）
        var p1 = d * d + e * e + f * f;
        double l1, l2, l3;
        if (p1 < 1e-30)
        {
            l1 = a;
            l2 = b;
            l3 = c;
        }
        else
        {
            var q = (a + b + c) / 3;
            var p2 = (a - q) * (a - q) + (b - q) * (b - q) + (c - q) * (c - q) + 2 * p1;
            var pp = Math.Sqrt(p2 / 6);
            if (pp < 1e-30)
            {
                return new Vector3((float)q, (float)q, (float)q);
            }
            double B00 = (a - q) / pp, B11 = (b - q) / pp, B22 = (c - q) / pp, B01 = d / pp, B12 = e / pp, B02 = f / pp;
            var detB = B00 * (B11 * B22 - B12 * B12) - B01 * (B01 * B22 - B12 * B02) + B02 * (B01 * B12 - B11 * B02);
            var rr = Math.Max(-1, Math.Min(1, detB / 2));
            var phi = Math.Acos(rr) / 3;
            l1 = q + 2 * pp * Math.Cos(phi);
            l3 = q + 2 * pp * Math.Cos(phi + 2 * Math.PI / 3);
            l2 = 3 * q - l1 - l3;
        }
        var arr = new[] { l1, l2, l3 };
        Array.Sort(arr);
        return new Vector3((float)arr[0], (float)arr[1], (float)arr[2]);
    }

    private static Blob MakeBlob(Transform t, Dictionary<string, string> p, float sign)
    {
        TryFloat(p, PropMass, out var g);
        var cog = new Vector3(
            TryFloat(p, PropCog[0], out var x) ? x : 0,
            TryFloat(p, PropCog[1], out var y) ? y : 0,
            TryFloat(p, PropCog[2], out var z) ? z : 0) / 1000f;
        var inertia = new float[6];
        for (var i = 0; i < 6; i++)
        {
            inertia[i] = TryFloat(p, PropInertia[i], out var v) ? v * 1e-9f : 0;   // g·mm² → kg·m²
        }
        return new Blob { node = t, mass = g / 1000f, cogCad = cog, inertia = inertia, sign = sign };
    }

    private static bool TryFloat(Dictionary<string, string> p, string key, out float v)
    {
        v = 0;
        return (p != null) && p.TryGetValue(key, out var s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }
    #endregion

    #region ロボット
    /// <summary>ロボット 1 台分（関節の計算を関節ごとではなくロボットごとにまとめて行う）</summary>
    private class RobotGroup
    {
        public UnitSetting unit;
        public IJointProbe probe;
        public Track[] joints;
        public List<Blob> blobs = new();
        public float[][] qWin;
        public Vector3[][] pWin;
        public readonly double[] tWin = new double[Window];
        /// <summary>目標を受けているロボット（時間割の軸から 1 ms 刻みで作る時に使う）</summary>
        public Kinematics3D kin;
        public bool offline;
        public int samples;
        public bool failed;
    }

    private readonly List<RobotGroup> robots = new();

    /// <summary>関節の値を少しだけ動かす量（回転は度・直動は mm）</summary>
    private const float ProbeStep = 0.5f;

    /// <summary>
    /// ロボットの関節ごとの行を作る（作れなければ理由。作れたら null）。
    /// モータ・減速機はロボットの中の購入品から探す。関節を回す部品が減速機の回転部ならその減速機を当て、
    /// 残りは同じ型の組（モータ＋減速機）が関節の数だけあれば順に当てる（同じ型なので値は同じ）
    /// </summary>
    private string TryMakeRobot(UnitSetting us, List<(string path, DriveCatalog.Kind kind, string code)> buys)
    {
        if ((us.moveObject == null) || string.IsNullOrEmpty(us.path))
        {
            return null;
        }
        var probe = us.moveObject.GetComponent<IJointProbe>() ?? us.unitObject?.GetComponent<IJointProbe>();
        if (probe == null)
        {
            return "この型のロボットは、まだ関節の計算に対応していません";
        }
        var count = probe.JointCount;
        if (count == 0)
        {
            return "ロボットが組み立てられていない（部品が見つからない）";
        }
        var path = us.path.Replace('\\', '/');
        var inside = buys.Where(b => b.path.StartsWith(path + "/", StringComparison.Ordinal)).ToList();
        var servos = inside.Where(b => b.kind == DriveCatalog.Kind.Servo).ToList();
        var reducers = inside.Where(b => b.kind == DriveCatalog.Kind.Reducer).ToList();
        if (servos.Count < count)
        {
            return $"関節 {count} 個に対してロボットの中のサーボモータが {servos.Count} 台（{string.Join(", ", servos.Select(d => d.code))}）";
        }
        // 関節ごとの原動の位置：関節の回転の軸の上で、関節で回る部品（腕）の形の中心の高さの点。
        // モータ・減速機は、この点に一番近い物を当てる（同じ軸で回る腕でも、軸の向きの高さで分けられる）
        var drivePoint = DrivePoints(probe, count);
        Vector3? CenterOfBuy(string p) => buyObjs.TryGetValue(p, out var go) && (go != null) ? CenterOf(go.transform) : (Vector3?)null;
        float Cost(int j, string p) => ((drivePoint[j] is Vector3 a) && (CenterOfBuy(p) is Vector3 b)) ? (a - b).sqrMagnitude : 0f;

        // 関節 → 減速機（関節で回る部品が減速機の下にあれば、その減速機。残りは原動に近い同じ型の減速機）
        var jointReducer = new (string path, DriveCatalog.Kind kind, string code)?[count];
        var freeReducers = new List<(string path, DriveCatalog.Kind kind, string code)>(reducers);
        for (var j = 0; j < count; j++)
        {
            var partPath = DesignPathOf(probe.JointPart(j));
            if (partPath == null)
            {
                continue;
            }
            var hit = freeReducers.FindIndex(r => partPath.StartsWith(r.path + "/", StringComparison.Ordinal) || (partPath == r.path));
            if (hit >= 0)
            {
                jointReducer[j] = freeReducers[hit];
                freeReducers.RemoveAt(hit);
            }
        }
        var rest = Enumerable.Range(0, count).Where(j => jointReducer[j] == null).ToList();
        if (rest.Count > 0)
        {
            if ((freeReducers.Count < rest.Count) || (freeReducers.Select(r => r.code).Distinct().Count() > 1))
            {
                return $"関節と減速機の組を決められない（残りの関節 {string.Join("・", rest.Select(probe.JointName))}、減速機 {string.Join(", ", freeReducers.Select(r => r.code))}）";
            }
            var order = BestAssignment(rest.Count, freeReducers.Count, (a, b) => Cost(rest[a], freeReducers[b].path));
            for (var i = 0; i < rest.Count; i++)
            {
                jointReducer[rest[i]] = freeReducers[order[i]];
            }
        }
        // 関節 → モータ（原動に一番近いモータ。関節全部で距離の 2 乗の和が一番小さい組。位置が分からなければ減速機と CAD のパスが近いモータ）
        var robot = new RobotGroup { unit = us, probe = probe, joints = new Track[count], kin = probe as Kinematics3D };
        int[] motorOf;
        if (drivePoint.All(d => d != null))
        {
            motorOf = BestAssignment(count, servos.Count, (j, m) => Cost(j, servos[m].path));
        }
        else
        {
            motorOf = new int[count];
            var free = Enumerable.Range(0, servos.Count).ToList();
            for (var j = 0; j < count; j++)
            {
                var rp = jointReducer[j].Value.path;
                var m = free.OrderByDescending(k => CommonPrefix(servos[k].path, rp)).First();
                free.Remove(m);
                motorOf[j] = m;
            }
        }
        for (var j = 0; j < count; j++)
        {
            var red = jointReducer[j].Value;
            var best = servos[motorOf[j]];
            var motor = DriveCatalog.FindMotor(best.code);
            if (motor == null)
            {
                return $"モータ {best.code} の値が表に無い（Datas/MotorSpecs.json に足す）";
            }
            var redSpec = DriveCatalog.FindReducer(red.code, best.code);
            var ratio = ((redSpec != null) && (redSpec.ratio > 0)) ? redSpec.ratio : DriveCatalog.ReducerRatio(red.code);
            if (ratio <= 0)
            {
                return $"減速機 {red.code} の減速比が読めない";
            }
            var rotary = probe.IsRotary(j);
            var t = new Track
            {
                unit = us,
                name = $"{us.name} {probe.JointName(j)}",
                rotary = rotary,
                move = probe.JointPart(j) ?? us.moveObject.transform,
                motorCode = best.code,
                motor = motor,
                ratio = ratio,
                drive = $"減速 1/{ratio:0.##}（{red.code}）",
                feed = "直結",
                reducerCode = red.code,
                reducerRatio = ratio,
                // 選んだ時に 3D で色を付ける部品（この関節のモータと減速機）
                assigned = AssignedText(new List<(string path, DriveCatalog.Kind kind, string code)> { best, red }, path, "ロボットの中"),
                assignedObjs = new[] { best, red }.Where(d => buyObjs.ContainsKey(d.path))
                    .Select(d => (d.kind, buyObjs[d.path])).ToList(),
                robot = robot,
                joint = j,
                // 関節の値は減速機の出力側。モータ 1 rad あたりの出力（回転 rad・直動 m）
                k = rotary ? 1f / ratio : 0.001f / ratio,
            };
            t.cycleFromUnit = (us.actionSetting != null) && (us.actionSetting.cycle > 0);
            t.cycleMs = t.cycleFromUnit ? us.actionSetting.cycle : NoCycleMs;
            ApplyReducer(t);
            robot.joints[j] = t;
        }
        // 動く部分：関節で動く部品の下は部品ごとに分けて数える
        var articulated = new HashSet<Transform>(probe.MovingParts.Where(d => d != null));
        CollectBlobs(us.moveObject.transform, robot.blobs, articulated);
        foreach (var t in robot.joints)
        {
            t.blobs = robot.blobs;
            t.massKg = robot.blobs.Sum(d => d.sign * d.mass);
            tracks.Add(t);
        }
        robot.qWin = Enumerable.Range(0, Window).Select(_ => new float[count]).ToArray();
        robot.pWin = Enumerable.Range(0, Window).Select(_ => new Vector3[robot.blobs.Count]).ToArray();
        robots.Add(robot);
        return null;
    }

    /// <summary>
    /// 関節ごとの原動の位置（ワールド）。回転の関節は、関節を少し回して部品の回転の軸を測り、
    /// 軸の上で部品（腕）の形の中心の高さの点。直動の関節は部品の形の中心。測れなければ null
    /// </summary>
    private static Vector3?[] DrivePoints(IJointProbe probe, int count)
    {
        var ret = new Vector3?[count];
        var articulated = new HashSet<Transform>(probe.MovingParts.Where(d => d != null));
        var q0 = Enumerable.Range(0, count).Select(probe.GetJoint).ToArray();
        try
        {
            for (var j = 0; j < count; j++)
            {
                var part = probe.JointPart(j);
                if (part == null)
                {
                    continue;
                }
                var center = CenterOf(part, articulated);
                if (!probe.IsRotary(j))
                {
                    ret[j] = center;
                    continue;
                }
                probe.PoseJoints(q0);
                var p0 = part.position;
                var r0 = part.rotation;
                var q = (float[])q0.Clone();
                q[j] += 5f;
                probe.PoseJoints(q);
                (part.rotation * Quaternion.Inverse(r0)).ToAngleAxis(out var ang, out var axis);
                if ((Mathf.Abs(ang) < 1e-3f) || (axis.sqrMagnitude < 0.5f))
                {
                    ret[j] = center;
                    continue;
                }
                // 部品は自分の原点まわりに回る（関節の角度は部品の localRotation に入る）ので、原点が軸の上の点
                axis.Normalize();
                ret[j] = p0 + axis * Vector3.Dot(center - p0, axis);
            }
        }
        finally
        {
            probe.PoseJoints(q0);
        }
        return ret;
    }

    /// <summary>
    /// 物の形の中心（ワールド）。stopAt にある物（別に動く部品）の下は除く。形が無ければ原点
    /// </summary>
    private static Vector3 CenterOf(Transform t, HashSet<Transform> stopAt = null)
    {
        var b = new Bounds();
        var has = false;
        foreach (var r in t.GetComponentsInChildren<Renderer>(true))
        {
            if (stopAt != null)
            {
                var other = false;
                for (var p = r.transform; (p != null) && (p != t); p = p.parent)
                {
                    if (stopAt.Contains(p))
                    {
                        other = true;
                        break;
                    }
                }
                if (other)
                {
                    continue;
                }
            }
            var rb = r.bounds;
            if (rb.size == Vector3.zero)
            {
                continue;
            }
            if (has)
            {
                b.Encapsulate(rb);
            }
            else
            {
                b = rb;
                has = true;
            }
        }
        return has ? b.center : t.position;
    }

    /// <summary>
    /// n 個を m 個（n ≦ m）のどれかに 1 対 1 で当てる。費用の和が一番小さい当て方（i 番目に当てる番号の並び）。
    /// 数が少ない（関節の数）ので全部を試す
    /// </summary>
    private static int[] BestAssignment(int n, int m, Func<int, int, float> cost)
    {
        var best = Enumerable.Range(0, n).ToArray();
        var bestCost = float.MaxValue;
        var cur = new int[n];
        var usedM = new bool[m];
        void Go(int i, float sum)
        {
            if (sum >= bestCost)
            {
                return;
            }
            if (i == n)
            {
                bestCost = sum;
                best = (int[])cur.Clone();
                return;
            }
            for (var k = 0; k < m; k++)
            {
                if (usedM[k])
                {
                    continue;
                }
                usedM[k] = true;
                cur[i] = k;
                Go(i + 1, sum + cost(i, k));
                usedM[k] = false;
            }
        }
        Go(0, 0f);
        return best;
    }

    private static int CommonPrefix(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        var i = 0;
        while ((i < n) && (a[i] == b[i]))
        {
            i++;
        }
        return i;
    }

    /// <summary>
    /// 物の元の CAD のパス（組み立てで作った入れ物なら、その下の部品のパス。無ければ null）
    /// </summary>
    private static string DesignPathOf(Transform t)
    {
        if (t == null)
        {
            return null;
        }
        if (GlobalScript.designPaths.TryGetValue(t.gameObject, out var p))
        {
            return p.Replace('\\', '/');
        }
        foreach (Transform c in t)
        {
            if (GlobalScript.designPaths.TryGetValue(c.gameObject, out var cp))
            {
                return cp.Replace('\\', '/');
            }
        }
        return null;
    }

    /// <summary>
    /// ロボット 1 台分を計算する。関節の値を 1 つずつ少し動かして、各かたまりの重心がどれだけ動くか（並進）・
    /// どれだけ回るか（回転）を測り（ヤコビアン）、仮想仕事で関節ごとに要るトルク（または力）を出す。
    ///   Q_j = Σ m (a − g)·∂p/∂q_j ＋ Σ (I α)·∂θ/∂q_j
    /// 平行リンクのように関節と部品の関係が込み入っていても、KMX の組み立て（PoseJoints）どおりに求まる
    /// </summary>
    private void StepRobot(RobotGroup r, float dt, Vector3 g)
    {
        var probe = r.probe;
        var count = probe.JointCount;
        if ((count == 0) || (count != r.joints.Length))
        {
            return;
        }
        var nb = r.blobs.Count;
        var qNow = new float[count];
        for (var j = 0; j < count; j++)
        {
            qNow[j] = probe.GetJoint(j);
        }
        // 窓をずらして今の値を入れる
        var firstQ = r.qWin[0];
        var firstP = r.pWin[0];
        Array.Copy(r.qWin, 1, r.qWin, 0, Window - 1);
        Array.Copy(r.pWin, 1, r.pWin, 0, Window - 1);
        r.qWin[Window - 1] = firstQ;
        r.pWin[Window - 1] = firstP;
        Array.Copy(r.tWin, 1, r.tWin, 0, Window - 1);
        r.tWin[Window - 1] = NowSec();
        for (var j = 0; j < count; j++)
        {
            firstQ[j] = probe.IsRotary(j) ? qNow[j] * Mathf.Deg2Rad : qNow[j] / 1000f;
        }
        for (var b = 0; b < nb; b++)
        {
            firstP[b] = (r.blobs[b].node != null) ? WorldCog(r.blobs[b], cogMap) : Vector3.zero;
        }
        r.samples++;
        if (r.samples < Window)
        {
            return;
        }

        // 関節の速度・加速度と、かたまりの加速度（時刻つきの点に 2 次式を当てはめる）
        if (!FitWeights(r.tWin, fitW1, fitW2))
        {
            return;
        }
        var v = new float[count];
        var a = new float[count];
        for (var i = 0; i < Window; i++)
        {
            for (var j = 0; j < count; j++)
            {
                v[j] += fitW1[i] * r.qWin[i][j];
                a[j] += fitW2[i] * r.qWin[i][j];
            }
        }
        var ab = new Vector3[nb];
        for (var b = 0; b < nb; b++)
        {
            var s = Vector3.zero;
            for (var i = 0; i < Window; i++)
            {
                s += fitW2[i] * r.pWin[i][b];
            }
            ab[b] = s;
        }

        // ヤコビアン（関節を 1 つずつ少し動かして測り、最後に今の値へ戻す）
        var basePos = new Vector3[nb];
        var baseRot = new Quaternion[nb];
        for (var b = 0; b < nb; b++)
        {
            var node = r.blobs[b].node;
            if (node == null)
            {
                continue;
            }
            basePos[b] = WorldCog(r.blobs[b], cogMap);
            baseRot[b] = node.rotation;
        }
        var jp = new Vector3[nb, count];
        var jw = new Vector3[nb, count];
        var qp = (float[])qNow.Clone();
        try
        {
            for (var j = 0; j < count; j++)
            {
                qp[j] = qNow[j] + ProbeStep;
                probe.PoseJoints(qp);
                var dq = probe.IsRotary(j) ? ProbeStep * Mathf.Deg2Rad : ProbeStep / 1000f;
                for (var b = 0; b < nb; b++)
                {
                    var node = r.blobs[b].node;
                    if (node == null)
                    {
                        continue;
                    }
                    jp[b, j] = (WorldCog(r.blobs[b], cogMap) - basePos[b]) / dq;
                    (node.rotation * Quaternion.Inverse(baseRot[b])).ToAngleAxis(out var ang, out var axis);
                    if (ang > 180f)
                    {
                        ang -= 360f;
                    }
                    jw[b, j] = (Mathf.Abs(ang) < 1e-6f) ? Vector3.zero : axis * (ang * Mathf.Deg2Rad / dq);
                }
                qp[j] = qNow[j];
            }
        }
        finally
        {
            probe.PoseJoints(qNow);
        }

        // 関節ごとの仮想仕事
        for (var j = 0; j < count; j++)
        {
            float load = 0, jSum = 0;
            for (var b = 0; b < nb; b++)
            {
                var blob = r.blobs[b];
                if (blob.node == null)
                {
                    continue;
                }
                var alphaB = Vector3.zero;
                for (var k = 0; k < count; k++)
                {
                    alphaB += jw[b, k] * a[k];
                }
                load += blob.sign * (blob.mass * Vector3.Dot(ab[b] - g, jp[b, j]) + Vector3.Dot(InertiaTimes(blob, alphaB, cogMap), jw[b, j]));
                jSum += blob.sign * (blob.mass * jp[b, j].sqrMagnitude + Vector3.Dot(InertiaTimes(blob, jw[b, j], cogMap), jw[b, j]));
            }
            var t = r.joints[j];
            Finish(t, r.qWin[Center][j], v[j], a[j], load, jSum * t.k * t.k, r.tWin);
        }
    }

    /// <summary>重心まわりの慣性（ワールド）× ベクトル [kg·m²]</summary>
    private static Vector3 InertiaTimes(Blob b, Vector3 w, int map)
    {
        var local = MapInv(Quaternion.Inverse(b.node.rotation) * w, map);
        var i = b.inertia;
        var r = new Vector3(
            i[0] * local.x + i[1] * local.y + i[4] * local.z,
            i[1] * local.x + i[2] * local.y + i[3] * local.z,
            i[4] * local.x + i[3] * local.y + i[5] * local.z);
        return b.node.rotation * Map(r, map);
    }
    #endregion

    #region 重心の向き
    /// <summary>CAD 座標 → Unity の部品の座標（向きだけ）</summary>
    private static Vector3 Map(Vector3 v, int map)
    {
        var w = (map >= 4) ? new Vector3(v.x, v.z, v.y) : v;
        switch (map % 4)
        {
            case 1: w.x = -w.x; break;
            case 2: w.y = -w.y; break;
            case 3: w.z = -w.z; break;
        }
        return w;
    }

    /// <summary>Unity の部品の座標 → CAD 座標（Map の逆）</summary>
    private static Vector3 MapInv(Vector3 w, int map)
    {
        switch (map % 4)
        {
            case 1: w.x = -w.x; break;
            case 2: w.y = -w.y; break;
            case 3: w.z = -w.z; break;
        }
        return (map >= 4) ? new Vector3(w.x, w.z, w.y) : w;
    }

    private static Vector3 WorldCog(Blob b, int map)
    {
        var s = Mathf.Abs(b.node.lossyScale.x);
        if (s < 1e-9f)
        {
            s = 1;
        }
        return b.node.TransformPoint(Map(b.cogCad, map) / s);
    }

    /// <summary>重心まわりの、ワールドの軸 k まわりの慣性 [kg·m²]</summary>
    private static float AxisInertia(Blob b, Vector3 k, int map)
    {
        var kc = MapInv(Quaternion.Inverse(b.node.rotation) * k, map);
        var i = b.inertia;
        // [[xx,xy,zx],[xy,yy,yz],[zx,yz,zz]]
        return kc.x * (i[0] * kc.x + i[1] * kc.y + i[4] * kc.z)
             + kc.y * (i[1] * kc.x + i[2] * kc.y + i[3] * kc.z)
             + kc.z * (i[4] * kc.x + i[3] * kc.y + i[5] * kc.z);
    }

    /// <summary>
    /// CAD の重心の座標を Unity の部品の座標へ直す向きを、描画の範囲の中心と比べて決める
    /// （Pixyz の取り込みで軸の反転・入れ替えが入るため。部品ごとの差は中央値でならす）
    /// </summary>
    private void DetectCogMap(List<GameObject> massNodes)
    {
        var errs = Enumerable.Range(0, 8).Select(_ => new List<float>()).ToArray();
        var used = 0;
        foreach (var go in massNodes)
        {
            if (used >= 400)
            {
                break;
            }
            if ((go == null) || !go.activeInHierarchy)
            {
                continue;
            }
            var rs = go.GetComponentsInChildren<Renderer>(false).Where(r => r.enabled).ToList();
            if (rs.Count == 0)
            {
                continue;
            }
            var bounds = rs[0].bounds;
            foreach (var r in rs.Skip(1))
            {
                bounds.Encapsulate(r.bounds);
            }
            var size = bounds.extents.magnitude;
            if (size < 1e-4f)
            {
                continue;
            }
            var b = MakeBlob(go.transform, PropsOf(go), 1);
            if (b.cogCad.sqrMagnitude < 1e-12f)
            {
                continue;
            }
            for (var m = 0; m < 8; m++)
            {
                errs[m].Add((WorldCog(b, m) - bounds.center).magnitude / size);
            }
            used++;
        }
        if (used < 10)
        {
            cogMap = 0;
            cogMapNote = $"判定できる部品が {used} 個しか無いのでそのまま";
            return;
        }
        var med = errs.Select(l => { l.Sort(); return l[l.Count / 2]; }).ToArray();
        cogMap = Array.IndexOf(med, med.Min());
        string Name(int m) => ((m >= 4) ? "YZ入替" : "") + (new[] { "そのまま", "X反転", "Y反転", "Z反転" }[m % 4]);
        cogMapNote = $"{Name(cogMap)}（部品 {used} 個で、描画の中心からのずれの中央値 {med[cogMap]:0.###}。" +
            string.Join(" ", Enumerable.Range(0, 8).Select(m => $"{Name(m)}={med[m]:0.###}")) + "）";
    }
    #endregion

    #region 計算
    private void FixedUpdate()
    {
        if (tracks.Count == 0)
        {
            return;
        }
        var dt = Time.fixedDeltaTime;
        if (dt <= 0)
        {
            return;
        }
        var g = Physics.gravity;
        if (g.sqrMagnitude < 1e-6f)
        {
            g = new Vector3(0, -9.80665f, 0);
        }
        foreach (var t in tracks)
        {
            if ((t.move == null) || (t.robot != null) || t.offline)
            {
                continue;
            }
            try
            {
                Step(t, dt, g);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MotorLoad] {t.name}：{ex.Message}");
                t.move = null;
            }
        }
        foreach (var r in robots)
        {
            if (r.failed || r.offline || (simRoutine != null))
            {
                continue;
            }
            try
            {
                StepRobot(r, dt, g);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MotorLoad] {r.unit.name}（ロボット）：{ex.Message}");
                r.failed = true;
            }
        }
    }

    private void Step(Track t, float dt, Vector3 g)
    {
        // 出力の位置（直動 m・回転 rad）
        float q;
        var parent = t.move.parent;
        if (t.rotary)
        {
            var rel = Quaternion.Inverse(t.rot0) * t.move.localRotation;
            rel.ToAngleAxis(out var ang, out var ax);
            if (ang > 180)
            {
                ang -= 360;
            }
            var signed = (Vector3.Dot(ax, t.axisLocal) >= 0) ? ang : -ang;
            if (t.samples == 0)
            {
                t.prevAngle = signed;
                t.angleSum = signed;
            }
            else
            {
                t.angleSum += Mathf.DeltaAngle(t.prevAngle, signed);
                t.prevAngle = signed;
            }
            q = t.angleSum * Mathf.Deg2Rad;
        }
        else
        {
            var s = (parent != null) ? Mathf.Abs(parent.lossyScale.x) : 1;
            q = Vector3.Dot(t.move.localPosition, t.axisLocal) * s;
        }
        Array.Copy(t.q, 1, t.q, 0, Window - 1);
        Array.Copy(t.p, 1, t.p, 0, Window - 1);
        Array.Copy(t.tw, 1, t.tw, 0, Window - 1);
        t.q[Window - 1] = q;
        t.p[Window - 1] = t.move.position;
        t.tw[Window - 1] = NowSec();
        t.samples++;
        if (t.samples < Window)
        {
            return;
        }
        // 時刻つきの点に 2 次式を当てはめて、真ん中の点の速度・加速度を出す
        // （FixedUpdate はまとめて呼ばれることがあり、点の間隔は一定ではない。一定とみなすと加速度にとげが出る）
        if (!FitWeights(t.tw, fitW1, fitW2))
        {
            return;
        }
        float v = 0, a = 0;
        var av = Vector3.zero;
        for (var i = 0; i < Window; i++)
        {
            v += fitW1[i] * t.q[i];
            a += fitW2[i] * t.q[i];
            av += fitW2[i] * t.p[i];
        }
        q = t.q[Center];

        var axisWorld = ((parent != null) ? parent.TransformDirection(t.axisLocal) : t.axisLocal).normalized;
        float load, jLoad;
        if (t.rotary)
        {
            // 軸まわりの慣性と、重力のトルク（今の姿勢）
            var o = t.move.position;
            float inertia = 0, tg = 0;
            foreach (var b in t.blobs)
            {
                if (b.node == null)
                {
                    continue;
                }
                var r = WorldCog(b, cogMap) - o;
                inertia += b.sign * (b.mass * Vector3.Cross(axisWorld, r).sqrMagnitude + AxisInertia(b, axisWorld, cogMap));
                tg += b.sign * Vector3.Dot(Vector3.Cross(r, b.mass * g), axisWorld);
            }
            load = inertia * a - tg;
            jLoad = inertia * t.k * t.k;
        }
        else
        {
            // 親ごと動く時の加速度も入るよう、ワールドの加速度の軸の向きの成分を使う
            load = t.massKg * Vector3.Dot(av - g, axisWorld);
            jLoad = t.massKg * t.k * t.k;
        }
        Finish(t, q, v, a, load, jLoad, t.tw);
    }

    /// <summary>
    /// 出力側の速度 v・加速度 a（直動 m・回転 rad）と、出力側に要る力 load・モータ軸に換算した負荷の慣性 jLoad から、
    /// モータの回転数・トルク・慣性比を出す。直動ユニット原動計算シート（原動計算）と同じ式：
    /// T = 負荷トルク（load·k。ねじは ÷η、回生は ×η）＋ (J_m＋J_減速機) α_m ＋ 摩擦トルク。
    /// 摩擦トルク = sign(N)·(1−η減速機)·(1/3＋2/3·|N|/N定格)·T定格（止まっている時は 0）
    /// </summary>
    private static void MotorFromLoad(Track t, float v, float a, float load, float jLoad, out float rpm, out float torque, out float jRatio)
    {
        // 何台かで 1 つの軸を回す時は、1 台あたり（負荷・慣性を台数で等分する）
        var share = 1f / Math.Max(1, t.motorCount);
        load *= share;
        jLoad *= share;
        var omega = v / t.k;     // モータ [rad/s]
        var alpha = a / t.k;     // モータ [rad/s²]
        var tLoad = load * t.k;
        if (t.feedEta < 1f)
        {
            tLoad = (tLoad * omega >= 0) ? tLoad / t.feedEta : tLoad * t.feedEta;
        }
        rpm = omega * 60 / (2 * Mathf.PI);
        var friction = 0f;
        if ((Mathf.Abs(rpm) > 0.01f) && (t.reducerEta < 1f) && (t.motor.ratedSpeed > 0))
        {
            friction = Mathf.Sign(rpm) * (1f - t.reducerEta) * (1f / 3f + 2f / 3f * Mathf.Abs(rpm) / t.motor.ratedSpeed) * t.motor.ratedTorque;
        }
        // 回転部（プーリ・ねじの軸。減速機の出力軸と同じ速さ）の慣性をモータ軸へ換算（÷減速比²）。計算シートでは負荷の慣性に入る
        var jRot = (t.ratio > 0) ? t.jRotOut * share / (t.ratio * t.ratio) : 0f;
        // 減速機の慣性（モータ軸換算）もモータが回す。慣性比では負荷の側に数える
        torque = tLoad + jRot * alpha + (t.motor.rotorInertia + t.reducerInertia) * alpha + friction;
        jRatio = (t.motor.rotorInertia > 0) ? (jLoad + jRot + t.reducerInertia) / t.motor.rotorInertia : 0;
    }

    /// <summary>
    /// 減速機の表の値から、慣性・効率・回転数の上限・ピークトルクの許容を決める（計算シートの判定と同じ）
    /// </summary>
    private static void ApplyReducer(Track t)
    {
        t.reducer = (t.reducerCode != null) ? DriveCatalog.FindReducer(t.reducerCode, t.motorCode) : null;
        t.reducerInertia = t.reducer?.inertia ?? 0f;
        t.reducerEta = (t.reducerCode == null) ? 1f : ((t.reducer != null) && (t.reducer.efficiency > 0) ? t.reducer.efficiency : 0.9f);
        t.speedLimit = t.motor.maxSpeed;
        if ((t.reducer != null) && (t.reducer.maxInputSpeed > 0))
        {
            t.speedLimit = Mathf.Min(t.speedLimit, t.reducer.maxInputSpeed);
        }
        var rated = Mathf.Max(t.motor.ratedTorque, 1e-6f);
        t.peakLimitRatio = Mathf.Min(3f, t.motor.maxTorque / rated);
        if ((t.reducer != null) && (t.reducer.maxOutputTorque > 0) && (t.ratio > 0))
        {
            // 減速機の出力の上限は、減速機だけの比で入力側に戻す（ベルトの減速は含めない）
            t.peakLimitRatio = Mathf.Min(t.peakLimitRatio, t.reducer.maxOutputTorque / ((t.reducerRatio > 0) ? t.reducerRatio : t.ratio) / rated);
        }
    }

    #region 動作設定から 1 ms 刻みで 1 サイクル分を作る
    private Coroutine simRoutine;
    /// <summary>1 フレームに使ってよい計算の時間 [ms]（読み込みの後にフレームを分けて計算する）</summary>
    private const double SimBudgetMs = 20;
    /// <summary>速度・加速度を出す差分の幅 [ms]（位置の丸めの影響を小さくするため 1 ms より広く取る）</summary>
    private const int DiffStep = 2;
    private int simDone;
    private int simTotal;

    private static Vector3 Gravity()
    {
        var g = Physics.gravity;
        return (g.sqrMagnitude < 1e-6f) ? new Vector3(0, -9.80665f, 0) : g;
    }

    /// <summary>
    /// 内部動作の軸・時間割で動くロボットを、動作設定から 1 ms 刻みで 1 サイクル分作って計算する。
    /// 動かした時の値を拾うと、処理が重い時に点の間隔が乱れたり動作が欠けたりして値が毎回変わるため
    /// </summary>
    private IEnumerator SimulateAll()
    {
        yield return null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var started = Time.realtimeSinceStartup;
        var singles = tracks.Where(d => (d.robot == null) && ((d.motion != null) || ((d.table != null) && d.table.HasTable))).ToList();
        var robotList = robots.Where(d => (d.kin != null) && d.kin.UsesTimeChartAxes).ToList();
        simTotal = singles.Count + robotList.Count;
        simDone = 0;
        var made = 0;
        // 先に全部の軸の 1 サイクルを作る（子の軸の計算で、載っている親の軸も同じ時刻の位置に動かすため）
        var cycles = new Dictionary<Track, (Vector3[] pos, int n)>();
        foreach (var t in singles)
        {
            if (TryBuildTrackCycle(t, out var cp, out var cn) && (cn > DiffStep * 2))
            {
                cycles[t] = (cp, cn);
            }
        }
        // 軸ごとの計算時間（どこが重いかをログに出す）
        var times = new List<string>();
        foreach (var t in singles)
        {
            var t0 = Time.realtimeSinceStartup;
            if (cycles.TryGetValue(t, out var cyc))
            {
                var pos = cyc.pos;
                var n = cyc.n;
                // 自分を載せて動く親の軸（根元から順）。拡張機構の軸は機構を解かないと姿勢が決まらないので入れない
                var parents = singles.Where(a => (a != t) && (a.exMech == null) && cycles.ContainsKey(a) && (a.move != null) && (t.move != null)
                        && (t.move != a.move) && t.move.IsChildOf(a.move))
                    .OrderBy(a => Depth(a.move)).ToList();
                if ((t.exMech == null) && (parents.Count > 0))
                {
                    yield return SimulateTrackChain(t, pos, n, parents.Select(a => (a, cycles[a].pos, cycles[a].n)).ToList(), sw);
                    made++;
                }
                else if (t.exMech != null)
                {
                    var done = false;
                    yield return SimulateExMech(t, pos, n, sw, ok => done = ok);
                    if (done)
                    {
                        made++;
                    }
                }
                else
                {
                    yield return SimulateTrack(t, pos, n, sw);
                    made++;
                }
                times.Add($"{t.name} {Time.realtimeSinceStartup - t0:0.0}");
            }
            simDone++;
        }
        foreach (var r in robotList)
        {
            var t0 = Time.realtimeSinceStartup;
            yield return SimulateRobot(r, sw);
            if (r.offline)
            {
                made++;
            }
            times.Add($"{r.unit?.name} {Time.realtimeSinceStartup - t0:0.0}");
            simDone++;
        }
        Debug.Log($"[MotorLoad] 動作設定から 1 ms 刻みで 1 サイクル分を作りました：{made} 個（{Time.realtimeSinceStartup - started:0.0} 秒。軸ごと {string.Join("・", times)} 秒）。残りの軸は動かした時の値を使います");
        shownGraphTrack = null;
        simRoutine = null;
    }

    /// <summary>
    /// 1 サイクル分の動作オブジェクトのローカルの位置（直動）か角度（回転）を 1 ms 刻みで作る。
    /// 時間設定の軸は動作設定から、動作テーブルの軸はテーブルの補間から（実際の動きは変えない）
    /// </summary>
    private static bool TryBuildTrackCycle(Track t, out Vector3[] pos, out int n)
    {
        if (t.motion != null)
        {
            // 拡張機構のモード変更の軸は、出力側の値（機構に渡す値）で作る
            return t.motion.TryBuildCycle(out pos, out n, t.exMech != null);
        }
        pos = null;
        n = 0;
        if ((t.table == null) || !t.table.HasTable)
        {
            return false;
        }
        n = t.table.TableCycle;
        pos = new Vector3[n];
        var idx = -1;
        for (var k = 0; k < n; k++)
        {
            pos[k] = t.table.LocalAt(k, ref idx);
        }
        // テーブルは点（R0230 で約 14 ms ごと）の間を直線でつなぐので、そのまま微分すると加速度が点ごとのとげになる。
        // 点の間隔の幅の移動平均を 2 回かけて、なめらかな曲線（3 次の B スプライン相当）にしてから使う
        var w = t.table.TableStepMs;
        if ((w > 1) && (w * 2 < n))
        {
            pos = BoxSmooth(BoxSmooth(pos, w), w);
        }
        return true;
    }

    /// <summary>1 サイクルを輪としてつないだ、幅 w [ms] の移動平均</summary>
    private static Vector3[] BoxSmooth(Vector3[] src, int w)
    {
        var n = src.Length;
        var dst = new Vector3[n];
        var half = w / 2;
        // 足し続けると丸めの誤差がたまり、2 回微分で目立つので double で足す
        double sx = 0, sy = 0, sz = 0;
        for (var k = -half; k < w - half; k++)
        {
            var p = src[((k % n) + n) % n];
            sx += p.x;
            sy += p.y;
            sz += p.z;
        }
        for (var i = 0; i < n; i++)
        {
            dst[i] = new Vector3((float)(sx / w), (float)(sy / w), (float)(sz / w));
            var add = src[(i + w - half) % n];
            var sub = src[((i - half) % n + n) % n];
            sx += add.x - sub.x;
            sy += add.y - sub.y;
            sz += add.z - sub.z;
        }
        return dst;
    }

    #region 拡張機構
    /// <summary>拡張機構で動く物の一番上（動作部と、拡張機構の入れ物。ほかの中にある物は除く）</summary>
    private static List<Transform> ExMechRoots(UnitSetting us, Transform move)
    {
        var roots = new List<Transform> { move };
        var exObj = (us.unitObject != null) ? us.unitObject.transform.Find(us.name + "(ExMech)") : null;
        if (exObj != null)
        {
            roots.Add(exObj);
        }
        return roots.Where(r => !roots.Exists(o => (o != r) && r.IsChildOf(o))).ToList();
    }

    /// <summary>拡張機構の設定にある部品（機構が 1 つずつ動かす物。質量は部品ごとに数える）</summary>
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

    /// <summary>
    /// 拡張機構の軸。1 ms ごとに動作設定の値を機構に当てて解き、前後（±DiffStep ms）の姿勢の差から部品の加速度、
    /// 主軸を少し動かした時の部品の動きからヤコビアンを測り、仮想仕事で主軸に要るトルク（直動は力）を出す（ロボットと同じ）。
    ///   Q = Σ m (a − g)·∂p/∂q ＋ Σ (I α)·∂θ/∂q
    /// モード変更の軸は動作設定の値が出力側なので、出力を少し動かして主軸の動きとの比で測る。
    /// 機構が解けない（設定不備）時は done＝false で、動かした時の値を使う
    /// </summary>
    private IEnumerator SimulateExMech(Track t, Vector3[] pos, int n, System.Diagnostics.Stopwatch sw, Action<bool> done)
    {
        var ex = t.exMech;
        var motion = t.motion;
        var info = ex.MechInfo;
        if ((info == null) || (t.exRoots == null) || (t.blobs.Count == 0))
        {
            done(false);
            yield break;
        }
        var modeChange = motion.IsExModeChange;
        // モード変更：出力側の値の動く向き（1 サイクルで一番離れる 2 点の向き）と、少し動かす量
        var outDir = Vector3.zero;
        if (modeChange)
        {
            var far = pos.OrderByDescending(p => (p - pos[0]).sqrMagnitude).First();
            if ((far - pos[0]).sqrMagnitude < 1e-12f)
            {
                done(false);
                yield break;
            }
            outDir = (far - pos[0]).normalized;
        }
        // 出力側は、主軸が回転なら直動（m）、主軸が直動なら回転（度）
        var outStep = modeChange ? (t.rotary ? ProbeStep / 1000f : ProbeStep) : 0f;

        // 元に戻すため、機構が動かす物の今の姿勢を取っておく
        var saved = new List<(Transform tr, Vector3 p, Quaternion r)>();
        // 機構が覚えている値（四節リンクの前回の解など）。戻さないと次に本当に動かした時に反対側の解を選んで腕が裏返る
        ExMechState state = null;
        void Save()
        {
            saved.Clear();
            var seen = new HashSet<Transform>();
            foreach (var r in t.exRoots.Concat(ExMechState.MovedRoots(info)))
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
            var dt = ex.DriveTransform;
            if ((dt != null) && seen.Add(dt))
            {
                saved.Add((dt, dt.localPosition, dt.localRotation));
            }
            state = ExMechState.Capture(ex);
        }
        void Restore()
        {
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
        void Drive(Vector3 p)
        {
            if (modeChange)
            {
                ex.SetExTarget(p);
            }
            else
            {
                motion.PoseAt(p);
            }
            ex.RenewNow();
        }
        // 主軸の値（回転 度・直動 mm）を、rad・m に
        double ToSi(float d) => t.rotary ? d * Mathf.Deg2Rad : d / 1000.0;
        // 本物の姿勢から計算の姿勢へ大きく飛ばす時は、2°（直動 2mm）ずつ機構を解いてたどる。
        // 四節リンクは前回の解に近い方を選ぶので、一気に飛ばすと計算の中で腕が反対側の解に裏返り、部品の動きが大きく測られる
        var mainAxis = ex.MainAxisVector;
        var mainComp = (mainAxis.x != 0f) ? 0 : (mainAxis.y != 0f) ? 1 : 2;
        void WalkTo(Vector3 p)
        {
            if (modeChange)
            {
                return;
            }
            var target = t.rotary ? p[mainComp] : p[mainComp] * 1000f;
            var cur = ex.ReadMainValue();
            var diff = t.rotary ? Mathf.DeltaAngle(cur, target) : target - cur;
            var steps = Mathf.Min(360, Mathf.CeilToInt(Mathf.Abs(diff) / 2f));
            for (var k = 1; k < steps; k++)
            {
                var v = cur + diff * k / steps;
                var q = p;
                q[mainComp] = t.rotary ? v : v / 1000f;
                motion.PoseAt(q);
                ex.RenewNow();
            }
        }
        // 一番大きいトルクの点の中身（ログ用）
        var peakI = -1;
        var peakJ = 0f;
        var peakQ = 0f;
        string peakBlob = null;

        var nb = t.blobs.Count;
        var g = Gravity();
        var h = DiffStep / 1000.0;
        var rpm = new float[n];
        var torque = new float[n];
        var jr = new float[n];
        var posOut = new float[n];
        var pPlus = new Vector3[nb];
        var pMinus = new Vector3[nb];
        var p0 = new Vector3[nb];
        var rot0 = new Quaternion[nb];
        var jp = new Vector3[nb];
        var jw = new Vector3[nb];
        void Read(Vector3[] dst)
        {
            for (var b = 0; b < nb; b++)
            {
                dst[b] = (t.blobs[b].node != null) ? WorldCog(t.blobs[b], cogMap) : Vector3.zero;
            }
        }
        var singular = 0;
        Save();
        WalkTo(pos[DiffStep % n]);
        try
        {
            for (var i = 0; i < n; i++)
            {
                Drive(pos[(i + DiffStep) % n]);
                Read(pPlus);
                var qPlus = ex.ReadMainValue();
                Drive(pos[(i - DiffStep + n) % n]);
                Read(pMinus);
                var qMinus = ex.ReadMainValue();
                Drive(pos[i]);
                Read(p0);
                var q0 = ex.ReadMainValue();
                posOut[i] = q0;
                for (var b = 0; b < nb; b++)
                {
                    rot0[b] = (t.blobs[b].node != null) ? t.blobs[b].node.rotation : Quaternion.identity;
                }
                // ヤコビアン：主軸（モード変更は出力側）を少し動かし、主軸の動きあたりの部品の動きを測る
                if (modeChange)
                {
                    Drive(pos[i] + outDir * outStep);
                }
                else
                {
                    ex.WriteMainValue(q0 + ProbeStep);
                    ex.RenewNow();
                }
                double MainMove() => ToSi(t.rotary ? Mathf.DeltaAngle(q0, ex.ReadMainValue()) : ex.ReadMainValue() - q0);
                bool Moved(double d) => Math.Abs(d) > (t.rotary ? 1e-5 : 1e-7);
                var dq = MainMove();
                if (modeChange && !Moved(dq))
                {
                    // ストロークの端で外へ動かせない時は、内へ動かして測る
                    Drive(pos[i] - outDir * outStep);
                    dq = MainMove();
                }
                var valid = Moved(dq);
                for (var b = 0; b < nb; b++)
                {
                    var node = t.blobs[b].node;
                    if (!valid || (node == null))
                    {
                        jp[b] = Vector3.zero;
                        jw[b] = Vector3.zero;
                        continue;
                    }
                    jp[b] = (WorldCog(t.blobs[b], cogMap) - p0[b]) / (float)dq;
                    (node.rotation * Quaternion.Inverse(rot0[b])).ToAngleAxis(out var ang, out var axis);
                    if (ang > 180f)
                    {
                        ang -= 360f;
                    }
                    jw[b] = (Mathf.Abs(ang) < 1e-6f) ? Vector3.zero : axis * (float)(ang * Mathf.Deg2Rad / dq);
                }
                if (!valid)
                {
                    // 死点（出力を動かしても主軸が動かない）：この点は主軸の負荷 0 とみなす
                    singular++;
                }
                Drive(pos[i]);
                // 主軸の速度・加速度（rad・m）
                var d1 = ToSi(t.rotary ? Mathf.DeltaAngle(qMinus, qPlus) : qPlus - qMinus);
                var d2 = ToSi(t.rotary ? Mathf.DeltaAngle(q0, qPlus) - Mathf.DeltaAngle(qMinus, q0) : qPlus - 2 * q0 + qMinus);
                var v = (float)(d1 / (2 * h));
                var a = (float)(d2 / (h * h));
                float load = 0, jSum = 0;
                for (var b = 0; b < nb; b++)
                {
                    var blob = t.blobs[b];
                    if (blob.node == null)
                    {
                        continue;
                    }
                    var ab = (pPlus[b] - 2 * p0[b] + pMinus[b]) / (float)(h * h);
                    load += blob.sign * (blob.mass * Vector3.Dot(ab - g, jp[b]) + Vector3.Dot(InertiaTimes(blob, jw[b] * a, cogMap), jw[b]));
                    jSum += blob.sign * (blob.mass * jp[b].sqrMagnitude + Vector3.Dot(InertiaTimes(blob, jw[b], cogMap), jw[b]));
                }
                MotorFromLoad(t, v, a, load, jSum * t.k * t.k, out rpm[i], out torque[i], out jr[i]);
                if ((peakI < 0) || (Mathf.Abs(torque[i]) > Mathf.Abs(torque[peakI])))
                {
                    peakI = i;
                    peakJ = jSum;
                    peakQ = q0;
                    var bigB = -1;
                    for (var b = 0; b < nb; b++)
                    {
                        if ((t.blobs[b].node != null) && ((bigB < 0) || (jp[b].sqrMagnitude > jp[bigB].sqrMagnitude)))
                        {
                            bigB = b;
                        }
                    }
                    peakBlob = (bigB >= 0) ? $"{t.blobs[bigB].node.name}（{t.blobs[bigB].mass:0.###}kg・主軸 1 rad で {jp[bigB].magnitude * 1000f:0.#}mm 動く）" : "—";
                }
                if (sw.Elapsed.TotalMilliseconds > SimBudgetMs)
                {
                    Restore();
                    yield return null;
                    sw.Restart();
                    // 待っている間に動いた姿勢を、戻す姿勢として取り直し、次の点までたどる
                    Save();
                    WalkTo(pos[(i + 1 + DiffStep) % n]);
                }
            }
        }
        finally
        {
            Restore();
            if (!modeChange)
            {
                motion.RestorePose();
            }
            ex.RenewNow();
        }
        if (singular > 0)
        {
            Debug.Log($"[MotorLoad] {t.unit.mechId} {t.name}（拡張機構）：死点に近く、主軸の負荷を測れなかった点が {singular} 点（0 として計算）");
        }
        if (peakI >= 0)
        {
            Debug.Log($"[MotorLoad] {t.unit.mechId} {t.name}（拡張機構）：一番大きいトルク {torque[peakI]:0.###} N·m は {peakI} ms（主軸 {peakQ:0.##}{(t.rotary ? "°" : "mm")}）。" +
                $"出力側の慣性 {peakJ:0.####} kg·m²{(t.rotary ? "" : "（直動は kg）")}・一番動く部品 {peakBlob}");
        }
        t.SetCycle(rpm, torque, jr, posOut);
        done(true);
    }
    #endregion

    /// <summary>作った位置を見た目に仮に当てる（回転の軸で、その姿勢の慣性・重力を測るため）</summary>
    private static void PoseTrack(Track t, Vector3 p)
    {
        if (t.motion != null)
        {
            t.motion.PoseAt(p);
            return;
        }
        var tr = t.table?.MovingTransform;
        if (tr == null)
        {
            return;
        }
        if (t.table.isRotate)
        {
            tr.localEulerAngles = p;
        }
        else
        {
            tr.localPosition = p;
        }
    }

    /// <summary>仮に当てた位置を元に戻す（動作テーブルの軸は、当てる前に取っておいた位置へ）</summary>
    private static void RestoreTrack(Track t, Vector3 savedPos, Quaternion savedRot)
    {
        if (t.motion != null)
        {
            t.motion.RestorePose();
            return;
        }
        var tr = t.table?.MovingTransform;
        if (tr != null)
        {
            tr.localPosition = savedPos;
            tr.localRotation = savedRot;
        }
    }

    /// <summary>階層の深さ（根元が 0）</summary>
    private static int Depth(Transform t)
    {
        var d = 0;
        for (var p = t.parent; p != null; p = p.parent)
        {
            d++;
        }
        return d;
    }

    /// <summary>
    /// 親の軸に載って動く軸。1 ms ごとに、親の軸と自分を同じ時刻の位置に動かして、動く部分の重心のワールドの加速度を出す
    /// （親が加減速した時に、自分の動く部分が振られる力も入る）。出力側の力（トルク）は仮想仕事で出す：
    ///   直動 F = Σ m (a − g)·軸、回転 T = Σ m (a − g)·(軸 × r) ＋ Σ (I α)·軸
    /// 親の軸が無ければ SimulateTrack と同じ値になる
    /// </summary>
    private IEnumerator SimulateTrackChain(Track t, Vector3[] pos, int n, List<(Track tr, Vector3[] pos, int n)> parents, System.Diagnostics.Stopwatch sw)
    {
        var all = new List<(Track tr, Vector3[] pos, int n)>(parents) { (t, pos, n) };
        // 動作テーブルの軸は、戻す位置を取っておく（内部動作の軸は RestorePose で戻る）
        var saved = new List<(Transform tr, Vector3 p, Quaternion r)>();
        void Save()
        {
            saved.Clear();
            foreach (var x in all)
            {
                var tr = (x.tr.motion == null) ? x.tr.table?.MovingTransform : null;
                if (tr != null)
                {
                    saved.Add((tr, tr.localPosition, tr.localRotation));
                }
            }
        }
        void Restore()
        {
            foreach (var x in all)
            {
                x.tr.motion?.RestorePose();
            }
            foreach (var (tr, p, r) in saved)
            {
                if (tr != null)
                {
                    tr.localPosition = p;
                    tr.localRotation = r;
                }
            }
        }
        void PoseAll(int k)
        {
            foreach (var x in all)
            {
                PoseTrack(x.tr, x.pos[((k % x.n) + x.n) % x.n]);
            }
        }
        var parent = t.move.parent;
        var scale = (parent != null) ? Mathf.Abs(parent.lossyScale.x) : 1f;
        var nb = t.blobs.Count;
        var g = Gravity();
        var h = DiffStep / 1000.0;
        var rpm = new float[n];
        var torque = new float[n];
        var jr = new float[n];
        var posOut = new float[n];
        var pPlus = new Vector3[nb];
        var pMinus = new Vector3[nb];
        var p0 = new Vector3[nb];
        void Read(Vector3[] dst)
        {
            for (var b = 0; b < nb; b++)
            {
                dst[b] = (t.blobs[b].node != null) ? WorldCog(t.blobs[b], cogMap) : Vector3.zero;
            }
        }
        double Q(int i) => Vector3.Dot(pos[((i % n) + n) % n], t.axisLocal) * (t.rotary ? 1.0 : scale);
        Save();
        try
        {
            for (var i = 0; i < n; i++)
            {
                PoseAll(i + DiffStep);
                Read(pPlus);
                PoseAll(i - DiffStep);
                Read(pMinus);
                PoseAll(i);
                Read(p0);
                var axisWorld = ((parent != null) ? parent.TransformDirection(t.axisLocal) : t.axisLocal).normalized;
                var pivot = t.move.position;
                // 自分の軸の速度・加速度（出力側 rad・m）
                var cur = Q(i);
                var prev = Q(i - DiffStep);
                var next = Q(i + DiffStep);
                posOut[i] = (float)(t.rotary ? cur : cur * 1000.0);
                double d1, d2;
                if (t.rotary)
                {
                    d1 = Mathf.DeltaAngle((float)prev, (float)next) * Mathf.Deg2Rad;
                    d2 = (Mathf.DeltaAngle((float)cur, (float)next) - Mathf.DeltaAngle((float)prev, (float)cur)) * Mathf.Deg2Rad;
                }
                else
                {
                    d1 = next - prev;
                    d2 = next - 2 * cur + prev;
                }
                var v = (float)(d1 / (2 * h));
                var a = (float)(d2 / (h * h));
                float load = 0, jSum = 0;
                for (var b = 0; b < nb; b++)
                {
                    var blob = t.blobs[b];
                    if (blob.node == null)
                    {
                        continue;
                    }
                    var ab = (pPlus[b] - 2 * p0[b] + pMinus[b]) / (float)(h * h);
                    if (t.rotary)
                    {
                        var jp = Vector3.Cross(axisWorld, p0[b] - pivot);
                        load += blob.sign * (blob.mass * Vector3.Dot(ab - g, jp) + Vector3.Dot(InertiaTimes(blob, axisWorld * a, cogMap), axisWorld));
                        jSum += blob.sign * (blob.mass * jp.sqrMagnitude + Vector3.Dot(InertiaTimes(blob, axisWorld, cogMap), axisWorld));
                    }
                    else
                    {
                        load += blob.sign * blob.mass * Vector3.Dot(ab - g, axisWorld);
                        jSum += blob.sign * blob.mass;
                    }
                }
                MotorFromLoad(t, v, a, load, jSum * t.k * t.k, out rpm[i], out torque[i], out jr[i]);
                if (sw.Elapsed.TotalMilliseconds > SimBudgetMs)
                {
                    Restore();
                    yield return null;
                    sw.Restart();
                    Save();
                }
            }
        }
        finally
        {
            Restore();
        }
        t.SetCycle(rpm, torque, jr, posOut);
    }

    /// <summary>1 本の軸（直動・回転）</summary>
    /// <summary>
    /// 1 本で動く軸の 1 サイクル。直動は数式だけ、回転は軸まわりに回すだけなので、慣性は一定・重力のトルクは回転の式で出せる。
    /// 最初に 1 点だけ実際に回して式と合うか確かめ（ほかの向きにも傾いている軸などは合わない）、合えば別スレッドで一気に計算する。
    /// 合わない軸は、部品を 1 ms ごとに実際に動かす SimulateTrackPosed で計算する
    /// </summary>
    private IEnumerator SimulateTrack(Track t, Vector3[] pos, int n, System.Diagnostics.Stopwatch sw)
    {
        var parent = t.move.parent;
        var scale = (parent != null) ? Mathf.Abs(parent.lossyScale.x) : 1f;
        var q = new double[n];
        for (var i = 0; i < n; i++)
        {
            q[i] = Vector3.Dot(pos[i], t.axisLocal) * (t.rotary ? 1.0 : scale);
        }
        var axisWorld = ((parent != null) ? parent.TransformDirection(t.axisLocal) : t.axisLocal).normalized;
        var g = Gravity();
        // 回転：基準の姿勢（pos[0]）で、各かたまりの重心の位置（回転の中心から）と軸まわりの慣性を取る
        var r0 = new List<(Vector3 r, float mass, float sign)>();
        var inertia = 0f;
        if (t.rotary)
        {
            var poseTr = (t.motion == null) ? t.table?.MovingTransform : null;
            var savedPos = (poseTr != null) ? poseTr.localPosition : Vector3.zero;
            var savedRot = (poseTr != null) ? poseTr.localRotation : Quaternion.identity;
            var ok = true;
            try
            {
                PoseTrack(t, pos[0]);
                var o0 = t.move.position;
                foreach (var b in t.blobs)
                {
                    if (b.node == null)
                    {
                        continue;
                    }
                    var r = WorldCog(b, cogMap) - o0;
                    r0.Add((r, b.mass, b.sign));
                    inertia += b.sign * (b.mass * Vector3.Cross(axisWorld, r).sqrMagnitude + AxisInertia(b, axisWorld, cogMap));
                }
                // 式が合うか：基準から一番回った点で、実際の重心と式で回した重心を比べる
                var far = 0;
                var farAng = 0f;
                for (var i = 0; i < n; i++)
                {
                    var d = Mathf.Abs(Mathf.DeltaAngle((float)q[0], (float)q[i]));
                    if (d > farAng)
                    {
                        farAng = d;
                        far = i;
                    }
                }
                if (farAng > 0.01f)
                {
                    PoseTrack(t, pos[far]);
                    var rot = Quaternion.AngleAxis(Mathf.DeltaAngle((float)q[0], (float)q[far]), axisWorld);
                    if ((t.move.position - o0).magnitude > 1e-4f)
                    {
                        ok = false;
                    }
                    var k = 0;
                    foreach (var b in t.blobs)
                    {
                        if ((b.node == null) || !ok)
                        {
                            continue;
                        }
                        var actual = WorldCog(b, cogMap) - o0;
                        if ((actual - rot * r0[k].r).magnitude > 1e-4f + 1e-3f * r0[k].r.magnitude)
                        {
                            ok = false;
                        }
                        k++;
                    }
                }
            }
            finally
            {
                RestoreTrack(t, savedPos, savedRot);
            }
            if (!ok)
            {
                yield return SimulateTrackPosed(t, pos, n, sw);
                yield break;
            }
        }
        var rpm = new float[n];
        var torque = new float[n];
        var jr = new float[n];
        var posOut = new float[n];
        var h = DiffStep / 1000.0;
        var q0 = (float)q[0];
        void Compute()
        {
            for (var i = 0; i < n; i++)
            {
                posOut[i] = (float)(t.rotary ? q[i] : q[i] * 1000.0);
                var prev = q[(i - DiffStep + n) % n];
                var cur = q[i];
                var next = q[(i + DiffStep) % n];
                double d1, d2;
                if (t.rotary)
                {
                    d1 = Mathf.DeltaAngle((float)prev, (float)next) * Mathf.Deg2Rad;
                    d2 = (Mathf.DeltaAngle((float)cur, (float)next) - Mathf.DeltaAngle((float)prev, (float)cur)) * Mathf.Deg2Rad;
                }
                else
                {
                    d1 = next - prev;
                    d2 = next - 2 * cur + prev;
                }
                var v = (float)(d1 / (2 * h));
                var a = (float)(d2 / (h * h));
                float load, jLoad;
                if (t.rotary)
                {
                    // 軸まわりに回すだけなので、慣性は一定。重力のトルクは基準からの回転で重心を回して出す
                    var rot = Quaternion.AngleAxis(Mathf.DeltaAngle(q0, (float)cur), axisWorld);
                    float tg = 0;
                    foreach (var (r, mass, sign) in r0)
                    {
                        tg += sign * Vector3.Dot(Vector3.Cross(rot * r, mass * g), axisWorld);
                    }
                    load = inertia * a - tg;
                    jLoad = inertia * t.k * t.k;
                }
                else
                {
                    load = t.massKg * (a - Vector3.Dot(g, axisWorld));
                    jLoad = t.massKg * t.k * t.k;
                }
                MotorFromLoad(t, v, a, load, jLoad, out rpm[i], out torque[i], out jr[i]);
            }
        }
        var task = System.Threading.Tasks.Task.Run(Compute);
        while (!task.IsCompleted)
        {
            yield return null;
        }
        if (task.IsFaulted)
        {
            Debug.LogException(task.Exception?.GetBaseException());
            yield break;
        }
        sw.Restart();
        t.SetCycle(rpm, torque, jr, posOut);
    }

    /// <summary>
    /// 1 本で動く軸の 1 サイクルを、部品を 1 ms ごとに実際に動かして計算する（式で回せない回転の軸用）
    /// </summary>
    private IEnumerator SimulateTrackPosed(Track t, Vector3[] pos, int n, System.Diagnostics.Stopwatch sw)
    {
        var poseTr = (t.motion == null) ? t.table?.MovingTransform : null;
        var savedPos = (poseTr != null) ? poseTr.localPosition : Vector3.zero;
        var savedRot = (poseTr != null) ? poseTr.localRotation : Quaternion.identity;
        var parent = t.move.parent;
        var scale = (parent != null) ? Mathf.Abs(parent.lossyScale.x) : 1f;
        var q = new double[n];
        for (var i = 0; i < n; i++)
        {
            q[i] = Vector3.Dot(pos[i], t.axisLocal) * (t.rotary ? 1.0 : scale);
        }
        var axisWorld = ((parent != null) ? parent.TransformDirection(t.axisLocal) : t.axisLocal).normalized;
        var g = Gravity();
        var rpm = new float[n];
        var torque = new float[n];
        var jr = new float[n];
        var posOut = new float[n];
        var h = DiffStep / 1000.0;
        for (var i = 0; i < n; i++)
        {
            posOut[i] = (float)(t.rotary ? q[i] : q[i] * 1000.0);
            var prev = q[(i - DiffStep + n) % n];
            var cur = q[i];
            var next = q[(i + DiffStep) % n];
            double d1, d2;
            if (t.rotary)
            {
                d1 = Mathf.DeltaAngle((float)prev, (float)next) * Mathf.Deg2Rad;
                d2 = (Mathf.DeltaAngle((float)cur, (float)next) - Mathf.DeltaAngle((float)prev, (float)cur)) * Mathf.Deg2Rad;
            }
            else
            {
                d1 = next - prev;
                d2 = next - 2 * cur + prev;
            }
            var v = (float)(d1 / (2 * h));
            var a = (float)(d2 / (h * h));
            float load, jLoad;
            if (t.rotary)
            {
                // その姿勢での軸まわりの慣性と重力のトルク
                PoseTrack(t, pos[i]);
                var o = t.move.position;
                float inertia = 0, tg = 0;
                foreach (var b in t.blobs)
                {
                    if (b.node == null)
                    {
                        continue;
                    }
                    var r = WorldCog(b, cogMap) - o;
                    inertia += b.sign * (b.mass * Vector3.Cross(axisWorld, r).sqrMagnitude + AxisInertia(b, axisWorld, cogMap));
                    tg += b.sign * Vector3.Dot(Vector3.Cross(r, b.mass * g), axisWorld);
                }
                load = inertia * a - tg;
                jLoad = inertia * t.k * t.k;
            }
            else
            {
                load = t.massKg * (a - Vector3.Dot(g, axisWorld));
                jLoad = t.massKg * t.k * t.k;
            }
            MotorFromLoad(t, v, a, load, jLoad, out rpm[i], out torque[i], out jr[i]);
            if (sw.Elapsed.TotalMilliseconds > SimBudgetMs)
            {
                if (t.rotary)
                {
                    RestoreTrack(t, savedPos, savedRot);
                }
                yield return null;
                sw.Restart();
                // 待っている間にテーブルが動かした位置を、戻す位置として取り直す
                if (poseTr != null)
                {
                    savedPos = poseTr.localPosition;
                    savedRot = poseTr.localRotation;
                }
            }
        }
        if (t.rotary)
        {
            RestoreTrack(t, savedPos, savedRot);
        }
        t.SetCycle(rpm, torque, jr, posOut);
    }

    /// <summary>
    /// 時間割の軸（X・Y・Z）から目標を受けるロボット。1 ms ごとに目標を当てて関節を決め、
    /// 前後（±DiffStep ms）の姿勢との差から部品の加速度、関節を少し動かしてヤコビアンを測り、仮想仕事で関節のトルクを出す
    /// </summary>
    private IEnumerator SimulateRobot(RobotGroup r, System.Diagnostics.Stopwatch sw)
    {
        var kin = r.kin;
        var probe = r.probe;
        var axes = kin.TimeChartAxes;
        var keep = kin.CurrentTarget;
        var axisPos = new Vector3[3][];
        var axisCyc = new int[3];
        var n = 0;
        for (var k = 0; k < 3; k++)
        {
            if ((axes[k] != null) && axes[k].TryBuildCycle(out axisPos[k], out axisCyc[k]))
            {
                n = Math.Max(n, axisCyc[k]);
            }
            else
            {
                axisPos[k] = null;
            }
        }
        var count = probe.JointCount;
        if ((n <= DiffStep * 2) || (count == 0) || (count != r.joints.Length))
        {
            yield break;
        }
        Vector3 TargetAt(int i)
        {
            i = ((i % n) + n) % n;
            float V(int k, float fallback) => (axisPos[k] != null) ? axes[k].ValueOf(axisPos[k][i % axisCyc[k]]) * 1000f : fallback;
            return new Vector3(V(0, keep.x), V(1, keep.y), V(2, keep.z));
        }
        var nb = r.blobs.Count;
        var g = Gravity();
        var h = DiffStep / 1000.0;
        var rpm = new float[count][];
        var torque = new float[count][];
        var jr = new float[count][];
        var posOut = new float[count][];
        for (var j = 0; j < count; j++)
        {
            rpm[j] = new float[n];
            torque[j] = new float[n];
            jr[j] = new float[n];
            posOut[j] = new float[n];
        }
        var pPlus = new Vector3[nb];
        var pMinus = new Vector3[nb];
        var p0 = new Vector3[nb];
        var rot0 = new Quaternion[nb];
        var qPlus = new float[count];
        var qMinus = new float[count];
        var q0 = new float[count];
        var jp = new Vector3[nb, count];
        var jw = new Vector3[nb, count];
        var ab = new Vector3[nb];
        void Read(Vector3[] pos, float[] qv)
        {
            for (var b = 0; b < nb; b++)
            {
                pos[b] = (r.blobs[b].node != null) ? WorldCog(r.blobs[b], cogMap) : Vector3.zero;
            }
            for (var j = 0; j < count; j++)
            {
                qv[j] = probe.GetJoint(j);
            }
        }
        try
        {
            for (var i = 0; i < n; i++)
            {
                kin.setTarget(TargetAt(i + DiffStep));
                Read(pPlus, qPlus);
                kin.setTarget(TargetAt(i - DiffStep));
                Read(pMinus, qMinus);
                kin.setTarget(TargetAt(i));
                Read(p0, q0);
                for (var j = 0; j < count; j++)
                {
                    posOut[j][i] = q0[j];
                }
                for (var b = 0; b < nb; b++)
                {
                    rot0[b] = (r.blobs[b].node != null) ? r.blobs[b].node.rotation : Quaternion.identity;
                    ab[b] = (pPlus[b] - 2 * p0[b] + pMinus[b]) / (float)(h * h);
                }
                // ヤコビアン（関節を 1 つずつ少し動かして測り、今の姿勢へ戻す）
                var qp = (float[])q0.Clone();
                for (var j = 0; j < count; j++)
                {
                    qp[j] = q0[j] + ProbeStep;
                    probe.PoseJoints(qp);
                    var dq = probe.IsRotary(j) ? ProbeStep * Mathf.Deg2Rad : ProbeStep / 1000f;
                    for (var b = 0; b < nb; b++)
                    {
                        var node = r.blobs[b].node;
                        if (node == null)
                        {
                            continue;
                        }
                        jp[b, j] = (WorldCog(r.blobs[b], cogMap) - p0[b]) / dq;
                        (node.rotation * Quaternion.Inverse(rot0[b])).ToAngleAxis(out var ang, out var axis);
                        if (ang > 180f)
                        {
                            ang -= 360f;
                        }
                        jw[b, j] = (Mathf.Abs(ang) < 1e-6f) ? Vector3.zero : axis * (ang * Mathf.Deg2Rad / dq);
                    }
                    qp[j] = q0[j];
                }
                probe.PoseJoints(q0);
                // 関節の速度・加速度（出力側 rad・m）
                var v = new float[count];
                var a = new float[count];
                for (var j = 0; j < count; j++)
                {
                    double d1, d2;
                    if (probe.IsRotary(j))
                    {
                        d1 = Mathf.DeltaAngle(qMinus[j], qPlus[j]) * Mathf.Deg2Rad;
                        d2 = (Mathf.DeltaAngle(q0[j], qPlus[j]) - Mathf.DeltaAngle(qMinus[j], q0[j])) * Mathf.Deg2Rad;
                    }
                    else
                    {
                        d1 = (qPlus[j] - qMinus[j]) / 1000.0;
                        d2 = (qPlus[j] - 2.0 * q0[j] + qMinus[j]) / 1000.0;
                    }
                    v[j] = (float)(d1 / (2 * h));
                    a[j] = (float)(d2 / (h * h));
                }
                for (var j = 0; j < count; j++)
                {
                    float load = 0, jSum = 0;
                    for (var b = 0; b < nb; b++)
                    {
                        var blob = r.blobs[b];
                        if (blob.node == null)
                        {
                            continue;
                        }
                        var alphaB = Vector3.zero;
                        for (var k = 0; k < count; k++)
                        {
                            alphaB += jw[b, k] * a[k];
                        }
                        load += blob.sign * (blob.mass * Vector3.Dot(ab[b] - g, jp[b, j]) + Vector3.Dot(InertiaTimes(blob, alphaB, cogMap), jw[b, j]));
                        jSum += blob.sign * (blob.mass * jp[b, j].sqrMagnitude + Vector3.Dot(InertiaTimes(blob, jw[b, j], cogMap), jw[b, j]));
                    }
                    var t = r.joints[j];
                    MotorFromLoad(t, v[j], a[j], load, jSum * t.k * t.k, out rpm[j][i], out torque[j][i], out jr[j][i]);
                }
                if (sw.Elapsed.TotalMilliseconds > SimBudgetMs)
                {
                    kin.setTarget(keep);
                    yield return null;
                    sw.Restart();
                }
            }
        }
        finally
        {
            kin.setTarget(keep);
        }
        for (var j = 0; j < count; j++)
        {
            r.joints[j].SetCycle(rpm[j], torque[j], jr[j], posOut[j]);
            // サイクルはタイムチャートの軸（時間設定のユニット）のサイクル（ロボットのユニットには無くてよい）
            r.joints[j].cycleFromUnit = true;
        }
        r.offline = true;
    }
    #endregion

    /// <summary>今の時刻 [s]（動作と同じ時計）</summary>
    private static double NowSec() => (double)SimClock.Now / SimClock.Frequency;

    /// <summary>当てはめの真ん中の点</summary>
    private const int Center = Window / 2;
    private readonly float[] fitW1 = new float[Window];
    private readonly float[] fitW2 = new float[Window];

    /// <summary>
    /// 時刻 t の点に 2 次式 q = c0 + c1 x + c2 x²（x は真ん中の点からの時間）を最小二乗で当てはめた時の、
    /// 速度（c1）と加速度（2 c2）を点の値から出す重み。点の間隔はそろっていなくてよい。点が近すぎて決まらなければ false
    /// </summary>
    private static bool FitWeights(double[] t, float[] w1, float[] w2)
    {
        var x = new double[Window];
        double s0 = Window, s1 = 0, s2 = 0, s3 = 0, s4 = 0;
        for (var i = 0; i < Window; i++)
        {
            x[i] = t[i] - t[Center];
            var x2 = x[i] * x[i];
            s1 += x[i];
            s2 += x2;
            s3 += x2 * x[i];
            s4 += x2 * x2;
        }
        // 正規方程式 [[s0,s1,s2],[s1,s2,s3],[s2,s3,s4]] の逆行列（2 行目・3 行目だけ使う）
        var c00 = s2 * s4 - s3 * s3;
        var c01 = -(s1 * s4 - s3 * s2);
        var c02 = s1 * s3 - s2 * s2;
        var det = s0 * c00 + s1 * c01 + s2 * c02;
        if (Math.Abs(det) < 1e-18)
        {
            return false;
        }
        var c11 = s0 * s4 - s2 * s2;
        var c12 = -(s0 * s3 - s1 * s2);
        var c22 = s0 * s2 - s1 * s1;
        for (var i = 0; i < Window; i++)
        {
            w1[i] = (float)((c01 + c11 * x[i] + c12 * x[i] * x[i]) / det);
            w2[i] = (float)(2 * (c02 + c12 * x[i] + c22 * x[i] * x[i]) / det);
        }
        return true;
    }

    /// <summary>
    /// 出力側の動き（q・v・a：直動 m・回転 rad）と、出力側に要る力（load：直動 N・回転 N·m）・慣性（jLoad：モータ軸に換算）から、
    /// モータの回転数・トルクを出し、サイクルの記録と CSV に入れる（普通の軸とロボットの関節で共通）
    /// </summary>
    private void Finish(Track t, float q, float v, float a, float load, float jLoad, double[] times)
    {
        MotorFromLoad(t, v, a, load, jLoad, out var rpmNow, out var torque, out var jRatioNow);
        t.rpm = rpmNow;
        t.torque = torque;
        t.load = load;
        t.jRatio = jRatioNow;
        // サイクルの切れ目（内部処理の時刻 ÷ サイクル時間 が変わった所）で、記録したサイクルを写し取る。
        // 値は当てはめの真ん中の点の物なので、その点の時刻で見る
        var lagMs = (long)Math.Round((NowSec() - times[Center]) * 1000);
        var nowMs = ((comInner != null) ? comInner.time : (long)(Time.fixedTime * 1000)) - lagMs;
        if (nowMs < 0)
        {
            return;
        }
        var index = nowMs / t.cycleMs;
        if (index != t.cycleIndex)
        {
            // 前のサイクルの続き（番号が 1 進んだ）なら、始まりから記録した 1 サイクル
            if (index == t.cycleIndex + 1)
            {
                t.CloseCycle();
                t.cycleFromStart = true;
            }
            else
            {
                // 最初・時刻が戻った（読み直し）・飛んだ時は、途中からなので使わない
                t.cycleFromStart = false;
            }
            t.cycleIndex = index;
            t.curRpm.Clear();
            t.curTorque.Clear();
            t.curPos.Clear();
            t.curPhase.Clear();
            t.curDt.Clear();
            t.curMaxJ = 0;
        }
        t.curRpm.Add(t.rpm);
        t.curTorque.Add(torque);
        t.curPos.Add(t.rotary ? q * Mathf.Rad2Deg : q * 1000f);
        t.curPhase.Add((float)(nowMs % t.cycleMs) / t.cycleMs);
        // この点が受け持つ時間（前後の点との間の半分ずつ）
        t.curDt.Add((float)((times[Center + 1] - times[Center - 1]) * 0.5));
        t.curMaxJ = Mathf.Max(t.curMaxJ, t.jRatio);

        if (csv != null)
        {
            if (csvRows < CsvRowMax)
            {
                csv.AppendLine(string.Join(",",
                    (Time.fixedTime - csvStartTime).ToString("0.0000", CultureInfo.InvariantCulture),
                    Csv(t.unit.mechId), Csv(t.name),
                    F(t.rotary ? q * Mathf.Rad2Deg : q * 1000), F(t.rotary ? v * Mathf.Rad2Deg : v * 1000), F(t.rotary ? a * Mathf.Rad2Deg : a * 1000),
                    F(load), F(t.rpm), F(torque), F(t.jRatio)));
                csvRows++;
            }
            else
            {
                StopCsv();
            }
        }
    }

    private static string F(float v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
    private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";


    private void StartCsv()
    {
        csv = new StringBuilder();
        csv.AppendLine("時刻[s],機番,ユニット,位置[mm|°],速度[mm/s|°/s],加速度[mm/s²|°/s²],出力側の力[N|N·m],モータ回転数[r/min],モータトルク[N·m],慣性比");
        csvRows = 0;
        csvStartTime = Time.fixedTime;
    }

    private void StopCsv()
    {
        if (csv == null)
        {
            return;
        }
        var path = Path.Combine(Application.streamingAssetsPath, "Datas", $"MotorLoad_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        try
        {
            File.WriteAllText(path, csv.ToString(), new UTF8Encoding(true));
            Debug.Log($"[MotorLoad] {csvRows} 行を {path} に書き出しました");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MotorLoad] {path} に書けませんでした：{ex.Message}");
        }
        csv = null;
    }
    #endregion

    #region 表
    // ほかのメニューと同じ見た目のパネル（ComRos2PlanPanel と同じ作り：Overlay の Canvas・タイトルバーでドラッグ・閉じるボタン・見出しの帯・行の縞）

    private const string CanvasName = "MotorLoadPanelCanvas";
    private const float Pad = 8f;
    private const float RowHeight = 24f;
    private const float HeaderHeight = 44f;
    private const float ButtonHeight = 26f;

    /// <summary>表の列（見出し・幅・右寄せか）</summary>
    private static readonly (string head, float width, bool right)[] Columns =
    {
        ("ユニット", 210f, false),
        ("モータ型式", 105f, false),
        ("減速比", 60f, true),
        ("送り機構", 190f, false),
        ("負荷質量\n[kg]", 72f, true),
        ("現在回転数\n[r/min]", 88f, true),
        ("最大回転数\n[r/min]", 88f, true),
        ("定格回転数\n[r/min]", 88f, true),
        ("現在トルク\n[N·m]", 84f, true),
        ("ピークトルク\n[N·m]", 92f, true),
        ("実効トルク\n[N·m]", 84f, true),
        ("実効負荷率\n[%]", 84f, true),
        ("ピーク負荷率\n[%]", 92f, true),
        ("負荷慣性比", 84f, true),
    };

    private GameObject canvasGo;
    private RectTransform panel;
    private RectTransform body;
    private RectTransform collapseIcon;
    private TMP_Text titleText;
    private bool collapsed;
    private float expandedHeight = 200f;
    private const float TitleTextX = 28f;
    private const string WindowKey = "MotorLoadMonitor";
    private RectTransform tableRoot;
    /// <summary>表の見える範囲・スクロール・スクロールバー</summary>
    private RectTransform viewport;
    private ScrollRect scroll;
    private Scrollbar scrollbar;
    private RectTransform scrollbarRt;
    private TMP_Text csvLabel;
    private TMP_Text skippedLabel;
    private TMP_Text skippedText;
    private TMP_Text noteText;
    private readonly List<TMP_Text[]> rowCells = new();
    private float refreshTimer;

    /// <summary>波形を出している軸（表の行。-1＝出していない）</summary>
    private int selected = -1;
    private const float GraphHeight = 130f;
    private const float GraphLeft = 80f;
    private MotorLoadGraph posGraph;
    private MotorLoadGraph speedGraph;
    private MotorLoadGraph torqueGraph;
    private TMP_Text posMaxText;
    private TMP_Text posMinText;
    private TMP_Text speedMaxText;
    private TMP_Text speedMinText;
    private TMP_Text torqueMaxText;
    private TMP_Text torqueMinText;
    private TMP_Text graphTitle;

    private static float TableWidth => Columns.Sum(d => d.width);
    private static float PanelWidth => TableWidth + Pad * 2;

    /// <summary>
    /// 表の表示・非表示と中身を合わせる（Update から）
    /// </summary>
    private void UpdatePanel()
    {
        if (!showTable)
        {
            if ((panel != null) && panel.gameObject.activeSelf)
            {
                KmxWindows.SavePosition(panel, WindowKey);
                panel.gameObject.SetActive(false);
            }
            return;
        }
        if (canvasGo == null)
        {
            BuildPanel();
        }
        if (tableDirty)
        {
            BuildRows();
            tableDirty = false;
        }
        if (!panel.gameObject.activeSelf)
        {
            panel.gameObject.SetActive(true);
            // 前に置いた位置へ（初めては他のメニューと重ならない位置へ）。開いた窓は前面に出す
            if (!KmxWindows.RestorePosition(panel, WindowKey))
            {
                KmxPanelLayout.PlaceWithoutOverlap(panel);
            }
            KmxWindows.BringToFront(panel);
            refreshTimer = 0;
        }
        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer <= 0)
        {
            refreshTimer = 0.25f;
            RefreshValues();
        }
    }

    private void BuildPanel()
    {
        foreach (var c in FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if ((c != null) && (c.gameObject.name == CanvasName))
            {
                Destroy(c.gameObject);
            }
        }
        canvasGo = new GameObject(CanvasName);
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 4990;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.scaleFactor = 1f;
        scaler.dynamicPixelsPerUnit = 1f;
        canvasGo.AddComponent<GraphicRaycaster>();

        panel = new GameObject("Panel", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        panel.SetParent(canvasGo.transform, false);
        panel.anchorMin = new Vector2(0f, 1f);
        panel.anchorMax = new Vector2(0f, 1f);
        panel.pivot = new Vector2(0f, 1f);
        panel.anchoredPosition = new Vector2(16f, -16f);
        panel.sizeDelta = new Vector2(PanelWidth, 200f);
        panel.GetComponent<Image>().color = KmxUiStyle.PanelBackground;

        // タイトルバー（ドラッグで移動・右端に閉じるボタン）
        var title = new GameObject("TitleBar", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        title.SetParent(panel, false);
        title.anchorMin = new Vector2(0f, 1f);
        title.anchorMax = new Vector2(1f, 1f);
        title.pivot = new Vector2(0f, 1f);
        title.anchoredPosition = Vector2.zero;
        title.sizeDelta = new Vector2(0f, KmxUiStyle.MenuTitleHeight);
        title.GetComponent<Image>().color = KmxUiStyle.TitleBar;
        var drag = title.gameObject.AddComponent<Ros2PanelDrag>();
        drag.target = panel;
        drag.onDragEnd = () => KmxWindows.SavePosition(panel, WindowKey);
        drag.onDoubleClick = ToggleCollapsed;
        // 最小化（▼。最小化中は右向き）
        var collapse = KmxUiStyle.AddButton(title, "CollapseButton", new Vector2(2f, 0f), new Vector2(24f, KmxUiStyle.MenuTitleHeight), KmxUiStyle.CollapseGlyph, ToggleCollapsed);
        collapse.transition = Selectable.Transition.None;
        if (collapse.targetGraphic is Image collapseImg)
        {
            collapseImg.color = new Color(1f, 1f, 1f, 0f);
        }
        var collapseLabel = collapse.GetComponentInChildren<TMP_Text>(true);
        if (collapseLabel != null)
        {
            collapseLabel.fontSize = 16;
            collapseIcon = collapseLabel.rectTransform;
            collapseIcon.anchorMin = new Vector2(0.5f, 0.5f);
            collapseIcon.anchorMax = new Vector2(0.5f, 0.5f);
            collapseIcon.pivot = new Vector2(0.5f, 0.5f);
            collapseIcon.anchoredPosition = Vector2.zero;
        }
        titleText = KmxUiStyle.AddText(title, "TitleText", new Vector2(TitleTextX, 0f), new Vector2(400f, KmxUiStyle.MenuTitleHeight), "モータ負荷", TextAlignmentOptions.MidlineLeft);
        titleText.fontSize = KmxUiStyle.TitleFontSize;
        var close = KmxUiStyle.AddButton(title, "CloseButton", Vector2.zero,
            new Vector2(KmxUiStyle.CloseButtonWidth, KmxUiStyle.MenuTitleHeight), KmxUiStyle.CloseGlyph, () => showTable = false);
        // 右端に付ける（最小化で幅が変わっても右端）
        var closeRt = (RectTransform)close.transform;
        closeRt.anchorMin = new Vector2(1f, 0.5f);
        closeRt.anchorMax = new Vector2(1f, 0.5f);
        closeRt.pivot = new Vector2(1f, 0.5f);
        closeRt.anchoredPosition = new Vector2(-2f, 0f);
        close.transition = Selectable.Transition.None;
        if (close.targetGraphic is Image closeImg)
        {
            closeImg.color = new Color(1f, 1f, 1f, 0f);
        }
        var closeLabel = close.GetComponentInChildren<TMP_Text>(true);
        if (closeLabel != null)
        {
            closeLabel.fontSize = 22;
        }

        // 本体（最小化で丸ごと隠す）
        body = new GameObject("Body", typeof(RectTransform)).GetComponent<RectTransform>();
        body.SetParent(panel, false);
        body.anchorMin = new Vector2(0f, 1f);
        body.anchorMax = new Vector2(0f, 1f);
        body.pivot = new Vector2(0f, 1f);
        body.anchoredPosition = Vector2.zero;
        body.sizeDelta = new Vector2(PanelWidth, 0f);

        // 操作のボタン
        var y = -KmxUiStyle.MenuTitleHeight - 6f;
        var csvBtn = KmxUiStyle.AddButton(body, "BtnCsv", new Vector2(Pad, y), new Vector2(200f, ButtonHeight), "CSV 記録開始", () =>
        {
            if (csv == null)
            {
                StartCsv();
            }
            else
            {
                StopCsv();
            }
            RefreshValues();
        });
        csvLabel = csvBtn.GetComponentInChildren<TMP_Text>(true);
        var skipBtn = KmxUiStyle.AddButton(body, "BtnSkipped", new Vector2(Pad + 206f, y), new Vector2(180f, ButtonHeight), "対象外の軸", () =>
        {
            showSkipped = !showSkipped;
            tableDirty = true;
        });
        skippedLabel = skipBtn.GetComponentInChildren<TMP_Text>(true);
        KmxUiStyle.AddButton(body, "BtnSheetCsv", new Vector2(Pad + 392f, y), new Vector2(220f, ButtonHeight), "計算シート比較 CSV", ExportSheetCsv);
        KmxUiStyle.AddButton(body, "BtnDriveSetting", new Vector2(Pad + 618f, y), new Vector2(180f, ButtonHeight), "割り付けの設定", OpenDriveSettings);

        // 表は画面に入りきらない時にスクロールする（見える範囲＝viewport、中身＝tableRoot）
        viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D)).GetComponent<RectTransform>();
        viewport.SetParent(body, false);
        viewport.anchorMin = new Vector2(0f, 1f);
        viewport.anchorMax = new Vector2(0f, 1f);
        viewport.pivot = new Vector2(0f, 1f);
        viewport.anchoredPosition = new Vector2(0f, y - ButtonHeight - 6f);
        viewport.sizeDelta = new Vector2(PanelWidth, 100f);
        // ホイール・ドラッグを受けるための透明の画像
        viewport.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);

        tableRoot = new GameObject("Table", typeof(RectTransform)).GetComponent<RectTransform>();
        tableRoot.SetParent(viewport, false);
        tableRoot.anchorMin = new Vector2(0f, 1f);
        tableRoot.anchorMax = new Vector2(0f, 1f);
        tableRoot.pivot = new Vector2(0f, 1f);
        tableRoot.anchoredPosition = Vector2.zero;
        tableRoot.sizeDelta = new Vector2(PanelWidth, 0f);

        scroll = viewport.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = tableRoot;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 40f;
        scroll.inertia = false;

        // 縦のスクロールバー（右端）
        var sbRt = new GameObject("Scrollbar", typeof(RectTransform), typeof(Image), typeof(Scrollbar)).GetComponent<RectTransform>();
        sbRt.SetParent(body, false);
        sbRt.anchorMin = new Vector2(0f, 1f);
        sbRt.anchorMax = new Vector2(0f, 1f);
        sbRt.pivot = new Vector2(1f, 1f);
        sbRt.GetComponent<Image>().color = KmxUiStyle.SliderTrack;
        var handleArea = new GameObject("SlidingArea", typeof(RectTransform)).GetComponent<RectTransform>();
        handleArea.SetParent(sbRt, false);
        handleArea.anchorMin = Vector2.zero;
        handleArea.anchorMax = Vector2.one;
        handleArea.offsetMin = Vector2.zero;
        handleArea.offsetMax = Vector2.zero;
        var handle = new GameObject("Handle", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        handle.SetParent(handleArea, false);
        handle.offsetMin = Vector2.zero;
        handle.offsetMax = Vector2.zero;
        handle.GetComponent<Image>().color = KmxUiStyle.ScrollHandle;
        scrollbar = sbRt.GetComponent<Scrollbar>();
        scrollbar.handleRect = handle;
        scrollbar.targetGraphic = handle.GetComponent<Image>();
        scrollbar.direction = Scrollbar.Direction.BottomToTop;
        scroll.verticalScrollbar = scrollbar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        scrollbarRt = sbRt;

        KmxPanelLayout.Register(panel);
        // 窓として登録する（クリックで前面に・Esc で閉じる）
        KmxWindows.Register(panel, WindowKey, () => showTable = false);
        panel.gameObject.SetActive(false);
        tableDirty = true;
    }

    /// <summary>最小化・展開を切り替える（▼・タイトルバーのダブルクリック）</summary>
    private void ToggleCollapsed()
    {
        collapsed = !collapsed;
        ApplyCollapsed();
    }

    /// <summary>
    /// 最小化の状態を当てる（最小化中はタイトルバーだけ）
    /// </summary>
    private void ApplyCollapsed()
    {
        if ((panel == null) || (body == null))
        {
            return;
        }
        body.gameObject.SetActive(!collapsed);
        KmxUiStyle.SetCollapseIcon(collapseIcon, collapsed);
        panel.sizeDelta = collapsed
            ? new Vector2(Mathf.Ceil(TitleTextX + ((titleText != null) ? titleText.preferredWidth : 100f) + 10f + KmxUiStyle.CloseButtonWidth), KmxUiStyle.MenuTitleHeight)
            : new Vector2(PanelWidth, expandedHeight);
    }

    /// <summary>
    /// 表の行を作り直す（軸の数が変わった時・対象外の軸の表示を切り替えた時）
    /// </summary>
    private void BuildRows()
    {
        if (tableRoot == null)
        {
            return;
        }
        foreach (Transform c in tableRoot)
        {
            Destroy(c.gameObject);
        }
        rowCells.Clear();

        // 見出し（帯の上に 2 行。単位は下の行）
        var y = 0f;
        var header = new GameObject("Header", typeof(RectTransform)).GetComponent<RectTransform>();
        header.SetParent(tableRoot, false);
        header.anchorMin = new Vector2(0f, 1f);
        header.anchorMax = new Vector2(0f, 1f);
        header.pivot = new Vector2(0f, 1f);
        header.anchoredPosition = new Vector2(0f, y);
        header.sizeDelta = new Vector2(PanelWidth, HeaderHeight);
        KmxUiStyle.AddBand(header, "Band", 0f, HeaderHeight, KmxUiStyle.HeaderBand);
        var x = Pad;
        foreach (var col in Columns)
        {
            var t = KmxUiStyle.AddText(header, "H", new Vector2(x, 0f), new Vector2(col.width - 6f, HeaderHeight), col.head,
                col.right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft);
            t.color = KmxUiStyle.HeaderText;
            // 見出しは「名前」と「[単位]」の 2 行に収める（本文の大きさだと名前が折り返して 3 行になる）
            t.fontSize = KmxUiStyle.SmallFontSize;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Overflow;
            t.lineSpacing = -10;
            x += col.width;
        }
        y -= HeaderHeight;

        for (var r = 0; r < tracks.Count; r++)
        {
            var row = new GameObject("Row" + r, typeof(RectTransform)).GetComponent<RectTransform>();
            row.SetParent(tableRoot, false);
            row.anchorMin = new Vector2(0f, 1f);
            row.anchorMax = new Vector2(0f, 1f);
            row.pivot = new Vector2(0f, 1f);
            row.anchoredPosition = new Vector2(0f, y);
            row.sizeDelta = new Vector2(PanelWidth, RowHeight);
            if (r == selected)
            {
                KmxUiStyle.AddBand(row, "Selected", 0f, RowHeight, new Color(KmxUiStyle.ButtonActive.r, KmxUiStyle.ButtonActive.g, KmxUiStyle.ButtonActive.b, 0.35f));
            }
            else if (r % 2 == 1)
            {
                KmxUiStyle.AddBand(row, "Stripe", 0f, RowHeight, KmxUiStyle.RowStripe);
            }
            // 行をクリックすると、その軸の波形を出す（もう一度クリックで閉じる）
            var hit = row.gameObject.AddComponent<Image>();
            hit.color = new Color(1f, 1f, 1f, 0f);
            var rowBtn = row.gameObject.AddComponent<Button>();
            rowBtn.transition = Selectable.Transition.None;
            var index = r;
            rowBtn.onClick.AddListener(() =>
            {
                selected = (selected == index) ? -1 : index;
                tableDirty = true;
            });
            var cells = new TMP_Text[Columns.Length];
            x = Pad;
            for (var c = 0; c < Columns.Length; c++)
            {
                cells[c] = KmxUiStyle.AddText(row, "C" + c, new Vector2(x, 0f), new Vector2(Columns[c].width - 6f, RowHeight), "",
                    Columns[c].right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft);
                x += Columns[c].width;
            }
            rowCells.Add(cells);
            y -= RowHeight;
        }
        if (tracks.Count == 0)
        {
            KmxUiStyle.AddText(tableRoot, "Empty", new Vector2(Pad, y - 4f), new Vector2(TableWidth, RowHeight),
                "対象のサーボ軸がありません。対象外の軸を確認してください。", TextAlignmentOptions.MidlineLeft);
            y -= RowHeight + 4f;
        }

        // 選んだ軸の波形（モータ回転数・モータトルク）。グラフは作り直すので、次の RefreshGraphs で必ず描く
        posGraph = null;
        speedGraph = null;
        torqueGraph = null;
        shownGraphTrack = null;
        shownGraphCycle = -1;
        if ((selected >= 0) && (selected < tracks.Count))
        {
            y -= 6f;
            graphTitle = KmxUiStyle.AddText(tableRoot, "GraphTitle", new Vector2(Pad, y), new Vector2(TableWidth, RowHeight), "", TextAlignmentOptions.MidlineLeft);
            y -= RowHeight;
            // 自動で割り付けた部品（どこを探して、どのモータ・減速機・プーリ・ねじを使ったか）
            var asg = tracks[selected].assigned;
            if (!string.IsNullOrEmpty(asg))
            {
                var legend3d = $"（3D：<color=#{ColorUtility.ToHtmlStringRGB(MotorColor)}>■モータ</color>　<color=#{ColorUtility.ToHtmlStringRGB(ReducerColor)}>■減速機</color>　<color=#{ColorUtility.ToHtmlStringRGB(FeedColor)}>■プーリ・ねじ</color>）";
                var at = KmxUiStyle.AddText(tableRoot, "Assigned", new Vector2(Pad, y), new Vector2(TableWidth, 10f), "割り付けた部品" + legend3d + "　" + asg, TextAlignmentOptions.TopLeft);
                at.textWrappingMode = TextWrappingModes.Normal;
                at.overflowMode = TextOverflowModes.Overflow;
                at.fontSize = KmxUiStyle.BodyFontSize - 2;
                var ah = at.GetPreferredValues(at.text, TableWidth, 0f).y;
                at.rectTransform.sizeDelta = new Vector2(TableWidth, ah);
                y -= ah + 6f;
            }
            // 時間-位置（直動 mm・回転と関節 °）
            posGraph = AddGraph("PosGraph", tracks[selected].rotary ? "位置\n[°]" : "位置\n[mm]", ref y, out posMaxText, out posMinText);
            y -= 6f;
            speedGraph = AddGraph("SpeedGraph", "モータ回転数\n[r/min]", ref y, out speedMaxText, out speedMinText);
            y -= 6f;
            torqueGraph = AddGraph("TorqueGraph", "モータトルク\n[%]（定格=100）", ref y, out torqueMaxText, out torqueMinText);
            var legend = KmxUiStyle.AddText(tableRoot, "Legend", new Vector2(Pad + GraphLeft, y), new Vector2(TableWidth - GraphLeft, RowHeight),
                "横軸：1 サイクル（左端がサイクルの始まり）　橙：定格　赤：最大", TextAlignmentOptions.MidlineLeft);
            legend.fontSize = KmxUiStyle.BodyFontSize - 2;
            y -= RowHeight;
        }

        // 対象外の軸（モータは見つかったが計算できない・型式が分からない・シリンダの 3 つに分ける）
        y -= 6f;
        skippedText = null;
        if (showSkipped)
        {
            skippedText = KmxUiStyle.AddText(tableRoot, "Skipped", new Vector2(Pad, y), new Vector2(TableWidth, 10f),
                SkippedText(), TextAlignmentOptions.TopLeft);
            skippedText.textWrappingMode = TextWrappingModes.Normal;
            skippedText.overflowMode = TextOverflowModes.Overflow;
            skippedText.fontSize = KmxUiStyle.BodyFontSize - 2;
            var h = skippedText.GetPreferredValues(skippedText.text, TableWidth, 0f).y;
            skippedText.rectTransform.sizeDelta = new Vector2(TableWidth, h);
            y -= h + 6f;
        }

        // 注記
        noteText = KmxUiStyle.AddText(tableRoot, "Note", new Vector2(Pad, y), new Vector2(TableWidth, 10f),
            "最大回転数・ピークトルク・実効トルク・負荷率・負荷慣性比は 1 サイクル（ユニットのサイクル時間）の値です。内部動作の軸とロボットは動作設定から 1 ms 刻みで作った動き、"
            + "それ以外（直接通信など）は動かした時の値（サイクル時間が無いユニットは 10 秒）で計算しています。"
            + "トルクは直動ユニット原動計算シートと同じ式です（負荷＋モータと減速機の慣性＋減速機の効率から出す摩擦）。減速機の慣性・効率は計算シートの減速機リスト（無い型式は慣性 0・効率 0.9）、"
            + "送りの効率はボールねじ 0.9・台形ねじ 0.4・ベルト 1 です。回転部の慣性はプーリと台形ねじの軸を CAD の慣性モーメント（無ければ質量からピッチ円で m r²/2）で入れています。外力は含みません。"
            + "負荷率は定格トルクに対する % で、実効 70%・ピークは許容（定格の 3 倍・減速機の瞬間最大・モータ最大の小さい方）の 70% を超えると赤です。",
            TextAlignmentOptions.TopLeft);
        noteText.textWrappingMode = TextWrappingModes.Normal;
        noteText.fontSize = KmxUiStyle.BodyFontSize - 2;
        noteText.color = KmxUiStyle.Placeholder;
        var nh = noteText.GetPreferredValues(noteText.text, TableWidth, 0f).y;
        noteText.rectTransform.sizeDelta = new Vector2(TableWidth, nh);
        y -= nh + Pad;

        // 中身の高さ。見える高さは画面の高さに収める（入りきらない分はスクロール）
        var contentH = -y;
        tableRoot.sizeDelta = new Vector2(PanelWidth, contentH);
        var top = -viewport.anchoredPosition.y;
        var maxView = Mathf.Max(200f, Screen.height - 32f - top - 16f);
        var viewH = Mathf.Min(contentH, maxView);
        viewport.sizeDelta = new Vector2(PanelWidth, viewH);
        if (scrollbarRt != null)
        {
            scrollbarRt.anchoredPosition = new Vector2(PanelWidth - 2f, viewport.anchoredPosition.y);
            scrollbarRt.sizeDelta = new Vector2(10f, viewH);
        }
        expandedHeight = top + viewH;
        ApplyCollapsed();
        RefreshValues();
    }

    /// <summary>
    /// 波形のグラフを 1 つ足す（左に見出しと縦軸の上下の値）
    /// </summary>
    private MotorLoadGraph AddGraph(string name, string label, ref float y, out TMP_Text maxText, out TMP_Text minText)
    {
        var head = KmxUiStyle.AddText(tableRoot, name + "Label", new Vector2(Pad, y - GraphHeight * 0.5f + 22f), new Vector2(GraphLeft - 6f, 44f), label, TextAlignmentOptions.MidlineLeft);
        head.textWrappingMode = TextWrappingModes.Normal;
        head.overflowMode = TextOverflowModes.Overflow;
        head.fontSize = KmxUiStyle.BodyFontSize - 2;
        head.color = KmxUiStyle.HeaderText;
        maxText = KmxUiStyle.AddText(tableRoot, name + "Max", new Vector2(Pad, y), new Vector2(GraphLeft - 6f, 18f), "", TextAlignmentOptions.TopRight);
        maxText.fontSize = KmxUiStyle.BodyFontSize - 3;
        minText = KmxUiStyle.AddText(tableRoot, name + "Min", new Vector2(Pad, y - GraphHeight + 18f), new Vector2(GraphLeft - 6f, 18f), "", TextAlignmentOptions.BottomRight);
        minText.fontSize = KmxUiStyle.BodyFontSize - 3;
        var rt = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rt.SetParent(tableRoot, false);
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(Pad + GraphLeft, y);
        rt.sizeDelta = new Vector2(TableWidth - GraphLeft, GraphHeight);
        var g = rt.gameObject.AddComponent<MotorLoadGraph>();
        y -= GraphHeight;
        return g;
    }

    /// <summary>
    /// 選んだ軸の波形を今の値にする（縦は、波形と目安の線が入る大きさに合わせる）
    /// </summary>
    private void RefreshGraphs()
    {
        if ((speedGraph == null) || (torqueGraph == null) || (selected < 0) || (selected >= tracks.Count))
        {
            return;
        }
        var t = tracks[selected];
        var cycleText = $"1 サイクル {t.cycleMs / 1000f:0.##} 秒{(t.cycleFromUnit ? "" : $"（サイクル時間が無いので {t.cycleMs / 1000f:0.##} 秒で区切っています）")}";
        if (graphTitle != null)
        {
            graphTitle.text = t.offline
                ? $"{t.unit.mechId} {t.name}　{t.motorCode}　{cycleText}（動作設定から 1 ms 刻みで作った動き）"
                : t.hasCycle
                    ? $"{t.unit.mechId} {t.name}　{t.motorCode}　{cycleText}（動かした時の値。{t.cycleCount} サイクル目まで記録）"
                    : $"{t.unit.mechId} {t.name}　{t.motorCode}　{cycleText}：{(simRoutine != null ? "1 ms 刻みで計算中" : "1 サイクル分の記録を待っています")}";
        }
        // 写し取ったサイクルが変わった時だけ描き直す（波形はサイクルごとに変わる）
        if (shownGraphTrack == t && shownGraphCycle == t.cycleCount)
        {
            return;
        }
        shownGraphTrack = t;
        shownGraphCycle = t.cycleCount;
        var orange = new Color32(204, 128, 26, 220);
        var red = new Color32(230, 51, 51, 220);
        SetPositionGraph(posGraph, t.cyclePos, t.cyclePhase, posMaxText, posMinText);
        SetGraph(speedGraph, t.cycleRpm, t.cyclePhase, t.motor.ratedSpeed, t.motor.maxSpeed, orange, red, speedMaxText, speedMinText, "0");
        // トルクは定格を 100% とした %
        var rated = (t.motor.ratedTorque > 0) ? t.motor.ratedTorque : 1f;
        var percent = (t.cycleTorque != null) ? Array.ConvertAll(t.cycleTorque, d => d / rated * 100f) : null;
        SetGraph(torqueGraph, percent, t.cyclePhase, 100f, t.motor.maxTorque / rated * 100f, orange, red, torqueMaxText, torqueMinText, "0");
    }

    /// <summary>
    /// 位置の波形を描く（縦の範囲は 1 サイクルの最小〜最大に少し余白を足す）
    /// </summary>
    private static void SetPositionGraph(MotorLoadGraph g, float[] data, float[] phase, TMP_Text maxText, TMP_Text minText)
    {
        if (g == null)
        {
            return;
        }
        var n = (data != null) ? data.Length : 0;
        var lo = 0f;
        var hi = 0f;
        for (var i = 0; i < n; i++)
        {
            lo = (i == 0) ? data[i] : Mathf.Min(lo, data[i]);
            hi = (i == 0) ? data[i] : Mathf.Max(hi, data[i]);
        }
        var margin = Mathf.Max((hi - lo) * 0.05f, 1f);
        g.data = data;
        g.xs = phase;
        g.start = 0;
        g.count = n;
        g.useRange = true;
        g.rangeMin = lo - margin;
        g.rangeMax = hi + margin;
        g.references.Clear();
        g.Redraw();
        maxText.text = hi.ToString("0.#");
        minText.text = lo.ToString("0.#");
    }

    private Track shownGraphTrack;
    private int shownGraphCycle = -1;

    /// <summary>
    /// 波形を描く。縦の範囲はモータで決まる一定の幅（±最大×1.1）。橙＝定格、赤＝最大。
    /// 横は、点のサイクルの中の位置（phase、0〜1）
    /// </summary>
    private static void SetGraph(MotorLoadGraph g, float[] data, float[] phase, float rated, float max, Color32 ratedColor, Color32 maxColor, TMP_Text maxText, TMP_Text minText, string format)
    {
        var n = (data != null) ? data.Length : 0;
        var yMax = Mathf.Max(max, rated) * 1.1f;
        if (yMax <= 0f)
        {
            yMax = 1f;
        }
        g.data = data;
        g.xs = phase;
        g.start = 0;
        g.count = n;
        g.yMax = yMax;
        g.references.Clear();
        g.references.Add((rated, ratedColor));
        g.references.Add((max, maxColor));
        g.Redraw();
        maxText.text = "+" + yMax.ToString(format);
        minText.text = "-" + yMax.ToString(format);
    }

    /// <summary>
    /// 対象外の軸の文（3 つに分ける。シリンダは見なくてよいので、薄い色で名前を並べるだけ）
    /// </summary>
    /// <summary>
    /// 直動ユニット原動計算シートと突き合わせるための CSV（軸ごとに 1 行。シートに入れる値と、シートが出す値）を書き出す。
    /// 1 サイクルの値がまだ無い軸は、値の欄を空にする
    /// </summary>
    private void ExportSheetCsv()
    {
        string F(float v, string fmt = "0.####") => v.ToString(fmt, CultureInfo.InvariantCulture);
        string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",",
            "機番", "ユニット", "回転/直動", "1ms計算", "モータ", "台数", "減速機", "全体の減速比", "送り", "送り[mm/rev]", "送りの効率", "減速機の効率",
            "負荷質量[kg]", "ストローク[mm|°]", "最大速度[mm/s|°/s]", "最大加速度[mm/s²|°/s²]", "サイクル[s]",
            "モータ慣性[kg·m²]", "減速機慣性[kg·m²]", "回転部慣性(出力軸)[kg·m²]", "負荷慣性比(最大)",
            "定格トルク[N·m]", "最大回転数[r/min]", "回転数の上限[r/min]",
            "ピークトルク[N·m]", "ピーク負荷率[%]", "ピークの許容[%]", "実効トルク[N·m]", "実効負荷率[%]", "判定"));
        foreach (var t in tracks)
        {
            var rated = Mathf.Max(t.motor.ratedTorque, 1e-6f);
            var has = t.hasCycle && (t.cyclePos != null) && (t.cyclePos.Length > 2);
            string stroke = "", vMax = "", aMax = "";
            if (has)
            {
                stroke = F(t.cyclePos.Max() - t.cyclePos.Min(), "0.###");
                // 出力側の最大速度＝モータの最大回転数 × k（直動は mm/s、回転は °/s）
                var vOut = t.maxRpm * 2 * Mathf.PI / 60f * t.k * (t.rotary ? Mathf.Rad2Deg : 1000f);
                vMax = F(vOut, "0.##");
                if (t.offline)
                {
                    // 1 ms 刻みの位置から、±DiffStep ms の差で加速度
                    var n = t.cyclePos.Length;
                    var h = DiffStep / 1000.0;
                    double am = 0;
                    for (var i = 0; i < n; i++)
                    {
                        var p0 = t.cyclePos[i];
                        var pp = t.cyclePos[(i + DiffStep) % n];
                        var pm = t.cyclePos[(i - DiffStep + n) % n];
                        var d2 = t.rotary ? Mathf.DeltaAngle(p0, pp) - Mathf.DeltaAngle(pm, p0) : pp - 2 * p0 + pm;
                        am = Math.Max(am, Math.Abs(d2 / (h * h)));
                    }
                    aMax = F((float)am, "0.#");
                }
            }
            var peakPct = t.peakTorque / rated * 100f;
            var rmsPct = t.rmsTorque / rated * 100f;
            var limitPct = t.peakLimitRatio * 100f;
            var judge = new List<string>();
            if (has)
            {
                if (t.maxRpm > t.speedLimit)
                {
                    judge.Add("回転数");
                }
                if (rmsPct > 70f)
                {
                    judge.Add("実効");
                }
                if (peakPct > limitPct * 0.7f)
                {
                    judge.Add("ピーク");
                }
            }
            sb.AppendLine(string.Join(",",
                Q(t.unit.mechId), Q(t.name), t.rotary ? "回転" : "直動", t.offline ? "○" : "", Q(t.motorCode), t.motorCount.ToString(CultureInfo.InvariantCulture),
                Q(t.reducerCode ?? ""), F(t.ratio), Q(t.feed), (t.leadMm > 0) ? F(t.leadMm) : "", F(t.feedEta, "0.##"), F(t.reducerEta, "0.###"),
                F(t.massKg, "0.###"), stroke, vMax, aMax, has ? F(t.cycleMs / 1000f, "0.###") : "",
                F(t.motor.rotorInertia, "0.######E+0"), F(t.reducerInertia, "0.######E+0"), F(t.jRotOut, "0.######E+0"), has ? F(t.maxJRatio, "0.##") : "",
                F(rated, "0.###"), has ? F(t.maxRpm, "0") : "", F(t.speedLimit, "0"),
                has ? F(t.peakTorque, "0.###") : "", has ? F(peakPct, "0.#") : "", F(limitPct, "0"),
                has ? F(t.rmsTorque, "0.###") : "", has ? F(rmsPct, "0.#") : "",
                has ? ((judge.Count > 0) ? Q("NG：" + string.Join("・", judge)) : "OK") : Q("1 サイクルの値なし")));
        }
        var path = Path.Combine(Application.streamingAssetsPath, "Datas", $"MotorLoadSheet_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        try
        {
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            Debug.Log($"[MotorLoad] 計算シートと比べる値（{tracks.Count} 軸）を {path} に書き出しました");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MotorLoad] {path} に書き出せませんでした：{ex.Message}");
        }
    }

    private string SkippedText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"<b>モータは見つかったが計算できない軸（{skipped.Count}）</b>");
        sb.AppendLine(skipped.Count > 0 ? string.Join("\n", skipped) : "なし");
        sb.AppendLine();
        sb.AppendLine($"<b>型式が分からない軸（{unknownAxes.Count}）</b>　モータもシリンダも CAD の購入品に見つからない");
        sb.AppendLine(unknownAxes.Count > 0 ? string.Join("、", unknownAxes) : "なし");
        sb.AppendLine();
        sb.AppendLine($"<color=#9AA4B2>シリンダの軸（{cylinderAxes.Count}・見なくてよい）：{(cylinderAxes.Count > 0 ? string.Join("、", cylinderAxes) : "なし")}</color>");
        sb.Append($"<color=#9AA4B2>DriveOverrides.json で対象外にした軸（{excludedAxes.Count}）：{(excludedAxes.Count > 0 ? string.Join("、", excludedAxes) : "なし")}</color>");
        return sb.ToString();
    }

    /// <summary>
    /// 表の数値を今の値にする
    /// </summary>
    /// <summary>判定を超えた値の文字の色（表の地の色の上でも読める明るい橙）</summary>
    private static readonly Color OverColor = new Color(1f, 0.78f, 0.35f, 1f);

    private void RefreshValues()
    {
        if (csvLabel != null)
        {
            csvLabel.text = (csv == null) ? "CSV 記録開始" : $"CSV 記録停止（{csvRows} 行）";
        }
        if (skippedLabel != null)
        {
            // 数は見る必要がある物（モータは見つかったが計算できない・型式が分からない）だけ。シリンダは数えない
            skippedLabel.text = showSkipped ? "対象外の軸を隠す" : $"対象外の軸（{skipped.Count + unknownAxes.Count}）";
        }
        if (titleText != null)
        {
            titleText.text = (simRoutine != null) ? $"モータ負荷（1 ms 刻みで計算中 {simDone}/{simTotal}）" : "モータ負荷";
        }
        for (var r = 0; (r < rowCells.Count) && (r < tracks.Count); r++)
        {
            var t = tracks[r];
            var c = rowCells[r];
            if (t.offline && (t.cycleRpm != null) && (t.cycleRpm.Length > 0))
            {
                var nowMs = (comInner != null) ? comInner.time : (long)(Time.time * 1000);
                var idx = (int)(((nowMs % t.cycleRpm.Length) + t.cycleRpm.Length) % t.cycleRpm.Length);
                t.rpm = t.cycleRpm[idx];
                t.torque = t.cycleTorque[idx];
            }
            var rms = t.rmsTorque;
            c[0].text = $"{t.unit.mechId} {t.name}";
            c[1].text = t.motorCode;
            c[2].text = (t.ratio > 1) ? $"1/{t.ratio:0.##}" : "—";
            c[3].text = t.feed;
            c[4].text = $"{t.massKg:0.00}";
            c[5].text = $"{t.rpm:0}";
            c[6].text = t.hasCycle ? $"{t.maxRpm:0}" : "—";
            c[7].text = $"{t.motor.ratedSpeed:0}";
            c[8].text = $"{t.torque:0.000}";
            c[9].text = t.hasCycle ? $"{t.peakTorque:0.000}" : "—";
            c[10].text = t.hasCycle ? $"{rms:0.000}" : "—";
            c[11].text = t.hasCycle ? $"{rms / t.motor.ratedTorque * 100:0}" : "—";
            c[12].text = t.hasCycle ? $"{t.peakTorque / t.motor.ratedTorque * 100:0}" : "—";
            c[13].text = t.hasCycle ? $"{t.maxJRatio:0.0}" : "—";
            // 原動計算シートの判定を超えたら色を変える（回転数 ≦ モータ最高と減速機の最大入力の小さい方、実効 ≦ 定格の 70%、ピーク ≦ 許容の 70%）
            c[6].color = (t.maxRpm > t.speedLimit) ? OverColor : KmxUiStyle.Text;
            c[11].color = (rms > t.motor.ratedTorque * 0.7f) ? OverColor : KmxUiStyle.Text;
            c[12].color = (t.peakTorque > t.motor.ratedTorque * t.peakLimitRatio * 0.7f) ? OverColor : KmxUiStyle.Text;
        }
        RefreshGraphs();
    }
    #endregion
}
