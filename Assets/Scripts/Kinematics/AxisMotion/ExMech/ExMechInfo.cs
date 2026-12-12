using Parameters;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Burst.Intrinsics;
using UnityEngine;
using UnityEngine.SocialPlatforms;

public class ExMechInfo
{
    /// <summary>
    /// 逆解計算結果
    /// </summary>
    public struct SolveResult
    {
        public bool valid;        // 実解が存在するか
        public List<float> theta; // 解2
        public float chosen;      // 選ばれた角度 (rad) - prevTheta が与えられた時に選択
        public string message;    // 補助メッセージ
    }

    public bool exModeChange;
    /// <summary>
    /// 最後の RenewPos で機構が閉じたか（リンク・ロッドが届いた）。届かず端で止めた・解が無い時 false。
    /// 可動範囲の推定（StrokeEstimator.ExMechRange）が、主軸を動かして解ける範囲の端を探すのに使う
    /// </summary>
    public bool solveOk = true;
    public Vector3 nowPos;
    public Vector3 nowAngle;
    public Vector3 initAngle;
    /// <summary>
    /// メインモデル
    /// </summary>
    public ExMechAxisInfo mainAxis;
    /// <summary>
    /// ガイド用(LM等)
    /// </summary>
    public ExMechAxisInfo guideAxis;
    public ExMechAxisInfo pntAAxis;
    public ExMechAxisInfo sliderAxis;
    public List<ExMechAxisInfo> axisInfos = new();
    public GameObject workSpace;
    public GameObject guideSpace;
    public GameObject calcSpace;
    public float armL;
    public Vector3 pntAOffset;
    public Vector3 sliderOffset;
    public Vector3 initExPos;
    public Vector3 moveExPos;

    /// <summary>
    /// 指令値を載せるモデル。
    /// 機構が主軸モデル自身の姿勢を書き換える機構（揺動）では、主軸を指令の入力に使えない
    /// （自分が前フレームに書いた値を読み返すことになる）。
    /// そこで動作指令だけを受ける専用のダミーを別に用意し、機構はそれを読む。
    /// null の機構は主軸の姿勢から計算する（ゼネバ・レバー・並行リンク）
    /// </summary>
    public GameObject commandModel;
    protected Vector3 _mainDir;
    protected Vector3 mainMask;
    protected Vector3 _moveDir;
    protected Vector3 moveMask;
    protected Vector3 _guideDir;
    protected Vector3 guideMask;
    protected Vector3 _sliderDir;
    protected Vector3 sliderMask;
    public Vector3 mainDir
    {
        get
        {
            return _mainDir;
        }
        set
        {
            mainMask = new Vector3
            {
                x = ((value == Vector3.right) || (value == Vector3.left)) ? 0 : 1,
                y = ((value == Vector3.up) || (value == Vector3.down)) ? 0 : 1,
                z = ((value == Vector3.forward) || (value == Vector3.back)) ? 0 : 1,
            };
            _mainDir = value;
        }
    }
    public Vector3 moveDir
    {
        get
        {
            return _moveDir;
        }
        set
        {
            moveMask = new Vector3
            {
                x = ((value == Vector3.right) || (value == Vector3.left)) ? 0 : 1,
                y = ((value == Vector3.up) || (value == Vector3.down)) ? 0 : 1,
                z = ((value == Vector3.forward) || (value == Vector3.back)) ? 0 : 1,
            };
            _moveDir = value;
        }
    }
    public Vector3 guideDir
    {
        get
        {
            return _guideDir;
        }
        set
        {
            guideMask = new Vector3
            {
                x = ((value == Vector3.right) || (value == Vector3.left)) ? 0 : 1,
                y = ((value == Vector3.up) || (value == Vector3.down)) ? 0 : 1,
                z = ((value == Vector3.forward) || (value == Vector3.back)) ? 0 : 1,
            };
            _guideDir = value;
        }
    }
    public Vector3 sliderDir
    {
        get
        {
            return _sliderDir;
        }
        set
        {
            sliderMask = new Vector3
            {
                x = ((value == Vector3.right) || (value == Vector3.left)) ? 0 : 1,
                y = ((value == Vector3.up) || (value == Vector3.down)) ? 0 : 1,
                z = ((value == Vector3.forward) || (value == Vector3.back)) ? 0 : 1,
            };
            _sliderDir = value;
        }
    }
    public Vector3 pntAPos
    {
        get
        {
            if (guideSpace != null)
            {
                return guideSpace.transform.InverseTransformPoint(pntAAxis.root.position);
            }
            else if (pntAAxis != null)
            {
                return workSpace.transform.InverseTransformPoint(pntAAxis.root.position);
            }
            else
            {
                return new();
            }
        }
    }
    public Vector3 sliderPos
    {
        get
        {
            if (guideSpace != null)
            {
                return guideSpace.transform.InverseTransformPoint(sliderAxis.root.position);
            }
            else if (sliderAxis != null)
            {
                return workSpace.transform.InverseTransformPoint(sliderAxis.root.position);
            }
            else
            {
                return new();
            }
        }
    }
    public virtual Vector3 movePos
    {
        get
        {
            return pntAPos - pntAOffset;
        }
    }

