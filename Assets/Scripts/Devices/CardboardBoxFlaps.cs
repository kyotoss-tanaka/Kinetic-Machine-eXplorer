using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// 寸法から作る段ボールのフラップを、機械の部品に押されて折る。
///
/// フラップは面の上端・下端の折り目のまわりに回る（0°＝伸ばしたまま、＋＝内側へ、90°＝内側へ折った、－＝外側へ開いた）。
/// フラップを折るユニット（KMXTool のワークモデルの段ボールで選ぶ）の部品の形（干渉チェックと同じ凸包）の三角形のうち、
/// フラップが回る範囲（折り目からフラップの先まで・フラップの幅）に入っている所の角度を見て、
///   - フラップの板に食い込んだ時（または処理落ちで 1 ステップに板を突き抜けた時）だけ、形が板に触れるところまで回す。
///   - 向きは、その形が前のステップで板のどちら側にいたかで決める（外にいた＝外から来た＝内側へ折る、内にいた＝外側へ開く）。
///   - 当たっていない物（近くを通るだけの物）では回さない。
/// 押されなくなっても戻さない（段ボールは折れ目が付いたまま）。
/// 折る順：先に折れた組が内側になり、後から折った組（外フラップ）が 90° まで閉じると、内側の組は板の厚みの分だけ 90° を越えて押し込まれる。
/// </summary>
public partial class CardboardBoxScript
{
    /// <summary>フラップの折れた角度（度。flaps と同じ並び＝面ごとに 上・下）</summary>
    [SerializeField] public float[] flapAngles = new float[PanelCount * 2];

    /// <summary>フラップを折るユニット（ユニット名。KMXTool のワークモデルの段ボールで選ぶ。空＝折らない）</summary>
    [SerializeField] public List<string> flapUnits = new();

    /// <summary>折り終わったとみなす角度の手前（度）</summary>
    private const float FlapDoneTolerance = 0.5f;

    /// <summary>ログ（0＝まだ、1＝折り始め、2＝折り終わり）</summary>
    private readonly int[] flapLogged = new int[PanelCount * 2];

    private readonly List<FlapPushers.Part> flapCandidates = new();

    /// <summary>近くの部品を拾い直す間隔（物理ステップ）と、拾う範囲の広げ幅（m・ワールド）</summary>
    private const int FlapScanSteps = 10;
    private const float FlapScanMargin = 0.2f;
    private int flapScanCountdown;
    private Bounds flapScanArea;

    /// <summary>フラップを伸ばした状態に戻す（プールへ戻す時）</summary>
    private void ResetFlaps()
    {
        if (flaps == null)
        {
            return;
        }
        if ((flapAngles == null) || (flapAngles.Length != flaps.Length))
        {
            flapAngles = new float[flaps.Length];
        }
        for (var k = 0; k < flaps.Length; k++)
        {
            flapAngles[k] = 0f;
            if (k < flapLogged.Length)
            {
                flapLogged[k] = 0;
                flapNearUnits[k]?.Clear();
                flapSides[k]?.Clear();
                flapWhy[k]?.Clear();
                lastSide[k]?.Clear();
                flapFoldStep[k] = 0;
                flapStuck[k] = 0;
                flapPushedInAt[k] = 0;
            }
            if (flaps[k] != null)
            {
                flaps[k].localRotation = Quaternion.identity;
            }
        }
    }

    /// <summary>機械の部品に押されたフラップを折る（物理ステップごと）</summary>
    private void FoldFlaps()
    {
        flapFoldCalls++;
        FlapDebugSync();
        if ((flaps == null) || (flaps.Length == 0) || (panels == null))
        {
            return;
        }
        if ((flapAngles == null) || (flapAngles.Length != flaps.Length))
        {
            flapAngles = new float[flaps.Length];
        }
        if ((flapUnits == null) || (flapUnits.Count == 0) || !everHeld)
        {
            // マガジンの中で待っている箱は調べない（重くなるので。吸盤で取り出してから折る）
            return;
        }
        // まだ折れるフラップの、回る範囲（ワールドの箱）をまとめて、近くの部品だけを候補にする
        var any = false;
        var all = new Bounds();
        for (var k = 0; k < flaps.Length; k++)
        {
            if (!FlapGeometry(k, out var g))
            {
                continue;
            }
            if (!any)
            {
                all = g.sweep;
                any = true;
            }
            else
            {
                all.Encapsulate(g.sweep);
            }
        }
        if (!any)
        {
            return;
        }
        // 近くの部品は数ステップおきに、少し広めの範囲で拾い直す（毎ステップ全部の部品を見ると重い）
        if ((--flapScanCountdown <= 0) || !Inside(all, flapScanArea))
        {
            flapScanCountdown = FlapScanSteps;
            flapScanArea = all;
            flapScanArea.Expand(FlapScanMargin * 2f);
            FlapPushers.Near(flapUnits, flapScanArea, flapCandidates);
        }
        if (flapCandidates.Count == 0)
        {
            return;
        }
        CachePieces();
        for (var k = 0; k < flaps.Length; k++)
        {
            if (!FlapGeometry(k, out var g))
            {
                continue;
            }
            var theta = flapAngles[k];
            var p = FlapPush(k, g, theta, true);
            if ((p.pushIn <= 0.01f) && (p.pushOut >= -0.01f))
            {
                FlapDebugFlap(k, g, theta, p, theta, 0);
                continue;
            }
            var side = (k % 2 == 0) ? "上" : "下";
            float next;
            int state;
            if ((p.pushIn > 0.01f) && (p.pushOut < -0.01f))
            {
                // 両側から食い込んでいる（挟まれている）：閉じる側を優先して内側へ押す
                // （折る機械とガイド・保持が同時に当たった時、ガイド・保持が「内から」に見えて止まり、折れ切らなかった。
                //   機械で挟んでフラップを開いたまま止める所は無いので、折る側を通す）
                next = theta + p.pushIn;
                state = 5;
            }
            else
            {
                var inward = p.pushIn > 0.01f;
                next = theta + (inward ? p.pushIn : p.pushOut);
                // 逃がした先で反対側の部品に食い込むなら挟まれている
                var q = FlapPush(k, g, Mathf.Clamp(next, FlapOpenLimit, g.limit), false);
                if (inward && (q.pushOut < -0.01f))
                {
                    // 内側へ押した先で内の物に当たる：閉じる側を優先してそのまま押す
                    p.byOut = q.byOut;
                    p.hitOut = q.hitOut;
                    state = 5;
                }
                else if (!inward && (q.pushIn > 0.01f))
                {
                    // 外側へ押した先で外の物に当たる：開かない（閉じる側を優先）
                    next = theta;
                    p.byIn = q.byIn;
                    p.hitIn = q.hitIn;
                    state = 4;
                }
                else
                {
                    state = inward ? ((next >= g.limit - FlapDoneTolerance) ? 2 : 1) : 3;
                }
            }
            next = Mathf.Clamp(next, FlapOpenLimit, g.limit);
            if ((state == 5) && (next >= g.limit - FlapDoneTolerance))
            {
                state = 2;
            }
            FlapDebugFlap(k, g, theta, p, next, state);
            // 挟まれている時は少しの差では動かさない（止まっている時に揺れないように）
            var move = Mathf.Abs(next - theta) >= ((state == 4) ? FlapClampDeadband : 0.01f);
            if (!move)
            {
                next = theta;
                if ((state != 4) || (flapLogged[k] == 4))
                {
                    continue;
                }
            }
            flapAngles[k] = next;
            flaps[k].localRotation = FlapRotation(k, next);
            FlapWatchOpen(k, theta, next, p);
            // ログ：向きが変わった時・折り終わった時だけ（どこに当たったと見たかも出す）
            if (state != flapLogged[k])
            {
                flapLogged[k] = state;
                if (state == 4)
                {
                    Debug.Log($"[CardboardBox] {name} の {PanelNames[k / 2]} {side}フラップが {p.byIn}（外から）と {p.byOut}（内から）に挟まれました（{theta:0}° → {next:0}°。外から：折り目から {p.hitIn.rNear * Scale * 1000f:0}〜{p.hitIn.rFar * Scale * 1000f:0} mm、内から：折り目から {p.hitOut.rNear * Scale * 1000f:0}〜{p.hitOut.rFar * Scale * 1000f:0} mm）");
                }
                else if (state == 5)
                {
                    Debug.Log($"[CardboardBox] {name} の {PanelNames[k / 2]} {side}フラップが {p.byIn}（外から）と {p.byOut}（内から）に挟まれ、閉じる側を優先して押しました（{theta:0}° → {next:0}°。外から：折り目から {p.hitIn.rNear * Scale * 1000f:0}〜{p.hitIn.rFar * Scale * 1000f:0} mm、内から：折り目から {p.hitOut.rNear * Scale * 1000f:0}〜{p.hitOut.rFar * Scale * 1000f:0} mm）");
                }
                else
                {
                    var inward = state != 3;
                    var hit = inward ? p.hitIn : p.hitOut;
                    var verb = (state == 2) ? "内側へ折りました" : (inward ? "内側へ押しました" : "外側へ押しました");
                    Debug.Log($"[CardboardBox] {name} の {PanelNames[k / 2]} {side}フラップを {(inward ? p.byIn : p.byOut)} が{verb}（{theta:0}° → {next:0}°。当たった所：折り目から {hit.rNear * Scale * 1000f:0}〜{hit.rFar * Scale * 1000f:0} mm、フラップから {hit.aMin:0.#}〜{hit.aMax:0.#}°（＋＝内側））");
                }
            }
        }
        StackFlaps();
        KeepFlapPrev();
        FlapTraceFlush();
    }

