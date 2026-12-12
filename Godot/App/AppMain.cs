using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using Kmx.Bridge;
using Kmx.Core.Mechanisms;
using Kmx.Core.Math3D;
using Kmx.Core.Motion;
using Kmx.Eval;
using Kmx.Shared;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ChuckUnitSetting = Kmx.Core.Settings.ChuckUnitSetting<Kmx.Shared.KmxUnitBuild.UnitDef>;
using ChuckUnit = Kmx.Core.Settings.ChuckUnit<Kmx.Shared.KmxUnitBuild.UnitDef>;

namespace Kmx.App
{
    /// <summary>
    /// アプリの土台。起動の引数で渡したプロジェクトの JSON と GLB のフォルダを読み、評価の M3 と同じ見え方で描く：
    /// Mobile・固定部をくっつける・小さい部品を描かない・線は不透明の灰 0.15・ヘッドライトを空に入れない・索引の並べ替え。
    /// 可動部（ユニットの動作モデル）は部品のまま残す。非表示モデルは KMXTool が書き出す HiddenUnitInfo.json で隠す（KMX と同じ）。
    /// カメラの操作は KMX の写し（KmxCamera）。fps の上限は project.godot の 60（KMX の MainProcess.cs と同じ）。
    /// 起動は場面を指して行う（project.godot の main_scene は評価のまま）：
    ///   Godot --path Godot res://App/AppScene.tscn -- --datas=<KMX の Datas と同じフォルダ> --glb-dir=...
    ///   （--units=UnitInfo.json・--hidden=HiddenUnitInfo.json でファイルを個別に指してもよい）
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
        /// <summary>KMX に無い表示（左上の説明・左下の「主軸を手で動かす（仮）」）を出すか。初めは切り、H で入・切（確かめ用）</summary>
        bool _helpShown;
        KmxLoadingScreen _loading;
        uint _cullMask;   // 読み込み中は 3D を描かない（KMX の BeginLoadCulling）。元の値
        bool _splashMidShot;
        bool _ready;
        string _error = "";

        UnitModels _units;
        HiddenModels _hidden;
        List<ExMechSetting> _exMechs;
        List<UnitActionSetting> _actions;
        List<ChuckUnitSetting> _chucks;
        List<KmxUnitBuild.UnitDef> _unitDefs;
        KmxUnitBuild _build;
        ExMechRuntime _mechs;
        Merger _merger;
        SmallCuller _culler;
        readonly List<(UnitModels.Unit unit, Node3D node)> _movables = new();
        int _movableLost;   // 引けたが、非表示モデルの中（親が外れた）だったので可動部にしなかった物
        int _childParts;    // 可動部と一緒に動く子のモデル（部品のまま残す）
        int _glbCount, _glbFailed;
        double _loadMs;
        double _hudTimer;

        // 確かめ（--check-hidden）の結果
        int _checkExpected, _checkMatched, _checkExtra, _checkMissing;

        // 部品を選ぶ・部品ごとに隠す
        PartShader _partShader;
        Selection _selection;
        int _pickable;

        // 主軸を手で動かす（仮。KMX のマニュアルの写し。動作の計算が Core に来たら置き換える）
        Label _manualLabel;
        PanelContainer _manualPanel;
        MainAxisManual _manual;
        MeshInstance3D _manualFor;
        readonly Dictionary<Node, KmxUnitBuild.Unit> _unitByNode = new();
        int _testSweep;            // 確かめ：主軸を自動で往復させる向き（0＝しない）
        long _renewTicks;          // 確かめ：機構の置き直しにかかった時間の合計
        int _renewCount;

        // 時間のメニュー（KMX の Time Controller）と下のメニューバー（今は BtnTime だけ）
        CanvasLayer _uiLayer;
        InfoMenuBar _infoMenu;
        InfoMenuButton _btnTime;
        TimeMenu _timeMenu;
        TimelineClock _clock;      // 内部処理（ComInner）の時計。内部処理がある時だけ
        TimeController _timeCtl;
        UnitTimelineRunner _runner;   // 内部の時計で動くユニット（Core の UnitTimeline）。内部処理があり、ユニットを組んだ時だけ
        HashSet<(string, string)> _backets;
        bool _visibleInner;

        // 引けなかった可動部（UnitInfo の path があるのに、GLB にそのノードが無い物）
        readonly List<string> _unmatched = new();
        readonly List<string> _testLog = new();

