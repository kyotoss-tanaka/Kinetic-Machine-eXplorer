using System.Collections.Generic;
using System.Linq;
using Parameters;
using UnityEngine;

/// <summary>
/// 選んだユニットを可動範囲の端から端まで自動で往復させる（可動範囲が正しいかを見るため。マニュアル操作のパネルから）。
/// 往復の間は全体の時間を止める（Time.timeScale = 0。履歴の表示中ならやめてから）。やめると元の位置に戻し、続きから動かす。
/// - 内部動作の軸（拡張機構も）：動作設定から作った 1 サイクルの位置の最小〜最大。拡張機構は機構を解いて腕も動かす
/// - 動作テーブルの軸：テーブルの位置の最小〜最大
/// - マニュアルの軸に範囲がある物（ロボットなど）：その範囲を軸ごとに順に
/// </summary>
public static class UnitRangeSweep
{
    /// <summary>片道の秒数</summary>
    private const float SweepSec = 3f;

    private static Runner runner;

    /// <summary>往復させているユニット（していなければ null）</summary>
    public static UnitSetting Current { get; private set; }

    /// <summary>今の値などの説明（パネルに出す）</summary>
    public static string Text { get; private set; } = "";

    private sealed class Runner : MonoBehaviour
    {
        private void Update()
        {
            Step();
            DrawGhosts();
        }
    }

    // 往復のしかた
    private static System.Action<float> apply;     // 0〜1 の位置を当てる
    /// <summary>軸が何本かある時：軸 a を 0〜1 の k にする（ほかの軸は元の値）・時刻 t に往復している軸</summary>
    private static System.Action<int, float> applyAxis;
    private static System.Func<float, int> axisOf;
    /// <summary>今のゴーストを作った軸（-1＝まだ）</summary>
    private static int ghostAxis = -1;
    private static System.Func<float, string> describe;
    private static System.Action restore;
    private static float startTime;
    private static float savedScale = 1f;
    private static int axisCount = 1;
    /// <summary>全体の時間を止めるか（マニュアルの軸で動かす物は、止めると動かない作りの物があるので止めない）</summary>
    private static bool freeze = true;
    private static bool frozen;

    // 上下限のゴースト（動いた部品だけを半透明で）。往復の 0〜1 のどこに・何色で置くか
    private static readonly List<(float k, Color c)> ghostMarks = new();
    private static readonly List<(List<(Mesh mesh, Matrix4x4 m)> items, Material mat)> ghostSets = new();
    /// <summary>ゴーストを探す範囲（ユニットの動く物の一番上）</summary>
    private static readonly List<Transform> ghostRoots = new();
    private static readonly Dictionary<Color, Material> ghostMats = new();
    /// <summary>タイムチャートの範囲の下限・上限（ROS のゴースト（CRX_30iA.MakeGhostMaterial）と同じ色）</summary>
    private static readonly Color GhostLoColor = new Color(0.15f, 0.8f, 1f, 0.35f);
    private static readonly Color GhostHiColor = GhostLoColor;
    /// <summary>可動範囲（KMXTool で入れた機械の端）の下限・上限</summary>
    private static readonly Color StrokeLoColor = new Color(1f, 0.2f, 0.2f, 0.25f);
    private static readonly Color StrokeHiColor = StrokeLoColor;

    /// <summary>往復を始める（できない時は false と理由）</summary>
    public static bool Start(UnitSetting us, out string reason)
    {
        Stop();
        reason = null;
        if ((us == null) || (us.unitObject == null))
        {
            reason = "ユニットがありません";
            return false;
        }
        if (!Prepare(us, out reason))
        {
            return false;
        }
        // 全体の時間を止める（履歴の表示中ならやめてから）
        var h = HistoryRecorder.Instance;
        if ((h != null) && h.IsViewing)
        {
            h.ExitView();
        }
        savedScale = (Time.timeScale > 0f) ? Time.timeScale : 1f;
        frozen = freeze;
        if (frozen)
        {
            Time.timeScale = 0f;
        }
        if (runner == null)
        {
            var go = new GameObject("UnitRangeSweep");
            Object.DontDestroyOnLoad(go);
            runner = go.AddComponent<Runner>();
        }
        Current = us;
        MakeGhosts();
        startTime = Time.unscaledTime;
        Step();
        return true;
    }

    /// <summary>
    /// ゴーストの位置（ghostMarks）の姿勢にして、動いた部品のメッシュとその時の行列を取っておく（軸が 1 本の時。何本かある時は Step で軸ごとに MakeAxisGhosts）
    /// </summary>
    private static void MakeGhosts()
    {
        ghostSets.Clear();
        ghostAxis = -1;
        if ((axisCount != 1) || (apply == null))
        {
            return;
        }
        MakeGhosts(apply);
    }