    /// <summary>挟まれている時、これより小さい角度の差では動かさない（度）</summary>
    private const float FlapClampDeadband = 0.5f;

    /// <summary>ある角度のフラップに食い込んだ部品から、内側へ逃がす角度（＋）・外側へ逃がす角度（－）</summary>
    private struct FlapPushResult
    {
        public float pushIn, pushOut;
        public string byIn, byOut;
        public FlapHit hitIn, hitOut;
    }

    /// <summary>
    /// フラップごとに、食い込んでいる形がどちらから当たったか（＋1＝外から＝内側へ押す、−1＝内から）。
    /// 当たり始めは食い込みが浅いので浅い側で決め、離れるまで覚えておく
    /// （深く押し込むと反対側の方が浅く見え、押し返して折り切れないため）
    /// </summary>
    private readonly Dictionary<FlapPushers.MeshData, int>[] flapSides = new Dictionary<FlapPushers.MeshData, int>[PanelCount * 2];
    private readonly HashSet<FlapPushers.MeshData> flapTouched = new();

    /// <summary>1 ステップ前の、部品の節の位置（ワールド）と、フラップの折り目の枠（当たり始めた向きを見る）</summary>
    private readonly Dictionary<Transform, Matrix4x4> flapPrevNode = new();
    private readonly Matrix4x4[] flapPrevHinge = new Matrix4x4[PanelCount * 2];
    private readonly bool[] flapPrevValid = new bool[PanelCount * 2];
    /// <summary>1 ステップ前のフラップの角度（フラップが動いて部品を通り過ぎた時も、前にどちら側にいたかで見る）</summary>
    private readonly float[] flapPrevAngle = new float[PanelCount * 2];
    /// <summary>FoldFlaps を呼んだ回数と、前の位置を覚えた回（続きのステップの時だけ前の位置を使う）</summary>
    private int flapFoldCalls;
    private int flapPrevCall = -10;

    /// <summary>
    /// 当たり始めた形が、どちらから来たか（＋1＝外から、−1＝内から）。
    /// 1 ステップ前の位置でフラップのどちら側にいたかで決める（速く動く部品は 1 ステップで板を突き抜けるので、浅い側では決められない）。
    /// 1 ステップ前も重なっていた・範囲の外から来た時は、今の食い込みの浅い側
    /// </summary>
    private int ComeFrom(int k, FlapPushers.Part part, FlapGeom g, float theta, TriHit now, Dictionary<FlapPushers.MeshData, int> sides, out string why)
    {
        if (theta >= FlapGuideAngle)
        {
            // 折れかけ（45° 以上）のフラップに新しく当たった形は、いつも閉じる側へ押す。
            // 折ったフラップは、ガイド・保持のローラーなどで閉じたまま運ぶ（折ったフラップを開く機械は無い）。
            // フラップが 90° の手前で止まっていると、箱の面に沿って来る部品が、フラップと面のすき間（内側）にいるように見え、
            // 開く側と取り違えて、挟まれて折れ切らなかったり、外へ開いたりした
            why = "折れかけは閉じる";
            return 1;
        }
        if ((flapPrevCall == flapFoldCalls - 1) && flapPrevValid[k] && (part.node != null) && flapPrevNode.TryGetValue(part.node, out var prevNode))
        {
            var toHinge = flapPrevHinge[k] * prevNode;
            var touching = PushAngle(part.data, toHinge, g, flapPrevAngle[k], out var prev, out var near);
            if (near && !touching)
            {
                // 板より外側（角度が −）にいた → 外から来た
                why = "前のステップの位置";
                return (prev.aMaxEff <= 0f) ? 1 : -1;
            }
            if (!near)
            {
                // フラップの先や横の外から来た：フラップを先・横へ延ばした板のどちら側にいたかで見る
                // （先を回り込んで入った形を浅い側で決めると、外から押している同じ部品の別の形と押し合い、挟まれたと見て折れ切らない）
                var wide = g;
                var grow = g.rMax;
                wide.rMax = g.rMax + grow;
                wide.x0 = g.x0 - grow;
                wide.x1 = g.x1 + grow;
                if (!PushAngle(part.data, toHinge, wide, flapPrevAngle[k], out var far, out var farNear) && farNear)
                {
                    why = "前のステップの位置（先・横へ延ばした板）";
                    return (far.aMaxEff <= 0f) ? 1 : -1;
                }
            }
        }
        // 決められない：同じ部品（メッシュ）の別の形がもう当たっていれば、それと同じ向き
        // （1 つの部品の形どうしが反対から押し合って、挟まれたと見て止まるのを防ぐ）
        foreach (var kv in sides)
        {
            if (kv.Key.node == part.node)
            {
                why = "同じ部品の別の形に合わせた";
                return kv.Value;
            }
        }
        // 同じ部品の別の形が、板の片側にいる（当たっていない）なら、その側から来たとみなす
        foreach (var near in new[] { lastSideNext, lastSide[k] })
        {
            if (near == null)
            {
                continue;
            }
            foreach (var kv in near)
            {
                if ((kv.Value != 0) && (kv.Key.node == part.node) && (kv.Key != part.data))
                {
                    why = "同じ部品の別の形の側";
                    return kv.Value;
                }
            }
        }
        why = "浅い側";
        return (now.aMaxEff <= -now.aMin) ? 1 : -1;
    }

    /// <summary>フラップごとに、回る範囲（幅・根元〜先）に入ってきたユニット（調べる用。入った時に 1 回ログを出す）</summary>
    private readonly Dictionary<string, int>[] flapNearUnits = new Dictionary<string, int>[PanelCount * 2];

    /// <summary>
    /// ユニットの形がフラップの回る範囲に入った時に 1 回ログを出す（当たっていないのに動かない・めり込むのを調べる用）。
    /// しばらく（50 ステップ）入ってこなければ忘れる
    /// </summary>
    private void NoteNear(int k, FlapPushers.Part part, TriHit hit, bool touching)
    {
        var units = flapNearUnits[k] ??= new Dictionary<string, int>();
        var known = units.TryGetValue(part.unit, out var last) && (flapFoldCalls - last < 50);
        units[part.unit] = flapFoldCalls;
        if (known)
        {
            return;
        }
        var side = (k % 2 == 0) ? "上" : "下";
        Debug.Log($"[CardboardBox] {name} の {PanelNames[k / 2]} {side}フラップ（{flapAngles[k]:0}°）の回る範囲に {part.unit} の {part.renderer.name}[形{part.data.index}] が入りました（{(touching ? "食い込んでいる" : "まだ食い込んでいない")}。折り目から {hit.rNear * Scale * 1000f:0}〜{hit.rFar * Scale * 1000f:0} mm、フラップから {hit.aMin:0.#}〜{hit.aMax:0.#}°（＋＝内側））");
    }

    /// <summary>これ以上折れたフラップに先・横から入ってきた形は、閉じる側へ押す（度）</summary>
    private const float FlapGuideAngle = 45f;

    /// <summary>形ごとに、向きをどう決めたか（ログ用）</summary>
    private readonly Dictionary<FlapPushers.MeshData, string>[] flapWhy = new Dictionary<FlapPushers.MeshData, string>[PanelCount * 2];

    /// <summary>次のステップのために、今の部品の位置とフラップの枠を覚える</summary>
    private void KeepFlapPrev()
    {
        flapPrevCall = flapFoldCalls;
        flapPrevNode.Clear();
        foreach (var part in flapCandidates)
        {
            if (part.node != null)
            {
                flapPrevNode[part.node] = part.node.localToWorldMatrix;
            }
        }
        for (var k = 0; k < flaps.Length; k++)
        {
            flapPrevValid[k] = FlapGeometry(k, out var g);
            if (flapPrevValid[k])
            {
                flapPrevHinge[k] = g.worldToHinge;
                flapPrevAngle[k] = flapAngles[k];
            }
        }
    }

