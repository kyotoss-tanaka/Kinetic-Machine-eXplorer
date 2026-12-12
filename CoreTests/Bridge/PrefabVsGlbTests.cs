using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Kmx.Bridge;
using Kmx.Core.Math3D;
using Xunit;
using Xunit.Abstractions;

namespace Kmx.CoreTests.Bridge
{
    /// <summary>
    /// 本物の機械で、Unity のプレハブの部品の世界の位置・回転を座標の変換で直した物が、GLB の同じ部品と合うかを見る。
    /// 客先のデータは試験のファイルに入れない：作業フォルダを環境変数 KMX_TEST_WORK_DIR で渡す
    /// （例 D:\Work\&lt;機械&gt;。その下の Prefab\*.prefab と CAD\Test\glb_full\同じ名前.glb を比べる）。渡さなければ何もしないで通る。
    /// Unity 側の位置は、プレハブ（Unity の YAML）の Transform の親子から Unity と同じ式で出す。GLB 側は glTF の親子から出す。
    /// 部品は、名前を "/" でつないだ経路（同じ名前の兄弟は何番目か）で組にする。
    /// </summary>
    public class PrefabVsGlbTests
    {
        const string EnvName = "KMX_TEST_WORK_DIR";
        const float PosTolerance = 1e-4f;     // m（0.1 mm）
        const double AngleToleranceDeg = 0.01;
        // 1 にすると、合わない部品の経路も出す（客先の名前が出るので、手元で見る時だけ）
        static readonly bool Verbose = Environment.GetEnvironmentVariable("KMX_TEST_VERBOSE") == "1";

        readonly ITestOutputHelper _out;
        public PrefabVsGlbTests(ITestOutputHelper output) => _out = output;

        [Fact]
        public void プレハブの部品の位置と回転を直すとGLBと合う()
        {
            var work = Environment.GetEnvironmentVariable(EnvName);
            if (string.IsNullOrEmpty(work))
            {
                _out.WriteLine($"{EnvName} が無いので比べません");
                return;
            }
            var prefabs = Directory.GetFiles(Path.Combine(work, "Prefab"), "*.prefab");
            Assert.NotEmpty(prefabs);
            int pairs = 0, compared = 0;
            foreach (var prefabPath in prefabs.OrderBy(p => p, StringComparer.Ordinal))
            {
                var glbPath = Path.Combine(work, "CAD", "Test", "glb_full", Path.GetFileNameWithoutExtension(prefabPath) + ".glb");
                if (!File.Exists(glbPath)) continue;
                pairs++;
                var unity = UnityPrefab.WorldTransforms(prefabPath);
                var glb = Glb.WorldTransforms(glbPath);

                int matched = 0;
                float maxPos = 0; double maxAngle = 0; string worstPos = "", worstAngle = "";
                foreach (var (path, u) in unity)
                {
                    if (!glb.TryGetValue(path, out var g)) continue;
                    matched++;
                    var (x, y, z) = UnityCoords.ToGodotPosition(new Vec3(u.pos.X, u.pos.Y, u.pos.Z));
                    float dp = Vector3.Distance(new Vector3(x, y, z), g.pos);
                    var (qx, qy, qz, qw) = UnityCoords.ToGodotRotation(new Quat(u.rot.X, u.rot.Y, u.rot.Z, u.rot.W));
                    double da = AngleDeg(new Quaternion(qx, qy, qz, qw), g.rot);
                    if (dp > maxPos) { maxPos = dp; worstPos = path; }
                    if (da > maxAngle) { maxAngle = da; worstAngle = path; }
                    if (Verbose && da > AngleToleranceDeg) _out.WriteLine($"  回転の差 {da:0.0000}°: {path}  unity={u.rot}  glb={g.rot}  直した={new Quaternion(qx, qy, qz, qw)}");
                }
                compared += matched;
                if (Verbose) foreach (var p in unity.Keys.Where(k => !glb.ContainsKey(k)).Take(20)) _out.WriteLine("  GLB に無い: " + p);
                // 経路は客先の部品の名前なので、出すのは数だけ
                _out.WriteLine($"{Path.GetFileName(prefabPath)}: プレハブ {unity.Count}・GLB {glb.Count}・組 {matched}・位置の差の最大 {maxPos * 1000:0.0000} mm・回転の差の最大 {maxAngle:0.0000}°");
                Assert.True(matched == unity.Count && unity.Count == glb.Count, $"{Path.GetFileName(prefabPath)}: 組にできない部品がある（組 {matched}・プレハブ {unity.Count}・GLB {glb.Count}）");
                Assert.True(maxPos <= PosTolerance, $"{Path.GetFileName(prefabPath)}: 位置の差 {maxPos * 1000:0.000} mm（経路の深さ {worstPos.Count(c => c == '/')}）");
                Assert.True(maxAngle <= AngleToleranceDeg, $"{Path.GetFileName(prefabPath)}: 回転の差 {maxAngle:0.000}°（経路の深さ {worstAngle.Count(c => c == '/')}）");
            }
            _out.WriteLine($"比べた組 {pairs}・部品 {compared}");
            Assert.True(pairs > 0, "プレハブと同じ名前の GLB がありません");
        }

