using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Kmx.Core.Math3D;
using static Kmx.CoreTests.Mechanisms.SwingRecord;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// 並行リンク機構の試験の数字（parallel_&lt;ユニット&gt;.json）を読む。書くのは Unity の ParallelLinkTestRecord（refine-URP）。形：
    /// { "unit": 名前,
    ///   "input":  { "isDouble", "mainDir": [x,y,z], "main": スロット, "slots": [スロット（0〜5）], "rangeValues": [..], "rangeSource",
    ///               "frames": [ { "part": 部位の名前, "pivot", "rot": [x,y,z,w] } ] },
    ///     スロット＝{ "name", "hasModel", "rootIsModel", "root": 姿勢, "model": 姿勢 }、姿勢＝{ "pos", "rot", "localRot", "localEuler", "parentRot" } か null
    ///   "answer": { "solver": "fourBar"/"legacy"/"sameAngle", "lo", "hi", "rangeNote", "linkN", "linkU", "linkV", "linkR", "rodLenInPlane",
    ///               "initJ2": [x,y], "initDir1", "initDir3", "dirs": [..], "offsets": [..], "tableStep", "tableJ": [[x,y]..], "tablePlate": [..], "parentSlots": [..]（新しい書き出しだけ）,
    ///               "samples": [ { "angle", "ok", "dev1", "dev2", "roots": [姿勢（スロット 0〜）] } ], "logLine", "logFull" } }
    /// 値は Unity の座標（左手系）のまま。数が無い所は null で書かれるので、NaN にする。
    /// </summary>
    public sealed class ParallelRecord
    {
        public struct Pose
        {
            public bool Has;
            public Vec3 Pos, LocalEuler;
            public Quat Rot, LocalRot, ParentRot;
        }

        public struct Slot
        {
            public string Name;
            public bool HasModel, RootIsModel;
            public Pose Root, Model;
        }

        public struct Sample
        {
            public float Angle;
            public bool Ok;
            public float Dev1, Dev2;
            public List<Pose> Roots;
        }

        public string Unit = "";
        public bool IsDouble;
        public Vec3 MainDir;
        public Slot Main;
        public List<Slot> Slots = new();
        public List<(string part, Quat rot, bool pivot)> Frames = new();

        public string Solver = "";
        public float Lo, Hi;
        public string RangeNote = "";
        public Vec3 LinkN, LinkU, LinkV, InitDir1, InitDir3;
        public float LinkR, RodLenInPlane, InitJ2x, InitJ2y, TableStep;
        public List<Vec3> Dirs = new(), Offsets = new();
        public List<(float x, float y)> TableJ = new();
        public List<float> TablePlate = new();
        /// <summary>
        /// スロットごとの、初期化の後の root の親（スロットの番号。−2＝主軸、−1＝スロットではない・親なし）。
        /// refine-URP の 2026-12-12 22:15 の書き出しから。無い古い書き出しは null
        /// </summary>
        public List<int> ParentSlots;
        public List<Sample> Samples = new();
        public string LogLine = "", LogFull = "";

        public static ParallelRecord Load(string path) => Parse(File.ReadAllText(path));

        public static ParallelRecord Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var r = new ParallelRecord { Unit = root.GetProperty("unit").GetString() ?? "" };

            var input = root.GetProperty("input");
            r.IsDouble = input.GetProperty("isDouble").GetBoolean();
            r.MainDir = V(input.GetProperty("mainDir"));
            r.Main = SlotOf(input.GetProperty("main"));
            foreach (var s in input.GetProperty("slots").EnumerateArray()) r.Slots.Add(SlotOf(s));
            foreach (var f in input.GetProperty("frames").EnumerateArray())
                r.Frames.Add((f.GetProperty("part").GetString() ?? "", Q(f.GetProperty("rot")), f.GetProperty("pivot").GetBoolean()));

            var a = root.GetProperty("answer");
            r.Solver = a.GetProperty("solver").GetString() ?? "";
            r.Lo = F(a.GetProperty("lo"));
            r.Hi = F(a.GetProperty("hi"));
            r.RangeNote = a.GetProperty("rangeNote").GetString() ?? "";
            r.LinkN = V(a.GetProperty("linkN"));
            r.LinkU = V(a.GetProperty("linkU"));
            r.LinkV = V(a.GetProperty("linkV"));
            r.LinkR = F(a.GetProperty("linkR"));
            r.RodLenInPlane = F(a.GetProperty("rodLenInPlane"));
            var j2 = a.GetProperty("initJ2");
            r.InitJ2x = F(j2[0]);
            r.InitJ2y = F(j2[1]);
            r.InitDir1 = V(a.GetProperty("initDir1"));
            r.InitDir3 = V(a.GetProperty("initDir3"));
            foreach (var v in a.GetProperty("dirs").EnumerateArray()) r.Dirs.Add(V(v));
            foreach (var v in a.GetProperty("offsets").EnumerateArray()) r.Offsets.Add(V(v));
            r.TableStep = F(a.GetProperty("tableStep"));
            foreach (var v in a.GetProperty("tableJ").EnumerateArray()) r.TableJ.Add((F(v[0]), F(v[1])));
            foreach (var v in a.GetProperty("tablePlate").EnumerateArray()) r.TablePlate.Add(F(v));
            if (a.TryGetProperty("parentSlots", out var ps))
            {
                r.ParentSlots = new List<int>();
                foreach (var v in ps.EnumerateArray()) r.ParentSlots.Add(v.GetInt32());
            }
            foreach (var s in a.GetProperty("samples").EnumerateArray())
            {
                var smp = new Sample
                {
                    Angle = F(s.GetProperty("angle")),
                    Ok = s.GetProperty("ok").GetBoolean(),
                    Dev1 = F(s.GetProperty("dev1")),
                    Dev2 = F(s.GetProperty("dev2")),
                    Roots = new List<Pose>(),
                };
                foreach (var p in s.GetProperty("roots").EnumerateArray()) smp.Roots.Add(PoseOf(p));
                r.Samples.Add(smp);
            }
            r.LogLine = a.GetProperty("logLine").GetString() ?? "";
            r.LogFull = a.GetProperty("logFull").GetString() ?? "";
            return r;
        }

        static Slot SlotOf(JsonElement e) => new Slot
        {
            Name = e.GetProperty("name").GetString() ?? "",
            HasModel = e.GetProperty("hasModel").GetBoolean(),
            RootIsModel = e.GetProperty("rootIsModel").GetBoolean(),
            Root = PoseOf(e.GetProperty("root")),
            Model = PoseOf(e.GetProperty("model")),
        };

        static Pose PoseOf(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Null) return new Pose();
            return new Pose
            {
                Has = true,
                Pos = V(e.GetProperty("pos")),
                Rot = Q(e.GetProperty("rot")),
                LocalRot = Q(e.GetProperty("localRot")),
                LocalEuler = V(e.GetProperty("localEuler")),
                ParentRot = Q(e.GetProperty("parentRot")),
            };
        }
    }
}
