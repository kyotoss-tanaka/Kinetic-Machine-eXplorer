// Kinetic-Machine-eXplorer の Editor 用に写した物（元：Pixyz なしの変換の試し swread の Meta.cs のうち、ファイルの性質を読む所）
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Kmx.SwImport
{
    static class SwMeta
    {
        /// ファイル（.sldprt / .sldasm）の性質：custom.xml（ファイルの性質）・Config-N-Properties.xml（構成の性質）・ISolidWorksInformation.xml（SW-…）
        public static Dictionary<string, string> FileProps(string path, out List<string> configsSeen)
        {
            var d = new Dictionary<string, string>();
            configsSeen = new List<string>();
            var S = SwContainer.ReadStreams(path, n => n.StartsWith("docProps/"));
            void Read(string stream, bool overwrite)
            {
                if (!S.TryGetValue(stream, out var b)) return;
                XElement x;
                try { x = XElement.Load(new MemoryStream(b)); } catch { return; }
                foreach (var p in x.Descendants().Where(e => e.Name.LocalName == "property"))
                {
                    string n = (string)p.Attribute("name");
                    if (string.IsNullOrEmpty(n)) continue;
                    var v = p.Elements().FirstOrDefault(e => e.Name.NamespaceName.Contains("docPropsVTypes"));
                    if (v == null) continue;
                    if (overwrite || !d.ContainsKey(n)) d[n] = v.Value;
                }
            }
            Read("docProps/custom.xml", true);
            foreach (var k in S.Keys.Where(k => k.StartsWith("docProps/Config-") && k.EndsWith("-Properties.xml")).OrderBy(k => k)) { configsSeen.Add(k); }
            Read("docProps/Config-0-Properties.xml", true);   // 構成の性質（構成 0）はファイルの性質より先
            Read("docProps/ISolidWorksInformation.xml", false);
            return d;
        }

        /// 「SW-日本語(English)」→「SW-English」
        public static string MapKey(string k)
        {
            var m = Regex.Match(k, @"^SW-.*\((.+)\)$", RegexOptions.Singleline);
            return m.Success ? "SW-" + m.Groups[1].Value.Replace("\n", " ").Replace("  ", " ") : k;
        }
    }
}