        // 2 つの回転の間の角度（度）。float の acos は 1 の近くで 0.04° ほど狂うので、double で、差の長さから出す
        static double AngleDeg(Quaternion a, Quaternion b)
        {
            double[] A = { a.X, a.Y, a.Z, a.W }, B = { b.X, b.Y, b.Z, b.W };
            double na = Math.Sqrt(A.Sum(v => v * v)), nb = Math.Sqrt(B.Sum(v => v * v));
            double dot = 0; for (int i = 0; i < 4; i++) dot += A[i] / na * B[i] / nb;
            double sign = dot < 0 ? -1 : 1;   // q と -q は同じ回転
            double d2 = 0; for (int i = 0; i < 4; i++) { double d = A[i] / na - sign * B[i] / nb; d2 += d * d; }
            return 4 * Math.Asin(Math.Min(1.0, Math.Sqrt(d2) / 2)) * 180 / Math.PI;
        }

        // ───────── Unity のプレハブ（YAML）から ─────────

        static class UnityPrefab
        {
            sealed class Tr
            {
                public long Go;
                public long Father;
                public readonly List<long> Children = new();
                public Vector3 Pos, Scale = Vector3.One;
                public Quaternion Rot = Quaternion.Identity;
            }

            public static Dictionary<string, (Vector3 pos, Quaternion rot)> WorldTransforms(string path)
            {
                var names = new Dictionary<long, string>();
                var trs = new Dictionary<long, Tr>();
                long id = 0; int cls = 0; Tr cur = null; bool inChildren = false;
                string openName = null;   // 行をまたぐ "…" の名前（閉じるまで）
                foreach (var line in File.ReadLines(path, Encoding.UTF8))
                {
                    if (openName != null)
                    {
                        // YAML の折り返し: 改行と次の行の頭の空白は空白 1 つ。行末が \ の時は何も入れない
                        openName = openName.EndsWith("\\", StringComparison.Ordinal)
                            ? openName[..^1] + line.TrimStart()
                            : openName + " " + line.TrimStart();
                        if (ClosesQuote(openName)) { names[id] = YamlString(openName); openName = null; }
                        continue;
                    }
                    if (line.StartsWith("--- !u!", StringComparison.Ordinal))
                    {
                        // --- !u!4 &5446190992458522440
                        var parts = line.Split(' ');
                        cls = int.Parse(parts[1].Substring(3), CultureInfo.InvariantCulture);
                        id = long.Parse(parts[2].TrimStart('&'), CultureInfo.InvariantCulture);
                        cur = cls == 4 ? (trs[id] = new Tr()) : null;
                        inChildren = false;
                        continue;
                    }
                    if (cls == 1 && line.StartsWith("  m_Name: ", StringComparison.Ordinal))
                    {
                        string v = line.Substring("  m_Name: ".Length).TrimEnd();
                        if (v.StartsWith('"') && !ClosesQuote(v)) openName = v;
                        else names[id] = YamlString(v);
                        continue;
                    }
                    if (cur == null) continue;
                    if (inChildren)
                    {
                        if (line.StartsWith("  - {fileID: ", StringComparison.Ordinal)) { cur.Children.Add(FileId(line)); continue; }
                        inChildren = false;
                    }
                    if (line.StartsWith("  m_GameObject: ", StringComparison.Ordinal)) cur.Go = FileId(line);
                    else if (line.StartsWith("  m_Father: ", StringComparison.Ordinal)) cur.Father = FileId(line);
                    else if (line.StartsWith("  m_LocalPosition: ", StringComparison.Ordinal)) cur.Pos = Vec(line);
                    else if (line.StartsWith("  m_LocalScale: ", StringComparison.Ordinal)) cur.Scale = Vec(line);
                    else if (line.StartsWith("  m_LocalRotation: ", StringComparison.Ordinal)) cur.Rot = Quat(line);
                    else if (line.StartsWith("  m_Children:", StringComparison.Ordinal)) inChildren = !line.Contains("[]");
                }

                // 世界の行列は Unity と同じ式（親の行列 × 子の T・R・S）。System.Numerics は行ベクトルなので S*R*T、子 × 親
                var result = new Dictionary<string, (Vector3, Quaternion)>(StringComparer.Ordinal);
                void Walk(long t, string parentPath, Matrix4x4 parentM, Quaternion parentR)
                {
                    var tr = trs[t];
                    var m = Matrix4x4.CreateScale(tr.Scale) * Matrix4x4.CreateFromQuaternion(tr.Rot) * Matrix4x4.CreateTranslation(tr.Pos) * parentM;
                    var r = parentR * tr.Rot;
                    var p = parentPath;
                    result[p] = (m.Translation, r);
                    foreach (var (child, key) in ChildKeys(tr.Children.Select(c => (c, names.GetValueOrDefault(trs[c].Go, "")))))
                        Walk(child, p + "/" + key, m, r);
                }
                foreach (var (t, tr) in trs.Where(kv => kv.Value.Father == 0))
                    Walk(t, names.GetValueOrDefault(tr.Go, ""), Matrix4x4.Identity, Quaternion.Identity);
                return result;
            }

