using Parameters;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 寸法から作る段ボール（A式）。タイムチャートを使わず、吸盤の動きで開く。
///
/// 形：胴（L1・W2・L2・W1 の 4 面。筒を回る順。L1 の両隣が W2 と W1）は、開き角 φ 1 つで決まる平行四辺形の筒。
///   φ＝L1 と W1 の間の角。0°＝畳んだ状態 W2L1 | W1L2（｜＝平らに折れた折り目。W1 が L1 に折り重なる）、
///   90°＝四角い筒、180°＝反対に畳んだ状態 W1L1 | W2L2。畳み方は生成した時の φ が違うだけ。
///   箱の枠（frame）の原点は L1 と W1 の間の折り目・胴の底。x＝L1 の向き、y＝高さ、z＝筒の断面のもう 1 つの向き。
///   寸法は内寸、厚みは外側に付ける。フラップは各面の上下に付き、機械の部品に押されると内側へ折れる（CardboardBoxFlaps.cs）。
///   プレハブに置かれた CAD モデルがあれば、その外形に中心を合わせて置く（向きは外形の長さの順。L と W の境目の位置は畳み方で決まる）。
///
/// 吸盤：タグが ON の間、吸盤の形が胴の面に触れたら（許容以内）その面を掴む。どの面かは決めない（当たった面）。
///   1 つ目の吸盤＝運ぶ。掴んだ面が吸盤に対して動かないように箱全体を置く。
///   2 つ目からの吸盤＝開く。掴んだ点が吸盤に一番近くなる φ にする（どちらの吸盤が動いても同じ）。
///   全部離したら、その形のまま物理（重力）に戻す。
/// </summary>
public partial class CardboardBoxScript : MonoBehaviour
{
    /// <summary>
    /// 段ボールのログ（作った・掴んだ・離した・受け取った・フラップを折った・判定が重い など）を出すか。
    /// 段ボール 1 個ごとに何行も出て Editor.log が数万行になるため、普段は出さない。問題が起きて調べる時に true にする
    /// （警告は出す）
    /// </summary>
    public static bool isLog = false;

    /// <summary>面の数（胴）</summary>
    public const int PanelCount = 4;
    /// <summary>開き角の上限（度）。開き過ぎてから戻す動きもあるので、反対側に畳まれる 180° まで</summary>
    public const float MaxOpen = 180f;
    /// <summary>面の名前（並び＝筒を回る順）</summary>
    public static readonly string[] PanelNames = { "L1", "W2", "L2", "W1" };

    // 寸法（箱の中の長さ。親の拡大縮小があればその分割ってある）
    [SerializeField] public float lengthL;
    [SerializeField] public float widthW;
    [SerializeField] public float height;
    [SerializeField] public float thickness;
    [SerializeField] public float flapLength;
    [SerializeField] public float flapGap;
    /// <summary>吸盤が触れたとみなす距離（m・ワールド）</summary>
    [SerializeField] public float margin = 0.005f;
    /// <summary>生成した時の開き角（度）</summary>
    [SerializeField] public float initialOpen;
    /// <summary>今の開き角（度）</summary>
    [SerializeField] public float open;
    /// <summary>箱の枠の位置・向き（箱の中。CAD モデルに合わせた置き方）</summary>
    [SerializeField] public Vector3 framePos;
    [SerializeField] public Quaternion frameRot = Quaternion.identity;
    /// <summary>胴の面（PanelNames の順）</summary>
    [SerializeField] public Transform[] panels = new Transform[PanelCount];
    /// <summary>フラップ（面ごとに 上・下 の順）</summary>
    [SerializeField] public Transform[] flaps = new Transform[PanelCount * 2];

    /// <summary>
    /// 吸盤 1 つ分の掴み
    /// </summary>
    private class Hold
    {
        public SuctionScript cup;
        public int panel;
        /// <summary>面から見た吸盤の姿勢（運ぶ吸盤で使う）</summary>
        public Matrix4x4 cupInPanel;
        /// <summary>掴んだ点（面の中）</summary>
        public Vector3 pointInPanel;
        /// <summary>掴んだ点（吸盤の中）</summary>
        public Vector3 pointInCup;
        /// <summary>面の向き（面の x＝幅の向き・箱の上）を吸盤から見たもの。吸盤どうしの相対角度で開くのに使う</summary>
        public Vector3 xInCup;
        public Vector3 upInCup;
    }

    private readonly List<Hold> holds = new();
    private Rigidbody rigi;

    /// <summary>有効な段ボール。吸盤が触れているかを調べる相手</summary>
    public static readonly List<CardboardBoxScript> Instances = new();

    /// <summary>掴まれているか</summary>
    public bool IsHeld => holds.Count > 0;

    private void OnEnable()
    {
        if (!Instances.Contains(this))
        {
            Instances.Add(this);
        }
    }

    private void OnDisable()
    {
        Instances.Remove(this);
    }