        public override void _Ready()
        {
            // 読み込み画面は場面が始まった時から出す（KMX の KmxLoadingScreen は場面を読んだ直後に作られ、作った時から出ている）
            _loading = new KmxLoadingScreen();
            AddChild(_loading);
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
            _uiLayer = layer;
            KmxTooltip.Install(this);
            // 窓の上でもカメラを動かせるように、マウスを受けない
            _hudPanel = new PanelContainer { Position = new Vector2(8, 8), MouseFilter = Control.MouseFilterEnum.Ignore };
            var style = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.6f) };
            style.SetContentMarginAll(8);
            _hudPanel.AddThemeStyleboxOverride("panel", style);
            _hudPanel.Visible = _helpShown;   // KMX には無いので初めは出さない
            layer.AddChild(_hudPanel);

            _hud = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
            _hud.AddThemeFontSizeOverride("font_size", 15);
            _hud.AddThemeColorOverride("font_color", Colors.White);
            // 日本語の入った Windows の字体を直に指す（字体の代わりを毎回探すと、表示を替えた次のフレームが遅くなる）
            _hud.AddThemeFontOverride("font", new SystemFont { FontNames = ["Yu Gothic UI", "Meiryo UI", "MS Gothic"] });
            _hudPanel.AddChild(_hud);
            _hud.Text = "準備中…";

            // 左下：主軸を手で動かす（仮）の様子と操作の案内
            _manualPanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, GrowVertical = Control.GrowDirection.Begin };
            _manualPanel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft, Control.LayoutPresetMode.Minsize, 8);
            // 下のメニューバー（高さ 48）の上に出す
            _manualPanel.OffsetTop -= 48;
            _manualPanel.OffsetBottom -= 48;
            var mstyle = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.6f) };
            mstyle.SetContentMarginAll(8);
            _manualPanel.AddThemeStyleboxOverride("panel", mstyle);
            layer.AddChild(_manualPanel);
            _manualLabel = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
            _manualLabel.AddThemeFontSizeOverride("font_size", 15);
            _manualLabel.AddThemeColorOverride("font_color", Colors.White);
            _manualLabel.AddThemeFontOverride("font", _hud.GetThemeFont("font"));
            _manualPanel.AddChild(_manualLabel);
            _manualPanel.Visible = false;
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
                // 止まっても読み込み画面のままにしない（KMX は止まると画面のままになるので、メニューの例外でも最後まで進める）
                KmxLoad.End();
                EndLoadCulling();
                _ready = true;
                UpdateHud();
                if (_s.Shot) GetTree().Quit(1);
            }
        }

        async System.Threading.Tasks.Task LoadCore()
        {
            var files = _s.GlbFiles();
            _hud.Text = $"読み込み中…（GLB {files.Count} 個）";
            // KMX の LoadParameter の始め：isLoading・棒は段 0・一言・読み込み中はカメラが 3D を描かない（BeginLoadCulling）
            KmxLoad.Begin();
            KmxLoad.SetProgress(0, LoadStages, 0);
            KmxLoad.SetLabel("Loading Prefab Files");
            BeginLoadCulling();
            // 読み込み画面を一度描いてから読み始める
            await NextFrame();

            var sw = Stopwatch.StartNew();
            if (!string.IsNullOrEmpty(_s.Units))
            {
                _units = UnitModels.Load(_s.Units);
                if (_units.Error != null) Fail("ユニット（UnitInfo.json）を読めませんでした: " + _units.Error);
            }
            if (!string.IsNullOrEmpty(_s.Hidden))
            {
                _hidden = HiddenModels.Load(_s.Hidden);
                if (_hidden.Error != null) Fail("非表示モデル（HiddenUnitInfo.json）を読めませんでした: " + _hidden.Error);
            }
            // 拡張機構・動作設定（KMX の ParameterLoader と同じく mechId＋name でユニットに結ぶ。機構をつなぐのは次の段）
            try
            {
                if (_s.ExMech != "") _exMechs = SettingsFiles.LoadExMech(_s.ExMech);
                if (_s.Actions != "") _actions = SettingsFiles.LoadActions(_s.Actions);
                if (_s.Chucks != "") _chucks = SettingsFiles.LoadChucks(_s.Chucks);
            }
            catch (Exception e) { Fail("拡張機構・動作設定・チャック（ExMechInfo.json・ActionInfo.json・ChuckUnitInfo.json）を読めませんでした: " + e.Message); }
            // ユニットの入れ物・拡張機構の親子は、動作設定がある時だけ KMX と同じに組む（無いと KMX と違う組み方になるので組まない）
            if (_units != null && _units.Error == null && _actions != null)
            {
                _unitDefs = KmxUnitBuild.ParseUnits(File.ReadAllBytes(_s.Units));
                foreach (var d in _unitDefs.Where(d => d.attachPath != "")) _units.ExtraPaths.Add(d.attachPath);
                foreach (var ex in _exMechs ?? new())
                {
                    foreach (var data in ex.datas)
                    {
                        if (data.path != "") _units.ExtraPaths.Add(data.path);
                        foreach (var c in data.children.Where(c => c.path != "")) _units.ExtraPaths.Add(c.path);
                    }
                    foreach (var c in ex.main?.children.Where(c => c.path != "") ?? Enumerable.Empty<Kmx.Core.Settings.ExMechChildren<IFrame>>()) _units.ExtraPaths.Add(c.path);
                }
            }

            // 機番ごとの初めの位置・回転（KMX の BuildMechPoses。PrefabInfo.json が無ければ置かない）
            var placement = _s.PrefabInfo != "" ? PrefabPlacement.Load(_s.PrefabInfo) : null;
            foreach (var n in placement?.Notes ?? new List<string>()) GD.Print("[KMX] " + n);
            var lineMat = CadScene.OpaqueLineMaterial(AppSettings.LineGray);
            foreach (var path in files)
            {
                // 段 0：モデルを 1 つ読むごとに進める（KMX の LoadAddressablePrefabs。読む間はフレームが回る）
                if (KmxLoad.SetProgress(0, LoadStages, (float)_glbCount / Math.Max(1, files.Count))) await NextFrame();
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
                // KMX の PlacePrefab：プレハブ（GLB の一番上）を機番の初めの位置・回転に置く。プレハブの名前は GLB のファイル名
                if (placement != null && node is Node3D n3) placement.Place(NodeFrame.Of(n3), Path.GetFileNameWithoutExtension(path));

                // 可動部：UnitInfo の path で引いた動作モデル（KMX の transform.Find(path)）。非表示で外す前に、glTF の木の上で引く。
                // 非表示から外すのは動作モデルだけ（KMX の hiddenObjs.Remove(moveObject)）
                var keep = _units?.Resolve(state) ?? new HashSet<Node3D>();
                _hidden?.Mark(state, keep);
                state.Dispose();
                doc.Dispose();
            }

            // ユニットの入れ物・拡張機構の親子（KMX の読み込みと同じ順。くっつける前に組む）。
            // KMX は非表示を無効にするだけなので、非表示の部品も入れて組み（腕に付ける部品の数え方も同じ）、外すのはその後
            // 確かめ：子のモデルのうち、組む前に非表示の下にあった物（自分は非表示でない物は、付け替えで外へ出れば残る。KMX の無効と同じ）
            var childUnderHidden = new List<(Node3D node, bool self)>();
            if (_hidden != null && _units != null)
                foreach (var c in _units.Units.Where(u => u.Move != null).SelectMany(u => u.Children).Where(IsInstanceValid).Distinct())
                    if (_hidden.UnderPending(c, out var self)) childUnderHidden.Add((c, self));
            var builtRoots = await BuildUnits();
            await OrganizeUnits();
            // KMX の可動部の整理の後：非表示を当てる（SetActive(false)）。当てた後、隠れた機構は動かさない
            _hidden?.RemovePending(MechKeepNodes());
            _mechs?.ApplyHidden();
            foreach (var (c, self) in childUnderHidden)
                GD.Print($"[KMX] 非表示の下にあった子のモデル: {(_units.OriginalNames.TryGetValue(c, out var on) ? on : "?")}（{(self ? "自分が非表示" : "親が非表示")}）→ " +
                         (IsInstanceValid(c) && c.IsInsideTree() ? (c.IsVisibleInTree() ? "残った（付け替えで外へ出た）" : "見えなくした") : "外した") +
                         (IsInstanceValid(c) && c.IsInsideTree() ? $"・今の親 {c.GetParent()?.Name}" : ""));
            builtRoots = builtRoots.Where(n => IsInstanceValid(n) && n.IsInsideTree() && n.IsVisibleInTree()).ToList();
            if (_build != null)
            {
                // 選んだ部品から動作ユニットを引く（入れ物のノード → ユニット）
                foreach (var u in _build.Units.Where(u => u.hasMotion && !u.destroyed))
                    if (u.unitObject is NodeFrame nf && IsInstanceValid(nf.Node) && nf.Node.IsInsideTree()) _unitByNode[nf.Node] = u;
            }

            // 可動部：引けた動作モデルのうち、場面に残っている物（親が非表示で外れた物は、KMX でも見えない）
            var childNodes = new List<Node3D>();
            if (_units != null)
            {
                foreach (var u in _units.Units.Where(u => u.Move != null))
                {
                    if (!IsInstanceValid(u.Move) || !u.Move.IsInsideTree() || !u.Move.IsVisibleInTree()) { _movableLost++; continue; }
                    _movables.Add((u, u.Move));
                    // 子のモデル：動作モデルがあるユニットの子だけが、ユニットと一緒に動く（KMX の childrenObject）
                    childNodes.AddRange(u.Children.Where(c => IsInstanceValid(c) && c.IsInsideTree() && c.IsVisibleInTree()));
                }
            }

            // 固定部をくっつける（可動部とその子のモデルは部品のまま）。小さい部品を描かない仕組みは、くっつけた塊の大きさの段で効く
            var roots = new HashSet<Node3D>(_movables.Select(m => m.node).Concat(childNodes).Concat(builtRoots));
            _childParts = childNodes.Distinct().Count();
            roots = new HashSet<Node3D>(roots.Where(r => !roots.Any(o => o != r && o.IsAncestorOf(r))));
            if (_build != null) CheckMovableLikeKmx(roots);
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
            if (!string.IsNullOrEmpty(_s.CheckLoose)) CheckLoose();
            if (!string.IsNullOrEmpty(_s.CheckTimeline)) CheckTimeline();
            if (_units != null) WriteUnmatched();
            ApplyTests();

            BuildMenus();

            // KMX の LoadParameter の終わり：棒を 100%（変わったら 1 フレーム返す）→ isLoaded → 3D を描き始める（EndLoadCulling）
            if (KmxLoad.SetProgress(LoadStages, LoadStages, 0)) await NextFrame();
            KmxLoad.End();
            EndLoadCulling();
            // 最初に描けるまで：3D を描いた最初のフレーム（今までと同じ測り方。読み込み画面の退場はこの後）
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            _loadMs = sw.Elapsed.TotalMilliseconds;
            GC.Collect();
            _ready = true;
            UpdateHud();
            UpdateManual();
            if (_s.TestTimeMenu && _btnTime is { Interactable: true }) ToggleTimeMenu();
            GD.Print("[KMX] " + _hud.Text.Replace("\n", "\n[KMX] "));
            if (_s.Shot) _ = ShotAsync();
        }

        /// <summary>
        /// KmxUnitBuild で入れ物・拡張機構の親子を組む（動作設定がある時だけ）。くっつけずに部品のまま残す根（入れ物を付けたユニットの入れ物）を返す。
        /// 入れ物などの新しいノードは Model の直下に作る（KMX の new GameObject は場面の根。Model は原点・回転なし）
        /// </summary>
        /// <summary>
        /// 可動部（くっつけない物）が KMX と同じかを見る。KMX は可動部の整理（Organize Units）で、ユニットの入れ物（MovableObject_機番 を持つ物）の
        /// 一番上の物をプレハブの外へ移し、プレハブに残った物を静的にする。なので「どれかのユニットの入れ物の下にある動作モデル」が KMX の可動部。
        /// チャックの子は、チャックの軸の組み直しで入れ物の下に入るので可動部（くっつける塊に入らない）
        /// </summary>
        void CheckMovableLikeKmx(HashSet<Node3D> roots)
        {
            var containers = _build.Units.Where(u => !u.destroyed && u.unitObject is NodeFrame nf && IsInstanceValid(nf.Node) && nf.Node.IsInsideTree())
                .Select(u => ((NodeFrame)u.unitObject).Node).ToList();
            bool InContainer(Node n) => containers.Any(c => c.IsAncestorOf(n));
            bool Kept(Node n) => roots.Any(r => r == n || r.IsAncestorOf(n));
            int ours = _movables.Count, kmxStatic = _movables.Count(m => !InContainer(m.node));
            var chuckMoves = _build.Units.SelectMany(u => u.chuckChildren).Select(c => c.setting?.moveObject).OfType<NodeFrame>().Select(f => f.Node)
                .Where(n => IsInstanceValid(n) && n.IsInsideTree()).ToList();
            int chuckKept = chuckMoves.Count(Kept), chuckInContainer = chuckMoves.Count(InContainer);
            GD.Print($"[KMX] 可動部の確かめ：可動部 {ours} のうち KMX で入れ物の外（静的）になる物 {kmxStatic}・" +
                     $"チャックの子の動作モデル {chuckMoves.Count}（くっつけない {chuckKept}・入れ物の下 {chuckInContainer}）");
        }

        async System.Threading.Tasks.Task<List<Node3D>> BuildUnits()
        {
            var roots = new List<Node3D>();
            if (_unitDefs == null) return roots;
            NodeFrame.World = _modelRoot;
            IFrame Find(string p) => _units.Found.TryGetValue(p, out var n) && IsInstanceValid(n) && n.IsInsideTree() ? NodeFrame.Of(n) : null;
            // 作った枠も、頼んだ名前を元の名前として取っておく（Godot はノードの名前の一部の字を直すので、path・名前は KMX の名前で出す）
            IFrame Create(string name)
            {
                var f = NodeFrame.Create(name);
                _units.OriginalNames[((NodeFrame)f).Node] = name;
                return f;
            }
            _build = new KmxUnitBuild(_unitDefs, _actions, _exMechs, Find, Create, new KmxUnitBuild.Extras { chucks = _chucks ?? new() })
            {
                NameOf = f => f is NodeFrame nf && _units.OriginalNames.TryGetValue(nf.Node, out var on) ? on : f.name,
                // ExMechLooseParts：メッシュの箱（MeshInstance3D の AABB を Unity の座標に）と、書き出しと同じ見方の path
                MeshBounds = f => f is NodeFrame { Node: MeshInstance3D { Mesh: { } mesh } } ? UnityBox(mesh.GetAabb()) : null,
                PathOf = f => f is NodeFrame nf ? _units.PathOf(nf.Node) : ExMechLooseParts.FullPath(f),
            };
            // KMX の LoadParameter のユニットの繰り返し（段 2）：1 ユニットずつ組み、棒が 3% 以上進んだら 1 フレーム返す。
            // 拡張機構の Start（ApplyPivot・機構の Initialize）は、Unity と同じく、付けた後の最初のフレームの区切りで行う。
            // 繰り返しの後、取付先へ付け替えてから必ず 1 フレーム返す（KMX の「下のオブジェクト取得時に NULL にならないように」）
            _mechs = new ExMechRuntime();
            foreach (var step in _build.Steps())
            {
                bool frame;
                if (step.Attached) frame = true;
                else
                {
                    KmxLoad.SetLabel($"Loading Unit : {step.UnitName}");
                    frame = KmxLoad.SetProgress(2, LoadStages, (float)step.Index / step.Count);
                }
                if (!frame) continue;
                await NextFrame();
                // --shot-splash：ユニットを組む段の半ばで 1 回撮る（読み込み画面の途中）
                if (_s.ShotSplash && !_splashMidShot && !step.Attached && step.Index * 2 >= step.Count) { SaveSplashShot("mid"); _splashMidShot = true; }
                // Start の順は KMX の DefaultExecutionOrder と同じ：ユニット（0。腕の長さを測る）→ ExMechScript（100。ApplyPivot・機構の Initialize）
                MeasureArmsAtStart();
                foreach (var u in _build.TakePendingStarts())
                {
                    _build.StartExMech(u);
                    _mechs.Init(u);
                }
            }
            foreach (var u in _build.Units.Where(u => u.hasMotion && !u.destroyed))
                roots.Add(((NodeFrame)u.unitObject).Node);
            foreach (var n in _build.Notes.Distinct()) GD.Print("[KMX] 組み方: " + n);
            // チャックの子の親子（KMX と同じになったかを見る）
            foreach (var u in _build.Units.Where(u => u.chuck != null))
                foreach (var (info, cs) in u.chuckChildren)
                    GD.Print($"[KMX] チャック {u.Def.name}: 子 {info.name}（倍率 {info.rate}・向き {info.dir}・オフセット {info.offset}）" +
                             (cs == null ? " ユニットが無い" :
                              $" 入れ物の親 {cs.unitObject?.parent?.name ?? "なし"}・動作モデル {cs.moveObject?.name ?? "なし"} の親 {cs.moveObject?.parent?.name ?? "なし"}・子のモデル {cs.childrenObject.Count}・自分で組み直し {cs.hasMotion}"));
            foreach (var u in _build.Units.Where(u => u.ex != null))
                foreach (var d in u.ex.details) GD.Print($"[KMX] 拡張機構 {u.Def.name}: {d}");
            return roots;
        }

        /// <summary>
        /// KMX の可動部の整理（段 3）：入れ物の MovableObject を入れ物の名前の順に並べ、1 つずつ「Organize Unit : 入れ物の名前」と棒を進める。
        /// Godot 版は可動部を入れ物の木へ移す所を写していないので、棒と一言だけ（画面の見え方を KMX と同じにする）
        /// </summary>
        async System.Threading.Tasks.Task OrganizeUnits()
        {
            if (_build == null) return;
            // KMX の可動部の整理（Organize Units）：入れ物の名前の順に「Organize Unit : 名前」を出し、一番上の入れ物を "#機番" の下へ移して、印を消す
            var order = _build.OrganizeOrder((a, b) => a.CompareTo(b));
            for (int i = 0; i < order.Count; i++)
            {
                KmxLoad.SetLabel($"Organize Unit : {order[i].unitObject.name}");
                if (KmxLoad.SetProgress(3, LoadStages, (float)i / order.Count)) await NextFrame();
            }
            _build.DestroyFrame = f =>
            {
                if (f is not NodeFrame nf || !IsInstanceValid(nf.Node)) return;
                nf.Node.GetParent()?.RemoveChild(nf.Node);
                nf.Node.QueueFree();
            };
            var res = _build.Organize(order);
            GD.Print($"[KMX] 可動部の整理：一番上の入れ物 {res.Moved.Count} を #機番 の下へ移した（{string.Join("・", _build.MechRoots.Keys.Select(k => "#" + k))}）・" +
                     $"移す前と後の差 位置 {res.MaxPosDiff * 1e6:0.###}µm・向き {res.MaxRotDiffDeg:0.######}°");
        }

        /// <summary>KMX の ParameterLoader の棒の段の数（devMax）</summary>
        const int LoadStages = 4;

        /// <summary>1 フレーム返す（KMX の yield return null）</summary>
        SignalAwaiter NextFrame() => ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

        /// <summary>読み込み中はカメラが 3D を描かない（KMX の BeginLoadCulling。読み込み画面は 2D なので映る）</summary>
        void BeginLoadCulling()
        {
            if (_camera.CullMask != 0) _cullMask = _camera.CullMask;
            _camera.CullMask = 0;
        }

        /// <summary>止めた 3D の描画を戻す（KMX の EndLoadCulling）</summary>
        void EndLoadCulling()
        {
            if (_cullMask != 0) _camera.CullMask = _cullMask;
        }

        /// <summary>Godot の AABB（ノードの座標）→ Unity の座標の箱（角を直して取り直す。鏡写しなので軸に沿ったまま）</summary>
        static ExMechLooseParts.Box UnityBox(Aabb a)
        {
            var p = a.Position.ToUnityPosition();
            var q = a.End.ToUnityPosition();
            return new ExMechLooseParts.Box(Kmx.Core.Math3D.Vec3.Min(p, q), Kmx.Core.Math3D.Vec3.Max(p, q));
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

        // ExMechLooseParts の答え（Unity の loose_*.json。中の unit で組にする）と写しの付け替えを比べる。
        // 写しの結果は同じ形で loose/ の下に、違いは app_loose_check_<時刻>.txt に書く
        void CheckLoose()
        {
            if (_build == null) { Fail("付け替えの確かめ：ユニットを組んでいない（--datas に ActionInfo.json が無い）"); return; }
            var answers = new Dictionary<string, LooseRecord>(StringComparer.Ordinal);
            try
            {
                foreach (var file in Directory.EnumerateFiles(_s.CheckLoose, "loose_*.json"))
                {
                    var r = LooseRecord.Parse(File.ReadAllText(file));
                    answers[r.unit] = r;
                }
            }
            catch (Exception e) { Fail("付け替えの答えを読めませんでした: " + e.Message); return; }
            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(Path.Combine(dir, "loose"));
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            int units = 0, bad = 0, attachOurs = 0, attachAnswer = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int n = 0;
            foreach (var u in _build.Units.Where(u => u.ex != null))
            {
                var ours = LooseRecord.From(u.Def.name, u.ex.loosePlan);
                File.WriteAllText(Path.Combine(dir, "loose", $"loose_{++n}.json"), ours.ToJson());
                attachOurs += ours.attach.Count;
                units++;
                if (!answers.TryGetValue(u.Def.name, out var ans)) { sb.AppendLine($"{u.Def.name}：答えが無い"); bad++; continue; }
                seen.Add(u.Def.name);
                attachAnswer += ans.attach.Count;
                var diffs = LooseRecord.Compare(ans, ours);
                sb.AppendLine($"{u.Def.name}：付ける 答え {ans.attach.Count}・こちら {ours.attach.Count}／付けない 答え {ans.undecided.Count}・こちら {ours.undecided.Count}／違い {diffs.Count}");
                foreach (var x in diffs) sb.AppendLine("  " + x);
                if (diffs.Count > 0) bad++;
            }
            foreach (var k in answers.Keys.Where(k => !seen.Contains(k))) { sb.AppendLine($"{k}：答えだけにある"); bad++; }
            var head = $"付け替えの確かめ：機構のユニット {units}・答え {answers.Count}・付ける 答え {attachAnswer}・こちら {attachOurs}・違いのあるユニット {bad}";
            File.WriteAllText(Path.Combine(dir, $"app_loose_check_{stamp}.txt"), head + "\n" + sb);
            GD.Print("[KMX] " + head);
        }

        /// <summary>
        /// 時刻ごとの動きの答え（timeline_機番.json）に書いてある物を全部引けるか確かめる（TimelineTargets.CheckRecord）。
        /// 見つからない物・path（cadPath・wrap・livePath）が違う物を数え、名前は app_timeline_check_&lt;時刻&gt;.txt にだけ書く（ログは数だけ）。
        /// 参考：初めの刻みの姿勢（読み込み直後）とこちらの今の姿勢の違い（時刻で動かすのは Core の UnitTimeline が来てから）
        /// </summary>
        void CheckTimeline()
        {
            if (_build == null) { Fail("時刻ごとの動きの確かめ：ユニットを組んでいない（--datas に ActionInfo.json が無い）"); return; }
            TimelineRecord rec;
            try { rec = TimelineRecord.Load(_s.CheckTimeline); }
            catch (Exception e) { Fail("時刻ごとの動きの答えを読めませんでした: " + e.Message); return; }
            var targets = new TimelineTargets(_build, _exMechs);
            var res = targets.CheckRecord(rec);
            var sb = new StringBuilder();
            foreach (var w in res.UnitWarns) sb.AppendLine(w);
            int poses = 0;
            double maxLocalPos = 0, maxLocalRot = 0, maxWorldPos = 0, maxWorldRot = 0;
            var shiftByTop = new SortedDictionary<string, List<double>>(StringComparer.Ordinal);
            double sx = 0, sy = 0, sz = 0, minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
            var first = rec.Frames.Count > 0 ? rec.Frames[0] : null;
            foreach (var e in res.Entries)
            {
                if (!e.Hit.Found) { sb.AppendLine($"見つからない：{e.Label}（{e.Hit.Warn}）"); continue; }
                if (e.Hit.Warn != null) sb.AppendLine($"名前：{e.Hit.Warn}");
                if (e.PathWarn != null) sb.AppendLine(e.PathWarn);
                // 書く所の初めの姿勢を取れるか（TimelinePose）
                _ = new TimelinePose(e.Hit.Root);
                if (first == null) continue;
                var uf = first.U[e.Unit];
                var pose = e.Kind == "move" ? uf.Move
                    : e.Kind == "slot" ? uf.Slots[res.Entries.Where(x => x.Unit == e.Unit && x.Kind == "slot").ToList().IndexOf(e)]
                    : uf.Chuck[res.Entries.Where(x => x.Unit == e.Unit && x.Kind == "chuck").ToList().IndexOf(e)];
                void Cmp(IFrame f, double[] r, string which)
                {
                    if (f == null || r == null) return;
                    var d = TimelineTargets.Diff(f, r);
                    poses++;
                    maxLocalPos = Math.Max(maxLocalPos, d.LocalPos); maxLocalRot = Math.Max(maxLocalRot, d.LocalRotDeg);
                    maxWorldPos = Math.Max(maxWorldPos, d.WorldPos); maxWorldRot = Math.Max(maxWorldRot, d.WorldRotDeg);
                    // ワールドの位置のずれ（記録 − こちら）。全部の物で同じなら、場面の置き方の違い
                    var wp = f.position;
                    double ox = r[7] - wp.x, oy = r[8] - wp.y, oz = r[9] - wp.z;
                    sx += ox; sy += oy; sz += oz;
                    var top = targets.LivePath(f).Split('/')[0] + "/" + (targets.LivePath(f).Split('/').Length > 1 ? targets.LivePath(f).Split('/')[1] : "");
                    if (!shiftByTop.TryGetValue(top, out var lst)) shiftByTop[top] = lst = new List<double>();
                    lst.Add(ox);
                    minX = Math.Min(minX, ox); maxX = Math.Max(maxX, ox); minY = Math.Min(minY, oy); maxY = Math.Max(maxY, oy); minZ = Math.Min(minZ, oz); maxZ = Math.Max(maxZ, oz);
                    if (d.MaxPos > 1e-4 || d.MaxRotDeg > 0.01)
                        sb.AppendLine($"初めの姿勢の違い（参考）：{e.Label} {which} ローカル {d.LocalPos * 1000:0.###}mm・{d.LocalRotDeg:0.###}°／ワールド {d.WorldPos * 1000:0.###}mm・{d.WorldRotDeg:0.###}°");
                }
                Cmp(e.Hit.Root, pose.R, "r");
                Cmp(e.Hit.Pivot, pose.P, "p");
                if (!e.Hit.RootIsModel) Cmp(e.Hit.Model, pose.M, "m");
            }
            var head = $"時刻ごとの動きの確かめ：版 {rec.Version}・ユニット {rec.Units.Count}・物 {res.Entries.Count}" +
                       $"（動作部 {res.Entries.Count(e => e.Kind == "move")}・機構のスロット {res.Entries.Count(e => e.Kind == "slot")}・チャックの子 {res.Entries.Count(e => e.Kind == "chuck")}）" +
                       $"・見つけた {res.Found}・見つからない {res.Missing}・path が違う {res.PathWarns}・名前が違う {res.NameWarns}・入れ物の livePath が違う {res.UnitWarns.Count}" +
                       $"／刻み {rec.Frames.Count}・初めの刻みの姿勢（参考）{poses} 個：最大 ローカル {maxLocalPos * 1000:0.###}mm・{maxLocalRot:0.###}°／ワールド {maxWorldPos * 1000:0.###}mm・{maxWorldRot:0.###}°" +
                       (poses > 0 ? $"・ワールドの位置のずれ（記録−こちら）平均 ({sx / poses * 1000:0.###}, {sy / poses * 1000:0.###}, {sz / poses * 1000:0.###})mm・幅 x {(maxX - minX) * 1000:0.###}・y {(maxY - minY) * 1000:0.###}・z {(maxZ - minZ) * 1000:0.###}mm" : "");
            foreach (var kv in shiftByTop) sb.AppendLine($"ワールドの x のずれ（記録−こちら）{kv.Key}：{kv.Value.Count} 個・{kv.Value.Min() * 1000:0.###}〜{kv.Value.Max() * 1000:0.###}mm");
            var motion = first != null ? CheckTimelineMotion(rec, res, sb) : "";
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, $"app_timeline_check_{stamp}.txt"), head + "\n" + motion + "\n" + sb);
            GD.Print("[KMX] " + head);
            if (motion != "") GD.Print("[KMX] " + motion.Replace("\n", "\n[KMX] "));
        }

        /// <summary>内部の時計で動くユニットを回す物を作る（ComInner の入力は --datas の設定から）</summary>
        UnitTimelineRunner MakeRunner(float fixedDeltaTime, bool due)
        {
            var masters = _s.TimeChart != "" ? TimeController.LoadMasterCycles(_s.TimeChart) : new Dictionary<string, int>();
            var ip = _s.InnerProcess != "" ? File.ReadAllBytes(_s.InnerProcess) : null;
            var dev = _s.InternalDevice != "" ? File.ReadAllBytes(_s.InternalDevice) : null;
            _backets ??= LoadBackets();
            return new UnitTimelineRunner(_build.Units.Where(u => !u.destroyed), _actions ?? new(), masters,
                m => ip == null ? null : UnitTimelineRunner.IoTimingsOf(ip, m),
                m => dev == null ? null : UnitTimelineRunner.InternalInputsOf(dev, m),
                (m, n) => _backets.Contains((m, n)), ArmAtStart, fixedDeltaTime, 1f,
                UnitTimeline.StepOrder.ComFirst, due ? UnitTimeline.TimeBase.Due : UnitTimeline.TimeBase.StepTime,
                null, w => GD.Print("[KMX] 動作: " + w));
        }

        /// <summary>BacketInfo.json の機番・ユニット名（KMX の unitSetting.backetSetting が見つかる物＝バケット）</summary>
        HashSet<(string, string)> LoadBackets()
        {
            var set = new HashSet<(string, string)>();
            if (_s.Backet == "") return set;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(_s.Backet));
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    string S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : "";
                    set.Add((S("mechId"), S("name")));
                }
            }
            catch (Exception e) { Fail("BacketInfo.json を読めませんでした: " + e.Message); }
            return set;
        }

        /// <summary>
        /// 腕の長さを測った値（可動部 → mm）。KMX は MotionInternal の Start（RenewMoveDir → Derive）で 1 回だけ測って持ち続ける。
        /// Start は、ユニットを組んだ後の最初のフレームの区切りで走る（取付先への付け替え・可動部の整理・非表示の部品を外す、より前）ので、
        /// 同じ区切り（読み込みの輪の NextFrame の後）で、組み終えた回転の内部の動作のユニットを測る
        /// </summary>
        readonly Dictionary<IFrame, float> _armAtStart = new();

        void MeasureArmsAtStart()
        {
            foreach (var u in _build.Units)
            {
                var s = u.action;
                if (!u.hasMotion || u.destroyed || s == null || !s.isInternal || u.moveObject == null) continue;
                if (!(s.mode == 1 || s.mode == 3) || _armAtStart.ContainsKey(u.moveObject)) continue;
                _armAtStart[u.moveObject] = ArmRadiusMm(u.moveObject, UnitPose.MoveDirOf(s.axis));
            }
        }

        /// <summary>UnitTimelineRunner に渡す腕の長さ（Start の時に測った値。無ければ今の姿で測る）</summary>
        float ArmAtStart(IFrame move, Vec3 moveDir) => _armAtStart.TryGetValue(move, out var v) ? v : ArmRadiusMm(move, moveDir);

        /// <summary>
        /// KMX の MotionInternal.ArmRadiusMm の写し：可動部の下のメッシュの箱の 8 隅から、回る軸（可動部の位置を通る、親から見た動く向き）までの一番遠い距離 [mm]。
        /// 箱は読み込んだメッシュ（くっつける前。可動部の下はくっつけない）の物
        /// </summary>
        static float ArmRadiusMm(IFrame move, Vec3 moveDir)
        {
            if (move is not NodeFrame nf || !IsInstanceValid(nf.Node)) return 0f;
            var axis = (move.parent != null ? move.parent.TransformDirection(moveDir) : moveDir).normalized;
            var c = move.position;
            var r = 0f;
            foreach (var mi in CadScene.Walk(nf.Node).OfType<MeshInstance3D>())
            {
                if (mi.Mesh == null) continue;
                var b = mi.Mesh.GetAabb();
                var g = mi.GlobalTransform;
                for (var i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? b.Position.X : b.End.X, (i & 2) == 0 ? b.Position.Y : b.End.Y, (i & 4) == 0 ? b.Position.Z : b.End.Z);
                    var p = (g * corner).ToUnityPosition();
                    var d = p - c;
                    r = Math.Max(r, (d - Vec3.Dot(d, axis) * axis).magnitude);
                }
            }
            return r * 1000f;
        }

        /// <summary>
        /// 時刻ごとの動きの確かめ（動き）：答えの初めの時刻から 1 ステップずつ順に回し（並行リンクは前の答えの近くを選ぶので、途中へ飛ばない）、
        /// 刻みごとにユニット → チャックの子を書き、機構を置き直してから、ノードから読み戻した姿勢を答えと比べる。
        /// 許す差：ローカルの位置 0（機構のスロットは 1e-6・並行リンク 1e-5）、ローカルの向き（四元数の成分）1e-6（並行リンク 1e-5）。ワールドは差の最大だけ出す。
        /// 終わったら姿勢を初めに戻す
        /// </summary>
        string CheckTimelineMotion(TimelineRecord rec, TimelineTargets.RecordCheck res, StringBuilder sb)
        {
            var runner = MakeRunner((float)rec.FixedDeltaTime, _s.TimelineDue);
            // 初めの姿勢を残す（ユニット・チャックの子・答えの物すべて）
            var saved = new Dictionary<IFrame, TimelinePose>();
            void Keep(IFrame f) { if (f != null && !saved.ContainsKey(f)) saved[f] = new TimelinePose(f); }
            foreach (var e in runner.Entries)
            {
                Keep(e.Unit.moveObject);
                foreach (var (_, cs) in e.Unit.chuckChildren) Keep(cs?.moveObject);
            }
            foreach (var e in res.Entries.Where(x => x.Hit.Found)) { Keep(e.Hit.Root); Keep(e.Hit.Pivot); Keep(e.Hit.Model); }

            // 腕の長さ（回転の軸）：KMX の写しの値と、motion_internal の答えの armRadiusMm
            var armLines = new List<string>();
            int armCmp = 0, armOff = 0; float armMax = 0;
            var recDir = Path.GetDirectoryName(_s.CheckTimeline) ?? "";
            foreach (var e in runner.Entries.Where(x => x.IsRotate))
            {
                var path = Path.Combine(recDir, $"motion_internal_{e.Unit.Def.name}.json");
                if (!File.Exists(path)) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
                if (!doc.RootElement.TryGetProperty("input", out var inp) || !inp.TryGetProperty("armRadiusMm", out var am) || am.ValueKind != System.Text.Json.JsonValueKind.Number) continue;
                var want = am.GetSingle();
                var got = ArmAtStart(e.Unit.moveObject, UnitPose.MoveDirOf(e.Unit.action.axis));
                var late = ArmRadiusMm(e.Unit.moveObject, UnitPose.MoveDirOf(e.Unit.action.axis));
                armCmp++;
                var d = Math.Abs(want - got);
                armMax = Math.Max(armMax, d);
                if (d > 0) armOff++;
                armLines.Add($"腕の長さ：{e.Unit.Def.name} 答え {want:R}mm・こちら（Start の時）{got:R}mm・差 {d:G3}mm・読み込みの後に測ると {late:R}mm" +
                             (e.Unit.action.acl == 1 || e.Unit.action.acl == 2 ? "（時間・角加速度で入れているので使わない）"
                              : e.Unit.action.actions.Any(a => a.acl > 0 || a.dcl > 0) ? "（加速度を G で入れている＝腕の長さを使う）" : "（G だが加速度・減速度が 0 なので使わない）"));
            }

            // 答えのユニット → 回す物
            var byName = runner.Entries.ToDictionary(e => e.Unit.Def.name, e => e);
            int notRun = rec.Units.Count(u => !byName.ContainsKey(u.Name));
            var stats = new Dictionary<string, (int n, int over, double lp, double lq, double wp, double wq)>();
            // 許す差を超えた物：物ごとに、初めの刻み・回数・最大の差
            var overBy = new Dictionary<string, (int first, int n, double lp, double lq)>();
            int steps = 0;
            string timeNote = null;
            var guard = 0;
            do { runner.Step(); } while (runner.Time < rec.Frames[0].T && ++guard < 100000);
            var sw = Stopwatch.StartNew();
            for (int f = 0; f < rec.Frames.Count; f++)
            {
                if (f > 0) runner.Step();
                var frame = rec.Frames[f];
                if (runner.Time != frame.T) { timeNote = $"刻み {f}：時刻が違う（答え {frame.T}・こちら {runner.Time}）"; break; }
                runner.Write();
                _mechs?.Renew();
                steps++;
                foreach (var e in res.Entries)
                {
                    if (!e.Hit.Found) continue;
                    var uf = frame.U[e.Unit];
                    var pose = e.Kind == "move" ? uf.Move
                        : e.Kind == "slot" ? uf.Slots[res.Entries.Where(x => x.Unit == e.Unit && x.Kind == "slot").ToList().IndexOf(e)]
                        : uf.Chuck[res.Entries.Where(x => x.Unit == e.Unit && x.Kind == "chuck").ToList().IndexOf(e)];
                    var ru = rec.Units[e.Unit];
                    var parallel = e.Kind == "slot" && ru.ExType == 3;
                    var cat = e.Kind == "move" ? (ru.IsRotate ? "動作部（回転）" : "動作部（直動）")
                        : e.Kind == "chuck" ? "チャックの子" : parallel ? "機構の部品（並行リンク）" : "機構の部品";
                    double posTol = e.Kind == "slot" ? (parallel ? 1e-5 : 1e-6) : 0, rotTol = parallel ? 1e-5 : 1e-6;
                    void Cmp(IFrame fr, double[] r, string which)
                    {
                        if (fr == null || r == null) return;
                        var lp = fr.localPosition; var lq = fr.localRotation; var wp = fr.position; var wq = fr.rotation;
                        double dlp = Math.Max(Math.Abs(lp.x - (float)r[0]), Math.Max(Math.Abs(lp.y - (float)r[1]), Math.Abs(lp.z - (float)r[2])));
                        double dlq = QuatDiff(lq, r, 3), dwq = QuatDiff(wq, r, 10);
                        double dwp = Math.Max(Math.Abs(wp.x - r[7]), Math.Max(Math.Abs(wp.y - r[8]), Math.Abs(wp.z - r[9])));
                        stats.TryGetValue(cat, out var s);
                        var over = dlp > posTol || dlq > rotTol;
                        stats[cat] = (s.n + 1, s.over + (over ? 1 : 0), Math.Max(s.lp, dlp), Math.Max(s.lq, dlq), Math.Max(s.wp, dwp), Math.Max(s.wq, dwq));
                        if (over)
                        {
                            var key = $"{cat} {e.Label} {which}";
                            overBy.TryGetValue(key, out var o);
                            overBy[key] = (o.n == 0 ? f : o.first, o.n + 1, Math.Max(o.lp, dlp), Math.Max(o.lq, dlq));
                        }
                    }
                    Cmp(e.Hit.Root, pose.R, "r");
                    Cmp(e.Hit.Pivot, pose.P, "p");
                    if (!e.Hit.RootIsModel) Cmp(e.Hit.Model, pose.M, "m");
                }
            }
            var ms = sw.Elapsed.TotalMilliseconds;
            // 初めの姿勢に戻し、機構を置き直す
            foreach (var p in saved.Values) p.Restore();
            _mechs?.Renew();

            var lines = new List<string>
            {
                $"時刻ごとの動きの確かめ（動き・{(_s.TimelineDue ? "予定の時刻から" : "見つけたステップから")}・ComInner が先・刻み {rec.FixedDeltaTime:R}s）：" +
                $"刻み {steps}/{rec.Frames.Count}・回したユニット {runner.Entries.Count}・答えにあって回さないユニット {notRun}" +
                (runner.Skipped.Count > 0 ? "・外した " + string.Join("・", runner.Skipped.Select(kv => $"{kv.Key} {kv.Value}")) : "・外した 0") +
                $"・かかった時間 {ms:0} ms" + (timeNote != null ? "・" + timeNote : "")
            };
            foreach (var kv in stats.OrderBy(k => k.Key, StringComparer.Ordinal))
                lines.Add($"  {kv.Key}：比べた {kv.Value.n}・許す差を超えた {kv.Value.over}・最大 ローカルの位置 {kv.Value.lp:G3}m・向き {kv.Value.lq:G3}／ワールドの位置 {kv.Value.wp * 1000:G3}mm・向き {kv.Value.wq:G3}");
            lines.Add($"  腕の長さ：比べた {armCmp}・違う {armOff}・一番大きい差 {armMax:G3}mm");
            foreach (var l in armLines) sb.AppendLine(l);
            foreach (var kv in overBy.OrderBy(k => k.Key, StringComparer.Ordinal))
                sb.AppendLine($"許す差を超えた：{kv.Key}：初めは刻み {kv.Value.first}・{kv.Value.n} 刻み・最大 ローカルの位置 {kv.Value.lp:G3}m・向き {kv.Value.lq:G3}");
            return string.Join("\n", lines);
        }

        /// <summary>四元数の成分の差の最大（q と −q は同じ向きなので、近いほう）</summary>
        static double QuatDiff(Quat q, double[] r, int i)
        {
            double a = Math.Max(Math.Max(Math.Abs(q.x - r[i]), Math.Abs(q.y - r[i + 1])), Math.Max(Math.Abs(q.z - r[i + 2]), Math.Abs(q.w - r[i + 3])));
            double b = Math.Max(Math.Max(Math.Abs(q.x + r[i]), Math.Abs(q.y + r[i + 1])), Math.Max(Math.Abs(q.z + r[i + 2]), Math.Abs(q.w + r[i + 3])));
            return Math.Min(a, b);
        }

        // 引けなかった可動部（UnitInfo の path があるのに、どの GLB にもそのノードが無い物）と、引けなかった子のモデル。
        // ログと app_unmatched_<時刻>.txt に書く（path が空の物は KMX でも動作モデル無しなので、ここには入れない）
        void WriteUnmatched()
        {
            foreach (var u in _units.Units)
            {
                if (u.Path != "" && u.Move == null) _unmatched.Add($"{u.Name}：GLB に path のノードが無い（{u.Path}）");
                if (u.ChildrenFound < u.ChildPaths.Count)
                    _unmatched.Add($"{u.Name}：子のモデル {u.ChildPaths.Count - u.ChildrenFound} / {u.ChildPaths.Count} が GLB に無い");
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
            if (_s.TestManual) TestManual();
            foreach (var t in _testLog) GD.Print("[KMX] 確かめ: " + t);
            foreach (var h in _s.TestHide)
            {
                var root = CadScene.Walk(_modelRoot).OfType<Node3D>()
                    .FirstOrDefault(n => ("/" + _modelRoot.GetPathTo(n)).EndsWith("/" + h.TrimStart('/'), StringComparison.Ordinal));
                if (root == null) { Fail("--test-hide の部品が見つかりません: " + h); continue; }
                foreach (var mi in CadScene.Walk(root).OfType<MeshInstance3D>()) _selection.SetHidden(mi, true);
            }
        }

        /// <summary>
        /// --test-manual：機構のあるユニットごとに、主軸を手で動かす所の下の端・上の端へ動かして機構を置き直し、
        /// 機構の部品（主軸と各部位のモデル）がどれだけ動いたかを書き出す。最後は上の端に置き、最後に動かした機構の部位を選んだ形で残す
        /// </summary>
        void TestManual()
        {
            if (_mechs == null) { _testLog.Add("手で動かす: 機構が無い"); return; }
            MeshInstance3D last = null;
            foreach (var m in _mechs.Mechs)
            {
                var u = m.Unit;
                var head = $"手で動かす {MechTypeName(u.ex.type)} {u.Def.name}: ";
                var manual = MainAxisManual.For(u, ManualMechStatus(u));
                if (manual == null || !manual.CanMove) { _testLog.Add(head + "動かない（" + (manual?.Reason ?? "ユニットなし") + "）"); continue; }
                var parts = u.ex.axisInfos.Select(a => a.model).Prepend(u.ex.mainAxis?.model).OfType<NodeFrame>()
                    .Where(f => IsInstanceValid(f.Node)).Distinct().ToList();
                List<Vector3> Pose() => parts.Select(f => f.Node.GlobalPosition).ToList();
                float lo = float.IsInfinity(manual.Min) ? manual.Origin - 20 : manual.Min, hi = float.IsInfinity(manual.Max) ? manual.Origin + 20 : manual.Max;
                // 回転で 360° の幅だと端と端は同じ姿勢なので、下の端から幅の半分まで動かす
                if (manual.UnitText == "°" && hi - lo >= 359.9f) hi = (lo + hi) / 2;
                manual.Set(lo);
                _mechs.Renew();
                var a0 = Pose();
                manual.Set(hi);
                _mechs.Renew();
                var a1 = Pose();
                var moved = a0.Zip(a1, (p, q) => p.DistanceTo(q) * 1000).ToList();
                _testLog.Add(head + $"{lo:0.##}→{hi:0.##}{manual.UnitText} で、部品の動き " + string.Join("・", moved.Select(d => $"{d:0.#}mm")) +
                             $"（主軸と部位 {parts.Count} 個。{m.Status}）");
                foreach (var f in parts.Skip(1))
                {
                    last = CadScene.Walk(f.Node).OfType<MeshInstance3D>().FirstOrDefault(mi => mi.IsVisibleInTree()) ?? last;
                    if (last != null) break;
                }
            }
            if (last != null) _selection.Select(last);
        }

        void Fail(string msg)
        {
            _error = msg;
            GD.PushError(msg);
        }


        /// <summary>--shot-splash：今の画面を app_splash_<tag>_<時刻>.png に書く</summary>
        void SaveSplashShot(string tag)
        {
            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var path = Path.Combine(dir, $"app_splash_{tag}_{stamp}.png");
            GetViewport().GetTexture().GetImage()?.SavePng(path);
            GD.Print($"[KMX] 読み込み画面を撮った（{tag}）: {path}");
        }
        async System.Threading.Tasks.Task ShotAsync()
        {
            // 読み込み画面の退場を待つ（--shot-splash の時は、退場の途中を撮る）
            bool exitShot = false;
            while (_loading.Showing)
            {
                if (_s.ShotSplash && !exitShot && _loading.ExitElapsed >= 0.45f)
                {
                    SaveSplashShot("exit");
                    exitShot = true;
                }
                await NextFrame();
            }
            for (int i = 0; i < 30; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            // 読み込み直後の 1 秒（fps の数字は 1 秒の平均）を外して、2 秒の間の本当の fps を測る。--test-manual の時は、選んだ機構を往復させながら測る
            _testSweep = _s.TestManual ? 1 : 0;
            _renewTicks = 0;
            _renewCount = 0;
            var fsw = Stopwatch.StartNew();
            int frames = 0;
            while (fsw.Elapsed.TotalSeconds < 2)
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                frames++;
            }
            _testSweep = 0;
            GD.Print($"[KMX] fps 測り（読み込みの後 2 秒）: {frames / fsw.Elapsed.TotalSeconds:0.0}" +
                     (_s.TestManual ? $"（{(_manual is { CanMove: true } ? _manual.Unit.Def.name + " を往復させながら" : "動かせる機構なし")}）" : "") +
                     $"・機構の置き直し 1 フレーム平均 {(_renewCount > 0 ? _renewTicks * 1000.0 / Stopwatch.Frequency / _renewCount : 0):0.###} ms");
            UpdateHud();
            // 画面の数字を消して描画呼び出し・三角形を記録する（数字を出したままだと描画呼び出しが約 400 増える）
            bool hudWas = _hudPanel.Visible;
            _hudPanel.Visible = false;
            bool manualWas = _manualPanel.Visible;
            _manualPanel.Visible = false;
            for (int i = 0; i < 10; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var draws = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame);
            var tris = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalPrimitivesInFrame);
            GD.Print($"[KMX] 描画（画面の数字なし）: 描画呼び出し {draws:N0}・描く三角形 {tris:N0}");
            _hudPanel.Visible = hudWas;
            _manualPanel.Visible = manualWas;
            for (int i = 0; i < 5; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var dir = _s.OutDirAbsolute;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            GetViewport().GetTexture().GetImage()?.SavePng(Path.Combine(dir, $"app_{stamp}.png"));
            GetTree().Quit();
        }

        // ───────── 時間のメニュー ─────────

        /// <summary>
        /// 下のメニューバーと時間のメニューを作る（KMX の InfoMenu・CanvasMenuInfoScript.CreateCanvas・Initialize の写し）。
        /// BtnTime は内部処理（ComInner）がある時だけ押せる。KMX が ComInner を作るのは Postgres.json に内部通信（Type 10）の行がある時。
        /// 時間のメニューは閉じた形で始まる
        /// </summary>
        void BuildMenus()
        {
            var inner = false;
            try { inner = _s.Postgres != "" && TimeController.HasInner(File.ReadAllBytes(_s.Postgres)); }
            catch (Exception e) { GD.PushWarning("Postgres.json を読めませんでした（内部処理なしとして扱います）: " + e.Message); }

            _infoMenu = new InfoMenuBar();
            _uiLayer.AddChild(_infoMenu);
            // メニューバーの上にパネルを重ねないよう、自動配置で避ける対象にする
            KmxPanelLayout.Register(_infoMenu);
            // InfoMenu.prefab の 2 番目（BtnSetting の右）。マウスを乗せると、開くパネルの名前（タイトル）を出す
            _btnTime = _infoMenu.AddButton(1, "", () => TimeMenu.TitleText);
            _btnTime.Clicked += ToggleTimeMenu;
            _btnTime.Interactable = inner;

            var cycle = 0;
            if (inner)
            {
                var masters = TimeController.LoadMasterCycles(_s.TimeChart);
                cycle = TimeController.DefaultCycleOf(_actions, masters);
                // 論理の刻みは引数（既定は今の KMX の約 20 ms。1 ms でも回せる）
                _clock = _s.ClockStepMs > 0 ? new TimelineClock(_s.ClockStepMs / 1000f) : new TimelineClock();
                if (_s.ClockStepMs > 0) _clock.LogicStep = _ => { };   // 重さを測る口（論理が来たらここで回す）
                if (_build != null)
                {
                    // 内部の時計で動くユニット（KMX の ComInner → MotionInternal）。刻みは時計と同じ、順は ComInner が先、数え方は既定で形 C（予定の時刻から）
                    _runner = MakeRunner(_clock.StepSec, _s.TimelineDue);
                    // 仮：UnitTimeline にはまだ倍率・停止・step の口が無いので、止めている間は回さず、速さは 1 だけ、Prev/Next は時刻を動かさない
                    _clock.LogicStep = _ => { if (_clock.Playing) _runner.Step(); };
                    GD.Print($"[KMX] 内部の時計で動くユニット {_runner.Entries.Count}（機番 {_runner.Timelines.Count}・数え方 {(_s.TimelineDue ? "予定の時刻から" : "見つけたステップから")}）" +
                             (_runner.Skipped.Count > 0 ? "・外した " + string.Join("・", _runner.Skipped.Select(kv => $"{kv.Key} {kv.Value}")) : "・外した 0") +
                             "／時間のメニューの停止・速さ・Prev/Next は仮（止めている間は回さない・速さは 1 だけ・Prev/Next は動きに効かない）");
                }
                _timeCtl = new TimeController(_clock, cycle);
                _timeMenu = new TimeMenu(_timeCtl);
                _uiLayer.AddChild(_timeMenu);
                _timeMenu.Init();
                // パネル側の閉じるボタン・Esc で閉じた時に、ボタンの押下の色と開閉の印を合わせる（SyncClosed）
                _timeMenu.Closed += () =>
                {
                    _visibleInner = false;
                    _btnTime.SetOpen(false);
                };
            }
            GD.Print($"[KMX] 時間のメニュー: 内部処理 {(inner ? $"あり（初めの表示サイクル {cycle} ms）" : "なし（BtnTime は押せない）")}");
        }

        // 論理の重さの集計（--clock-step-ms の時だけ）
        double _clkSpan; int _clkFrames, _clkSteps, _clkMaxSteps; double _clkLogicMs, _clkMaxLogicMs;

        void MeasureClock(double delta)
        {
            _clkSpan += delta;
            _clkFrames++;
            _clkSteps += _clock.LastSteps;
            _clkMaxSteps = Math.Max(_clkMaxSteps, _clock.LastSteps);
            _clkLogicMs += _clock.LastLogicMs;
            _clkMaxLogicMs = Math.Max(_clkMaxLogicMs, _clock.LastLogicMs);
            if (_clkSpan < 2.0) return;
            GD.Print($"[KMX] 時計の刻み {_s.ClockStepMs:0.###} ms: {_clkFrames} フレーム、1 フレームの刻み 平均 {(double)_clkSteps / _clkFrames:0.0}・最大 {_clkMaxSteps}、" +
                     $"論理 平均 {_clkLogicMs / _clkFrames:0.000} ms・最大 {_clkMaxLogicMs:0.000} ms、時刻 {_clock.TimeInt} ms");
            _clkSpan = 0; _clkFrames = _clkSteps = _clkMaxSteps = 0; _clkLogicMs = _clkMaxLogicMs = 0;
        }

        /// <summary>BtnTime（btnInner_onClick）</summary>
        void ToggleTimeMenu()
        {
            _visibleInner = !_visibleInner && _btnTime.Interactable;
            if (_timeMenu != null)
            {
                if (_visibleInner) _timeMenu.Open();
                else _timeMenu.Close();
            }
            _btnTime.SetOpen(_visibleInner);
        }

        // ───────── 操作 ─────────

        public override void _Input(InputEvent e)
        {
            // 窓の共通の振る舞い（押した窓を前へ・Esc で前の窓を閉じる・Tab で入力欄を移る）
            if (KmxWindows.HandleInput(e, GetViewport())) GetViewport().SetInputAsHandled();
        }

        public override void _UnhandledInput(InputEvent e)
        {
            if (e is InputEventKey { Pressed: true, Echo: false } k && k.Keycode == Key.H && _hudPanel != null)
            {
                // KMX の割り当てに無いキー（H）で、KMX に無い表示（左上の説明・左下の主軸の案内）を一緒に入・切
                _helpShown = !_helpShown;
                _hudPanel.Visible = _helpShown;
                if (_manualPanel != null) _manualPanel.Visible = _helpShown;
                return;
            }
            if (e is InputEventKey { Pressed: true, Echo: false } n && n.Keycode == Key.N && _manual is { CanMove: true })
            {
                // KMX の割り当てに無いキー（N）で、主軸を原点へ
                _manual.Set(_manual.Origin);
                UpdateManual();
                return;
            }
            if (_selection != null && _selection.HandleInput(e)) UpdateHud();
            _kmxCam.HandleInput(e);
        }

        public override void _Process(double delta)
        {
            _floor?.Update(_camera);   // KMX の FloorAutoHide（読み込み中も）
            if (!_ready) return;
            // 内部処理の時計（KMX は読み込みの後、物理のステップごとに進める）
            // 1 フレームの中で刻みの数だけ論理を回し、ノードへ書くのはこの後に 1 回
            if (_clock != null)
            {
                _clock.Advance(delta);
                // ユニットの可動部とチャックの子へ書くのは、フレームの最後に 1 回（機構の Renew はこの後）
                _runner?.Write();
                if (_s.ClockStepMs > 0) MeasureClock(delta);
            }
            // 選んだ部品が替わったら、手で動かすユニットを選び直す
            var sel = _selection?.Selected != null && IsInstanceValid(_selection.Selected) ? _selection.Selected : null;
            if (sel != _manualFor)
            {
                _manualFor = sel;
                _manual = MainAxisManual.For(UnitOf(sel), ManualMechStatus(UnitOf(sel)));
                UpdateManual();
            }
            // KMX の割り当てに無いキー（J＝−・K＝＋）を押している間、主軸を動かす（動かしてから機構を置き直す）
            if (_manual is { CanMove: true })
            {
                int sign = (Input.IsPhysicalKeyPressed(Key.K) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.J) ? 1 : 0);
                if (_testSweep != 0)
                {
                    // 確かめ：端で向きを変えて往復させる
                    if (_manual.Value >= _manual.Max) _testSweep = -1;
                    else if (_manual.Value <= _manual.Min) _testSweep = 1;
                    sign = _testSweep;
                }
                if (sign != 0)
                {
                    _manual.Set(_manual.Value + sign * _manual.Speed * (float)delta);
                    UpdateManual();
                }
            }
            var rt = Stopwatch.GetTimestamp();
            _mechs?.Renew();
            _renewTicks += Stopwatch.GetTimestamp() - rt;
            _renewCount++;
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
                sb.AppendLine($"非表示モデル: 外した部品 {_hidden.RemovedInstances:N0}（行 {_hidden.RowsUsed}/{_hidden.RowsTotal}・カバー {_hidden.RowsCover} は表示）" + (_hidden.KeptHidden > 0 ? $"・機構の部品を含むので外さず見えなくした {_hidden.KeptHidden}" : ""));
            if (_units != null)
                sb.AppendLine($"可動部: {_movables.Count}・一緒に動く子のモデル {_childParts}（UnitInfo のユニット {_units.Units.Count}：path 有 {_units.WithPath}・空 {_units.EmptyPath}" +
                              (_movableLost > 0 ? $"・非表示モデルの中 {_movableLost}" : "") + "）");
            if (_exMechs != null || _actions != null)
                sb.AppendLine($"拡張機構の設定 {_exMechs?.Count ?? 0}（" +
                              string.Join("・", (_exMechs ?? new()).GroupBy(e => e.type).OrderBy(g => g.Key).Select(g => $"{MechTypeName(g.Key)} {g.Count()}")) +
                              $"）・動作設定 {_actions?.Count ?? 0}" +
                              (_build != null ? $"・入れ物を組んだユニット {_build.Units.Count(u => u.hasMotion && !u.destroyed)}・機構 {_build.Units.Count(u => u.ex != null)}" : ""));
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
                      "R＝最初の位置  O＝視点の初期化  F＝フォーカス  Shift＋F＝選んだ部品を回転中心に  H＝この表示\n" +
                      "K・J・N＝選んだ動作ユニットの主軸を手で動かす（仮。左下に案内）");
            _hud.Text = sb.ToString().Replace("\r\n", "\n");   // Windows の改行のままだと行が空く
        }

        /// <summary>
        /// 非表示でも外さない、機構が位置を読む・置く部品（主軸・各部位のモデル・回転中心の部品・ピボット・指令のダミー・作業エリア）。
        /// KMX では非表示は無効にするだけなので、隠れた回転中心の部品の位置も読める（7603 のピストンクランクで要る）
        /// </summary>
        HashSet<Node> MechKeepNodes()
        {
            var keep = new HashSet<Node>();
            if (_build == null) return keep;
            void Add(IFrame f)
            {
                if (f is NodeFrame nf && IsInstanceValid(nf.Node)) keep.Add(nf.Node);
            }
            foreach (var ex in _build.Units.Select(u => u.ex).Where(e => e != null))
            {
                Add(ex.workSpace);
                Add(ex.commandModel);
                Add(ex.driveObject);
                foreach (var a in new[] { ex.mainAxis, ex.guideAxis, ex.pntAAxis, ex.sliderAxis }.Concat(ex.axisInfos).Where(a => a != null))
                {
                    Add(a.model);
                    Add(a.pivotSource);
                    Add(a.pivot);
                }
            }
            return keep;
        }

        /// <summary>選んだ部品を含む、一番奥の動作ユニット（入れ物のノードを親へたどる）</summary>
        KmxUnitBuild.Unit UnitOf(Node part)
        {
            for (var x = part; x != null; x = x.GetParent())
                if (_unitByNode.TryGetValue(x, out var u)) return u;
            return null;
        }

        /// <summary>機構があるユニットの、手で動かせない理由（機構を動かしている時と機構が無い時は null）</summary>
        string ManualMechStatus(KmxUnitBuild.Unit u)
        {
            if (u?.ex == null) return null;
            var m = _mechs?.Of(u);
            if (m == null) return $"{MechTypeName(u.ex.type)}の機構がつながっていないので動きません";
            return m.Running ? null : $"{MechTypeName(u.ex.type)}の機構が動かせないので動きません（{m.Status}）";
        }

        /// <summary>左下の、主軸を手で動かす（仮）の表示</summary>
        void UpdateManual()
        {
            if (_manualPanel == null) return;
            var sb = new StringBuilder();
            sb.AppendLine("主軸を手で動かす（仮）");
            if (_manualFor == null)
                sb.AppendLine("Ctrl＋左クリックで部品を選ぶと、その部品を含む動作ユニットの主軸を動かせます");
            else if (_manual == null)
                sb.AppendLine("選んだ部品は動作ユニットに入っていないので、動きません");
            else
            {
                var u = _manual.Unit;
                sb.AppendLine($"動作ユニット: {u.Def.name}" + (u.ex != null ? $"（{MechTypeName(u.ex.type)}の機構）" : ""));
                if (!_manual.CanMove)
                    sb.AppendLine(_manual.Reason);
                else
                {
                    // 小さな負の数が「-0」と出ないように丸めてから書く
                    static string N(float v) => (MathF.Round(v, 2) + 0f).ToString("0.##");
                    sb.AppendLine($"今の値: {N(_manual.Value)}{_manual.UnitText}（原点 {N(_manual.Origin)}{_manual.UnitText}）");
                    foreach (var line in _manual.Note.Split('\n').Where(l => l != "")) sb.AppendLine(line);
                    if (u.ex != null) sb.AppendLine("機構は主軸に付いて動きます");
                    sb.Append("K＝＋へ  J＝−へ（押している間）  N＝原点へ");
                }
            }
            _manualLabel.Text = sb.ToString().TrimEnd().Replace("\r\n", "\n");
            _manualPanel.Visible = _helpShown;
        }

        /// <summary>機構の種類の名前（KMX の ExMechScript の mechType）</summary>
        static string MechTypeName(int type) => type switch
        {
            0 => "スライダークランク",
            1 => "ゼネバ",
            2 => "レバー",
            3 => "並行リンク",
            4 => "揺動",
            5 => "ピストンクランク",
            _ => $"種類{type}",
        };

        static string RenderMethod() => RenderingServer.GetCurrentRenderingMethod() switch
        {
            "forward_plus" => "Forward+",
            "mobile" => "Mobile",
            "gl_compatibility" => "Compatibility",
            var m => m,
        };
    }
}
