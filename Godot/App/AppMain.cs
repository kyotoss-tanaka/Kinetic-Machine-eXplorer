using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using Kmx.Eval;
using Kmx.Shared;

namespace Kmx.App
{
    /// <summary>
    /// アプリの土台。起動の引数で渡したプロジェクトの JSON と GLB のフォルダを読み、評価の M3 と同じ見え方で描く：
    /// Mobile・固定部をくっつける・小さい部品を描かない・線は不透明の灰 0.15・ヘッドライトを空に入れない・索引の並べ替え。
    /// 可動部（ユニットの動作モデル）は部品のまま残す。非表示モデルは KMXTool が書き出す HiddenUnitInfo.json で隠す（KMX と同じ）。
    /// カメラの操作は KMX の写し（KmxCamera）。fps の上限は project.godot の 60（KMX の MainProcess.cs と同じ）。
    /// 起動は場面を指して行う（project.godot の main_scene は評価のまま）：
    ///   Godot --path Godot res://App/AppScene.tscn -- --project=... --glb-dir=... --hidden=...
    /// </summary>
    public partial class AppMain : Node3D
    {
        AppSettings _s;
        Node3D _modelRoot;
        Camera3D _camera;
        KmxCamera _kmxCam;
        Floor _floor;
        Label _hud;
        PanelContainer _hudPanel;
        bool _ready;
        string _error = "";

        KmxMovable _project;
        HiddenModels _hidden;
        Merger _merger;
        SmallCuller _culler;
        readonly List<(KmxMovable.Unit unit, Node3D node)> _movables = new();
        int _movableLost;   // 引けたが、非表示モデルの中だったので可動部にしなかった物
        int _glbCount, _glbFailed;
        double _loadMs;
        double _hudTimer;

        // 確かめ（--check-hidden）の結果
        int _checkExpected, _checkMatched, _checkExtra, _checkMissing;

        // 部品を選ぶ・部品ごとに隠す
        PartShader _partShader;
        Selection _selection;
        int _pickable;

        // 引けなかった可動部の訳（GLB をまたいだ数）
        readonly Dictionary<KmxMovable.Unit, (int model, int group, int under)> _probe = new();
        readonly HashSet<KmxMovable.Unit> _matchedAll = new();
        readonly List<string> _unmatched = new();
        readonly List<string> _testLog = new();

        public override void _Ready()
        {
            MeshQuantizationExtension.Register();
            _s = AppSettings.Load();
            CadScene.SetupViewport(GetViewport());

            _modelRoot = new Node3D { Name = "Model" };
            AddChild(_modelRoot);
            _camera = new Camera3D { Current = true };
            AddChild(_camera);
            _kmxCam = new KmxCamera(_camera);   // 画角・初期位置は KMX の Main Camera

            var world = new Node { Name = "World" };
            AddChild(world);
            CadScene.BuildUnityWorld(world, _camera, shadow: false, skyLightOnly: true);
            _floor = new Floor(world);   // 床（KMX の Floor）。部品ではないので Model の外に置く（くっつけない・隠さない）

            BuildUi();
            if (string.IsNullOrEmpty(_s.GlbDir))
            {
                _hud.Text = "GLB のフォルダが渡されていません（--glb-dir=フォルダ）";
                return;
            }
            Load();
        }

        void BuildUi()
        {
            var layer = new CanvasLayer();
            AddChild(layer);
            // 窓の上でもカメラを動かせるように、マウスを受けない
            _hudPanel = new PanelContainer { Position = new Vector2(8, 8), MouseFilter = Control.MouseFilterEnum.Ignore };
            var style = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.6f) };
            style.SetContentMarginAll(8);
            _hudPanel.AddThemeStyleboxOverride("panel", style);
            layer.AddChild(_hudPanel);