    /// <summary>
    /// 初期化処理
    /// </summary>
    public virtual void Initialize()
    {
        // LMガイドの座標系をセット
        if (guideAxis == null)
        {
            moveDir = mainDir;
        }
        else
        {
            // ガイド空間（原点=主軸の回転中心）
            guideSpace = new GameObject("GuideSpace");
            guideSpace.transform.parent = workSpace.transform.parent;
            guideSpace.transform.position = mainAxis.root.position;
            guideSpace.transform.eulerAngles = guideAxis.model.transform.eulerAngles;
            guideSpace.transform.localScale = new(1, 1, 1);
            // ガイドの方向
            guideDir = guideSpace.transform.InverseTransformVector(GetMechDir(guideAxis.model));
            moveDir = guideAxis.model.transform.InverseTransformVector(mainAxis.model.transform.TransformVector(mainDir));
        }
        pntAOffset = pntAPos;
        sliderOffset = sliderPos;
        armL = Vector3.Distance(Vector3.zero, Vector3.Scale(pntAOffset, moveMask));
    }

    /// <summary>
    /// 位置更新処理
    /// </summary>
    public virtual void RenewPos()
    {
        solveOk = true;
        // メイン角度算出
        Quaternion worldRot = mainAxis.model.transform.rotation;
        Quaternion workspaceLocalRot = Quaternion.Inverse(workSpace.transform.rotation) * worldRot;
        nowAngle = Vector3.Scale(workspaceLocalRot.eulerAngles, moveDir);
        nowAngle.x = NormalizeAngle(nowAngle.x - 90) * Math.Abs(moveDir.x);
        nowAngle.y = NormalizeAngle(nowAngle.y - 90) * Math.Abs(moveDir.y);
        nowAngle.z = NormalizeAngle(nowAngle.z - 90) * Math.Abs(moveDir.z);
    }

    /// <summary>
    /// 順運動学の解く
    /// </summary>
    protected virtual Vector3 ForwardKinematics(List<float> angle)
    {
        return Vector3.zero;
    }

    /// <summary>
    /// 逆運動学の解く
    /// </summary>
    protected virtual SolveResult InverseKinematics(Vector3 pos)
    {
        return new();
    }

    /// <summary>
    /// モデルの方向を取得(ワールド座標)
    /// </summary>
    /// <param name="model"></param>
    /// <returns></returns>
    protected Vector3 GetMechDir(GameObject model)
    {
        var dir = new Vector3();
        Vector3 maxSize = new();
        float maxLength = 0;
        foreach (var mf in model.GetComponentsInChildren<MeshFilter>())
        {
            var mesh = mf.sharedMesh;
            var bounds = mesh.bounds; // ローカル座標でのバウンディングボックス

            Vector3 size = bounds.size; // x, y, zそれぞれの長さ

            // 最長方向を求める
            float max = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            if (maxLength < max)
            {
                maxLength = max;
                maxSize = size;
            }
        }
        if (maxSize.x == maxLength)
        {
            dir = Vector3.right;
        }
        else if (maxSize.y == maxLength)
        {
            dir = Vector3.up;
        }
        else
        {
            dir = Vector3.forward;
        }
        return model.transform.TransformVector(dir);
    }