    /// <summary>
    /// 角度 theta のフラップに食い込んだ部品ごとに、内側・外側へ逃がす角度を集める（theta からの差）。
    /// remember＝今の角度で見る時（当たった向きを覚え、離れた形は忘れる）
    /// </summary>
    private FlapPushResult FlapPush(int k, FlapGeom g, float theta, bool remember)
    {
        var r = new FlapPushResult();
        var sides = flapSides[k] ??= new Dictionary<FlapPushers.MeshData, int>();
        if (remember)
        {
            flapTouched.Clear();
            lastSideNext.Clear();
        }
        var rad = theta * Mathf.Deg2Rad;
        var cos = Mathf.Cos(rad);
        var sin = Mathf.Sin(rad);
        for (var pi = 0; pi < flapCandidates.Count; pi++)
        {
            var pc = pieceCache[pi];
            if (!pc.ok || !pc.bounds.Intersects(g.sweep))
            {
                // この形（凸包 1 つ）はフラップの回る範囲の外
                continue;
            }
            var part = flapCandidates[pi];
            var toHinge = g.worldToHinge * pc.m;
            // 先に形を囲む球で大まかに見る：板から十分離れていれば、三角形を調べずに「どちら側にいるか」だけ出す
            var c = toHinge.MultiplyPoint3x4(part.data.local.center);
            // 折り目の枠は箱の大きさの倍率も含むので、半径は toHinge の倍率で測る
            var cr = part.data.local.extents.magnitude * MaxScale(toHinge);
            if ((c.x + cr < g.x0) || (c.x - cr > g.x1))
            {
                FlapDebugPiece(k, g, part, pc.m, remember, "範囲の外", 0f, 0f);
                continue;
            }
            var u = c.y * g.sign;
            var fu = u * cos + c.z * sin;
            var fv = -u * sin + c.z * cos;
            if ((fu + cr < 0f) || (new Vector2(fu, fv).magnitude - cr > g.rMax + thickness))
            {
                FlapDebugPiece(k, g, part, pc.m, remember, "範囲の外", 0f, 0f);
                continue;
            }
            var quick = (fv - cr > 0f) ? -1 : ((fv + cr < -thickness) ? 1 : 0);
            if ((quick != 0) && !sides.ContainsKey(part.data))
            {
                // 板の片側にいる：前のステップと反対側でなければ、当たっていない
                var flipped = remember && (flapPrevCall == flapFoldCalls - 1) && (lastSide[k] != null) && lastSide[k].TryGetValue(part.data, out var was) && (was == -quick);
                if (!flipped)
                {
                    if (remember)
                    {
                        lastSideNext[part.data] = quick;
                    }
                    FlapDebugPiece(k, g, part, pc.m, remember, (quick > 0) ? "外（球）" : "内（球）", 0f, 0f);
                    continue;
                }
            }
            var touching = PushAngle(part.data, toHinge, g, theta, out var hit, out var near);
            if (remember && near && !string.IsNullOrEmpty(part.unit))
            {
                NoteNear(k, part, hit, touching);
            }
            // 板のどちら側にいるか（＋1＝外、−1＝内、0＝食い込み）。前のステップと反対側にいれば、1 ステップで板を突き抜けた
            // （処理落ちで 1 ステップに大きく動いた時。食い込んだ瞬間が無いので、そのままではすり抜ける）
            var tunneled = 0;
            if (near)
            {
                var cur = touching ? 0 : ((hit.aMaxEff <= 0f) ? 1 : -1);
                if (remember)
                {
                    lastSideNext[part.data] = cur;
                }
                if (remember && !touching && (flapPrevCall == flapFoldCalls - 1) && (lastSide[k] != null) && lastSide[k].TryGetValue(part.data, out var before) && (before == -cur))
                {
                    tunneled = before;
                }
            }
            if (!touching && (tunneled == 0) && !sides.ContainsKey(part.data))
            {
                FlapDebugPiece(k, g, part, pc.m, remember, near ? ((hit.aMaxEff <= 0f) ? "外" : "内") : "範囲の外", hit.aMin, hit.aMaxEff);
                continue;
            }
            if (!touching && (tunneled == 0))
            {
                // 突き抜けて押している途中（前のステップで突き抜けた形）：まだ反対側にいれば押し続ける
                var s0 = sides[part.data];
                var beyond = (s0 > 0) ? (hit.aMin >= 0f) : (hit.aMaxEff <= 0f);
                if (!near || !beyond)
                {
                    FlapDebugPiece(k, g, part, pc.m, remember, "離れた", hit.aMin, hit.aMaxEff);
                    continue;
                }
            }
            // 食い込みの浅い側へ逃がす：内側へは一番内側の点＋板の厚みの分、外側へは一番外側の点まで
            var toIn = hit.aMaxEff;
            var toOut = hit.aMin;
            var whys = flapWhy[k] ??= new Dictionary<FlapPushers.MeshData, string>();
            if (tunneled != 0)
            {
                // 折れかけ（45° 以上）なら、突き抜けた向きに関わらず閉じる側
                sides[part.data] = (theta >= FlapGuideAngle) ? 1 : tunneled;
                whys[part.data] = "1 ステップで突き抜けた";
            }
            string decided;
            if (!sides.TryGetValue(part.data, out var s))
            {
                s = ComeFrom(k, part, g, theta, hit, sides, out decided);
                if (remember)
                {
                    sides[part.data] = s;
                    whys[part.data] = decided;
                }
                else
                {
                    decided += "・押した先で";
                }
            }
            else
            {
                whys.TryGetValue(part.data, out decided);
            }
            if (remember)
            {
                flapTouched.Add(part.data);
            }
            FlapDebugPiece(k, g, part, pc.m, remember, ((s > 0) ? "外から押す・" : "内から押す・") + decided, hit.aMin, hit.aMaxEff);
            if (s > 0)
            {
                if (toIn > r.pushIn)
                {
                    r.pushIn = toIn;
                    r.byIn = $"{part.renderer.name}[形{part.data.index}・{decided}]";
                    r.hitIn = hit.ToHit();
                }
            }
            else if (toOut < r.pushOut)
            {
                r.pushOut = toOut;
                r.byOut = $"{part.renderer.name}[形{part.data.index}・{decided}]";
                r.hitOut = hit.ToHit();
            }
        }
        if (remember && (sides.Count > 0))
        {
            // 離れた形は忘れる（次に当たった時に向きを決め直す）
            flapForget.Clear();
            foreach (var key in sides.Keys)
            {
                if (!flapTouched.Contains(key))
                {
                    flapForget.Add(key);
                }
            }
            foreach (var key in flapForget)
            {
                sides.Remove(key);
                flapWhy[k]?.Remove(key);
            }
        }
        if (remember)
        {
            // 今のステップの「どちら側にいたか」を次のステップのために残す
            var keep = lastSide[k] ??= new Dictionary<FlapPushers.MeshData, int>();
            keep.Clear();
            foreach (var kv in lastSideNext)
            {
                keep[kv.Key] = kv.Value;
            }
        }
        return r;
    }

    /// <summary>フラップごとに、前のステップで形が板のどちら側にいたか（＋1＝外、−1＝内、0＝食い込み）</summary>
    private readonly Dictionary<FlapPushers.MeshData, int>[] lastSide = new Dictionary<FlapPushers.MeshData, int>[PanelCount * 2];
    private readonly Dictionary<FlapPushers.MeshData, int> lastSideNext = new();

    private readonly List<FlapPushers.MeshData> flapForget = new();


    /// <summary>近くの部品の形ごとの、このステップの位置（フラップ 8 枚・先読みで何度も使うので 1 回だけ求める）</summary>
    private struct PieceCache
    {
        public bool ok;
        public Matrix4x4 m;
        public Bounds bounds;
    }

    private PieceCache[] pieceCache = new PieceCache[0];

    private void CachePieces()
    {
        if (pieceCache.Length < flapCandidates.Count)
        {
            pieceCache = new PieceCache[flapCandidates.Count * 2];
        }
        for (var i = 0; i < flapCandidates.Count; i++)
        {
            var part = flapCandidates[i];
            var ok = (part.renderer != null) && part.renderer.enabled && (part.node != null) && (part.data != null) && (part.data.t != null) && (part.data.t.Length > 0);
            pieceCache[i].ok = ok;
            if (!ok)
            {
                continue;
            }
            var m = part.node.localToWorldMatrix;
            pieceCache[i].m = m;
            pieceCache[i].bounds = WorldBounds(m, part.data.local);
        }
    }

    /// <summary>行列の大きさの倍率（一番大きい軸）</summary>
    private static float MaxScale(Matrix4x4 m) =>
        Mathf.Sqrt(Mathf.Max(m.m00 * m.m00 + m.m10 * m.m10 + m.m20 * m.m20,
            Mathf.Max(m.m01 * m.m01 + m.m11 * m.m11 + m.m21 * m.m21, m.m02 * m.m02 + m.m12 * m.m12 + m.m22 * m.m22)));


