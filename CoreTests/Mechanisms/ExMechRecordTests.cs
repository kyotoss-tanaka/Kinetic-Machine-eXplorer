using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.CoreTests.Frames;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// スライダークランク・レバー・ゼネバ機構を、Unity の書き出し（slider_／lever_／geneva_*.json）の入力から TestFrame で組み直して丸ごと通し（ExMechRig）、
    /// 答え（初期化の後の機構の値・値ごとの様子・ログ）と比べる。
    /// - CAD/Test 直下（Core に移した後の答え。parentSlot・children 付き）：違いが無いことを確かめる。
    /// - d974_before_core（移す前の答え。children が無いので pntFarObject を子 1 つとして入れる）：違いを参考に並べる。
    /// 許す差は並行リンクと同じ考え方（Transform を通す分の float の差）：長さ 1µm・角度 1e-3°。
    /// （客先のデータなので、ファイルは試験に入れない。名前は KMX_TEST_VERBOSE=1 の時だけ出す）
    /// </summary>
    public class ExMechRecordTests
    {
        readonly ITestOutputHelper _out;
        public ExMechRecordTests(ITestOutputHelper output) => _out = output;

        public const double LengthTol = 1e-6;
        public const double AngleTolDeg = 1e-3;
        /// <summary>姿勢の差（RotDiff：成分の差）に直した角度の許し。1e-3° ≒ 8.7e-6</summary>
        static readonly double RotTol = Math.Sin(AngleTolDeg * Math.PI / 360) * 1.0001;

        /// <summary>比べた結果（違い・最大）</summary>
        public sealed class Result
        {
            public int Compared;
            public double MaxLen, MaxRot, MaxNum, MaxAngle;
            public readonly List<string> Diffs = new();
            public readonly HashSet<string> NotCompared = new();
        }

        static double Len(Vec3 a, Vec3 b) => Vec3.Distance(a, b);

        /// <summary>度の 3 つ（nowAngle・initDirvenAng・initSliderAng など）か</summary>
        static bool IsAngles(string where)
        {
            var name = where.Split(' ').Last();
            name = name.Substring(name.LastIndexOf('.') + 1);
            return name.Contains("Angle") || name.EndsWith("Ang", StringComparison.Ordinal);
        }

        /// <summary>1 つの値を比べる（書き出しの JSON と、こちらの値）</summary>
        static void One(Result res, string where, JsonElement e, object mine)
        {
            switch (mine)
            {
                case ValueTuple<Vec3, Quat> fr:
                    if (e.ValueKind != JsonValueKind.Object) { res.Diffs.Add($"{where}：書き出しは枠でない"); return; }
                    var p = ExMechRecord.PoseOf(e);
                    Pose(res, where, p.Pos, p.Rot, fr.Item1, fr.Item2);
                    return;
                case Vec3 v:
                {
                    var r = SwingRecord.V(e);
                    res.Compared++;
                    if (IsAngles(where))
                    {
                        // オイラー角（度）：360 の巻き戻しは同じ（Unity は −0.0001° までの負をそのまま返す。Core は 360 近くにする）
                        var da = Math.Max(Math.Abs(KMath.DeltaAngle(r.x, v.x)), Math.Max(Math.Abs(KMath.DeltaAngle(r.y, v.y)), Math.Abs(KMath.DeltaAngle(r.z, v.z))));
                        res.MaxAngle = Math.Max(res.MaxAngle, da);
                        if (!(da <= AngleTolDeg)) res.Diffs.Add($"{where}：答え {r.ToString("R")}・こちら {v.ToString("R")}（差 {da:G3}°）");
                        return;
                    }
                    var d = Len(r, v);
                    // 位置（m）と向き（長さ 1）：長さの許しで見る（向きは 1e-6 ≒ 6e-5°）
                    res.MaxNum = Math.Max(res.MaxNum, d);
                    if (!(d <= Math.Max(LengthTol, 1e-6 * r.magnitude))) res.Diffs.Add($"{where}：答え {r.ToString("R")}・こちら {v.ToString("R")}（差 {d:G3}）");
                    return;
                }
                case Quat q:
                {
                    var r = SwingRecord.Q(e);
                    var d = FrameSpec.RotDiff(r.normalized, q.normalized);
                    res.Compared++;
                    res.MaxRot = Math.Max(res.MaxRot, d);
                    if (!(d <= RotTol)) res.Diffs.Add($"{where}：答え {r.ToString("R")}・こちら {q.ToString("R")}（差 {d:G3}）");
                    return;
                }
                case float f:
                {
                    var r = SwingRecord.F(e);
                    var d = Math.Abs(r - f);
                    res.Compared++;
                    if (float.IsNaN(r) && float.IsNaN(f)) return;
                    res.MaxNum = Math.Max(res.MaxNum, d);
                    // 角度（度）・長さ（m）の両方があるので、角度の許しと、値の大きさの 1e-6 の割合の大きい方
                    if (!(d <= Math.Max(AngleTolDeg, 1e-6 * Math.Abs(r)))) res.Diffs.Add($"{where}：答え {r:R}・こちら {f:R}");
                    return;
                }
                case bool b:
                    res.Compared++;
                    if (e.ValueKind != (b ? JsonValueKind.True : JsonValueKind.False)) res.Diffs.Add($"{where}：答え {e}・こちら {b}");
                    return;
                case null:
                    res.Compared++;
                    if (e.ValueKind != JsonValueKind.Null) res.Diffs.Add($"{where}：答えは値あり・こちら null");
                    return;
                default:
                    res.NotCompared.Add(where.Split('：')[0].Split(' ').Last());
                    return;
            }
        }

        static void Pose(Result res, string where, Vec3 rp, Quat rr, Vec3 mp, Quat mr)
        {
            var dl = Len(rp, mp);
            var dr = FrameSpec.RotDiff(rr.normalized, mr.normalized);
            res.Compared++;
            res.MaxLen = Math.Max(res.MaxLen, dl);
            res.MaxRot = Math.Max(res.MaxRot, dr);
            if (!(dl <= LengthTol) || !(dr <= RotTol))
                res.Diffs.Add($"{where}：位置の差 {dl * 1000:0.######}mm・姿勢の差 {dr:G3}（答え {rp.ToString("F6")} {rr.ToString("F6")}・こちら {mp.ToString("F6")} {mr.ToString("F6")}）");
        }

        static void FieldsOf(Result res, string where, Dictionary<string, JsonElement> rec, Dictionary<string, object> mine)
        {
            foreach (var kv in rec)
            {
                if (!mine.TryGetValue(kv.Key, out var v))
                {
                    res.NotCompared.Add(kv.Key);
                    continue;
                }
                // ガイドの向きは書き出しの値を入れているので比べない
                if (kv.Key == "ExMechInfo._guideDir" && v is Vec3 && where == "初期化の後") { }
                One(res, $"{where} {kv.Key}", kv.Value, v);
            }
        }

        /// <summary>機構を通して書き出しの答えと比べる</summary>
        public static Result Compare(ExMechRecord rec, ExMechRig rig)
        {
            var res = new Result();
            FieldsOf(res, "初期化の後", rec.Fields, rig.Fields);
            if (rec.Samples.Count != rig.Samples.Count) res.Diffs.Add($"値の数が違う（{rec.Samples.Count}・{rig.Samples.Count}）");
            for (int i = 0; i < Math.Min(rec.Samples.Count, rig.Samples.Count); i++)
            {
                var r = rec.Samples[i];
                var m = rig.Samples[i];
                var at = $"値 {r.Value:0.###}";
                res.Compared++;
                if (r.Ok != m.Ok) res.Diffs.Add($"{at} ok：答え {r.Ok}・こちら {m.Ok}");
                One(res, $"{at} nowPos", Json(r.NowPos), m.NowPos);
                One(res, $"{at} nowAngle", Json(r.NowAngle), m.NowAngle);
                foreach (var s in r.Slots.Where(s => s.HasModel))
                {
                    if (m.Slots.TryGetValue(s.Name + ".root", out var mr)) Pose(res, $"{at} {s.Name}.root", s.Root.Pos, s.Root.Rot, mr.pos, mr.rot);
                    if (m.Slots.TryGetValue(s.Name + ".model", out var mm)) Pose(res, $"{at} {s.Name}.model", s.Model.Pos, s.Model.Rot, mm.pos, mm.rot);
                }
                FieldsOf(res, at, r.Fields, m.Fields);
            }
            return res;
        }

        static JsonElement Json(Vec3 v) => JsonDocument.Parse(FormattableString.Invariant($"[{v.x:R},{v.y:R},{v.z:R}]")).RootElement;

        /// <summary>
        /// ログをそろえる（並行リンクと同じ考え方）："-0.00" を "0.00" に。ずれが 0.00 の時の場所（「0.00mm（49.9°）」の角度）は、
        /// float の丸めで最大の刻みが入れ替わるだけなので伏せる
        /// </summary>
        static string LogNorm(string s)
        {
            s = s.Replace("-0.00", "0.00");
            return System.Text.RegularExpressions.Regex.Replace(s, @"(?<![0-9.])0\.00(mm|°)（-?[0-9.]+(°|mm)）", "0.00$1（－）");
        }

        /// <summary>ログ：1 行が同じか、Core の出した行が全部ログにあるか</summary>
        public static List<string> CompareLog(ExMechRecord rec, ExMechRig rig)
        {
            var d = new List<string>();
            var (line, _) = rig.Log();
            if (LogNorm(line) != LogNorm(rec.LogLine)) d.Add($"1 行：答え「{rec.LogLine}」・こちら「{line}」");
            var full = LogNorm(rec.LogFull);
            var lines = full.Split('\n').Select(x => x.Trim()).ToList();
            foreach (var w in rig.Warns.Concat(rig.Details).SelectMany(x => x.Split('\n')).Select(x => LogNorm(x.TrimStart())))
                if (!full.Contains(w))
                {
                    var head = w.Substring(0, Math.Min(12, w.Length));
                    var near = lines.FirstOrDefault(x => x.Contains(head)) ?? "（無し）";
                    d.Add($"ログに無い行：こちら「{w}」・答え「{near}」");
                }
            return d;
        }

        public static IEnumerable<object[]> Cases()
        {
            foreach (var p in new[] { "slider", "lever", "geneva" })
                foreach (var sub in new[] { "", TestRecords.D974BeforeCore, TestRecords.D974AfterSliderFix })
                    yield return new object[] { p, sub };
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void Unityの答えと同じ(string prefix, string sub)
        {
            var files = TestRecords.Find(prefix + "_*.json", sub, out var skip);
            if (files == null)
            {
                _out.WriteLine(skip);
                return;
            }
            bool reference = sub == TestRecords.D974BeforeCore;
            int bad = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var rec = ExMechRecord.Load(files[i]);
                string name = TestRecords.Verbose ? Path.GetFileName(files[i]) : $"{i + 1} 個目";
                ExMechRig rig;
                try
                {
                    rig = ExMechRig.Run(rec);
                }
                catch (Exception ex)
                {
                    bad++;
                    _out.WriteLine($"{name}：通せない（{ex.GetType().Name}：{ex.Message}）");
                    _out.WriteLine(ex.StackTrace);
                    continue;
                }
                var res = Compare(rec, rig);
                var log = CompareLog(rec, rig);
                _out.WriteLine($"{name}：比べた {res.Compared}・違い {res.Diffs.Count}・ログの違い {log.Count}（位置の差最大 {res.MaxLen * 1000:0.######}mm・姿勢 {res.MaxRot:G3}・角度 {res.MaxAngle:G3}°・値 {res.MaxNum:G3}。" +
                    $"子＝{rig.ChildrenFrom}・立てた親の食い違い {rig.StandInMismatch * 1000:0.######}mm）");
                foreach (var x in res.Diffs.Take(12)) _out.WriteLine("  " + x);
                if (res.Diffs.Count > 12) _out.WriteLine($"  ほか {res.Diffs.Count - 12}");
                foreach (var x in log.Take(6)) _out.WriteLine("  " + x);
                if (res.NotCompared.Count > 0) _out.WriteLine("  比べていない値：" + string.Join("・", res.NotCompared.OrderBy(x => x, StringComparer.Ordinal)));
                if (res.Diffs.Count > 0 || log.Count > 0) bad++;
            }
            if (reference)
            {
                _out.WriteLine($"移す前の答え（参考）：違いのあるファイル {bad}/{files.Count}");
                return;
            }
            Assert.Equal(0, bad);
        }
    }
}