    /// <summary>軸が何本かある時（ロボットなど）、往復している軸のゴースト（下限・上限）を作る</summary>
    private static void MakeAxisGhosts(int axis)
    {
        ghostSets.Clear();
        ghostAxis = axis;
        if (applyAxis == null)
        {
            return;
        }
        MakeGhosts(k => applyAxis(axis, k));
    }

    /// <summary>ゴーストの位置（ghostMarks）の姿勢を applyK で当てて、動いた部品のメッシュとその時の行列を取っておく</summary>
    private static void MakeGhosts(System.Action<float> applyK)
    {
        if ((ghostRoots.Count == 0) || (ghostMarks.Count == 0))
        {
            return;
        }
        var apply = applyK;
        var filters = new List<MeshFilter>();
        var seen = new HashSet<MeshFilter>();
        foreach (var r in ghostRoots.Where(r => r != null))
        {
            foreach (var mf in r.GetComponentsInChildren<MeshFilter>(false))
            {
                var mr = mf.GetComponent<MeshRenderer>();
                if ((mf.sharedMesh != null) && (mr != null) && mr.enabled && seen.Add(mf))
                {
                    filters.Add(mf);
                }
            }
        }
        // 往復の端から端（0 と 1）で比べて、動いた部品だけにする
        apply(0f);
        var m0 = filters.Select(f => f.transform.localToWorldMatrix).ToArray();
        apply(1f);
        var m1 = filters.Select(f => f.transform.localToWorldMatrix).ToArray();
        var moved = Enumerable.Range(0, filters.Count).Where(i => Moved(m0[i], m1[i])).ToList();
        foreach (var (k, c) in ghostMarks.OrderBy(d => d.k))
        {
            apply(k);
            var items = moved.Select(i => (filters[i].sharedMesh, filters[i].transform.localToWorldMatrix)).ToList();
            ghostSets.Add((items, GhostMaterial(c)));
        }
    }