            _hud = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
            _hud.AddThemeFontSizeOverride("font_size", 15);
            _hud.AddThemeColorOverride("font_color", Colors.White);
            // 日本語の入った Windows の字体を直に指す（字体の代わりを毎回探すと、表示を替えた次のフレームが遅くなる）
            _hud.AddThemeFontOverride("font", new SystemFont { FontNames = ["Yu Gothic UI", "Meiryo UI", "MS Gothic"] });
            _hudPanel.AddChild(_hud);
            _hud.Text = "準備中…";
        }

        // ───────── 読み込み ─────────

        // 読み込みで止まった時は、画面に出す（--shot の時は閉じる。確かめで待ち続けないように）
        async void Load()
        {
            try { await LoadCore(); }
            catch (Exception e)
            {
                Fail("読み込みで止まりました: " + e.Message);
                GD.PushError(e.ToString());
                _ready = true;
                UpdateHud();
                if (_s.Shot) GetTree().Quit(1);
            }
        }

        async System.Threading.Tasks.Task LoadCore()
        {
            var files = _s.GlbFiles();
            _hud.Text = $"読み込み中…（GLB {files.Count} 個）";
            // 「読み込み中」を一度描いてから読み始める
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

            var sw = Stopwatch.StartNew();
            if (!string.IsNullOrEmpty(_s.Project))
            {
                _project = KmxMovable.Load(_s.Project);
                if (_project.Error != null) Fail("プロジェクトの JSON を読めませんでした: " + _project.Error);
            }
            if (!string.IsNullOrEmpty(_s.Hidden))
            {
                _hidden = HiddenModels.Load(_s.Hidden);
                if (_hidden.Error != null) Fail("非表示モデル（HiddenUnitInfo.json）を読めませんでした: " + _hidden.Error);
            }

            var lineMat = CadScene.OpaqueLineMaterial(AppSettings.LineGray);
            foreach (var path in files)
            {
                _glbCount++;
                var doc = new GltfDocument();
                var state = new GltfState();
                if (doc.AppendFromFile(path, state) != Error.Ok)
                {
                    _glbFailed++;
                    GD.PushError("GLB を読めませんでした: " + path);
                    continue;
                }
                CadScene.OptimizeIndices(state);
                var node = doc.GenerateScene(state);
                if (node == null) { _glbFailed++; continue; }
                CadScene.SetLineMaterial(node, lineMat);
                _modelRoot.AddChild(node);

                // 可動部：動くユニットの動作モデル。隠さないのは、すべてのユニットの動作モデル（KMX の hiddenObjs.Remove(moveObject)）
                if (_project != null)
                {
                    _movables.AddRange(_project.Match(state));
                    // 引けなかった訳を後で書くための数（GLB をまたいで足す）
                    foreach (var u in _project.MovingUnits)
                    {
                        var p = KmxMovable.Probe(state, u);
                        _probe.TryGetValue(u, out var q);
                        _probe[u] = (q.model + p.model, q.group + p.group, q.under + p.modelUnderGroup);
                    }
                }
                if (_hidden != null)
                {
                    var keep = _project == null ? new HashSet<Node3D>()
                        : new HashSet<Node3D>(_project.Match(state, _project.AllUnits).Select(x => x.node));
                    _hidden.Apply(state, keep);
                }
                state.Dispose();
                doc.Dispose();
            }

            // 非表示モデルの中にあって、一緒に外れた可動部は数えない
            foreach (var m in _movables) _matchedAll.Add(m.unit);
            _movableLost = _movables.RemoveAll(m => !IsInstanceValid(m.node) || !m.node.IsInsideTree());

            // 固定部をくっつける（可動部は部品のまま）。小さい部品を描かない仕組みは、くっつけた塊の大きさの段で効く
            var roots = new HashSet<Node3D>(_movables.Select(m => m.node));
            roots = new HashSet<Node3D>(roots.Where(r => !roots.Any(o => o != r && o.IsAncestorOf(r))));
            // くっつけた部品は、頂点に部品の番号を入れ、材質を部品の状態を見るシェーダーに替える（部品ごとに隠す・選んだ色にするため）
            _partShader = new PartShader(CadScene.Walk(_modelRoot).OfType<MeshInstance3D>().Count());
            _merger = new Merger { PartIds = true, MaterialMap = _partShader.Convert };
            _merger.Build(_modelRoot, roots, "b", AppSettings.MergeCell, sizeTiers: true);
            BuildSmallCuller();

            // 選ぶ：当たりの箱を持つのは、描く物を持つノード（くっつけた塊は除く。親が箱を持つ物も除く＝KMX の CreateBoxCollider）
            var mergedNodes = new HashSet<Node>(_merger.Groups.Select(g => (Node)g.node));
            var parts = CadScene.Walk(_modelRoot).OfType<MeshInstance3D>()
                .Where(mi => mi.Mesh != null && mi.Mesh.GetSurfaceCount() > 0 && !mergedNodes.Contains(mi) && mi.IsVisibleInTree())
                .ToList();
            var partSet = new HashSet<Node>(parts);
            parts = parts.Where(mi =>
            {
                for (var x = mi.GetParent(); x != null; x = x.GetParent())
                    if (partSet.Contains(x)) return false;
                return true;
            }).ToList();
            _selection = new Selection(_modelRoot, _camera, _kmxCam, new PartPicker(parts), _partShader, _merger.PartIndex, _movables.Select(m => m.node), _floor);
            _pickable = parts.Count;

            if (!string.IsNullOrEmpty(_s.CheckHidden)) CheckHidden();
            if (_project != null) WriteUnmatched();
            ApplyTests();

            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            _loadMs = sw.Elapsed.TotalMilliseconds;
            GC.Collect();
            _ready = true;
            UpdateHud();
            GD.Print("[KMX] " + _hud.Text.Replace("\n", "\n[KMX] "));
            if (_s.Shot) _ = ShotAsync();
        }

        void BuildSmallCuller()
        {
            _culler = new SmallCuller(_camera.Fov, _s.SmallCullPct);
            var mergedNodes = new HashSet<Node>();
            foreach (var g in _merger.Groups)
            {
                _culler.Add(g.node, g.maxSize, g.parts, g.tris, g.lines);
                mergedNodes.Add(g.node);
            }
            foreach (var mi in CadScene.Walk(_modelRoot).OfType<MeshInstance3D>())
            {
                if (mi.Mesh == null || mergedNodes.Contains(mi) || !mi.IsVisibleInTree() || _merger.MergedSources.Contains(mi)) continue;
                long tris = 0, lines = 0;
                for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++)
                {
                    tris += CadScene.SurfaceTriangles(mi.Mesh, i);
                    lines += CadScene.SurfaceLineSegments(mi.Mesh, i);
                }
                _culler.Add(mi, Merger.WorldSize(mi), 1, tris, lines);
            }
            _culler.Apply(true);
        }

        // Unity 版で非表示だった部品の経路の一覧と、外した根の経路を比べる。違いは app_hidden_check_<時刻>.txt に書く
        void CheckHidden()
        {
            HashSet<string> expected;
            try
            {
                expected = new HashSet<string>(File.ReadAllLines(_s.CheckHidden).Select(l => l.Trim().TrimStart('﻿')).Where(l => l.Length > 0), StringComparer.Ordinal);
            }
            catch (Exception e) { Fail("確かめの一覧を読めませんでした: " + e.Message); return; }
            var removed = new HashSet<string>(_hidden?.RemovedPaths ?? new List<string>(), StringComparer.Ordinal);
            var missing = expected.Where(p => !removed.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
            var extra = removed.Where(p => !expected.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
            _checkExpected = expected.Count;
            _checkMatched = expected.Count - missing.Count;
            _checkMissing = missing.Count;
            _checkExtra = extra.Count;

            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine($"一覧 {expected.Count}  外した根 {removed.Count}  同じ {_checkMatched}  一覧にあるが外していない {missing.Count}  外したが一覧にない {extra.Count}");
            sb.AppendLine($"外した部品（メッシュ） {_hidden?.RemovedInstances ?? 0}");
            sb.AppendLine("── 一覧にあるが外していない ──");
            foreach (var p in missing) sb.AppendLine(p);
            sb.AppendLine("── 外したが一覧にない ──");
            foreach (var p in extra) sb.AppendLine(p);
            File.WriteAllText(Path.Combine(dir, $"app_hidden_check_{stamp}.txt"), sb.ToString());
        }

        // 引けなかった可動部（動くユニット）と、その訳。ログと app_unmatched_<時刻>.txt に書く
        void WriteUnmatched()
        {
            foreach (var u in _project.MovingUnits.Where(u => !_matchedAll.Contains(u)))
            {
                _probe.TryGetValue(u, out var p);
                string why =
                    p.model == 0 ? "GLB に model の名前のノードが無い" :
                    u.Group == "" ? $"group が空で、model の名前のノードが {p.model} 個ある（1 個の時だけ引く）" :
                    p.group == 0 ? $"GLB に group の名前のノードが無い（model の名前のノードは {p.model} 個ある）" :
                    p.under == 0 ? $"model の名前のノード（{p.model} 個）が、group の名前のノード（{p.group} 個）の下に無い" :
                    "訳が分からない（数の上では引けるはず）";
                _unmatched.Add($"{u.Name}（{u.Acts}）group={u.Group} model={u.Model}：{why}");
            }
            foreach (var t in _unmatched) GD.Print("[KMX] 引けなかった可動部: " + t);
            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            File.WriteAllLines(Path.Combine(dir, $"app_unmatched_{stamp}.txt"), _unmatched);
        }

        // 確かめ用：--test-select=経路の終わり で選ぶ、--test-hide=経路の終わり で隠す（くっつけた部品はシェーダーで）
        void ApplyTests()
        {
            MeshInstance3D Find(string suffix) => CadScene.Walk(_modelRoot).OfType<MeshInstance3D>()
                .FirstOrDefault(n => ("/" + _modelRoot.GetPathTo(n)).EndsWith("/" + suffix.TrimStart('/'), StringComparison.Ordinal));
            if (!string.IsNullOrEmpty(_s.TestSelect))
            {
                var mi = Find(_s.TestSelect);
                if (mi == null) Fail("--test-select の部品が見つかりません: " + _s.TestSelect);
                else _selection.Select(mi);
            }
            foreach (var p in _s.TestHideAt)
            {
                var mi = _selection.PickAt(p);
                if (mi == null) { Fail($"--test-hide-at の位置に部品がありません: {p}"); continue; }
                _selection.SetHidden(mi, true);
                _testLog.Add($"隠した {p}: {_modelRoot.GetPathTo(mi)}（{(_merger.PartIndex.ContainsKey(mi) ? "くっつけた部品・シェーダーで" : "部品のまま・ノードを")}）");
            }
            foreach (var p in _s.TestClick)
            {
                _selection.CtrlClick(p);
                var sel = _selection.Selected;
                _testLog.Add($"Ctrl＋クリック {p}: 当たった数 {_selection.LastHits}" + (_selection.LastClickedFloor ? "・床を押した" : "") + "・選んだ " + (sel == null ? "なし" :
                    $"{_modelRoot.GetPathTo(sel)}（{(_merger.PartIndex.ContainsKey(sel) ? "くっつけた部品" : "部品のまま")}）" +
                    (_selection.Colored != null && _selection.Colored != sel ? $"・色を替えた動作ユニット {_selection.Colored.Name}" : "")));
            }
            foreach (var t in _testLog) GD.Print("[KMX] 確かめ: " + t);
            foreach (var h in _s.TestHide)
            {
                var root = CadScene.Walk(_modelRoot).OfType<Node3D>()
                    .FirstOrDefault(n => ("/" + _modelRoot.GetPathTo(n)).EndsWith("/" + h.TrimStart('/'), StringComparison.Ordinal));
                if (root == null) { Fail("--test-hide の部品が見つかりません: " + h); continue; }
                foreach (var mi in CadScene.Walk(root).OfType<MeshInstance3D>()) _selection.SetHidden(mi, true);
            }
        }

        void Fail(string msg)
        {
            _error = msg;
            GD.PushError(msg);
        }

        async System.Threading.Tasks.Task ShotAsync()
        {
            for (int i = 0; i < 30; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            GetViewport().GetTexture().GetImage()?.SavePng(Path.Combine(dir, $"app_{stamp}.png"));
            GetTree().Quit();
        }

        // ───────── 操作 ─────────

        public override void _UnhandledInput(InputEvent e)
        {
            if (e is InputEventKey { Pressed: true, Echo: false } k && k.Keycode == Key.H && _hudPanel != null)
            {
                // KMX の割り当てに無いキー（H）で、画面の左上の表示を入・切
                _hudPanel.Visible = !_hudPanel.Visible;
                return;
            }
            if (_selection != null && _selection.HandleInput(e)) UpdateHud();
            _kmxCam.HandleInput(e);
        }

        public override void _Process(double delta)
        {
            _floor?.Update(_camera);   // KMX の FloorAutoHide（読み込み中も）
            if (!_ready) return;
            _hudTimer += delta;
            if (_hudTimer >= 0.5 && _hudPanel.Visible)
            {
                _hudTimer = 0;
                UpdateHud();
            }
        }

        void UpdateHud()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"fps {Engine.GetFramesPerSecond():0}   描画 {RenderMethod()}");
            sb.AppendLine($"GLB {_glbCount - _glbFailed}/{_glbCount}   読み込み {_loadMs / 1000:0.0} 秒");
            if (_hidden != null)
                sb.AppendLine($"非表示モデル: 外した部品 {_hidden.RemovedInstances:N0}（行 {_hidden.RowsUsed}/{_hidden.RowsTotal}・カバー {_hidden.RowsCover} は表示）");
            if (_project != null)
                sb.AppendLine($"可動部: {_movables.Count}（動くユニット {_project.MovingUnits.Count}" + (_movableLost > 0 ? $"・非表示モデルの中 {_movableLost}" : "") + "）");
            if (_merger != null)
                sb.AppendLine($"固定部: くっつけた部品 {_merger.SourceInstances:N0} → 塊 {_merger.MergedMeshes:N0}");
            if (_culler != null)
            {
                var (h, _, _) = _culler.Count(_camera.GlobalPosition);
                sb.AppendLine($"小さい部品を描かない（画面の高さの {_s.SmallCullPct:0.##}% 未満）: 今 {h:N0} / {_culler.TotalParts:N0}");
            }
            if (_selection != null)
            {
                sb.AppendLine($"選べる部品 {_pickable:N0}（くっつけた部品 {_merger.Parts.Count:N0} は部品の番号で色・表示を替える）");
                if (_selection.Selected != null && IsInstanceValid(_selection.Selected))
                {
                    sb.AppendLine($"選んだ部品: {_modelRoot.GetPathTo(_selection.Selected)}（当たった数 {_selection.LastHits}）");
                    if (_selection.Colored != null && _selection.Colored != _selection.Selected)
                        sb.AppendLine($"色を替えた動作ユニット: {_selection.Colored.Name}");
                }
            }
            if (_floor != null && _floor.Hidden) sb.AppendLine("床: 描いていない（カメラが床より下）");
            if (_unmatched.Count > 0) sb.AppendLine($"引けなかった可動部: {_unmatched.Count}（app_unmatched_*.txt）");
            if (!string.IsNullOrEmpty(_s.CheckHidden))
                sb.AppendLine($"確かめ: 一覧 {_checkExpected:N0} のうち同じ {_checkMatched:N0}・足りない {_checkMissing:N0}・余分 {_checkExtra:N0}");
            if (_error != "") sb.AppendLine("エラー: " + _error);
            sb.Append("Ctrl＋左クリック＝選ぶ（同じ所でもう一度＝奥の物）  Ctrl＋右クリック＝解除  右ドラッグ＝回す  中ドラッグ＝動かす  ホイール＝寄る\n" +
                      "R＝最初の位置  O＝視点の初期化  F＝フォーカス  Shift＋F＝選んだ部品を回転中心に  H＝この表示");
            _hud.Text = sb.ToString().Replace("\r\n", "\n");   // Windows の改行のままだと行が空く
        }

        static string RenderMethod() => RenderingServer.GetCurrentRenderingMethod() switch
        {
            "forward_plus" => "Forward+",
            "mobile" => "Mobile",
            "gl_compatibility" => "Compatibility",
            var m => m,
        };
    }
}
