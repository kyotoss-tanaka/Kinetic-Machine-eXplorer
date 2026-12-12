using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Math3D;

namespace Kmx.Shared
{
    /// <summary>
    /// ExMechLooseParts の答え（Unity の loose_ユニット名.json。unity-コーダ君の書き出し）と、写しの結果を同じ形で持ち、比べる。
    /// 形：{ "unit", "kind": "組立の直下の部品の付け替え", "answer": { "attach": [ { "part", "path", "link", "linkPath", "slot", "localPos", "localRot", "detail" } ], "undecided": [ … ] } }
    /// - path・linkPath：付け替える前の PrefabObjects からの path（無い時は「?/」＋一番上からの path）
    /// - slot："main"・"datas[i]"・"childUnit"
    /// - localPos・localRot：付け替えた直後の、付け先の腕のモデルの中のローカル（localRot は [x,y,z,w] か {x,y,z,w}。3 つならオイラー角として読む）
    /// </summary>
    public sealed class LooseRecord
    {
        public const string Kind = "組立の直下の部品の付け替え";

        public sealed class Attach
        {
            public string part = "", path = "", link = "", linkPath = "", slot = "", detail = "";
            public Vec3 localPos;
            public Quat localRot = Quat.identity;
        }

        public string unit = "";
        public readonly List<Attach> attach = new();
        public readonly List<string> undecided = new();

        /// <summary>位置の許し [m]（Unity と Godot で読み込む形が違うので、float の丸めより少し広い）・向きの許し [°]</summary>
        public const double PosTol = 1e-5, RotTolDeg = 1e-3;

        public static LooseRecord Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var r = new LooseRecord { unit = Str(root, "unit") };
            if (!root.TryGetProperty("answer", out var ans)) return r;
            if (ans.TryGetProperty("attach", out var at) && at.ValueKind == JsonValueKind.Array)
                foreach (var a in at.EnumerateArray())
                    r.attach.Add(new Attach
                    {
                        part = Str(a, "part"), path = Str(a, "path"), link = Str(a, "link"), linkPath = Str(a, "linkPath"),
                        slot = Str(a, "slot"), detail = Str(a, "detail"),
                        localPos = a.TryGetProperty("localPos", out var p) ? V3(p) : Vec3.zero,
                        localRot = a.TryGetProperty("localRot", out var q) ? Rot(q) : Quat.identity,
                    });
            if (ans.TryGetProperty("undecided", out var un) && un.ValueKind == JsonValueKind.Array)
                foreach (var u in un.EnumerateArray())
                    if (u.ValueKind == JsonValueKind.String) r.undecided.Add(u.GetString() ?? "");
            return r;
        }

        /// <summary>写しの計画（Apply の後）を同じ形にする</summary>
        public static LooseRecord From(string unit, ExMechLooseParts.Plan plan)
        {
            var r = new LooseRecord { unit = unit };
            if (plan == null) return r;
            foreach (var a in plan.Attach)
                r.attach.Add(new Attach
                {
                    part = a.part?.name ?? "", path = a.path, link = a.link?.name ?? "", linkPath = a.linkPath, slot = a.slot,
                    detail = a.detail, localPos = a.localPos, localRot = a.localRot,
                });
            r.undecided.AddRange(plan.Undecided);
            return r;
        }

