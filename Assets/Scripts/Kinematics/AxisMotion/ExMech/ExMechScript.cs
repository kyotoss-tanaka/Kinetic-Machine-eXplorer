using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Burst.Intrinsics;
using UnityEngine;
using UnityEngine.SocialPlatforms;
using Kmx.Core.Settings;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<UnityEngine.GameObject>;
using ExMechModel = Kmx.Core.Settings.ExMechModel<UnityEngine.GameObject>;
using ExMechChildren = Kmx.Core.Settings.ExMechChildren<UnityEngine.GameObject>;

/// <summary>
/// 拡張機構。FixedUpdate は主軸を動かすユニット（MotionInternal など順位 0 の物）の後に回す（2026-12-14。主軸を 1 ステップ遅れて読まないように）。
/// 7603 の記録では、もともとユニットの後に回っていた（この順にしても動きは変わらない）。モータ負荷・DANMEN（10000）・干渉の見張り（10001）はこれより後
/// </summary>
[DefaultExecutionOrder(100)]
public class ExMechScript : UseTagBaseScript
{
    /// <summary>
    /// ユニット設定
    /// </summary>
    [SerializeField]
    protected ExMechSetting exMechSetting;

    /// <summary>
    /// 機構タイプ 0:スライダークランク 1:ゼネバ機構 2:レバー機構 3:並行リンク機構 4:揺動機構
    /// </summary>
    [SerializeField]
    int mechType;

    /// <summary>
    /// 動作方向
    /// </summary>
    [SerializeField]
    Vector3 moveDir;

    /// <summary>
    /// 作業オブジェクト
    /// </summary>
    GameObject workSpace;

    /// <summary>
    /// 初期角度
    /// </summary>
    private Vector3 initAngle = Vector3.zero;

    /// <summary>
    /// 機構情報
    /// </summary>
    private ExMechInfo mechInfo;

    /// <summary>
    /// 親モデル
    /// </summary>
    public GameObject parentModel;

    /// <summary>
    /// 現在位置
    /// </summary>
    public Vector3 NowPos
    {
        get
        {
            return mechInfo.nowPos;
        }
    }

    /// <summary>
    /// 現在角度
    /// </summary>
    public Vector3 NowAngle
    {
        get
        {
            return mechInfo.nowAngle;
        }
    }

    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Start()
    {
        base.Start();

        // 初期化処理
        Initialize();
    }

    /// <summary>
    /// 周期処理
    /// </summary>
    protected override void FixedUpdate()
    {
        if (mechInfo == null)
        {
            return;
        }
        // 書き出し（ExMechTableExport）の範囲用に、主軸の値の動いた範囲を覚える
        TrackMainValue();
        if (mechType == 0)
        {
            // スライダークランク機構
            mechInfo.RenewPos();
        }
        else if (mechType == 1)
        {
            // ゼネバ機構
            mechInfo.RenewPos();
        }
        else if (mechType == 2)
        {
            // レバー機構
            mechInfo.RenewPos();
        }
        else if (mechType == 3)
        {
            // 並行リンク機構
            mechInfo.RenewPos();
        }
        else if (mechType == 4)
        {
            // 揺動機構
            mechInfo.RenewPos();
        }
        else if (mechType == 5)
        {
            // ピストンクランク機構
            mechInfo.RenewPos();
        }
    }

    /// <summary>
    /// 初期化処理
    /// </summary>
    private void Initialize()
    {
        if (mechInfo == null)
        {
            return;
        }
        // 回転中心が指定されたモデルへピボット空間を挿入する（未指定のモデルは従来どおり原点回転）
        ApplyPivot(mechInfo.mainAxis, mechInfo.report);
        ApplyPivot(mechInfo.pntAAxis, mechInfo.report);
        ApplyPivot(mechInfo.sliderAxis, mechInfo.report);
        ApplyPivot(mechInfo.guideAxis, mechInfo.report);
        foreach (var axis in mechInfo.axisInfos)
        {
            ApplyPivot(axis, mechInfo.report);
        }
        InitializeMechEx();
    }