    /// <summary>節の座標の箱 → ワールドの箱（向きが変わっても中に入る大きさ）</summary>
    private static Bounds WorldBounds(Matrix4x4 m, Bounds b)
    {
        var c = m.MultiplyPoint3x4(b.center);
        var e = b.extents;
        var x = Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z;
        var y = Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z;
        var z = Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z;
        return new Bounds(c, new Vector3(x, y, z) * 2f);
    }

    /// <summary>外側へ開ける角度の下限（度。外へ回し切って面の外側に重なる手前）</summary>
    private const float FlapOpenLimit = -170f;

    /// <summary>箱の中の長さ → ワールドの長さ</summary>
    private float Scale => Mathf.Abs(transform.lossyScale.x);

    /// <summary>当たった所（ログ用。折り目からの距離・フラップからの角度の範囲）</summary>
    private struct FlapHit
    {
        public float rNear, rFar, aMin, aMax;
    }
    /// <summary>近くの部品の名前（重い時のログ用。多い時は先頭だけ）</summary>
    private string FlapCandidateNames()
    {
        var names = new List<string>();
        foreach (var p in flapCandidates)
        {
            if (p.renderer == null)
            {
                continue;
            }
            var tris = (p.data?.t != null) ? p.data.t.Length / 3 : 0;
            names.Add($"{p.renderer.name}（{tris}）");
            if (names.Count >= 8)
            {
                names.Add("…");
                break;
            }
        }
        return string.Join("、", names);
    }

    /// <summary>a が b の中に収まっているか</summary>
    private static bool Inside(Bounds a, Bounds b)
    {
        var amin = a.min;
        var amax = a.max;
        var bmin = b.min;
        var bmax = b.max;
        return (amin.x >= bmin.x) && (amin.y >= bmin.y) && (amin.z >= bmin.z) && (amax.x <= bmax.x) && (amax.y <= bmax.y) && (amax.z <= bmax.z);
    }

    /// <summary>フラップの角度の回転（上は +y が内側 +z へ、下は -y が内側 +z へ倒れる）</summary>
    private static Quaternion FlapRotation(int k, float angle) => Quaternion.AngleAxis((k % 2 == 0) ? angle : -angle, Vector3.right);

    /// <summary>フラップ 1 枚の形（折り目の枠＝面の枠を折り目へずらした物。x＝幅、上なら +y・下なら -y がフラップの向き、+z＝内側）</summary>
    private struct FlapGeom
    {
        public Matrix4x4 worldToHinge;
        public Matrix4x4 hingeToWorld;
        /// <summary>フラップの向きの符号（上 +1・下 -1）</summary>
        public float sign;
        /// <summary>フラップの幅の範囲（折り目の枠の x）</summary>
        public float x0, x1;
        /// <summary>折り目からフラップの根元・先までの距離</summary>
        public float rMin, rMax;
        /// <summary>折れる角度の上限</summary>
        public float limit;
        /// <summary>回る範囲（ワールドの箱）</summary>
        public Bounds sweep;
    }

    private bool FlapGeometry(int k, out FlapGeom g)
    {
        g = default;
        var i = k / 2;
        if ((k >= flaps.Length) || (flaps[k] == null) || (i >= panels.Length) || (panels[i] == null) || !flaps[k].gameObject.activeInHierarchy)
        {
            return false;
        }
        var top = (k % 2) == 0;
        var len = PanelLength(i);
        // 幅は板の大きさから（左右を少し詰めてある）
        var plate = flaps[k].Find("Flap");
        if (plate != null)
        {
            g.x0 = plate.localPosition.x - plate.localScale.x / 2f;
            g.x1 = plate.localPosition.x + plate.localScale.x / 2f;
        }
        else
        {
            g.x0 = 0f;
            g.x1 = len;
        }
        g.sign = top ? 1f : -1f;
        g.rMin = Mathf.Max(flapGap, thickness * 0.1f);
        g.rMax = flapGap + flapLength;
        g.hingeToWorld = panels[i].localToWorldMatrix * Matrix4x4.Translate(new Vector3(0f, top ? height : 0f, 0f));
        g.worldToHinge = g.hingeToWorld.inverse;
        g.limit = FlapLimit(k);
        // 回る範囲：幅 × 折り目のまわりの半径 rMax（内側・外側とも）
        var r = g.rMax + thickness;
        var first = true;
        for (var c = 0; c < 8; c++)
        {
            var p = g.hingeToWorld.MultiplyPoint3x4(new Vector3((c & 1) == 0 ? g.x0 : g.x1, (c & 2) == 0 ? -r : r, (c & 4) == 0 ? -r : r));
            if (first)
            {
                g.sweep = new Bounds(p, Vector3.zero);
                first = false;
            }
            else
            {
                g.sweep.Encapsulate(p);
            }
        }
        return true;
    }

    /// <summary>折れたと見る角度（度。これを越えた順で、先に折れた方が内側になる）</summary>
    private const float FlapFoldedAngle = 45f;

    /// <summary>重なった時に内側のフラップが 90° を越えて押し込まれる角度（度。板の厚みの分）</summary>
    private float FlapOverlapDeg => Mathf.Atan2(thickness, flapGap + flapLength * 0.5f) * Mathf.Rad2Deg;

    /// <summary>フラップ k の、同じ側（上・下）で隣の面のフラップ（重なる相手）</summary>
    private IEnumerable<int> FlapNeighbors(int k)
    {
        var i = k / 2;
        var s = k % 2;
        for (var d = 1; d <= 3; d += 2)
        {
            var j = ((i + d) % PanelCount) * 2 + s;
            if (j < flapAngles.Length)
            {
                yield return j;
            }
        }
    }

    /// <summary>フラップ j が k より後に折れた（k の外側に重なる）か</summary>
    private bool FlapOuterOf(int j, int k) =>
        (flapFoldStep[j] > 0) && (flapFoldStep[k] > 0) && (flapFoldStep[j] > flapFoldStep[k]);

    /// <summary>
    /// 折れる角度の上限。後から折れた外側のフラップは 90° まで。
    /// 先に折れた内側のフラップは、外側のフラップが重なると板の厚みの分だけ 90° を越えて押し込まれる
    /// </summary>
    private float FlapLimit(int k)
    {
        foreach (var j in FlapNeighbors(k))
        {
            if (FlapOuterOf(j, k))
            {
                return 90f + FlapOverlapDeg;
            }
        }
        return 90f;
    }

    /// <summary>何ステップ目に折れたか（0＝折れていない）。折れた順を見る</summary>
    private readonly int[] flapFoldStep = new int[PanelCount * 2];
    private int flapStepCount;

    /// <summary>
    /// 折れた順を覚え、外側のフラップが閉じてきたら内側のフラップを押し込む
    /// （外側が 90°−重なり分 から 90° まで閉じる間に、内側を 90° から 90°＋重なり分 まで）
    /// </summary>
    private void StackFlaps()
    {
        flapStepCount++;
        for (var k = 0; k < flaps.Length; k++)
        {
            if (flapAngles[k] >= FlapFoldedAngle)
            {
                if (flapFoldStep[k] == 0)
                {
                    flapFoldStep[k] = flapStepCount;
                }
            }
            else
            {
                flapFoldStep[k] = 0;
            }
        }
        var over = FlapOverlapDeg;
        for (var k = 0; k < flaps.Length; k++)
        {
            if (flapFoldStep[k] == 0)
            {
                continue;
            }
            var need = flapAngles[k];
            foreach (var j in FlapNeighbors(k))
            {
                if (FlapOuterOf(j, k))
                {
                    need = Mathf.Max(need, 90f + Mathf.Clamp(flapAngles[j] - (90f - over), 0f, over));
                }
            }
            if (need > flapAngles[k] + 0.01f)
            {
                flapAngles[k] = need;
                flaps[k].localRotation = FlapRotation(k, need);
            }
        }
    }

    // 三角形を切る作業領域（メインスレッドだけで使う）
    private static readonly List<Vector3> clipA = new(12);
    private static readonly List<Vector3> clipB = new(12);

    /// <summary>
    /// 部品（凸包の形 1 つ）がフラップの板に食い込んでいれば true と、その角度の幅（フラップから測る。＋＝内側）を返す
    /// </summary>
    private bool PushAngle(FlapPushers.Part part, FlapGeom g, float theta, out TriHit all, out bool near)
    {
        all = default;
        near = false;
        if (part.node == null)
        {
            return false;
        }
        return PushAngle(part.data, g.worldToHinge * part.node.localToWorldMatrix, g, theta, out all, out near);
    }