    #region 形を作る
    /// <summary>
    /// 寸法から段ボールを作る（ワークのテンプレート）。model があれば、その位置・外形に合わせて置く
    /// </summary>
    public static GameObject Build(string name, CardboardBoxSpec spec, Transform model)
    {
        // 生成されたワークは、生成元ユニット（CAD と同じ階層）の下に拡大縮小 1 で置かれる。
        // その親の拡大縮小（1/25.4 など）の分を割っておき、ワールドで寸法どおりの大きさにする
        var unit = 1f;
        if ((model != null) && (model.parent != null))
        {
            unit = Mathf.Abs(model.parent.lossyScale.x);
            if (unit < 1e-6f)
            {
                unit = 1f;
            }
        }
        var root = new GameObject(name);
        if (model != null)
        {
            root.transform.SetPositionAndRotation(model.position, model.rotation);
        }
        // 生成後と同じ拡大縮小にしておく（CAD の外形を箱の中の長さで測るため）
        root.transform.localScale = Vector3.one * unit;
        var box = root.AddComponent<CardboardBoxScript>();
        var t = spec.thickness > 0 ? spec.thickness : 5f;
        box.lengthL = Mathf.Max(1f, spec.length) / 1000f / unit;
        box.widthW = Mathf.Max(1f, spec.width) / 1000f / unit;
        box.height = Mathf.Max(1f, spec.height) / 1000f / unit;
        box.thickness = t / 1000f / unit;
        box.flapLength = (spec.flap > 0 ? spec.flap : Mathf.Max(1f, spec.width) / 2f) / 1000f / unit;
        box.flapGap = (spec.gap >= 0 ? spec.gap : t) / 1000f / unit;
        box.margin = (spec.margin > 0 ? spec.margin : 5f) / 1000f;
        // 畳み方：0＝W2L1 | W1L2（φ＝0°）、1＝W1L1 | W2L2（φ＝180°）。どちらも 90° が四角い筒
        box.initialOpen = (spec.fold == 1) ? MaxOpen : 0f;
        box.flapUnits = (spec.flapUnits != null) ? new List<string>(spec.flapUnits) : new List<string>();
        box.open = box.initialOpen;

        var material = CardboardMaterial();
        for (var i = 0; i < PanelCount; i++)
        {
            var len = box.PanelLength(i);
            var panel = new GameObject(PanelNames[i] + "_Body").transform;
            panel.SetParent(root.transform, false);
            box.panels[i] = panel;
            AddPlate(panel, "Body", new Vector3(len / 2f, box.height / 2f, -box.thickness / 2f), new Vector3(len, box.height, box.thickness), material);
            // フラップ（折り目＝面の上端・下端。左右は少し詰める）
            var inset = Mathf.Min(0.003f / unit, len * 0.05f);
            var flapWidth = Mathf.Max(0.001f / unit, len - inset * 2f);
            var top = new GameObject(PanelNames[i] + "_Top").transform;
            top.SetParent(panel, false);
            top.localPosition = new Vector3(0f, box.height, 0f);
            AddPlate(top, "Flap", new Vector3(len / 2f, box.flapGap + box.flapLength / 2f, -box.thickness / 2f), new Vector3(flapWidth, box.flapLength, box.thickness), material);
            var bottom = new GameObject(PanelNames[i] + "_Bottom").transform;
            bottom.SetParent(panel, false);
            bottom.localPosition = Vector3.zero;
            AddPlate(bottom, "Flap", new Vector3(len / 2f, -(box.flapGap + box.flapLength / 2f), -box.thickness / 2f), new Vector3(flapWidth, box.flapLength, box.thickness), material);
            box.flaps[i * 2] = top;
            box.flaps[i * 2 + 1] = bottom;
        }
        box.ApplyOpen(box.open);
        var fit = "";
        if (model != null)
        {
            fit = box.FitTo(model, unit);
        }
        // 面の名前の印字（外形の合わせ込みの後。文字の形を外形に入れない）
        box.AddLabels();
        if (isLog) Debug.Log($"[CardboardBox] {name} を寸法から作りました（{spec.type} L={spec.length} W={spec.width} H={spec.height} 厚み={t:0.#} フラップ={box.flapLength * unit * 1000f:0.#} mm・{(spec.fold == 1 ? "W1L1 | W2L2" : "W2L1 | W1L2")}）{fit}");
        return root;
    }

    /// <summary>
    /// 胴の面の外側に面の名前（L1 など）と上の印を印字する。どの面が L1 か・上下の向きを見て確かめるため
    /// </summary>
    private void AddLabels()
    {
        var font = KmxUiStyle.BodyFont;
        // 日本語のフォントが無い時は「上」が出ないので TOP にする
        var up = (font != null) ? "▲上" : "TOP";
        if (font == null)
        {
            font = TMPro.TMP_Settings.defaultFontAsset;
        }
        for (var i = 0; i < PanelCount; i++)
        {
            if (panels[i] == null)
            {
                continue;
            }
            var len = PanelLength(i);
            var go = new GameObject("Label", typeof(RectTransform), typeof(TMPro.TextMeshPro));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(panels[i], false);
            // 外側の面（z＝-厚み）の少し外。文字は -z から見て読める向き
            rt.localPosition = new Vector3(len / 2f, height / 2f, -thickness - 0.0005f / Mathf.Max(1e-6f, transform.lossyScale.x));
            rt.localRotation = Quaternion.identity;
            rt.sizeDelta = new Vector2(len * 0.6f, height * 0.6f);
            var tmp = go.GetComponent<TMPro.TextMeshPro>();
            if (font != null)
            {
                tmp.font = font;
            }
            tmp.richText = true;
            tmp.text = $"<size=45%>{up}</size>\n{PanelNames[i]}";
            tmp.alignment = TMPro.TextAlignmentOptions.Center;
            tmp.enableAutoSizing = true;
            tmp.fontSizeMin = 0.001f;
            tmp.fontSizeMax = 1000f;
            tmp.color = new Color(0.25f, 0.15f, 0.08f);
        }
    }

