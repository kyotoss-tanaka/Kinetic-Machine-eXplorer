using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

/// <summary>
/// 描画の重さを測る仕組み（Godot 版の Godot/Eval/EvalMain.cs と同じ項目・同じ名前で書き出す）。
/// 有効にした時だけ動く。ふだんの KMX の動きは変えない。
///   ・ビルド：起動引数 -kmxEval（ほかの引数は下の ReadArgs を参照）
///   ・Editor：メニュー Kyotoss/測定 で ON にしてから再生（EditorPrefs に持つ）。
///     ON は次の 1 回の再生だけ（再生が始まると OFF に戻す）。測っている間にマウス・キーに触ると、測るのをやめてカメラを返す
/// 流れ：ふだんどおりのロード（プロジェクトの設定＋Addressables のプレハブ）→ ロード後の最初のフレーム →
///       targetFrameRate=-1・vSync なし → カメラを全体が入る距離で自動で回す → 慣らし → 測る（これを決めた回数くり返す）→
///       JSON 1 個と CSV 1 行（回ごと）＋中央値を書く。
/// 測っている間はプロセスのメモリを読まない（1 回で数十 ms かかり 1% low を下げるため）。読むのはロードの前・後と各回の終わりだけ。
/// </summary>
[DefaultExecutionOrder(32000)]
public class KmxEval : MonoBehaviour
{
    // ---- 設定 ----
    public class Settings
    {
        public string OutDir = "";
        public string Only = "";          // プレハブの絞り込み（例 "C0"。カンマ区切り可）。空なら全部
        public float OrbitDegPerSec = 18f;
        public float PitchDeg = 25f;
        public float Zoom = 1f;
        public float WarmupSec = 3f;
        public float MeasureSec = 20f;
        public int Runs = 3;
        public int Width = 1600;
        public int Height = 900;
        public float Fov = 60f;           // Godot 側のカメラと同じ縦の画角
        public bool QuitWhenDone = false;
    }

    public static bool Active { get; private set; }
    public static Settings S { get; private set; }
    /// <summary>Editor のメニューで ON にした測定（起動引数でない）。触ったら測るのをやめる</summary>
    static bool fromEditorMenu;

    const string Notice = "測定中：カメラを自動で回しています。マウスを動かすかキーを押すと、測るのをやめてカメラを返します";
    public static bool HasFilter => Active && !string.IsNullOrEmpty(S.Only);

    const string PrefOn = "KMX_Eval_On";
    const string PrefOnly = "KMX_Eval_Only";
    const string PrefOut = "KMX_Eval_Out";
    const string PrefRuns = "KMX_Eval_Runs";
    const string PrefQuit = "KMX_Eval_Quit";

    static KmxEval instance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Boot()
    {
        // Editor で「ドメインの再読み込み」を切っていても前の再生の値が残らないように
        Active = false;
        S = null;
        instance = null;
        loadStarted = false;
        marks.Clear();
        loadClock.Reset();
        loadPath = "";
        loadedPrefabs.Clear();
        bundleBytes = 0;
        bundleCount = 0;
        sourceUniqueMeshes = 0;
        fromEditorMenu = false;
        var s = ReadSettings();
        if (s == null) { return; }
#if UNITY_EDITOR
        if (fromEditorMenu)
        {
            // ON は 1 回の再生だけ。止めても終わっても、次の再生はふだんどおりにする
            UnityEditor.EditorPrefs.SetBool(PrefOn, false);
        }
#endif
        S = s;
        Active = true;
        var go = new GameObject("KmxEval");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<KmxEval>();
        if (!Application.isEditor)
        {
            Screen.SetResolution(s.Width, s.Height, FullScreenMode.Windowed);
        }
        Debug.Log($"[KmxEval] 測定モード：出力先={s.OutDir} 絞り込み={(string.IsNullOrEmpty(s.Only) ? "なし" : s.Only)} 回数={s.Runs}");
        if (fromEditorMenu)
        {
            Debug.LogWarning($"[KmxEval] {Notice}。Kyotoss ▸ 測定 は「測定しない」に戻しました（測るのはこの再生だけ）");
        }
    }

