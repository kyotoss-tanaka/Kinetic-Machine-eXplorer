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
        /// 姿勢として同じ（Euler に戻すと同じ回転）かと、角度の値そのものが同じか（0〜360 の取り方・ジンバルロックの所の決め方）を見る。
        /// X が ±90° のごく近く（sinX＝0.99999946）で Unity は Z を 0 にして Y＝2·atan2(q.y, q.w) にする。40bd1ce で Core も同じにしたので、全部同じになるはず
        /// </summary>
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
                    bad.Add(line);
                }
            }
            _out.WriteLine($"姿勢 {poses}・角度の値が 0.001° 以内で同じ {same}（違いの最大 {maxValue:0.######}°）・0〜360 の外 {outOfRange}（外れ最大 {maxOut:G3}°）");
            _out.WriteLine($"同じ物の sinX 最大 {maxSinSame:R}・違う物の sinX 最小 {(minSinDiff < 1 ? minSinDiff.ToString("R") : "－")}");
            foreach (var x in bad.Distinct()) _out.WriteLine("  違う：" + x);
            Assert.Empty(bad);
        }
    }
}