    /// <summary>
    /// メッシュで一番遠いポイント(Zはない前提)
    /// </summary>
    /// <returns></returns>
    protected Vector3 GetModelFarPoint(GameObject model, ref GameObject obj, Vector3 dir)
    {
        Vector3 point = Vector3.zero;
        var distance = 0f;
        foreach (Transform child in model.GetComponentInChildren<Transform>())
        {
            if (child != model.transform)
            {
                if (dir.x != dir.y)
                {
                    if (((dir.x == 0) && (Math.Abs(child.transform.localPosition.x) > 0.001)) || ((dir.y == 0) && (Math.Abs(child.transform.localPosition.y) > 0.001)))
                    {
                        continue;
                    }
                }
                var d = Vector3.Distance(Vector3.zero, Vector3.Scale(child.transform.localPosition, dir));
                if (distance < d)
                {
                    distance = d;
                    point = child.transform.localPosition;
                    obj = child.gameObject;
                }
            }
        }
        return point;
    }

    /// <summary>
    /// メッシュで一番遠いポイント
    /// </summary>
    /// <returns></returns>
    protected Vector3 GetModelNearPoint(GameObject model, ref GameObject obj)
    {
        Vector3 point = Vector3.zero;
        var distance = 1000f;
        foreach (Transform child in model.GetComponentInChildren<Transform>())
        {
            if (child != model.transform)
            {
                var d = Vector3.Distance(Vector3.zero, child.transform.localPosition);
                if (distance > d)
                {
                    distance = d;
                    point = child.transform.localPosition;
                    obj = child.gameObject;
                }
            }
        }
        return point;
    }

    /// <summary>
    /// ±180°に正規化
    /// </summary>
    /// <param name="angle"></param>
    /// <returns></returns>
    protected float NormalizeAngle(float angle)
    {
        var tmp = (angle + 360) % 360;
        return tmp > 180 ? tmp - 360 : tmp;
    }

    /// <summary>
    ///  正規化: -π < angle <= π
    /// </summary>
    /// <param name="a"></param>
    /// <returns></returns>
    protected float NormalizeRad(float a)
    {
        a = (a + Mathf.PI) % (2f * Mathf.PI);
        if (a < 0) a += 2f * Mathf.PI;
        a -= Mathf.PI;
        return a;
    }

    /// <summary>
    /// 書き出し（ExMechTableExport）の確かめ用に、機構の計算が使っている値を入れる。
    /// toMm：ワールドの点 → 基準から見た mm、toDir：ワールドの向き → 基準から見た向き
    /// </summary>
    public virtual void AddCheckValues(Dictionary<string, object> d, Func<Vector3, Vector3> toMm, Func<Vector3, Vector3> toDir)
    {
        // armL は作業空間（WorkSpace）の local の長さ（Unity の単位のまま）
        d["armL"] = armL;
    }

    /// <summary>
    /// 診断（可動範囲の試し）に使う主軸の値（回転は度、exModeChange の直動は m。MotionInternal が書く値＝値×向き＋オフセット）。ExMechScript が入れる。
    /// 動きには使わない（2026-12-11。並行リンク・スライダークランクを揺動と同じ作り方にするかを決めるため）
    /// </summary>
    public List<float> diagRangeValues = new();

    /// <summary>diagRangeValues をどこから取ったか（ログ用）</summary>
    public string diagRangeSource = "";

    /// <summary>読み込みのログ（細かい行・知らせ・警告をためて、Initialize の終わりに 1 行にして出す）</summary>
    public readonly ExMechReport report = new();

