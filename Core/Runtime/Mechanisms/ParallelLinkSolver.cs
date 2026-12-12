using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Mathf = Kmx.Core.Math3D.KMath;
using Quaternion = Kmx.Core.Math3D.Quat;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.Core.Mechanisms
{
    /// <summary>
    /// 並行リンク機構の部品の位置・姿勢を読み書きする所（エンジンの側が作る。Unity は Transform、Godot は Node3D）。
    /// スロット：−1＝主軸の root（Pos だけ。回転中心の指定があればピボット）、0＝アーム1、1＝アーム2（単のプレート）、2＝リンク1、3＝アーム3、4＝プレート、5＝リンク2（それぞれ root＝回転中心の指定があればピボット、無ければモデル）。
    /// 点：アーム・主軸のモデルに付けた点（ParallelLinkSolver.Pt）。モデルが動けば一緒に動く。
    /// 点・向きはすべて同じ 1 つの座標（Unity ではワールド）。ローカル＝root の親の座標
    /// </summary>
    public interface IParallelLinkRig
    {
        bool HasModel(int slot);
        Vector3 Pos(int slot);
        Quaternion Rot(int slot);
        Quaternion LocalRot(int slot);
        /// <summary>ローカルのオイラー角（度。エンジンが覚えている表し方。従来の動かし方が読む）</summary>
        Vector3 LocalEuler(int slot);
        void SetPos(int slot, Vector3 p);
        void SetRot(int slot, Quaternion q);
        void SetLocalRot(int slot, Quaternion q);
        void SetLocalEuler(int slot, Vector3 e);
        /// <summary>点の位置（ParallelLinkSolver.Pt の番号）</summary>
        Vector3 Point(int pt);
        /// <summary>主軸のモデルのローカルの姿勢（動かす量はここに入る）</summary>
        Quaternion MainLocalRot { get; set; }
        /// <summary>主軸の root（回転中心の指定があればピボット）のローカルの姿勢・オイラー角（従来の動かし方が読む）</summary>
        Quaternion MainRootLocalRot { get; set; }
        Vector3 MainRootLocalEuler { get; }
        /// <summary>主軸の軸（mainDir を今の主軸のモデルの向きでワールドに直して長さ 1）</summary>
        Vector3 MainAxisWorld { get; }
        /// <summary>主軸の軸（mainDir）を、スロットの root のローカルの向きに直して長さ 1 にした物（回す軸）</summary>
        Vector3 MainAxisIn(int slot);
        /// <summary>試しの前に、部品の姿勢を取っておく／戻す</summary>
        void SavePoses();
        void RestorePoses();
    }

    /// <summary>
    /// 並行リンク機構の解き方（エンジンに依らない所。2026-12-12 Unity の ExMechParallelLinkInfo から、動きを変えずに移した）。
    /// 単：主軸が回ると、主軸に付いた点（Point0）にアーム1の回転中心が付いて動き、アーム2 は、アーム2の回転面の中で
    ///   「アーム2の中心・半径 linkR の円」と「アーム1の回転中心・半径＝ロッドの面の中の長さの円」の交点（連結点）に向く（四節リンク）。
    ///   アーム1 は、主軸の軸のまわりに、初めの「回転中心→リンク1」から今の向きへ回す。
    /// ダブル：さらにプレートを、プレートの回転面の中で、プレートの中心・半径＝リンク2までの面の中の長さの円と、
    ///   アーム3の回転中心・半径＝ロッド3の面の中の長さの円の交点に向ける。アーム3 はアーム1 と同じ回し方。
    /// 組み方（2 つの交点のどちら）は、読み込みの時に作る角度ごとの表（0.5° 刻み・±180°。前回の解に近い方で進んで作る）に近い方。
    /// リンク1 がアーム1の回転中心の真上・真下にある形は、従来の動かし方（アーム1・3は平行移動、アーム2・プレートは主軸と同じ角度）。
    /// 今のまま（2026-12-12 田中さん「物理的にまわらないので、いったん今のままで大丈夫」）：表は一直線の所の組み方の選び方が float の誤差で決まり、
    ///   7603 シート吸引L では 31° でプレートが 0.3〜0.5° ふらつき、−150° より先（物理的に回らない範囲）で反対の組み方に入る。
    /// 診断（可動範囲の試し・軸の候補の試し）は、揺動機構の解き方（LinkSim。面の中で解き AngleBranch で選ぶ）と並べて見る。動きは変えない
    /// </summary>
    public sealed class ParallelLinkSolver
    {
        /// <summary>点の番号（Unity の pntObj0・pntObj2_0 など）</summary>
        public static class Pt
        {
            /// <summary>主軸のモデルに付いた、アーム1の回転中心の初めの位置</summary>
            public const int P0 = 0;
            /// <summary>アーム1 に付いた、リンク1 の初めの位置</summary>
            public const int P2_0 = 1;
            /// <summary>アーム2 に付いた、リンク1 の初めの位置</summary>
            public const int P2_1 = 2;
            /// <summary>アーム2 に付いた、アーム3の回転中心の初めの位置</summary>
            public const int P3 = 3;
            /// <summary>アーム1 に付いた、プレートの回転中心の初めの位置</summary>
            public const int P4 = 4;
            /// <summary>アーム3 に付いた、リンク2 の初めの位置</summary>
            public const int P5_3 = 5;
            /// <summary>プレートに付いた、リンク2 の初めの位置</summary>
            public const int P5_4 = 6;
        }

        /// <summary>面の中の点（Unity の Vector2 と同じ計算）</summary>
        public struct V2
        {
            public float x, y;
            public V2(float x, float y)
            {
                this.x = x;
                this.y = y;
            }
            public float magnitude => (float)Math.Sqrt((x * x) + (y * y));
            public static V2 operator +(V2 a, V2 b) => new V2(a.x + b.x, a.y + b.y);
            public static V2 operator -(V2 a, V2 b) => new V2(a.x - b.x, a.y - b.y);
            public static V2 operator *(V2 a, float d) => new V2(a.x * d, a.y * d);
            public static V2 operator /(V2 a, float d) => new V2(a.x / d, a.y / d);
            public static float Distance(V2 a, V2 b)
            {
                var dx = a.x - b.x;
                var dy = a.y - b.y;
                return (float)Math.Sqrt((dx * dx) + (dy * dy));
            }
            public static V2 Lerp(V2 a, V2 b, float t)
            {
                t = Mathf.Clamp01(t);
                return new V2(a.x + ((b.x - a.x) * t), a.y + ((b.y - a.y) * t));
            }
            public static V2 zero => new V2(0f, 0f);
        }

        /// <summary>1 回に解いて進む主軸の角度（度）。表が無い時だけ使う（前回の解に近い組み方で進むので、大きく動いた時に刻む）</summary>
        public const float StepDeg = 2f;

        /// <summary>角度ごとの解の表の刻み（度）と、片側の数（±180°）</summary>
        public const float TableStep = 0.5f;
        public const int TableHalf = 360;

        /// <summary>診断の刻み（度）・範囲が取れない時の範囲（±度）・跳びとみなす 1 刻みの角度（度）</summary>
        public const float DiagStep = 1f;
        public const float DiagFallbackRange = 90f;
        public const float DiagJumpAngle = 10f;

        public readonly bool isDouble;
        public readonly Vector3 mainDir;
        public readonly int slotCount;

        public Quaternion initMainRot;
        public Quaternion initRotA1;
        public Quaternion initRotA4;
        public Vector3 linkN, linkU, linkV;
        public float linkR;
        public V2 lastJ2;
        public V2 initJ2;
        public Quaternion lastSolvedMainRot;
        public bool hasLastSolved;
        public float rodLenInPlane;
        public Quaternion initWorldRotA1;
        public bool linkSolverReady;
        public Vector3 initDir1, initDir3;
        public Quaternion initRot1, initRot3;
        public bool legacyMotion;
        public V2[] tableJ;
        public float[] tablePlate;
        public bool hasTable;
        public float lastPlateAngle;
        public float refPlateAngle;
        /// <summary>各スロットの回す軸（root のローカル）と、初めのローカルのオイラー角</summary>
        public readonly List<Vector3> dirs = new();
        public readonly List<Vector3> offsets = new();
        /// <summary>今の計算で解けたか（交点が無い時 false）</summary>
        public bool solveOk = true;

        /// <summary>1 行のログに出す、回る軸と可動範囲の試しの結果（診断が入れる）</summary>
        public string diagAxisText = "（未診断）";
        public string diagRangeText = "可動範囲の試しなし";

        private readonly IParallelLinkRig rig;

        public ParallelLinkSolver(IParallelLinkRig rig, bool isDouble, Vector3 mainDir, int slotCount)
        {
            this.rig = rig;
            this.isDouble = isDouble;
            this.mainDir = mainDir;
            this.slotCount = slotCount;
        }

        /// <summary>方式の名前（1 行のログ・書き出し用）</summary>
        public string MethodName => legacyMotion ? "従来の動かし方" : (linkSolverReady ? "四節リンク" : "主軸と同じ角度");

        /// <summary>
        /// 初めの姿勢から、解く準備をする（点はエンジンの側で作ってから呼ぶ）。最後に角度ごとの表を作る。
        /// 返す値は、方式の細かい行
        /// </summary>
        public string Initialize()
        {
            initMainRot = rig.MainLocalRot;
            lastSolvedMainRot = initMainRot;
            hasLastSolved = true;
            initRotA1 = rig.LocalRot(1);
            if (isDouble && rig.HasModel(4))
            {
                initRotA4 = rig.LocalRot(4);
            }

            // アーム1の向きの基準（回転中心→リンク1の初めの向き）
            if (rig.HasModel(2))
            {
                initDir1 = rig.Pos(2) - rig.Pos(0);
                initRot1 = rig.Rot(0);
            }
            if (isDouble && rig.HasModel(5))
            {
                initDir3 = rig.Pos(5) - rig.Pos(3);
                initRot3 = rig.Rot(3);
            }

            // 回す軸と初めのオイラー角（回転を入れる root 基準）
            for (var i = 0; i < slotCount; i++)
            {
                offsets.Add(new Vector3());
                dirs.Add(new Vector3());
                if (rig.HasModel(i))
                {
                    dirs[i] = rig.MainAxisIn(i);
                    offsets[i] = rig.LocalEuler(i);
                }
            }

            // 四節リンクの準備（アーム2の回転面の中で、リンク1 の連結点を円と円の交点で解く）
            if (rig.HasModel(2))
            {
                var c = rig.Pos(1);
                var j0 = rig.Pos(2) - c;
                linkN = (rig.Rot(1) * dirs[1]).normalized;
                linkU = Vector3.ProjectOnPlane(j0, linkN).normalized;
                linkV = Vector3.Cross(linkN, linkU);
                linkR = Vector3.ProjectOnPlane(j0, linkN).magnitude;
                lastJ2 = new V2(Vector3.Dot(j0, linkU), Vector3.Dot(j0, linkV));
                initJ2 = lastJ2;
                // ロッドの面の中の長さ（リンク1 がアーム1の回転中心から軸の向きにずれている機構で、立体の長さを使うとずれる。2026-11-25）
                rodLenInPlane = Vector3.ProjectOnPlane(initDir1, linkN).magnitude;
                initWorldRotA1 = rig.Rot(1);
                linkSolverReady = (linkR > 1e-6f) && (initDir1.magnitude > 1e-6f);
                // リンク1 がアーム1の回転中心の真上・真下（面の中のずれ 0.1mm 未満）なら従来の動かし方
                var mechAxis = rig.MainAxisWorld;
                legacyMotion = Vector3.ProjectOnPlane(initDir1, mechAxis).magnitude < 0.0001f;
            }
            if (!legacyMotion && linkSolverReady)
            {
                BuildTable();
            }
            return $"方式{(isDouble ? "（ダブル）" : "")}：{(legacyMotion ? "リンク1がアーム1の回転中心の真上・真下にあるため、従来の動かし方（アーム1・3は平行移動、アーム2・プレートは主軸と同じ角度）" : "四節リンクの機構解")}";
        }

        /// <summary>動いた時：主軸の今の姿勢に、各部品を置く（Unity の RenewPos から、モデルの欠けの確かめと基の計算の後に呼ぶ）</summary>
        public void Renew()
        {
            solveOk = true;
            if (legacyMotion)
            {
                RenewLegacy();
                return;
            }
            // 前回解いた主軸の姿勢から今の姿勢まで、StepDeg ずつ解いて進む（表がある時は表の値に近い方を選ぶので刻まない）
            var now = rig.MainLocalRot;
            if (hasLastSolved && !hasTable)
            {
                var span = Quaternion.Angle(lastSolvedMainRot, now);
                if (span > StepDeg)
                {
                    var steps = Mathf.Min(Mathf.CeilToInt(span / StepDeg), 720);
                    for (var k = 1; k < steps; k++)
                    {
                        rig.MainLocalRot = Quaternion.Slerp(lastSolvedMainRot, now, (float)k / steps);
                        SolveCurrent();
                    }
                    rig.MainLocalRot = now;
                    solveOk = true;
                }
            }
            SolveCurrent();
            lastSolvedMainRot = now;
            hasLastSolved = true;
        }

        /// <summary>
        /// 従来（2026-08-31 より前）の動かし方。アーム1・アーム3は位置だけ追従（平行移動）、アーム2・プレートは主軸のオイラー角の成分だけ
        /// ローカルのオイラー角の該当の軸を回す（連結点が合わなければ逆向き）。回転軸の符号は見ない（従来どおり）
        /// </summary>
        public void RenewLegacy()
        {
            // 主軸に回転中心を指定した時は、回すのはピボット（root）なので、そちらの角度を読む
            var ang = GetMaskAngle(rig.MainRootLocalEuler, mainDir);
            rig.SetPos(0, rig.Point(Pt.P0));
            rig.SetLocalEuler(1, GetNextAngle(offsets[1], ang, dirs[1]));
            if (Vector3.Distance(rig.Point(Pt.P2_0), rig.Point(Pt.P2_1)) > 0.001f)
            {
                // 1mm 以上ずれていれば角度を逆に
                rig.SetLocalEuler(1, GetNextAngle(offsets[1], -ang, dirs[1]));
            }
            if (isDouble)
            {
                rig.SetPos(3, rig.Point(Pt.P3));
                rig.SetLocalEuler(4, GetNextAngle(offsets[4], ang, dirs[4]));
                rig.SetPos(4, rig.Point(Pt.P4));
                if (Vector3.Distance(rig.Point(Pt.P5_3), rig.Point(Pt.P5_4)) > 0.001f)
                {
                    rig.SetLocalEuler(4, GetNextAngle(offsets[4], -ang, dirs[4]));
                }
            }
        }

        /// <summary>有効な角度（オイラー角の、軸の成分の和）</summary>
        public static float GetMaskAngle(Vector3 point, Vector3 dir)
        {
            var tmp = Vector3.Scale(point, dir);
            return tmp.x + tmp.y + tmp.z;
        }

        /// <summary>次の角度（成分が最大の軸を回す軸とする）</summary>
        public static Vector3 GetNextAngle(Vector3 offset, float ang, Vector3 dir)
        {
            var ax = Mathf.Abs(dir.x);
            var ay = Mathf.Abs(dir.y);
            var az = Mathf.Abs(dir.z);
            if ((ax >= ay) && (ax >= az))
            {
                offset.x -= ang;
            }
            else if (ay >= az)
            {
                offset.y -= ang;
            }
            else
            {
                offset.z -= ang;
            }
            return offset;
        }

        /// <summary>主軸の角度ごとの正しい解の表を作る（初めの姿勢から ±180° を TableStep ずつ、前回の解に近い組み方で進む）。終わったら主軸と各部品を元に戻す</summary>
        private void BuildTable()
        {
            var axis = mainDir.normalized;
            if (axis == Vector3.zero)
            {
                return;
            }
            var saved = rig.MainLocalRot;
            var n = (TableHalf * 2) + 1;
            tableJ = new V2[n];
            tablePlate = new float[n];
            hasTable = false;
            foreach (var dir in new[] { 1, -1 })
            {
                lastJ2 = initJ2;
                lastPlateAngle = 0f;
                rig.MainLocalRot = initMainRot;
                SolveCurrent();
                tableJ[TableHalf] = lastJ2;
                tablePlate[TableHalf] = lastPlateAngle;
                for (var i = 1; i <= TableHalf; i++)
                {
                    rig.MainLocalRot = initMainRot * Quaternion.AngleAxis(dir * i * TableStep, axis);
                    SolveCurrent();
                    tableJ[TableHalf + (dir * i)] = lastJ2;
                    tablePlate[TableHalf + (dir * i)] = lastPlateAngle;
                }
            }
            lastJ2 = initJ2;
            lastPlateAngle = 0f;
            hasTable = true;
            rig.MainLocalRot = saved;
            SolveCurrent();
            solveOk = true;
            lastSolvedMainRot = saved;
        }

        /// <summary>表の今の角度の連結点とプレートの角度（前後の点の間は補間）。表が無い・範囲の外は false</summary>
        private bool TryTable(float ang, out V2 j, out float plate)
        {
            j = V2.zero;
            plate = 0f;
            if (!hasTable)
            {
                return false;
            }
            var f = (ang / TableStep) + TableHalf;
            if ((f < 0f) || (f > TableHalf * 2))
            {
                return false;
            }
            var i0 = Mathf.Min(Mathf.FloorToInt(f), TableHalf * 2);
            var i1 = Mathf.Min(i0 + 1, TableHalf * 2);
            var t = f - i0;
            j = V2.Lerp(tableJ[i0], tableJ[i1], t);
            plate = tablePlate[i0] + (Mathf.DeltaAngle(tablePlate[i0], tablePlate[i1]) * t);
            return true;
        }

        /// <summary>今の主軸の姿勢で、アーム・リンク・プレートを解いて置く（表があれば表の値に近い組み方、無ければ前回の解に近い組み方）</summary>
        public void SolveCurrent()
        {
            // 主軸の初めの姿勢からの回転角（回転の向きの符号は主軸の向きとの内積）
            var dq = Quaternion.Inverse(initMainRot) * rig.MainLocalRot;
            dq.ToAngleAxis(out var dAng, out var dAxis);
            if (dAng > 180f)
            {
                dAng -= 360f;
            }
            var ang = dAng * Mathf.Sign(Vector3.Dot(dAxis, mainDir));
            var useTable = TryTable(ang, out var tableJNow, out var tablePlateNow);
            var refJ = useTable ? tableJNow : lastJ2;
            refPlateAngle = useTable ? tablePlateNow : lastPlateAngle;

            // アーム1の位置（主軸の点に追従）
            rig.SetPos(0, rig.Point(Pt.P0));
            var rodLen = rodLenInPlane;
            if (linkSolverReady)
            {
                // 四節リンク：アーム2の回転面の中で、アーム2の中心・半径 linkR の円と、アーム1の回転中心・半径 rodLen の円の交点
                var c = rig.Pos(1);
                var pv = rig.Pos(0) - c;
                var p2 = new V2(Vector3.Dot(pv, linkU), Vector3.Dot(pv, linkV));
                var d = p2.magnitude;
                if (d > 1e-6f)
                {
                    var a = ((d * d) + (linkR * linkR) - (rodLen * rodLen)) / (2f * d);
                    var h2 = (linkR * linkR) - (a * a);
                    var h = h2 > 0f ? Mathf.Sqrt(h2) : 0f;   // 交点なし（伸び切り）は一直線とみなす
                    if (h2 < -1e-7f)
                    {
                        solveOk = false;
                    }
                    var basePnt = p2 * (a / d);
                    var perp = new V2(-p2.y, p2.x) / d;
                    var j1 = basePnt + (perp * h);
                    var j2 = basePnt - (perp * h);
                    var J = (V2.Distance(j1, refJ) <= V2.Distance(j2, refJ)) ? j1 : j2;
                    lastJ2 = J;
                    var th = Mathf.Atan2(J.y, J.x) * Mathf.Rad2Deg;
                    rig.SetRot(1, Quaternion.AngleAxis(th, linkN) * initWorldRotA1);
                }
            }
            else
            {
                // リンク1 が無い時：主軸と同じ角度（連結点が合わなければ逆向き）
                rig.SetLocalRot(1, initRotA1 * Quaternion.AngleAxis(-ang, dirs[1]));
                if (Vector3.Distance(rig.Point(Pt.P2_0), rig.Point(Pt.P2_1)) > 0.001f)
                {
                    rig.SetLocalRot(1, initRotA1 * Quaternion.AngleAxis(ang, dirs[1]));
                }
            }
            if (rig.HasModel(2))
            {
                // リンク1 はアーム2 の側の点へ。アーム1 は、主軸の軸のまわりに「回転中心→リンク1」の向きへ
                rig.SetPos(2, rig.Point(Pt.P2_1));
                var nowDir = rig.Point(Pt.P2_1) - rig.Pos(0);
                if ((initDir1 != Vector3.zero) && (nowDir != Vector3.zero))
                {
                    rig.SetRot(0, TurnAboutMainAxis(initDir1, nowDir) * initRot1);
                }
            }
            if (isDouble)
            {
                rig.SetPos(3, rig.Point(Pt.P3));
                var rod3Len = initDir3.magnitude;
                rig.SetLocalRot(4, initRotA4 * Quaternion.AngleAxis(-ang, dirs[4]));
                rig.SetPos(4, rig.Point(Pt.P4));
                if (rig.HasModel(5) && (rod3Len > 0f) && SolvePlate(rod3Len))
                {
                    // プレートの向きを四節の解で決めた
                }
                else if (rig.HasModel(5) && (rod3Len > 0f))
                {
                    // 解けない時だけ、従来の「主軸と同じ角度の ±」からロッド3の長さが保たれる側
                    rig.SetLocalRot(4, initRotA4 * Quaternion.AngleAxis(-ang, dirs[4]));
                    var errM = Mathf.Abs(Vector3.Distance(rig.Point(Pt.P5_4), rig.Pos(3)) - rod3Len);
                    if (errM > 0.001f)
                    {
                        rig.SetLocalRot(4, initRotA4 * Quaternion.AngleAxis(ang, dirs[4]));
                        var errP = Mathf.Abs(Vector3.Distance(rig.Point(Pt.P5_4), rig.Pos(3)) - rod3Len);
                        if (errM < errP)
                        {
                            rig.SetLocalRot(4, initRotA4 * Quaternion.AngleAxis(-ang, dirs[4]));
                        }
                    }
                }
                else if (Vector3.Distance(rig.Point(Pt.P5_3), rig.Point(Pt.P5_4)) > 0.001f)
                {
                    // リンク2 が無い時は従来の連結点の確かめ
                    rig.SetLocalRot(4, initRotA4 * Quaternion.AngleAxis(ang, dirs[4]));
                }
                if (rig.HasModel(5))
                {
                    rig.SetPos(5, rig.Point(Pt.P5_4));
                    var nowDir = rig.Point(Pt.P5_4) - rig.Pos(3);
                    if ((initDir3 != Vector3.zero) && (nowDir != Vector3.zero))
                    {
                        rig.SetRot(3, TurnAboutMainAxis(initDir3, nowDir) * initRot3);
                    }
                }
            }
        }

        /// <summary>主軸の軸 n のまわりに、初めの向き from から今の向き to へ、n に直交する面に写した角度だけ回す回転</summary>
        private Quaternion TurnAboutMainAxis(Vector3 from, Vector3 to)
        {
            var n = rig.MainAxisWorld;
            var p0 = Vector3.ProjectOnPlane(from, n);
            var p1 = Vector3.ProjectOnPlane(to, n);
            if ((n == Vector3.zero) || (p0.sqrMagnitude < 1e-12f) || (p1.sqrMagnitude < 1e-12f))
            {
                return Quaternion.identity;
            }
            return Quaternion.AngleAxis(Vector3.SignedAngle(p0, p1, n), n);
        }

        /// <summary>
        /// ダブルのプレートの向きを四節リンクの解で決める：プレートの回転面の中で、プレートの中心・半径＝リンク2までの面の中の長さの円と、
        /// アーム3の回転中心・半径＝ロッド3の面の中の長さの円の交点（表の値、無ければ前回の角度に近い方）。解けた時 true
        /// </summary>
        private bool SolvePlate(float rod3Len)
        {
            rig.SetLocalRot(4, initRotA4);
            var p = rig.Pos(4);
            var n = (rig.Rot(4) * dirs[4]).normalized;
            if (n == Vector3.zero)
            {
                return false;
            }
            var r0 = rig.Point(Pt.P5_4) - p;
            var a = rig.Pos(3) - p;
            var r0In = Vector3.ProjectOnPlane(r0, n);
            var radius = r0In.magnitude;
            if (radius < 1e-6f)
            {
                return false;
            }
            var axial = Vector3.Dot(r0, n) - Vector3.Dot(a, n);
            var rodIn2 = (rod3Len * rod3Len) - (axial * axial);
            var rodIn = rodIn2 > 0f ? Mathf.Sqrt(rodIn2) : 0f;
            var u = r0In / radius;
            var v = Vector3.Cross(n, u);
            var a2 = new V2(Vector3.Dot(a, u), Vector3.Dot(a, v));
            var d = a2.magnitude;
            if (d < 1e-6f)
            {
                return false;
            }
            var k = ((d * d) + (radius * radius) - (rodIn * rodIn)) / (2f * d);
            var h2 = (radius * radius) - (k * k);
            var h = h2 > 0f ? Mathf.Sqrt(h2) : 0f;
            if (h2 < -1e-7f)
            {
                solveOk = false;
            }
            var basePnt = a2 * (k / d);
            var perp = new V2(-a2.y, a2.x) / d;
            var j1 = basePnt + (perp * h);
            var j2 = basePnt - (perp * h);
            var th1 = Mathf.Atan2(j1.y, j1.x) * Mathf.Rad2Deg;
            var th2 = Mathf.Atan2(j2.y, j2.x) * Mathf.Rad2Deg;
            var th = Mathf.Abs(Mathf.DeltaAngle(th1, refPlateAngle)) <= Mathf.Abs(Mathf.DeltaAngle(th2, refPlateAngle)) ? th1 : th2;
            lastPlateAngle = th;
            rig.SetLocalRot(4, initRotA4 * Quaternion.AngleAxis(th, dirs[4]));
            return true;
        }

        // ───────── 試しの前後に計算の値を取っておく・戻す ─────────

        private struct State
        {
            public V2 lastJ2;
            public float lastPlateAngle, refPlateAngle;
            public Quaternion lastSolvedMainRot;
            public bool hasLastSolved, solveOk;
        }

        private State SaveState() => new State
        {
            lastJ2 = lastJ2,
            lastPlateAngle = lastPlateAngle,
            refPlateAngle = refPlateAngle,
            lastSolvedMainRot = lastSolvedMainRot,
            hasLastSolved = hasLastSolved,
            solveOk = solveOk,
        };

        private void RestoreState(State s)
        {
            lastJ2 = s.lastJ2;
            lastPlateAngle = s.lastPlateAngle;
            refPlateAngle = s.refPlateAngle;
            lastSolvedMainRot = s.lastSolvedMainRot;
            hasLastSolved = s.hasLastSolved;
            solveOk = s.solveOk;
        }

        /// <summary>試しで、今の主軸の姿勢に各部を置く（動いた時と同じ計算）</summary>
        public void PlaceForDiag()
        {
            if (legacyMotion)
            {
                // 従来の動かし方は主軸の root のオイラー角を読むので、root も同じだけ回す
                rig.MainRootLocalRot = rig.MainLocalRot;
                RenewLegacy();
                return;
            }
            SolveCurrent();
        }

        /// <summary>主軸を初めの姿勢から a 度回して置く（試し・書き出し用）</summary>
        public void PlaceAt(float a)
        {
            rig.MainLocalRot = initMainRot * Quaternion.AngleAxis(a, mainDir.normalized);
            solveOk = true;
            PlaceForDiag();
        }

        /// <summary>試しを、部品の姿勢と計算の値を取っておいてから行い、終わったら初めに戻す</summary>
        public void Trial(Action body)
        {
            var state = SaveState();
            rig.SavePoses();
            try
            {
                body();
            }
            finally
            {
                rig.RestorePoses();
                RestoreState(state);
                solveOk = true;
            }
        }

        /// <summary>q のうち、軸 axis のまわりの角度（度。−180〜180。軸の向きと逆なら負）</summary>
        public static float SignedAngleAbout(Quaternion q, Vector3 axis)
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

        // ───────── 診断（2026-12-11。揺動と同じ作り方にするかを決めるため。動きは変えない） ─────────

        /// <summary>
        /// 可動範囲 lo〜hi の全体で主軸を 0 から両端へ DiagStep ずつ回し、今の動きと同じ計算で各部を置いて、
        /// 連結点のずれ・アーム2/プレートの跳び・解けない刻みを測る。揺動の解き方（LinkSim）とも並べる。終わったら初めに戻す。
        /// detail＝細かい行、warn＝警告
        /// </summary>
        public void DiagnoseRange(float lo, float hi, string note, Action<string> detail, Action<string> warn)
        {
            if (mainDir == Vector3.zero)
            {
                return;
            }
            var nowAxis = rig.MainAxisWorld;
            var sim = NewSim(nowAxis);
            var arm2Rot0 = rig.Rot(1);
            var plateRot0 = isDouble ? rig.Rot(4) : Quaternion.identity;
            float maxDiffArm2 = 0f, atDiffArm2 = 0f, maxDiffPlate = 0f, atDiffPlate = 0f;
            var simFail = "";
            float max1 = 0f, at1 = 0f, max2 = 0f, at2 = 0f;
            var jumps = new List<string>();
            var unsolved = new List<float>();
            var steps = 0;
            Trial(() =>
            {
                foreach (var end in new[] { hi, lo })
                {
                    if (Mathf.Abs(end) < 1e-4f)
                    {
                        continue;
                    }
                    // 0 から片側ずつ
                    lastJ2 = initJ2;
                    lastPlateAngle = 0f;
                    rig.MainLocalRot = initMainRot;
                    PlaceForDiag();
                    var prevA1 = rig.Rot(1);
                    var prevA4 = isDouble ? rig.Rot(4) : Quaternion.identity;
                    var n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(end) / DiagStep));
                    var jumpLimit = Mathf.Max(DiagJumpAngle, (Mathf.Abs(end) / n) * 5f);
                    sim.Reset();
                    for (var i = 1; i <= n; i++)
                    {
                        var a = end * i / n;
                        steps++;
                        PlaceAt(a);
                        if (!solveOk)
                        {
                            unsolved.Add(a);
                        }
                        // 揺動の解き方との差（アーム2・プレートの、今の軸まわりの角度）
                        if (sim.Valid && sim.Step(a) && (simFail == ""))
                        {
                            var cur2 = SignedAngleAbout(rig.Rot(1) * Quaternion.Inverse(arm2Rot0), nowAxis);
                            var d2a = Mathf.Abs(Mathf.DeltaAngle(cur2, sim.th));
                            if (d2a > maxDiffArm2) { maxDiffArm2 = d2a; atDiffArm2 = a; }
                            if (isDouble)
                            {
                                var curP = SignedAngleAbout(rig.Rot(4) * Quaternion.Inverse(plateRot0), nowAxis);
                                var dP = Mathf.Abs(Mathf.DeltaAngle(curP, sim.chi));
                                if (dP > maxDiffPlate) { maxDiffPlate = dP; atDiffPlate = a; }
                            }
                        }
                        else if (simFail == "")
                        {
                            simFail = sim.Valid ? $"{a:0.#}° で解けない" : "解けない形";
                        }
                        var d1 = Vector3.Distance(rig.Point(Pt.P2_0), rig.Point(Pt.P2_1));
                        if (d1 > max1)
                        {
                            max1 = d1;
                            at1 = a;
                        }
                        if (isDouble)
                        {
                            var d2 = Vector3.Distance(rig.Point(Pt.P5_3), rig.Point(Pt.P5_4));
                            if (d2 > max2)
                            {
                                max2 = d2;
                                at2 = a;
                            }
                        }
                        var j1 = Quaternion.Angle(prevA1, rig.Rot(1));
                        if (j1 > jumpLimit)
                        {
                            jumps.Add($"アーム2 {j1:0.#}°（{a:0.#}°）");
                        }
                        prevA1 = rig.Rot(1);
                        if (isDouble)
                        {
                            var j4 = Quaternion.Angle(prevA4, rig.Rot(4));
                            if (j4 > jumpLimit)
                            {
                                jumps.Add($"プレート {j4:0.#}°（{a:0.#}°）");
                            }
                            prevA4 = rig.Rot(4);
                        }
                    }
                }
            });

            var method = legacyMotion ? "従来" : (linkSolverReady ? "四節リンク" : "主軸と同じ角度（リンク1なし）");
            var text = $"可動範囲 {lo:0.#}〜{hi:0.#}° の試し（{note}・刻み {DiagStep:0.#}°・{steps} 刻み）：" +
                $"リンク1 のずれ最大 {max1 * 1000f:0.00}mm（{at1:0.#}°）" +
                (isDouble ? $"、リンク2 最大 {max2 * 1000f:0.00}mm（{at2:0.#}°）" : "") +
                $"、跳び {(jumps.Count == 0 ? "なし" : string.Join("・", jumps.Take(5)) + (jumps.Count > 5 ? $" ほか {jumps.Count - 5}" : ""))}" +
                $"、解けない刻み {(unsolved.Count == 0 ? "なし" : $"{unsolved.Count}（{unsolved.Min():0.#}〜{unsolved.Max():0.#}°）")}" +
                $"、方式＝{method}";
            diagRangeText = $"可動範囲 {lo:0.#}〜{hi:0.#}°・リンク1 ずれ最大 {max1 * 1000f:0.00}mm" + (isDouble ? $"・リンク2 {max2 * 1000f:0.00}mm" : "");
            if ((max1 > 0.001f) || (max2 > 0.001f) || (jumps.Count > 0) || (unsolved.Count > 0))
            {
                warn(text);
            }
            else
            {
                detail(text);
            }
            detail($"揺動機構の解き方との差（今の軸 {nowAxis.ToString("F2")} で面の中で解いた角度 − 今の RenewPos の角度）：" +
                (simFail != "" ? $"揺動機構の解き方が {simFail}・" : "") +
                $"アーム2 最大 {maxDiffArm2:0.00}°（{atDiffArm2:0.#}°）" +
                (isDouble ? $"、プレート 最大 {maxDiffPlate:0.00}°（{atDiffPlate:0.#}°）" : ""));
        }

        /// <summary>今の root の位置で、軸 axis の LinkSim を作る</summary>
        private LinkSim NewSim(Vector3 axis) =>
            new LinkSim(axis, rig.Pos(-1), rig.Pos(0), rig.Pos(1), rig.Pos(2), isDouble,
                isDouble ? rig.Pos(4) : Vector3.zero, isDouble ? rig.Pos(3) : Vector3.zero, isDouble ? rig.Pos(5) : Vector3.zero);

        /// <summary>
        /// 揺動の形の解き方（診断用。初めの点だけで計算する）：全部の部品が軸 n のまわりに回るとして、n に直交する面に写して解く。
        /// 主軸（中心 M）が φ 回ると、アーム1の回転中心 P0 は M のまわりに回る。アーム2（中心 C2）の角度 θ は、
        /// リンク1 の点 J1(θ) と P0(φ) の面の中の距離が、初めの面の中の長さ（ロッド長）になる角度（円と円の交点で、前の 2 刻みから延ばした予測に近い方。AngleBranch）。
        /// アーム1は P0 のまわりに、面の中で P0→J1 の向きに合わせて回る（ψ1）。
        /// ダブルの時、プレートの中心 Pp はアーム1に付いて動き、アーム3の回転中心 A3 はアーム2に付いて動く。
        /// プレートの角度 χ は、リンク2 の点 J2(χ) と A3(θ) の面の中の距離が、初めの面の中の長さになる角度。
        /// 連結点のずれ：アーム1（アーム3）に付いたリンクの点と、アーム2（プレート）に付いたリンクの点の差（立体。軸の向きの変化も入る）
        /// </summary>
        public sealed class LinkSim
        {
            private readonly Vector3 n, M, P0, C2, J1, Pp, A3, J2;
            private readonly bool dbl;
            private readonly float rodIn, rod3In;
            public float th, chi, dev1, dev2;
            private AngleBranch brTh, brChi;
            public bool Valid;

            private Vector3 P(Vector3 v) => Vector3.ProjectOnPlane(v, n);
            private Vector3 R(float deg, Vector3 v) => Quaternion.AngleAxis(deg, n) * v;

            public LinkSim(Vector3 axis, Vector3 m, Vector3 p0, Vector3 c2, Vector3 j1, bool isDouble, Vector3 pp, Vector3 a3, Vector3 j2)
            {
                n = axis.normalized;
                M = m;
                P0 = p0;
                C2 = c2;
                J1 = j1;
                rodIn = P(J1 - P0).magnitude;
                dbl = isDouble;
                Valid = (n != Vector3.zero) && (rodIn > 1e-6f) && (P(J1 - C2).sqrMagnitude > 1e-10f);
                if (dbl)
                {
                    Pp = pp;
                    A3 = a3;
                    J2 = j2;
                    rod3In = P(J2 - A3).magnitude;
                    Valid &= (rod3In > 1e-6f) && (P(J2 - Pp).sqrMagnitude > 1e-10f);
                }
            }

            public void Reset()
            {
                brTh.Reset();
                brChi.Reset();
            }

            /// <summary>点 center＋R(θ)v と fixedPnt の面の中の距離が L になる θ（前の 2 刻みから延ばした予測に近い方）。届かない時 false</summary>
            private bool SolveRot(Vector3 center, Vector3 v, Vector3 fixedPnt, float L, ref AngleBranch br, out float result)
            {
                var w = P(center - fixedPnt);
                var vp = P(v);
                var alpha = Vector3.Dot(w, vp);
                var beta = Vector3.Dot(w, Vector3.Cross(n, vp));
                var k = ((L * L) - w.sqrMagnitude - vp.sqrMagnitude) / 2f;
                var mag = Mathf.Sqrt((alpha * alpha) + (beta * beta));
                result = br.last;
                if ((mag < 1e-9f) || (Mathf.Abs(k / mag) > 1f + 1e-5f))
                {
                    return false;
                }
                var phi = Mathf.Atan2(beta, alpha) * Mathf.Rad2Deg;
                var delta = Mathf.Acos(Mathf.Clamp(k / mag, -1f, 1f)) * Mathf.Rad2Deg;
                result = br.Pick(phi + delta, phi - delta);
                return true;
            }

            /// <summary>主軸の角度 φ（度）で解く。届かない時 false</summary>
            public bool Step(float phiDeg)
            {
                var p0 = M + R(phiDeg, P0 - M);
                if (!SolveRot(C2, J1 - C2, p0, rodIn, ref brTh, out th))
                {
                    return false;
                }
                var j1 = C2 + R(th, J1 - C2);
                var psi1 = Vector3.SignedAngle(P(J1 - P0), P(j1 - p0), n);
                dev1 = ((j1 - p0) - R(psi1, J1 - P0)).magnitude;
                if (!dbl)
                {
                    return true;
                }
                var pp = p0 + R(psi1, Pp - P0);
                var a3 = C2 + R(th, A3 - C2);
                if (!SolveRot(pp, J2 - Pp, a3, rod3In, ref brChi, out chi))
                {
                    return false;
                }
                var j2 = pp + R(chi, J2 - Pp);
                var psi3 = Vector3.SignedAngle(P(J2 - A3), P(j2 - a3), n);
                dev2 = ((j2 - a3) - R(psi3, J2 - A3)).magnitude;
                return true;
            }
        }

        private static readonly string[] PartNames = { "アーム1", "アーム2", "リンク1", "アーム3", "プレート", "リンク2" };

        /// <summary>
        /// 回る軸の候補の診断（揺動と同じ考え方。使う軸は変えない）：主軸・アーム・プレート・リンクのモデルと回転中心の部品の座標（frames。
        /// 部位の名前は「主軸」と PartNames）から、各候補が何部位の純軸かを数え、今使っている軸も出す。続けて軸の候補ごとの試し。
        /// pivotRot＝主軸の回転中心の部品の姿勢（無ければ null）、modelRot＝主軸のモデルの姿勢
        /// </summary>
        public void DiagnoseAxes(IReadOnlyList<(string part, Quaternion rot, bool pivot)> frames, Quaternion? pivotRot, Quaternion modelRot,
            float lo, float hi, Action<string> detail)
        {
            var total = frames.Select(f => f.part).Distinct().Count();
            var nowAxis = rig.MainAxisWorld;
            var nowLabel = AxisSearch.Label(frames, nowAxis, out var nowCount);
            var lines = AxisSearch.CandidateLines(frames, nowAxis, 4);
            diagAxisText = $"{AxisSearch.WorldAxis(nowAxis)}（{nowLabel}）";
            detail($"回る軸＝{nowLabel}（{nowCount}/{total} 部位・ワールド {nowAxis.ToString("F2")}・今使っている軸＝主軸の mainDir）／候補：" +
                string.Join("、", lines));
            DiagnoseAxisTrial(frames, pivotRot, modelRot, lo, hi, detail);
        }

        /// <summary>部位の名前（スロットの番号から。診断の frames を作るのに使う）</summary>
        public static string PartName(int slot) => slot < PartNames.Length ? PartNames[slot] : $"スロット{slot}";

        /// <summary>
        /// 軸の候補ごとの試し（揺動の形にした時に、どの軸が選ばれるか）：候補を回る軸 n として、可動範囲を DiagStep ずつ LinkSim で解く。
        /// 合格は揺動と同じ（全部の刻みで解ける・跳ばない・連結点のずれ 1mm 以内）。
        /// 選ぶ順は揺動から直交を除いた物：部位の数 → 主軸の回転中心の軸 → 主軸の軸 → 3 点（P0・C2・J1）の面の向き
        /// </summary>
        private void DiagnoseAxisTrial(IReadOnlyList<(string part, Quaternion rot, bool pivot)> frames, Quaternion? pivotRot, Quaternion modelRot,
            float lo, float hi, Action<string> detail)
        {
            var total = frames.Select(f => f.part).Distinct().Count();
            var cosSame = Mathf.Cos(AxisSearch.SameAngle * Mathf.Deg2Rad);
            var cands = AxisSearch.Candidates(frames);
            bool IsPure(Quaternion? r, Vector3 d) => r.HasValue &&
                new[] { r.Value * Vector3.right, r.Value * Vector3.up, r.Value * Vector3.forward }.Any(e => Mathf.Abs(Vector3.Dot(e, d)) >= cosSame);
            var nPlane = Vector3.Cross(rig.Pos(1) - rig.Pos(0), rig.Pos(2) - rig.Pos(0));
            nPlane = nPlane.sqrMagnitude > 1e-18f ? nPlane.normalized : Vector3.zero;

            var results = new List<(Vector3 dir, string label, int count, bool pass, string text)>();
            foreach (var c in cands)
            {
                var label = AxisSearch.Label(frames, c, out var count);
                var sim = NewSim(c);
                var pass = sim.Valid;
                var reason = sim.Valid ? "" : "解けない形（連結点が軸の上）";
                var maxDev = 0f;
                if (sim.Valid)
                {
                    foreach (var end in new[] { hi, lo })
                    {
                        if ((Mathf.Abs(end) < 1e-4f) || !pass)
                        {
                            continue;
                        }
                        sim.Reset();
                        float prevTh = 0f, prevChi = 0f;
                        var nStep = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(end) / DiagStep));
                        var jumpLimit = Mathf.Max(DiagJumpAngle, (Mathf.Abs(end) / nStep) * 5f);
                        for (var i = 1; i <= nStep; i++)
                        {
                            var a = end * i / nStep;
                            if (!sim.Step(a))
                            {
                                pass = false;
                                reason = $"{a:0.#}° で届かない";
                                break;
                            }
                            if ((Mathf.Abs(sim.th - prevTh) > jumpLimit) || (isDouble && (Mathf.Abs(sim.chi - prevChi) > jumpLimit)))
                            {
                                pass = false;
                                reason = $"{a:0.#}° で跳ぶ";
                                break;
                            }
                            prevTh = sim.th;
                            prevChi = sim.chi;
                            maxDev = Mathf.Max(maxDev, Mathf.Max(sim.dev1, isDouble ? sim.dev2 : 0f));
                        }
                    }
                    if (pass && (maxDev > 0.001f))
                    {
                        pass = false;
                        reason = $"連結点が {maxDev * 1000f:0.0}mm 外れる";
                    }
                }
                var text = $"{label}（{count}/{total}・ワールド {c.ToString("F2")}）：{(pass ? $"合格（ずれ最大 {maxDev * 1000f:0.00}mm）" : $"不合格（{reason}）")}";
                results.Add((c, label, count, pass, text));
            }
            var ordered = results
                .OrderByDescending(r => r.count)
                .ThenByDescending(r => IsPure(pivotRot, r.dir))
                .ThenByDescending(r => IsPure(modelRot, r.dir))
                .ThenByDescending(r => nPlane != Vector3.zero ? Mathf.Abs(Vector3.Dot(r.dir, nPlane)) : 0f)
                .ToList();
            var pick = ordered.FirstOrDefault(r => r.pass);
            var nowAxis = rig.MainAxisWorld;
            detail($"軸の試し（可動範囲 {lo:0.#}〜{hi:0.#}°・刻み {DiagStep:0.#}°・揺動機構の解き方）：" + string.Join("／", ordered.Select(r => r.text)));
            detail($"揺動機構の並べ方（部位の数 → 主軸の回転中心の軸 → 主軸の軸 → 3 点の面の向き）で選ばれる軸＝" +
                (pick.label != null
                    ? $"{pick.label}（ワールド {pick.dir.ToString("F2")}）・今の軸 {nowAxis.ToString("F2")} と{(Mathf.Abs(Vector3.Dot(pick.dir, nowAxis)) >= cosSame ? "同じ" : "違う")}"
                    : "合格なし"));
        }
    }
}