    /// <summary>
    /// 回転中心（種別=回転中心の子モデル）が指定されたモデルに、ピボット空間を挿入する。
    /// 回転中心＝指定モデルの原点（KMXの共通規約。原点が関節/軸中心にあるノードを指定する）。
    /// ピボットは親と同じ向き（ローカル回転=単位）で挿入するため、既存のlocalEulerAngles指定の動作コードがそのまま効く。
    /// </summary>
    private static void ApplyPivot(ExMechAxisInfo axis, ExMechReport report)
    {
        if ((axis == null) || (axis.model == null) || (axis.pivotSource == null) || (axis.pivot != null))
        {
            return;
        }
        var center = axis.pivotSource.transform.position;
        var pivotGo = new GameObject(axis.model.name + "_Pivot");
        pivotGo.transform.SetParent(axis.model.transform.parent, false);
        // 元モデルと同じローカル姿勢で挿入する（root基準の初期姿勢が従来のモデル基準と一致し、後方互換になる）
        pivotGo.transform.localRotation = axis.model.transform.localRotation;
        pivotGo.transform.localScale = Vector3.one;
        pivotGo.transform.position = center;
        axis.model.transform.SetParent(pivotGo.transform, true);
        axis.pivot = pivotGo;
        report.Detail($"{axis.model.name} の回転中心を {axis.pivotSource.name} の原点 {center} に設定");
    }

    /// <summary>
    /// 子モデルリストを軸情報へ反映する（種別=回転中心はピボット参照として保持）。
    /// 回転中心(位置のみ)=type2 は回る中心の位置だけ使い、childrenに含めない（親子は変えない。止まっている部品にも、ほかの欄のモデルの中の部品にも使える）。
    /// </summary>
    private static void SetAxisChildren(ExMechAxisInfo axis, ExMechModel data)
    {
        foreach (var child in data.children)
        {
            if (child.type == 1)
            {
                axis.pivotSource = child.gameObject;
            }
            else if (child.type == 2)
            {
                axis.pivotSource = child.gameObject;
                continue;
            }
            axis.children.Add(child.gameObject);
        }
    }