    /// <summary>診断のログに出すユニットの名前</summary>
    protected string DiagUnitName => (workSpace != null) && (workSpace.transform.parent != null) ? workSpace.transform.parent.name : (workSpace != null ? workSpace.name : "?");

    /// <summary>q を軸 axis（ローカル）まわりの符号付きの角度にする（度。±180）</summary>
    protected static float SignedAngleAbout(Quaternion q, Vector3 axis)
    {
        q.ToAngleAxis(out var ang, out var ax);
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

    /// <summary>SetMovePosが一度でも呼ばれたか（呼ばれる前は初期姿勢を維持する用）</summary>
    public bool hasMovePos;

    /// <summary>
    /// 動作モード変更時の移動距離セット
    /// </summary>
    /// <param name="move"></param>
    public void SetMovePos(Vector3 move)
    {
        moveExPos = move;
        hasMovePos = true;
    }
}

/// <summary>
/// 機構を計算のために仮に動かす（干渉チェック・モータ負荷の 1 ms 計算）前に、機構が覚えている値を取っておき、終わったら戻す。
/// 四節リンクの「前回の解に近い方を選ぶ」ための前回の連結点（lastJ2）や板の角度のように、RenewPos が次の解き方に使う値が
/// 仮に動かした最後の姿勢のまま残ると、次に本当に動かした時に反対側の解を選んで腕が裏返る。
/// 機構（ExMechInfo とその派生）と ExMechScript の、値の型（数・ベクトル・回転・構造体）と文字列のフィールドを全部取っておく
/// </summary>
public sealed class ExMechState
{
    private readonly List<(object target, System.Reflection.FieldInfo field, object value)> items = new();

    /// <summary>機構の計算の値だけを取っておく（ExMechScript は入れない。診断用）</summary>
    public static ExMechState CaptureInfo(ExMechInfo info)
    {
        var s = new ExMechState();
        s.Add(info, typeof(object));
        return s;
    }

    public static ExMechState Capture(ExMechScript ex)
    {
        var s = new ExMechState();
        if (ex != null)
        {
            s.Add(ex.MechInfo, typeof(object));
            // ExMechScript は自分の値だけ（基のクラス（タグ・通信）の値は通信のスレッドも書くので、古い値に戻さない）
            s.Add(ex, ex.GetType().BaseType);
        }
        return s;
    }

    private void Add(object o, Type stopAt)
    {
        if (o == null)
        {
            return;
        }
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        for (var t = o.GetType(); (t != null) && (t != stopAt) && (t != typeof(object)); t = t.BaseType)
        {
            foreach (var f in t.GetFields(flags))
            {
                if (f.IsInitOnly || f.IsLiteral)
                {
                    continue;
                }
                if (f.FieldType.IsValueType || (f.FieldType == typeof(string)))
                {
                    items.Add((o, f, f.GetValue(o)));
                }
            }
        }
    }

    public void Restore()
    {
        foreach (var (o, f, v) in items)
        {
            f.SetValue(o, v);
        }
    }

    /// <summary>機構が動かす軸の回転中心など（RenewPos が位置・回転を書き換える物）。戻す時に姿勢を取っておく</summary>
    public static List<Transform> MovedRoots(ExMechInfo info)
    {
        var list = new List<Transform>();
        if (info == null)
        {
            return list;
        }
        void Add(ExMechAxisInfo a)
        {
            if (a == null)
            {
                return;
            }
            try
            {
                var r = a.root;
                if (r != null)
                {
                    list.Add(r);
                }
            }
            catch (Exception)
            {
                // 設定不備でモデルが無い軸は飛ばす
            }
        }
        Add(info.mainAxis);
        Add(info.guideAxis);
        Add(info.pntAAxis);
        Add(info.sliderAxis);
        foreach (var a in info.axisInfos ?? new List<ExMechAxisInfo>())
        {
            Add(a);
        }
        return list;
    }
}

/// <summary>
/// 機構の診断の共通の道具（2026-12-11。動きには使わない）：試しに動かす前後の取っておき・戻し、回る軸の候補と純軸の部位の数
/// </summary>
public static class ExMechDiag
{
    /// <summary>同じ向き・純軸とみなす角度（度）。揺動と同じ</summary>
    public const float SameAngle = 2f;

