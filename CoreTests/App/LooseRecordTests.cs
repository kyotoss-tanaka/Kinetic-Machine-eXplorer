using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Shared;
using Xunit;

namespace Kmx.CoreTests.App
{
    /// <summary>ExMechLooseParts の答えの形（loose_ユニット名.json）を読み・書き・比べる（手の形。Unity の答えが届いたらその形でも読む）</summary>
    public class LooseRecordTests
    {
        const string Answer = """
        { "unit": "U", "kind": "組立の直下の部品の付け替え",
          "answer": {
            "attach": [
              { "part": "Pipe", "path": "Asm/Base/Pipe", "link": "Arm1", "linkPath": "Asm/Base/Arm1", "slot": "datas[0]",
                "localPos": [0.05, 0.03, 0], "localRot": [0, 0, 0, 1], "detail": "Arm1 9/27 点" },
              { "part": "Joint", "path": "?/Top/Joint", "link": "Head", "linkPath": "?/Top/Head", "slot": "childUnit",
                "localPos": { "x": 0, "y": 0.06, "z": 0 }, "localRot": { "x": 0, "y": 90, "z": 0 }, "detail": "Head 9/27 点" }
            ],
            "undecided": [ "Floor（どの腕より大きい）" ]
          } }
        """;

        [Fact]
        public void 答えの形を読む()
        {
            var r = LooseRecord.Parse(Answer);
            Assert.Equal("U", r.unit);
            Assert.Equal(2, r.attach.Count);
            Assert.Equal("datas[0]", r.attach[0].slot);
            Assert.Equal(new Vec3(0.05f, 0.03f, 0), r.attach[0].localPos);
            Assert.Equal(new Vec3(0, 0.06f, 0), r.attach[1].localPos);
            // 3 つの時はオイラー角
            Assert.True(FrameSpecRot(Quat.Euler(0, 90, 0), r.attach[1].localRot) < 1e-4);
            Assert.Equal(new[] { "Floor（どの腕より大きい）" }, r.undecided);
        }

        [Fact]
        public void 書いた物を読むと同じで違いは無い()
        {
            var r = LooseRecord.Parse(Answer);
            var back = LooseRecord.Parse(r.ToJson());
            Assert.Empty(LooseRecord.Compare(r, back));
            Assert.Contains("組立の直下の部品の付け替え", r.ToJson());
        }

        [Fact]
        public void 違いを並べる()
        {
            var e = LooseRecord.Parse(Answer);
            var a = LooseRecord.Parse(Answer);
            a.attach[0].localPos += new Vec3(0, 0.001f, 0);        // 1mm
            a.attach[0].detail = "Arm1 8/27 点";
            a.attach[1].slot = "main";
            a.attach[1].linkPath = "Asm/Rod";
            a.attach.Add(new LooseRecord.Attach { path = "Asm/Base/Extra", linkPath = "Asm/Base/Arm2", slot = "datas[1]" });
            a.undecided.Clear();
            a.undecided.Add("Both（2 つの腕に付いている：Arm1 9・Arm2 9/27 点）");
            var d = LooseRecord.Compare(e, a);
            Assert.Contains(d, x => x.StartsWith("Asm/Base/Pipe：ローカルの位置が 1") );
            Assert.Contains(d, x => x == "Asm/Base/Pipe：点の数が違う（答え Arm1 9/27 点・こちら Arm1 8/27 点）");
            Assert.Contains(d, x => x == "?/Top/Joint：付け先が違う（答え ?/Top/Head（childUnit）・こちら Asm/Rod（main））");
            Assert.Contains(d, x => x == "こちらは Asm/Base/Extra を Asm/Base/Arm2（datas[1]）に付けるが、答えでは付けない");
            Assert.Contains(d, x => x == "付けなかった物がこちらに無い：Floor（どの腕より大きい）");
            Assert.Contains(d, x => x.StartsWith("付けなかった物が答えに無い：Both"));
            Assert.Equal(6, d.Count);
        }

        static double FrameSpecRot(Quat a, Quat b) => Kmx.CoreTests.Frames.FrameSpec.RotDiff(a, b);
    }
}