    /// <summary>
    /// パラメータをセットする
    /// </summary>
    /// <param name="unitSetting"></param>
    /// <param name="obj"></param>
    public override void SetParameter(UnitSetting unitSetting, object obj)
    {
        base.SetParameter(unitSetting, obj);
        exMechSetting = (ExMechSetting)obj;
        mechType = exMechSetting.type;
        var floatAngle = 0f;

        // 主軸の動作方向取得
        switch (unitSetting.actionSetting.axis)
        {
            case 0:
                // X
                if (unitSetting.actionSetting.dir >= 0)
                {
                    moveDir = Vector3.right;
                }
                else
                {
                    moveDir = Vector3.left;
                }
                floatAngle = unitSetting.unitObject.transform.localEulerAngles.x;
                break;
            case 1:
                // Y
                if (unitSetting.actionSetting.dir >= 0)
                {
                    moveDir = Vector3.up;
                }
                else
                {
                    moveDir = Vector3.down;
                }
                floatAngle = unitSetting.unitObject.transform.localEulerAngles.y;
                break;
            case 2:
                // Z
                if (unitSetting.actionSetting.dir >= 0)
                {
                    moveDir = Vector3.forward;
                }
                else
                {
                    moveDir = Vector3.back;
                }
                floatAngle = unitSetting.unitObject.transform.localEulerAngles.z;
                break;
        }
        initAngle = moveDir.normalized * floatAngle;

        // 作業エリア作成(初期角度分オフセット)
        workSpace = new GameObject("WorkSpace");
        workSpace.transform.parent = unitSetting.unitObject.transform;
        workSpace.transform.localPosition = Vector3.zero;
        workSpace.transform.localEulerAngles = -initAngle;
        workSpace.transform.localScale = new(1, 1, 1);

        // 主軸設定
        var mainAxis = new ExMechAxisInfo
        {
            model = unitSetting.moveObject,
            children = new()
        };
        // 主軸の子モデル（旧データはmainなし）
        // ※種別=回転中心系はAxisMotionBase.SetExMechSettingがmoveObject自体をピボット化して処理済み
        if (exMechSetting.main != null)
        {
            foreach (var child in exMechSetting.main.children)
            {
                if (child.gameObject == null)
                {
                    continue;
                }
                if (child.type == 2)
                {
                    // 回転中心(位置のみ)は回る中心の位置だけ使う（親子は変えない）
                    continue;
                }
                // 通常行・回転中心(追従)行は主軸に追従させる
                child.gameObject.transform.parent = unitSetting.moveObject.transform;
                mainAxis.children.Add(child.gameObject);
            }
        }
        if (mechType == 0)
        {
            // スライダークランク機構
            mechInfo = new SliderCrankInfo
            {
                workSpace = workSpace,
                mainAxis = mainAxis,
                mainDir = moveDir,
                initAngle = initAngle,
                exModeChange = unitSetting.actionSetting.exModeChange
            };
            // 動作対象(距離で制御する部分)
            mechInfo.sliderAxis = new ExMechAxisInfo
            {
                model = exMechSetting.datas[1].gameObject,
                children = new()
            };
            SetAxisChildren(mechInfo.sliderAxis, exMechSetting.datas[1]);
            // コンロッド(主軸の連結部が原点)
            mechInfo.pntAAxis = new ExMechAxisInfo
            {
                model = exMechSetting.datas[0].gameObject,
                children = new()
            };
            SetAxisChildren(mechInfo.pntAAxis, exMechSetting.datas[0]);
            // LMガイド(動作方向の検出用)
            mechInfo.guideAxis = new ExMechAxisInfo
            {
                model = exMechSetting.datas[2].gameObject,
                children = new()
            };
            SetAxisChildren(mechInfo.guideAxis, exMechSetting.datas[2]);
            parentModel = mechInfo.sliderAxis.model;
        }
        else if (mechType == 1)
        {
            // ゼネバ機構
            mechInfo = new ExMechGenevaInfo
            {
                workSpace = workSpace,
                mainAxis = mainAxis,
                mainDir = moveDir,
                initAngle = initAngle,
                exModeChange = unitSetting.actionSetting.exModeChange
            };
            // 従動軸
            mechInfo.guideAxis = new ExMechAxisInfo
            {
                model = exMechSetting.datas[0].gameObject,
                children = new()
            };
            SetAxisChildren(mechInfo.guideAxis, exMechSetting.datas[0]);
            // 動作対象(距離で制御する部分)
            mechInfo.sliderAxis = new ExMechAxisInfo
            {
                model = exMechSetting.datas[1].gameObject,
                children = new()
            };
            SetAxisChildren(mechInfo.sliderAxis, exMechSetting.datas[1]);
            parentModel = mechInfo.sliderAxis.model;
        }
        else if (mechType == 2)
        {
            // レバー機構
            mechInfo = new ExMechLeverInfo
            {
                workSpace = workSpace,
                mainAxis = mainAxis,
                mainDir = moveDir,
                initAngle = initAngle,
                exModeChange = unitSetting.actionSetting.exModeChange
            };
            // 動作対象(距離で制御する部分)
            mechInfo.sliderAxis = new ExMechAxisInfo
            {
                model = exMechSetting.datas[0].gameObject,
                children = new()
            };
            SetAxisChildren(mechInfo.sliderAxis, exMechSetting.datas[0]);
            // カムフォロア(主軸の連結部が原点)
            mechInfo.pntAAxis = new ExMechAxisInfo
            {
                model = exMechSetting.datas[1].gameObject,
                children = new()
            };
            SetAxisChildren(mechInfo.pntAAxis, exMechSetting.datas[1]);
            // LMガイド(動作方向の検出用)
            mechInfo.guideAxis = new ExMechAxisInfo
            {
                model = exMechSetting.datas[2].gameObject,
                children = new()
            };
            SetAxisChildren(mechInfo.guideAxis, exMechSetting.datas[2]);
            parentModel = mechInfo.sliderAxis.model;
        }
        else if (mechType == 3)
        {
            // 並行リンク
            var isDouble = exMechSetting.datas[3].gameObject != null &&
                           exMechSetting.datas[4].gameObject != null &&
                           exMechSetting.datas[5].gameObject != null;
            mechInfo = new ExMechParallelLinkInfo
            {
                workSpace = workSpace,
                mainAxis = mainAxis,
                mainDir = moveDir,
                initAngle = initAngle,
                exModeChange = unitSetting.actionSetting.exModeChange,
                isDouble = isDouble
            };
            // アーム
            foreach (var data in exMechSetting.datas)
            {
                var axis = new ExMechAxisInfo
                {
                    model = data.gameObject,
                    children = new()
                };
                SetAxisChildren(axis, data);
                mechInfo.axisInfos.Add(axis);
            }
            if (isDouble)
            {
                parentModel = mechInfo.axisInfos[4].model;
            }
            else
            {
                parentModel = mechInfo.axisInfos[0].model;
            }
        }
        else if (mechType == 4)
        {
            // 揺動機構（直動軸の伸縮で揺動アームを振る）
            mechInfo = new ExMechSwingInfo
            {
                workSpace = workSpace,
                mainAxis = mainAxis,
                mainDir = moveDir,
                initAngle = initAngle,
                exModeChange = unitSetting.actionSetting.exModeChange,
                swingAxis = exMechSetting.swingAxis
            };
            // 直動軸本体 / 揺動アーム / リンク（連結部品）
            var slotNames = new[] { "直動軸本体", "揺動アーム", "リンク" };
            for (var i = 0; i < exMechSetting.datas.Count; i++)
            {
                var data = exMechSetting.datas[i];
                var axis = new ExMechAxisInfo
                {
                    model = data.gameObject,
                    children = new()
                };
                SetAxisChildren(axis, data);
                mechInfo.axisInfos.Add(axis);
                var slot = i < slotNames.Length ? slotNames[i] : $"予備{i}";
                mechInfo.report.Detail($"[{slot}] モデル={(data.gameObject != null ? data.gameObject.name : "なし")} " +
                    $"回転中心={(axis.pivotSource != null ? axis.pivotSource.name : "なし")} 子={axis.children.Count}");
            }
            mechInfo.report.Detail($"主軸(ロッド)={(unitSetting.moveObject != null ? unitSetting.moveObject.name : "null")} " +
                $"拡張機構モード変更={unitSetting.actionSetting.exModeChange}");
            // 回る軸の試しに使う可動範囲（指令のダミーの localPosition。MotionInternal と同じ書き方）
            SetSwingRange((ExMechSwingInfo)mechInfo);
            // アームに載る子ユニットはアームへ追従
            parentModel = mechInfo.axisInfos.Count > 1 ? mechInfo.axisInfos[1].model : null;
        }
        else if (mechType == 5)
        {
            // ピストンクランク機構（固定のシリンダのロッドの直動で、コンロッドを通してクランクを回す）
            var crank = new ExMechPistonCrankInfo
            {
                workSpace = workSpace,
                mainAxis = mainAxis,
                mainDir = moveDir,
                initAngle = initAngle,
                exModeChange = false,
                swingAxis = exMechSetting.swingAxis
            };
            mechInfo = crank;
            // コンロッド / クランク / 連結ピン
            var slotNames = new[] { "コンロッド", "クランク", "連結ピン" };
            for (var i = 0; i < exMechSetting.datas.Count; i++)
            {
                var data = exMechSetting.datas[i];
                var axis = new ExMechAxisInfo
                {
                    model = data.gameObject,
                    children = new()
                };
                SetAxisChildren(axis, data);
                mechInfo.axisInfos.Add(axis);
                var slot = i < slotNames.Length ? slotNames[i] : $"予備{i}";
                mechInfo.report.Detail($"[{slot}] モデル={(data.gameObject != null ? data.gameObject.name : "なし")} " +
                    $"回転中心={(axis.pivotSource != null ? axis.pivotSource.name : "なし")} 子={axis.children.Count}");
            }
            mechInfo.report.Detail($"主軸(ロッド)={(unitSetting.moveObject != null ? unitSetting.moveObject.name : "null")}");
            // 回る軸の試しに使う可動範囲（ロッドの localPosition。MotionInternal と同じ書き方）
            var (axisVec, range, source) = StrokeRangeLocal();
            crank.driveAxisLocal = axisVec;
            crank.rangeLocal.AddRange(range);
            crank.rangeSource = source;
            // クランクに載る子ユニットはクランクへ追従
            parentModel = mechInfo.axisInfos.Count > 1 ? mechInfo.axisInfos[1].model : null;
        }
        // 診断（可動範囲の試し）の範囲。揺動・ピストンクランク機構は StrokeRangeLocal を使う
        if ((mechInfo != null) && (mechType != 4) && (mechType != 5))
        {
            SetDiagRange(mechInfo);
        }
    }