    /// <summary>
    /// 形（凸包 1 つ）を toHinge で折り目の枠に置いた時、フラップの板に食い込んでいれば true。
    /// near＝フラップの回る範囲（幅・根元〜先）にかかっているか（食い込んでいなくても all に角度の幅が入る）
    /// </summary>
    private bool PushAngle(FlapPushers.MeshData data, Matrix4x4 toHinge, FlapGeom g, float theta, out TriHit all, out bool near)
    {
        all = default;
        near = false;
        if ((data == null) || (data.t == null) || (data.t.Length == 0))
        {
            return false;
        }
        var v = data.v;
        if (hingeVerts.Length < v.Length)
        {
            hingeVerts = new Vector3[v.Length];
        }
        for (var n = 0; n < v.Length; n++)
        {
            hingeVerts[n] = toHinge.MultiplyPoint3x4(v[n]);
        }
        // 凸包 1 つの三角形の角度の幅を全部まとめて、形 1 つの角度の幅にする
        // （三角形ごとに向きを決めると、フラップをまたいだ形の表と裏が反対へ押し合い、挟まれたと見てすり抜ける）
        var t = data.t;
        var any = false;
        all = new TriHit
        {
            aMin = float.PositiveInfinity,
            aMax = float.NegativeInfinity,
            aMaxEff = float.NegativeInfinity,
            rNear = float.PositiveInfinity,
            rFar = 0f,
        };
        for (var n = 0; n + 2 < t.Length; n += 3)
        {
            if (!TriangleHit(hingeVerts[t[n]], hingeVerts[t[n + 1]], hingeVerts[t[n + 2]], g, theta, out var hit))
            {
                continue;
            }
            any = true;
            all.aMin = Mathf.Min(all.aMin, hit.aMin);
            all.aMax = Mathf.Max(all.aMax, hit.aMax);
            all.aMaxEff = Mathf.Max(all.aMaxEff, hit.aMaxEff);
            all.rNear = Mathf.Min(all.rNear, hit.rNear);
            all.rFar = Mathf.Max(all.rFar, hit.rFar);
        }
        // 板（角度 −厚み〜0）にかかっていなければ当たっていない
        near = any;
        return any && (all.aMin < 0f) && (all.aMaxEff > 0f);
    }

    private static Vector3[] hingeVerts = new Vector3[0];

    /// <summary>三角形（または形 1 つ）の角度の幅（角度はフラップから測る。＋＝内側）</summary>
    private struct TriHit
    {
        public float aMin, aMax, aMaxEff, rNear, rFar;

        public FlapHit ToHit() => new() { aMin = aMin, aMax = aMax, rNear = rNear, rFar = rFar };
    }

    /// <summary>
    /// 三角形（折り目の枠）がフラップの回る範囲にかかる角度の幅を求める。
    /// フラップの向きを 0° にした座標で、フラップの幅（x0〜x1）・フラップの前（折り目より先の半分）に切り、
    /// 根元〜先（rMin〜rMax）の範囲の角度の幅を、頂点と根元・先の円との交点から求める（角度の端はそこにしか出ない）。
    /// 板は角度 −厚み〜0 を占めるので、角度の幅がそこにかかっていれば食い込み
    /// </summary>
    private bool TriangleHit(Vector3 pa, Vector3 pb, Vector3 pc, FlapGeom g, float theta, out TriHit hit)
    {
        hit = default;
        // (x, u＝フラップの向き, v＝内側) に直し、さらにフラップの今の角度だけ戻す
        var rad = theta * Mathf.Deg2Rad;
        var cos = Mathf.Cos(rad);
        var sin = Mathf.Sin(rad);
        clipA.Clear();
        clipA.Add(ToFlap(pa, g.sign, cos, sin));
        clipA.Add(ToFlap(pb, g.sign, cos, sin));
        clipA.Add(ToFlap(pc, g.sign, cos, sin));
        var rr = g.rMax + thickness;
        if (((clipA[0].y > rr) && (clipA[1].y > rr) && (clipA[2].y > rr)) || ((clipA[0].y < 0f) && (clipA[1].y < 0f) && (clipA[2].y < 0f)) ||
            ((clipA[0].z > rr) && (clipA[1].z > rr) && (clipA[2].z > rr)) || ((clipA[0].z < -rr) && (clipA[1].z < -rr) && (clipA[2].z < -rr)))
        {
            return false;
        }
        Clip(clipA, clipB, 0, 1f, g.x0);
        Clip(clipB, clipA, 0, -1f, -g.x1);
        Clip(clipA, clipB, 1, 1f, 0f);
        var poly = clipB;
        if (poly.Count < 2)
        {
            return false;
        }
        hit.aMin = float.PositiveInfinity;
        hit.aMax = float.NegativeInfinity;
        hit.aMaxEff = float.NegativeInfinity;
        hit.rNear = float.PositiveInfinity;
        hit.rFar = 0f;
        for (var n = 0; n < poly.Count; n++)
        {
            var p = new Vector2(poly[n].y, poly[n].z);
            var q = new Vector2(poly[(n + 1) % poly.Count].y, poly[(n + 1) % poly.Count].z);
            var r = p.magnitude;
            if ((r >= g.rMin) && (r <= g.rMax))
            {
                Take(p, r, ref hit);
            }
            Cross(p, q, g.rMin, ref hit);
            Cross(p, q, g.rMax, ref hit);
        }
        if (float.IsInfinity(hit.aMin))
        {
            return false;
        }
        // 食い込みかどうかは形 1 つ分をまとめてから見る（PushAngle）
        return true;
    }

    /// <summary>折り目の枠の点を (x, u, v) にし、フラップの角度 θ だけ戻す（u＝フラップの向き、v＝内側）</summary>
    private static Vector3 ToFlap(Vector3 p, float sign, float cos, float sin)
    {
        var u = p.y * sign;
        var v = p.z;
        return new Vector3(p.x, u * cos + v * sin, -u * sin + v * cos);
    }

    /// <summary>点の角度（板の厚みの分を足した物を aMaxEff に）</summary>
    private void Take(Vector2 p, float r, ref TriHit hit)
    {
        var a = Mathf.Atan2(p.y, p.x) * Mathf.Rad2Deg;
        var eff = a + Mathf.Atan2(thickness, Mathf.Max(r, 1e-6f)) * Mathf.Rad2Deg;
        hit.aMin = Mathf.Min(hit.aMin, a);
        hit.aMax = Mathf.Max(hit.aMax, a);
        hit.aMaxEff = Mathf.Max(hit.aMaxEff, eff);
        hit.rNear = Mathf.Min(hit.rNear, r);
        hit.rFar = Mathf.Max(hit.rFar, r);
    }

    /// <summary>線分 p→q と半径 R の円の交点の角度</summary>
    private void Cross(Vector2 p, Vector2 q, float radius, ref TriHit hit)
    {
        var d = q - p;
        var aa = Vector2.Dot(d, d);
        if (aa < 1e-12f)
        {
            return;
        }
        var bb = 2f * Vector2.Dot(p, d);
        var cc = Vector2.Dot(p, p) - radius * radius;
        var disc = bb * bb - 4f * aa * cc;
        if (disc < 0f)
        {
            return;
        }
        var sq = Mathf.Sqrt(disc);
        for (var s = -1; s <= 1; s += 2)
        {
            var u = (-bb + s * sq) / (2f * aa);
            if ((u >= 0f) && (u <= 1f))
            {
                Take(p + d * u, radius, ref hit);
            }
        }
    }

    /// <summary>多角形を平面 sgn × 座標[axis] ≥ d で切る（Sutherland–Hodgman）</summary>
    private static void Clip(List<Vector3> src, List<Vector3> dst, int axis, float sgn, float d)
    {
        dst.Clear();
        var count = src.Count;
        if (count == 0)
        {
            return;
        }
        for (var n = 0; n < count; n++)
        {
            var p = src[n];
            var q = src[(n + 1) % count];
            var fp = sgn * p[axis] - d;
            var fq = sgn * q[axis] - d;
            if (fp >= 0f)
            {
                dst.Add(p);
            }
            if ((fp >= 0f) != (fq >= 0f))
            {
                var s = fp / (fp - fq);
                dst.Add(p + (q - p) * s);
            }
        }
    }

    #region デバッグ（フラップの判定を見る）
    /// <summary>
    /// フラップの判定を Scene / Game ビューに線で描く（Game ビューは上の「Gizmos」を押した時）。
    /// フラップの板＝黄、押す物の形（凸包）＝緑：外にいる、青：内にいる、赤：外から押している、紫：内から押している、灰：回る範囲の外。
    /// 再生中に箱を選んで Inspector で入れる（プールの箱は使い回すので、入れた箱はそのまま残る）。全部の箱は flapDebugAll
    /// </summary>
    [Header("フラップのデバッグ")]
    [SerializeField] public bool flapDebugDraw;

