using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.CoreTests.Mechanisms;
using Xunit;
using Xunit.Abstractions;
using Mathf = Kmx.Core.Math3D.KMath;

namespace Kmx.CoreTests.Frames
{
    /// <summary>
    /// TestFrame（CoreTests 用の IFrame の作り）が、Unity の Transform と同じ決まりで動くか（FrameSpec）と、
    /// Unity が書き出した姿勢（slider_／lever_／geneva_*.json）のオイラー角を、Core の Quat.eulerAngles で同じに出せるか
    /// </summary>
    public class TestFrameTests
    {
        readonly ITestOutputHelper _out;
        public TestFrameTests(ITestOutputHelper output) => _out = output;

        public static IEnumerable<object[]> Specs => FrameSpec.All.Keys.Select(k => new object[] { k });

        [Theory]
        [MemberData(nameof(Specs))]
        public void Transformと同じ決まり(string spec) =>
            FrameSpec.All[spec]((name, parent) => new TestFrame(name, (TestFrame)parent));

        /// <summary>
        /// 書き出しの姿勢ごとに、localRot から Core の Quat.eulerAngles で出した角度と、Unity の localEulerAngles を比べる。
        /// 姿勢として同じ（Euler に戻すと同じ回転）かと、角度の値そのものが同じか（0〜360 の取り方・ジンバルロックの所の決め方）を数える
        /// </summary>
        /// <summary>
        /// X が ±90° の近く（sinX がこれより大きい）の所は、Unity は Z を 0 にして Y に寄せる（Core の Quat.eulerAngles とは分かれ目が違う）ので参考に並べる。
        /// 書き出しで分かっているのは sinX＝0.99999946（X＝89.94°）の 1 つだけ。Unity の Y は 2·atan2(q.y, q.w) と同じだった
        /// </summary>
        const double LockSin = 0.9999;

        [Theory]
        [InlineData("")]
        [InlineData(TestRecords.D974BeforeCore)]
        public void Unityのオイラー角とCoreのeulerAngles(string sub)
        {
            var files = new[] { "slider", "lever", "geneva" }
                .SelectMany(p => TestRecords.Find(p + "_*.json", sub, out _) ?? new List<string>()).ToList();
            if (files.Count == 0)
            {
                _out.WriteLine($"CAD/Test{(sub == "" ? "" : "/" + sub)} に書き出しが無いので飛ばす");
                return;
            }
            int poses = 0, same = 0, outOfRange = 0;
            double maxValue = 0, maxSinSame = 0, minSinDiff = 1, maxOut = 0;
            var bad = new List<string>();
            var nearLock = new List<string>();
            foreach (var f in files)
            {
                var r = ExMechRecord.Load(f);
                var all = r.InputSlots.Concat(r.Samples.SelectMany(s => s.Slots)).Where(s => s.HasModel)
                    .SelectMany(s => new[] { (s.Name + ".root", s.Root), (s.Name + ".model", s.Model) }).Where(p => p.Item2.Has).ToList();
                // 機構の値の中の姿勢（点・空間。GameObject・IFrame）も
                foreach (var fs in new[] { r.Fields }.Concat(r.Samples.Select(s => s.Fields)))
                    foreach (var kv in fs)
                        if (kv.Value.ValueKind == System.Text.Json.JsonValueKind.Object) all.Add((kv.Key, ExMechRecord.PoseOf(kv.Value)));
                foreach (var (slot, p) in all)
                {
                    poses++;
                    var q = p.LocalRot.normalized;
                    var e = q.eulerAngles;
                    var u = p.LocalEuler;
                    if (u.x < 0 || u.y < 0 || u.z < 0 || u.x >= 360 || u.y >= 360 || u.z >= 360)
                    {
                        outOfRange++;
                        maxOut = Math.Max(maxOut, new[] { -u.x, -u.y, -u.z, u.x - 360, u.y - 360, u.z - 360 }.Max());
                    }
                    // X の sin（1 に近いとジンバルロックの近く）
                    double sinX = Math.Abs(-2.0 * ((double)q.y * q.z - (double)q.w * q.x));
                    // 0 と 360 のような巻き戻しは同じとみなし、値の差を見る
                    double dv = new[] { Mathf.DeltaAngle(u.x, e.x), Mathf.DeltaAngle(u.y, e.y), Mathf.DeltaAngle(u.z, e.z) }.Max(Math.Abs);
                    maxValue = Math.Max(maxValue, dv);
                    if (dv <= 1e-3)
                    {
                        same++;
                        maxSinSame = Math.Max(maxSinSame, sinX);
                        continue;
                    }
                    minSinDiff = Math.Min(minSinDiff, sinX);
                    var line = $"{slot}：Unity {u.ToString("R")}・Core {e.ToString("R")}・sinX {sinX:R}・2atan2(y,w) {Mathf.Repeat(2f * Mathf.Atan2(q.y, q.w) * Mathf.Rad2Deg, 360f):R}・" +
                        $"Unity の角度と姿勢の差 {FrameSpec.RotDiff(Quat.Euler(u).normalized, q):0.000000}";
                    if (TestRecords.Verbose) line = Path.GetFileName(f) + " " + line;
                    (sinX > LockSin ? nearLock : bad).Add(line);
                }
            }
            _out.WriteLine($"姿勢 {poses}・角度の値が 0.001° 以内で同じ {same}（違いの最大 {maxValue:0.######}°）・0〜360 の外 {outOfRange}（外れ最大 {maxOut:G3}°）");
            _out.WriteLine($"同じ物の sinX 最大 {maxSinSame:R}・違う物の sinX 最小 {(minSinDiff < 1 ? minSinDiff.ToString("R") : "－")}");
            foreach (var x in nearLock.Distinct()) _out.WriteLine("  ジンバルロックの近く（参考）：" + x);
            foreach (var x in bad.Distinct()) _out.WriteLine("  違う：" + x);
            Assert.Empty(bad);
        }
    }
}