        /// <summary>同じ形の JSON（localRot は [x,y,z,w]）</summary>
        public string ToJson()
        {
            static float[] P(Vec3 v) => new[] { v.x, v.y, v.z };
            var o = new
            {
                unit,
                kind = Kind,
                answer = new
                {
                    attach = attach.Select(a => new
                    {
                        a.part, a.path, a.link, a.linkPath, a.slot,
                        localPos = P(a.localPos),
                        localRot = new[] { a.localRot.x, a.localRot.y, a.localRot.z, a.localRot.w },
                        a.detail,
                    }),
                    undecided,
                },
            };
            return JsonSerializer.Serialize(o, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        }

        /// <summary>
        /// 答えと比べた違い（無ければ空）。付ける部品は path で組にし、付け先（linkPath・slot）・ローカル（PosTol・RotTolDeg）・detail を比べる。
        /// 付けなかった物は並びを問わず文で比べる
        /// </summary>
        public static List<string> Compare(LooseRecord answer, LooseRecord ours)
        {
            var d = new List<string>();
            var mine = ours.attach.GroupBy(a => a.path).ToDictionary(g => g.Key, g => g.First());
            var seen = new HashSet<string>();
            foreach (var e in answer.attach)
            {
                seen.Add(e.path);
                if (!mine.TryGetValue(e.path, out var a))
                {
                    d.Add($"答えでは {e.path} を {e.linkPath}（{e.slot}）に付けるが、こちらは付けない");
                    continue;
                }
                if (a.linkPath != e.linkPath || a.slot != e.slot)
                    d.Add($"{e.path}：付け先が違う（答え {e.linkPath}（{e.slot}）・こちら {a.linkPath}（{a.slot}））");
                var dp = (a.localPos - e.localPos).magnitude;
                if (dp > PosTol) d.Add($"{e.path}：ローカルの位置が {dp * 1000:0.######}mm 違う");
                var dr = RotDiffDeg(a.localRot, e.localRot);
                if (dr > RotTolDeg) d.Add($"{e.path}：ローカルの向きが {dr:0.######}° 違う");
                if (a.detail != e.detail) d.Add($"{e.path}：点の数が違う（答え {e.detail}・こちら {a.detail}）");
            }
            foreach (var a in ours.attach.Where(a => !seen.Contains(a.path)))
                d.Add($"こちらは {a.path} を {a.linkPath}（{a.slot}）に付けるが、答えでは付けない");
            foreach (var u in answer.undecided.Except(ours.undecided)) d.Add($"付けなかった物がこちらに無い：{u}");
            foreach (var u in ours.undecided.Except(answer.undecided)) d.Add($"付けなかった物が答えに無い：{u}");
            return d;
        }

        /// <summary>2 つの向きの間の角度 [°]（b⁻¹·a の回転の角度。acos は 1 の近くで粗いので atan2 で出す）</summary>
        static double RotDiffDeg(Quat a, Quat b)
        {
            double ax = a.x, ay = a.y, az = a.z, aw = a.w, bx = -b.x, by = -b.y, bz = -b.z, bw = b.w;
            var w = bw * aw - bx * ax - by * ay - bz * az;
            var x = bw * ax + bx * aw + by * az - bz * ay;
            var y = bw * ay - bx * az + by * aw + bz * ax;
            var z = bw * az + bx * ay - by * ax + bz * aw;
            return 2 * Math.Atan2(Math.Sqrt(x * x + y * y + z * z), Math.Abs(w)) * 180 / Math.PI;
        }

        static string Str(JsonElement o, string k) =>
            o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        static float[] Nums(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array) return e.EnumerateArray().Select(x => x.GetSingle()).ToArray();
            if (e.ValueKind == JsonValueKind.Object)
            {
                var keys = e.TryGetProperty("w", out _) ? new[] { "x", "y", "z", "w" } : new[] { "x", "y", "z" };
                return keys.Select(k => e.TryGetProperty(k, out var v) ? v.GetSingle() : 0f).ToArray();
            }
            if (e.ValueKind == JsonValueKind.String)
                return (e.GetString() ?? "").Trim('(', ')', ' ').Split(',')
                    .Select(s => float.Parse(s.Trim(), CultureInfo.InvariantCulture)).ToArray();
            return Array.Empty<float>();
        }

        static Vec3 V3(JsonElement e)
        {
            var n = Nums(e);
            return n.Length >= 3 ? new Vec3(n[0], n[1], n[2]) : Vec3.zero;
        }

        static Quat Rot(JsonElement e)
        {
            var n = Nums(e);
            if (n.Length >= 4) return new Quat(n[0], n[1], n[2], n[3]);
            if (n.Length == 3) return Quat.Euler(n[0], n[1], n[2]);
            return Quat.identity;
        }
    }
}