    /// <summary>板（直方体）を 1 枚付ける</summary>
    private static void AddPlate(Transform parent, string name, Vector3 center, Vector3 size, Material material)
    {
        var plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
        plate.name = name;
        plate.transform.SetParent(parent, false);
        plate.transform.localPosition = center;
        plate.transform.localScale = size;
        if ((material != null) && plate.TryGetComponent<MeshRenderer>(out var renderer))
        {
            renderer.sharedMaterial = material;
        }
    }

    private static Material material;

    /// <summary>段ボールの色の材質（全部で 1 つを使い回す）</summary>
    private static Material CardboardMaterial()
    {
        if (material != null)
        {
            return material;
        }
        var probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var baseMaterial = probe.GetComponent<MeshRenderer>().sharedMaterial;
        Destroy(probe);
        if (baseMaterial == null)
        {
            return null;
        }
        var kraft = new Color(0.78f, 0.62f, 0.42f);
        material = new Material(baseMaterial) { name = "Cardboard", color = kraft };
        // 色は _BaseColor（URP の Lit・KMX の OpaqueShader）にも直接入れる。
        // 標準の材質のシェーダーが KMX の読み込みで差し替わっていると、color は _Color に入るだけで色が付かず灰色になった
        if (material.HasProperty("_BaseColor"))
        {
            material.SetColor("_BaseColor", kraft);
        }
        if (material.HasProperty("_Color"))
        {
            material.SetColor("_Color", kraft);
        }
        return material;
    }

    /// <summary>面の幅（L1・L2＝L、W1・W2＝W）</summary>
    public float PanelLength(int i) => (i % 2 == 0) ? lengthL : widthW;

    /// <summary>
    /// CAD モデルの外形に合わせて箱の枠を置く。外形の長い向き＝L＋W、次＝高さ＋フラップ、薄い向き＝厚み。中心を合わせる。
    /// 戻り値はログ用の文
    /// </summary>
    private string FitTo(Transform model, float unit)
    {
        // CAD の外形（箱の中の長さ）
        if (!TryBounds(model.GetComponentsInChildren<MeshFilter>(true), out var cad))
        {
            return "（CAD モデルに形が無いので、モデルの原点に置きました）";
        }
        // 作った板の外形（枠が無い時）
        if (!TryBounds(GetComponentsInChildren<MeshFilter>(true), out var gen))
        {
            return "";
        }
        var cadAxes = SortAxes(cad.size);
        var genAxes = SortAxes(gen.size);
        // 作った板の軸 genAxes[k] を CAD の軸 cadAxes[k] へ向ける（長い順に対応させる）
        var dirs = new Vector3[3];
        for (var k = 0; k < 3; k++)
        {
            dirs[genAxes[k]] = Axis(cadAxes[k]);
        }
        var xDir = dirs[0];
        var yDir = dirs[1];
        // z は x・y から決める（右手系を保つ）
        var zDir = Vector3.Cross(xDir, yDir);
        frameRot = Quaternion.LookRotation(zDir, yDir);
        framePos = cad.center - frameRot * gen.center;
        ApplyOpen(open);
        var cadMm = cad.size * unit * 1000f;
        var genMm = gen.size * unit * 1000f;
        var sorted = new[] { genMm[genAxes[0]], genMm[genAxes[1]], genMm[genAxes[2]] };
        var cadSorted = new[] { cadMm[cadAxes[0]], cadMm[cadAxes[1]], cadMm[cadAxes[2]] };
        var warn = (Mathf.Abs(sorted[0] - cadSorted[0]) > 20f) || (Mathf.Abs(sorted[1] - cadSorted[1]) > 20f)
            ? "　※寸法と CAD の外形が 20 mm 以上違います。寸法か品種を確かめてください" : "";
        return $"　CAD「{model.name}」に合わせて置きました（CAD {cadSorted[0]:0}×{cadSorted[1]:0}×{cadSorted[2]:0.#} mm・作った板 {sorted[0]:0}×{sorted[1]:0}×{sorted[2]:0.#} mm）{warn}";
    }

    /// <summary>形の外形（この箱の中の座標）</summary>
    private bool TryBounds(MeshFilter[] filters, out Bounds bounds)
    {
        bounds = new Bounds();
        var has = false;
        foreach (var mf in filters)
        {
            if ((mf == null) || (mf.sharedMesh == null))
            {
                continue;
            }
            var b = mf.sharedMesh.bounds;
            for (var i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                var p = transform.InverseTransformPoint(mf.transform.TransformPoint(corner));
                if (!has)
                {
                    bounds = new Bounds(p, Vector3.zero);
                    has = true;
                }
                else
                {
                    bounds.Encapsulate(p);
                }
            }
        }
        return has;
    }

    /// <summary>大きい順の軸の番号（0＝x、1＝y、2＝z）</summary>
    private static int[] SortAxes(Vector3 size)
    {
        var axes = new List<int> { 0, 1, 2 };
        axes.Sort((a, b) => size[b].CompareTo(size[a]));
        return axes.ToArray();
    }