    static Settings ReadSettings()
    {
        var args = Environment.GetCommandLineArgs();
        bool on = Array.IndexOf(args, "-kmxEval") >= 0;
        var s = new Settings();
#if UNITY_EDITOR
        if (!on && UnityEditor.EditorPrefs.GetBool(PrefOn, false))
        {
            on = true;
            fromEditorMenu = true;
            s.Only = UnityEditor.EditorPrefs.GetString(PrefOnly, "");
            s.OutDir = UnityEditor.EditorPrefs.GetString(PrefOut, "");
            s.Runs = Math.Max(1, UnityEditor.EditorPrefs.GetInt(PrefRuns, 3));
            s.QuitWhenDone = UnityEditor.EditorPrefs.GetBool(PrefQuit, false);
        }
#endif
        if (!on) { return null; }
        string Arg(string name)
        {
            int i = Array.IndexOf(args, name);
            return (i >= 0 && i + 1 < args.Length) ? args[i + 1] : null;
        }
        float F(string name, float def) => float.TryParse(Arg(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;
        s.OutDir = Arg("-kmxEvalOut") ?? s.OutDir;
        s.Only = Arg("-kmxEvalOnly") ?? s.Only;
        s.OrbitDegPerSec = F("-kmxEvalOrbitDeg", s.OrbitDegPerSec);
        s.PitchDeg = F("-kmxEvalPitchDeg", s.PitchDeg);
        s.Zoom = Mathf.Max(0.01f, F("-kmxEvalZoom", s.Zoom));
        s.WarmupSec = F("-kmxEvalWarmup", s.WarmupSec);
        s.MeasureSec = F("-kmxEvalMeasure", s.MeasureSec);
        s.Runs = Math.Max(1, (int)F("-kmxEvalRuns", s.Runs));
        if (Array.IndexOf(args, "-kmxEvalQuit") >= 0) { s.QuitWhenDone = true; }
        if (string.IsNullOrEmpty(s.OutDir))
        {
            s.OutDir = Path.Combine(Application.persistentDataPath, "eval_unity");
        }
        return s;
    }

    /// <summary>プレハブ名が絞り込みに入るか（"C0" なら "-C0-" を含む名前、または名前そのもの）</summary>
    public static bool PrefabAllowed(string name)
    {
        if (!HasFilter) { return true; }
        var n = Path.GetFileNameWithoutExtension(name ?? "");
        foreach (var t in S.Only.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0))
        {
            if (n == t || n.Contains("-" + t + "-") || n.EndsWith("-" + t)) { return true; }
        }
        return false;
    }

    // ---- ロードの時刻（ParameterLoader から呼ぶ。測定モードでない時は何もしない）----
    static readonly Stopwatch loadClock = new Stopwatch();
    static readonly Dictionary<string, double> marks = new Dictionary<string, double>();
    static string loadPath = "";
    static readonly List<string> loadedPrefabs = new List<string>();
    static long bundleBytes;
    static int bundleCount;
    static int sourceUniqueMeshes;
    static bool loadStarted;

    public static void OnLoadStart()
    {
        if (!Active || loadStarted) { return; }
        loadStarted = true;
        instance?.ReadMem("mem_before");
        loadClock.Restart();
        marks["start"] = 0;
    }

    public static void Mark(string name)
    {
        if (!Active || !loadClock.IsRunning) { return; }
        if (!marks.ContainsKey(name)) { marks[name] = loadClock.Elapsed.TotalMilliseconds; }
    }

    public static void SetLoadPath(string path)
    {
        if (!Active) { return; }
        loadPath = path;
    }

    /// <summary>読み込んだ Addressables のバンドル（実際に読んだ分）を数える</summary>
    public static void SetBundles(string serverDataDir, IEnumerable<UnityEngine.ResourceManagement.ResourceLocations.IResourceLocation> locations)
    {
        if (!Active) { return; }
        try
        {
            var names = new HashSet<string>();
            void Walk(UnityEngine.ResourceManagement.ResourceLocations.IResourceLocation l)
            {
                if (l == null) { return; }
                if (l.InternalId != null && l.InternalId.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
                {
                    names.Add(Path.GetFileName(l.InternalId));
                }
                if (l.HasDependencies) { foreach (var d in l.Dependencies) { Walk(d); } }
            }
            foreach (var l in locations) { Walk(l); }
            var files = Directory.GetFiles(serverDataDir, "*.bundle", SearchOption.AllDirectories);
            foreach (var f in files)
            {
                if (names.Contains(Path.GetFileName(f)))
                {
                    bundleBytes += new FileInfo(f).Length;
                    bundleCount++;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[KmxEval] バンドルの大きさを数えられません：{ex.Message}");
        }
    }

    public static void SetSourcePrefabs(List<GameObject> prefabs)
    {
        if (!Active) { return; }
        loadedPrefabs.Clear();
        var meshes = new HashSet<int>();
        foreach (var p in prefabs)
        {
            if (p == null) { continue; }
            loadedPrefabs.Add(p.name);
            foreach (var mf in p.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh != null) { meshes.Add(mf.sharedMesh.GetInstanceID()); }
            }
        }
        sourceUniqueMeshes = meshes.Count;
    }

    public static void OnLoadFinished()
    {
        if (!Active || instance == null || instance.phase != Phase.Loading) { return; }
        Mark("finished");
        // 測る時だけ：フレームの上限を外す（ふだんは ParameterLoader が 60 にする）。やめた時に戻すので覚えておく
        instance.prevVSync = QualitySettings.vSyncCount;
        instance.prevFrameRate = Application.targetFrameRate;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        instance.StartCoroutine(instance.Run());
    }

    // ---- 測定 ----
    enum Phase { Loading, Warmup, Measuring, Between, Done }
    Phase phase = Phase.Loading;
    int runIndex;
    float phaseTime;
    float yawDeg;
    bool manualTouched;
    int prevVSync, prevFrameRate;
    // 測る前のカメラ（やめた時に返す）
    bool camSaved;
    Vector3 camPos;
    Quaternion camRot;
    float camFov, camNear, camFar;
    Vector3 center;
    float radius;
    float distance;
    Camera cam;

    readonly List<double> frameMs = new List<double>();
    readonly List<double> cpuFrame = new List<double>();
    readonly List<double> cpuMain = new List<double>();
    readonly List<double> cpuRender = new List<double>();
    readonly List<double> gpuMs = new List<double>();
    readonly List<double> scriptMs = new List<double>();
    readonly List<double> drawCalls = new List<double>();
    readonly List<double> batches = new List<double>();
    readonly List<double> setPass = new List<double>();
    readonly List<double> triangles = new List<double>();
    readonly List<double> vertices = new List<double>();
    readonly FrameTiming[] timings = new FrameTiming[1];
    readonly Stopwatch scriptClock = new Stopwatch();

    ProfilerRecorder recDraw, recBatch, recSetPass, recTri, recVert, recGfxMem, recTotalUsed, recTotalReserved;

    // シーンの数（ロード後に 1 回だけ数える）
    int meshInstances, uniqueMeshes, materials, renderersSkinned;
    long sceneTriangles, sceneLineSegments, sceneVertices;
    bool sceneShadows;
    double firstFrameMs;

    readonly Dictionary<string, Dictionary<string, object>> mem = new Dictionary<string, Dictionary<string, object>>();
    readonly List<object[]> csvRows = new List<object[]>();
    readonly List<Dictionary<string, object>> runResults = new List<Dictionary<string, object>>();
    string firstStamp;

    void OnEnable()
    {
        recDraw = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        recBatch = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
        recSetPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
        recTri = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
        recVert = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count");
        recGfxMem = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Gfx Used Memory");
        recTotalUsed = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Total Used Memory");
        recTotalReserved = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Total Reserved Memory");
    }

    void OnDisable()
    {
        recDraw.Dispose(); recBatch.Dispose(); recSetPass.Dispose(); recTri.Dispose(); recVert.Dispose();
        recGfxMem.Dispose(); recTotalUsed.Dispose(); recTotalReserved.Dispose();
    }

    IEnumerator Run()
    {
        // ロード後の最初のフレームが描き終わるまで
        yield return null;
        yield return new WaitForEndOfFrame();
        firstFrameMs = loadClock.Elapsed.TotalMilliseconds;
        loadClock.Stop();
        ReadMem("mem_after_load");
        CountScene();
        FitCamera();
        Debug.Log($"[KmxEval] ロード {firstFrameMs:0} ms（最初のフレームまで）。経路={loadPath}　プレハブ {loadedPrefabs.Count} 個　メッシュ {meshInstances:N0}（固有 {uniqueMeshes:N0}）");

        for (runIndex = 1; runIndex <= S.Runs; runIndex++)
        {
            ClearSamples();
            manualTouched = false;
            yawDeg = 0;
            phaseTime = 0;
            phase = Phase.Warmup;
            Debug.Log($"[KmxEval] {runIndex}/{S.Runs} 回目：慣らし {S.WarmupSec:0} 秒");
            while (phase == Phase.Warmup) { yield return null; }
            Debug.Log($"[KmxEval] {runIndex}/{S.Runs} 回目：測っています {S.MeasureSec:0} 秒");
            while (phase == Phase.Measuring) { yield return null; }
            ReadMem("mem_end");
            WriteRun();
        }
        WriteMedian();
        phase = Phase.Done;
        if (fromEditorMenu)
        {
            // Editor では、そのまま触れるようにフレームの上限を戻す（カメラはふだんの操作で動かせる）
            QualitySettings.vSyncCount = prevVSync;
            Application.targetFrameRate = prevFrameRate;
        }
        Debug.Log("[KmxEval] 終わりました");
        if (S.QuitWhenDone)
        {
            yield return new WaitForSecondsRealtime(0.5f);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }

    void ClearSamples()
    {
        foreach (var l in new[] { frameMs, cpuFrame, cpuMain, cpuRender, gpuMs, scriptMs, drawCalls, batches, setPass, triangles, vertices }) { l.Clear(); }
    }

    void LateUpdate()
    {
        if (phase != Phase.Warmup && phase != Phase.Measuring) { return; }
        if (S == null)
        {
            // 再生中にスクリプトが読み直されると static の設定が消える。続けられないので止める
            Debug.LogWarning("[KmxEval] 再生中にスクリプトが読み直されたので、測るのを止めました。もう一度再生してください");
            phase = Phase.Done;
            enabled = false;
            return;
        }
        bool measuring = phase == Phase.Measuring;
        if (measuring) { scriptClock.Restart(); }

        float dt = Time.unscaledDeltaTime;
        FrameTimingManager.CaptureFrameTimings();

        // 人が触ったか（触った回の数字には manual を付ける）
        var mouse = Mouse.current;
        var kb = Keyboard.current;
        if ((mouse != null && (mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed || mouse.scroll.ReadValue().sqrMagnitude > 0f))
            || (kb != null && kb.anyKey.isPressed))
        {
            manualTouched = true;
        }
        // Editor のメニューで ON にした時は、触ったら（マウスを動かしただけでも）測るのをやめてカメラを返す
        if (fromEditorMenu && (manualTouched || (mouse != null && mouse.delta.ReadValue().sqrMagnitude > 4f)))
        {
            StopMeasuring("マウス・キーに触ったので");
            return;
        }

        yawDeg += S.OrbitDegPerSec * dt;
        PlaceCamera();

        phaseTime += dt;
        if (phase == Phase.Warmup)
        {
            if (phaseTime >= S.WarmupSec) { phase = Phase.Measuring; phaseTime = 0; }
            return;
        }

        frameMs.Add(dt * 1000.0);
        drawCalls.Add(recDraw.LastValue);
        batches.Add(recBatch.LastValue);
        setPass.Add(recSetPass.LastValue);
        triangles.Add(recTri.LastValue);
        vertices.Add(recVert.LastValue);
        if (FrameTimingManager.GetLatestTimings(1, timings) > 0)
        {
            cpuFrame.Add(timings[0].cpuFrameTime);
            cpuMain.Add(timings[0].cpuMainThreadFrameTime);
            cpuRender.Add(timings[0].cpuRenderThreadFrameTime);
            gpuMs.Add(timings[0].gpuFrameTime);
        }
        if (phaseTime >= S.MeasureSec) { phase = Phase.Between; } // Run() が次へ進める
        scriptClock.Stop();
        scriptMs.Add(scriptClock.Elapsed.TotalMilliseconds);
    }

    /// <summary>測るのを途中でやめる：カメラとフレームの上限を測る前に戻す。書き出しはしない</summary>
    void StopMeasuring(string why)
    {
        StopAllCoroutines();
        phase = Phase.Done;
        QualitySettings.vSyncCount = prevVSync;
        Application.targetFrameRate = prevFrameRate;
        if (cam != null && camSaved)
        {
            cam.transform.SetPositionAndRotation(camPos, camRot);
            cam.fieldOfView = camFov;
            cam.nearClipPlane = camNear;
            cam.farClipPlane = camFar;
        }
        Debug.LogWarning($"[KmxEval] {why}、測るのをやめてカメラを返しました（この回は書き出していません）");
    }

    void OnGUI()
    {
        if (!fromEditorMenu || phase == Phase.Done) { return; }
        var style = new GUIStyle(GUI.skin.box) { fontSize = 14, alignment = TextAnchor.MiddleLeft, wordWrap = true };
        style.normal.textColor = Color.yellow;
        GUI.Box(new Rect(10, 10, 520, 44), phase == Phase.Loading ? "測定の準備中（読み込みが終わると、カメラを自動で回して測ります）" : Notice, style);
    }

    // ---- カメラ ----
    void FitCamera()
    {
        cam = Camera.main;
        if (cam == null) { cam = FindObjectsByType<Camera>(FindObjectsSortMode.None).FirstOrDefault(c => c.isActiveAndEnabled); }
        if (cam != null && !camSaved)
        {
            camSaved = true;
            camPos = cam.transform.position;
            camRot = cam.transform.rotation;
            camFov = cam.fieldOfView;
            camNear = cam.nearClipPlane;
            camFar = cam.farClipPlane;
        }
        Bounds? box = null;
        foreach (var r in SceneRenderers())
        {
            box = box.HasValue ? Encapsulate(box.Value, r.bounds) : r.bounds;
        }
        var bb = box ?? new Bounds(Vector3.zero, Vector3.one * 2);
        center = bb.center;
        radius = Mathf.Max(bb.size.magnitude * 0.5f, 0.01f);
        if (cam != null)
        {
            cam.fieldOfView = S.Fov;
            float half = S.Fov * 0.5f * Mathf.Deg2Rad;
            distance = radius / Mathf.Sin(half) * 1.05f / S.Zoom;
            cam.nearClipPlane = Mathf.Max(radius * 0.002f, 0.001f);
            cam.farClipPlane = distance * 4f + radius * 4f;
        }
        PlaceCamera();
    }

    static Bounds Encapsulate(Bounds a, Bounds b) { a.Encapsulate(b); return a; }

    void PlaceCamera()
    {
        if (cam == null) { return; }
        // Godot の dir=(sinY·cosP, sinP, cosY·cosP) を Unity の左手系に直す（Z を反転）。同じ所から同じ向きに見える
        float yaw = yawDeg * Mathf.Deg2Rad;
        float pitch = S.PitchDeg * Mathf.Deg2Rad;
        var dir = new Vector3(Mathf.Sin(yaw) * Mathf.Cos(pitch), Mathf.Sin(pitch), -Mathf.Cos(yaw) * Mathf.Cos(pitch));
        cam.transform.position = center + dir * distance;
        cam.transform.rotation = Quaternion.LookRotation(center - cam.transform.position, Vector3.up);
    }

    // ---- シーンの数 ----
    /// <summary>機械のメッシュ（床は外形を広げるので除く。ユニットの基準点や線のメッシュは含める＝Godot と同じ）</summary>
    IEnumerable<Renderer> SceneRenderers()
    {
        var floor = GameObject.Find("Floor");
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
        {
            if (!(r is MeshRenderer || r is SkinnedMeshRenderer)) { continue; }
            if (!r.enabled || !r.gameObject.activeInHierarchy) { continue; }
            if (floor != null && r.transform.IsChildOf(floor.transform)) { continue; }
            if (r.gameObject.layer == LayerMask.NameToLayer("UI")) { continue; }
            yield return r;
        }
    }

    void CountScene()
    {
        var meshes = new HashSet<Mesh>();
        var mats = new HashSet<int>();
        foreach (var r in SceneRenderers())
        {
            Mesh m = null;
            if (r is SkinnedMeshRenderer sk) { m = sk.sharedMesh; renderersSkinned++; }
            else { var mf = r.GetComponent<MeshFilter>(); m = mf != null ? mf.sharedMesh : null; }
            if (m == null) { continue; }
            meshInstances++;
            foreach (var mat in r.sharedMaterials) { if (mat != null) { mats.Add(mat.GetInstanceID()); } }
            sceneVertices += m.vertexCount;
            for (int i = 0; i < m.subMeshCount; i++)
            {
                long n = m.GetIndexCount(i);
                switch (m.GetTopology(i))
                {
                    case MeshTopology.Triangles: sceneTriangles += n / 3; break;
                    case MeshTopology.Quads: sceneTriangles += n / 2; break;
                    case MeshTopology.Lines: sceneLineSegments += n / 2; break;
                    case MeshTopology.LineStrip: sceneLineSegments += Math.Max(0, n - 1); break;
                }
            }
            meshes.Add(m);
        }
        uniqueMeshes = meshes.Count;
        materials = mats.Count;
        sceneShadows = FindObjectsByType<Light>(FindObjectsSortMode.None).Any(l => l.isActiveAndEnabled && l.shadows != LightShadows.None);
    }

    // ---- メモリ（測っている間は呼ばない）----
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_MEMORY_COUNTERS_EX
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }
    [DllImport("psapi.dll", SetLastError = true)]
    static extern bool GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX counters, uint size);
    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();
#endif

    void ReadMem(string key)
    {
        long priv = -1, ws = -1;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        try
        {
            if (GetProcessMemoryInfo(GetCurrentProcess(), out var c, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>()))
            {
                priv = (long)c.PrivateUsage.ToUInt64();
                ws = (long)c.WorkingSetSize.ToUInt64();
            }
        }
        catch (Exception) { }
#endif
        double Mb(long b) => b < 0 ? -1 : Math.Round(b / 1048576.0, 1);
        long gfx = recGfxMem.Valid ? recGfxMem.LastValue : -1;
        mem[key] = new Dictionary<string, object>
        {
            ["process_private_mb"] = Mb(priv),
            ["process_working_set_mb"] = Mb(ws),
            // Godot の godot_static_mb / peak に当たる所（Unity の確保量・予約量。同じ物差しではない）
            ["godot_static_mb"] = Mb(Profiler.GetTotalAllocatedMemoryLong()),
            ["godot_static_peak_mb"] = Mb(Profiler.GetTotalReservedMemoryLong()),
            // Unity の "Gfx Used Memory"（Unity が知っている GPU 側の確保。Godot の video_mb と同じ物差しではない）
            ["video_mb"] = Mb(gfx),
            ["managed_heap_mb"] = Mb(Profiler.GetMonoUsedSizeLong()),
            ["unity_total_used_mb"] = Mb(recTotalUsed.Valid ? recTotalUsed.LastValue : -1),
            ["unity_total_reserved_mb"] = Mb(recTotalReserved.Valid ? recTotalReserved.LastValue : -1),
            ["_private_bytes"] = priv,
        };
    }

    // ---- 集計・書き出し ----
    static double Avg(List<double> v) => v.Count == 0 ? 0 : v.Average();
    static (double avg, double worst1) MsStats(List<double> v)
    {
        if (v.Count == 0) { return (0, 0); }
        int n = Math.Max(1, v.Count / 100);
        return (v.Average(), v.OrderByDescending(x => x).Take(n).Average());
    }
    (double avgFps, double low1Fps, double avgMs, double maxMs) FrameStats()
    {
        if (frameMs.Count == 0) { return (0, 0, 0, 0); }
        double sum = frameMs.Sum();
        int n = Math.Max(1, frameMs.Count / 100);
        double worst = frameMs.OrderByDescending(x => x).Take(n).Average();
        return (frameMs.Count * 1000.0 / sum, 1000.0 / worst, sum / frameMs.Count, frameMs.Max());
    }
    static double R(double v, int d) => Math.Round(v, d);

    double M(string memKey, string field) => mem.TryGetValue(memKey, out var d) && d.TryGetValue(field, out var o) ? Convert.ToDouble(o) : -1;

    string Engine()
    {
        var s = "Unity " + Application.unityVersion;
        if (Application.isEditor) { s += " Editor"; }
        else if (Debug.isDebugBuild) { s += " Development"; }
        else { s += " Release"; }
        return s;
    }

    static double Ms(string a, string b) => marks.TryGetValue(a, out var x) && marks.TryGetValue(b, out var y) ? Math.Round(y - x, 1) : -1;

    void WriteRun()
    {
        var inv = CultureInfo.InvariantCulture;
        var now = DateTime.Now;
        string stamp = now.ToString("yyyyMMdd_HHmmss", inv);
        firstStamp ??= stamp;
        var st = FrameStats();
        var cpuR = MsStats(cpuRender); var cpuM = MsStats(cpuMain); var cpuF = MsStats(cpuFrame);
        var gpu = MsStats(gpuMs); var scr = MsStats(scriptMs);
        bool gpuValid = gpuMs.Any(x => x > 0);
        double fileMb = bundleBytes / 1048576.0;
        double readMs = Ms("read_start", "read_end");
        double genMs = Ms("generate_start", "generate_end");
        string screen = $"{Screen.width}x{Screen.height}";
        bool vsync = QualitySettings.vSyncCount > 0;
        bool lines = sceneLineSegments > 0;
        bool meshShared = sourceUniqueMeshes > 0 && uniqueMeshes <= sourceUniqueMeshes;
        double privAfter = M("mem_after_load", "process_private_mb");
        double privBefore = M("mem_before", "process_private_mb");

        var result = new Dictionary<string, object>
        {
            ["time"] = now.ToString("yyyy-MM-dd HH:mm:ss", inv),
            ["engine"] = Engine(),
            ["renderer"] = $"{SystemInfo.graphicsDeviceType} / URP",
            ["gpu"] = SystemInfo.graphicsDeviceName,
            ["gpu_driver"] = SystemInfo.graphicsDeviceVersion,
            ["cpu"] = SystemInfo.processorType,
            ["screen"] = screen,
            ["vsync"] = vsync,
            ["shadow"] = sceneShadows,
            ["manual"] = manualTouched,
            ["orbit_deg_per_sec"] = S.OrbitDegPerSec,
            ["pitch_deg"] = S.PitchDeg,
            ["zoom"] = S.Zoom,
            ["warmup_sec"] = S.WarmupSec,
            ["measure_sec"] = S.MeasureSec,
            ["run"] = runIndex,
            ["runs"] = S.Runs,
            ["load_set"] = HasFilter ? S.Only : "all",
            ["load_path"] = loadPath,   // "addressables"（ServerData のカタログ）か "scene"（シーンに置いたプレハブ）
            ["files"] = loadedPrefabs.Select(n => new Dictionary<string, object> { ["path"] = n }).ToList(),
            ["bundles"] = bundleCount,
            ["bundle_bytes"] = bundleBytes,
            ["load_first_frame_ms"] = R(firstFrameMs, 1),
            ["load_append_ms"] = readMs,      // Addressables のプレハブを読む時間
            ["load_generate_ms"] = genMs,     // プレハブをシーンに置く（Instantiate）時間
            // Unity だけの内訳（KMX のロードはプレハブを置いた後にユニットの組み立てなどがある）
            ["load_param_ms"] = Ms("start", "param_loaded"),
            ["load_kmx_setup_ms"] = Ms("generate_end", "finished"),
            ["load_finished_ms"] = Ms("start", "finished"),
            ["load_marks"] = marks.ToDictionary(k => k.Key, k => R(k.Value, 1)),
            ["mesh_instances"] = meshInstances,
            ["unique_meshes"] = uniqueMeshes,
            ["surfaces"] = null,
            ["look"] = "kmx",
            ["materials"] = materials,
            ["gltf_materials"] = null,
            ["lines"] = lines,
            ["source_unique_meshes"] = sourceUniqueMeshes,   // Godot の gltf_meshes に当たる（読み込んだプレハブの中の固有メッシュ）
            ["scene_triangles"] = sceneTriangles,
            ["scene_line_segments"] = sceneLineSegments,
            ["scene_vertices"] = sceneVertices,
            ["skinned_renderers"] = renderersSkinned,
            ["mem_before"] = mem.GetValueOrDefault("mem_before"),
            ["mem_after_load"] = mem.GetValueOrDefault("mem_after_load"),
            ["mem_end"] = mem.GetValueOrDefault("mem_end"),
            ["frames"] = frameMs.Count,
            ["fps_avg"] = R(st.avgFps, 2),
            ["fps_1pct_low"] = R(st.low1Fps, 2),
            ["frame_ms_avg"] = R(st.avgMs, 3),
            ["frame_ms_max"] = R(st.maxMs, 3),
            ["draw_calls_avg"] = R(Avg(drawCalls), 1),
            ["draw_calls_max"] = drawCalls.Count == 0 ? 0 : drawCalls.Max(),
            ["batches_avg"] = R(Avg(batches), 1),
            ["setpass_calls_avg"] = R(Avg(setPass), 1),
            ["drawn_triangles_avg"] = R(Avg(triangles), 0),
            ["drawn_vertices_avg"] = R(Avg(vertices), 0),
            ["drawn_objects_avg"] = null,   // Unity では取れない
            ["render_counters_valid"] = recDraw.Valid,
            // CPU：Godot の cpu_render_ms に当たる所として描画スレッドを入れる。メインスレッドと合計も別に出す
            ["cpu_render_ms_avg"] = R(cpuR.avg, 3),
            ["cpu_render_ms_1pct"] = R(cpuR.worst1, 3),
            ["cpu_main_ms_avg"] = R(cpuM.avg, 3),
            ["cpu_main_ms_1pct"] = R(cpuM.worst1, 3),
            ["cpu_frame_ms_avg"] = R(cpuF.avg, 3),
            ["cpu_frame_ms_1pct"] = R(cpuF.worst1, 3),
            ["gpu_ms_avg"] = R(gpu.avg, 3),
            ["gpu_ms_1pct"] = R(gpu.worst1, 3),
            ["gpu_valid"] = gpuValid,
            ["frame_timing_samples"] = cpuFrame.Count,
            ["script_ms_avg"] = R(scr.avg, 3),
            ["script_ms_1pct"] = R(scr.worst1, 3),
            ["mesh_shared"] = meshShared,
            ["mesh_instances_per_unique"] = uniqueMeshes == 0 ? 0 : R((double)meshInstances / uniqueMeshes, 2),
            ["max_fps"] = Application.targetFrameRate,
            ["msaa"] = QualitySettings.antiAliasing,
            ["render_scale"] = (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset)?.renderScale,
            ["camera_fov"] = S.Fov,
            ["camera_distance"] = R(distance, 3),
            ["bounds_center"] = new[] { R(center.x, 3), R(center.y, 3), R(center.z, 3) },
            ["bounds_radius"] = R(radius, 3),
            ["quality_level"] = QualitySettings.names[QualitySettings.GetQualityLevel()],
        };
        runResults.Add(result);

        try
        {
            Directory.CreateDirectory(S.OutDir);
            var opt = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            File.WriteAllText(Path.Combine(S.OutDir, $"eval_{stamp}.json"), JsonSerializer.Serialize(result, opt), new UTF8Encoding(false));
            ScreenCapture.CaptureScreenshot(Path.Combine(S.OutDir, $"eval_{stamp}.png"));

            // Godot と同じ列。数の列は中央値を出すために double で持つ
            object[] row =
            {
                result["time"], result["engine"], SystemInfo.graphicsDeviceName, screen,
                "kmx", lines ? 1.0 : 0.0, vsync ? 1.0 : 0.0, sceneShadows ? 1.0 : 0.0, manualTouched ? 1.0 : 0.0,
                (double)loadedPrefabs.Count, fileMb,
                firstFrameMs, readMs, genMs,
                (double)meshInstances, (double)uniqueMeshes, (double)sourceUniqueMeshes, meshShared ? 1.0 : 0.0,
                (double)materials, (double)sceneTriangles, (double)sceneLineSegments,
                privAfter, (privAfter >= 0 && privBefore >= 0) ? privAfter - privBefore : -1,
                M("mem_end", "godot_static_mb"), M("mem_end", "godot_static_peak_mb"), M("mem_end", "video_mb"),
                st.avgFps, st.low1Fps, st.maxMs,
                cpuR.avg, cpuR.worst1, gpu.avg, gpu.worst1, scr.avg, scr.worst1,
                Avg(drawCalls), Avg(triangles),
                loadedPrefabs.FirstOrDefault() ?? "",
            };
            csvRows.Add(row);
            AppendCsv("eval_results.csv", row, stamp);
            Debug.Log($"[KmxEval] {runIndex}/{S.Runs} 回目：平均 {st.avgFps:0.0} fps　1% low {st.low1Fps:0.0} fps　CPU 描画 {cpuR.avg:0.00} ms／メイン {cpuM.avg:0.00} ms　GPU {gpu.avg:0.00} ms　描画呼び出し {Avg(drawCalls):N0}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[KmxEval] 書き出せません：{ex.Message}");
        }
    }

    // 列の並びは Godot/Eval/EvalMain.cs と同じ（Godot 側の列名をそのまま使う）
    const string Header =
        "time,engine,gpu,screen,look,lines,vsync,shadow,manual,files,file_mb,load_first_frame_ms,load_append_ms,load_generate_ms," +
        "mesh_instances,unique_meshes,gltf_meshes,mesh_shared,materials,scene_triangles,scene_line_segments," +
        "proc_private_mb_after_load,proc_private_delta_mb,godot_static_mb,godot_static_peak_mb,video_mb," +
        "fps_avg,fps_1pct_low,frame_ms_max,cpu_render_ms_avg,cpu_render_ms_1pct,gpu_ms_avg,gpu_ms_1pct,script_ms_avg,script_ms_1pct," +
        "draw_calls_avg,drawn_triangles_avg,first_file";

    // 列ごとの小数の桁（Godot と同じ）
    static readonly string[] Formats =
    {
        null, null, null, null, null, "0", "0", "0", "0", "0", "0.00", "0.0", "0.0", "0.0",
        "0", "0", "0", "0", "0", "0", "0",
        "0.0", "0.0", "0.0", "0.0", "0.0",
        "0.00", "0.00", "0.000", "0.000", "0.000", "0.000", "0.000", "0.000", "0.000",
        "0.0", "0", null,
    };

    void AppendCsv(string fileName, object[] row, string stamp)
    {
        var inv = CultureInfo.InvariantCulture;
        string csvPath = Path.Combine(S.OutDir, fileName);
        if (File.Exists(csvPath))
        {
            string first;
            using (var r = new StreamReader(csvPath)) { first = r.ReadLine(); }
            if (first != Header) { File.Move(csvPath, Path.Combine(S.OutDir, $"{Path.GetFileNameWithoutExtension(fileName)}_old_{stamp}.csv")); }
        }
        bool newFile = !File.Exists(csvPath);
        using (var w = new StreamWriter(csvPath, append: true, new UTF8Encoding(true)))
        {
            if (newFile) { w.WriteLine(Header); }
            var cols = new string[row.Length];
            for (int i = 0; i < row.Length; i++)
            {
                cols[i] = row[i] is double d ? d.ToString(Formats[i] ?? "0.###", inv) : Csv(row[i]?.ToString() ?? "");
            }
            w.WriteLine(string.Join(",", cols));
        }
    }

    static string Csv(string s) => (s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0) ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    /// <summary>回ごとの数の中央値（1% low は回ごとにばらつくため）。eval_results_median.csv に 1 行と JSON 1 個</summary>
    void WriteMedian()
    {
        if (csvRows.Count == 0) { return; }
        try
        {
            static double Median(IEnumerable<double> v)
            {
                var a = v.OrderBy(x => x).ToArray();
                return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2.0;
            }
            var row = (object[])csvRows[0].Clone();
            for (int i = 0; i < row.Length; i++)
            {
                if (row[i] is double) { row[i] = Median(csvRows.Select(r => (double)r[i])); }
            }
            // manual は 1 回でも触っていれば 1
            row[8] = csvRows.Any(r => (double)r[8] > 0) ? 1.0 : 0.0;
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            AppendCsv("eval_results_median.csv", row, stamp);

            string[] keys = { "fps_avg", "fps_1pct_low", "frame_ms_avg", "frame_ms_max", "cpu_render_ms_avg", "cpu_render_ms_1pct",
                              "cpu_main_ms_avg", "cpu_main_ms_1pct", "cpu_frame_ms_avg", "cpu_frame_ms_1pct", "gpu_ms_avg", "gpu_ms_1pct",
                              "script_ms_avg", "script_ms_1pct", "draw_calls_avg", "batches_avg", "setpass_calls_avg", "drawn_triangles_avg" };
            var med = new Dictionary<string, object>();
            foreach (var k in keys) { med[k] = R(Median(runResults.Select(r => Convert.ToDouble(r[k]))), 3); }
            var summary = new Dictionary<string, object>
            {
                ["time"] = runResults[0]["time"],
                ["engine"] = runResults[0]["engine"],
                ["load_set"] = runResults[0]["load_set"],
                ["runs"] = runResults.Count,
                ["manual_any"] = runResults.Any(r => (bool)r["manual"]),
                ["median"] = med,
                ["per_run"] = runResults.Select(r => keys.ToDictionary(k => k, k => r[k])).ToList(),
                ["run_files"] = runResults.Select(r => r["time"]).ToList(),
            };
            var opt = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            File.WriteAllText(Path.Combine(S.OutDir, $"eval_median_{firstStamp}.json"), JsonSerializer.Serialize(summary, opt), new UTF8Encoding(false));
            Debug.Log($"[KmxEval] {runResults.Count} 回の中央値：平均 {med["fps_avg"]} fps　1% low {med["fps_1pct_low"]} fps");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[KmxEval] 中央値を書き出せません：{ex.Message}");
        }
    }
}
