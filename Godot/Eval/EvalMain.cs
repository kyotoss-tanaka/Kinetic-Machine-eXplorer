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

            BuildWorld();
            BuildUi();

            _files = _s.ResolveFiles();
            if (_files.Count == 0) OpenChooser();
            else StartLoad();
        }

        // ───────── 場面の用意 ─────────

        void BuildWorld()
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
            AddChild(new WorldEnvironment { Environment = env });

            var sun = new DirectionalLight3D { ShadowEnabled = _s.Shadow, LightEnergy = 0.9f };
            AddChild(sun);
            sun.LookAtFromPosition(new Vector3(3.5f, 6.5f, 7f), Vector3.Zero, Vector3.Up);

            _modelRoot = new Node3D { Name = "Model" };
            AddChild(_modelRoot);

            _camera = new Camera3D { Fov = 60, Current = true };
            AddChild(_camera);
        }

        void BuildUi()
        {
            var layer = new CanvasLayer();
            AddChild(layer);

            var panel = new PanelContainer { Position = new Vector2(8, 8) };
            var style = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.6f) };
            style.SetContentMarginAll(8);
            panel.AddThemeStyleboxOverride("panel", style);
            layer.AddChild(panel);

            _hud = new Label();
            _hud.AddThemeFontSizeOverride("font_size", 15);
            _hud.AddThemeColorOverride("font_color", Colors.White);
            panel.AddChild(_hud);
            _hud.Text = "準備中…";
        }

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

            var total = Stopwatch.StartNew();
            foreach (var path in _files)
            {
                var fl = new FileLoad { Path = path };
                _loads.Add(fl);
                try { fl.Bytes = new FileInfo(path).Length; } catch { }

                var sw = Stopwatch.StartNew();
                var doc = new GltfDocument();
                var state = new GltfState();
                var err = doc.AppendFromFile(path, state);
                fl.AppendMs = sw.Elapsed.TotalMilliseconds;
                if (err != Error.Ok)
                {
                    fl.Error = err.ToString();
                    GD.PushError($"GLB を読めませんでした: {path} ({err})");
                    continue;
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
                if (CadLook.IsKmxToolGlb(state))
                {
                    fl.Look = "kmxtool";
                    sw.Restart();
                    CadLook.Apply(node, state);
                    fl.GenerateMs += sw.Elapsed.TotalMilliseconds;
                }
                else fl.Look = "gltf";
                _modelRoot.AddChild(node);
            }

            // 全体が入る距離にカメラを置いてから、最初のフレームを待つ
            ComputeBounds();
            ResetCamera();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            _firstFrameMs = total.Elapsed.TotalMilliseconds;
            _loadTotalMs = _loads.Sum(l => l.AppendMs + l.GenerateMs);

            _memAfterLoad = MemSnap.Take();
            CountScene();
            Probe();

            if (_loads.All(l => l.Error != null))
            {
                _phase = Phase.Failed;
                _lastError = "どの GLB も読めませんでした";
                UpdateHud();
                return;
            }
            BeginWarmup();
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

        void CountScene()
        {
            var meshes = new HashSet<Mesh>();
            var mats = new HashSet<Material>();
            foreach (var mi in Walk(_modelRoot).OfType<MeshInstance3D>())
            {
                var mesh = mi.Mesh;
                if (mesh == null) continue;
                _meshInstances++;
                meshes.Add(mesh);
                int n = mesh.GetSurfaceCount();
                _surfaces += n;
                for (int i = 0; i < n; i++)
                {
                    _sceneTriangles += SurfaceTriangles(mesh, i);
                    var m = mi.GetActiveMaterial(i);
                    if (m != null) mats.Add(m);
                }
            }
            _uniqueMeshes = meshes.Count;
            _materials = mats.Count;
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
                }
                _probes.Add(d);
                GD.Print($"[KMX 評価] 部品の位置 {name}: " + (hits.Count == 0 ? "見つからない" :
                    $"位置 {hits[0].GlobalPosition}  向き(度) {hits[0].GlobalRotationDegrees}  同じ名前 {hits.Count} 個"));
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

        void BeginWarmup()
        {
            _phase = Phase.Warmup;
            _phaseTime = 0;
            _yawDeg = 0;
            _manualTouched = false;
            _auto = true;
            _distance = _fitDistance;
            _pitchDeg = _s.PitchDeg;
            _frameMs.Clear();
            _drawCalls.Clear();
            _primitives.Clear();
            _objects.Clear();
            _frameClock.Restart();
        }

        public override void _Process(double delta)
        {
            if (_phase == Phase.Warmup || _phase == Phase.Measuring || _phase == Phase.Done)
            {
                if (_auto) _yawDeg += _s.OrbitDegPerSec * (float)delta;
                PlaceCamera();
            }

            double frameMs = _frameClock.Elapsed.TotalMilliseconds;
            _frameClock.Restart();

            if (_phase == Phase.Warmup)
            {
                _phaseTime += delta;
                if (_phaseTime >= _s.WarmupSec)
                {
                    _phase = Phase.Measuring;
                    _phaseTime = 0;
                }
            }
            else if (_phase == Phase.Measuring)
            {
                _phaseTime += delta;
                _frameMs.Add(frameMs);
                _drawCalls.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame));
                _primitives.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame));
                _objects.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame));
                if (_phaseTime >= _s.MeasureSec) FinishMeasure();
            }

            _hudTimer += delta;
            if (_hudTimer >= 0.25)
            {
                _hudTimer = 0;
                UpdateHud();
            }
        }

        void FinishMeasure()
        {
            _phase = Phase.Done;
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
            _distance = _fitDistance;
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
                    case Key.R: BeginWarmup(); break;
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
            sb.AppendLine($"描画: Forward+   垂直同期: {(_s.Vsync ? "入" : "切")}   影: {(_s.Shadow ? "入" : "切")}   " +
                          $"画面: {GetViewport().GetVisibleRect().Size.X:0}×{GetViewport().GetVisibleRect().Size.Y:0}");
            sb.AppendLine($"GLB: {_files.Count} 個 / {_loads.Sum(l => l.Bytes) / 1048576.0:0.0} MB" +
                          (_loads.Any(l => l.Error != null) ? $"   読めなかった: {_loads.Count(l => l.Error != null)} 個" : ""));

            if (_phase >= Phase.Warmup)
            {
                sb.AppendLine($"読み込み時間（最初に描けるまで）: {_firstFrameMs / 1000.0:0.000} 秒" +
                              $"   （読む {_loads.Sum(l => l.AppendMs) / 1000.0:0.000} 秒・場面を作る {_loads.Sum(l => l.GenerateMs) / 1000.0:0.000} 秒）");
                sb.AppendLine($"部品の表示: {_meshInstances:N0}   メッシュ: {_uniqueMeshes:N0}   面の組: {_surfaces:N0}   材質: {_materials:N0}" +
                              $"（GLB の中 {_loads.Sum(l => l.GltfMaterials):N0}）   色の付け方: {LookSummary()}");
                foreach (var p in _probes)
                    sb.AppendLine($"部品の位置 {p["name"]}: " + (p.TryGetValue("position", out var pos)
                        ? $"({string.Join(", ", ((double[])pos).Select(v => v.ToString("0.0000")))}) m" +
                          $"  向き ({string.Join(", ", ((double[])p["euler_deg"]).Select(v => v.ToString("0.00")))})°"
                        : "見つからない"));
                sb.AppendLine($"三角形（場面の全部）: {_sceneTriangles:N0}");

                var now = MemSnap.Take();
                sb.AppendLine($"メモリ  プロセス: {Mb(now.ProcessPrivate)}（読み込みで +{Mb(_memAfterLoad.ProcessPrivate - _memBefore.ProcessPrivate)}）" +
                              $"   Godot 静的: {Mb((long)now.GodotStatic)}（最大 {Mb((long)now.GodotStaticPeak)}）" +
                              $"   ビデオ: {Mb((long)now.VideoMem)}");

                sb.AppendLine($"fps: {Performance.GetMonitor(Performance.Monitor.TimeFps):0}" +
                              $"   描画呼び出し: {Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):N0}" +
                              $"   描いた三角形: {Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame):N0}" +
                              $"   描いた物: {Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame):N0}");
            }

            switch (_phase)
            {
                case Phase.Loading: sb.AppendLine("読み込み中…"); break;
                case Phase.Warmup: sb.AppendLine($"測る前の慣らし {_phaseTime:0.0} / {_s.WarmupSec:0} 秒"); break;
                case Phase.Measuring: sb.AppendLine($"測っています {_phaseTime:0.0} / {_s.MeasureSec:0} 秒（{_s.OrbitDegPerSec:0.#} 度/秒で回す）"); break;
                case Phase.Done:
                    var st = FrameStats();
                    sb.AppendLine($"結果  平均 {st.avgFps:0.0} fps   1% low {st.low1Fps:0.0} fps   描画呼び出し 平均 {Avg(_drawCalls):N0}" +
                                  (_manualTouched ? "   （手で動かしたので比べる数字には使わない）" : ""));
                    if (_resultPath != "") sb.AppendLine($"書いた所: {_resultPath}");
                    break;
            }
            if (_lastError != "") sb.AppendLine(_lastError);
            sb.Append("左ドラッグ＝回す  ホイール＝寄る  Space＝自動で回す 入/切  R＝測り直す  F＝全体");
            _hud.Text = sb.ToString().Replace("\r\n", "\n");
        }

        // kmxtool（全部 KMXTool の GLB）・gltf（全部 GLB の材質のまま）・mixed（混ざっている）
        string LookSummary()
        {
            var looks = _loads.Where(l => l.Look != null).Select(l => l.Look).Distinct().ToList();
            return looks.Count == 0 ? "-" : looks.Count == 1 ? looks[0] : "mixed";
        }

        static string Mb(long bytes) => $"{bytes / 1048576.0:N0} MB";
        static double Avg(List<double> v) => v.Count == 0 ? 0 : v.Average();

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
                ["renderer"] = "Forward+",
                ["gpu"] = RenderingServer.GetVideoAdapterName(),
                ["gpu_driver"] = RenderingServer.GetVideoAdapterVendor() + " " + RenderingServer.GetVideoAdapterApiVersion(),
                ["cpu"] = OS.GetProcessorName(),
                ["screen"] = $"{size.X:0}x{size.Y:0}",
                ["vsync"] = _s.Vsync,
                ["shadow"] = _s.Shadow,
                ["manual"] = _manualTouched,
                ["orbit_deg_per_sec"] = _s.OrbitDegPerSec,
                ["pitch_deg"] = _s.PitchDeg,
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
                ["probes"] = _probes,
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
            };

            var jsonPath = Path.Combine(dir, $"eval_{stamp}.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(result, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }), new UTF8Encoding(false));

            // 何回も測った分を並べて見られるように、1 回 1 行の CSV にも足す
            var csvPath = Path.Combine(dir, "eval_results.csv");
            bool newFile = !File.Exists(csvPath);
            var inv = CultureInfo.InvariantCulture;
            using (var w = new StreamWriter(csvPath, append: true, new UTF8Encoding(true)))
            {
                if (newFile)
                    w.WriteLine("time,engine,gpu,screen,vsync,shadow,manual,files,file_mb,load_first_frame_ms,load_append_ms,load_generate_ms," +
                                "mesh_instances,scene_triangles,proc_private_mb_after_load,proc_private_delta_mb,godot_static_mb,godot_static_peak_mb,video_mb," +
                                "fps_avg,fps_1pct_low,frame_ms_max,draw_calls_avg,drawn_triangles_avg,first_file");
                string[] cols =
                {
                    (string)result["time"], (string)result["engine"], Csv(RenderingServer.GetVideoAdapterName()), (string)result["screen"],
                    _s.Vsync ? "1" : "0", _s.Shadow ? "1" : "0", _manualTouched ? "1" : "0",
                    _loads.Count.ToString(inv), (_loads.Sum(l => l.Bytes) / 1048576.0).ToString("0.00", inv),
                    _firstFrameMs.ToString("0.0", inv), _loads.Sum(l => l.AppendMs).ToString("0.0", inv), _loads.Sum(l => l.GenerateMs).ToString("0.0", inv),
                    _meshInstances.ToString(inv), _sceneTriangles.ToString(inv),
                    (_memAfterLoad.ProcessPrivate / 1048576.0).ToString("0.0", inv),
                    ((_memAfterLoad.ProcessPrivate - _memBefore.ProcessPrivate) / 1048576.0).ToString("0.0", inv),
                    (now.GodotStatic / 1048576.0).ToString("0.0", inv), (now.GodotStaticPeak / 1048576.0).ToString("0.0", inv),
                    (now.VideoMem / 1048576.0).ToString("0.0", inv),
                    st.avgFps.ToString("0.00", inv), st.low1Fps.ToString("0.00", inv), st.maxMs.ToString("0.000", inv),
                    Avg(_drawCalls).ToString("0.0", inv), Avg(_primitives).ToString("0", inv),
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