    /// <summary>
    /// 揺動の可動範囲を入れる（StrokeRangeLocal の値をそのまま）
    /// </summary>
    private void SetSwingRange(ExMechSwingInfo swing)
    {
        var (axisVec, range, source) = StrokeRangeLocal();
        swing.driveAxisLocal = axisVec;
        swing.rangeLocal.AddRange(range);
        swing.rangeSource = source;
    }

    /// <summary>
    /// 揺動・ピストンクランク機構の可動範囲：動作表の目標・開始位置と、KMXTool の可動範囲（useStroke）を、
    /// MotionInternal が指令のモデル（揺動はダミー、ピストンクランク機構はロッド）に書くのと同じ localPosition（軸×(値×向き＋オフセット)/1000）にする。
    /// 動作表が回転（度）の時は使えないので、可動範囲だけ（無ければ機構の側で長さの割合）。
    /// axis＝ロッドの動く向き＝指令の動作の軸（機構の側で、指令のモデルの親でワールドに直す）
    /// </summary>
    private (Vector3 axis, List<Vector3> range, string source) StrokeRangeLocal()
    {
        var range = new List<Vector3>();
        var s = unitSetting?.actionSetting;
        if (s == null)
        {
            return (Vector3.right, range, "動作設定なし");
        }
        var axisVec = MainAxisVector;
        var notes = new List<string>();
        var actions = s.actions;
        if (IsMainRotate)
        {
            notes.Add("動作表は回転（度）なので使わない");
        }
        else if ((actions != null) && (actions.Count > 0))
        {
            foreach (var a in actions)
            {
                var d = a.dir == 0 ? 1 : a.dir;
                range.Add(axisVec * ((a.target * d + a.offset) / 1000f));
                range.Add(axisVec * (((a.target - a.stroke) * d + a.offset) / 1000f));
            }
            notes.Add($"動作表 {actions.Count} 行");
        }
        if (s.useStroke && (s.strokeMax > s.strokeMin))
        {
            var first = (actions != null) && (actions.Count > 0) ? actions[0] : null;
            var d = (first == null) || (first.dir == 0) ? 1 : first.dir;
            var off = first?.offset ?? 0f;
            range.Add(axisVec * ((s.strokeMin * d + off) / 1000f));
            range.Add(axisVec * ((s.strokeMax * d + off) / 1000f));
            notes.Add($"KMXTool の可動範囲 {s.strokeMin:0.#}〜{s.strokeMax:0.#}mm");
        }
        return (axisVec, range, notes.Count > 0 ? string.Join("・", notes) : "動作表・可動範囲なし");
    }

