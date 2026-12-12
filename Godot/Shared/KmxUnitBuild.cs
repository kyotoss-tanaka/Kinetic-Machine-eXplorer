using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;
using ChuckUnitSetting = Kmx.Core.Settings.ChuckUnitSetting<Kmx.Shared.KmxUnitBuild.UnitDef>;
using ChuckUnit = Kmx.Core.Settings.ChuckUnit<Kmx.Shared.KmxUnitBuild.UnitDef>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<Kmx.Core.Mechanisms.IFrame>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.Shared
{
    /// <summary>
    /// ユニットの入れ物と、拡張機構の親子を KMX と同じに組む（KMX の写し。refine-URP を読むだけ）。Godot に頼らず IFrame の上で組むので、CoreTests でも試す。
    /// 写した所と順（KMX の読み込みと同じ）：
    /// 1. ParameterLoader.CreateUnitObject：ユニットごとに入れ物（unitObject）と MovableObject_機番 を作り、動作モデル（path）・子のモデル・子のユニット・
    ///    拡張機構のスロットのモデルを引く。ユニットの順を SortUnitSettings で並べ替える（チャックの子が先、子のユニットが親より先）。
    /// 2. 読み込みの輪（ParameterLoader の Load Units）：動作モデルがあるユニットは子のモデルを集め、動作設定の種類か「動作設定なし」の決まりで
    ///    AxisMotionBase.SetUnitSettings に当たる時に PreModelRestruct（入れ物を動作モデルの親の下・同じ位置姿勢に置き、動作モデルと子を入れ物の下へ）、
    ///    続けて RenewUnitSetting の拡張機構（SetExMechSetting と ExMechScript.SetParameter）。
    ///    動作モデルが無く parent がある物は入れ物を消す（KMX の Destroy）。
    /// 3. 取付先モデル（attachPath）の下へ入れ物を移す。
    /// 4. 拡張機構の Start：スロットの回転中心のピボットを差し込む（ExMechScript.ApplyPivot）。機構の Initialize はエンジンの側（解く物ごと）で行う。
    /// チャックの子の親子（PreModelRestruct のチャックオブジェクト設定・SetChuckParent）も 2 の中で KMX と同じ順に行う。
    /// 写していない所（使っていれば Notes に書く）：スイッチ・シグナルタワーの位置の足し、
    /// リニア（MotionLinear の PreModelRestruct）、段ボール、動作可能な物を機番の入れ物へ移す整理（Organize Units。
    /// 一番上の入れ物だけをワールドを保って移すので、位置は変わらない）。
    /// </summary>
    public sealed class KmxUnitBuild
    {
        /// <summary>UnitInfo.json の 1 ユニット（KMX の UnitSetting のうち、親子に使う欄）</summary>
        public sealed class UnitDef
        {
            public string mechId = "", name = "", path = "", parent = "", attachPath = "";
            public bool sync, isRoboTimeChart;
            /// <summary>衝突検知（KMX の isCollision。UnitInfo.json の collision）</summary>
            public bool collision;
            public List<ChildDef> children = new();
        }

        public sealed class ChildDef
        {
            public string name = "", path = "";
            public bool isUnit;
        }

        /// <summary>UnitInfo.json を読む（親子に使う欄だけ）</summary>
        public static List<UnitDef> ParseUnits(byte[] json)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            static string S(System.Text.Json.JsonElement o, string k) =>
                o.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
            static bool B(System.Text.Json.JsonElement o, string k) =>
                o.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
            var list = new List<UnitDef>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var d = new UnitDef
                {
                    mechId = S(e, "mechId"), name = S(e, "name"), path = S(e, "path"), parent = S(e, "parent"),
                    attachPath = S(e, "attachPath"), sync = B(e, "sync"), isRoboTimeChart = B(e, "isRoboTimeChart"), collision = B(e, "collision"),
                };
                if (e.TryGetProperty("children", out var ch) && ch.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var c in ch.EnumerateArray())
                        d.children.Add(new ChildDef { name = S(c, "name"), path = S(c, "path"), isUnit = B(c, "isUnit") });
                list.Add(d);
            }
            return list;
        }

        /// <summary>組んだユニット 1 つ</summary>
        public sealed class Unit
        {
            public UnitDef Def;
            public IFrame unitObject, moveObject, attachObject;
            /// <summary>入れ物の下の MovableObject_機番（KMX の可動部の整理で一番上の入れ物を探す印。整理の後に消す）</summary>
            public IFrame movableMarker;
            /// <summary>KMX の unitSetting.children の childObject（同じ並び。引けなければ null）</summary>
            public readonly List<IFrame> childObjects = new();
            /// <summary>KMX の childrenObject（動作モデルがある時だけ集める）</summary>
            public readonly List<IFrame> childrenObject = new();
            public UnitActionSetting action;
            public ExMechSetting exMech;
            /// <summary>AxisMotionBase などを付けた（PreModelRestruct を通った）</summary>
            public bool hasMotion;
            /// <summary>入れ物を消した（KMX の Destroy。動作モデルが無く parent がある時）</summary>
            public bool destroyed;
            public ExMech ex;
            /// <summary>チャックの設定（KMX の AxisMotionBase.chuckSetting。読み込みの輪で結ぶ。無ければ null）</summary>
            public ChuckUnitSetting chuck;
            /// <summary>チャックの子（KMX の chuck.setting。名前で引いたユニット。無ければ null）</summary>
            public readonly List<(ChuckUnit info, Unit setting)> chuckChildren = new();
        }

        /// <summary>機構の軸 1 つ（KMX の ExMechAxisInfo）</summary>
        public sealed class Axis
        {
            public IFrame model, pivotSource, pivot;
            public readonly List<IFrame> children = new();
            public IFrame root => pivot ?? model;
        }

        /// <summary>組んだ拡張機構（KMX の ExMechScript.SetParameter までと ApplyPivot の結果）</summary>
        public sealed class ExMech
        {
            public int type;
            public IFrame workSpace, exObj;
            /// <summary>主軸の値を入れる所（MotionInternal が書く moveObject。主軸に回転中心があればピボット、揺動は指令のダミー）</summary>
            public IFrame driveObject;
            /// <summary>揺動・ピストンクランクの、指令を読むモデル（KMX の commandModel）</summary>
            public IFrame commandModel;
            public Axis mainAxis;
            public Axis guideAxis, pntAAxis, sliderAxis;
            public readonly List<Axis> axisInfos = new();
            public Vec3 mainDir, initAngle;
            public bool exModeChange, isDouble;
            /// <summary>子のユニットを載せる所（KMX の parentModel）</summary>
            public IFrame parentModel;
            /// <summary>主軸の動く軸（符号なし。MotionInternal の moveDir）</summary>
            public Vec3 mainAxisVector;
            /// <summary>主軸が回転か（KMX の ExMechScript.IsMainRotate）</summary>
            public bool isMainRotate;
            public readonly List<string> details = new();
            /// <summary>ExMechLooseParts の計画と、付け替えた結果（MeshBounds が無い時は null）</summary>
            public ExMechLooseParts.Plan loosePlan;
        }

        public readonly List<Unit> Units = new();
        /// <summary>ExMechLooseParts に渡すメッシュの箱（枠の座標・Unity の値。メッシュが無ければ null）。null なら付け替えを行わない</summary>
        public Func<IFrame, ExMechLooseParts.Box?> MeshBounds;
        /// <summary>付け替えの書き出しに使う path（KMX の PrefabObjects からの path。null なら一番上からの path）</summary>
        public Func<IFrame, string> PathOf;
        /// <summary>付け替えの文に出す名前（KMX の GameObject の名前。null なら IFrame.name）</summary>
        public Func<IFrame, string> NameOf;

        /// <summary>物の名前（KMX の GameObject の名前＝CAD の元の名前。NameOf が無ければ frame の名前）。KMX が作る _Pivot・_Command の名前はこれから作る</summary>
        public string NameOfFrame(IFrame f) => NameOf?.Invoke(f) ?? f.name;
        /// <summary>写していない所を使っていた時などの知らせ</summary>
        public readonly List<string> Notes = new();

        readonly Func<string, IFrame> find, create;
        readonly List<UnitActionSetting> actions;
        readonly List<ExMechSetting> exMechs;
        readonly Extras extras;

        /// <summary>
        /// 機構と親子には効かないが、「動作設定なし」のユニットに AxisMotionBase を付けるかの決まりに要る設定の有無（KMX の Find(mechId＋name)）と、
        /// チャックの子（ChuckUnitInfo。SortUnitSettings で先に並べる）
        /// </summary>
        public sealed class Extras
        {
            public Func<string, string, bool> hasShape = (_, _) => false, hasSwitch = (_, _) => false, hasTower = (_, _) => false,
                hasLed = (_, _) => false, hasBacket = (_, _) => false;
            /// <summary>チャックの設定（ChuckUnitInfo.json。KMX の chuckUnitSettings）</summary>
            public List<ChuckUnitSetting> chucks = new();
        }

        /// <param name="find">KMX の prefabObj.transform.Find(path)（引けなければ null）</param>
        /// <param name="create">KMX の new GameObject(name)（ワールドの原点・回転なし・大きさ 1・親なし）</param>
        public KmxUnitBuild(IEnumerable<UnitDef> units, List<UnitActionSetting> actions, List<ExMechSetting> exMechs,
            Func<string, IFrame> find, Func<string, IFrame> create, Extras extras = null)
        {
            this.find = find;
            this.create = create;
            this.actions = actions ?? new();
            this.exMechs = exMechs ?? new();
            this.extras = extras ?? new Extras();
            foreach (var d in units) Units.Add(new Unit { Def = d });
        }

        IFrame Find(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var f = find(path);
            if (f != null && !cadPaths.ContainsKey(f)) cadPaths[f] = path;
            return f;
        }

        readonly Dictionary<IFrame, string> cadPaths = new();

        /// <summary>
        /// 読み込んだ時の CAD の path（設定の JSON に書いてある path。UnitInfo・ExMechInfo で引いた物）。
        /// 組む時に作ったピボット・指令のダミーは、その代わりをしているモデルの path。どれでもなければ null
        /// </summary>
        public string CadPathOf(IFrame f) => f != null && cadPaths.TryGetValue(f, out var p) ? p : null;

        void SameCadPath(IFrame made, IFrame of)
        {
            var p = CadPathOf(of);
            if (p != null) cadPaths[made] = p;
        }

        /// <summary>1〜4 を KMX と同じ順で行う</summary>
        /// <summary>まとめて組む（試験など。拡張機構の Start は全部の後にまとめて行う）</summary>
        public void Build()
        {
            foreach (var _ in Steps()) { }
            foreach (var u in TakePendingStarts()) StartExMech(u);
        }

        /// <summary>組む途中の区切り（KMX の ParameterLoader.LoadParameter のユニットの繰り返しの 1 回と、取付先の付け替えの後）</summary>
        public readonly record struct Step(int Index, int Count, string UnitName, bool Attached);

        /// <summary>
        /// 1 段ずつ組む（KMX の LoadParameter と同じ順）：ユニットごとに入れ物・動作・拡張機構（SetUnitSettings）を組んで区切り、
        /// 全部の後で取付先へ付け替えて区切る。呼ぶ側は区切りで 1 フレーム返し（KMX の yield return null）、
        /// その時までに付けた拡張機構の Start（ApplyPivot と機構の Initialize）を行う（TakePendingStarts・StartExMech。Unity の Start は次のフレームに走るため）
        /// </summary>
        public IEnumerable<Step> Steps()
        {
            CreateUnitObject();
            // 同期機構＋バケットのユニットはチャックの親子付けから外す（KMX と同じく、並べ替えの後・ユニットの輪の前に設定から消す）
            foreach (var chuck in extras.chucks)
                chuck.children?.RemoveAll(c =>
                {
                    var x = Units.FirstOrDefault(d => d.Def.mechId == chuck.mechId && d.Def.name == c.name);
                    return x != null && x.Def.sync && extras.hasBacket(x.Def.mechId, x.Def.name);
                });
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                LoadUnit(u);
                if (u.ex != null) pendingStarts.Add(u);
                yield return new Step(i, Units.Count, u.Def.name, false);
            }
            foreach (var u in Units)
                if (u.attachObject != null && u.unitObject != null && !u.destroyed)
                    u.unitObject.parent = u.attachObject;
            yield return new Step(Units.Count, Units.Count, "", true);
        }

        // ───────── 5. 可動部の整理（ParameterLoader の Organize Units） ─────────

        /// <summary>機番ごとの "#機番"（KMX の movableObjs。可動部の整理で一番上の入れ物を移す先）</summary>
        public readonly Dictionary<string, IFrame> MechRoots = new();
        /// <summary>"#機番" の下の UndefinedUnits（KMX は入れ物が静的の時ここへ移す。KMX では入れ物は静的にならないので使われない）</summary>
        public readonly Dictionary<string, IFrame> UndefinedUnits = new();
        /// <summary>枠を消す（KMX の Destroy。印の MovableObject_機番 を消す時に呼ぶ。null なら親から外さず残す）</summary>
        public Action<IFrame> DestroyFrame;

        /// <summary>整理の順（KMX と同じく、印の親＝入れ物の名前の順。消したユニットは除く）。呼ぶ側はこの順に「Organize Unit : 名前」を出す</summary>
        public List<Unit> OrganizeOrder(Comparison<string> compare = null)
        {
            compare ??= (a, b) => string.Compare(a, b, StringComparison.CurrentCulture);
            var list = Units.Where(u => !u.destroyed && u.movableMarker != null && u.unitObject != null).ToList();
            list.Sort((a, b) => compare(a.unitObject.name, b.unitObject.name));
            return list;
        }

        /// <summary>
        /// 一番上の入れ物か（KMX：入れ物の祖先のどれか（一番上の物と自分は除く）が、印 MovableObject_ をすぐ下の子に持てば一番上ではない）
        /// </summary>
        public bool IsTopMost(Unit u)
        {
            var markers = new HashSet<IFrame>(Units.Where(x => !x.destroyed && x.movableMarker != null).Select(x => x.movableMarker));
            for (var p = u.unitObject.parent; p != null; p = p.parent)
            {
                if (p.parent == null) continue;   // 一番上（KMX の p.parent == null）は見ない
                if (p.children.Any(markers.Contains)) return false;
            }
            return true;
        }

        /// <summary>移した入れ物と、移す前と後のワールドの位置・向きの差の最大（確かめ用）</summary>
        public sealed class OrganizeResult
        {
            public readonly List<Unit> Moved = new();
            public double MaxPosDiff, MaxRotDiffDeg;
        }

        /// <summary>
        /// 可動部の整理（KMX の Organize Units）：一番上の入れ物を "#機番" の下へ移し（ワールドの位置・向きは保つ）、印の MovableObject_ を全部消す。
        /// KMX は入れ物の isStatic を見て UndefinedUnits へ移すが、入れ物は new GameObject で静的にならないので、いつも "#機番"。
        /// 写していない所：Rigidbody の整理（衝突検知）、DeviceObjects を消す所（Godot には無い）
        /// </summary>
        public OrganizeResult Organize(IEnumerable<Unit> order = null)
        {
            var res = new OrganizeResult();
            var list = (order ?? OrganizeOrder()).ToList();
            var tops = list.Where(IsTopMost).ToList();
            foreach (var u in tops)
            {
                var root = MechRoots.TryGetValue(u.Def.mechId, out var r) ? r : null;
                if (root == null) { Notes.Add($"{u.Def.name}: 機番 {u.Def.mechId} の入れ先が無い（KMX ではここで止まる）"); continue; }
                var (p0, q0) = (u.unitObject.position, u.unitObject.rotation);
                u.unitObject.parent = root;
                res.MaxPosDiff = Math.Max(res.MaxPosDiff, (u.unitObject.position - p0).magnitude);
                res.MaxRotDiffDeg = Math.Max(res.MaxRotDiffDeg, Quat.Angle(q0, u.unitObject.rotation));
                res.Moved.Add(u);
            }
            foreach (var u in Units.Where(x => x.movableMarker != null))
            {
                DestroyFrame?.Invoke(u.movableMarker);
                u.movableMarker = null;
            }
            return res;
        }

        readonly List<Unit> pendingStarts = new();

        /// <summary>まだ Start していない拡張機構のユニット（付けた順）を取り出す</summary>
        public List<Unit> TakePendingStarts()
        {
            var list = pendingStarts.ToList();
            pendingStarts.Clear();
            return list;
        }

        /// <summary>拡張機構の Start の前半（ExMechScript.Initialize の ApplyPivot）。機構の Initialize は呼ぶ側（Core の解き方につなぐ所）</summary>
        public void StartExMech(Unit u) => StartExMech(u.ex);

        // ───────── 1. ParameterLoader.CreateUnitObject ─────────

        // 拡張機構のスロットのモデル（ExMechSetting の datas・children・main.children の path ごとに引いた物）
        /// <summary>設定の欄に結んだノード（KMX と同じく gameObject に持つ）</summary>
        static IFrame Obj(ExMechChildren c) => c?.gameObject;

        void CreateUnitObject()
        {
            foreach (var u in Units)
            {
                u.unitObject = create(u.Def.name);
                var movable = create("MovableObject_" + u.Def.mechId);
                u.movableMarker = movable;
                movable.parent = u.unitObject;
                // 機番と紐づけ（"#機番" と、その下の UndefinedUnits。可動部の整理で一番上の入れ物を移す先）
                if (!MechRoots.ContainsKey(u.Def.mechId))
                {
                    MechRoots[u.Def.mechId] = create("#" + u.Def.mechId);
                    var undefined = create("UndefinedUnits");
                    undefined.parent = MechRoots[u.Def.mechId];
                    UndefinedUnits[u.Def.mechId] = undefined;
                }
                if (u.Def.isRoboTimeChart)
                {
                    u.moveObject = create("RoboTimeChart");
                    u.moveObject.parent = u.unitObject;
                    u.moveObject.position = Vec3.zero;
                    u.Def.path = "";
                    u.Def.parent = "";
                    u.Def.children = new();
                }
                else if (u.Def.path != "")
                {
                    u.moveObject = Find(u.Def.path);
                }
                if (!string.IsNullOrEmpty(u.Def.attachPath))
                {
                    u.attachObject = Find(u.Def.attachPath);
                    if (u.attachObject == null) Notes.Add($"ユニット取付: {u.Def.name} の取付先モデル\"{u.Def.attachPath}\"が見つかりません");
                }
            }
            foreach (var u in Units)
                foreach (var c in u.Def.children)
                    u.childObjects.Add(!c.isUnit
                        ? (c.path != "" ? Find(c.path) : null)
                        : Units.FirstOrDefault(d => d.Def.name == c.name)?.unitObject);

            // ユニットの順（チャックの子を先に）
            var unitNames = Units.Select(d => d.Def.name).ToList();
            var tmp = new List<Unit>();
            foreach (var chuck in extras.chucks)
                foreach (var child in chuck.children)
                {
                    var c = Units.FirstOrDefault(d => d.Def.mechId == chuck.mechId && d.Def.name == child.name);
                    if (c != null && !tmp.Contains(c)) tmp.Add(c);
                }
            // 拡張機構のスロットのモデル
            foreach (var ex in exMechs)
            {
                foreach (var data in ex.datas)
                {
                    if (!string.IsNullOrEmpty(data.path)) data.gameObject = Find(data.path);
                    foreach (var child in data.children)
                        if (!string.IsNullOrEmpty(child.path)) child.gameObject = Find(child.path);
                }
                if (ex.main != null)
                    foreach (var child in ex.main.children)
                        if (!string.IsNullOrEmpty(child.path)) child.gameObject = Find(child.path);
            }
            SortUnitSettings(unitNames, Units.ToList(), tmp);
            Units.Clear();
            Units.AddRange(tmp);
        }

        void SortUnitSettings(List<string> unitNames, List<Unit> list, List<Unit> tmpUnits)
        {
            foreach (var u in list)
            {
                var kids = u.Def.children.FindAll(d => unitNames.Contains(d.name));
                if (kids.Count == 0)
                {
                    if (!tmpUnits.Contains(u)) tmpUnits.Add(u);
                }
                else
                {
                    var t = new List<Unit>();
                    foreach (var c in kids)
                    {
                        var x = Units.FirstOrDefault(d => d.Def.name == c.name);
                        if (x != null) t.Add(x);
                    }
                    SortUnitSettings(unitNames, t, tmpUnits);
                    if (!tmpUnits.Contains(u)) tmpUnits.Add(u);
                }
            }
        }

        // ───────── 2. 読み込みの輪 ─────────

        void LoadUnit(Unit u)
        {
            var d = u.Def;
            u.childrenObject.Clear();
            if (u.moveObject == null)
            {
                if (d.parent != "")
                {
                    Notes.Add($"エラー：ユニット名「{d.name}」の親モデル「{d.parent}」が存在しません。");
                    Destroy(u);
                }
                return;
            }
            for (int i = 0; i < d.children.Count; i++)
                if (u.childObjects[i] != null && !IsDestroyed(u.childObjects[i])) u.childrenObject.Add(u.childObjects[i]);
            u.exMech = SettingsFiles.FindExMech(exMechs, d.mechId, d.name);
            u.action = SettingsFiles.FindAction(actions, d.mechId, d.name);
            // チャック設定更新（KMX と同じく、子のユニットは名前だけで引く）
            u.chuck = extras.chucks.FirstOrDefault(c => c.mechId == d.mechId && c.name == d.name);
            u.chuckChildren.Clear();
            if (u.chuck != null)
                foreach (var c in u.chuck.children)
                {
                    var x = Units.FirstOrDefault(d2 => d2.Def.name == c.name);
                    c.setting = x?.Def;   // KMX の chuck.setting = unitSettings.Find(d => d.name == chuck.name)
                    u.chuckChildren.Add((c, x));
                }
            if (u.action != null)
            {
                var a = u.action;
                // 内部・外部・動作テーブル・ロボット・リニア・平面リニア・コンベア・型替え（どれも SetUnitSettings を通る）
                bool known = a.file || a.mode is >= 0 and <= 8;
                if (a.mode == 5 && !a.file) Notes.Add($"{d.name}: リニア（MotionLinear の PreModelRestruct）は写していない");
                if (known) SetUnitSettings(u);
            }
            else
            {
                bool isFamily = Units.Any(x => x.Def.children.Any(c => c.name == d.name));
                bool isChuckChild = extras.chucks.Any(c => c.children.Any(x => x.name == d.name));
                bool isSyncBacket = d.sync && extras.hasBacket(d.mechId, d.name);
                if (isFamily || (!d.sync && d.parent != "") || extras.hasShape(d.mechId, d.name) || extras.hasSwitch(d.mechId, d.name) ||
                    extras.hasTower(d.mechId, d.name) || extras.hasLed(d.mechId, d.name) || isSyncBacket || (d.collision && !isChuckChild))
                    SetUnitSettings(u);
            }
        }

        readonly HashSet<IFrame> destroyedFrames = new();
        bool IsDestroyed(IFrame f) => destroyedFrames.Contains(f);

        void Destroy(Unit u)
        {
            u.destroyed = true;
            destroyedFrames.Add(u.unitObject);
        }

        /// <summary>AxisMotionBase.SetUnitSettings（動作モデルが無ければ何もしない）</summary>
        void SetUnitSettings(Unit u)
        {
            if (u.moveObject == null) return;
            u.hasMotion = true;
            PreModelRestruct(u);
            // RenewUnitSetting の拡張機構（読み込み直しでない時）
            if (u.exMech != null && u.exMech.datas.Count > 0)
            {
                if (u.action == null)
                {
                    Notes.Add($"{u.Def.name}: 拡張機構があるが動作設定が無い（KMX ではここで止まる）");
                    return;
                }
                SetExMechSetting(u);
            }
        }

        /// <summary>
        /// AxisMotionBase.PreModelRestruct。子のユニットの SetChuckParent と、自分のチャックの子の親子（チャックオブジェクト設定）も KMX と同じ順で行う。
        /// 写していない所：スイッチ・シグナルタワーの位置の足し、チャックの子の衝突（SetCollision）・ワーク生成／削除の設定、バケットの所
        /// </summary>
        void PreModelRestruct(Unit u)
        {
            var unit = u.unitObject;
            var move = u.moveObject;
            unit.parent = move.parent;
            unit.localPosition = move.localPosition;
            unit.localEulerAngles = move.localEulerAngles;
            move.parent = unit;
            move.localPosition = Vec3.zero;
            move.localEulerAngles = Vec3.zero;
            foreach (var child in u.childrenObject)
            {
                child.parent = move;
                // 子のオブジェクトのチャックユニットも移す（KMX：child に AxisMotionBase があれば SetChuckParent）
                var cu = Units.FirstOrDefault(x => x.unitObject == child);
                if (cu != null && cu.hasMotion)
                {
                    SetChuckParent(cu);
                    if (extras.hasSwitch(cu.Def.mechId, cu.Def.name) || extras.hasTower(cu.Def.mechId, cu.Def.name))
                        Notes.Add($"{cu.Def.name}: スイッチ・シグナルタワーの位置の足しは写していない");
                }
            }
            // チャックオブジェクト設定
            if (u.chuck != null)
            {
                foreach (var (info, cs) in u.chuckChildren)
                {
                    // KMX は名前で引けない時 chuck.setting が null で止まる（NullReferenceException）。ここでは知らせて飛ばす
                    if (cs == null)
                    {
                        Notes.Add($"{u.Def.name}: チャックの子「{info.name}」のユニットが無い（KMX ではここで止まる）");
                        continue;
                    }
                    // 一旦ユニットの親子関係を生成
                    if (cs.moveObject != null)
                    {
                        if (cs.moveObject.parent == cs.unitObject)
                            Notes.Add($"{u.Def.name}: チャックの子「{info.name}」は組み直し済み（入れ物を自分の下には置けない。KMX と同じく親はそのまま）");
                        else
                            cs.unitObject.parent = cs.moveObject.parent;
                        cs.unitObject.localPosition = cs.moveObject.localPosition;
                        cs.unitObject.localEulerAngles = cs.moveObject.localEulerAngles;
                        // 動作オブジェクトを移動
                        cs.moveObject.parent = cs.unitObject;
                        cs.moveObject.localPosition = Vec3.zero;
                        cs.moveObject.localEulerAngles = Vec3.zero;
                        // 子オブジェクト移動
                        foreach (var child in cs.childrenObject)
                            child.parent = cs.moveObject;
                    }
                }
            }
        }

        /// <summary>AxisMotionBase.SetChuckParent：チャックの子の入れ物を、自分（入れ物）と同じ親の下へ</summary>
        void SetChuckParent(Unit u)
        {
            if (u.chuck == null) return;
            foreach (var (_, cs) in u.chuckChildren)
                if (cs?.unitObject != null)
                    cs.unitObject.parent = u.unitObject.parent;
        }

        // ───────── 拡張機構（AxisMotionBase.SetExMechSetting・ExMechScript.SetParameter） ─────────

        void SetExMechSetting(Unit u)
        {
            var es = u.exMech;
            if (es.datas.Count == 0 || Obj(es.datas[0]) == null)
            {
                // KMX は datas[0] のモデルに ExMechScript を付けるので、無いとここで止まる
                Notes.Add($"{u.Def.name}: 拡張機構の 1 つ目のスロットのモデルが無い（KMX ではここで止まる）");
                return;
            }
            var ex = new ExMech { type = es.type };
            u.ex = ex;
            // 腕に付いているのに CAD では組立の直下にある部品を、どの腕に付けるか先に決めておく（付け替えはこの関数の終わり）
            if (MeshBounds != null)
                ex.loosePlan = ExMechLooseParts.Make(es, Obj, u.moveObject, u.childrenObject,
                    Units.SelectMany(x => new[] { x.unitObject, x.moveObject }), MeshBounds, PathOf, NameOf);
            // 主軸の回転中心（主軸のタブの種別＝回転中心の子モデル）：動作モデルをピボットで包んで差し替える
            var mainPivot = es.main?.children?.Find(d => d.type >= 1 && Obj(d) != null);
            if (mainPivot != null)
            {
                var center = Obj(mainPivot).position;
                var pivotGo = create(NameOfFrame(u.moveObject) + "_Pivot");
                SetParentLocal(pivotGo, u.moveObject.parent);
                pivotGo.localRotation = u.moveObject.localRotation;
                pivotGo.localScale = Vec3.one;
                pivotGo.position = center;
                SameCadPath(pivotGo, u.moveObject);
                u.moveObject.parent = pivotGo;
                ex.details.Add($"主軸の回転中心を {Obj(mainPivot).name} の原点 {center} に設定");
                u.moveObject = pivotGo;
            }
            // ユニット追加
            var exObj = create(u.Def.name + "(ExMech)");
            exObj.parent = u.unitObject;
            exObj.localPosition = Vec3.zero;
            exObj.localEulerAngles = Vec3.zero;
            exObj.localScale = Vec3.one;
            ex.exObj = exObj;
            SetParameter(u, ex);
            ex.driveObject = u.moveObject;
            // 揺動は指令だけを受けるダミーに moveObject をすり替える
            if (es.type == 4)
            {
                var rod = u.moveObject;
                var command = create(NameOfFrame(rod) + "_Command");
                SetParentLocal(command, rod.parent);
                command.localPosition = rod.localPosition;
                command.localRotation = rod.localRotation;
                command.localScale = Vec3.one;
                SameCadPath(command, rod);
                u.moveObject = command;
                ex.driveObject = command;
                ex.commandModel = command;
                ex.details.Add($"動作指令を {command.name} に分離（ロッド={rod.name}）");
            }
            else if (es.type == 5)
            {
                ex.commandModel = u.moveObject;
            }
            // 親子関係チェック
            var datas = es.datas.Where(d => Obj(d) != null).ToList();
            var isChild = datas.ToDictionary(d => d, d => datas.Any(o => o != d && IsChildOf(Obj(d), Obj(o))));
            foreach (var data in datas)
            {
                if (isChild[data]) continue;
                Obj(data).parent = exObj;
                foreach (var child in data.children)
                {
                    if (Obj(child) == null || child.type == 2) continue;
                    Obj(child).parent = Obj(data);
                }
            }
            // 拡張機構なら子のユニットは機構の動作端へ
            if (ex.parentModel != null)
            {
                foreach (var child in u.childrenObject)
                    if (child.children.Any(c => c.name.StartsWith("MovableObject_", StringComparison.Ordinal)))
                        child.parent = ex.parentModel;
            }
            // 組立の直下で腕に入っていない部品を、触れている腕に付ける
            if (ex.loosePlan != null)
            {
                var msg = ExMechLooseParts.Apply(ex.loosePlan);
                if (msg != null) ex.details.Add(msg);
            }
            else Notes.Add($"{u.Def.name}: メッシュの箱が渡されていないので ExMechLooseParts（腕に付ける部品）を行わない");
        }

        /// <summary>Unity の SetParent(parent, false)：ローカルの値をそのままに親を替える</summary>
        static void SetParentLocal(IFrame f, IFrame parent)
        {
            var lp = f.localPosition;
            var lr = f.localRotation;
            var ls = f.localScale;
            f.parent = parent;
            f.localPosition = lp;
            f.localRotation = lr;
            f.localScale = ls;
        }

        static bool IsChildOf(IFrame f, IFrame of)
        {
            for (var p = f; p != null; p = p.parent)
                if (p == of) return true;
            return false;
        }

        /// <summary>ExMechScript.SetParameter</summary>
        void SetParameter(Unit u, ExMech ex)
        {
            var es = u.exMech;
            var a = u.action;
            float floatAngle = 0f;
            var e = u.unitObject.localEulerAngles;
            switch (a.axis)
            {
                case 0: ex.mainDir = a.dir >= 0 ? Vec3.right : Vec3.left; floatAngle = e.x; break;
                case 1: ex.mainDir = a.dir >= 0 ? Vec3.up : Vec3.down; floatAngle = e.y; break;
                case 2: ex.mainDir = a.dir >= 0 ? Vec3.forward : Vec3.back; floatAngle = e.z; break;
            }
            ex.initAngle = ex.mainDir.normalized * floatAngle;
            ex.mainAxisVector = a.axis == 0 ? Vec3.right : (a.axis == 1 ? Vec3.up : Vec3.forward);
            ex.isMainRotate = a.mode == 1 || a.mode == 3;
            // ピストンクランクだけ false（ExMechScript と同じ。揺動は設定の値のまま入るが、揺動の計算は読まない）
            ex.exModeChange = es.type == 5 ? false : a.exModeChange;

            // 作業エリア（初期角度の分だけ戻す）
            ex.workSpace = create("WorkSpace");
            ex.workSpace.parent = u.unitObject;
            ex.workSpace.localPosition = Vec3.zero;
            ex.workSpace.localEulerAngles = -ex.initAngle;
            ex.workSpace.localScale = Vec3.one;

            ex.mainAxis = new Axis { model = u.moveObject };
            if (es.main != null)
            {
                foreach (var child in es.main.children)
                {
                    var go = Obj(child);
                    if (go == null || child.type == 2) continue;
                    go.parent = u.moveObject;
                    ex.mainAxis.children.Add(go);
                }
            }
            Axis Slot(int i)
            {
                var data = i < es.datas.Count ? es.datas[i] : null;
                var axis = new Axis { model = Obj(data) };
                if (data != null)
                    foreach (var child in data.children)
                    {
                        if (child.type == 1) axis.pivotSource = Obj(child);
                        else if (child.type == 2)
                        {
                            axis.pivotSource = Obj(child);
                            continue;
                        }
                        axis.children.Add(Obj(child));
                    }
                return axis;
            }
            switch (es.type)
            {
                case 0:
                    ex.sliderAxis = Slot(1);
                    ex.pntAAxis = Slot(0);
                    ex.guideAxis = Slot(2);
                    ex.parentModel = ex.sliderAxis.model;
                    break;
                case 1:
                    ex.guideAxis = Slot(0);
                    ex.sliderAxis = Slot(1);
                    ex.parentModel = ex.sliderAxis.model;
                    break;
                case 2:
                    ex.sliderAxis = Slot(0);
                    ex.pntAAxis = Slot(1);
                    ex.guideAxis = Slot(2);
                    ex.parentModel = ex.sliderAxis.model;
                    break;
                case 3:
                    ex.isDouble = es.datas.Count > 5 && Obj(es.datas[3]) != null && Obj(es.datas[4]) != null && Obj(es.datas[5]) != null;
                    for (int i = 0; i < es.datas.Count; i++) ex.axisInfos.Add(Slot(i));
                    ex.parentModel = ex.isDouble ? ex.axisInfos[4].model : ex.axisInfos[0].model;
                    break;
                case 4:
                case 5:
                    for (int i = 0; i < es.datas.Count; i++) ex.axisInfos.Add(Slot(i));
                    ex.parentModel = ex.axisInfos.Count > 1 ? ex.axisInfos[1].model : null;
                    break;
            }
        }

        // ───────── 4. ExMechScript.Initialize の ApplyPivot ─────────

        void StartExMech(ExMech ex)
        {
            ApplyPivot(ex, ex.mainAxis);
            ApplyPivot(ex, ex.pntAAxis);
            ApplyPivot(ex, ex.sliderAxis);
            ApplyPivot(ex, ex.guideAxis);
            foreach (var axis in ex.axisInfos) ApplyPivot(ex, axis);
        }

        void ApplyPivot(ExMech ex, Axis axis)
        {
            if (axis == null || axis.model == null || axis.pivotSource == null || axis.pivot != null) return;
            var center = axis.pivotSource.position;
            var pivotGo = create(NameOfFrame(axis.model) + "_Pivot");
            SetParentLocal(pivotGo, axis.model.parent);
            pivotGo.localRotation = axis.model.localRotation;
            pivotGo.localScale = Vec3.one;
            pivotGo.position = center;
            SameCadPath(pivotGo, axis.model);
            axis.model.parent = pivotGo;
            axis.pivot = pivotGo;
            ex.details.Add($"{axis.model.name} の回転中心を {axis.pivotSource.name} の原点 {center} に設定");
        }
    }
}