            static long FileId(string line)
            {
                int i = line.IndexOf("fileID: ", StringComparison.Ordinal) + 8;
                int j = line.IndexOfAny(new[] { ',', '}' }, i);
                return long.Parse(line.AsSpan(i, j - i), CultureInfo.InvariantCulture);
            }

            static float Field(string line, string key)
            {
                int i = line.IndexOf(key + ": ", StringComparison.Ordinal) + key.Length + 2;
                int j = line.IndexOfAny(new[] { ',', '}' }, i);
                return float.Parse(line.AsSpan(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            static Vector3 Vec(string line) => new(Field(line, "x"), Field(line, "y"), Field(line, "z"));
            static Quaternion Quat(string line) => new(Field(line, "x"), Field(line, "y"), Field(line, "z"), Field(line, "w"));

            // "…" が閉じているか（\\" は閉じではない）
            static bool ClosesQuote(string v)
            {
                if (v.Length < 2 || v[^1] != '"') return false;
                int bs = 0; for (int i = v.Length - 2; i >= 0 && v[i] == '\\'; i--) bs++;
                return bs % 2 == 0;
            }

            // YAML の文字列（そのまま・'…'・"…"（\uXXXX などの書き方あり））
            static string YamlString(string v)
            {
                v = v.TrimEnd();
                if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v[1..^1].Replace("''", "'");
                if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') return JsonSerializer.Deserialize<string>(v.Replace("\\x", "\\u00"));
                return v;
            }
        }

        // ───────── GLB から ─────────

        static class Glb
        {
            public static Dictionary<string, (Vector3 pos, Quaternion rot)> WorldTransforms(string path)
            {
                using var fs = File.OpenRead(path);
                var br = new BinaryReader(fs);
                br.ReadBytes(12);
                int len = br.ReadInt32();
                br.ReadInt32();
                using var doc = JsonDocument.Parse(br.ReadBytes(len));
                var nodes = doc.RootElement.GetProperty("nodes");
                var root = doc.RootElement;
                int sceneIndex = root.TryGetProperty("scene", out var s) ? s.GetInt32() : 0;
                var result = new Dictionary<string, (Vector3, Quaternion)>(StringComparer.Ordinal);

                string Name(int i) => nodes[i].TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";

                void Walk(int i, string path, Matrix4x4 parentM, Quaternion parentR)
                {
                    var n = nodes[i];
                    Matrix4x4 local;
                    Quaternion rot;
                    if (n.TryGetProperty("matrix", out var mx))
                    {
                        var a = mx.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                        // glTF は列優先・列ベクトル。System.Numerics の行優先・行ベクトルにはそのまま並べればよい
                        local = new Matrix4x4(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]);
                        Matrix4x4.Decompose(local, out _, out rot, out _);
                    }
                    else
                    {
                        var t = n.TryGetProperty("translation", out var tv) ? V3(tv) : Vector3.Zero;
                        rot = n.TryGetProperty("rotation", out var rv) ? Q(rv) : Quaternion.Identity;
                        var sc = n.TryGetProperty("scale", out var sv) ? V3(sv) : Vector3.One;
                        local = Matrix4x4.CreateScale(sc) * Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(t);
                    }
                    var m = local * parentM;
                    var r = parentR * rot;
                    result[path] = (m.Translation, r);
                    if (!n.TryGetProperty("children", out var ch)) return;
                    foreach (var (c, key) in ChildKeys(ch.EnumerateArray().Select(e => e.GetInt32()).Select(c => (c, Name(c)))))
                        Walk(c, path + "/" + key, m, r);
                }

                foreach (var r in root.GetProperty("scenes")[sceneIndex].GetProperty("nodes").EnumerateArray())
                    Walk(r.GetInt32(), Name(r.GetInt32()), Matrix4x4.Identity, Quaternion.Identity);
                return result;
            }

            static Vector3 V3(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
            static Quaternion Q(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle(), e[3].GetSingle());
        }

        // 同じ名前の兄弟は、並びの何番目かを付けて区別する（2 番目から "名前#1"）
        static IEnumerable<(T item, string key)> ChildKeys<T>(IEnumerable<(T item, string name)> children)
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (item, name) in children)
            {
                int k = seen.GetValueOrDefault(name);
                seen[name] = k + 1;
                yield return (item, k == 0 ? name : name + "#" + k);
            }
        }
    }
}