    /// <summary>試しに動かす前の状態（機構の計算の値と、動かす Transform の姿勢）</summary>
    public sealed class Saved
    {
        public ExMechState state;
        public List<(Transform t, Vector3 p, Vector3 e)> poses = new();

        public void Restore()
        {
            foreach (var (t, p, e) in poses)
            {
                if (t != null)
                {
                    t.localPosition = p;
                    // localEulerAngles で戻す（localRotation で戻すと Unity が覚えているオイラー角の表し方が変わり、
                    // localEulerAngles の成分を読む従来の動かし方（RenewPosLegacy・GetMaskAngle）が違う角度を読む）
                    t.localEulerAngles = e;
                }
            }
            state.Restore();
        }
    }

    /// <summary>機構の値と、機構が動かす軸（と extra）の姿勢を取っておく</summary>
    public static Saved Save(ExMechInfo info, params Transform[] extra)
    {
        var s = new Saved { state = ExMechState.CaptureInfo(info) };
        foreach (var t in ExMechState.MovedRoots(info).Concat(extra.Where(t => t != null)).Distinct())
        {
            s.poses.Add((t, t.localPosition, t.localEulerAngles));
        }
        return s;
    }

    /// <summary>部位のモデルと回転中心の部品の座標を集める</summary>
    public static void AddFrames(List<(string part, Quaternion rot, bool pivot)> frames, string name, ExMechAxisInfo ax)
    {
        if (ax == null)
        {
            return;
        }
        if (ax.model != null)
        {
            frames.Add((name, ax.model.transform.rotation, false));
        }
        if (ax.pivotSource != null)
        {
            frames.Add((name, ax.pivotSource.transform.rotation, true));
        }
    }

    private static Vector3 Pure(int i) => i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward);

    /// <summary>向き dir がローカルの純軸（SameAngle 以内）になっている部位（「クランク Z・コンロッド Z」）と、その数</summary>
    public static string Label(List<(string part, Quaternion rot, bool pivot)> frames, Vector3 dir, out int count)
    {
        var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
        var hits = new List<string>();
        foreach (var p in frames.Select(f => f.part).Distinct())
        {
            foreach (var f in frames.Where(f => f.part == p).OrderBy(f => f.pivot ? 1 : 0))
            {
                var k = Enumerable.Range(0, 3).Where(i => Mathf.Abs(Vector3.Dot(f.rot * Pure(i), dir)) >= cosSame).DefaultIfEmpty(-1).First();
                if (k >= 0)
                {
                    hits.Add($"{p}{(f.pivot ? "の回転中心" : "")} {"XYZ"[k]}");
                    break;
                }
            }
        }
        count = hits.Count;
        return hits.Count > 0 ? string.Join("・", hits) : "（部品の軸ではない）";
    }

    /// <summary>候補：各部位のローカルの X/Y/Z（ワールド）。SameAngle 以内（±）は 1 つ。向きは最初に見た物（frames の順）</summary>
    public static List<Vector3> Candidates(List<(string part, Quaternion rot, bool pivot)> frames)
    {
        var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
        var cands = new List<Vector3>();
        foreach (var f in frames)
        {
            for (var i = 0; i < 3; i++)
            {
                var e = f.rot * Pure(i);
                if (!cands.Any(c => Mathf.Abs(Vector3.Dot(c, e)) >= cosSame))
                {
                    cands.Add(e);
                }
            }
        }
        return cands;
    }