    /// <summary>
    /// 診断（可動範囲の試し）の範囲を入れる：動作表の目標・開始と、KMXTool の可動範囲（useStroke）を、MotionInternal が主軸に書く値にする。
    /// 回転：度（値×向き＋オフセット）。直動：m（同じ ÷1000）。exModeChange：m（値 ÷1000。向き・オフセットは機構が持つ）。動きには使わない
    /// </summary>
    private void SetDiagRange(ExMechInfo info)
    {
        var s = unitSetting?.actionSetting;
        if ((info == null) || (s == null))
        {
            return;
        }
        var exMode = s.exModeChange;
        var rotate = IsMainRotate && !exMode;
        float Conv(float v, int dir, float offset)
        {
            if (exMode)
            {
                return v / 1000f;
            }
            var x = v * (dir == 0 ? 1 : dir) + offset;
            return rotate ? x : x / 1000f;
        }
        var notes = new List<string>();
        var actions = s.actions;
        if ((actions != null) && (actions.Count > 0))
        {
            foreach (var a in actions)
            {
                info.diagRangeValues.Add(Conv(a.target, a.dir, a.offset));
                info.diagRangeValues.Add(Conv(a.target - a.stroke, a.dir, a.offset));
            }
            notes.Add($"動作表 {actions.Count} 行");
        }
        if (s.useStroke && (s.strokeMax > s.strokeMin))
        {
            var first = (actions != null) && (actions.Count > 0) ? actions[0] : null;
            info.diagRangeValues.Add(Conv(s.strokeMin, first?.dir ?? 1, first?.offset ?? 0f));
            info.diagRangeValues.Add(Conv(s.strokeMax, first?.dir ?? 1, first?.offset ?? 0f));
            notes.Add($"KMXTool の可動範囲 {s.strokeMin:0.#}〜{s.strokeMax:0.#}{(rotate ? "°" : "mm")}");
        }
        info.diagRangeSource = (notes.Count > 0 ? string.Join("・", notes) : "動作表・可動範囲なし") + (exMode ? "（exModeChange）" : "");
    }

