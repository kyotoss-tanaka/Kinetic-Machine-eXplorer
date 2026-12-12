using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Kmx.Shared
{
    /// <summary>
    /// 時刻ごとの動きの答え（timeline_&lt;機番&gt;.json。refine-URP a22d0f8 の TimelineTestRecord・版 1）を読む。
    /// input の units（物の見出し）と、answer.frames（u は units と同じ並び。姿勢 1 つは 14 個）
    /// </summary>
    public sealed class TimelineRecord
    {
        public int Version;
        public string MechId;
        public int CycleMs, Cycles, T0;
        public double FixedDeltaTime;
        public readonly List<RUnit> Units = new();
        public readonly List<Frame> Frames = new();

        public sealed class RUnit
        {
            public string Name, CadPath, LivePath;
            public bool IsRotate;
            public TimelineTargets.ObjHead Move;
            public int MechIndex = -1, ExType = -1;
            public readonly List<(string slot, TimelineTargets.ObjHead head)> Slots = new();
            public readonly List<(string name, string parentUnit, TimelineTargets.ObjHead head)> Chuck = new();
        }

        /// <summary>物 1 つの姿勢（r・p・m。無い物は null。14 個ずつ）</summary>
        public sealed record ObjPose(double[] R, double[] P, double[] M);

        public sealed class UnitFrame
        {
            public double[] Inner;
            public ObjPose Move;
            public readonly List<ObjPose> Slots = new();
            public readonly List<ObjPose> Chuck = new();
        }

        public sealed class Frame
        {
            public int T;
            public readonly List<UnitFrame> U = new();
        }

        public static TimelineRecord Load(string path) => Parse(File.ReadAllBytes(path));

        public static TimelineRecord Parse(byte[] json)
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            var r = new TimelineRecord();
            var input = doc.RootElement.GetProperty("input");
            r.Version = input.GetProperty("version").GetInt32();
            r.MechId = Str(input, "mechId");
            r.CycleMs = Int(input, "cycleMs");
            r.Cycles = Int(input, "cycles");
            r.T0 = Int(input, "t0");
            if (input.TryGetProperty("fixedDeltaTime", out var fd)) r.FixedDeltaTime = fd.GetDouble();
            foreach (var u in input.GetProperty("units").EnumerateArray())
            {
                var ru = new RUnit
                {
                    Name = Str(u, "unit"),
                    CadPath = Str(u, "cadPath"),
                    LivePath = Str(u, "livePath"),
                    IsRotate = u.TryGetProperty("isRotate", out var ir) && ir.ValueKind == JsonValueKind.True,
                    Move = Head(u.GetProperty("move")),
                };
                if (u.TryGetProperty("mechIndex", out var mi)) ru.MechIndex = mi.GetInt32();
                if (u.TryGetProperty("exType", out var et)) ru.ExType = et.GetInt32();
                if (u.TryGetProperty("slots", out var slots))
                    foreach (var s in slots.EnumerateArray()) ru.Slots.Add((Str(s, "slot"), Head(s)));
                if (u.TryGetProperty("chuck", out var chuck))
                    foreach (var c in chuck.EnumerateArray()) ru.Chuck.Add((Str(c, "name"), Str(c, "parentUnit"), Head(c)));
                r.Units.Add(ru);
            }
            if (doc.RootElement.TryGetProperty("answer", out var answer) && answer.TryGetProperty("frames", out var frames))
            {
                foreach (var f in frames.EnumerateArray())
                {
                    var fr = new Frame { T = f.GetProperty("t").GetInt32() };
                    foreach (var u in f.GetProperty("u").EnumerateArray())
                    {
                        var uf = new UnitFrame
                        {
                            Inner = Nums(u.GetProperty("i")),
                            Move = Pose(u.GetProperty("move")),
                        };
                        if (u.TryGetProperty("slots", out var ss)) uf.Slots.AddRange(ss.EnumerateArray().Select(Pose));
                        if (u.TryGetProperty("chuck", out var cs)) uf.Chuck.AddRange(cs.EnumerateArray().Select(Pose));
                        fr.U.Add(uf);
                    }
                    r.Frames.Add(fr);
                }
            }
            return r;
        }

        static TimelineTargets.ObjHead Head(JsonElement e) => new(
            Str(e, "cadPath"), Str(e, "wrap"), Str(e, "livePath"), Str(e, "parentLivePath"),
            Str(e, "pivotLivePath"), Str(e, "pivotParentLivePath"), Str(e, "modelLivePath"), Str(e, "modelParentLivePath"));

        static ObjPose Pose(JsonElement e) => new(
            e.TryGetProperty("r", out var r) ? Nums(r) : null,
            e.TryGetProperty("p", out var p) ? Nums(p) : null,
            e.TryGetProperty("m", out var m) ? Nums(m) : null);

        static double[] Nums(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(x => x.GetDouble()).ToArray() : null;

        static string Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    }
}