    /// <summary>候補（各部位のローカルの X/Y/Z。ワールドで SameAngle 以内は 1 つ）を、純軸の部位の数の多い順に、最大 max 行の文字列にする</summary>
    public static List<string> CandidateLines(List<(string part, Quaternion rot, bool pivot)> frames, Vector3 nowAxis, int max)
    {
        var cosSame = Mathf.Cos(SameAngle * Mathf.Deg2Rad);
        var cands = Candidates(frames);
        var total = frames.Select(f => f.part).Distinct().Count();
        return cands
            .Select(c => (dir: c, label: Label(frames, c, out var cnt), count: cnt, now: Mathf.Abs(Vector3.Dot(c, nowAxis)) >= cosSame))
            .OrderByDescending(x => x.count)
            .Take(max)
            .Select(x => $"{x.label}（{x.count}/{total}・{x.dir:F2}{(x.now ? "・今の軸" : "")}）")
            .ToList();
    }
}

/// <summary>
/// 2 つの解（円と円の交点など）から、続きの方を選ぶ（2026-12-12）。
/// 前の 2 つの値から延ばした予測（2θ[n−1] − θ[n−2]。初めの 1 刻みは前の値）に近い方を選ぶ。
/// 「前の値に近い方」だと、リンクが一直線になる所（2 つの解が重なる所）を越えた時に、来た向きへ戻る逆の枝に入る
/// （7603 シート吸引L のプレートで、主軸 31° を越えると逆平行四辺形の側に入っていた）。予測なら回る向きを保って越える
/// </summary>
public struct ExMechBranch
{
    public float last;
    public float prev;
    /// <summary>覚えている値の数（Reset の初めの値を入れて 1）</summary>
    public int count;

    public void Reset(float start = 0f)
    {
        last = start;
        prev = start;
        count = 1;
    }

    /// <summary>次の値の予測</summary>
    public float Predict => count >= 2 ? (2f * last) - prev : last;

    /// <summary>解 t1・t2（度）のうち予測に近い方を選び、覚える。返す値は予測から ±180° の中に直した物（連続した角度）</summary>
    public float Pick(float t1, float t2)
    {
        var p = Predict;
        var t = Mathf.Abs(Mathf.DeltaAngle(p, t1)) <= Mathf.Abs(Mathf.DeltaAngle(p, t2)) ? t1 : t2;
        var result = p + Mathf.DeltaAngle(p, t);
        prev = last;
        last = result;
        count = Mathf.Min(count + 1, 2);
        return result;
    }
}

/// <summary>
/// 拡張機構の読み込みのログ（2026-12-12 田中さん「ログを人が読める量に」）。
/// うまく行った機構は 1 行（「揺動機構 シート上側ストッパー：回る軸 ワールド Z（本体 Y・アーム Z・リンク X）、0→74.6° OK」）。
/// 設定の読み込み・候補ごとの試し・初期化の値などの細かい行は、ふだんは出さない。警告か知らせがある時だけ、その下にまとめて付ける。
/// 設定（Settings の「Detailed ExMech Log」＝AppSettings.ExMechDetailLog）を入れると、うまく行った時も細かい行を付ける
/// </summary>
public sealed class ExMechReport
{
    private readonly List<string> details = new();
    private readonly List<string> notes = new();
    private readonly List<string> warns = new();

    /// <summary>細かい行（ふだんは出さない）</summary>
    public void Detail(string line)
    {
        if (!string.IsNullOrEmpty(line))
        {
            details.Add(line);
        }
    }

    private bool noteWithDetail;

    /// <summary>知らせ（あれば 1 行の下に付けて出す。警告にはしない）。withDetail＝細かい行も付ける（同じ順位・軸を幾何から作った、など）</summary>
    public void Note(string line, bool withDetail = true)
    {
        notes.Add(line);
        noteWithDetail |= withDetail;
    }

    /// <summary>警告（あれば 1 行を警告にして、知らせと細かい行も付ける）</summary>
    public void Warn(string line) => warns.Add(line);

    /// <summary>警告があるか</summary>
    public bool HasWarn => warns.Count > 0;

    /// <summary>最後に出した 1 行（Finish の「…：… OK」か、Fail の言葉）。試験の数字の書き出しに使う</summary>
    public string LastLine { get; private set; } = "";