    /// <summary>
    /// 機構の初期化
    /// </summary>
    private void InitializeMechEx()
    {
        if (mechType == 0)
        {
            // レバー機構
            mechInfo.Initialize();
        }
        else if (mechType == 1)
        {
            // ゼネバ機構
            mechInfo.Initialize();
        }
        else if (mechType == 2)
        {
            // レバー機構
            mechInfo.Initialize();
        }
        else if (mechType == 3)
        {
            // 並行リンク機構
            mechInfo.Initialize();
        }
        else if (mechType == 4)
        {
            // 揺動機構
            mechInfo.Initialize();
        }
        else if (mechType == 5)
        {
            // ピストンクランク機構
            mechInfo.Initialize();
        }
    }

    /// <summary>
    /// 指令値を載せるモデルを渡す（揺動機構のダミー）。
    /// 主軸を機構が書き換えるため、指令の入力を主軸から分離する
    /// </summary>
    public void SetCommandModel(GameObject model)
    {
        if (mechInfo != null)
        {
            mechInfo.commandModel = model;
        }
    }

    /// <summary>
    /// 目標座標セット
    /// </summary>
    /// <param name="move"></param>
    public void SetExTarget(Vector3 move)
    {
        if (mechInfo == null)
        {
            // 機構情報が未初期化（設定不備・初期化失敗）の場合は無視する
            // （ここでNREを出すとロードコルーチンが死んでF5が効かなくなる）
            return;
        }
        if (mechType == 4)
        {
            // 揺動機構: ユニットの動作方向(±)を駆動符号として反映する。
            // 駆動値を作るMotionInternal側のmoveDirは軸のみで±を持たないため、ここで符号を掛ける
            // （moveDirはこのクラスで動作設定のaxis+dirから作った±付きの単位軸ベクトル）
            var sign = (moveDir.x + moveDir.y + moveDir.z) < 0f ? -1f : 1f;
            move *= sign;
        }
        mechInfo.SetMovePos(move);
    }

    #region 書き出し用（ExMechTableExport）
    /// <summary>実行中に見た主軸の値の最小・最大（度・mm）。動いていなければ min&gt;max</summary>
    public float seenMin { get; private set; } = float.MaxValue;
    public float seenMax { get; private set; } = float.MinValue;

    /// <summary>機構タイプ</summary>
    public int MechType => mechType;

    /// <summary>機構の計算（書き出しで状態と確かめ用の値を読む）</summary>
    public ExMechInfo MechInfo => mechInfo;

    /// <summary>拡張機構の設定</summary>
    public ExMechSetting Setting => exMechSetting;

    /// <summary>主軸が回転か（exModeChange の無い機構の場合。MotionInternal/External の isRotate と同じ）</summary>
    public bool IsMainRotate => (unitSetting != null) && ((unitSetting.actionSetting.mode == 1) || (unitSetting.actionSetting.mode == 3));

    /// <summary>主軸の動く軸（符号なし。MotionInternal/External の moveDir と同じ）</summary>
    public Vector3 MainAxisVector
    {
        get
        {
            var axis = (unitSetting != null) ? unitSetting.actionSetting.axis : 0;
            return axis == 0 ? Vector3.right : (axis == 1 ? Vector3.up : Vector3.forward);
        }
    }

