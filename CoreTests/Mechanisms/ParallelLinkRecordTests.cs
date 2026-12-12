using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Xunit;
using Xunit.Abstractions;
using Mathf = Kmx.Core.Math3D.KMath;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 並行リンク機構（Core の ParallelLinkSolver）を、Unity が書き出した答え（parallel_*.json。ParallelLinkTestRecord）と比べる。
    /// 入力の各スロットの姿勢から試験用の親子（TestParallelLinkRig）を組み、Unity の Initialize・診断・書き出しと同じ順に呼ぶ。
    /// 揺動・ピストンと同じ許し。置き場は KMX_TEST_WORK_DIR の下の CAD/Test（と、名前で指定した下のフォルダ）。無い時は飛ばす。
    /// 移す前の答え（CAD/Test/parallel_before_core）との比べは、参考として出力に並べるだけ（合否に入れない）。
    /// ログは、Core が作る行（方式・可動範囲の試し・揺動の解き方との差・回る軸・軸の試し）が Unity のログの全部にあるか、1 行の中ほどが同じかを見る。
    /// .NET は 0 に丸まる負の数を "-0.00" と書くので、ログの比べでは "0.00" に直す。
    /// </summary>
    public class ParallelLinkRecordTests
    {
        readonly ITestOutputHelper _out;
        public ParallelLinkRecordTests(ITestOutputHelper output) => _out = output;

        static bool Verbose => Environment.GetEnvironmentVariable("KMX_TEST_VERBOSE") == "1";

        // 揺動・ピストンと同じ許し。ただし角度は 1e-3°：並行リンク機構は Transform を通して読み書きするので、Unity の Transform の float の計算（行列）と
        // 試験の親子（クォータニオン）の丸めの違い（位置で 0.1µm ほど）が、表のプレートの角度で 0.0006° まで出る（作業フォルダの答えとの比べで確かめた。2026-12-12）
        const float AngleTolDeg = 1e-3f;
        const double LengthTol = 1e-6;   // 1µm（長さ・連結点のずれ）
        const double DirTol = 1e-6;      // 長さ 1 の向き
        // 一直線の近く（四節の 2 つの解の間の角度の半分が StraightHalfDeg 未満。ピストンクランクの死点と同じ 10°）では、
        // 2 つの解が重なる（√ の形）ので、Unity の Transform の float の計算（行列）と試験の親子（クォータニオン）の丸めの違いが広がる。
        // その所だけ、角度 0.02°・長さ 10µm まで許し、違いは出力に並べる
        const double StraightHalfDeg = 10;
        const double NearAngleTolDeg = 0.02;
        const double NearLengthTol = 1e-5;

        // アプリが使う汎用の Rig（FrameParallelLinkRig）で通す時だけ、表のプレートの角度は 0.002° まで許す（2026-12-12 計画の判断）。
        // 親子を枠（TestFrame）で持つので、ワールドの位置をローカルから出し直す float の丸めが入り、7603 の書き出しでは一直線から 6〜9° の所で
        // 0.001〜0.0016° 違った。画面では見分けられない大きさ。長さは 1µm のまま
        const double FrameTablePlateTolDeg = 2e-3;
        // 汎用の Rig の時だけ、一直線のまさにその所（四節の 2 つの解の間の角度の半分が 0.5° 未満）は合否に入れず出力に並べる（2026-12-12 計画の判断）。
        // √ の形で丸めの差が広がり、7603 では主軸 −150.5〜−149°（可動範囲 0〜95° の外・物理的に回らない所）で 0.03°・0.04mm まで違った。
        // 可動範囲の中でここに当たった時は合否に入れる
        const double FrameStraightHalfDeg = 0.5;
        const string SimDiffHead = "揺動機構の解き方との差";

        /// <summary>
        /// 「°」の付いた数字だけが違い、ほかの文字が同じか。「最大 X°」の X は tol 以内、その後ろの「（N°）」＝最大になった主軸の角度は 1° 以内。
        /// 最大がどれも 0.01° 程度だと、最大になる所が隣の刻みに移るだけでも変わるので、所は 1° まで許す
        /// </summary>
        static bool SameWithin(string a, string b, double tol)
        {
            var re = new Regex(@"(最大 )?(-?[0-9]+(?:\.[0-9]+)?)(?=°)");
            if (re.Replace(a, "#") != re.Replace(b, "#")) return false;
            var ma = re.Matches(a); var mb = re.Matches(b);
            if (ma.Count != mb.Count) return false;
            for (int i = 0; i < ma.Count; i++)
            {
                if (ma[i].Groups[1].Success != mb[i].Groups[1].Success) return false;
                double x = double.Parse(ma[i].Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                double y = double.Parse(mb[i].Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (Math.Abs(x - y) > (ma[i].Groups[1].Success ? tol : 1) + 1e-9) return false;
            }
            return true;
        }

        public const string BeforeCore = "parallel_before_core";

        static double Dist(Vec3 a, Vec3 b) => Math.Sqrt((double)(a.x - b.x) * (a.x - b.x) + (double)(a.y - b.y) * (a.y - b.y) + (double)(a.z - b.z) * (a.z - b.z));

        /// <summary>2 つの姿勢の間の角度（度。倍精度の atan2。float の acos は 0° 近くで粗い）</summary>
        static double AngleBetween(Quat a, Quat b)
        {
            var d = Quat.Inverse(a) * b;
            double v = Math.Sqrt((double)d.x * d.x + (double)d.y * d.y + (double)d.z * d.z);
            return 2 * Math.Atan2(v, Math.Abs((double)d.w)) * 180 / Math.PI;
        }

        static string NoMinusZero(string s) => Regex.Replace(s, @"-(0(?:\.0+)?)(?![0-9])", "$1");

        /// <summary>ログの比べ方：−0 を 0 に。最大が 0.00 の時は、どの角度で最大かは丸めの差で決まるので伏せる（「0.00mm（86°）」→「0.00mm（…）」）</summary>
        static string LogNorm(string s) => Regex.Replace(NoMinusZero(s), @"(0\.00(?:mm|°))（-?[0-9.]+°）", "$1（…）");

        /// <summary>
        /// リンク（スロット 2・5）の root の親：parentSlots の無い古い書き出しだけ、答えの角度ごとの姿勢から推す（新しい書き出しでは、推した物と parentSlots が同じかを確かめる）。
        /// リンクは解き方が回さない（位置だけ置く）ので、向きは親に付いて回る。角度ごとに「リンクの向き ÷ 候補の向き」が初めと同じ（0.001° 以内）候補の中で、
        /// 一番よく合う物を親とする。リンクが回らない時・合う候補が無い時は動かない親（null）
        /// </summary>
        public static int? InferParentSlot(ParallelRecord rec, int link)
        {
            var s0 = rec.Samples.FirstOrDefault(s => s.Angle == 0f);
            if (s0.Roots == null || link >= s0.Roots.Count || !s0.Roots[link].Has) return null;
            if (rec.Samples.All(s => AngleBetween(s0.Roots[link].Rot, s.Roots[link].Rot) < 1e-3)) return null;
            int? best = null;
            double bestDev = 1e-3;
            for (int c = 0; c < s0.Roots.Count; c++)
            {
                if (c == link || !s0.Roots[c].Has) continue;
                var rel0 = Quat.Inverse(s0.Roots[c].Rot) * s0.Roots[link].Rot;
                double dev = rec.Samples.Max(s => AngleBetween(rel0, Quat.Inverse(s.Roots[c].Rot) * s.Roots[link].Rot));
                if (dev < bestDev) { bestDev = dev; best = c; }
            }
            return best;
        }

        /// <summary>
        /// スロットの root の親（試験の親子の番号：−1＝主軸、0〜＝スロット、null＝動かない親）。
        /// 書き出しの parentSlots（−2＝主軸、−1＝親なし）を使う。parentSlots の無い古い書き出し（移す前の答え）だけ、リンク（2・5）を InferParentSlot で推す
        /// </summary>
        public static int? ParentOf(ParallelRecord rec, int slot)
        {
            if (rec.ParentSlots != null)
            {
                if (slot >= rec.ParentSlots.Count) return null;
                var p = rec.ParentSlots[slot];
                return p == -2 ? -1 : p < 0 ? null : p;
            }
            return slot == 2 || slot == 5 ? InferParentSlot(rec, slot) : null;
        }

        /// <summary>
        /// 今の姿勢での、四節（アーム2・ダブルはプレートも）の 2 つの解の間の角度の半分の小さい方（度。0 に近いほど一直線）。
        /// ParallelLinkSolver の SolveCurrent・SolvePlate と同じ円と円の交点の式を、今の位置から倍精度で出す
        /// </summary>
        public static double StraightHalf(IParallelLinkRig rig, ParallelLinkSolver s0, ParallelRecord rec)
        {
            double Half(double d, double r, double l)
            {
                if (d < 1e-9 || r < 1e-9) return 90;
                double k = (d * d + r * r - l * l) / (2 * d);
                double c = Math.Clamp(k / r, -1, 1);
                double a = Math.Acos(c) * 180 / Math.PI;
                return Math.Min(a, 180 - a);
            }
            Vec3 P(Vec3 v, Vec3 n) => v - n * Vec3.Dot(v, n);
            var n = s0.linkN;
            double half = 90;
            if (s0.linkSolverReady)
                half = Half(P(rig.Pos(0) - rig.Pos(1), n).magnitude, s0.linkR, s0.rodLenInPlane);
            if (rec.IsDouble && rig.HasModel(5))
            {
                var p = rig.Pos(4);
                var r0 = rig.Point(ParallelLinkSolver.Pt.P5_4) - p;
                var a = rig.Pos(3) - p;
                double rod3 = s0.initDir3.magnitude;
                double axial = Vec3.Dot(r0, n) - Vec3.Dot(a, n);
                double rodIn = Math.Sqrt(Math.Max(0, rod3 * rod3 - axial * axial));
                half = Math.Min(half, Half(P(a, n).magnitude, P(r0, n).magnitude, rodIn));
            }
            return half;
        }

        /// <summary>Unity の Initialize と同じ順に組んで解いた結果</summary>
        public sealed class Run
        {
            public IParallelLinkRig Rig;
            public ParallelLinkSolver Solver;
            public List<string> Lines = new();
            public List<ParallelRecord.Sample> Samples = new();
            /// <summary>角度ごとの一直線の近さ（StraightHalf）。Samples と、表の角度（TableHalf）</summary>
            public List<double> Half = new();
            public double[] TableHalf;
        }

        /// <param name="frameRig">true＝アプリが使う汎用の Rig（FrameParallelLinkRig を TestFrame の親子で）、false＝試験用の親子（TestParallelLinkRig）</param>
        public static Run Solve(ParallelRecord rec, bool frameRig = false)
        {
            TestParallelLinkRig.SlotDef Def(ParallelRecord.Slot s) => !s.HasModel ? new TestParallelLinkRig.SlotDef() : new TestParallelLinkRig.SlotDef
            {
                Has = true,
                RootIsModel = s.RootIsModel,
                RootPos = s.Root.Pos,
                RootRot = s.Root.Rot,
                RootParentRot = s.Root.ParentRot,
                RootLocalRot = s.Root.LocalRot,
                ModelPos = s.Model.Pos,
                ModelRot = s.Model.Rot,
                ModelLocalRot = s.Model.LocalRot,
            };
            var run = new Run();
            var defs = rec.Slots.Select(Def).ToList();
            for (int i = 0; i < defs.Count; i++)
            {
                if (!defs[i].Has) continue;
                var d = defs[i];
                d.ParentSlot = ParentOf(rec, i);
                defs[i] = d;
            }
            run.Rig = frameRig
                ? TestParallelLinkRig.FrameRig(Def(rec.Main), defs, rec.MainDir, rec.IsDouble)
                : new TestParallelLinkRig(Def(rec.Main), defs, rec.MainDir, rec.IsDouble);
            var s0 = run.Solver = new ParallelLinkSolver(run.Rig, rec.IsDouble, rec.MainDir, rec.Slots.Count);
            run.Lines.Add(s0.Initialize());
            // 診断（Unity の Initialize と同じ順。範囲は答えに書かれた物）
            s0.DiagnoseRange(rec.Lo, rec.Hi, rec.RangeNote, run.Lines.Add, run.Lines.Add);
            // 主軸の回転中心の部品の姿勢：回転中心の指定がある時は root（記録に回転中心の部品そのものは無いので、root で代える）
            Quat? pivotRot = rec.Main.RootIsModel ? null : rec.Main.Root.Rot;
            s0.DiagnoseAxes(rec.Frames, pivotRot, rec.Main.Model.Rot, rec.Lo, rec.Hi, run.Lines.Add);
            // 書き出しと同じ角度で置く（RecordTest の写し）
            if (rec.MainDir != Vec3.zero)
            {
                s0.Trial(() =>
                {
                    foreach (var smp in rec.Samples)
                    {
                        s0.PlaceAt(smp.Angle);
                        var s = new ParallelRecord.Sample { Angle = smp.Angle, Ok = s0.solveOk, Roots = new List<ParallelRecord.Pose>() };
                        for (var i = 0; i < rec.Slots.Count; i++)
                            s.Roots.Add(run.Rig.HasModel(i) ? new ParallelRecord.Pose { Has = true, Pos = run.Rig.Pos(i), Rot = run.Rig.Rot(i) } : new ParallelRecord.Pose());
                        s.Dev1 = Vec3.Distance(run.Rig.Point(ParallelLinkSolver.Pt.P2_0), run.Rig.Point(ParallelLinkSolver.Pt.P2_1));
                        s.Dev2 = rec.IsDouble ? Vec3.Distance(run.Rig.Point(ParallelLinkSolver.Pt.P5_3), run.Rig.Point(ParallelLinkSolver.Pt.P5_4)) : 0f;
                        run.Half.Add(StraightHalf(run.Rig, s0, rec));
                        run.Samples.Add(s);
                    }
                    // 表の角度ごとの一直線の近さ
                    if (s0.hasTable)
                    {
                        run.TableHalf = new double[s0.tableJ.Length];
                        for (int i = 0; i < s0.tableJ.Length; i++)
                        {
                            s0.PlaceAt((i - ParallelLinkSolver.TableHalf) * ParallelLinkSolver.TableStep);
                            run.TableHalf[i] = StraightHalf(run.Rig, s0, rec);
                        }
                    }
                });
            }
            return run;
        }

        /// <summary>記録の入力で解き直し、答えとの違いを並べる（無ければ空）。log＝ログも比べるか</summary>
        public static List<string> Compare(ParallelRecord rec, bool log, out Run run) => Compare(rec, log, out run, out _);

        /// <summary>near＝一直線の近くで、厳しい許しは越えたが近くの許しの内の違い（合否に入れず、出力に並べる）</summary>
        /// <param name="excluded">汎用の Rig の時、一直線から FrameStraightHalfDeg 未満・可動範囲の外で合否から外した違い（出力に並べる）</param>
        /// <param name="excludedInRangeKept">同じく一直線から FrameStraightHalfDeg 未満だが、可動範囲の中なので外さずふつうに合否を見た違い</param>
        public static List<string> Compare(ParallelRecord rec, bool log, out Run run, out List<string> near, bool frameRig = false,
            List<string> excluded = null, List<string> excludedInRangeKept = null)
        {
            var d = new List<string>();
            var nearList = near = new List<string>();
            excluded ??= new List<string>();
            excludedInRangeKept ??= new List<string>();
            run = Solve(rec, frameRig);
            // 一直線の近くかで許しを選び、厳しい許しを越えた物を、近くなら near、そうでなければ d に。
            // 汎用の Rig の時は、一直線のまさにその所（half < FrameStraightHalfDeg）を合否から外して excluded に（可動範囲の中なら合否に入れる）
            void Check(string what, double diff, double half, float angle, double strict, double loose)
            {
                if (diff <= strict) return;
                if (frameRig && half < FrameStraightHalfDeg)
                {
                    bool inRange = angle >= rec.Lo - 1e-3f && angle <= rec.Hi + 1e-3f;
                    if (!inRange) { excluded.Add(what); return; }
                    // 可動範囲の中は外さず、下のふつうの決まり（一直線の近くの許し）で合否を見る。数えるために印だけ残す
                    excludedInRangeKept.Add(what);
                }
                bool isNear = half < StraightHalfDeg;
                if (isNear && diff <= loose) nearList.Add(what);
                else d.Add(what);
            }
            var s0 = run.Solver;

            var solver = s0.legacyMotion ? "legacy" : (s0.linkSolverReady ? "fourBar" : "sameAngle");
            if (solver != rec.Solver) d.Add($"方式が違う（答え {rec.Solver}・こちら {solver}）");
            void Vec(string what, Vec3 e, Vec3 a, double tol) { if (!(Dist(e, a) <= tol)) d.Add($"{what}: 答え {e.ToString("R")}・こちら {a.ToString("R")}"); }
            void Num(string what, float e, float a, double tol) { if (!(float.IsNaN(e) && float.IsNaN(a)) && !(Math.Abs(e - a) <= tol)) d.Add($"{what}: 答え {e:R}・こちら {a:R}"); }
            Vec("linkN", rec.LinkN, s0.linkN, DirTol);
            Vec("linkU", rec.LinkU, s0.linkU, DirTol);
            Vec("linkV", rec.LinkV, s0.linkV, DirTol);
            Num("linkR", rec.LinkR, s0.linkR, LengthTol);
            Num("rodLenInPlane", rec.RodLenInPlane, s0.rodLenInPlane, LengthTol);
            Num("initJ2.x", rec.InitJ2x, s0.initJ2.x, LengthTol);
            Num("initJ2.y", rec.InitJ2y, s0.initJ2.y, LengthTol);
            Vec("initDir1", rec.InitDir1, s0.initDir1, LengthTol);
            Vec("initDir3", rec.InitDir3, s0.initDir3, LengthTol);
            if (rec.Dirs.Count != s0.dirs.Count) d.Add($"dirs の数が違う（答え {rec.Dirs.Count}・こちら {s0.dirs.Count}）");
            for (int i = 0; i < Math.Min(rec.Dirs.Count, s0.dirs.Count); i++) Vec($"dirs[{i}]", rec.Dirs[i], s0.dirs[i], DirTol);
            for (int i = 0; i < Math.Min(rec.Offsets.Count, s0.offsets.Count); i++)
            {
                var e = rec.Offsets[i];
                var a = s0.offsets[i];
                double m = new[] { Mathf.DeltaAngle(e.x, a.x), Mathf.DeltaAngle(e.y, a.y), Mathf.DeltaAngle(e.z, a.z) }.Max(Math.Abs);
                if (!(m <= AngleTolDeg)) d.Add($"offsets[{i}]: 答え {e.ToString("R")}・こちら {a.ToString("R")}");
            }

            // 角度ごとの表
            int tableN = s0.hasTable ? s0.tableJ.Length : 0;
            if (rec.TableJ.Count != tableN) d.Add($"表の数が違う（答え {rec.TableJ.Count}・こちら {tableN}）");
            else
            {
                for (int i = 0; i < tableN; i++)
                {
                    double dj = Math.Sqrt(Math.Pow(rec.TableJ[i].x - s0.tableJ[i].x, 2) + Math.Pow(rec.TableJ[i].y - s0.tableJ[i].y, 2));
                    double dp = Math.Abs(Mathf.DeltaAngle(rec.TablePlate[i], s0.tablePlate[i]));
                    if (double.IsNaN(dj)) dj = double.MaxValue;
                    if (double.IsNaN(dp)) dp = double.MaxValue;
                    double half = run.TableHalf != null ? run.TableHalf[i] : 90;
                    float ang = (i - ParallelLinkSolver.TableHalf) * ParallelLinkSolver.TableStep;
                    string at = $"表 主軸 {ang:0.#}°（一直線から {half:0.#}°）";
                    Check($"{at}: 連結点が {dj * 1000:0.######}mm 違う", dj, half, ang, LengthTol, NearLengthTol);
                    Check($"{at}: プレートの角度が {dp:0.######}° 違う（答え {rec.TablePlate[i]:R}・こちら {s0.tablePlate[i]:R}）", dp, half, ang, frameRig ? FrameTablePlateTolDeg : AngleTolDeg, NearAngleTolDeg);
                }
            }

            // 主軸の角度ごとの各スロットの姿勢
            if (rec.Samples.Count != run.Samples.Count) d.Add($"角度の数が違う（答え {rec.Samples.Count}・こちら {run.Samples.Count}）");
            for (int k = 0; k < Math.Min(rec.Samples.Count, run.Samples.Count); k++)
            {
                var e = rec.Samples[k];
                var a = run.Samples[k];
                double half = k < run.Half.Count ? run.Half[k] : 90;
                string at = $"主軸 {e.Angle:0.###}°（一直線から {half:0.#}°）";
                if (e.Ok != a.Ok) Check($"{at}: 解けたかが違う（答え {e.Ok}・こちら {a.Ok}）", double.MaxValue, half, e.Angle, 0, 0);
                Check($"{at} dev1: 答え {e.Dev1:R}・こちら {a.Dev1:R}", Math.Abs(e.Dev1 - a.Dev1), half, e.Angle, LengthTol, NearLengthTol);
                Check($"{at} dev2: 答え {e.Dev2:R}・こちら {a.Dev2:R}", Math.Abs(e.Dev2 - a.Dev2), half, e.Angle, LengthTol, NearLengthTol);
                for (int i = 0; i < Math.Min(e.Roots.Count, a.Roots.Count); i++)
                {
                    if (e.Roots[i].Has != a.Roots[i].Has) { d.Add($"{at} {ParallelLinkSolver.PartName(i)}: 有るかが違う"); continue; }
                    if (!e.Roots[i].Has) continue;
                    double dp = Dist(e.Roots[i].Pos, a.Roots[i].Pos), dr = AngleBetween(e.Roots[i].Rot, a.Roots[i].Rot);
                    Check($"{at} {ParallelLinkSolver.PartName(i)}: 位置が {dp * 1000:0.######}mm 違う", dp, half, e.Angle, LengthTol, NearLengthTol);
                    Check($"{at} {ParallelLinkSolver.PartName(i)}: 向きが {dr:0.######}° 違う", dr, half, e.Angle, AngleTolDeg, NearAngleTolDeg);
                }
            }

            if (log)
            {
                var full = LogNorm(rec.LogFull).Replace("\r\n", "\n").Split('\n').Select(x => x.Trim()).ToHashSet();
                foreach (var line in run.Lines)
                {
                    if (full.Contains(LogNorm(line).Trim())) continue;
                    // 汎用の Rig の時だけ、「揺動機構の解き方との差」の行は角度の数字が 0.01° 以内なら同じ（丸めの境目。2026-12-12 計画の判断）
                    // （LogNorm は 0.00 の時だけ所を伏せるので、0.00 と 0.01 の境目では形が変わる。ここは伏せる前の行で比べる）
                    if (frameRig && line.StartsWith(SimDiffHead, StringComparison.Ordinal) &&
                        NoMinusZero(rec.LogFull).Replace("\r\n", "\n").Split('\n').Any(x => SameWithin(x.Trim(), NoMinusZero(line).Trim(), 0.01))) continue;
                    d.Add($"ログに無い行：{NoMinusZero(line)}");
                }
                // ExMechParallelLinkInfo の report.Finish の 2 つ目の引数と同じ作り
                var mid = $"{(rec.IsDouble ? "ダブル、" : "")}回る軸 {s0.diagAxisText}、{s0.diagRangeText}、{s0.MethodName}";
                if (!LogNorm(rec.LogLine).Contains(LogNorm(mid))) d.Add($"ログの 1 行が違う（答え {rec.LogLine}・こちら …{mid}…）");
            }
            return d;
        }

        void Report(string label, List<string> files, bool log, out int bad, bool frameRig = false)
        {
            bad = 0;
            int samples = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var rec = ParallelRecord.Load(files[i]);
                samples += rec.Samples.Count;
                var excluded = new List<string>();
                var kept = new List<string>();
                var diffs = Compare(rec, log, out _, out var near, frameRig, excluded, kept);
                string name = Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                _out.WriteLine($"{label}{name}: 角度 {rec.Samples.Count}・表 {rec.TableJ.Count}・違い {diffs.Count}・一直線の近くで近くの許しの内 {near.Count}");
                if (frameRig)
                {
                    _out.WriteLine($"  一直線から {FrameStraightHalfDeg}° 未満で合否から外した所 {excluded.Count}（どれも可動範囲 {rec.Lo:0.###}〜{rec.Hi:0.###}° の外）・" +
                                   $"可動範囲の中で外した所 0（一直線から {FrameStraightHalfDeg}° 未満でも可動範囲の中の {kept.Count} 個はふつうの決まりで合否に入れた）");
                    foreach (var x in kept) _out.WriteLine("  ［可動範囲の中・合否に入れた］" + x);
                    foreach (var x in excluded.Take(Verbose ? 400 : 60)) _out.WriteLine("  ［合否の外］" + x);
                    if (excluded.Count > (Verbose ? 400 : 60)) _out.WriteLine($"  ［合否の外］ほか {excluded.Count - (Verbose ? 400 : 60)}");
                }
                foreach (var x in near.Take(Verbose ? 400 : 60)) _out.WriteLine("  ［一直線の近く］" + x);
                if (near.Count > (Verbose ? 400 : 60)) _out.WriteLine($"  ［一直線の近く］ほか {near.Count - (Verbose ? 400 : 60)}");
                if (diffs.Count > 0)
                {
                    bad++;
                    foreach (var x in diffs.Take(Verbose ? 200 : 20)) _out.WriteLine("  " + x);
                    if (diffs.Count > (Verbose ? 200 : 20)) _out.WriteLine($"  ほか {diffs.Count - (Verbose ? 200 : 20)}");
                }
            }
            _out.WriteLine($"{label}ファイル {files.Count}・角度 {samples}・違いのあるファイル {bad}");
        }

        [Theory]
        [InlineData("")]                                // CAD/Test の直下（Core に移した後の答え）
        [InlineData(TestRecords.D974BeforeCore)]        // CAD/Test/d974_before_core
        [InlineData(TestRecords.Mech7603BeforeCore)]       // CAD/Test/7603_before_core
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void Unityの答えと同じ(string sub)
        {
            var files = TestRecords.Find("parallel_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            Report("", files, true, out var bad);
            Assert.Equal(0, bad);
        }

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.D974BeforeCore)]
        [InlineData(TestRecords.Mech7603BeforeCore)]       // CAD/Test/7603_before_core
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void アプリの汎用のRigでもUnityの答えと同じ(string sub)
        {
            var files = TestRecords.Find("parallel_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            Report("［汎用の Rig］", files, true, out var bad, frameRig: true);
            Assert.Equal(0, bad);
        }

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.D974BeforeCore)]
        [InlineData(TestRecords.Mech7603BeforeCore)]       // CAD/Test/7603_before_core
        [InlineData(TestRecords.Mech7603AfterCore)]        // CAD/Test/7603_after_core
        public void 書き出しのparentSlotsと推した親が同じ(string sub)
        {
            var files = TestRecords.Find("parallel_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            foreach (var f in files)
            {
                var rec = ParallelRecord.Load(f);
                if (rec.ParentSlots == null)
                {
                    _out.WriteLine("parentSlots の無い書き出し（飛ばす）");
                    continue;
                }
                _out.WriteLine($"parentSlots [{string.Join(",", rec.ParentSlots)}]");
                foreach (var link in new[] { 2, 5 })
                    if (link < rec.Slots.Count && rec.Slots[link].HasModel)
                        Assert.Equal(ParentOf(rec, link), InferParentSlot(rec, link));
            }
        }

        [Fact]
        public void 参考_移す前の答えとの違い()
        {
            // 合否に入れない（一直線の所で、移す前と後で違いがあると聞いている）。違いを並べるだけ
            var files = TestRecords.Find("parallel_*.json", BeforeCore, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            Report("［参考・移す前］", files, false, out _);
        }
    }
}