    /// <summary>
    /// フラップの判定を 1 ステップずつ CSV に書く（プロジェクトの Logs/FlapTrace_箱_日時.csv）。
    /// 形ごとに「どちら側にいたか・食い込み・どう決めたか」、フラップごとに「押す角度・次の角度」
    /// </summary>
    [SerializeField] public bool flapDebugTrace;

    /// <summary>全部の箱で描く・書く（どれかの箱の Inspector で入れる）</summary>
    [SerializeField] public bool flapDebugAll;

    private static bool flapDebugDrawAll;
    private static bool flapDebugTraceAll;

    private bool FlapDrawOn => flapDebugDraw || flapDebugDrawAll;
    private bool FlapTraceOn => flapDebugTrace || flapDebugTraceAll;

    private System.IO.StreamWriter flapTrace;

    /// <summary>全部の箱の切り替え（flapDebugAll を入れた箱の設定を全部の箱に使う）</summary>
    private void FlapDebugSync()
    {
        if (flapDebugAll)
        {
            flapDebugDrawAll = flapDebugDraw;
            flapDebugTraceAll = flapDebugTrace;
            flapPauseAll = flapPauseOnTrouble;
        }
    }

    /// <summary>フラップの板（今の角度）を描く・フラップ 1 枚の結果を書く</summary>
    private void FlapDebugFlap(int k, FlapGeom g, float theta, FlapPushResult p, float next, int state)
    {
        if (FlapDrawOn)
        {
            var rad = theta * Mathf.Deg2Rad;
            var cos = Mathf.Cos(rad);
            var sin = Mathf.Sin(rad);
            // 板の 4 隅（フラップの向き u'＝根元〜先、内向き v'＝0（内の面）と −厚み（外の面））
            Vector3 P(float x, float fu, float fv)
            {
                var u = fu * cos - fv * sin;
                var v = fu * sin + fv * cos;
                return g.hingeToWorld.MultiplyPoint3x4(new Vector3(x, u * g.sign, v));
            }
            foreach (var fv in new[] { 0f, -thickness })
            {
                var a = P(g.x0, g.rMin, fv);
                var b = P(g.x1, g.rMin, fv);
                var c = P(g.x1, g.rMax, fv);
                var e = P(g.x0, g.rMax, fv);
                FlapSeg(a, b, Color.yellow);
                FlapSeg(b, c, Color.yellow);
                FlapSeg(c, e, Color.yellow);
                FlapSeg(e, a, Color.yellow);
            }
            // 内向き（＋）の印：板の真ん中から内側へ短い線
            var mid = P((g.x0 + g.x1) * 0.5f, (g.rMin + g.rMax) * 0.5f, 0f);
            var inward = P((g.x0 + g.x1) * 0.5f, (g.rMin + g.rMax) * 0.5f, (g.rMax - g.rMin) * 0.2f);
            FlapSeg(mid, inward, Color.yellow);
        }
        var pushed = (p.pushIn > 0.01f) || (p.pushOut < -0.01f);
        if (pushed)
        {
            FlapRecord($"{flapFoldCalls},{FlapName(k)},フラップ,{theta:0.##},{next:0.##},{StateName(state)},押す角度 内{p.pushIn:0.##} 外{p.pushOut:0.##},{Csv(p.byIn)},{Csv(p.byOut)},,");
        }
        // 押されているのに動けない（挟まれた・押した先で止められた）ステップが続いたら、めり込んでいるとみなして知らせる
        // （折り切った・開き切った所で止まっているのは除く）
        var atEnd = (next >= g.limit - FlapDoneTolerance) || (next <= FlapOpenLimit + FlapDoneTolerance);
        var stuck = pushed && !atEnd && ((state == 4) || (Mathf.Abs(next - theta) < 0.01f));
        flapStuck[k] = stuck ? flapStuck[k] + 1 : 0;
        if (flapStuck[k] == FlapStuckSteps)
        {
            FlapTrouble(k, theta, p);
        }
        // 内側へ押されて折れ始めたのに、途中（10〜80°）のまま押す物が離れて 50 ステップ経った＝折れ切らなかった
        if (state == 1 || state == 2 || state == 5)
        {
            flapPushedInAt[k] = flapFoldCalls;
        }
        else if (pushed)
        {
            flapPushedInAt[k] = 0;
        }
        if ((flapPushedInAt[k] > 0) && (flapFoldCalls - flapPushedInAt[k] == FlapHalfSteps) && (theta > 10f) && (theta < 80f)
            && FlapCanDump($"折れ切らない_{FlapName(k)}"))
        {
            var path = FlapDump($"FlapHalf_{FlapName(k)}");
            flapDebugDraw = true;
            Debug.LogWarning($"[CardboardBox] {name}（ID {GetInstanceID()}）の {FlapName(k)}フラップが折れ切らないまま、押す物が離れました（{theta:0}°）。直前の判定：{path}　この箱の判定の線を描き始めました");
            if (flapPauseOnTrouble || flapPauseAll)
            {
                Debug.Break();
            }
        }
    }

    /// <summary>何ステップ動けなかったら知らせるか</summary>
    private const int FlapStuckSteps = 30;
    private readonly int[] flapStuck = new int[PanelCount * 2];
    /// <summary>内側へ押された最後のステップ（0＝無い）と、そこから何ステップ押されなければ「折れ切らない」とするか</summary>
    private readonly int[] flapPushedInAt = new int[PanelCount * 2];
    private const int FlapHalfSteps = 50;

    /// <summary>知らせた回数（記録のファイルが増えすぎないように、種類・フラップごとに 3 回、全部で 60 回まで）</summary>
    private static readonly Dictionary<string, int> flapDumpCounts = new();
    private static int flapDumpTotal;

    private static bool FlapCanDump(string key)
    {
        flapDumpCounts.TryGetValue(key, out var n);
        if ((n >= 3) || (flapDumpTotal >= 60))
        {
            return false;
        }
        flapDumpCounts[key] = n + 1;
        flapDumpTotal++;
        return true;
    }

    /// <summary>
    /// めり込み（押されているのに動けない）を知らせる：直前の判定（最近の数千行）をファイルに書き、この箱の線を描き始める。
    /// flapPauseOnTrouble なら、そこで再生を一時停止する（エディタ）
    /// </summary>
    private void FlapTrouble(int k, float theta, FlapPushResult p)
    {
        if (!FlapCanDump($"動けない_{FlapName(k)}"))
        {
            return;
        }
        var path = FlapDump($"FlapTrouble_{FlapName(k)}");
        flapDebugDraw = true;
        Debug.LogWarning($"[CardboardBox] {name}（ID {GetInstanceID()}）の {FlapName(k)}フラップが {FlapStuckSteps} ステップ押されたまま動けません（{theta:0}°。外から：{p.byIn ?? "なし"}、内から：{p.byOut ?? "なし"}）。めり込んでいるかもしれません。直前の判定：{path}　この箱の判定の線を描き始めました（Scene ビュー／Game ビューの Gizmos）");
        if (flapPauseOnTrouble || flapPauseAll)
        {
            Debug.Break();
        }
    }

    /// <summary>下内フラップ（W 面の下）が外へ大きく開いたとみなす角度（度）と、1 ステップで外へ動いた角度（度）</summary>
    private const float FlapOpenWatchAngle = -20f;
    private const float FlapOpenWatchJump = 20f;

    /// <summary>
    /// 下内フラップ（W1・W2 の下）が外へ大きく開いた時（−20° を越えて開いた・1 ステップで外へ 20° 以上動いた）に、
    /// 直前の判定を Logs/FlapOpen_…csv に書いて知らせる（全部の箱で 20 回まで）。flapPauseOnTrouble なら一時停止
    /// </summary>
    private void FlapWatchOpen(int k, float theta, float next, FlapPushResult p)
    {
        var panel = PanelNames[k / 2];
        if ((k % 2 == 0) || !panel.StartsWith("W"))
        {
            return;
        }
        var crossed = (theta > FlapOpenWatchAngle) && (next <= FlapOpenWatchAngle);
        var jumped = (theta - next) >= FlapOpenWatchJump;
        if ((!crossed && !jumped) || !FlapCanDump($"開いた_{FlapName(k)}"))
        {
            return;
        }
        var path = FlapDump($"FlapOpen_{FlapName(k)}");
        flapDebugDraw = true;
        Debug.LogWarning($"[CardboardBox] {name}（ID {GetInstanceID()}）の {FlapName(k)}フラップが外へ大きく開きました（{theta:0.#}° → {next:0.#}°。外へ押した物：{p.byOut ?? "なし"}、内へ押した物：{p.byIn ?? "なし"}）。直前の判定：{path}　この箱の判定の線を描き始めました");
        if (flapPauseOnTrouble || flapPauseAll)
        {
            Debug.Break();
        }
    }

