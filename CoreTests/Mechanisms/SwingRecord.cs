using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 揺動機構の試験の数字（swing_&lt;ユニット&gt;.json）を読む。書くのは Unity の SwingTestRecord（refine-URP）。形：
    /// { "unit": 名前,
    ///   "input":  { "a", "c", "j0", "dir0": [x,y,z], "lo", "hi": ストローク m, "frames": [ { "part", "isPivot", "rot": [x,y,z,w] } ] },
    ///   "answer": { "fail": 言葉 } か
    ///             { "axis": [x,y,z], "label", "pass", "thLo", "thHi", "maxDev", "radial",
    ///               "samples": [ { "stroke", "ok", "th", "body", "joint": [x,y,z] } ] } }
    /// 値は Unity の座標（左手系）のまま。数が無い所（NaN・無限）は null で書かれるので、NaN にする。
    /// </summary>
    public sealed class SwingRecord
    {
        public string Unit = "";
        public Vec3 A, C, J0, Dir0;
        public float Lo, Hi;
        public List<PartFrame> Frames = new();

        public string Fail;
        public Vec3 Axis;
        public string Label = "";
        public bool Pass;
        public float ThLo, ThHi, MaxDev, Radial;
        public List<Sample> Samples = new();

        public struct Sample
        {
            public float Stroke;
            public bool Ok;
            public float Th, Body;
            public Vec3 Joint;
        }

        public static SwingRecord Load(string path) => Parse(File.ReadAllText(path));

        public static SwingRecord Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var r = new SwingRecord { Unit = root.GetProperty("unit").GetString() ?? "" };

            var input = root.GetProperty("input");
            r.A = V(input.GetProperty("a"));
            r.C = V(input.GetProperty("c"));
            r.J0 = V(input.GetProperty("j0"));
            r.Dir0 = V(input.GetProperty("dir0"));
            r.Lo = F(input.GetProperty("lo"));
            r.Hi = F(input.GetProperty("hi"));
            foreach (var f in input.GetProperty("frames").EnumerateArray())
                r.Frames.Add(new PartFrame(f.GetProperty("part").GetInt32(), Q(f.GetProperty("rot")), f.GetProperty("isPivot").GetBoolean()));

            var answer = root.GetProperty("answer");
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
            foreach (var s in answer.GetProperty("samples").EnumerateArray())
            {
                r.Samples.Add(new Sample
                {
                    Stroke = F(s.GetProperty("stroke")),
                    Ok = s.GetProperty("ok").GetBoolean(),
                    Th = F(s.GetProperty("th")),
                    Body = F(s.GetProperty("body")),
                    Joint = V(s.GetProperty("joint")),
                });
            }
            return r;
        }

        internal static float F(JsonElement e) => e.ValueKind == JsonValueKind.Null ? float.NaN : e.GetSingle();

        internal static Vec3 V(JsonElement e)
        {
            var a = Arr(e, 3);
            return new Vec3(a[0], a[1], a[2]);
        }

        internal static Quat Q(JsonElement e)
        {
            var a = Arr(e, 4);
            return new Quat(a[0], a[1], a[2], a[3]);
        }

        static float[] Arr(JsonElement e, int n)
        {
            var a = new float[n];
            int i = 0;
            foreach (var x in e.EnumerateArray())
            {
                if (i >= n) throw new FormatException($"数が {n} 個より多い");
                a[i++] = F(x);
            }
            if (i != n) throw new FormatException($"数が {n} 個でない（{i} 個）");
            return a;
        }
    }
}
