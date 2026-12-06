using System.Text;
using System.Text.RegularExpressions;

// prefab の YAML から、ノードの階層と Pixyz のメタデータ（KSS購入品品名・型式・質量）を読み、
// 指定したアセンブリの下の購入品を一覧にする（Unity を開かずに読む作業用ツール。2026-12-06 モータ負荷の調べ物で作った）
//
// 使い方：
//   dotnet run -- <prefab のパス> <アセンブリ名>            … その下の購入品を「パス<TAB>品名<TAB>型式」で出す
//   dotnet run -- <prefab のパス> <アセンブリ名> <文字列>   … パスにその文字列を含む節の、メタデータの全部の項目を出す
//                                                          （CADENAS の BS・NN・ST などを見る時）
// 例：dotnet run -- ..\..\Assets\Scenes\R0230-A0-00-00.prefab R0230-B6-02-00-1 TH20
//
// YAML の読み方：
//   !u!1 = GameObject（m_Name）、!u!4 / !u!224 = Transform（m_GameObject・m_Father）、
//   !u!114 = MonoBehaviour（Pixyz のメタデータ。keys / names と values の並び）
var file = args[0];
var root = args[1];          // 例: R0230-C1-01-00-2
var goName = new Dictionary<long, string>();
var trGo = new Dictionary<long, long>();
var trFather = new Dictionary<long, long>();
var goMeta = new Dictionary<long, Dictionary<string, string>>();

static string Unq(string s)
{
    s = s.Trim();
    if (s.StartsWith("\"") && s.EndsWith("\"") && s.Length >= 2)
    {
        s = s.Substring(1, s.Length - 2);
        s = Regex.Replace(s, @"\\u([0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        s = s.Replace("\\r", "\r").Replace("\\n", "\n").Replace("\\\\", "\\").Replace("\\\"", "\"");
    }
    else if (s.StartsWith("'") && s.EndsWith("'") && s.Length >= 2)
    {
        s = s.Substring(1, s.Length - 2).Replace("''", "'");
    }
    return s;
}

using var rd = new StreamReader(file, Encoding.UTF8, true, 1 << 20);
string line;
string kind = null;
long id = 0, go = 0, father = 0;
string name = null;
List<string> keys = null, values = null;
List<string> cur = null;
StringBuilder item = null;
void FlushItem()
{
    if ((item != null) && (cur != null))
    {
        cur.Add(Unq(item.ToString()));
    }
    item = null;
}
void FlushDoc()
{
    FlushItem();
    if (kind == "1" && name != null)
    {
        goName[id] = Unq(name);
    }
    else if (kind == "4" || kind == "224")
    {
        trGo[id] = go;
        trFather[id] = father;
    }
    else if (kind == "114" && keys != null && values != null && keys.Count == values.Count && go != 0)
    {
        var d = new Dictionary<string, string>();
        for (var i = 0; i < keys.Count; i++)
        {
            d[keys[i]] = values[i];
        }
        goMeta[go] = d;
    }
    kind = null; id = 0; go = 0; father = 0; name = null; keys = null; values = null; cur = null;
}
var docRe = new Regex(@"^--- !u!(\d+) &(-?\d+)");
while ((line = rd.ReadLine()) != null)
{
    var m = docRe.Match(line);
    if (m.Success)
    {
        FlushDoc();
        kind = m.Groups[1].Value;
        id = long.Parse(m.Groups[2].Value);
        continue;
    }
    if (kind == null)
    {
        continue;
    }
    if (kind == "1")
    {
        if (line.StartsWith("  m_Name: "))
        {
            name = line.Substring(10);
        }
        continue;
    }
    if (kind == "4" || kind == "224")
    {
        if (line.StartsWith("  m_GameObject: {fileID: "))
        {
            go = long.Parse(Regex.Match(line, @"-?\d+").Value);
        }
        else if (line.StartsWith("  m_Father: {fileID: "))
        {
            father = long.Parse(Regex.Match(line, @"-?\d+").Value);
        }
        continue;
    }
    if (kind == "114")
    {
        if (line.StartsWith("  m_GameObject: {fileID: "))
        {
            go = long.Parse(Regex.Match(line, @"-?\d+").Value);
            continue;
        }
        if (line.StartsWith("    names:") || line.StartsWith("    keys:"))
        {
            FlushItem();
            keys = new List<string>();
            cur = keys;
            continue;
        }
        if (line.StartsWith("    values:") || line.StartsWith("  values:"))
        {
            FlushItem();
            values = new List<string>();
            cur = values;
            continue;
        }
        if (cur != null)
        {
            if (Regex.IsMatch(line, @"^\s*- "))
            {
                FlushItem();
                item = new StringBuilder(Regex.Replace(line, @"^\s*- ", ""));
            }
            else if (Regex.IsMatch(line, @"^\s*-$"))
            {
                FlushItem();
                item = new StringBuilder("");
            }
            else if (line.StartsWith("      ") && item != null)
            {
                item.Append(' ').Append(line.Trim());
            }
            else
            {
                FlushItem();
                cur = null;
            }
        }
    }
}
FlushDoc();

// GameObject → Transform
var goTr = trGo.ToDictionary(kv => kv.Value, kv => kv.Key);
string PathOf(long g)
{
    var parts = new List<string>();
    var t = goTr.TryGetValue(g, out var tt) ? tt : 0;
    while (t != 0 && trGo.TryGetValue(t, out var gg))
    {
        parts.Add(goName.TryGetValue(gg, out var n) ? n : "?");
        t = trFather.TryGetValue(t, out var f) ? f : 0;
    }
    parts.Reverse();
    return string.Join("/", parts);
}
Console.OutputEncoding = Encoding.UTF8;
if (args.Length > 2) { foreach (var kv in goMeta) { var pp = PathOf(kv.Key); if (pp.Contains(args[2])) { Console.WriteLine("== " + pp); foreach (var e in kv.Value) Console.WriteLine("  " + e.Key + " = " + e.Value); } } return; }
var rows = new List<(string path, string name, string code, string mass)>();
foreach (var kv in goMeta)
{
    var d = kv.Value;
    d.TryGetValue("KSS購入品品名", out var bn);
    d.TryGetValue("KSS購入品型式", out var bc);
    if (string.IsNullOrWhiteSpace(bc) && string.IsNullOrWhiteSpace(bn))
    {
        continue;
    }
    var p = PathOf(kv.Key);
    var i = p.IndexOf("/" + root + "/", StringComparison.Ordinal);
    if (i < 0)
    {
        continue;
    }
    d.TryGetValue("KSSSW質量", out var mass);
    rows.Add((p.Substring(i + 1), (bn ?? "").Normalize(NormalizationForm.FormKC).Replace("\r\n", " "), bc ?? "", mass ?? ""));
}
// 同じ部品の下の節は除く（型式が同じで親のパスの下）
rows.Sort((a, b) => a.path.Length.CompareTo(b.path.Length));
var top = new List<(string path, string name, string code, string mass)>();
foreach (var r in rows)
{
    if (!top.Exists(t => t.code == r.code && r.path.StartsWith(t.path + "/", StringComparison.Ordinal)))
    {
        top.Add(r);
    }
}
foreach (var r in top.OrderBy(d => d.path, StringComparer.Ordinal))
{
    Console.WriteLine($"{r.path}\t{r.name}\t{r.code}");
}
Console.Error.WriteLine($"GO {goName.Count} TR {trGo.Count} META {goMeta.Count} ROWS {top.Count}");