    /// <summary>最近の判定の記録をファイルに書く（書いたパス）</summary>
    private string FlapDump(string kind)
    {
        try
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, $"{kind}_{name}_{GetInstanceID()}_{System.DateTime.Now:yyyyMMdd_HHmmss}.csv");
            using var w = new System.IO.StreamWriter(path, false, new System.Text.UTF8Encoding(true));
            w.WriteLine(FlapTraceHeader);
            var start = (flapRingCount < flapRing.Length) ? 0 : flapRingPos;
            for (var i = 0; i < flapRingCount; i++)
            {
                w.WriteLine(flapRing[(start + i) % flapRing.Length]);
            }
            return path;
        }
        catch (System.Exception e)
        {
            return $"（書けませんでした：{e.Message}）";
        }
    }

    /// <summary>
    /// 入れると、この箱の最近の判定（数千行・数秒分）をすぐファイルに書く（書いたら外れる）。
    /// めり込みを見た時に一時停止して、箱を選んで入れる
    /// </summary>
    [SerializeField] public bool flapDumpNow;

    private void OnValidate()
    {
        if (!flapDumpNow || !Application.isPlaying)
        {
            flapDumpNow = false;
            return;
        }
        flapDumpNow = false;
        flapDebugDraw = true;
        Debug.Log($"[CardboardBox] {name}（ID {GetInstanceID()}）の最近のフラップの判定を書きました：{FlapDump("FlapDump")}（この箱の判定の線も描き始めました）");
    }

    /// <summary>めり込みを見つけたら再生を一時停止する（エディタ）</summary>
    [SerializeField] public bool flapPauseOnTrouble;
    private static bool flapPauseAll;

    /// <summary>判定の記録の、最近の数千行（いつも残す。めり込みを見つけた時にファイルに書く）</summary>
    private readonly string[] flapRing = new string[4000];
    private int flapRingPos;
    private int flapRingCount;

    private const string FlapTraceHeader = "ステップ,フラップ,種類,角度,次の角度,状態・決め方,押す角度,ユニット／内へ押す物,部品[形]／外へ押す物,フラップからの角度 最小,最大＋厚み";

    private void FlapRecord(string line)
    {
        flapRing[flapRingPos] = line;
        flapRingPos = (flapRingPos + 1) % flapRing.Length;
        if (flapRingCount < flapRing.Length)
        {
            flapRingCount++;
        }
        if (FlapTraceOn)
        {
            FlapTraceLine(line);
        }
    }

    /// <summary>形 1 つの判定を描く・書く（remember＝今の角度で見た時だけ）</summary>
    private void FlapDebugPiece(int k, FlapGeom g, FlapPushers.Part part, Matrix4x4 m, bool remember, string state, float aMin, float aMaxEff)
    {
        if (!remember)
        {
            return;
        }
        if (FlapDrawOn)
        {
            var color = state.StartsWith("外から") ? Color.red
                : state.StartsWith("内から") ? new Color(0.7f, 0f, 1f)
                : state.StartsWith("外") ? Color.green
                : state.StartsWith("内") ? Color.blue
                : Color.gray;
            var v = part.data.v;
            var t = part.data.t;
            for (var n = 0; n + 2 < t.Length; n += 3)
            {
                var a = m.MultiplyPoint3x4(v[t[n]]);
                var b = m.MultiplyPoint3x4(v[t[n + 1]]);
                var c = m.MultiplyPoint3x4(v[t[n + 2]]);
                FlapSeg(a, b, color);
                FlapSeg(b, c, color);
                FlapSeg(c, a, color);
            }
        }
        // 記録は板の近くの形だけ（球で離れていると分かった形・範囲の外の形は、CSV を書いている時だけ）
        var close = (state != "範囲の外") && (state != "外（球）") && (state != "内（球）");
        if (close || (FlapTraceOn && (state != "範囲の外")))
        {
            FlapRecord($"{flapFoldCalls},{FlapName(k)},形,{flapAngles[k]:0.##},,{Csv(state)},,{Csv(part.unit)},{Csv(part.renderer.name)}[形{part.data.index}],{aMin:0.##},{aMaxEff:0.##}");
        }
    }

    /// <summary>描く線（最後に判定したステップの分。止めている間も描き続ける）</summary>
    private readonly List<(Vector3 a, Vector3 b, Color c)> flapSegs = new();
    private readonly List<(Vector3 a, Vector3 b, Color c)> flapSegsNext = new();
    private int flapSegsCall = -1;

    private void FlapSeg(Vector3 a, Vector3 b, Color c)
    {
        if (flapSegsCall != flapFoldCalls)
        {
            // 新しいステップ：前のステップの線と入れ替える
            flapSegsCall = flapFoldCalls;
            flapSegs.Clear();
            flapSegs.AddRange(flapSegsNext);
            flapSegsNext.Clear();
        }
        flapSegsNext.Add((a, b, c));
    }

    private void OnDrawGizmos()
    {
        if (!FlapDrawOn)
        {
            return;
        }
        // 描き終わったステップの線（今のステップの途中なら、その前のステップの線）
        var segs = (flapSegsCall == flapFoldCalls) && (flapSegsNext.Count > 0) ? flapSegsNext : flapSegs;
        foreach (var (a, b, c) in segs)
        {
            Gizmos.color = c;
            Gizmos.DrawLine(a, b);
        }
    }

    private string FlapName(int k) => $"{PanelNames[k / 2]}{((k % 2 == 0) ? "上" : "下")}";

    private static string StateName(int state) => state switch
    {
        1 => "内側へ押す",
        2 => "折り終わり",
        3 => "外側へ押す",
        4 => "挟まれた",
        5 => "挟まれた・閉じる側を優先",
        _ => "",
    };

    private static string Csv(string s) => string.IsNullOrEmpty(s) ? "" : "\"" + s.Replace("\"", "\"\"") + "\"";

    private void FlapTraceLine(string line)
    {
        if (flapTrace == null)
        {
            try
            {
                var dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs");
                System.IO.Directory.CreateDirectory(dir);
                var path = System.IO.Path.Combine(dir, $"FlapTrace_{name}_{GetInstanceID()}_{System.DateTime.Now:yyyyMMdd_HHmmss}.csv");
                flapTrace = new System.IO.StreamWriter(path, false, new System.Text.UTF8Encoding(true));
                flapTrace.WriteLine(FlapTraceHeader);
                Debug.Log($"[CardboardBox] {name} のフラップの判定を書いています：{path}");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[CardboardBox] フラップの判定の記録を作れませんでした：{e.Message}");
                flapDebugTrace = false;
                flapDebugTraceAll = false;
                return;
            }
        }
        flapTrace.WriteLine(line);
    }

    private void FlapTraceFlush()
    {
        if ((flapTrace != null) && !FlapTraceOn)
        {
            CloseFlapTrace();
            return;
        }
        flapTrace?.Flush();
    }

    /// <summary>記録を閉じる（箱が消える・止めた時）</summary>
    private void CloseFlapTrace()
    {
        if (flapTrace == null)
        {
            return;
        }
        try
        {
            flapTrace.Dispose();
        }
        catch (System.Exception)
        {
            // 閉じられなくても続ける
        }
        flapTrace = null;
    }
    #endregion
}

/// <summary>
/// フラップを押す物の形。段ボールで選んだ「フラップを折るユニット」の下のメッシュ（ワーク・段ボール・文字は除く）から、
/// 干渉チェックと同じ作り方（PartShapeBuilder）で部品ごとの凸包を作る。曲がった部品は何個かの凸包に分ける。
/// 凸包の三角形は少ないので、メッシュの三角形を全部見るより軽い。
/// 読めないメッシュ（Read/Write が無効）は外形の箱になる（干渉チェックと同じ）ので、ログに名前を出す。
/// 一覧は揃うまで数秒おきに作り直す（ユニットは読み込みの後から出てくる。揃った後は作り直さない）。作った形は部品（メッシュ）ごとに残して使い回す
/// </summary>
internal static class FlapPushers
{
    /// <summary>凸包 1 つ</summary>
    public struct Part
    {
        /// <summary>部品の表示（近いかを見るのに使う）</summary>
        public MeshRenderer renderer;
        /// <summary>形の座標の元（部品のメッシュの節）</summary>
        public Transform node;
        public MeshData data;
        /// <summary>ユニットの名前（ログ用）</summary>
        public string unit;
    }

    /// <summary>形（node の座標の頂点・三角形）</summary>
    public class MeshData
    {
        public Vector3[] v;
        public int[] t;
        /// <summary>node の座標での形の範囲（フラップの回る範囲から外れた形を先に除く）</summary>
        public Bounds local;
        /// <summary>形の元の節（同じ部品の形か見る）と、部品の中の番号（1 から。ログ用）</summary>
        public Transform node;
        public int index;
    }

