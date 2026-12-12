using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// 評価の場面。リポジトリの外の GLB を動かしている間に読み（エディターの取り込みは使わない）、
    /// 読み込み時間・メモリ・fps・描画呼び出し数・三角形の数を画面に出し、ファイルにも書く。
    ///
    /// 操作: 左ドラッグ＝回す / ホイール＝寄る・離れる / Space＝自動で回すの入・切
    ///       R＝最初の角度に戻して測り直す / F＝全体が入る距離に戻す
    /// 手で動かした回の数字には "manual": true を付ける（比べる時は使わない）。
    /// </summary>
    public partial class EvalMain : Node3D
    {
        enum Phase { Choosing, Loading, Warmup, Measuring, Done, Failed }

        EvalSettings _s;
        Phase _phase = Phase.Choosing;

        Node3D _modelRoot;
        Camera3D _camera;
        Label _hud;
        FileDialog _dialog;

        // カメラ
        Vector3 _center;
        float _radius = 1f;
        float _fitDistance = 3f;
        float _distance = 3f;
        float _yawDeg;
        float _pitchDeg;
        bool _auto = true;
        bool _dragging;
        bool _manualTouched;

        // 読み込み
        List<string> _files = new();
        readonly List<FileLoad> _loads = new();
        double _loadTotalMs;
        double _firstFrameMs;
        MemSnap _memBefore, _memAfterLoad;
        long _sceneTriangles;
        int _meshInstances;
        int _uniqueMeshes;
        int _surfaces;
        int _materials;

        // 測る
        double _phaseTime;
        readonly Stopwatch _frameClock = new();
        readonly List<double> _frameMs = new();
        readonly List<double> _drawCalls = new();
        readonly List<double> _primitives = new();
        readonly List<double> _objects = new();
        // 1 フレームの時間（ms）。CPU の描画＝フレームの準備＋ビューポートの描画（RenderingServer が測る）、
        // GPU＝ビューポートの描画、スクリプト＝この評価の _Process にかかった時間
        readonly List<double> _cpuMs = new();
        readonly List<double> _gpuMs = new();
        readonly List<double> _procMs = new();
        double _hudTimer;
        string _resultPath = "";
        string _lastError = "";

        sealed class FileLoad
        {
            public string Path;
            public long Bytes;
            public double AppendMs;
            public double GenerateMs;
            public string Error;
            public string Look;          // 色の付け方: kmxtool（CadLook）／gltf（GLB の材質のまま）
            public int GltfMaterials;    // GLB に入っていた材質の数
            public double StripLinesMs;  // --lines=0 で線を外した時間
        }

        readonly List<Dictionary<string, object>> _probes = new();

        struct MemSnap
        {
            public long ProcessPrivate;  // プロセスの使用量（コミット）
            public long ProcessWorkingSet;
            public ulong GodotStatic;    // Godot の静的メモリ
            public ulong GodotStaticPeak;
            public double VideoMem;      // 描画で使っているビデオメモリ
            public long ManagedHeap;     // C# のヒープ

            public static MemSnap Take()
            {
                using var p = Process.GetCurrentProcess();
                p.Refresh();
                return new MemSnap
                {
                    ProcessPrivate = p.PrivateMemorySize64,
                    ProcessWorkingSet = p.WorkingSet64,
                    GodotStatic = OS.GetStaticMemoryUsage(),
                    GodotStaticPeak = OS.GetStaticMemoryPeakUsage(),
                    VideoMem = Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed),
                    ManagedHeap = GC.GetTotalMemory(false),
                };
            }
        }

        public override void _Ready()
        {
            MeshQuantizationExtension.Register();
            _s = EvalSettings.Load();
            DisplayServer.WindowSetVsyncMode(_s.Vsync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
            _pitchDeg = _s.PitchDeg;

            SetupQuality();
            BuildWorld();
            BuildUi();

            _files = _s.ResolveFiles();
            if (_files.Count == 0) OpenChooser();
            else StartLoad();
        }

        // ───────── 場面の用意 ─────────

        // 描画の質の設定（どちらの見え方でも同じ）：MSAA・FXAA・TAA なし、レンダースケール 1.0、fps の上限なし。
        // Unity 版 KMX（refine-URP docs/描画設定_Unity版.md）に合わせる。Forward+ は中で HDR の形で描くので、HDR だけは切れない
        void SetupQuality()
        {
            var vp = GetViewport();
            vp.Msaa3D = Viewport.Msaa.Disabled;
            vp.ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Disabled;
            vp.UseTaa = false;
            vp.Scaling3DScale = 1.0f;
            // fps の上限：普段の動き（触る形）は project.godot の 60（Unity 版 KMX の MainProcess.cs の targetFrameRate=60 に合わせる）。
            // 測る時は Unity の KmxEval と同じく上限を外す（--max-fps=N で選べる。0＝上限なし）
            if (!_s.Explore) Engine.MaxFps = _s.MaxFps;
            // 1 フレームの CPU・GPU の描画の時間を測る
            RenderingServer.ViewportSetMeasureRenderTime(vp.GetViewportRid(), true);
            // 深度の前処理（Forward+ だけ。Mobile には無い）。描くたびに設定を読むので、最初のフレームの前に変えれば効く
            if (_s.DepthPrepass >= 0)
                ProjectSettings.SetSetting("rendering/driver/depth_prepass/enable", _s.DepthPrepass == 1);
        }

        static string RenderingMethod() => RenderingServer.GetCurrentRenderingMethod() switch
        {
            "forward_plus" => "Forward+",
            "mobile" => "Mobile",
            "gl_compatibility" => "Compatibility",
            var m => m,
        };

        static bool DepthPrepassOn() => ProjectSettings.GetSetting("rendering/driver/depth_prepass/enable", true).AsBool();

        void BuildWorld()
        {
            _modelRoot = new Node3D { Name = "Model" };
            AddChild(_modelRoot);

            _camera = new Camera3D { Fov = 60, Current = true };
            AddChild(_camera);
            // 触って確かめる形は、KMX のカメラ（画角・初期位置・手の操作）を写した物を使う
            if (_s.Explore) _kmxCam = new KmxCamera(_camera);
        }

        Node _worldNodes;

        // 読んだ GLB の種類で、背景・光を決める（最初のフレームの前に呼ぶ）
        void ApplyWorld(string look)
        {
            _worldNodes?.QueueFree();
            _worldNodes = new Node { Name = "World" };
            AddChild(_worldNodes);
            if (look == "kmxtool") BuildKmxToolWorld();
            else BuildUnityWorld();
        }

        // 本番の GLB（look＝gltf）：Unity 版 KMX の描画の設定に合わせる（refine-URP docs/描画設定_Unity版.md）。
        // 空＝Unity 既定の Procedural Sky に近い ProceduralSkyMaterial、環境光は空から・強さ 1、トーンマップ Linear、
        // ポストプロセス（グロー・SSAO・SSR・SSIL・SDFGI・ボリュメトリックフォグ・フォグ）はすべて切。
        // 光は平行光源 2 つで影なし：場面に固定の 0.3（Unity の既定の向き (50, -30, 0)）と、カメラの子のヘッドライト 0.2
        void BuildUnityWorld()
        {
            var env = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Sky,
                Sky = new Sky { SkyMaterial = new ProceduralSkyMaterial() },
                AmbientLightSource = Godot.Environment.AmbientSource.Sky,
                AmbientLightEnergy = 1.0f,
                ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
                TonemapMode = Godot.Environment.ToneMapper.Linear,
                GlowEnabled = false,
                SsaoEnabled = false,
                SsrEnabled = false,
                SsilEnabled = false,
                SdfgiEnabled = false,
                FogEnabled = false,
                VolumetricFogEnabled = false,
            };
            _worldNodes.AddChild(new WorldEnvironment { Environment = env });

            // Unity の向き (50, -30, 0) の前方は Unity で (-0.321, -0.766, 0.557)。glTF（Z を反転）では (-0.321, -0.766, -0.557)
            var dir = new Vector3(-0.3214f, -0.7660f, -0.5567f).Normalized();
            var sun = new DirectionalLight3D { Name = "Sun", LightEnergy = 0.3f, ShadowEnabled = _s.Shadow };
            _worldNodes.AddChild(sun);
            sun.LookAtFromPosition(-dir, Vector3.Zero, Vector3.Up);

            // ヘッドライト：カメラの子で、カメラの向き（-Z）を照らす
            var head = new DirectionalLight3D { Name = "Headlight", LightEnergy = 0.2f, ShadowEnabled = false };
            // --sky-light-only：カメラと一緒に回る光を空に入れない（空の光の向きが毎フレーム変わり、空を描き直すのを避ける）
            if (_s.SkyLightOnly) head.SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly;
            _camera.AddChild(head);
        }

        // KMXTool の GLB（look＝kmxtool）：KMXTool の画面に合わせる
        void BuildKmxToolWorld()
        {
            // 背景は KMX（Unity）の画面に近い薄い青のグラデーション（地面の側も同じ色にして茶色を出さない）。
            // 光は KMXTool の viewer.js と同じ組：半球の光（空 白・地面 #445566・1.5）＋平行光源（白・1.4・(3.5, 6.5, 7) から）。
            // 半球の光は Godot に無いので、空の色から取る環境光で代える。色を暗くする処理（トーンマップ）はかけない。
            var top = new Color(0.62f, 0.72f, 0.86f);
            var horizon = new Color(0.80f, 0.85f, 0.92f);
            var skyMat = new ProceduralSkyMaterial
            {
                SkyTopColor = top,
                SkyHorizonColor = horizon,
                GroundBottomColor = horizon,
                GroundHorizonColor = horizon,
                SunAngleMax = 0,
            };
            var env = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Sky,
                Sky = new Sky { SkyMaterial = skyMat },
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.72f, 0.74f, 0.78f),
                AmbientLightEnergy = 1.0f,
                TonemapMode = Godot.Environment.ToneMapper.Linear,
            };
            _worldNodes.AddChild(new WorldEnvironment { Environment = env });

            var sun = new DirectionalLight3D { ShadowEnabled = _s.Shadow, LightEnergy = 0.9f };
            _worldNodes.AddChild(sun);
            sun.LookAtFromPosition(new Vector3(3.5f, 6.5f, 7f), Vector3.Zero, Vector3.Up);
        }

        // 本番の GLB の線（Lines・LineStrip）の材質を、Unity 版と同じ unshaded・黒・アルファ 0.5 にする（1 ピクセル）。
        // GLB の "Default Line Material" を置き換える。メッシュのリソースの材質を替えるので、使い回しは崩さない
        static readonly StandardMaterial3D UnityLineMat = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0, 0, 0, 0.5f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };

        // --line-mode=opaque：不透明の暗い灰。不透明なので並べ替えがなく、同じメッシュの線は自動でまとめて描ける
        StandardMaterial3D _opaqueLineMat;

        void SetLineMaterial(Node root)
        {
            Material mat = UnityLineMat;
            if (_s.LineMode == "opaque")
            {
                var g = _s.LineGray;
                mat = _opaqueLineMat ??= new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = new Color(g, g, g),
                    Transparency = BaseMaterial3D.TransparencyEnum.Disabled,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                };
            }
            var done = new HashSet<Mesh>();
            foreach (var mi in Walk(root).OfType<MeshInstance3D>())
            {
                if (mi.Mesh is not ArrayMesh am || !done.Add(am)) continue;
                for (int i = 0; i < am.GetSurfaceCount(); i++)
                {
                    var prim = am.SurfaceGetPrimitiveType(i);
                    if (prim is Mesh.PrimitiveType.Lines or Mesh.PrimitiveType.LineStrip) am.SurfaceSetMaterial(i, mat);
                }
            }
        }

        void BuildUi()
        {
            var layer = new CanvasLayer();
            AddChild(layer);

            // 数字の窓の上でもカメラを動かせるように、マウスを受けない
            var panel = new PanelContainer { Position = new Vector2(8, 8), MouseFilter = Control.MouseFilterEnum.Ignore };
            var style = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.6f) };
            style.SetContentMarginAll(8);
            panel.AddThemeStyleboxOverride("panel", style);
            layer.AddChild(panel);

            _hud = new Label();
            _hud.AddThemeFontSizeOverride("font_size", 15);
            _hud.AddThemeColorOverride("font_color", Colors.White);
            if (_s.HudSysFont)
                _hud.AddThemeFontOverride("font", new SystemFont { FontNames = ["Yu Gothic UI", "Meiryo UI", "MS Gothic"] });
            panel.AddChild(_hud);
            _hud.Text = "準備中…";
            _hudPanel = panel;
        }

        PanelContainer _hudPanel;

        // 1 フレームごとの記録（--frame-log）。遅いフレームが何と一緒に起きているかを見るため
        record struct FrameRow(double T, double FrameMs, double CpuMs, double GpuMs, double Draws, float Yaw,
                               int Gc0, int Gc1, int Gc2, long AllocBytes, bool Hud, double HudMs, double ScriptMs);
        readonly List<FrameRow> _frameRows = new();
        long _allocPrev;

        void OpenChooser()
        {
            _phase = Phase.Choosing;
            _hud.Text = "読む GLB を選んでください（選んだものは次から自動で読みます）";
            _dialog = new FileDialog
            {
                FileMode = FileDialog.FileModeEnum.OpenFiles,
                Access = FileDialog.AccessEnum.Filesystem,
                UseNativeDialog = true,
                Title = "GLB を選ぶ",
                Filters = new[] { "*.glb, *.gltf ; glTF" },
            };
            _dialog.FilesSelected += files =>
            {
                EvalSettings.SaveChosenFiles(files);
                _files = files.Select(System.IO.Path.GetFullPath).ToList();
                StartLoad();
            };
            _dialog.Canceled += () => _hud.Text = "GLB が選ばれていません。--glb=パス か user://eval.cfg で渡してください。";
            AddChild(_dialog);
            _dialog.PopupCentered(new Vector2I(900, 600));
        }

        // ───────── 読み込み ─────────

        async void StartLoad()
        {
            _phase = Phase.Loading;
            _hud.Text = $"読み込み中…（{_files.Count} 個）";

            // 「読み込み中」を一度描いてから読み始める
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            _memBefore = MemSnap.Take();

            // KMX のプロジェクトの JSON（可動部を決めるため）。読み込み時間には入れない
            if (!string.IsNullOrEmpty(_s.KmxJson))
            {
                _kmx = KmxMovable.Load(_s.KmxJson);
                if (_kmx.Error != null) GD.PushError("KMX の JSON を読めませんでした: " + _kmx.Error);
            }

            if (!string.IsNullOrEmpty(_s.HiddenList))
            {
                _hiddenList = HiddenList.Load(_s.HiddenList);
                if (_hiddenList.Error != null) GD.PushError("隠す部品の一覧を読めませんでした: " + _hiddenList.Error);
            }
            if (!string.IsNullOrEmpty(_s.KmxHidden))
            {
                _hidden = KmxHidden.Load(_s.KmxHidden);
                if (_hidden.Error != null) GD.PushError("KMX の非表示の JSON を読めませんでした: " + _hidden.Error);
            }

            var total = Stopwatch.StartNew();
            foreach (var path in _files)
            {
                var fl = new FileLoad { Path = path };
                _loads.Add(fl);
                try { fl.Bytes = new FileInfo(path).Length; } catch { }

                var sw = Stopwatch.StartNew();
                var doc = new GltfDocument();
                _docs.Add(doc);
                var state = new GltfState();
                var err = doc.AppendFromFile(path, state);
                fl.AppendMs = sw.Elapsed.TotalMilliseconds;
                if (err != Error.Ok)
                {
                    fl.Error = err.ToString();
                    GD.PushError($"GLB を読めませんでした: {path} ({err})");
                    continue;
                }

                if (_s.OptimizeIndices)
                {
                    sw.Restart();
                    OptimizeIndices(state);
                    _optimizeMs += sw.Elapsed.TotalMilliseconds;
                }

                sw.Restart();
                var node = doc.GenerateScene(state);
                fl.GenerateMs = sw.Elapsed.TotalMilliseconds;
                if (node == null)
                {
                    fl.Error = "GenerateScene が null";
                    continue;
                }

                // 色の付け方は GLB で分ける。KMXTool の GLB（asset.extras に colors か hmx がある）は KMXTool と同じ色を付ける（時間は「場面を作る」に入れる）。
                // それ以外（本番の細かい GLB）は GLB の材質をそのまま使い、まとめ直さない（材質の数を Unity と同じにして比べるため）
                fl.GltfMaterials = state.GetMaterials().Count;
                _statesToCount.Add(state);   // 中身を数えるのは最初のフレームの後（読み込み時間に入れない）

                // --lines=0 なら線を外す（時間は別に測る。最初に描けるまでの時間には入る）
                if (!_s.Lines)
                {
                    sw.Restart();
                    StripLines(node);
                    fl.StripLinesMs = sw.Elapsed.TotalMilliseconds;
                }

                if (CadLook.IsKmxToolGlb(state))
                {
                    fl.Look = "kmxtool";
                    sw.Restart();
                    CadLook.Apply(node, state);
                    fl.GenerateMs += sw.Elapsed.TotalMilliseconds;
                }
                else
                {
                    // 本番の GLB：材質はそのまま。線だけ Unity 版と同じ材質に替える（時間は「場面を作る」に入れる）
                    fl.Look = "gltf";
                    sw.Restart();
                    SetLineMaterial(node);
                    fl.GenerateMs += sw.Elapsed.TotalMilliseconds;
                }
                _modelRoot.AddChild(node);

                // 可動部（KMX のプロジェクトの JSON のユニットの動作モデル）を、この GLB のノードから引く
                if (_kmx != null)
                {
                    sw.Restart();
                    foreach (var (u, n) in _kmx.Match(state))
                        _matchedPairs.Add(($"{u.Name}（{u.Acts}）→ {_modelRoot.GetPathTo(n)}", n));
                    _matchMs += sw.Elapsed.TotalMilliseconds;
                }

                // KMX の非表示モデルを隠す（ユニットの動作モデルは隠さない）
                if (_hidden != null)
                {
                    sw.Restart();
                    var keep = _kmx == null ? new HashSet<Node3D>() : new HashSet<Node3D>(_kmx.Match(state, _kmx.AllUnits).Select(x => x.node));
                    _hidden.Apply(state, keep);
                    _hideMs += sw.Elapsed.TotalMilliseconds;
                }

                // Unity 版で非表示の部品の一覧（--hidden-list）に当たる部品を、場面から外す
                if (_hiddenList != null)
                {
                    sw.Restart();
                    _hiddenList.Apply(state, SurfaceTriangles, SurfaceLineSegments);
                    _hideMs += sw.Elapsed.TotalMilliseconds;
                }
            }

            // 背景・光は読んだ GLB で決める（混ざっていたら最初の GLB に合わせる）
            var look = _loads.FirstOrDefault(l => l.Look != null)?.Look ?? "gltf";
            ApplyWorld(look);

            // まとめて描く（--batch）・可動部を動かす（--move）の用意。時間は別に測る（最初に描けるまでの時間には入る）
            PrepareBatchAndMove(look);

            // 全体が入る距離にカメラを置いてから、最初のフレームを待つ
            ComputeBounds();
            ResetCamera();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            _firstFrameMs = total.Elapsed.TotalMilliseconds;
            _loadTotalMs = _loads.Sum(l => l.AppendMs + l.GenerateMs);

            _memAfterLoad = MemSnap.Take();
            CountScene();
            foreach (var st in _statesToCount) _gltf.Add(st);
            Probe();
            FindOutliers();

            // --free-gltf：読み込みだけに使った物（GltfDocument・GltfState と、その中の ImporterMesh・GLB のバッファ）を手放し、
            // GC をかけてからメモリを測る。場面のメッシュ（ArrayMesh）は別に持っているので、描くのには要らない
            if (_s.FreeGltf)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                _memBeforeFree = MemSnap.Take();
                foreach (var st in _statesToCount) st.Dispose();
                foreach (var d in _docs) d.Dispose();
                _statesToCount.Clear();
                _docs.Clear();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                _memAfterFree = MemSnap.Take();
            }
            _statesToCount.Clear();
            _docs.Clear();

            if (_loads.All(l => l.Error != null))
            {
                _phase = Phase.Failed;
                _lastError = "どの GLB も読めませんでした";
                UpdateHud();
                return;
            }
            if (_s.Explore) EnterExplore();
            else BeginWarmup();
        }

        // 本体から離れて置かれている部品を探す（GLB を作る時の位置のずれを見つけるため）。
        // 部品の中心の 5〜95% の箱を、その大きさの半分だけ広げた外にある物を「離れている」とする
        readonly List<Dictionary<string, object>> _outliers = new();
        int _outlierCount;

        void FindOutliers()
        {
            var items = Walk(_modelRoot).OfType<MeshInstance3D>()
                .Where(mi => mi.Mesh != null && mi.Mesh.GetSurfaceCount() > 0)
                .Select(mi => (mi, box: mi.GlobalTransform * mi.GetAabb()))
                .ToList();
            if (items.Count < 20) return;
            float Pct(IEnumerable<float> v, float q)
            {
                var s = v.OrderBy(x => x).ToList();
                return s[(int)Math.Clamp(Math.Round(q * (s.Count - 1)), 0, s.Count - 1)];
            }
            var cs = items.Select(i => i.box.GetCenter()).ToList();
            var lo = new Vector3(Pct(cs.Select(c => c.X), 0.05f), Pct(cs.Select(c => c.Y), 0.05f), Pct(cs.Select(c => c.Z), 0.05f));
            var hi = new Vector3(Pct(cs.Select(c => c.X), 0.95f), Pct(cs.Select(c => c.Y), 0.95f), Pct(cs.Select(c => c.Z), 0.95f));
            var pad = (hi - lo) * 0.5f + Vector3.One * 0.05f;
            var core = new Aabb(lo - pad, hi - lo + pad * 2);
            var far = items.Where(i => !core.HasPoint(i.box.GetCenter()))
                .OrderByDescending(i => i.box.GetCenter().DistanceTo(core.GetCenter()))
                .ToList();
            _outlierCount = far.Count;
            foreach (var (mi, box) in far.Take(20))
            {
                var c = box.GetCenter();
                _outliers.Add(new Dictionary<string, object>
                {
                    ["path"] = _modelRoot.GetPathTo(mi).ToString(),
                    ["center"] = new[] { R6(c.X), R6(c.Y), R6(c.Z) },
                    ["size"] = new[] { R6(box.Size.X), R6(box.Size.Y), R6(box.Size.Z) },
                    ["distance_from_core_center"] = R6(c.DistanceTo(core.GetCenter())),
                });
                GD.Print($"[KMX 評価] 離れている部品: {_modelRoot.GetPathTo(mi)}  中心 {c}  大きさ {box.Size}");
            }
            if (far.Count > 0) GD.Print($"[KMX 評価] 離れている部品 {far.Count} 個（本体の範囲 {core.Position} ～ {core.End}）");
        }

        void ComputeBounds()
        {
            Aabb? box = null;
            foreach (var vi in Walk(_modelRoot).OfType<VisualInstance3D>())
            {
                var b = vi.GlobalTransform * vi.GetAabb();
                box = box.HasValue ? box.Value.Merge(b) : b;
            }
            var bb = box ?? new Aabb(-Vector3.One, Vector3.One * 2);
            _center = bb.GetCenter();
            _radius = Mathf.Max(bb.Size.Length() * 0.5f, 0.01f);
            var halfFov = Mathf.DegToRad(_camera.Fov * 0.5f);
            _fitDistance = _radius / Mathf.Sin(halfFov) * 1.05f;
            _camera.Near = Mathf.Max(_radius * 0.002f, 0.001f);
            _camera.Far = _fitDistance * 4f + _radius * 4f;
        }

        // 場面で描いている物を数える（--lines=0 なら線を外した後）
        void CountScene()
        {
            var meshes = new HashSet<Mesh>();
            var visibleMeshes = new HashSet<Mesh>();
            var mats = new HashSet<Material>();
            _sceneNodes = Walk(_modelRoot).Count() - 1;
            foreach (var mi in Walk(_modelRoot).OfType<MeshInstance3D>())
            {
                var mesh = mi.Mesh;
                if (mesh == null) continue;
                _meshInstances++;
                meshes.Add(mesh);
                bool visible = mi.IsVisibleInTree();   // KMX の非表示で隠した物を除いた数も出す（Unity の数と比べるため）
                if (visible) { _visibleInstances++; visibleMeshes.Add(mesh); }
                int n = mesh.GetSurfaceCount();
                _surfaces += n;
                for (int i = 0; i < n; i++)
                {
                    long tri = SurfaceTriangles(mesh, i);
                    _sceneTriangles += tri;
                    if (visible) _visibleTriangles += tri;
                    _sceneLineSegments += SurfaceLineSegments(mesh, i);
                    var m = mi.GetActiveMaterial(i);
                    if (m != null) mats.Add(m);
                }
            }
            _uniqueMeshes = meshes.Count;
            _visibleUniqueMeshes = visibleMeshes.Count;
            _materials = mats.Count;
        }

        int _visibleUniqueMeshes;

        // GLB の中身（Godot が読んだ glTF）を数える。線を外す前の数で、GLB を作った側の数と比べるため。
        // 「メッシュごと」は glTF のメッシュ 1 つずつ、「延べ」はメッシュを使うノードの数だけ足した物
        sealed class GltfCounts
        {
            public long Nodes, Meshes, Prims, TriPrims, LinePrims, OtherPrims, PrimsInst;
            public long TriUnique, TriInst, LineUnique, LineInst, VertUnique, VertInst;

            public void Add(GltfState state)
            {
                var gmeshes = state.GetMeshes();
                var per = new (long prims, long tri, long line, long vert)[gmeshes.Count];
                for (int m = 0; m < gmeshes.Count; m++)
                {
                    var im = gmeshes[m].Mesh;
                    if (im == null) continue;
                    for (int i = 0; i < im.GetSurfaceCount(); i++)
                    {
                        var arrays = im.GetSurfaceArrays(i);
                        long verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                        var ix = arrays[(int)Mesh.ArrayType.Index];
                        long n = ix.VariantType == Variant.Type.PackedInt32Array ? ix.AsInt32Array().Length : verts;
                        per[m].prims++;
                        per[m].vert += verts;
                        switch (im.GetSurfacePrimitiveType(i))
                        {
                            case Mesh.PrimitiveType.Triangles: per[m].tri += n / 3; TriPrims++; break;
                            case Mesh.PrimitiveType.Lines: per[m].line += n / 2; LinePrims++; break;
                            case Mesh.PrimitiveType.LineStrip: per[m].line += Math.Max(0, n - 1); LinePrims++; break;
                            default: OtherPrims++; break;
                        }
                    }
                    Prims += per[m].prims;
                    TriUnique += per[m].tri;
                    LineUnique += per[m].line;
                    VertUnique += per[m].vert;
                }
                Meshes += gmeshes.Count;
                var nodes = state.GetNodes();
                Nodes += nodes.Count;
                foreach (var gn in nodes)
                {
                    if (gn.Mesh < 0 || gn.Mesh >= per.Length) continue;
                    var p = per[gn.Mesh];
                    PrimsInst += p.prims;
                    TriInst += p.tri;
                    LineInst += p.line;
                    VertInst += p.vert;
                }
            }

            public Dictionary<string, object> ToDict() => new()
            {
                ["nodes"] = Nodes,
                ["meshes"] = Meshes,
                ["primitives"] = Prims,
                ["primitives_triangles"] = TriPrims,
                ["primitives_lines"] = LinePrims,
                ["primitives_other"] = OtherPrims,
                ["primitives_instanced"] = PrimsInst,
                ["triangles_unique"] = TriUnique,
                ["triangles_instanced"] = TriInst,
                ["line_segments_unique"] = LineUnique,
                ["line_segments_instanced"] = LineInst,
                ["vertices_unique"] = VertUnique,
                ["vertices_instanced"] = VertInst,
            };
        }

        // ───────── まとめて描く・可動部を動かす ─────────

        KmxMovable _kmx;
        KmxHidden _hidden;
        HiddenList _hiddenList;
        readonly List<(string text, Node3D node)> _matchedPairs = new();
        double _hideMs;
        double _optimizeMs;

        // パイプラインのコンパイル数（起動からの合計）。測っている間に増えた分は、シェーダの準備で遅れたフレームの手がかり
        static readonly (string key, RenderingServer.RenderingInfo info)[] PipeKinds =
        {
            ("canvas", RenderingServer.RenderingInfo.PipelineCompilationsCanvas),
            ("mesh", RenderingServer.RenderingInfo.PipelineCompilationsMesh),
            ("surface", RenderingServer.RenderingInfo.PipelineCompilationsSurface),
            ("draw", RenderingServer.RenderingInfo.PipelineCompilationsDraw),
            ("specialization", RenderingServer.RenderingInfo.PipelineCompilationsSpecialization),
        };
        long[] _pipeAtStart = new long[PipeKinds.Length], _pipeAtEnd = new long[PipeKinds.Length];
        static long[] PipelineCompilations() => PipeKinds.Select(k => (long)RenderingServer.GetRenderingInfo(k.info)).ToArray();
        static Dictionary<string, object> PipeDict(long[] v)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i < PipeKinds.Length; i++) d[PipeKinds[i].key] = v[i];
            d["sum"] = v.Sum();
            return d;
        }
        int _optimizedSurfaces;

        // --optimize-indices：三角の面の索引を頂点キャッシュ向けに並べ替える（GenerateScene の前に ImporterMesh で）。
        // 頂点の並びは変えず、索引だけを替える。線の面・索引のない面はそのまま戻す（材質・名前・圧縮の印も戻す）
        void OptimizeIndices(GltfState state)
        {
            foreach (var gm in state.GetMeshes())
            {
                var im = gm.Mesh;
                if (im == null) continue;
                int n = im.GetSurfaceCount();
                var surfs = new List<(Mesh.PrimitiveType prim, Godot.Collections.Array arr, Godot.Collections.Array<Godot.Collections.Array> blend, Material mat, string name, Mesh.ArrayFormat flags)>();
                bool any = false;
                for (int i = 0; i < n; i++)
                {
                    var prim = im.GetSurfacePrimitiveType(i);
                    var arr = im.GetSurfaceArrays(i);
                    var blend = new Godot.Collections.Array<Godot.Collections.Array>();
                    for (int b = 0; b < im.GetBlendShapeCount(); b++) blend.Add(im.GetSurfaceBlendShapeArrays(i, b));
                    var flags = (Mesh.ArrayFormat)im.GetSurfaceFormat(i) & Mesh.ArrayFormat.FlagCompressAttributes;
                    if (prim == Mesh.PrimitiveType.Triangles && arr[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil
                        && arr[(int)Mesh.ArrayType.Index].AsInt32Array().Length > 0)
                    {
                        var st = new SurfaceTool();
                        st.CreateFromArrays(arr, prim);
                        st.OptimizeIndicesForCache();
                        var opt = st.CommitToArrays();
                        var idx = opt[(int)Mesh.ArrayType.Index].AsInt32Array();
                        if (idx.Length == arr[(int)Mesh.ArrayType.Index].AsInt32Array().Length
                            && opt[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length == arr[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length)
                        {
                            arr[(int)Mesh.ArrayType.Index] = idx;
                            any = true;
                            _optimizedSurfaces++;
                        }
                    }
                    surfs.Add((prim, arr, blend, im.GetSurfaceMaterial(i), im.GetSurfaceName(i), flags));
                }
                if (!any) continue;
                var blendNames = Enumerable.Range(0, im.GetBlendShapeCount()).Select(b => im.GetBlendShapeName(b)).ToList();
                var blendMode = im.GetBlendShapeMode();
                im.Clear();
                foreach (var bn in blendNames) im.AddBlendShape(bn);
                im.SetBlendShapeMode(blendMode);
                foreach (var s in surfs) im.AddSurface(s.prim, s.arr, s.blend, null, s.mat, s.name, (ulong)s.flags);
            }
        }
        int _visibleInstances;
        long _visibleTriangles;
        readonly HashSet<Node3D> _movableRoots = new();
        readonly List<string> _matchedUnits = new();
        double _matchMs, _batchBuildMs;
        string _movableSource = "none";   // kmx-json（JSON から引いた）・assumed（仮に決めた）・none
        string _batchMode = "none";
        Batcher _batcher;
        Mover _mover;
        double _animTime;
        readonly List<double> _moveMs = new();
        readonly Stopwatch _moveClock = new();

        void PrepareBatchAndMove(string look)
        {
            _batchMode = _s.Batch;
            if (_batchMode != "none" && look == "kmxtool")
            {
                // KMXTool の GLB は部品ごとに材質を上書きしているので、MultiMesh にすると色が消える
                _lastError = "KMXTool の GLB ではまとめて描く試しはしません（--batch=none にしました）";
                _batchMode = "none";
            }
            _mergeMode = _s.MergeStatic;
            if (_mergeMode != "none" && look == "kmxtool")
            {
                _lastError = "KMXTool の GLB ではくっつける試しはしません（--merge-static=none にしました）";
                _mergeMode = "none";
            }
            // くっつける時は MultiMesh にはしない（固定部はくっつけ、可動部はノードのまま）
            if (_mergeMode != "none") _batchMode = "none";
            bool move = _s.Move || _batchMode == "all";

            // 引けた動作モデルのうち、隠した（場面から外した）物は可動部から外す
            foreach (var (text, node) in _matchedPairs)
            {
                if (!IsInstanceValid(node) || !node.IsInsideTree()) { _matchedRemoved++; continue; }
                _movableRoots.Add(node);
                _matchedUnits.Add(text);
            }

            if (_movableRoots.Count > 0) _movableSource = "kmx-json";
            else if (_batchMode != "none" || move || _mergeMode != "none")
            {
                // JSON から引けなかった時は、仮に決める：ノードが 20 以上ある最初の深さのノードを、5 つに 1 つ（約 2 割）親ごと可動部にする
                _movableSource = "assumed";
                var levels = new List<List<Node3D>> { _modelRoot.GetChildren().OfType<Node3D>().ToList() };
                while (levels[^1].Count < 20 && levels[^1].Count > 0)
                    levels.Add(levels[^1].SelectMany(n => n.GetChildren().OfType<Node3D>()).ToList());
                var level = levels[^1];
                for (int i = 0; i < level.Count; i += 5) _movableRoots.Add(level[i]);
            }

            // 根の下にほかの根がある時は、外側だけを動かす根にする（中は外側と一緒に動く）
            var roots = _movableRoots.Where(r => !_movableRoots.Any(o => o != r && o.IsAncestorOf(r))).ToList();
            _movableNodes = roots.Sum(r => Walk(r).Count());

            var sw = Stopwatch.StartNew();
            _batcher = new Batcher();
            _batcher.Build(_modelRoot, new HashSet<Node3D>(roots), _batchMode);
            _batchBuildMs = sw.Elapsed.TotalMilliseconds;

            if (_mergeMode != "none")
            {
                sw.Restart();
                _merger = new Merger();
                _merger.Build(_modelRoot, new HashSet<Node3D>(roots), _mergeMode, _s.MergeCell, sizeTiers: _s.SmallCull || _s.Explore);
                _mergeMs = sw.Elapsed.TotalMilliseconds;
            }

            if (move) _mover = new Mover(roots);
            BuildSmallCuller();
        }

        // 小さい部品を描かない仕組み（--small-cull。--explore の時は C キーで入・切できるように、いつも作る）
        SmallCuller _culler;
        KmxCamera _kmxCam;   // 触って確かめる形（--explore）だけ
        readonly List<double> _cullHidden = new(), _cullTris = new(), _cullLines = new();

        void BuildSmallCuller()
        {
            if (!_s.SmallCull && !_s.Explore) return;
            if (_batchMode != "none")
            {
                _lastError = "小さい部品を描かない仕組みは、MultiMesh（--batch）とは組み合わせません";
                return;
            }
            _culler = new SmallCuller(_camera.Fov, _s.SmallCullPct);
            var mergedNodes = new HashSet<Node>();
            if (_merger != null)
                foreach (var g in _merger.Groups)
                {
                    _culler.Add(g.node, g.maxSize, g.parts, g.tris, g.lines);
                    mergedNodes.Add(g.node);
                }
            foreach (var mi in Walk(_modelRoot).OfType<MeshInstance3D>())
            {
                if (mi.Mesh == null || mergedNodes.Contains(mi) || !mi.IsVisibleInTree()) continue;
                if (_merger != null && _merger.MergedSources.Contains(mi)) continue;
                long tris = 0, lines = 0;
                for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++) { tris += SurfaceTriangles(mi.Mesh, i); lines += SurfaceLineSegments(mi.Mesh, i); }
                _culler.Add(mi, Merger.WorldSize(mi), 1, tris, lines);
            }
            _culler.Apply(_s.SmallCull);
        }

        readonly List<GltfDocument> _docs = new();
        MemSnap? _memBeforeFree, _memAfterFree;

        string _mergeMode = "none";
        Merger _merger;
        double _mergeMs;

        int _movableNodes;
        int _matchedRemoved;   // 引けたが、隠した部品の中だったので可動部にしなかったユニット

        string MovableSourceText() => _movableSource switch
        {
            "kmx-json" => $"KMX の JSON から（動くユニット {_kmx?.MovingUnits.Count ?? 0} のうち {_matchedUnits.Count} を引けた）",
            "assumed" => "仮に決めた（約 2 割）",
            _ => "なし",
        };

        readonly GltfCounts _gltf = new();
        readonly List<GltfState> _statesToCount = new();
        int _sceneNodes;
        long _sceneLineSegments;

        static long SurfaceLineSegments(Mesh mesh, int surface)
        {
            if (mesh is not ArrayMesh am) return 0;
            var prim = am.SurfaceGetPrimitiveType(surface);
            if (prim != Mesh.PrimitiveType.Lines && prim != Mesh.PrimitiveType.LineStrip) return 0;
            int idx = am.SurfaceGetArrayIndexLen(surface);
            int n = idx > 0 ? idx : am.SurfaceGetArrayLen(surface);
            return prim == Mesh.PrimitiveType.Lines ? n / 2 : Math.Max(0, n - 1);
        }

        // --lines=0 の時、線の面（Lines・LineStrip）をメッシュから外す（描かない）
        static void StripLines(Node root)
        {
            var done = new HashSet<Mesh>();
            foreach (var mi in Walk(root).OfType<MeshInstance3D>())
            {
                if (mi.Mesh is not ArrayMesh am || !done.Add(am)) continue;
                for (int i = am.GetSurfaceCount() - 1; i >= 0; i--)
                {
                    var prim = am.SurfaceGetPrimitiveType(i);
                    if (prim is Mesh.PrimitiveType.Lines or Mesh.PrimitiveType.LineStrip) am.SurfaceRemove(i);
                }
            }
        }

        // --probe で名前を渡した部品の、ワールドの位置・向きを測る（GLB を作った側が書き添える値と比べるため）。
        // 座標は Godot＝glTF（右手系・Y 上・m）のまま。Unity の値と比べる時は、GLB を作った時の反転（Z か X）を戻して比べる
        void Probe()
        {
            foreach (var name in _s.Probes)
            {
                // 名前だけ、または "親/子" のように経路の終わりで指す（同じ名前の部品が多いため）
                var hits = Walk(_modelRoot).OfType<Node3D>()
                    .Where(n => name.Contains('/')
                        ? ("/" + _modelRoot.GetPathTo(n)).EndsWith("/" + name.TrimStart('/'), StringComparison.Ordinal)
                        : n.Name == name)
                    .ToList();
                var d = new Dictionary<string, object> { ["name"] = name, ["found"] = hits.Count };
                if (hits.Count > 0)
                {
                    var g = hits[0].GlobalTransform;
                    var e = g.Basis.GetEuler() * (180f / Mathf.Pi);
                    var sc = g.Basis.Scale;
                    d["path"] = _modelRoot.GetPathTo(hits[0]).ToString();
                    d["position"] = new[] { R6(g.Origin.X), R6(g.Origin.Y), R6(g.Origin.Z) };
                    d["euler_deg"] = new[] { R6(e.X), R6(e.Y), R6(e.Z) };
                    d["scale"] = new[] { R6(sc.X), R6(sc.Y), R6(sc.Z) };
                    var q = g.Basis.GetRotationQuaternion();
                    d["quaternion_xyzw"] = new[] { R6(q.X), R6(q.Y), R6(q.Z), R6(q.W) };
                }
                _probes.Add(d);
                GD.Print($"[KMX 評価] 部品の位置 {name}: " + (hits.Count == 0 ? "見つからない" :
                    $"位置 {hits[0].GlobalPosition}  向き(度) {hits[0].GlobalRotationDegrees}  四元数 {hits[0].GlobalTransform.Basis.GetRotationQuaternion()}  同じ名前 {hits.Count} 個"));
            }
        }

        static double R6(float v) => Math.Round(v, 6);

        static long SurfaceTriangles(Mesh mesh, int surface)
        {
            if (mesh is ArrayMesh am)
            {
                if (am.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) return 0;
                int idx = am.SurfaceGetArrayIndexLen(surface);
                return (idx > 0 ? idx : am.SurfaceGetArrayLen(surface)) / 3;
            }
            var arrays = mesh.SurfaceGetArrays(surface);
            var indices = arrays[(int)Mesh.ArrayType.Index];
            if (indices.VariantType == Variant.Type.PackedInt32Array) return indices.AsInt32Array().Length / 3;
            return arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length / 3;
        }

        static IEnumerable<Node> Walk(Node n)
        {
            yield return n;
            foreach (var c in n.GetChildren())
                foreach (var d in Walk(c)) yield return d;
        }

        // ───────── 測る ─────────

        // --explore：測らずに、手で回して見る形（自動で回さない・結果を書かない・R で測らない）
        void EnterExplore()
        {
            _phase = Phase.Done;
            _auto = false;
            if (_hudPanel != null) _hudPanel.Visible = true;
            _kmxCam?.SetInitPosition();   // KMX の Main Camera の最初の位置・向き
            UpdateHud();
            if (_s.ExploreShot) _ = ExploreShotAsync();
        }

        // 触る形の最初の画面を撮る（確かめ用）。数字の窓は隠して撮る
        async System.Threading.Tasks.Task ExploreShotAsync()
        {
            if (_hudPanel != null) _hudPanel.Visible = false;
            for (int i = 0; i < 30; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            GetViewport().GetTexture().GetImage()?.SavePng(Path.Combine(dir, $"eval_explore_{stamp}.png"));
            if (_hudPanel != null) _hudPanel.Visible = true;
            if (_s.QuitWhenDone) GetTree().Quit();
        }

        void BeginWarmup()
        {
            _phase = Phase.Warmup;
            _phaseTime = 0;
            _yawDeg = 0;
            _manualTouched = false;
            _auto = true;
            _distance = _fitDistance * _s.Zoom;
            _pitchDeg = _s.PitchDeg;
            _frameMs.Clear();
            _drawCalls.Clear();
            _primitives.Clear();
            _objects.Clear();
            _cpuMs.Clear();
            _gpuMs.Clear();
            _procMs.Clear();
            _moveMs.Clear();
            _frameRows.Clear();
            _cullHidden.Clear(); _cullTris.Clear(); _cullLines.Clear();
            _allocPrev = GC.GetAllocatedBytesForCurrentThread();
            if (!_s.Hud && _hudPanel != null) _hudPanel.Visible = false;
            _animTime = 0;   // 測り直す時も同じ動きから
            _frameClock.Restart();
        }

        readonly Stopwatch _scriptClock = new();

        public override void _Process(double delta)
        {
            _scriptClock.Restart();
            bool measuring = _phase == Phase.Measuring;
            if (_phase == Phase.Warmup || _phase == Phase.Measuring || _phase == Phase.Done)
            {
                if (_kmxCam != null)
                {
                    // 触って確かめる形：カメラは KMX の操作で動かす。Space の自動で回すは、回転中心の周りに水平に回す
                    if (_auto) _kmxCam.AutoRotate(_s.OrbitDegPerSec * (float)delta);
                }
                else
                {
                    if (_auto) _yawDeg += _s.OrbitDegPerSec * (float)delta;
                    PlaceCamera();
                }

                // 可動部を動かす（all の時は MultiMesh の位置も書き直す）。かかった時間を測る
                if (_mover != null)
                {
                    _animTime += delta;
                    _moveClock.Restart();
                    _mover.Update(_animTime);
                    if (_batchMode == "all") _batcher.SyncMoving(_modelRoot);
                    if (_phase == Phase.Measuring) _moveMs.Add(_moveClock.Elapsed.TotalMilliseconds);
                }
            }

            double frameMs = _frameClock.Elapsed.TotalMilliseconds;
            _frameClock.Restart();

            if (_phase == Phase.Warmup)
            {
                _phaseTime += delta;
                if (_phaseTime >= _s.WarmupSec)
                {
                    _phase = Phase.Measuring;
                    _pipeAtStart = PipelineCompilations();
                    _phaseTime = 0;
                }
            }
            else if (_phase == Phase.Measuring)
            {
                _phaseTime += delta;
                _frameMs.Add(frameMs);
                _drawCalls.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame));
                // 小さい部品を描かない時の、描かない部品の数と描く三角形・線分（4 フレームに 1 回数える）
                if (_culler != null && (_frameMs.Count & 3) == 0)
                {
                    var (h, t, l) = _culler.Count(_camera.GlobalPosition);
                    _cullHidden.Add(h); _cullTris.Add(t); _cullLines.Add(l);
                }
                _primitives.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame));
                _objects.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame));
                var (cpu, gpu) = FrameTimes();
                _cpuMs.Add(cpu);
                _gpuMs.Add(gpu);
                if (_phaseTime >= _s.MeasureSec) FinishMeasure();
            }

            bool hudNow = false;
            double hudMs = 0;
            _hudTimer += delta;
            bool hudAllowed = _s.Hud || (_phase != Phase.Warmup && _phase != Phase.Measuring);
            if (_hudTimer >= 0.25 && hudAllowed)
            {
                _hudTimer = 0;
                long h0 = Stopwatch.GetTimestamp();
                UpdateHud();
                hudMs = Stopwatch.GetElapsedTime(h0).TotalMilliseconds;
                hudNow = true;
            }

            // 評価のスクリプト自身の時間（カメラ・数を取る・画面の数字）。測りの重さが結果を乱していないかを見るため
            if (measuring && _phase == Phase.Measuring)
            {
                double scriptMs = _scriptClock.Elapsed.TotalMilliseconds;
                _procMs.Add(scriptMs);
                if (_s.FrameLog)
                {
                    long alloc = GC.GetAllocatedBytesForCurrentThread();
                    _frameRows.Add(new FrameRow(_phaseTime, frameMs, _cpuMs[^1], _gpuMs[^1], _drawCalls[^1], _yawDeg,
                        GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), alloc - _allocPrev,
                        hudNow, hudMs, scriptMs));
                    _allocPrev = alloc;
                }
            }
        }

        void WriteFrameLog(string dir, string stamp)
        {
            if (!_s.FrameLog || _frameRows.Count == 0) return;
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder("i,t,frame_ms,cpu_render_ms,gpu_ms,draw_calls,yaw_deg,gc0,gc1,gc2,alloc_bytes,hud,hud_ms,script_ms\n");
            for (int i = 0; i < _frameRows.Count; i++)
            {
                var r = _frameRows[i];
                sb.Append(string.Format(inv, "{0},{1:0.0000},{2:0.000},{3:0.000},{4:0.000},{5:0},{6:0.00},{7},{8},{9},{10},{11},{12:0.000},{13:0.000}\n",
                    i, r.T, r.FrameMs, r.CpuMs, r.GpuMs, r.Draws, r.Yaw, r.Gc0, r.Gc1, r.Gc2, r.AllocBytes, r.Hud ? 1 : 0, r.HudMs, r.ScriptMs));
            }
            File.WriteAllText(Path.Combine(dir, $"eval_{stamp}_frames.csv"), sb.ToString(), new UTF8Encoding(false));
        }

        void FinishMeasure()
        {
            _phase = Phase.Done;
            _pipeAtEnd = PipelineCompilations();
            try { _resultPath = WriteResult(); }
            catch (Exception e)
            {
                _lastError = "結果を書けませんでした: " + e.Message;
                GD.PushError(_lastError);
            }
            UpdateHud();
            if (_s.QuitWhenDone) GetTree().Quit();
        }

        // ───────── カメラ ─────────

        void ResetCamera()
        {
            _distance = _fitDistance * _s.Zoom;
            PlaceCamera();
        }

        void PlaceCamera()
        {
            var yaw = Mathf.DegToRad(_yawDeg);
            var pitch = Mathf.DegToRad(_pitchDeg);
            var dir = new Vector3(Mathf.Sin(yaw) * Mathf.Cos(pitch), Mathf.Sin(pitch), Mathf.Cos(yaw) * Mathf.Cos(pitch));
            _camera.Position = _center + dir * _distance;
            _camera.LookAt(_center, Vector3.Up);
        }

        public override void _UnhandledInput(InputEvent e)
        {
            if (_phase is Phase.Choosing or Phase.Loading) return;

            // 触って確かめる形：KMX と同じ操作。評価用のキーは KMX で使っていない Space・C・H だけ
            if (_kmxCam != null)
            {
                if (e is InputEventKey { Pressed: true, Echo: false } ek)
                {
                    switch (ek.Keycode)
                    {
                        case Key.Space: _auto = !_auto; return;
                        case Key.C:
                            if (_culler != null) { _culler.Apply(!_culler.On); UpdateHud(); }
                            return;
                        case Key.H:
                            if (_hudPanel != null) _hudPanel.Visible = !_hudPanel.Visible;
                            return;
                    }
                }
                _kmxCam.HandleInput(e);
                return;
            }

            if (e is InputEventMouseButton mb)
            {
                if (mb.ButtonIndex == MouseButton.Left) _dragging = mb.Pressed;
                else if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelUp) Zoom(0.9f);
                else if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelDown) Zoom(1f / 0.9f);
            }
            else if (e is InputEventMouseMotion mm && _dragging)
            {
                Touch();
                _auto = false;
                _yawDeg -= mm.Relative.X * 0.3f;
                _pitchDeg = Mathf.Clamp(_pitchDeg + mm.Relative.Y * 0.3f, -89f, 89f);
                PlaceCamera();
            }
            else if (e is InputEventKey { Pressed: true, Echo: false } k)
            {
                switch (k.Keycode)
                {
                    case Key.Space:
                        _auto = !_auto;
                        if (!_auto) Touch();
                        break;
                    case Key.R: if (!_s.Explore) BeginWarmup(); break;
                    case Key.C:
                        if (_culler != null) { _culler.Apply(!_culler.On); UpdateHud(); }
                        break;
                    case Key.H:
                        if (_hudPanel != null) _hudPanel.Visible = !_hudPanel.Visible;
                        break;
                    case Key.F: ResetCamera(); break;
                }
            }
        }

        void Zoom(float f)
        {
            Touch();
            _distance = Mathf.Clamp(_distance * f, _radius * 0.05f, _fitDistance * 4f);
            PlaceCamera();
        }

        // 測っている間に手で動かしたら印を付ける（同じ条件ではなくなるため）
        void Touch()
        {
            if (_phase is Phase.Warmup or Phase.Measuring) _manualTouched = true;
        }

        // ───────── 表示 ─────────

        void UpdateHud()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"KMX Godot 評価   {Engine.GetVersionInfo()["string"]}   {RenderingServer.GetVideoAdapterName()}");
            sb.AppendLine($"描画: {RenderingMethod()}   深度の前処理: {(DepthPrepassOn() ? "入" : "切")}   線: {_s.LineMode}   垂直同期: {(_s.Vsync ? "入" : "切")}   影: {(_s.Shadow ? "入" : "切")}   " +
                          $"画面: {GetViewport().GetVisibleRect().Size.X:0}×{GetViewport().GetVisibleRect().Size.Y:0}");
            sb.AppendLine($"GLB: {_files.Count} 個 / {_loads.Sum(l => l.Bytes) / 1048576.0:0.0} MB" +
                          (_loads.Any(l => l.Error != null) ? $"   読めなかった: {_loads.Count(l => l.Error != null)} 個" : ""));

            if (_phase >= Phase.Warmup)
            {
                sb.AppendLine($"読み込み時間（最初に描けるまで）: {_firstFrameMs / 1000.0:0.000} 秒" +
                              $"   （読む {_loads.Sum(l => l.AppendMs) / 1000.0:0.000} 秒・場面を作る {_loads.Sum(l => l.GenerateMs) / 1000.0:0.000} 秒）");
                sb.AppendLine($"部品の表示: {_meshInstances:N0}   メッシュ: {_uniqueMeshes:N0}   面の組: {_surfaces:N0}   材質: {_materials:N0}" +
                              $"（GLB の中 {_loads.Sum(l => l.GltfMaterials):N0}）   色の付け方: {LookSummary()}");
                if (_outlierCount > 0) sb.AppendLine($"本体から離れている部品: {_outlierCount} 個（ログと JSON の outliers）");
                foreach (var p in _probes)
                    sb.AppendLine($"部品の位置 {p["name"]}: " + (p.TryGetValue("position", out var pos)
                        ? $"({string.Join(", ", ((double[])pos).Select(v => v.ToString("0.0000")))}) m" +
                          $"  向き ({string.Join(", ", ((double[])p["euler_deg"]).Select(v => v.ToString("0.00")))})°"
                        : "見つからない"));
                sb.AppendLine($"三角形（場面の全部）: {_sceneTriangles:N0}   線分: {_sceneLineSegments:N0}（線: {(_s.Lines ? "描く" : "描かない")}）");
                sb.AppendLine($"GLB の中: ノード {_gltf.Nodes:N0}  メッシュ {_gltf.Meshes:N0}  プリミティブ {_gltf.Prims:N0}（三角 {_gltf.TriPrims:N0}・線 {_gltf.LinePrims:N0}）延べ {_gltf.PrimsInst:N0}" +
                              $"   三角形 {_gltf.TriUnique:N0}／延べ {_gltf.TriInst:N0}   線分 {_gltf.LineUnique:N0}／延べ {_gltf.LineInst:N0}");

                // プロセスのメモリを読むのは重い（1 回 数十 ms）ので、慣らし・測っている間は読み込み直後の値を出す
                // 触って確かめる形（--explore）では、引っかかりにならないように読まない
                if (_phase is not (Phase.Warmup or Phase.Measuring) && !_s.Explore) _memHud = MemSnap.Take();
                var now = _memHud ?? _memAfterLoad;
                sb.AppendLine($"メモリ  プロセス: {Mb(now.ProcessPrivate)}（読み込みで +{Mb(_memAfterLoad.ProcessPrivate - _memBefore.ProcessPrivate)}）" +
                              $"   Godot 静的: {Mb((long)now.GodotStatic)}（最大 {Mb((long)now.GodotStaticPeak)}）" +
                              $"   ビデオ: {Mb((long)now.VideoMem)}");

                sb.AppendLine($"fps: {Performance.GetMonitor(Performance.Monitor.TimeFps):0}" +
                              $"   描画呼び出し: {Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):N0}" +
                              $"   描いた三角形: {Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame):N0}" +
                              $"   描いた物: {Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame):N0}");
                var ft = FrameTimes();
                sb.AppendLine($"1 フレーム  CPU（描画）: {ft.cpu:0.00} ms   GPU: {ft.gpu:0.00} ms" +
                              $"   メッシュの使い回し: {(MeshShared ? "できている" : "できていない")}（固有 {_uniqueMeshes:N0}／GLB {_gltf.Meshes:N0}）");
                if (_hiddenList != null)
                    sb.AppendLine($"隠す部品の一覧: 当たった行 {_hiddenList.MatchedPaths.Count:N0}/{_hiddenList.Lines:N0}   外した 部品 {_hiddenList.RemovedInstances:N0}・三角形 {_hiddenList.RemovedTriangles:N0}・線分 {_hiddenList.RemovedLineSegments:N0}" +
                                  $"   残り 部品 {_meshInstances:N0}・三角形 {_sceneTriangles:N0}・線分 {_sceneLineSegments:N0}");
                if (_hidden != null)
                    sb.AppendLine($"KMX の非表示: 隠した {_hidden.HiddenNodes:N0}（行 {_hidden.RowsUsed}/{_hidden.RowsTotal}・動作モデルなので残した {_hidden.KeptMotionModels}）" +
                                  $"   見えている部品 {_visibleInstances:N0}（固有のメッシュ {_visibleUniqueMeshes:N0}）・三角形 {_visibleTriangles:N0}");
                if (_merger != null)
                    sb.AppendLine($"固定部をくっつける: {_mergeMode}   メッシュ {_merger.MergedMeshes:N0}（面 {_merger.MergedSurfaces:N0}）・頂点 {_merger.MergedVertices:N0}" +
                                  $"（元の使い回しの頂点 {_merger.SourceUniqueVertices:N0}）   元の部品 {_merger.SourceInstances:N0}   作る時間 {_mergeMs:0} ms");
                if (_memAfterFree.HasValue && _memBeforeFree.HasValue)
                    sb.AppendLine($"読み込みのデータを捨てた: プロセス {Mb(_memBeforeFree.Value.ProcessPrivate)} → {Mb(_memAfterFree.Value.ProcessPrivate)}" +
                                  $"   Godot 静的 {Mb((long)_memBeforeFree.Value.GodotStatic)} → {Mb((long)_memAfterFree.Value.GodotStatic)}");
                if (_batcher != null)
                    sb.AppendLine($"まとめて描く: {_batchMode}   MultiMesh {_batcher.MultiMeshes:N0}（インスタンス {_batcher.BatchedInstances:N0}）・1 つずつ {_batcher.SingleInstances:N0}" +
                                  $"   可動部: {MovableSourceText()} 根 {_mover?.Count ?? _movableRoots.Count:N0}・ノード {_movableNodes:N0}・部品 {_batcher.MovableInstances:N0}" +
                                  $"   動かす: {(_mover != null ? "する" : "しない")}   作る時間 {_batchBuildMs:0} ms");
            }

            switch (_phase)
            {
                case Phase.Loading: sb.AppendLine("読み込み中…"); break;
                case Phase.Warmup: sb.AppendLine($"測る前の慣らし {_phaseTime:0.0} / {_s.WarmupSec:0} 秒"); break;
                case Phase.Measuring: sb.AppendLine($"測っています {_phaseTime:0.0} / {_s.MeasureSec:0} 秒（{_s.OrbitDegPerSec:0.#} 度/秒で回す）"); break;
                case Phase.Done when _s.Explore:
                    sb.AppendLine("触って確かめる形（測りません）");
                    break;
                case Phase.Done:
                    var st = FrameStats();
                    sb.AppendLine($"結果  平均 {st.avgFps:0.0} fps   1% low {st.low1Fps:0.0} fps   描画呼び出し 平均 {Avg(_drawCalls):N0}" +
                                  (_manualTouched ? "   （手で動かしたので比べる数字には使わない）" : ""));
                    var (c, cw) = MsStats(_cpuMs);
                    var (g, gw) = MsStats(_gpuMs);
                    var (p, pw) = MsStats(_procMs);
                    sb.AppendLine($"      CPU（描画） 平均 {c:0.00} ms・遅い 1% {cw:0.00} ms   GPU 平均 {g:0.00} ms・遅い 1% {gw:0.00} ms   評価のスクリプト 平均 {p:0.00} ms・遅い 1% {pw:0.00} ms");
                    if (_resultPath != "") sb.AppendLine($"書いた所: {_resultPath}");
                    break;
            }
            if (_culler != null && _phase >= Phase.Warmup)
            {
                var (h, t, l) = _culler.Count(_camera.GlobalPosition);
                sb.AppendLine($"小さい部品を描かない（画面の高さの {_s.SmallCullPct:0.##}% 未満）: {(_culler.On ? "入" : "切")}" +
                              $"   今 描かない部品 {h:N0} / {_culler.TotalParts:N0}   描く三角形 {t:N0}・線分 {l:N0}");
            }
            if (_lastError != "") sb.AppendLine(_lastError);
            if (_kmxCam != null)
                sb.Append("KMX と同じ操作: 右ドラッグ＝回す  中ドラッグ・2 本指＝平行に動かす  ホイール・ピンチ＝前後  R＝最初の位置  O＝回転中心を最初のカメラの位置に  F＝回転中心へ寄る" +
                          "\n評価用: Space＝自動で回す 入/切" + (_culler != null ? "  C＝小さい部品を描かない 入/切" : "") + "  H＝この表示 入/切");
            else
                sb.Append("左ドラッグ＝回す  ホイール＝寄る  Space＝自動で回す 入/切  F＝全体" +
                          (_culler != null ? "  C＝小さい部品を描かない 入/切" : "") + "  H＝この表示 入/切  R＝測り直す");
            _hud.Text = sb.ToString().Replace("\r\n", "\n");
        }

        // kmxtool（全部 KMXTool の GLB）・gltf（全部 GLB の材質のまま）・mixed（混ざっている）
        string LookSummary()
        {
            var looks = _loads.Where(l => l.Look != null).Select(l => l.Look).Distinct().ToList();
            return looks.Count == 0 ? "-" : looks.Count == 1 ? looks[0] : "mixed";
        }

        // 同じ glTF のメッシュを使うノードが、Godot でも 1 つのメッシュのリソースを共有しているか
        // （固有のメッシュの数が GLB のメッシュの数を超えていなければ、複製していない）
        bool MeshShared => _gltf.Meshes > 0 && _uniqueMeshes <= _gltf.Meshes;

        static string Mb(long bytes) => $"{bytes / 1048576.0:N0} MB";
        static double Avg(List<double> v) => v.Count == 0 ? 0 : v.Average();

        MemSnap? _memHud;

        // 前のフレームの CPU の描画（フレームの準備＋ビューポート）と GPU の時間（ms）。
        // Performance の TIME_PROCESS は 1 秒に 1 回しか替わらないので、1 フレームずつには使わない
        (double cpu, double gpu) FrameTimes()
        {
            var rid = GetViewport().GetViewportRid();
            return (RenderingServer.GetFrameSetupTimeCpu() + RenderingServer.ViewportGetMeasuredRenderTimeCpu(rid),
                    RenderingServer.ViewportGetMeasuredRenderTimeGpu(rid));
        }

        // 平均と、遅い方の 1%（いちばん遅いフレームから 1% の数の平均。fps の 1% low と同じ取り方）
        static (double avg, double worst1) MsStats(List<double> v)
        {
            if (v.Count == 0) return (0, 0);
            int n = Math.Max(1, v.Count / 100);
            return (v.Average(), v.OrderByDescending(x => x).Take(n).Average());
        }

        (double avgFps, double low1Fps, double avgMs, double maxMs) FrameStats()
        {
            if (_frameMs.Count == 0) return (0, 0, 0, 0);
            var total = _frameMs.Sum();
            var sorted = _frameMs.OrderByDescending(x => x).ToList();
            int n = Math.Max(1, sorted.Count / 100);
            var worst = sorted.Take(n).Average();
            return (_frameMs.Count * 1000.0 / total, 1000.0 / worst, total / _frameMs.Count, sorted[0]);
        }

        // ───────── 書き出し ─────────

        string WriteResult()
        {
            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var st = FrameStats();
            var now = MemSnap.Take();
            var size = GetViewport().GetVisibleRect().Size;

            var result = new Dictionary<string, object>
            {
                ["time"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                ["engine"] = "Godot " + Engine.GetVersionInfo()["string"],
                ["renderer"] = RenderingMethod(),
                ["depth_prepass"] = DepthPrepassOn(),
                ["line_mode"] = _s.LineMode,
                ["line_gray"] = _s.LineMode == "opaque" ? _s.LineGray : -1,
                ["gpu"] = RenderingServer.GetVideoAdapterName(),
                ["gpu_driver"] = RenderingServer.GetVideoAdapterVendor() + " " + RenderingServer.GetVideoAdapterApiVersion(),
                ["cpu"] = OS.GetProcessorName(),
                ["screen"] = $"{size.X:0}x{size.Y:0}",
                ["vsync"] = _s.Vsync,
                ["shadow"] = _s.Shadow,
                ["manual"] = _manualTouched,
                ["orbit_deg_per_sec"] = _s.OrbitDegPerSec,
                ["pitch_deg"] = _s.PitchDeg,
                ["zoom"] = _s.Zoom,
                ["warmup_sec"] = _s.WarmupSec,
                ["measure_sec"] = _s.MeasureSec,
                ["files"] = _loads.Select(l => new Dictionary<string, object>
                {
                    ["path"] = l.Path,
                    ["bytes"] = l.Bytes,
                    ["append_ms"] = Math.Round(l.AppendMs, 1),
                    ["generate_ms"] = Math.Round(l.GenerateMs, 1),
                    ["error"] = l.Error,
                    ["look"] = l.Look,
                    ["gltf_materials"] = l.GltfMaterials,
                    ["strip_lines_ms"] = Math.Round(l.StripLinesMs, 1),
                }).ToList(),
                ["load_first_frame_ms"] = Math.Round(_firstFrameMs, 1),
                ["load_append_ms"] = Math.Round(_loads.Sum(l => l.AppendMs), 1),
                ["load_generate_ms"] = Math.Round(_loads.Sum(l => l.GenerateMs), 1),
                ["mesh_instances"] = _meshInstances,
                ["unique_meshes"] = _uniqueMeshes,
                ["surfaces"] = _surfaces,
                ["look"] = LookSummary(),
                ["materials"] = _materials,
                ["gltf_materials"] = _loads.Sum(l => l.GltfMaterials),
                ["lines"] = _s.Lines,
                ["gltf_counts"] = _gltf.ToDict(),
                ["scene_nodes"] = _sceneNodes,
                ["scene_line_segments"] = _sceneLineSegments,
                ["probes"] = _probes,
                ["outlier_count"] = _outlierCount,
                ["outliers"] = _outliers,
                ["scene_triangles"] = _sceneTriangles,
                ["mem_before"] = MemDict(_memBefore),
                ["mem_after_load"] = MemDict(_memAfterLoad),
                ["mem_end"] = MemDict(now),
                ["frames"] = _frameMs.Count,
                ["fps_avg"] = Math.Round(st.avgFps, 2),
                ["fps_1pct_low"] = Math.Round(st.low1Fps, 2),
                ["frame_ms_avg"] = Math.Round(st.avgMs, 3),
                ["frame_ms_max"] = Math.Round(st.maxMs, 3),
                ["draw_calls_avg"] = Math.Round(Avg(_drawCalls), 1),
                ["draw_calls_max"] = _drawCalls.Count == 0 ? 0 : _drawCalls.Max(),
                ["drawn_triangles_avg"] = Math.Round(Avg(_primitives), 0),
                ["drawn_objects_avg"] = Math.Round(Avg(_objects), 1),
                ["cpu_render_ms_avg"] = Math.Round(MsStats(_cpuMs).avg, 3),
                ["cpu_render_ms_1pct"] = Math.Round(MsStats(_cpuMs).worst1, 3),
                ["gpu_ms_avg"] = Math.Round(MsStats(_gpuMs).avg, 3),
                ["gpu_ms_1pct"] = Math.Round(MsStats(_gpuMs).worst1, 3),
                ["script_ms_avg"] = Math.Round(MsStats(_procMs).avg, 3),
                ["script_ms_1pct"] = Math.Round(MsStats(_procMs).worst1, 3),
                ["hidden_list"] = _s.HiddenList,
                ["hidden_list_lines"] = _hiddenList?.Lines ?? 0,
                ["hidden_list_matched_lines"] = _hiddenList?.MatchedPaths.Count ?? 0,
                ["hidden_removed_roots"] = _hiddenList?.RemovedRoots ?? 0,
                ["hidden_removed_nodes"] = _hiddenList?.RemovedNodes ?? 0,
                ["hidden_removed_instances"] = _hiddenList?.RemovedInstances ?? 0,
                ["hidden_removed_triangles"] = _hiddenList?.RemovedTriangles ?? 0,
                ["hidden_removed_line_segments"] = _hiddenList?.RemovedLineSegments ?? 0,
                ["kmx_moving_units_removed_by_hidden"] = _matchedRemoved,
                ["kmx_hidden"] = _s.KmxHidden,
                ["kmx_hidden_rows_total"] = _hidden?.RowsTotal ?? 0,
                ["kmx_hidden_rows_used"] = _hidden?.RowsUsed ?? 0,
                ["kmx_hidden_nodes"] = _hidden?.HiddenNodes ?? 0,
                ["kmx_hidden_kept_motion_models"] = _hidden?.KeptMotionModels ?? 0,
                ["kmx_hide_ms"] = Math.Round(_hideMs, 1),
                ["visible_instances"] = _visibleInstances,
                ["visible_unique_meshes"] = _visibleUniqueMeshes,
                ["visible_triangles"] = _visibleTriangles,
                ["free_gltf"] = _s.FreeGltf,
                ["mem_before_free"] = _memBeforeFree.HasValue ? MemDict(_memBeforeFree.Value) : null,
                ["mem_after_free"] = _memAfterFree.HasValue ? MemDict(_memAfterFree.Value) : null,
                ["merge_static"] = _mergeMode,
                ["merge_cell_m"] = _s.MergeCell,
                ["merge_ms"] = Math.Round(_mergeMs, 1),
                ["merged_meshes"] = _merger?.MergedMeshes ?? 0,
                ["merged_surfaces"] = _merger?.MergedSurfaces ?? 0,
                ["merged_vertices"] = _merger?.MergedVertices ?? 0,
                ["merged_triangles"] = _merger?.MergedTriangles ?? 0,
                ["merged_line_segments"] = _merger?.MergedLineSegments ?? 0,
                ["merge_source_instances"] = _merger?.SourceInstances ?? 0,
                ["merge_source_surfaces"] = _merger?.SourceSurfaces ?? 0,
                ["merge_source_unique_vertices"] = _merger?.SourceUniqueVertices ?? 0,
                ["batch"] = _batchMode,
                ["move"] = _mover != null,
                ["multimeshes"] = _batcher?.MultiMeshes ?? 0,
                ["batched_instances"] = _batcher?.BatchedInstances ?? 0,
                ["single_instances"] = _batcher?.SingleInstances ?? 0,
                ["batch_build_ms"] = Math.Round(_batchBuildMs, 1),
                ["movable_source"] = _movableSource,
                ["kmx_json"] = _s.KmxJson,
                ["kmx_units_total"] = _kmx?.UnitsTotal ?? 0,
                ["kmx_moving_units"] = _kmx?.MovingUnits.Count ?? 0,
                ["kmx_moving_units_matched"] = _matchedUnits.Count,
                ["kmx_match_ms"] = Math.Round(_matchMs, 1),
                ["movable_roots"] = _mover?.Count ?? _movableRoots.Count,
                ["movable_nodes"] = _movableNodes,
                ["movable_instances"] = _batcher?.MovableInstances ?? 0,
                ["movable_in_batches"] = _batcher?.MovableInBatches ?? 0,
                ["move_ms_avg"] = Math.Round(MsStats(_moveMs).avg, 3),
                ["move_ms_1pct"] = Math.Round(MsStats(_moveMs).worst1, 3),
                ["matched_units"] = _matchedUnits,
                ["kmx_moving_units_unmatched"] = _kmx == null ? new List<string>() :
                    _kmx.MovingUnits.Select(u => $"{u.Name}（{u.Acts}）group={u.Group} model={u.Model}")
                        .Where(t => !_matchedUnits.Any(m => m.StartsWith(t.Substring(0, t.IndexOf('）') + 1)))).ToList(),
                ["mesh_shared"] = MeshShared,
                ["mesh_instances_per_unique"] = _uniqueMeshes == 0 ? 0 : Math.Round((double)_meshInstances / _uniqueMeshes, 2),
                ["max_fps"] = Engine.MaxFps,
                ["hud"] = _s.Hud,
                ["hud_sys_font"] = _s.HudSysFont,
                ["sky_light_only"] = _s.SkyLightOnly,
                ["optimize_indices"] = _s.OptimizeIndices,
                ["optimize_indices_ms"] = Math.Round(_optimizeMs, 1),
                ["optimized_surfaces"] = _optimizedSurfaces,
                ["small_cull"] = _culler?.On ?? false,
                ["small_cull_pct"] = _s.SmallCullPct,
                ["small_cull_distance_per_m"] = Math.Round(_culler?.Factor ?? 0, 2),
                ["small_cull_items"] = _culler?.Items.Count ?? 0,
                ["small_cull_total_parts"] = _culler?.TotalParts ?? 0,
                ["small_cull_total_triangles"] = _culler?.TotalTris ?? 0,
                ["small_cull_total_line_segments"] = _culler?.TotalLines ?? 0,
                ["small_cull_hidden_parts_avg"] = Math.Round(Avg(_cullHidden), 1),
                ["small_cull_drawn_triangles_avg"] = Math.Round(Avg(_cullTris)),
                ["small_cull_drawn_line_segments_avg"] = Math.Round(Avg(_cullLines)),
                ["merged_groups"] = _merger?.Groups.Count ?? 0,
                ["pipeline_compilations_total"] = PipeDict(_pipeAtEnd),
                ["pipeline_compilations_while_measuring"] = PipeDict(_pipeAtEnd.Zip(_pipeAtStart, (a, b) => a - b).ToArray()),
                ["frame_log"] = _s.FrameLog,
                ["msaa"] = GetViewport().Msaa3D.ToString(),
                ["screen_space_aa"] = GetViewport().ScreenSpaceAA.ToString(),
                ["taa"] = GetViewport().UseTaa,
                ["render_scale"] = GetViewport().Scaling3DScale,
            };

            WriteFrameLog(dir, stamp);
            var jsonPath = Path.Combine(dir, $"eval_{stamp}.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(result, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }), new UTF8Encoding(false));

            // 何回も測った分を並べて見られるように、1 回 1 行の CSV にも足す
            var csvPath = Path.Combine(dir, "eval_results.csv");
            const string header =
                "time,engine,gpu,screen,look,lines,vsync,shadow,manual,files,file_mb,load_first_frame_ms,load_append_ms,load_generate_ms," +
                "mesh_instances,unique_meshes,gltf_meshes,mesh_shared,materials,scene_triangles,scene_line_segments," +
                "proc_private_mb_after_load,proc_private_delta_mb,godot_static_mb,godot_static_peak_mb,video_mb," +
                "fps_avg,fps_1pct_low,frame_ms_max,cpu_render_ms_avg,cpu_render_ms_1pct,gpu_ms_avg,gpu_ms_1pct,script_ms_avg,script_ms_1pct," +
                "draw_calls_avg,drawn_triangles_avg,kmx_hidden_nodes,visible_instances,visible_unique_meshes,visible_triangles," +
                "free_gltf,proc_private_mb_before_free,proc_private_mb_after_free,godot_static_mb_before_free,godot_static_mb_after_free,video_mb_after_free," +
                "merge_static,merge_ms,merged_meshes,merged_surfaces,merged_vertices," +
                "batch,move,multimeshes,batched_instances,single_instances,batch_build_ms," +
                "movable_source,movable_roots,movable_instances,move_ms_avg,move_ms_1pct," +
                "renderer,depth_prepass,line_mode,hud,proc_private_mb_end,sky_light_only,optimize_indices,optimize_indices_ms,pipeline_compilations_measuring," +
                "small_cull,small_cull_hidden_parts_avg,small_cull_total_parts,small_cull_drawn_triangles_avg,small_cull_drawn_line_segments_avg,max_fps,first_file";
            // 列が変わった古い CSV は名前を変えて残し、新しく書き始める
            if (File.Exists(csvPath))
            {
                string first;
                using (var r = new StreamReader(csvPath)) first = r.ReadLine();
                if (first != header) File.Move(csvPath, Path.Combine(dir, $"eval_results_old_{stamp}.csv"));
            }
            bool newFile = !File.Exists(csvPath);
            var inv = CultureInfo.InvariantCulture;
            using (var w = new StreamWriter(csvPath, append: true, new UTF8Encoding(true)))
            {
                if (newFile) w.WriteLine(header);
                string F(double v, string f) => v.ToString(f, inv);
                string[] cols =
                {
                    (string)result["time"], (string)result["engine"], Csv(RenderingServer.GetVideoAdapterName()), (string)result["screen"],
                    LookSummary(), _s.Lines ? "1" : "0",
                    _s.Vsync ? "1" : "0", _s.Shadow ? "1" : "0", _manualTouched ? "1" : "0",
                    _loads.Count.ToString(inv), (_loads.Sum(l => l.Bytes) / 1048576.0).ToString("0.00", inv),
                    _firstFrameMs.ToString("0.0", inv), _loads.Sum(l => l.AppendMs).ToString("0.0", inv), _loads.Sum(l => l.GenerateMs).ToString("0.0", inv),
                    _meshInstances.ToString(inv), _uniqueMeshes.ToString(inv), _gltf.Meshes.ToString(inv), MeshShared ? "1" : "0",
                    _materials.ToString(inv), _sceneTriangles.ToString(inv), _sceneLineSegments.ToString(inv),
                    (_memAfterLoad.ProcessPrivate / 1048576.0).ToString("0.0", inv),
                    ((_memAfterLoad.ProcessPrivate - _memBefore.ProcessPrivate) / 1048576.0).ToString("0.0", inv),
                    (now.GodotStatic / 1048576.0).ToString("0.0", inv), (now.GodotStaticPeak / 1048576.0).ToString("0.0", inv),
                    (now.VideoMem / 1048576.0).ToString("0.0", inv),
                    st.avgFps.ToString("0.00", inv), st.low1Fps.ToString("0.00", inv), st.maxMs.ToString("0.000", inv),
                    F(MsStats(_cpuMs).avg, "0.000"), F(MsStats(_cpuMs).worst1, "0.000"),
                    F(MsStats(_gpuMs).avg, "0.000"), F(MsStats(_gpuMs).worst1, "0.000"),
                    F(MsStats(_procMs).avg, "0.000"), F(MsStats(_procMs).worst1, "0.000"),
                    Avg(_drawCalls).ToString("0.0", inv), Avg(_primitives).ToString("0", inv),
                    (_hidden?.HiddenNodes ?? 0).ToString(inv), _visibleInstances.ToString(inv), _visibleUniqueMeshes.ToString(inv), _visibleTriangles.ToString(inv),
                    _s.FreeGltf ? "1" : "0",
                    _memBeforeFree.HasValue ? F(_memBeforeFree.Value.ProcessPrivate / 1048576.0, "0.0") : "",
                    _memAfterFree.HasValue ? F(_memAfterFree.Value.ProcessPrivate / 1048576.0, "0.0") : "",
                    _memBeforeFree.HasValue ? F(_memBeforeFree.Value.GodotStatic / 1048576.0, "0.0") : "",
                    _memAfterFree.HasValue ? F(_memAfterFree.Value.GodotStatic / 1048576.0, "0.0") : "",
                    _memAfterFree.HasValue ? F(_memAfterFree.Value.VideoMem / 1048576.0, "0.0") : "",
                    _mergeMode, F(_mergeMs, "0.0"), (_merger?.MergedMeshes ?? 0).ToString(inv), (_merger?.MergedSurfaces ?? 0).ToString(inv),
                    (_merger?.MergedVertices ?? 0).ToString(inv),
                    _batchMode, _mover != null ? "1" : "0",
                    (_batcher?.MultiMeshes ?? 0).ToString(inv), (_batcher?.BatchedInstances ?? 0).ToString(inv),
                    (_batcher?.SingleInstances ?? 0).ToString(inv), F(_batchBuildMs, "0.0"),
                    _movableSource, (_mover?.Count ?? _movableRoots.Count).ToString(inv), (_batcher?.MovableInstances ?? 0).ToString(inv),
                    F(MsStats(_moveMs).avg, "0.000"), F(MsStats(_moveMs).worst1, "0.000"),
                    RenderingMethod(), DepthPrepassOn() ? "1" : "0", _s.LineMode, _s.Hud ? "1" : "0", F(now.ProcessPrivate / 1048576.0, "0.0"),
                    _s.SkyLightOnly ? "1" : "0", _s.OptimizeIndices ? "1" : "0", F(_optimizeMs, "0.0"), (_pipeAtEnd.Sum() - _pipeAtStart.Sum()).ToString(inv),
                    _culler?.On == true ? "1" : "0", F(Avg(_cullHidden), "0.0"), (_culler?.TotalParts ?? 0).ToString(inv), F(Avg(_cullTris), "0"), F(Avg(_cullLines), "0"),
                    Engine.MaxFps.ToString(inv),
                    Csv(_files.FirstOrDefault() ?? ""),
                };
                w.WriteLine(string.Join(",", cols));
            }

            // 何が映っていたかを後で確かめられるように、終わった時の画面も残す
            GetViewport().GetTexture().GetImage()?.SavePng(Path.Combine(dir, $"eval_{stamp}.png"));

            GD.Print($"[KMX 評価] 書きました: {jsonPath}");
            return jsonPath;
        }

        static Dictionary<string, object> MemDict(MemSnap m) => new()
        {
            ["process_private_mb"] = Math.Round(m.ProcessPrivate / 1048576.0, 1),
            ["process_working_set_mb"] = Math.Round(m.ProcessWorkingSet / 1048576.0, 1),
            ["godot_static_mb"] = Math.Round(m.GodotStatic / 1048576.0, 1),
            ["godot_static_peak_mb"] = Math.Round(m.GodotStaticPeak / 1048576.0, 1),
            ["video_mb"] = Math.Round(m.VideoMem / 1048576.0, 1),
            ["managed_heap_mb"] = Math.Round(m.ManagedHeap / 1048576.0, 1),
        };

        static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