    private static Vector3 Axis(int i) => i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward);
    #endregion

    #region 開き角と面の姿勢
    /// <summary>
    /// 開き角 φ の時の、面 i の箱の中の姿勢（面の始めの折り目が原点。x＝面の向き、y＝上、z＝内側）
    /// </summary>
    public Matrix4x4 PanelLocal(int i, float phi)
    {
        var rad = phi * Mathf.Deg2Rad;
        var c = Mathf.Cos(rad) * widthW;
        var s = Mathf.Sin(rad) * widthW;
        // 筒の角 A→B→C→D（x, z）。L1＝AB、W2＝BC、L2＝CD、W1＝DA
        Vector3 a = new(0f, 0f, 0f);
        Vector3 b = new(lengthL, 0f, 0f);
        Vector3 cc = new(lengthL + c, 0f, s);
        Vector3 d = new(c, 0f, s);
        Vector3 start, end;
        switch (i)
        {
            case 0: start = a; end = b; break;
            case 1: start = b; end = cc; break;
            case 2: start = cc; end = d; break;
            default: start = d; end = a; break;
        }
        var e = (end - start).normalized;
        var inward = new Vector3(-e.z, 0f, e.x);
        return Matrix4x4.TRS(framePos, frameRot, Vector3.one) * Matrix4x4.TRS(start, Quaternion.LookRotation(inward, Vector3.up), Vector3.one);
    }

    /// <summary>開き角を当てる（面の姿勢を作り直す）</summary>
    public void ApplyOpen(float phi)
    {
        open = Mathf.Clamp(phi, 0f, MaxOpen);
        for (var i = 0; i < PanelCount; i++)
        {
            if (panels[i] == null)
            {
                continue;
            }
            var m = PanelLocal(i, open);
            panels[i].localPosition = m.GetColumn(3);
            panels[i].localRotation = m.rotation;
        }
    }

    /// <summary>箱の姿勢（ワールド。拡大縮小込み）</summary>
    private Matrix4x4 RootPose() => Matrix4x4.TRS(transform.position, transform.rotation, transform.lossyScale);

    /// <summary>吸盤の姿勢（拡大縮小なし。親の 1/25.4 などを掛けない）</summary>
    private static Matrix4x4 CupPose(SuctionScript cup) => Matrix4x4.TRS(cup.transform.position, cup.transform.rotation, Vector3.one);
    #endregion

    #region 吸盤
    /// <summary>
    /// 吸盤の形の点（ワールド）が胴の面に触れていれば掴む。触れていなければ false
    /// </summary>
    public bool TryGrab(SuctionScript cup, List<Vector3> cupPoints)
    {
        // 掴む距離：吸盤の先が面に触れている（許容 margin 以内）時だけ吸える。離れていたらリークして吸えない
        // （以前は蛇腹の分だけ離れた面も掴んでいた）
        var reach = margin;
        if (holds.Exists(d => d.cup == cup))
        {
            return true;
        }
        // 面ごとに、吸盤の形の点のうち触れている（許容以内の）点を数える。
        // 吸盤が何個も並んで 2 つの面にまたがる時は、触れている点が一番多い（当たっている面積が一番大きい）面を掴む
        var best = float.MaxValue;
        var bestPanel = -1;
        var bestCount = 0;
        var bestContact = Vector3.zero;
        // 吸盤の中心。吸盤は面の外側からしか吸えないので、中心が面の外側にある面だけを候補にする
        // （畳んだ段ボールは 2 枚重ね。反対側から当たった吸盤の点がめり込んで、裏の面を数えないように）
        var center = Vector3.zero;
        foreach (var p in cupPoints)
        {
            center += p;
        }
        center /= Mathf.Max(1, cupPoints.Count);
        for (var i = 0; i < PanelCount; i++)
        {
            if (panels[i] == null)
            {
                continue;
            }
            if (panels[i].InverseTransformPoint(center).z > -thickness / 2f)
            {
                // 中心が面の内側（箱の中）：この面は吸えない
                continue;
            }
            var len = PanelLength(i);
            var count = 0;
            var sum = Vector3.zero;
            var nearest = float.MaxValue;
            foreach (var p in cupPoints)
            {
                // 面の板（x 0〜幅・y 0〜高さ・z -厚み〜0）の一番近い点。距離はワールドで測る
                var local = panels[i].InverseTransformPoint(p);
                var clamped = new Vector3(Mathf.Clamp(local.x, 0f, len), Mathf.Clamp(local.y, 0f, height), Mathf.Clamp(local.z, -thickness, 0f));
                var world = panels[i].TransformPoint(clamped);
                var dist = Vector3.Distance(world, p);
                nearest = Mathf.Min(nearest, dist);
                if (dist <= reach)
                {
                    count++;
                    sum += world;
                }
            }
            if ((count > bestCount) || ((count == bestCount) && (count > 0) && (nearest < best)))
            {
                bestCount = count;
                best = nearest;
                bestPanel = i;
                // 掴む点＝触れている点の真ん中
                bestContact = sum / count;
            }
        }
        if ((bestPanel >= 0) && holds.Exists(d => d.panel == bestPanel))
        {
            // もうほかの吸盤が掴んでいる面（同じ面を 2 つで持っても開かない）。
            // 吸盤が深くめり込んで中心が裏へ抜けていることがあるので、裏側も含めてほかに触れている面があればそちらを掴む
            var altPanel = -1;
            var altCount = 0;
            var altNearest = float.MaxValue;
            var altSum = Vector3.zero;
            for (var i = 0; i < PanelCount; i++)
            {
                if ((panels[i] == null) || holds.Exists(d => d.panel == i))
                {
                    continue;
                }
                var len = PanelLength(i);
                var count = 0;
                var sum = Vector3.zero;
                var nearest = float.MaxValue;
                foreach (var p in cupPoints)
                {
                    var local = panels[i].InverseTransformPoint(p);
                    var clamped = new Vector3(Mathf.Clamp(local.x, 0f, len), Mathf.Clamp(local.y, 0f, height), Mathf.Clamp(local.z, -thickness, 0f));
                    var world = panels[i].TransformPoint(clamped);
                    var dist = Vector3.Distance(world, p);
                    nearest = Mathf.Min(nearest, dist);
                    if (dist <= reach)
                    {
                        count++;
                        sum += world;
                    }
                }
                if ((count > altCount) || ((count == altCount) && (count > 0) && (nearest < altNearest)))
                {
                    altPanel = i;
                    altCount = count;
                    altNearest = nearest;
                    altSum = sum;
                }
            }
            if (altPanel >= 0)
            {
                bestPanel = altPanel;
                bestCount = altCount;
                best = altNearest;
                bestContact = altSum / altCount;
            }
        }
        if ((bestPanel < 0) || (bestCount == 0))
        {
            return false;
        }
        {
            // 掴む点＝吸盤全体の中心を面に写した所（外側の面）。面の縁から吸盤の半径（25 mm）以上内側に収める。
            // 吸盤が折り目にかかっていても、てこ（折り目からの距離）が無くならないように
            var c = panels[bestPanel].InverseTransformPoint(center);
            var len = PanelLength(bestPanel);
            var inset = 0.025f / Mathf.Max(1e-6f, Mathf.Abs(transform.lossyScale.x));
            var ix = Mathf.Min(inset, len / 2f);
            var iy = Mathf.Min(inset, height / 2f);
            var onFace = new Vector3(Mathf.Clamp(c.x, ix, len - ix), Mathf.Clamp(c.y, iy, height - iy), -thickness);
            bestContact = panels[bestPanel].TransformPoint(onFace);
        }
        var panelPose = RootPose() * PanelLocal(bestPanel, open);
        var cupPose = CupPose(cup);
        // 吸盤の先（面に一番近い点）の、面からの距離（面の外側が＋、面にめり込んでいる時は −。ワールド）。
        // 掴んだ瞬間に吸盤の先がもう面に入り込んでいることがあり、離れている距離だけ見ていると、その分めり込み量がばらついた
        var scaleW = Mathf.Max(1e-6f, Mathf.Abs(transform.lossyScale.x));
        var tipZ = float.MinValue;
        foreach (var p in cupPoints)
        {
            tipZ = Mathf.Max(tipZ, panels[bestPanel].InverseTransformPoint(p).z);
        }
        var gap = (-thickness - tipZ) * scaleW;
        // 吸盤の先の面（面に平行）の上の点＝掴む点を面の外側へ gap だけ動かした所
        var outward = -panels[bestPanel].TransformDirection(Vector3.forward).normalized;
        var tipPoint = bestContact + (outward * gap);
        if (holds.Count == 0)
        {
            // 運ぶ吸盤：吸うと蛇腹が縮むので、面を吸盤の先から蛇腹の分だけ吸盤の側（面の外側＝-z）へ引き寄せた所で掴む
            // （吸盤の先までの距離＋蛇腹の縮み。CAD の吸盤は蛇腹が伸びた形なので、運ぶ時は面が吸盤に蛇腹の分めり込んで見える）。
            // 吸盤の先から面までは、掴んだ瞬間の位置に関係なく、いつも蛇腹の分になる。次の Follow で箱がその分だけ吸盤へ寄る
            panelPose *= Matrix4x4.Translate(new Vector3(0f, 0f, -(gap + cup.Bellows) / scaleW));
        }
        holds.Add(new Hold
        {
            cup = cup,
            panel = bestPanel,
            cupInPanel = panelPose.inverse * cupPose,
            pointInPanel = panelPose.inverse.MultiplyPoint3x4(bestContact),
            // 開く吸盤の基準：吸盤の先の点（開き角は、面がここから蛇腹の分だけ奥に来るように決める）
            pointInCup = cupPose.inverse.MultiplyPoint3x4(tipPoint),
            xInCup = Quaternion.Inverse(cup.transform.rotation) * panelPose.MultiplyVector(Vector3.right).normalized,
            upInCup = Quaternion.Inverse(cup.transform.rotation) * panelPose.MultiplyVector(Vector3.up).normalized,
        });
        everHeld = true;
        if (holds.Count == 1)
        {
            releasedAt = double.NaN;
            // 運び始め：物理を止め、ほかの機構（コンベア等）に取り合いをさせない
            WorkOwnership.Claim(gameObject, this);
            if (TryGetComponent<ConveyorFallScript>(out var fall))
            {
                Destroy(fall);
            }
            if (rigi == null)
            {
                rigi = GetComponentInChildren<Rigidbody>();
            }
            if (rigi != null)
            {
                rigi.isKinematic = true;
                rigi.useGravity = false;
            }
        }
        if (isLog) Debug.Log($"[CardboardBox] {name} の {PanelNames[bestPanel]} を {cup.name} が掴みました（{(holds.Count == 1 ? "運ぶ" : "開く")}・触れた点 {bestCount}/{cupPoints.Count}・吸盤の先から面まで {gap * 1000f:0.#} mm（−はめり込み）・蛇腹 {cup.Bellows * 1000f:0.#} mm・開き角 {open:0}°）");
        return true;
    }

    /// <summary>
    /// 全部の吸盤が離した物理ステップの時刻（Time.fixedTimeAsDouble。NaN＝離していない・受け取り済み）。
    /// 受け取ったコンベア・フィーダーが、離してから受け取るまでにベルトが進んだ分を足すのに使う
    /// </summary>
    private double releasedAt = double.NaN;

    /// <summary>離した時刻を取り出す（1 回だけ。離していなければ false）</summary>
    public bool TakeRelease(out double at)
    {
        at = releasedAt;
        releasedAt = double.NaN;
        return !double.IsNaN(at);
    }

    /// <summary>吸盤を離す</summary>
    public void Release(SuctionScript cup)
    {
        var index = holds.FindIndex(d => d.cup == cup);
        if (index < 0)
        {
            return;
        }
        holds.RemoveAt(index);
        if (holds.Count > 0)
        {
            return;
        }
        // 全部離した：コンベア・フィーダー等が拾えるように手放す。
        // すぐ物理へ戻すと、拾われるまでの間に重力とベルト等への食い込みの押し出しで箱がずれるので、
        // 数ステップはその場に止めて待ち、だれも拾わなければ物理へ戻す
        WorkOwnership.Release(gameObject, this);
        dropWait = DropWaitSteps;
        releasedAt = Time.fixedTimeAsDouble;
        if (isLog) Debug.Log($"[CardboardBox] {name} を離しました（開き角 {open:0}°・位置 {transform.position * 1000f:F1} mm）");
    }

    /// <summary>プールへ戻す時：形と掴みを生成時に戻す</summary>
    public void ResetBox()
    {
        holds.Clear();
        openStarted = false;
        everHeld = false;
        stillApplied = false;
        dropWait = 0;
        releasedAt = double.NaN;
        WorkOwnership.Release(gameObject, this);
        if (rigi != null)
        {
            rigi.isKinematic = false;
        }
        ApplyOpen(initialOpen);
        ResetFlaps();
    }

    private void FixedUpdate()
    {
        Follow();
        WaitDrop();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        FoldFlaps();
        var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if ((ms > 5.0) && (Time.realtimeSinceStartup - slowFlapLogAt > 2f))
        {
            // 重い時だけ（2 秒に 1 回まで）。どれだけ掛かったか・近くの部品の数
            slowFlapLogAt = Time.realtimeSinceStartup;
            if (isLog) Debug.Log($"[CardboardBox] {name} のフラップの判定に {ms:0.0} ms 掛かりました（{FlapCostDetail()}。近くの形 {flapCandidates.Count} 個：{FlapCandidateNames()}）");
        }
    }

    private float slowFlapLogAt = float.NegativeInfinity;

    /// <summary>離してから物理へ戻すまで待つ物理ステップ数</summary>
    private const int DropWaitSteps = 3;

    /// <summary>離してから物理へ戻すまでの残りステップ（0＝待っていない）</summary>
    private int dropWait;

    /// <summary>
    /// 離した箱をその場に止めたまま、コンベア・フィーダー等が拾うのを待つ。
    /// 拾われたらそのまま渡し（向こうが動かす）、拾われなければ物理へ戻して落とす
    /// </summary>
    private void WaitDrop()
    {
        if ((dropWait <= 0) || (holds.Count > 0))
        {
            dropWait = 0;
            return;
        }
        if (WorkOwnership.IsOwned(gameObject))
        {
            dropWait = 0;
            if (isLog) Debug.Log($"[CardboardBox] {name} をコンベア等が受け取りました（位置 {transform.position * 1000f:F1} mm）");
            return;
        }
        dropWait--;
        if ((dropWait == 0) && (rigi != null))
        {
            rigi.isKinematic = false;
            rigi.useGravity = true;
            if (isLog) Debug.Log($"[CardboardBox] {name} をだれも受け取らないので落とします");
        }
    }

    private void LateUpdate()
    {
        // 吸盤の動きと実行順が前後しても、表示が 1 ステップ遅れないように描く前にもう一度合わせる
        Follow();
    }

    /// <summary>一度でも吸盤に掴まれたか（掴まれるまではその場に固定）</summary>
    private bool everHeld;
    private bool stillApplied;

    /// <summary>
    /// 生成してから最初に吸盤が掴むまでは、その場に固定する（実機はマガジンに支えられて、吸盤が当たっても動かない）。
    /// 板の当たり方もそろえる（ワークの設定で 1 枚だけすり抜けになることがあるため）
    /// </summary>
    private void HoldStill()
    {
        if (rigi == null)
        {
            rigi = GetComponentInChildren<Rigidbody>();
        }
        if (rigi == null)
        {
            // 物理はワークの設定（ObjectScript）が後から付ける
            return;
        }
        if (!rigi.isKinematic)
        {
            rigi.isKinematic = true;
        }
        if (!stillApplied)
        {
            foreach (var col in GetComponentsInChildren<Collider>(true))
            {
                if (col.transform != transform)
                {
                    col.isTrigger = false;
                }
            }
            stillApplied = true;
        }
    }

    /// <summary>
    /// 吸盤に合わせる：開く吸盤から開き角を決め、運ぶ吸盤の面が動かないように箱を置く
    /// </summary>
    private void Follow()
    {
        holds.RemoveAll(d => (d.cup == null) || !d.cup.isActiveAndEnabled);
        if ((holds.Count == 0) && !everHeld)
        {
            HoldStill();
        }
        if (holds.Count == 0)
        {
            return;
        }
        if (rigi == null)
        {
            // 掴んだ時に物理がまだ付いていなかった（ObjectScript が後から付ける）
            rigi = GetComponentInChildren<Rigidbody>();
            if (rigi != null)
            {
                rigi.isKinematic = true;
                rigi.useGravity = false;
            }
        }
        var carrier = holds[0];
        // 運ぶ吸盤から見た「面の姿勢」＝吸盤の姿勢 × 面から見た吸盤の逆
        var carrierPanel = CupPose(carrier.cup) * carrier.cupInPanel.inverse;
        var phi = open;
        if (holds.Count > 1)
        {
            if (TryOpenByCupAngle(carrier, out var byAngle))
            {
                // 吸盤どうしの相対角度で開く（吸盤は面に吸い付いて面ごと回す）
                phi = byAngle;
            }
            else
            {
                if (!openStarted)
                {
                    // 開き始める前：開く吸盤が面を押し込んでいる間は、掴んだ基準を押し込んだ所（実際に当たる所）へ合わせ直す
                    SettleOpeners(carrier, carrierPanel);
                }
                phi = SolveOpen(carrier, carrierPanel);
            }
            if (!openStarted && (Mathf.Abs(phi - initialOpen) > 2f))
            {
                openStarted = true;
            }
        }
        var root = RootFor(carrier, carrierPanel, phi);
        transform.SetPositionAndRotation(root.GetColumn(3), root.rotation);
        if (!Mathf.Approximately(phi, open))
        {
            ApplyOpen(phi);
        }
    }

    /// <summary>運ぶ吸盤の面が動かない時の、開き角 phi での箱の姿勢（ワールド。拡大縮小込み）</summary>
    private Matrix4x4 RootFor(Hold carrier, Matrix4x4 carrierPanel, float phi)
    {
        // 面の姿勢 ＝ 箱の姿勢 × 面の箱の中の姿勢 → 箱の姿勢 ＝ 面の姿勢 × 面の箱の中の姿勢の逆
        return carrierPanel * PanelLocal(carrier.panel, phi).inverse;
    }

    /// <summary>
    /// 吸盤どうしの相対角度から開き角を求める。吸盤は面に吸い付いているので、
    /// 運ぶ吸盤と開く吸盤の向きの差（箱の上下の軸まわり）が、そのまま 2 つの面の間の角度になる。
    /// 開く面が運ぶ面と平行のまま（L1 と L2 など）で角度が変わらない時は false（位置で求める）
    /// </summary>
    private bool TryOpenByCupAngle(Hold carrier, out float phi)
    {
        phi = open;
        var up = carrier.cup.transform.rotation * carrier.upInCup;
        var carrierX = Vector3.ProjectOnPlane(carrier.cup.transform.rotation * carrier.xInCup, up);
        for (var k = 1; k < holds.Count; k++)
        {
            var h = holds[k];
            if (h.panel == carrier.panel)
            {
                continue;
            }
            // 開き角が 1° 変わると 2 つの面の間の角度がどれだけ変わるか（±1、平行なら 0）
            var slope = Mathf.DeltaAngle(PanelAngle(carrier.panel, h.panel, open), PanelAngle(carrier.panel, h.panel, open + 1f));
            if (Mathf.Abs(slope) < 0.5f)
            {
                continue;
            }
            var openerX = Vector3.ProjectOnPlane(h.cup.transform.rotation * h.xInCup, up);
            if ((carrierX.sqrMagnitude < 1e-8f) || (openerX.sqrMagnitude < 1e-8f))
            {
                continue;
            }
            var measured = Vector3.SignedAngle(carrierX, openerX, up);
            // 今の角度から、吸盤の角度に合うところまで動かす（一回りの折り返しをまたがない）
            var raw = open + Mathf.DeltaAngle(PanelAngle(carrier.panel, h.panel, open), measured) / slope;
            phi = Mathf.Clamp(raw, MinPhi, MaxPhi);
            // 畳んだ状態（生成時の角度）より先へ閉じる向きに回された分は、段ボールがそれ以上閉じないので吸盤側がずれる。
            // 早めに吸引して、吸った後も腕が回り込んだ分が残って開き角が足りなくならないように、基準を今の角度に合わせ直す
            var beyondFolded = (initialOpen >= 90f) ? (raw > MaxPhi) : (raw < MinPhi);
            if (beyondFolded)
            {
                var desired = Quaternion.AngleAxis(PanelAngle(carrier.panel, h.panel, phi), up) * carrierX.normalized;
                h.xInCup = Quaternion.Inverse(h.cup.transform.rotation) * desired;
            }
            return true;
        }
        return false;
    }

    /// <summary>開き角 phi の時の、面 j から見た面 i の向き（箱の上下の軸まわりの角度）</summary>
    private float PanelAngle(int j, int i, float phi)
    {
        var up = frameRot * Vector3.up;
        var xj = (Vector3)PanelLocal(j, phi).GetColumn(0);
        var xi = (Vector3)PanelLocal(i, phi).GetColumn(0);
        return Vector3.SignedAngle(xj, xi, up);
    }

    /// <summary>開き角の下限・上限（四角い筒＝90° より先へは開かない。畳み方で 0〜90° か 90〜180°）</summary>
    private float MinPhi => (initialOpen >= 90f) ? 90f : 0f;
    private float MaxPhi => (initialOpen >= 90f) ? MaxOpen : 90f;

    /// <summary>開き始めたか（生成時の角度から 2° 以上動いた）</summary>
    private bool openStarted;

    /// <summary>
    /// 開き始める前、開く吸盤が面を押し込んでいたら（箱の内側へ入り込んでいたら）、
    /// 掴んだ基準を面の上へ戻す。早めに吸引して当たる前・押し込み途中で掴んでも、実際に当たった所を基準にする
    /// </summary>
    private void SettleOpeners(Hold carrier, Matrix4x4 carrierPanel)
    {
        var root = RootFor(carrier, carrierPanel, open);
        for (var k = 1; k < holds.Count; k++)
        {
            var h = holds[k];
            if (h.panel == carrier.panel)
            {
                continue;
            }
            var panel = root * PanelLocal(h.panel, open);
            var onPanel = panel.MultiplyPoint3x4(h.pointInPanel);
            // 面の z＝箱の内側
            var inward = panel.MultiplyVector(Vector3.forward).normalized;
            var cupPose = CupPose(h.cup);
            var target = cupPose.MultiplyPoint3x4(h.pointInCup);
            var push = Vector3.Dot(target - onPanel, inward);
            if (push > 0f)
            {
                h.pointInCup = cupPose.inverse.MultiplyPoint3x4(target - inward * push);
            }
        }
    }

    /// <summary>
    /// 開く吸盤に合わせた開き角。吸盤（蛇腹）は少し伸び縮みし、紙は面に沿って滑るので、
    /// 開く吸盤の点と面の「面に垂直な距離」が許容（margin）以内なら角度は変えない。
    /// 超えたら、今の角度から一番近い、許容に収まる角度まで動かす（必要なだけ開く・閉じる）。
    /// 折り目の近くを掴んでいても、取り出し中の腕どうしのわずかなずれで開かない
    /// </summary>
    private float SolveOpen(Hold carrier, Matrix4x4 carrierPanel)
    {
        // 開き始めたら遊びを小さくして、吸盤にぴったり付いていく（開き過ぎて押し戻す時も閉じる側へ付いていく）
        var tol = openStarted ? Mathf.Min(margin, 0.0005f) : margin;
        var tol2 = tol * tol;
        var current = Mathf.Clamp(open, MinPhi, MaxPhi);
        if (Cost(carrier, carrierPanel, current) <= tol2)
        {
            return current;
        }
        // 今の角度から両側へ 1 度ずつ、ずれが減る間だけ進む（遠く離れた別の角度へ飛ばない）。
        // 許容に収まる角度に着いたら、手前との間を二分して収まる境目まで動かす。
        // 押し込まれて閉じる側に進めない時（畳んだ 180° など）は、ずれが減る側が無いのでそのまま
        var curCost = Cost(carrier, carrierPanel, current);
        var result = current;
        var resultCost = curCost;
        var resultMove = float.MaxValue;
        foreach (var dir in new[] { -1f, 1f })
        {
            var a = current;
            var prev = curCost;
            while (true)
            {
                var next = Mathf.Clamp(a + dir, MinPhi, MaxPhi);
                if (Mathf.Approximately(next, a))
                {
                    break;
                }
                var c = Cost(carrier, carrierPanel, next);
                if (c > prev)
                {
                    // ずれが増える：この向きはここまで（a が谷）
                    break;
                }
                if (c <= tol2)
                {
                    var lo = a;
                    var hi = next;
                    for (var k = 0; k < 20; k++)
                    {
                        var mid = (lo + hi) / 2f;
                        if (Cost(carrier, carrierPanel, mid) <= tol2)
                        {
                            hi = mid;
                        }
                        else
                        {
                            lo = mid;
                        }
                    }
                    var move = Mathf.Abs(hi - current);
                    if ((resultCost > tol2) || (move < resultMove))
                    {
                        result = hi;
                        resultCost = 0f;
                        resultMove = move;
                    }
                    break;
                }
                a = next;
                prev = c;
            }
            if ((resultCost > tol2) && (prev < resultCost))
            {
                // 許容に収まらないが、ずれが一番小さい谷
                result = a;
                resultCost = prev;
            }
        }
        return result;
    }
    /// <summary>
    /// 開き角 phi の時の、開く吸盤の点と面のずれ（面に垂直な距離の 2 乗の和・ワールド）。
    /// 面に沿ったずれ（紙の滑り）は数えない
    /// </summary>
    private float Cost(Hold carrier, Matrix4x4 carrierPanel, float phi)
    {
        var root = RootFor(carrier, carrierPanel, phi);
        var sum = 0f;
        for (var k = 1; k < holds.Count; k++)
        {
            var h = holds[k];
            if (h.panel == carrier.panel)
            {
                continue;
            }
            var panel = root * PanelLocal(h.panel, phi);
            var onPanel = panel.MultiplyPoint3x4(h.pointInPanel);
            var normal = panel.MultiplyVector(Vector3.forward).normalized;
            // 開く吸盤も蛇腹が縮むので、面は吸盤の先から蛇腹の分だけ吸盤の側（-normal）にあるのが合っている
            var target = CupPose(h.cup).MultiplyPoint3x4(h.pointInCup) - (normal * h.cup.Bellows);
            var d = Vector3.Dot(target - onPanel, normal);
            sum += d * d;
        }
        return sum;
    }
    #endregion
}