    /// <summary>
    /// 主軸の値を入れる transform（MotionInternal/External が書く moveObject。
    /// 主軸に回転中心があればピボット、揺動は指令のダミー）
    /// </summary>
    public Transform DriveTransform => (unitSetting != null) && (unitSetting.moveObject != null) ? unitSetting.moveObject.transform : null;

    /// <summary>
    /// 主軸の今の値（回転は度、直動は mm）。MotionInternal/External が書いた値を読み返す
    /// </summary>
    public float ReadMainValue()
    {
        var t = DriveTransform;
        if (t == null)
        {
            return 0f;
        }
        var axis = MainAxisVector;
        if (IsMainRotate)
        {
            t.localRotation.ToAngleAxis(out var ang, out var ax);
            if (ang > 180f)
            {
                ang -= 360f;
            }
            if (Mathf.Abs(ang) < 1e-4f)
            {
                return 0f;
            }
            return ang * Mathf.Sign(Vector3.Dot(ax, axis));
        }
        return Vector3.Dot(t.localPosition, axis) * 1000f;
    }

    /// <summary>
    /// 主軸に値を入れる（MotionInternal/External と同じ書き方：回転は localEulerAngles＝軸×度、直動は localPosition＝軸×mm/1000）
    /// </summary>
    public void WriteMainValue(float v)
    {
        var t = DriveTransform;
        if (t == null)
        {
            return;
        }
        if (IsMainRotate)
        {
            t.localEulerAngles = MainAxisVector * v;
        }
        else
        {
            t.localPosition = MainAxisVector * (v / 1000f);
        }
    }

    /// <summary>機構の計算を今すぐ 1 回行う（FixedUpdate と同じ）</summary>
    public void RenewNow()
    {
        mechInfo?.RenewPos();
    }

    /// <summary>
    /// スロット（KMXTool の拡張機構のタブ）ごとの名前と軸情報
    /// </summary>
    public List<(string slot, ExMechAxisInfo axis)> GetSlots()
    {
        var ret = new List<(string, ExMechAxisInfo)>();
        if (mechInfo == null)
        {
            return ret;
        }
        switch (mechType)
        {
            case 0:
                ret.Add(("コンロッド", mechInfo.pntAAxis));
                ret.Add(("スライダ", mechInfo.sliderAxis));
                ret.Add(("LMガイド", mechInfo.guideAxis));
                break;
            case 1:
                ret.Add(("従動軸", mechInfo.guideAxis));
                ret.Add(("スライダ", mechInfo.sliderAxis));
                break;
            case 2:
                ret.Add(("スライダ", mechInfo.sliderAxis));
                ret.Add(("カムフォロア", mechInfo.pntAAxis));
                ret.Add(("LMガイド", mechInfo.guideAxis));
                break;
            case 3:
                {
                    var names = new[] { "アーム1", "アーム2", "リンク1", "アーム3", "プレート", "リンク2" };
                    for (var i = 0; i < mechInfo.axisInfos.Count; i++)
                    {
                        ret.Add((i < names.Length ? names[i] : $"予備{i}", mechInfo.axisInfos[i]));
                    }
                }
                break;
            case 4:
                {
                    var names = new[] { "直動軸本体", "揺動アーム", "リンク" };
                    for (var i = 0; i < mechInfo.axisInfos.Count; i++)
                    {
                        ret.Add((i < names.Length ? names[i] : $"予備{i}", mechInfo.axisInfos[i]));
                    }
                }
                break;
            case 5:
                {
                    var names = new[] { "コンロッド", "クランク", "連結ピン" };
                    for (var i = 0; i < mechInfo.axisInfos.Count; i++)
                    {
                        ret.Add((i < names.Length ? names[i] : $"予備{i}", mechInfo.axisInfos[i]));
                    }
                }
                break;
        }
        return ret;
    }

    /// <summary>
    /// 主軸の値の動いた範囲を覚える
    /// </summary>
    private void TrackMainValue()
    {
        if (DriveTransform == null)
        {
            return;
        }
        var v = ReadMainValue();
        if (v < seenMin)
        {
            seenMin = v;
        }
        if (v > seenMax)
        {
            seenMax = v;
        }
    }
    #endregion 書き出し用（ExMechTableExport）
}
