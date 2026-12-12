using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using static Kmx.CoreTests.Mechanisms.SwingRecord;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// ピストンクランク機構の試験の数字（piston_&lt;ユニット&gt;.json）を読む。書くのは Unity の PistonTestRecord（refine-URP）。形：
    /// { "unit": 名前,
    ///   "input":  { "j0", "c", "k0", "dir0": [x,y,z], "lo", "hi": ストローク m, "frames": [ { "part", "isPivot", "rot": [x,y,z,w] } ] },
    ///   "answer": { "fail": ログの 1 行 } か
    ///             { "axis": [x,y,z], "label", "pass", "thLo", "thHi", "maxDev", "radial", "minHalf", "minGap", "minGapAt",
    ///               "rodLength", "crankRadius",
    ///               "samples": [ { "stroke", "ok", "th", "rod", "pin": [x,y,z], "rodPos": [x,y,z] } ] }
    ///             のどちらにも "logLine"・"logFull"（ログの 1 行と全部） }
    /// 値は Unity の座標（左手系）のまま。数が無い所（NaN・無限）は null で書かれるので、NaN にする。
    /// </summary>
    public sealed class PistonRecord
    {
        public string Unit = "";
        public Vec3 J0, C, K0, Dir0;
        public float Lo, Hi;
        public List<PartFrame> Frames = new();

        public string Fail;
        public Vec3 Axis;
        public string Label = "";
        public bool Pass;
        public float ThLo, ThHi, MaxDev, Radial, MinHalf, MinGap, MinGapAt, RodLength, CrankRadius;
        public List<Sample> Samples = new();
        public string LogLine = "", LogFull = "";

        public struct Sample
        {
            public float Stroke;
            public bool Ok;
            public float Th, Rod;
            public Vec3 Pin, RodPos;
        }

        public static PistonRecord Load(string path) => Parse(File.ReadAllText(path));

        public static PistonRecord Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var r = new PistonRecord { Unit = root.GetProperty("unit").GetString() ?? "" };

            var input = root.GetProperty("input");
            r.J0 = V(input.GetProperty("j0"));
            r.C = V(input.GetProperty("c"));
            r.K0 = V(input.GetProperty("k0"));
            r.Dir0 = V(input.GetProperty("dir0"));
            r.Lo = F(input.GetProperty("lo"));
            r.Hi = F(input.GetProperty("hi"));
            foreach (var f in input.GetProperty("frames").EnumerateArray())
                r.Frames.Add(new PartFrame(f.GetProperty("part").GetInt32(), Q(f.GetProperty("rot")), f.GetProperty("isPivot").GetBoolean()));

            var answer = root.GetProperty("answer");
            r.LogLine = answer.GetProperty("logLine").GetString() ?? "";
            r.LogFull = answer.GetProperty("logFull").GetString() ?? "";
            if (answer.TryGetProperty("fail", out var fail))
            {
                r.Fail = fail.GetString();
                return r;
            }
            r.Axis = V(answer.GetProperty("axis"));
            r.Label = answer.GetProperty("label").GetString() ?? "";
            r.Pass = answer.GetProperty("pass").GetBoolean();
            r.ThLo = F(answer.GetProperty("thLo"));
            r.ThHi = F(answer.GetProperty("thHi"));
            r.MaxDev = F(answer.GetProperty("maxDev"));
            r.Radial = F(answer.GetProperty("radial"));
            r.MinHalf = F(answer.GetProperty("minHalf"));
            r.MinGap = F(answer.GetProperty("minGap"));
            r.MinGapAt = F(answer.GetProperty("minGapAt"));
            r.RodLength = F(answer.GetProperty("rodLength"));
            r.CrankRadius = F(answer.GetProperty("crankRadius"));
            foreach (var s in answer.GetProperty("samples").EnumerateArray())
            {
                r.Samples.Add(new Sample
                {
                    Stroke = F(s.GetProperty("stroke")),
                    Ok = s.GetProperty("ok").GetBoolean(),
                    Th = F(s.GetProperty("th")),
                    Rod = F(s.GetProperty("rod")),
                    Pin = V(s.GetProperty("pin")),
                    RodPos = V(s.GetProperty("rodPos")),
                });
            }
            return r;
        }
    }
}
