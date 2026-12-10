using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

    /// <summary>重い時のログ用（このステップ）：近くの部品を拾い直した時間（ms）と見た部品の数、三角形まで調べた形の数と三角形の数</summary>
    private double flapMsNear;
    private int flapScanned;
    private int flapTriPieces;
    private int flapTriCount;
    private double flapMsCache, flapMsPush, flapMsAhead, flapMsLog, flapMsKeep;
    private int flapLogs;

    private static long FlapNow() => System.Diagnostics.Stopwatch.GetTimestamp();
    private static double FlapMs(long from) => (System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>重い時のログ用：このステップの内訳</summary>
    private string FlapCostDetail()
    {
        var active = 0;
        for (var k = 0; k < flapActive.Length; k++)
        {
            if (flapActive[k])
            {
                active++;
            }
        }
        var scan = (flapScanned > 0) ? $"近くの部品の拾い直し {flapMsNear:0.0} ms（部品 {flapScanned} 個を見た）" : "拾い直しなし";
        return $"{scan}、位置 {flapMsCache:0.0} ms、判定 {flapMsPush:0.0} ms、押した先 {flapMsAhead:0.0} ms、ログ {flapLogs} 件 {flapMsLog:0.0} ms、前の位置 {flapMsKeep:0.0} ms、まだ折れるフラップ {active} 枚、三角形まで調べた形 {flapTriPieces} 個（三角形 {flapTriCount}）";
    }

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
                flapSides[k]?.Clear();
                flapWhy[k]?.Clear();
                lastSide[k]?.Clear();
                flapFoldStep[k] = 0;
            }
            if (flaps[k] != null)
            {
                flaps[k].localRotation = Quaternion.identity;
            }
        }
    }

    /// <summary>このステップのフラップの形（1 ステップに 1 回だけ求める）と、まだ折れるか（折り切ったフラップは調べない）</summary>
    private readonly FlapGeom[] flapGeoms = new FlapGeom[PanelCount * 2];
    private readonly bool[] flapGeomOk = new bool[PanelCount * 2];
    private readonly bool[] flapActive = new bool[PanelCount * 2];

    /// <summary>機械の部品に押されたフラップを折る（物理ステップごと）</summary>
    private void FoldFlaps()
    {
        flapFoldCalls++;
        flapMsNear = 0;
        flapScanned = 0;
        flapTriPieces = 0;
        flapTriCount = 0;
        flapMsCache = 0;
        flapMsPush = 0;
        flapMsAhead = 0;
        flapMsLog = 0;
        flapMsKeep = 0;
        flapLogs = 0;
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
        // まだ折れるフラップの、回る範囲（ワールドの箱）をまとめて、近くの部品だけを候補にする。
        // 折り切ったフラップは調べない（折ったフラップを開く機械は無い。折った後もガイド・保持がずっと当たったまま運ぶので、
        // 調べ続けると三角形まで見る形が多く、一番重かった）
        var any = false;
        var all = new Bounds();
        for (var k = 0; k < flaps.Length; k++)
        {
            flapGeomOk[k] = FlapGeometry(k, out flapGeoms[k]);
            flapActive[k] = flapGeomOk[k] && (flapAngles[k] < flapGeoms[k].limit - FlapDoneTolerance);
            if (!flapActive[k])
            {
                if (flapGeomOk[k])
                {
                    // 折り切った：覚えていた向きは忘れる（内側のフラップの上限が増えて、また調べる時は決め直す）
                    flapSides[k]?.Clear();
                    flapWhy[k]?.Clear();
                    lastSide[k]?.Clear();
                }
                continue;
            }
            if (!any)
            {
                all = flapGeoms[k].sweep;
                any = true;
            }
            else
            {
                all.Encapsulate(flapGeoms[k].sweep);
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
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            FlapPushers.Near(flapUnits, flapScanArea, flapCandidates);
            flapMsNear = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            flapScanned = FlapPushers.LastScanned;
        }
        if (flapCandidates.Count == 0)
        {
            return;
        }
        var tc = FlapNow();
        CachePieces();
        flapMsCache = FlapMs(tc);
        for (var k = 0; k < flaps.Length; k++)
        {
            if (!flapActive[k])
            {
                continue;
            }
            var g = flapGeoms[k];
            var theta = flapAngles[k];
            FlapDebugFlap(g, theta);
            var tp = FlapNow();
            var p = FlapPush(k, g, theta, true);
            flapMsPush += FlapMs(tp);
            if ((p.pushIn <= 0.01f) && (p.pushOut >= -0.01f))
            {
                continue;
            }
            var side = (k % 2 == 0) ? "上" : "下";
            float next;
            int state;
            if ((p.pushIn > 0.01f) && (p.pushOut < -0.01f))
            {
                // 両側から食い込んでいる（挟まれている）：動かさない
                // （真ん中へ寄せると、深く食い込んだ側へ毎ステップ少しずつずれて開いていった）
                next = theta;
                state = 4;
            }
            else
            {
                var inward = p.pushIn > 0.01f;
                next = theta + (inward ? p.pushIn : p.pushOut);
                // 逃がした先で反対側の部品に食い込むなら挟まれている（行ったり来たりしないよう、両方の真ん中に置く）
                var tq = FlapNow();
                var q = FlapPush(k, g, Mathf.Clamp(next, FlapOpenLimit, g.limit), false, inward ? -1 : 1);
                flapMsAhead += FlapMs(tq);
                if (inward && (q.pushOut < -0.01f))
                {
                    next = Mathf.Max(theta, next + q.pushOut * 0.5f);
                    p.partOut = q.partOut;
                    p.whyOut = q.whyOut;
                    p.hitOut = q.hitOut;
                    state = 4;
                }
                else if (!inward && (q.pushIn > 0.01f))
                {
                    next = Mathf.Min(theta, next + q.pushIn * 0.5f);
                    p.partIn = q.partIn;
                    p.whyIn = q.whyIn;
                    p.hitIn = q.hitIn;
                    state = 4;
                }
                else
                {
                    state = inward ? ((next >= g.limit - FlapDoneTolerance) ? 2 : 1) : 3;
                }
            }
            next = Mathf.Clamp(next, FlapOpenLimit, g.limit);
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
            // ログ：向きが変わった時・折り終わった時だけ（どこに当たったと見たかも出す。部品の名前はここでだけ作る）
            // （flapLogged は折り終わったフラップを飛ばすのにも使うので、ログを出さない時も更新する）
            if (state != flapLogged[k])
            {
                flapLogged[k] = state;
                if (!isLog)
                {
                    continue;
                }
                var tl = FlapNow();
                flapLogs++;
                if (state == 4)
                {
                    Debug.Log($"[CardboardBox] {name} の {PanelNames[k / 2]} {side}フラップが {FlapBy(p.partIn, p.whyIn)}（外から）と {FlapBy(p.partOut, p.whyOut)}（内から）に挟まれました（{theta:0}° → {next:0}°。外から：折り目から {p.hitIn.rNear * Scale * 1000f:0}〜{p.hitIn.rFar * Scale * 1000f:0} mm、内から：折り目から {p.hitOut.rNear * Scale * 1000f:0}〜{p.hitOut.rFar * Scale * 1000f:0} mm）");
                }
                else
                {
                    var inward = state != 3;
                    var hit = inward ? p.hitIn : p.hitOut;
                    var verb = (state == 2) ? "内側へ折りました" : (inward ? "内側へ押しました" : "外側へ押しました");
                    var by = inward ? FlapBy(p.partIn, p.whyIn) : FlapBy(p.partOut, p.whyOut);
                    Debug.Log($"[CardboardBox] {name} の {PanelNames[k / 2]} {side}フラップを {by} が{verb}（{theta:0}° → {next:0}°。当たった所：折り目から {hit.rNear * Scale * 1000f:0}〜{hit.rFar * Scale * 1000f:0} mm、フラップから {hit.aMin:0.#}〜{hit.aMax:0.#}°（＋＝内側））");
                }
                flapMsLog += FlapMs(tl);
            }
        }
        StackFlaps();
        var tk = FlapNow();
        KeepFlapPrev();
        flapMsKeep = FlapMs(tk);
    }

    /// <summary>挟まれている時、これより小さい角度の差では動かさない（度）</summary>
    private const float FlapClampDeadband = 0.5f;

    /// <summary>ある角度のフラップに食い込んだ部品から、内側へ逃がす角度（＋）・外側へ逃がす角度（－）</summary>
    private struct FlapPushResult
    {
        public float pushIn, pushOut;
        /// <summary>押した形と、向きをどう決めたか（ログ用。名前の文字列はログを出す時だけ作る）</summary>
        public FlapPushers.Part partIn, partOut;
        public string whyIn, whyOut;
        public FlapHit hitIn, hitOut;
    }

    /// <summary>押した形の名前（ログ用）</summary>
    private static string FlapBy(FlapPushers.Part part, string why) =>
        (part.renderer == null) ? "なし" : $"{part.renderer.name}[形{part.data.index}・{why}]";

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
        if (SameNodeSide(lastSideNext, part, out var sameSide) || SameNodeSide(lastSide[k], part, out sameSide))
        {
            why = "同じ部品の別の形の側";
            return sameSide;
        }
        why = "浅い側";
        return (now.aMaxEff <= -now.aMin) ? 1 : -1;
    }

    /// <summary>同じ部品の別の形が板の片側にいれば、その側（＋1＝外、−1＝内）</summary>
    private static bool SameNodeSide(Dictionary<FlapPushers.MeshData, int> near, FlapPushers.Part part, out int side)
    {
        side = 0;
        if (near == null)
        {
            return false;
        }
        foreach (var kv in near)
        {
            if ((kv.Value != 0) && (kv.Key.node == part.node) && (kv.Key != part.data))
            {
                side = kv.Value;
                return true;
            }
        }
        return false;
    }

    /// <summary>これ以上折れたフラップに先・横から入ってきた形は、閉じる側へ押す（度）</summary>
    private const float FlapGuideAngle = 45f;

    /// <summary>形ごとに、向きをどう決めたか（ログ用）</summary>
    private readonly Dictionary<FlapPushers.MeshData, string>[] flapWhy = new Dictionary<FlapPushers.MeshData, string>[PanelCount * 2];

    /// <summary>次のステップのために、今の部品の位置とフラップの枠を覚える（このステップで求めた物を使う）</summary>
    private void KeepFlapPrev()
    {
        flapPrevCall = flapFoldCalls;
        flapPrevNode.Clear();
        for (var i = 0; i < flapCandidates.Count; i++)
        {
            if (pieceCache[i].ok)
            {
                flapPrevNode[flapCandidates[i].node] = pieceCache[i].m;
            }
        }
        for (var k = 0; k < flaps.Length; k++)
        {
            flapPrevValid[k] = flapGeomOk[k];
            if (flapPrevValid[k])
            {
                flapPrevHinge[k] = flapGeoms[k].worldToHinge;
                flapPrevAngle[k] = flapAngles[k];
            }
        }
    }

    /// <summary>
    /// 角度 theta のフラップに食い込んだ部品ごとに、内側・外側へ逃がす角度を集める（theta からの差）。
    /// remember＝今の角度で見る時（当たった向きを覚え、離れた形は忘れる）
    /// </summary>
    private FlapPushResult FlapPush(int k, FlapGeom g, float theta, bool remember, int want = 0)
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
        if (remember)
        {
            flapNearPieces.Clear();
        }
        // 押した先で見直す時（remember でない時）は、今の角度で見た時に回る範囲にかかっていた形だけを見る
        var count = remember ? flapCandidates.Count : flapNearPieces.Count;
        for (var i = 0; i < count; i++)
        {
            var pi = remember ? i : flapNearPieces[i];
            var pc = pieceCache[pi];
            var part = flapCandidates[pi];
            if (!pc.ok)
            {
                continue;
            }
            if (want != 0)
            {
                // 押した先で見直す時は、反対向きに押す形だけを見る（今押している形・閉じる側と決まる形は、もう一度見ても同じ向き）
                var known = sides.TryGetValue(part.data, out var ks);
                if ((known && (ks == -want)) || (!known && (want < 0) && (theta >= FlapGuideAngle)))
                {
                    continue;
                }
            }
            var toHinge = g.worldToHinge * pc.m;
            // 先に形を囲む球で大まかに見る：板から十分離れていれば、三角形を調べずに「どちら側にいるか」だけ出す
            var c = toHinge.MultiplyPoint3x4(part.data.local.center);
            // 折り目の枠は箱の大きさの倍率も含むので、半径は toHinge の倍率で測る
            var cr = part.data.local.extents.magnitude * MaxScale(toHinge);
            if (remember)
            {
                // 角度によらない範囲（回る範囲の箱・幅・折り目からの距離）に入っていない形は、押した先でも見ない
                if (!pc.bounds.Intersects(g.sweep)
                    || (c.x + cr < g.x0) || (c.x - cr > g.x1)
                    || (new Vector2(c.y, c.z).magnitude - cr > g.rMax + thickness))
                {
                    continue;
                }
                flapNearPieces.Add(pi);
            }
            var u = c.y * g.sign;
            var fu = u * cos + c.z * sin;
            var fv = -u * sin + c.z * cos;
            if (fu + cr < 0f)
            {
                // 折り目より後ろ（フラップの無い側）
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
                    FlapDebugPiece(part, pc.m, remember, (quick > 0) ? FlapColorOutside : FlapColorInside);
                    continue;
                }
            }
            // 次に形の頂点で見る：凸包は頂点が全部板の片側にあれば板に食い込まない（細長いガイド・レールは囲む球が大きく、
            // 板から離れていても球が板にかかって三角形まで調べていた）。頂点は三角形の判定でも使うので、ここで折り目の枠へ移す
            var hv = part.data.v;
            if (hingeVerts.Length < hv.Length)
            {
                hingeVerts = new Vector3[hv.Length];
            }
            float xMin = float.PositiveInfinity, xMax = float.NegativeInfinity, fuMax = float.NegativeInfinity;
            float fvMin = float.PositiveInfinity, fvMax = float.NegativeInfinity;
            for (var n = 0; n < hv.Length; n++)
            {
                var p = toHinge.MultiplyPoint3x4(hv[n]);
                hingeVerts[n] = p;
                var pu = p.y * g.sign;
                var pfu = pu * cos + p.z * sin;
                var pfv = -pu * sin + p.z * cos;
                xMin = Mathf.Min(xMin, p.x);
                xMax = Mathf.Max(xMax, p.x);
                fuMax = Mathf.Max(fuMax, pfu);
                fvMin = Mathf.Min(fvMin, pfv);
                fvMax = Mathf.Max(fvMax, pfv);
            }
            if ((xMax < g.x0) || (xMin > g.x1) || (fuMax < 0f))
            {
                // フラップの幅の外・折り目より後ろ（三角形で見ても回る範囲にかからない）
                continue;
            }
            var exact = (fvMin > 0f) ? -1 : ((fvMax < -thickness) ? 1 : 0);
            if ((exact != 0) && !sides.ContainsKey(part.data))
            {
                // 板の片側にいる：前のステップと反対側でなければ、当たっていない（球で見た時と同じ扱い）
                var flipped = remember && (flapPrevCall == flapFoldCalls - 1) && (lastSide[k] != null) && lastSide[k].TryGetValue(part.data, out var was2) && (was2 == -exact);
                if (!flipped)
                {
                    if (remember)
                    {
                        lastSideNext[part.data] = exact;
                    }
                    FlapDebugPiece(part, pc.m, remember, (exact > 0) ? FlapColorOutside : FlapColorInside);
                    continue;
                }
            }
            flapTriPieces++;
            flapTriCount += part.data.t.Length / 3;
            var touching = PushAngle(part.data, toHinge, g, theta, out var hit, out var near, true);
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
                if (near)
                {
                    FlapDebugPiece(part, pc.m, remember, (hit.aMaxEff <= 0f) ? FlapColorOutside : FlapColorInside);
                }
                continue;
            }
            if (!touching && (tunneled == 0))
            {
                // 突き抜けて押している途中（前のステップで突き抜けた形）：まだ反対側にいれば押し続ける
                var s0 = sides[part.data];
                var beyond = (s0 > 0) ? (hit.aMin >= 0f) : (hit.aMaxEff <= 0f);
                if (!near || !beyond)
                {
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
            }
            else
            {
                whys.TryGetValue(part.data, out decided);
            }
            if (remember)
            {
                flapTouched.Add(part.data);
            }
            FlapDebugPiece(part, pc.m, remember, (s > 0) ? FlapColorPushIn : FlapColorPushOut);
            if (s > 0)
            {
                if (toIn > r.pushIn)
                {
                    r.pushIn = toIn;
                    r.partIn = part;
                    r.whyIn = decided;
                    r.hitIn = hit.ToHit();
                }
            }
            else if (toOut < r.pushOut)
            {
                r.pushOut = toOut;
                r.partOut = part;
                r.whyOut = decided;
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

    /// <summary>今の角度で見た時に、フラップの回る範囲にかかっていた形（候補の番号。押した先で見直す時はこれだけ見る）</summary>
    private readonly List<int> flapNearPieces = new();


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

    /// <summary>フラップの板（名前で探すのは重いので、フラップごとに 1 回だけ探して覚える）</summary>
    private readonly Transform[] flapPlates = new Transform[PanelCount * 2];
    private readonly Transform[] flapPlateOwners = new Transform[PanelCount * 2];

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
        if (flapPlateOwners[k] != flaps[k])
        {
            flapPlateOwners[k] = flaps[k];
            flapPlates[k] = flaps[k].Find("Flap");
        }
        var plate = flapPlates[k];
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

    /// <summary>フラップ k の、同じ側（上・下）で隣の面のフラップ（重なる相手。n＝0・1。無ければ −1）</summary>
    private int FlapNeighbor(int k, int n)
    {
        var j = ((k / 2 + ((n == 0) ? 1 : 3)) % PanelCount) * 2 + (k % 2);
        return (j < flapAngles.Length) ? j : -1;
    }

    /// <summary>フラップ j が k より後に折れた（k の外側に重なる）か</summary>
    private bool FlapOuterOf(int j, int k) =>
        (j >= 0) && (flapFoldStep[j] > 0) && (flapFoldStep[k] > 0) && (flapFoldStep[j] > flapFoldStep[k]);

    /// <summary>
    /// 折れる角度の上限。後から折れた外側のフラップは 90° まで。
    /// 先に折れた内側のフラップは、外側のフラップが重なると板の厚みの分だけ 90° を越えて押し込まれる
    /// </summary>
    private float FlapLimit(int k)
    {
        return (FlapOuterOf(FlapNeighbor(k, 0), k) || FlapOuterOf(FlapNeighbor(k, 1), k)) ? 90f + FlapOverlapDeg : 90f;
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
            for (var n = 0; n < 2; n++)
            {
                var j = FlapNeighbor(k, n);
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
    private static readonly Vector3[] clipA = new Vector3[12];
    private static readonly Vector3[] clipB = new Vector3[12];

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
    private bool PushAngle(FlapPushers.MeshData data, Matrix4x4 toHinge, FlapGeom g, float theta, out TriHit all, out bool near, bool transformed = false)
    {
        all = default;
        near = false;
        if ((data == null) || (data.t == null) || (data.t.Length == 0))
        {
            return false;
        }
        var v = data.v;
        if (!transformed)
        {
            // transformed＝呼ぶ側でもう hingeVerts に折り目の枠の頂点を入れてある
            if (hingeVerts.Length < v.Length)
            {
                hingeVerts = new Vector3[v.Length];
            }
            for (var n = 0; n < v.Length; n++)
            {
                hingeVerts[n] = toHinge.MultiplyPoint3x4(v[n]);
            }
        }
        // 頂点をフラップの今の向きの座標 (x, u＝フラップの向き, v＝内側) へ（三角形ごとではなく頂点ごとに 1 回）
        var rad = theta * Mathf.Deg2Rad;
        var cos = Mathf.Cos(rad);
        var sin = Mathf.Sin(rad);
        if (flapVerts.Length < v.Length)
        {
            flapVerts = new Vector3[v.Length];
        }
        for (var n = 0; n < v.Length; n++)
        {
            flapVerts[n] = ToFlap(hingeVerts[n], g.sign, cos, sin);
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
            if (!TriangleHit(flapVerts[t[n]], flapVerts[t[n + 1]], flapVerts[t[n + 2]], g, out var hit))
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
    private static Vector3[] flapVerts = new Vector3[0];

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
    private bool TriangleHit(Vector3 pa, Vector3 pb, Vector3 pc, FlapGeom g, out TriHit hit)
    {
        // pa〜pc はもうフラップの今の向きの座標 (x, u, v)
        hit = default;
        var rr = g.rMax + thickness;
        if (((pa.y > rr) && (pb.y > rr) && (pc.y > rr)) || ((pa.y < 0f) && (pb.y < 0f) && (pc.y < 0f)) ||
            ((pa.z > rr) && (pb.z > rr) && (pc.z > rr)) || ((pa.z < -rr) && (pb.z < -rr) && (pc.z < -rr)) ||
            ((pa.x < g.x0) && (pb.x < g.x0) && (pc.x < g.x0)) || ((pa.x > g.x1) && (pb.x > g.x1) && (pc.x > g.x1)))
        {
            return false;
        }
        // 3 頂点とも根元の円の内側なら、三角形も円の内側（円は凸）：根元〜先の範囲にかからない
        var r2 = g.rMin * g.rMin;
        if ((pa.y * pa.y + pa.z * pa.z < r2) && (pb.y * pb.y + pb.z * pb.z < r2) && (pc.y * pc.y + pc.z * pc.z < r2))
        {
            return false;
        }
        clipA[0] = pa;
        clipA[1] = pb;
        clipA[2] = pc;
        var count = 3;
        count = Clip(clipA, count, clipB, 0, 1f, g.x0);
        count = Clip(clipB, count, clipA, 0, -1f, -g.x1);
        count = Clip(clipA, count, clipB, 1, 1f, 0f);
        var poly = clipB;
        if (count < 2)
        {
            return false;
        }
        hit.aMin = float.PositiveInfinity;
        hit.aMax = float.NegativeInfinity;
        hit.aMaxEff = float.NegativeInfinity;
        hit.rNear = float.PositiveInfinity;
        hit.rFar = 0f;
        for (var n = 0; n < count; n++)
        {
            var p = new Vector2(poly[n].y, poly[n].z);
            var m = (n + 1 == count) ? 0 : n + 1;
            var q = new Vector2(poly[m].y, poly[m].z);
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
    private static int Clip(Vector3[] src, int count, Vector3[] dst, int axis, float sgn, float d)
    {
        var o = 0;
        for (var n = 0; n < count; n++)
        {
            var p = src[n];
            var q = src[(n + 1 == count) ? 0 : n + 1];
            var fp = sgn * ((axis == 0) ? p.x : p.y) - d;
            var fq = sgn * ((axis == 0) ? q.x : q.y) - d;
            if (fp >= 0f)
            {
                dst[o++] = p;
            }
            if ((fp >= 0f) != (fq >= 0f))
            {
                var s = fp / (fp - fq);
                dst[o++] = p + (q - p) * s;
            }
        }
        return o;
    }

    #region デバッグ（フラップの判定を見る）
    /// <summary>
    /// フラップの判定を Scene / Game ビューに線で描く（Game ビューは上の「Gizmos」を押した時）。
    /// フラップの板＝黄、押す物の形（凸包）＝緑：外にいる、青：内にいる、赤：外から押している、紫：内から押している。
    /// 再生中に箱を選んで Inspector で入れる（プールの箱は使い回すので、入れた箱はそのまま残る）。全部の箱は flapDebugAll
    /// </summary>
    [Header("フラップのデバッグ")]
    [SerializeField] public bool flapDebugDraw;

    /// <summary>全部の箱で描く（どれかの箱の Inspector で入れる）</summary>
    [SerializeField] public bool flapDebugAll;

    private static bool flapDebugDrawAll;

    private bool FlapDrawOn => flapDebugDraw || flapDebugDrawAll;

    /// <summary>全部の箱の切り替え（flapDebugAll を入れた箱の設定を全部の箱に使う）</summary>
    private void FlapDebugSync()
    {
        if (flapDebugAll)
        {
            flapDebugDrawAll = flapDebugDraw;
        }
    }

    private static readonly Color FlapColorOutside = Color.green;
    private static readonly Color FlapColorInside = Color.blue;
    private static readonly Color FlapColorPushIn = Color.red;
    private static readonly Color FlapColorPushOut = new(0.7f, 0f, 1f);

    /// <summary>フラップの板（今の角度）を描く</summary>
    private void FlapDebugFlap(FlapGeom g, float theta)
    {
        if (!FlapDrawOn)
        {
            return;
        }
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
        for (var side = 0; side < 2; side++)
        {
            var fv = (side == 0) ? 0f : -thickness;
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

    /// <summary>形 1 つを描く（remember＝今の角度で見た時だけ）</summary>
    private void FlapDebugPiece(FlapPushers.Part part, Matrix4x4 m, bool remember, Color color)
    {
        if (!remember || !FlapDrawOn)
        {
            return;
        }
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
        /// <summary>部品（表示）ごとの形の並び（parts の start から count 個）。近いかは部品ごとに 1 回だけ見る</summary>
        public readonly List<(MeshRenderer r, int start, int count)> groups = new();
        public float builtAt = float.NegativeInfinity;
        /// <summary>ユニットが全部見つかり、隠れた部品も無かった（もう作り直さない）</summary>
        public bool complete;
        public int lastCount = -1;
        public int lastHidden = -1;
        public int lastMissing = -1;
        /// <summary>見つからないユニットがあるが、続けて 2 回作っても中身が同じ（ユニット名の誤りなど。これ以上待っても揃わない）</summary>
        public bool settled;
        /// <summary>最後に知らせた中身（変わった時だけログを出す）</summary>
        public string logged;
        /// <summary>フラップを折るユニットの名前</summary>
        public List<string> names = new();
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
    /// <summary>最後に Near で見た部品（表示）の数（重い時のログ用）</summary>
    public static int LastScanned;

    public static void Near(List<string> units, Bounds area, List<Part> result)
    {
        result.Clear();
        if ((units == null) || (units.Count == 0))
        {
            return;
        }
        var set = Prepare(units);
        LastScanned = set.groups.Count;
        // 部品（表示）ごとに 1 回だけ見る（曲がった部品は形が何個かあり、形ごとに見ると同じ部品の箱を何度も取っていた）
        foreach (var (r, start, n) in set.groups)
        {
            if ((r == null) || !r.enabled || !r.gameObject.activeInHierarchy || !r.bounds.Intersects(area))
            {
                continue;
            }
            for (var i = start; i < start + n; i++)
            {
                result.Add(set.parts[i]);
            }
        }
    }

    /// <summary>
    /// フラップを折るユニットの部品の形が揃ったか（段ボールを生成してよいか）。
    /// 揃っていなければ作り直しを進め、理由を返す。ユニット名の誤りなどで、待っても揃わないと分かった時は true（理由は入れる）
    /// </summary>
    public static bool IsReady(List<string> units, out string reason)
    {
        reason = "";
        if ((units == null) || (units.Count == 0))
        {
            return true;
        }
        var set = Prepare(units);
        reason = set.logged ?? "";
        return set.complete || set.settled;
    }

    /// <summary>ユニットの組の部品の一覧（無ければ作る。部品が消えていれば作り直しを始める）</summary>
    private static PartSet Prepare(List<string> units)
    {
        var key = string.Join("\n", units);
        if (!sets.TryGetValue(key, out var set))
        {
            set = new PartSet { names = new List<string>(units) };
            sets[key] = set;
        }
        // 覚えた部品が消えていたら（F5 で読み直して部品が作り直された）、すぐ作り直す。
        // （一覧は static で F5 をまたいで残り、揃った後は作り直さないため、消えた前の部品を見続けてフラップが折れなくなっていた）
        if (!jobs.ContainsKey(set) && set.groups.Exists(g => g.r == null))
        {
            PurgeDestroyed();
            set.complete = false;
            set.settled = false;
            set.lastCount = -1;
            set.builtAt = float.NegativeInfinity;
            if (CardboardBoxScript.isLog) Debug.Log("[CardboardBox] フラップを折るユニットの部品が作り直されたので、一覧を作り直します");
        }
        StartIfNeeded(set);
        return set;
    }

    /// <summary>
    /// 作り直しを始める。まだ揃っていない時（ユニットが見つからない・隠れていて形を作れなかった部品がある）だけ、5 秒あけて
    /// （揃った後も数秒おきに作り直すと、その度に重くなった）
    /// </summary>
    private static void StartIfNeeded(PartSet set)
    {
        if (GlobalScript.isLoading || jobs.ContainsKey(set) || set.complete || ((Time.realtimeSinceStartup - set.builtAt) <= RebuildSeconds))
        {
            return;
        }
        StartBuild(set);
    }

    /// <summary>
    /// 消えた部品の形を捨てる（F5 で部品が作り直された時。消えた部品を鍵にした形が残り続けないように）
    /// </summary>
    private static void PurgeDestroyed()
    {
        foreach (var mf in shapes.Keys.Where(d => d == null).ToList())
        {
            shapes.Remove(mf);
        }
        unreadable.RemoveWhere(d => d == null);
    }

    #region 形づくり（数フレームに分け、重い所は別スレッド）
    /// <summary>
    /// 作っている途中の一覧（ユニットの組ごと）。
    /// 以前は部品の形を 1 フレームの中で全部作っていたため、その間 KMX が固まって見えた
    /// </summary>
    private class Job
    {
        public PartSet set;
        /// <summary>集める部品（表示・ユニットの名前つき）</summary>
        public readonly List<(MeshFilter mf, MeshRenderer mr, Transform node, string unit)> targets = new();
        /// <summary>targets のどこまで見たか（メインスレッドで数フレームに分けて進める）</summary>
        public int collected;
        /// <summary>まだ形の無い部品と、その形の元（別スレッドで形にする）</summary>
        public readonly List<(MeshFilter mf, Transform node, List<KMX.Interference.PartShapeBuilder.Item> items)> pending = new();
        public Task<List<List<MeshData>>> task;
        /// <summary>別スレッドで形にし終えた数（Interlocked）</summary>
        public int built;
        /// <summary>隠れていて形を作れなかった部品の数</summary>
        public int hidden;
        public readonly List<string> missing = new();
        public readonly List<string> foundUnits = new();
    }

    private static readonly Dictionary<PartSet, Job> jobs = new();

    /// <summary>1 フレームに部品を集める時間(ms)</summary>
    private const double CollectBudgetMs = 6.0;

    /// <summary>作っている途中か（進み具合の窓を出す）</summary>
    public static bool IsBuilding => jobs.Count > 0;

    /// <summary>進み具合（0〜1）と、何個中何個か</summary>
    public static float BuildProgress(out int done, out int total)
    {
        done = 0;
        total = 0;
        var weighted = 0f;
        foreach (var job in jobs.Values)
        {
            // 集めるのを 3 割、形にするのを 7 割と見る（形にする方が重い）
            var t = job.targets.Count;
            var c = Mathf.Min(job.collected, t);
            var p = job.pending.Count;
            var b = Mathf.Min(Volatile.Read(ref job.built), p);
            var collectPart = (t > 0) ? (float)c / t : 1f;
            var buildPart = (job.task == null) ? 0f : ((p > 0) ? (float)b / p : 1f);
            weighted += 0.3f * collectPart + 0.7f * buildPart;
            done += c + b;
            total += t + p;
        }
        return (jobs.Count > 0) ? weighted / jobs.Count : 1f;
    }

    /// <summary>
    /// 毎フレーム進める（FlapShapeProgress の Update から）。
    /// 読み込みが始まったら途中の物を捨て、読み込みが終わったら段ボールのテンプレートの組を作り始める
    /// </summary>
    public static void Tick()
    {
        if (GlobalScript.isLoading || !GlobalScript.isLoaded)
        {
            if (jobs.Count > 0)
            {
                // 部品が作り直されるので途中の物は捨てる（別スレッドの計算は終われば捨てられる）
                foreach (var job in jobs.Values)
                {
                    job.set.builtAt = float.NegativeInfinity;
                }
                jobs.Clear();
            }
            wasLoaded = false;
            return;
        }
        if (!wasLoaded)
        {
            // 読み込みが終わった：段ボールを生成する前に、フラップを折るユニットの部品の形を作り始める
            wasLoaded = true;
            foreach (var box in Object.FindObjectsByType<CardboardBoxScript>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if ((box.flapUnits != null) && (box.flapUnits.Count > 0))
                {
                    Prepare(box.flapUnits);
                }
            }
        }
        foreach (var set in sets.Values)
        {
            StartIfNeeded(set);
        }
        foreach (var job in jobs.Values.ToList())
        {
            Step(job);
        }
    }

    private static bool wasLoaded;

    /// <summary>
    /// 押す物の一覧を作り始める：KMXTool のワークモデル（段ボール）で選んだ「フラップを折るユニット」の下のメッシュ
    /// </summary>
    private static void StartBuild(PartSet set)
    {
        set.builtAt = Time.realtimeSinceStartup;
        var job = new Job { set = set };
        var seen = new HashSet<MeshFilter>();
        foreach (var unit in GlobalScript.unitSettings)
        {
            if ((unit == null) || !set.names.Contains(unit.name))
            {
                continue;
            }
            Gather(job, unit.unitObject, seen, unit.name);
            if ((unit.moveObject != null) && (unit.moveObject != unit.unitObject))
            {
                Gather(job, unit.moveObject, seen, unit.name);
            }
            if (!job.foundUnits.Contains(unit.name))
            {
                job.foundUnits.Add(unit.name);
            }
        }
        job.missing.AddRange(set.names.Where(n => !GlobalScript.unitSettings.Exists(u => (u != null) && (u.name == n))));
        jobs[set] = job;
    }

    /// <summary>root の下のメッシュを、集める部品に足す</summary>
    private static void Gather(Job job, GameObject root, HashSet<MeshFilter> seen, string unit)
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
            job.targets.Add((mf, mr, mf.transform, unit));
        }
    }

    /// <summary>1 フレーム分進める（集める → 別スレッドで形にする → 一覧にする）</summary>
    private static void Step(Job job)
    {
        if (job.task == null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while ((job.collected < job.targets.Count) && (sw.Elapsed.TotalMilliseconds < CollectBudgetMs))
            {
                var (mf, mr, node, _) = job.targets[job.collected++];
                if ((mf == null) || (mr == null) || shapes.ContainsKey(mf))
                {
                    continue;
                }
                if (!mf.gameObject.activeInHierarchy || !mr.enabled)
                {
                    // 隠れている部品は形を作れない（作り直せるように残さない）
                    job.hidden++;
                    continue;
                }
                if (!mf.sharedMesh.isReadable)
                {
                    unreadable.Add(mf);
                }
                // この節だけ（子の節は別の部品として集める）
                var stop = new HashSet<Transform>();
                foreach (Transform c in node)
                {
                    stop.Add(c);
                }
                var items = new List<KMX.Interference.PartShapeBuilder.Item>();
                builder.Collect(node, stop, mf, items);
                job.pending.Add((mf, node, items));
            }
            if (job.collected < job.targets.Count)
            {
                return;
            }
            // 凹んだ部品を分けて凸包にするのは重いので別スレッドで（PartShapeBuilder.Build は別スレッドで呼んでよい）
            var pend = job.pending.ToList();
            job.task = Task.Run(() =>
            {
                var result = new List<List<MeshData>>();
                foreach (var (_, node, items) in pend)
                {
                    result.Add(MakeShapes(node, items));
                    Interlocked.Increment(ref job.built);
                }
                return result;
            });
            return;
        }
        if (!job.task.IsCompleted)
        {
            return;
        }
        jobs.Remove(job.set);
        if (job.task.IsFaulted)
        {
            Debug.LogWarning($"[CardboardBox] フラップを折るユニットの部品の形を作れませんでした（5 秒後にやり直します）：{job.task.Exception?.GetBaseException().Message}");
            return;
        }
        var made = job.task.Result;
        for (var i = 0; (i < made.Count) && (i < job.pending.Count); i++)
        {
            if (job.pending[i].mf != null)
            {
                shapes[job.pending[i].mf] = made[i];
            }
        }
        Finish(job);
    }

    /// <summary>部品 1 つの形（凸包。曲がった部品は何個か）を作る（別スレッド）</summary>
    private static List<MeshData> MakeShapes(Transform node, List<KMX.Interference.PartShapeBuilder.Item> items)
    {
        var list = new List<MeshData>();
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
            list.Add(new MeshData { v = shape.Verts, t = tris, local = b, node = node, index = list.Count + 1 });
        }
        return list;
    }

    /// <summary>作った形から押す物の一覧を作り直す（メインスレッド）</summary>
    private static void Finish(Job job)
    {
        var set = job.set;
        set.parts.Clear();
        var counts = new Dictionary<string, int>();
        var boxes = new List<string>();
        foreach (var (mf, mr, node, unit) in job.targets)
        {
            if ((mf == null) || (mr == null) || !shapes.TryGetValue(mf, out var list))
            {
                continue;
            }
            foreach (var d in list)
            {
                set.parts.Add(new Part { renderer = mr, node = node, data = d, unit = unit });
            }
            counts[unit] = (counts.TryGetValue(unit, out var n) ? n : 0) + list.Count;
            if (unreadable.Contains(mf))
            {
                boxes.Add(mf.name);
            }
        }
        var found = job.foundUnits.Select(u => $"{u}（{(counts.TryGetValue(u, out var n) ? n : 0)}）").ToList();
        var missing = job.missing;
        // 隠れた部品が残っていても、前に作った時と同じ中身なら揃ったとみなす（ずっと隠れている部品で作り直し続けないように）
        var same = (set.parts.Count == set.lastCount) && (job.hidden == set.lastHidden);
        set.complete = (missing.Count == 0) && (found.Count > 0) && ((job.hidden == 0) || same);
        set.settled = !set.complete && same && (missing.Count == set.lastMissing);
        set.lastCount = set.parts.Count;
        set.lastHidden = job.hidden;
        set.lastMissing = missing.Count;
        // 続けて並んだ同じ部品（表示）の形をまとめる（部品ごとに形を続けて足している）
        set.groups.Clear();
        for (var i = 0; i < set.parts.Count; i++)
        {
            var r = set.parts[i].renderer;
            var last = set.groups.Count - 1;
            if ((last >= 0) && (set.groups[last].r == r))
            {
                set.groups[last] = (r, set.groups[last].start, set.groups[last].count + 1);
            }
            else
            {
                set.groups.Add((r, i, 1));
            }
        }
        var summary = string.Join("、", found) + ((missing.Count > 0) ? $"　見つからない：{string.Join("、", missing)}" : "")
            + ((boxes.Count > 0) ? $"　読めないメッシュ（外形の箱で代わり）：{string.Join("、", boxes.Take(10))}{((boxes.Count > 10) ? " …" : "")}" : "");
        if (summary == set.logged)
        {
            return;
        }
        set.logged = summary;
        if (CardboardBoxScript.isLog) Debug.Log($"[CardboardBox] フラップを折るユニット：{summary}（括弧は形の数）");
    }
    #endregion 形づくり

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