    /// <summary>最後に出した物の全部（1 行・警告・知らせ・細かい行。細かい行は、ふだん出さない時も入れる）。試験の数字の書き出しに使う</summary>
    public string LastFull { get; private set; } = "";

    private string Full(string head)
    {
        var text = head;
        if (warns.Count > 0)
        {
            text += "\n  警告：" + string.Join("\n  警告：", warns);
        }
        if (notes.Count > 0)
        {
            text += "\n  知らせ：" + string.Join("\n  知らせ：", notes);
        }
        if (details.Count > 0)
        {
            text += "\n  詳しく：\n    " + string.Join("\n    ", details.SelectMany(d => d.Split('\n')).Select(d => d.TrimStart()));
        }
        return text;
    }

    /// <summary>
    /// 1 機構の結果を出す（head＝「揺動機構 シート上側ストッパー」、result＝「回る軸 …、0→74.6°」、ok＝試しに合格したか）。
    /// 出したら中身は空にする
    /// </summary>
    public void Finish(string head, string result, bool ok)
    {
        var line = $"{head}：{result} {(ok && (warns.Count == 0) ? "OK" : "NG")}";
        var withDetail = (warns.Count > 0) || noteWithDetail || ExMechLog.Verbose;
        var text = line;
        if (warns.Count > 0)
        {
            text += "\n  警告：" + string.Join("\n  警告：", warns);
        }
        if (notes.Count > 0)
        {
            text += "\n  知らせ：" + string.Join("\n  知らせ：", notes);
        }
        if (withDetail && (details.Count > 0))
        {
            text += "\n  詳しく：\n    " + string.Join("\n    ", details.SelectMany(d => d.Split('\n')).Select(d => d.TrimStart()));
        }
        LastLine = line;
        LastFull = Full(line);
        if (warns.Count > 0)
        {
            Debug.LogWarning(text);
        }
        else
        {
            Debug.Log(text);
        }
        details.Clear();
        notes.Clear();
        warns.Clear();
        noteWithDetail = false;
    }

    /// <summary>途中で止まった時（解けない・欄が足りない）：警告に細かい行を付けて出す</summary>
    public void Fail(string message)
    {
        var text = message;
        if (warns.Count > 0)
        {
            text += "\n  警告：" + string.Join("\n  警告：", warns);
        }
        if (notes.Count > 0)
        {
            text += "\n  知らせ：" + string.Join("\n  知らせ：", notes);
        }
        if (details.Count > 0)
        {
            text += "\n  詳しく：\n    " + string.Join("\n    ", details.SelectMany(d => d.Split('\n')).Select(d => d.TrimStart()));
        }
        LastLine = message;
        LastFull = Full(message);
        Debug.LogWarning(text);
        details.Clear();
        notes.Clear();
        warns.Clear();
        noteWithDetail = false;
    }
}

/// <summary>拡張機構のログの共通</summary>
public static class ExMechLog
{
    /// <summary>細かい行も出すか（Settings の「Detailed ExMech Log」。既定は切）</summary>
    public static bool Verbose => AppSettings.ExMechDetailLog;

    /// <summary>細かい行を 1 つだけ出す（機構の report に入れられない所。Verbose の時だけ）</summary>
    public static void Detail(string line)
    {
        if (Verbose)
        {
            Debug.Log(line);
        }
    }

    /// <summary>軸の名前（ワールドの X/Y/Z に 2° 以内なら「ワールド Z」、ほかは「ワールド (0.12, 0.34, 0.93)」。±は同じ）</summary>
    public static string WorldAxis(Vector3 v)
    {
        var n = v.normalized;
        var cos = Mathf.Cos(ExMechDiag.SameAngle * Mathf.Deg2Rad);
        if (Mathf.Abs(n.x) >= cos)
        {
            return "ワールド X";
        }
        if (Mathf.Abs(n.y) >= cos)
        {
            return "ワールド Y";
        }
        if (Mathf.Abs(n.z) >= cos)
        {
            return "ワールド Z";
        }
        return $"ワールド {n:F2}";
    }
}