    /// <summary>フラップを折るユニットの組 1 つ分の部品（段ボールの種類ごと。同じ組なら使い回す）</summary>
    private class PartSet
    {
        public readonly List<Part> parts = new();
        public float builtAt = float.NegativeInfinity;
        /// <summary>ユニットが全部見つかり、隠れた部品も無かった（もう作り直さない）</summary>
        public bool complete;
        public int lastCount = -1;
        public int lastHidden = -1;
        /// <summary>最後に知らせた中身（変わった時だけログを出す）</summary>
        public string logged;
    }

    private static readonly Dictionary<string, PartSet> sets = new();
    /// <summary>部品の一覧を作り直す間隔（秒。ユニットは読み込みの後から出てくる）</summary>
    private const float RebuildSeconds = 5f;

    /// <summary>部品（メッシュの節）ごとの形（作り直さない）</summary>
    private static readonly Dictionary<MeshFilter, List<MeshData>> shapes = new();
    /// <summary>読めないメッシュ（外形の箱になった物）</summary>
    private static readonly HashSet<MeshFilter> unreadable = new();

    private static readonly KMX.Interference.PartShapeBuilder builder = new()
    {
        // ねじなどの小さい部品は除く。曲がった部品は細かめに分ける
        MinSize = 0.01f,
        MaxPieces = 8,
        SplitGain = 0.9f,
        MinPieceSize = 0.01f,
    };

    /// <summary>フラップを折るユニット（units）の部品のうち、ワールドの箱に近い物</summary>
    public static void Near(List<string> units, Bounds area, List<Part> result)
    {
        result.Clear();
        if ((units == null) || (units.Count == 0))
        {
            return;
        }
        var key = string.Join("\n", units);
        if (!sets.TryGetValue(key, out var set))
        {
            set = new PartSet();
            sets[key] = set;
        }
        // 作り直すのは、まだ揃っていない時（ユニットが見つからない・隠れていて形を作れなかった部品がある）だけ
        // （部品を全部たどるので数 ms 掛かる。揃った後も数秒おきに作り直すと、その度に重くなった）
        if (!set.complete && ((Time.realtimeSinceStartup - set.builtAt) > RebuildSeconds))
        {
            Build(set, units);
        }
        foreach (var p in set.parts)
        {
            if ((p.renderer == null) || !p.renderer.enabled || !p.renderer.gameObject.activeInHierarchy)
            {
                continue;
            }
            if (p.renderer.bounds.Intersects(area))
            {
                result.Add(p);
            }
        }
    }

    /// <summary>
    /// 押す物の一覧を作る：KMXTool のワークモデル（段ボール）で選んだ「フラップを折るユニット」の下のメッシュの形
    /// </summary>
    private static void Build(PartSet set, List<string> names)
    {
        set.builtAt = Time.realtimeSinceStartup;
        set.parts.Clear();
        hiddenSeen = 0;
        var seen = new HashSet<MeshFilter>();
        var found = new List<string>();
        var boxes = new List<string>();
        foreach (var unit in GlobalScript.unitSettings)
        {
            if ((unit == null) || !names.Contains(unit.name))
            {
                continue;
            }
            var count = set.parts.Count;
            Collect(set.parts, unit.unitObject, seen, boxes, unit.name);
            if ((unit.moveObject != null) && (unit.moveObject != unit.unitObject))
            {
                Collect(set.parts, unit.moveObject, seen, boxes, unit.name);
            }
            found.Add($"{unit.name}（{set.parts.Count - count}）");
        }
        var missing = names.Where(n => !GlobalScript.unitSettings.Exists(u => (u != null) && (u.name == n))).ToList();
        // 隠れた部品が残っていても、前に作った時と同じ中身なら揃ったとみなす（ずっと隠れている部品で作り直し続けないように）
        var same = (set.parts.Count == set.lastCount) && (hiddenSeen == set.lastHidden);
        set.complete = (missing.Count == 0) && (found.Count > 0) && ((hiddenSeen == 0) || same);
        set.lastCount = set.parts.Count;
        set.lastHidden = hiddenSeen;
        var summary = string.Join("、", found) + ((missing.Count > 0) ? $"　見つからない：{string.Join("、", missing)}" : "")
            + ((boxes.Count > 0) ? $"　読めないメッシュ（外形の箱で代わり）：{string.Join("、", boxes.Take(10))}{((boxes.Count > 10) ? " …" : "")}" : "");
        if (summary == set.logged)
        {
            return;
        }
        set.logged = summary;
        Debug.Log($"[CardboardBox] フラップを折るユニット：{summary}（括弧は形の数）");
    }

    /// <summary>root の下のメッシュの形を押す物に足す</summary>
    private static void Collect(List<Part> parts, GameObject root, HashSet<MeshFilter> seen, List<string> boxes, string unit)
    {
        if (root == null)
        {
            return;
        }
        foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            if ((mf.sharedMesh == null) || !seen.Add(mf))
            {
                continue;
            }
            var mr = mf.GetComponent<MeshRenderer>();
            if ((mr == null) || (mf.GetComponent<TMPro.TMP_Text>() != null))
            {
                continue;
            }
            // ワーク（生成した物）と段ボールは押す物にしない
            if ((mf.GetComponentInParent<CardboardBoxScript>(true) != null) || (mf.GetComponentInParent<ObjectScript>(true) != null))
            {
                continue;
            }
            foreach (var d in ShapesOf(mf))
            {
                parts.Add(new Part { renderer = mr, node = mf.transform, data = d, unit = unit });
            }
            if (unreadable.Contains(mf))
            {
                boxes.Add(mf.name);
            }
        }
    }

    /// <summary>部品 1 つの形（凸包。曲がった部品は何個か）。初めての時に作る</summary>
    /// <summary>一覧を作った時に、隠れていて形を作れなかった部品の数</summary>
    private static int hiddenSeen;

    private static List<MeshData> ShapesOf(MeshFilter mf)
    {
        if (shapes.TryGetValue(mf, out var list))
        {
            return list;
        }
        list = new List<MeshData>();
        if (!mf.gameObject.activeInHierarchy || !mf.TryGetComponent<MeshRenderer>(out var mr) || !mr.enabled)
        {
            // 隠れている部品は形を作れない（作り直せるように残さない）
            hiddenSeen++;
            return list;
        }
        if (!mf.sharedMesh.isReadable)
        {
            unreadable.Add(mf);
        }
        // この節だけ（子の節は別の部品として集める）
        var stop = new HashSet<Transform>();
        foreach (Transform c in mf.transform)
        {
            stop.Add(c);
        }
        var items = new List<KMX.Interference.PartShapeBuilder.Item>();
        builder.Collect(mf.transform, stop, mf, items);
        foreach (var (_, shape) in builder.Build(items))
        {
            if ((shape.Verts == null) || (shape.Verts.Length < 3))
            {
                continue;
            }
            var tris = shape.Tris;
            if ((tris == null) || (tris.Length < 3))
            {
                // 平たくて凸包が作れなかった：点を扇に結ぶ（平たい板）
                tris = Fan(shape.Verts);
            }
            var b = new Bounds(shape.Verts[0], Vector3.zero);
            foreach (var p in shape.Verts)
            {
                b.Encapsulate(p);
            }
            list.Add(new MeshData { v = shape.Verts, t = tris, local = b, node = mf.transform, index = list.Count + 1 });
        }
        shapes[mf] = list;
        return list;
    }

    /// <summary>平たい点の並びを、中心のまわりの角度の順に扇の三角形にする</summary>
    private static int[] Fan(Vector3[] pts)
    {
        var c = Vector3.zero;
        foreach (var p in pts)
        {
            c += p;
        }
        c /= pts.Length;
        // 面の向き（一番離れた 2 点から）
        var a = (pts[0] - c).normalized;
        var normal = Vector3.zero;
        foreach (var p in pts)
        {
            var n = Vector3.Cross(a, p - c);
            if (n.sqrMagnitude > normal.sqrMagnitude)
            {
                normal = n;
            }
        }
        if (normal.sqrMagnitude < 1e-12f)
        {
            return new int[0];
        }
        normal.Normalize();
        var b = Vector3.Cross(normal, a);
        var order = Enumerable.Range(0, pts.Length).OrderBy(i => Mathf.Atan2(Vector3.Dot(pts[i] - c, b), Vector3.Dot(pts[i] - c, a))).ToArray();
        var tris = new List<int>();
        for (var i = 1; i + 1 < order.Length; i++)
        {
            tris.Add(order[0]);
            tris.Add(order[i]);
            tris.Add(order[i + 1]);
        }
        return tris.ToArray();
    }
}