    private static bool Moved(Matrix4x4 a, Matrix4x4 b)
    {
        for (var i = 0; i < 16; i++)
        {
            if (Mathf.Abs(a[i] - b[i]) > 1e-5f)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>ゴーストの材質（部品の奥行きに合わせ、隠れる所は描かない半透明）</summary>
    private static Material GhostMaterial(Color c)
    {
        if (ghostMats.TryGetValue(c, out var m) && (m != null))
        {
            return m;
        }
        // 部品のメッシュには頂点色が無いので、頂点色を掛ける Hidden/Internal-Colored では色が出ない。
        // ROS のゴーストと同じく URP の Lit（陰影が付き形が分かる）を半透明にして使う。無ければ Unlit
        var urp = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Unlit");
        if (urp != null)
        {
            m = new Material(urp) { hideFlags = HideFlags.HideAndDontSave };
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Surface", 1f);     // 半透明
            m.SetFloat("_Blend", 0f);       // アルファ
            m.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
            m.SetFloat("_ZWrite", 0f);
            m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            m.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = 3100;
            ghostMats[c] = m;
            return m;
        }
        var sh = Shader.Find("Hidden/Internal-Colored") ?? Shader.Find("Sprites/Default");
        if (sh == null)
        {
            return null;
        }
        m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, color = c };
        m.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
        m.SetInt("_ZWrite", 0);
        m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.renderQueue = 3100;
        ghostMats[c] = m;
        return m;
    }

    /// <summary>ゴーストを描く</summary>
    private static void DrawGhosts()
    {
        if ((Current == null) || (ghostSets.Count == 0))
        {
            return;
        }
        var cam = Camera.main;
        if (cam == null)
        {
            return;
        }
        foreach (var (items, mat) in ghostSets)
        {
            if (mat == null)
            {
                continue;
            }
            var rp = new RenderParams(mat) { camera = cam, layer = 0 };
            foreach (var (mesh, m) in items)
            {
                if (mesh == null)
                {
                    continue;
                }
                for (var sm = 0; sm < mesh.subMeshCount; sm++)
                {
                    if (mesh.GetTopology(sm) == MeshTopology.Triangles)
                    {
                        Graphics.RenderMesh(rp, mesh, sm, m);
                    }
                }
            }
        }
    }

    /// <summary>往復をやめて元の位置に戻し、続きから動かす</summary>
    public static void Stop()
    {
        if (Current == null)
        {
            return;
        }
        try
        {
            restore?.Invoke();
        }
        catch (System.Exception ex)
        {
            Debug.LogException(ex);
        }
        Physics.SyncTransforms();
        apply = null;
        applyAxis = null;
        axisOf = null;
        ghostAxis = -1;
        describe = null;
        restore = null;
        Current = null;
        Text = "";
        ghostSets.Clear();
        ghostMarks.Clear();
        ghostRoots.Clear();
        if (frozen)
        {
            Time.timeScale = savedScale;
            // 止めている間の経過時間を内部処理の時刻に入れない
            Object.FindAnyObjectByType<ComInner>()?.ResyncClock();
        }
        frozen = false;
    }

    private static void Step()
    {
        if ((Current == null) || (apply == null))
        {
            return;
        }
        if (Current.unitObject == null)
        {
            // F5 で作り直された
            apply = null;
            restore = null;
            Current = null;
            if (frozen)
            {
                Time.timeScale = savedScale;
            }
            frozen = false;
            return;
        }
        // 軸が何本かある時は、軸ごとに順に往復（往復 1 回ずつ）
        var t = (Time.unscaledTime - startTime) / SweepSec;
        var k = Mathf.PingPong(t, 1f);
        if ((axisCount > 1) && (axisOf != null) && (axisOf(t) != ghostAxis))
        {
            // 往復する軸が変わった：その軸の下限・上限のゴーストを作り直す
            MakeAxisGhosts(axisOf(t));
        }
        apply(axisCount > 1 ? t : k);
        Physics.SyncTransforms();
        Text = describe?.Invoke(axisCount > 1 ? t : k) ?? "";
    }

    /// <summary>ユニットの種類ごとに、往復のしかたを作る</summary>
    private static bool Prepare(UnitSetting us, out string reason)
    {
        reason = null;
        axisCount = 1;
        applyAxis = null;
        axisOf = null;
        ghostAxis = -1;
        freeze = true;
        ghostRoots.Clear();
        ghostMarks.Clear();
        var mi = Comp<MotionInternal>(us);
        if (mi != null)
        {
            return PrepareInternal(us, mi, out reason);
        }
        var table = Comp<MotionActionTable>(us);
        if ((table != null) && table.HasTable)
        {
            return PrepareTable(us, table, out reason);
        }
        var script = new[] { us.moveObject, us.unitObject }.Where(o => o != null).SelectMany(o => o.GetComponents<KssBaseScript>())
            .FirstOrDefault(s => (s.GetManualAxes()?.Count ?? 0) > 0);
        if (script != null)
        {
            return PrepareManual(script, out reason);
        }
        reason = "往復のしかたが分からないユニットです（内部動作・動作テーブル・マニュアルの軸のどれでもない）";
        return false;
    }

    /// <summary>内部動作の軸（拡張機構も）</summary>
    private static bool PrepareInternal(UnitSetting us, MotionInternal mi, out string reason)
    {
        reason = null;
        var ex = mi.exScript;
        var modeChange = mi.IsExModeChange && (ex != null);
        if (!mi.TryBuildCycle(out var pos, out var n, modeChange) || (pos == null) || (pos.Length == 0))
        {
            reason = "動作設定から位置を作れません（回り続ける軸・バケット・動作の無いユニットなど）";
            return false;
        }
        // 一番動く成分を往復の向きにする
        var lo = pos.Aggregate(Vector3.positiveInfinity, Vector3.Min);
        var hi = pos.Aggregate(Vector3.negativeInfinity, Vector3.Max);
        var d = hi - lo;
        var comp = (d.x >= d.y && d.x >= d.z) ? 0 : (d.y >= d.z) ? 1 : 2;
        var min = lo[comp];
        var max = hi[comp];
        // 可動範囲（KMXTool で入れた機械の端）があれば、その端から端まで往復する。
        // ゴーストは、可動範囲の端（赤）と、タイムチャートの範囲の端（ROS のゴーストと同じ水色）
        var sComp = 0;
        float sMin = 0f, sMax = 0f;
        var hasStroke = mi.TryStrokeRange(out sComp, out sMin, out sMax);
        // 可動範囲が無くても、推定の知らせ（全周回れる・解けない所がある など）は出す
        var strokeSource = mi.StrokeSource;
        var strokeWarning = mi.StrokeWarning;
        if (hasStroke)
        {
            comp = sComp;
            var tcMin = lo[comp];
            var tcMax = hi[comp];
            min = sMin;
            max = sMax;
            ghostMarks.Add((0f, StrokeLoColor));
            ghostMarks.Add((1f, StrokeHiColor));
            if (tcMax - tcMin > 1e-6f)
            {
                // タイムチャートの端が可動範囲の端と同じ所（シリンダなど）なら、重ねて出さない（赤と水色が混ざって紫に見えるので）
                var kLo = Mathf.InverseLerp(min, max, tcMin);
                var kHi = Mathf.InverseLerp(min, max, tcMax);
                if (kLo > 0.005f)
                {
                    ghostMarks.Add((kLo, GhostLoColor));
                }
                if (kHi < 0.995f)
                {
                    ghostMarks.Add((kHi, GhostHiColor));
                }
            }
        }
        else
        {
            ghostMarks.Add((0f, GhostLoColor));
            ghostMarks.Add((1f, GhostHiColor));
        }
        if (max - min < 1e-6f)
        {
            reason = "動作設定の位置が 1 か所だけで、往復する範囲がありません（KMXTool で可動範囲を入れると、その範囲で往復します）";
            ghostMarks.Clear();
            return false;
        }
        var basePos = pos[0];
        // 出力の表し方：モード変更は主軸の逆（回転↔直動）
        var rotary = modeChange ? !mi.isRotate : mi.isRotate;
        // モード変更の値は、回転でも動作設定の位置 ÷ 1000
        string Show(float v) => rotary ? $"{(modeChange ? v * 1000f : v):0.#}°" : $"{v * 1000f:0.#} mm";

        // 元に戻すため、動く物の姿勢と機構の状態を取っておく
        var saved = new List<(Transform tr, Vector3 p, Quaternion r)>();
        var roots = new List<Transform>();
        if (us.unitObject != null)
        {
            roots.Add(us.unitObject.transform);
        }
        if (us.moveObject != null)
        {
            roots.Add(us.moveObject.transform);
        }
        if (ex != null)
        {
            roots.AddRange(ExMechState.MovedRoots(ex.MechInfo));
            if (ex.DriveTransform != null)
            {
                roots.Add(ex.DriveTransform);
            }
        }
        ghostRoots.AddRange(roots.Where(r => r != null));
        var seen = new HashSet<Transform>();
        foreach (var r in roots.Where(r => r != null))
        {
            foreach (var tr in r.GetComponentsInChildren<Transform>(true))
            {
                if (seen.Add(tr))
                {
                    saved.Add((tr, tr.localPosition, tr.localRotation));
                }
            }
        }
        var state = (ex != null) ? ExMechState.Capture(ex) : null;
        var last = float.NaN;
        apply = k =>
        {
            var v = Mathf.Lerp(min, max, k);
            // 拡張機構は前の解に近い方を選ぶので、大きく飛ばさない（1 フレームの変化は小さいが、念のため刻んでたどる）
            var from = float.IsNaN(last) ? basePos[comp] : last;
            var stepMax = (rotary && !modeChange) ? 2f : 0.002f;
            var steps = Mathf.Clamp(Mathf.CeilToInt(Mathf.Abs(v - from) / stepMax), 1, 360);
            for (var s = 1; s <= steps; s++)
            {
                var p = basePos;
                p[comp] = Mathf.Lerp(from, v, (float)s / steps);
                if (modeChange)
                {
                    ex.SetExTarget(p);
                }
                else
                {
                    mi.PoseAt(p);
                }
                ex?.RenewNow();
            }
            last = v;
        };
        describe = k => $"{us.name} を{(hasStroke ? "可動範囲" : "タイムチャートの範囲")} {Show(min)}〜{Show(max)} で往復中（今 {Show(Mathf.Lerp(min, max, k))}）。"
            + (hasStroke ? "赤＝可動範囲の端、水色＝タイムチャートの端（同じ所は赤だけ）" : (string.IsNullOrEmpty(strokeSource) ? "水色＝下限と上限（可動範囲は KMXTool で未設定・CAD からも推定できず）" : "水色＝下限と上限"))
            + (string.IsNullOrEmpty(strokeSource) ? "" : $"\n可動範囲：{strokeSource}")
            + (string.IsNullOrEmpty(strokeWarning) ? "" : $"\n注意：{strokeWarning}");
        restore = () =>
        {
            if (!modeChange)
            {
                mi.RestorePose();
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
        };
        return true;
    }

    /// <summary>動作テーブルの軸</summary>
    private static bool PrepareTable(UnitSetting us, MotionActionTable table, out string reason)
    {
        reason = null;
        var body = table.MovingTransform;
        if (body == null)
        {
            reason = "動かす物がありません";
            return false;
        }
        var n = table.TableCycle;
        var idx = -1;
        var local = new Vector3[n];
        for (var i = 0; i < n; i++)
        {
            local[i] = table.LocalAt(i, ref idx);
        }
        var lo = local.Aggregate(Vector3.positiveInfinity, Vector3.Min);
        var hi = local.Aggregate(Vector3.negativeInfinity, Vector3.Max);
        var d = hi - lo;
        var comp = (d.x >= d.y && d.x >= d.z) ? 0 : (d.y >= d.z) ? 1 : 2;
        if (hi[comp] - lo[comp] < 1e-6f)
        {
            reason = "動作テーブルの位置が 1 か所だけで、往復する範囲がありません";
            return false;
        }
        var rotary = table.isRotate;
        var savedPos = body.localPosition;
        var savedRot = body.localRotation;
        var basePos = local[0];
        ghostRoots.Add(body);
        ghostMarks.Add((0f, GhostLoColor));
        ghostMarks.Add((1f, GhostHiColor));
        string Show(float v) => rotary ? $"{v:0.#}°" : $"{v * 1000f:0.#} mm";
        apply = k =>
        {
            var p = basePos;
            p[comp] = Mathf.Lerp(lo[comp], hi[comp], k);
            if (rotary)
            {
                body.localEulerAngles = p;
            }
            else
            {
                body.localPosition = p;
            }
        };
        describe = k => $"{us.name} を {Show(lo[comp])}〜{Show(hi[comp])} で往復中（今 {Show(Mathf.Lerp(lo[comp], hi[comp], k))}）。水色＝下限と上限";
        restore = () =>
        {
            body.localPosition = savedPos;
            body.localRotation = savedRot;
        };
        return true;
    }

    /// <summary>マニュアルの軸に範囲がある物（ロボットなど）。軸ごとに順に往復</summary>
    private static bool PrepareManual(KssBaseScript script, out string reason)
    {
        reason = null;
        var axes = script.GetManualAxes().Where(a => !float.IsInfinity(a.min) && !float.IsInfinity(a.max) && (a.max > a.min) && (a.set != null)).ToList();
        if (axes.Count == 0)
        {
            reason = "マニュアルの軸に範囲が決まっていないので、往復できません";
            return false;
        }
        freeze = false;
        var wasManual = script.ManualMode;
        var savedValues = axes.Select(a => a.get != null ? a.get() : a.min).ToList();
        script.ManualMode = true;
        axisCount = axes.Count;
        // ロボットは値を入れても次の物理の更新まで姿勢が変わらないので、その場で逆解を解いて当てる（ゴーストの姿勢を取るため）
        var kin = script as Kinematics3D;
        void PoseNow()
        {
            if (kin != null)
            {
                kin.setTarget(kin.CurrentTarget);
            }
        }
        (int axis, float k) Where(float t)
        {
            // 軸ごとに往復 1 回（2 片道）ずつ
            var whole = Mathf.FloorToInt(t / 2f);
            var axis = ((whole % axes.Count) + axes.Count) % axes.Count;
            return (axis, Mathf.PingPong(t, 1f));
        }
        applyAxis = (axis, k) =>
        {
            for (var i = 0; i < axes.Count; i++)
            {
                // 動かしていない軸は元の値
                axes[i].set(i == axis ? Mathf.Lerp(axes[i].min, axes[i].max, k) : savedValues[i]);
            }
            PoseNow();
        };
        axisOf = t => Where(t).axis;
        apply = t =>
        {
            var (axis, k) = Where(t);
            applyAxis(axis, k);
        };
        // ゴーストは、往復している軸の下限・上限（水色）。軸が変わるたびに作り直す
        ghostRoots.Add(script.transform);
        ghostMarks.Add((0f, GhostLoColor));
        ghostMarks.Add((1f, GhostHiColor));
        describe = t =>
        {
            var (axis, k) = Where(t);
            var a = axes[axis];
            return $"{a.name} を {a.min:0.#}〜{a.max:0.#} {a.unit} で往復中（今 {Mathf.Lerp(a.min, a.max, k):0.#} {a.unit}・{axis + 1}/{axes.Count} 軸目）";
        };
        restore = () =>
        {
            for (var i = 0; i < axes.Count; i++)
            {
                axes[i].set(savedValues[i]);
            }
            PoseNow();
            script.ManualMode = wasManual;
        };
        return true;
    }

    private static T Comp<T>(UnitSetting us) where T : Component
    {
        T c = null;
        if (us.unitObject != null)
        {
            c = us.unitObject.GetComponent<T>();
        }
        if ((c == null) && (us.moveObject != null))
        {
            c = us.moveObject.GetComponent<T>();
        }
        return c;
    }
}
