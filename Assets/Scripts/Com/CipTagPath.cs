using System;
using System.Collections.Generic;
using System.Text;

/// <summary>
/// EtherNet/IP（Logix）のタグ名 → CIP の Request Path（EPATH）。Unity の機能は使わない（エミュレータの試験でも同じコードを使う）。
///
/// Logix の書き方を区切りごとのセグメントにする：
///   Speed                         → 名前
///   Arr[5]                        → 名前・要素 5
///   Arr[1,2]                      → 名前・要素 1・要素 2（多次元）
///   Axis1.Position                → 名前・名前（構造体のメンバー）
///   Station[3].Count              → 名前・要素 3・名前
///   Program:MainProgram.Start     → 名前「Program:MainProgram」・名前（プログラムのタグ）
/// 名前は ANSI 拡張シンボルセグメント（0x91）、要素は 0x28 / 0x29 / 0x2A（8 / 16 / 32 ビット）。
/// 書き方が読めない名前は、今までどおり名前をまるごと 1 つのセグメントにする（これまで動いていた設定を変えない）。
/// 整数のビット（Status.5）は未対応（数字だけのメンバーとしてそのまま送る）
/// </summary>
public static class CipTagPath
{
    /// <summary>
    /// タグ名と添字からパスを作る。名前の最後の区切りに [ ] が無く index &gt; 0 なら、その要素を足す
    /// （配列の途中から読む時。今までと同じ）。[ ] があれば、そちらを使う
    /// </summary>
    public static List<byte> Build(string tagName, int index)
    {
        var path = new List<byte>();
        if (!TryParse(tagName, out var parts))
        {
            AddSymbol(path, tagName ?? "");
            AddElement(path, index, false);
            return path;
        }
        for (var i = 0; i < parts.Count; i++)
        {
            AddSymbol(path, parts[i].name);
            foreach (var e in parts[i].indices)
            {
                AddElement(path, e, true);
            }
        }
        if (parts[parts.Count - 1].indices.Count == 0)
        {
            AddElement(path, index, false);
        }
        return path;
    }

    /// <summary>区切り 1 つ分（名前と、その後ろの [ ] の添字）</summary>
    public class Part
    {
        public string name;
        public List<uint> indices = new();
    }

    /// <summary>
    /// タグ名を区切りに分ける。「Program:名前」は 1 つの区切り。読めなければ false
    /// </summary>
    public static bool TryParse(string tagName, out List<Part> parts)
    {
        parts = new List<Part>();
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }
        var text = tagName.Trim();
        var pos = 0;
        // プログラムのタグ：先頭の「Program:名前」で 1 つ（名前には . も [ も無い）
        if (text.StartsWith("Program:", StringComparison.OrdinalIgnoreCase))
        {
            var dot = text.IndexOf('.');
            if (dot < 0)
            {
                return false;
            }
            var prog = text.Substring(0, dot);
            if ((prog.Length <= "Program:".Length) || (prog.IndexOf('[') >= 0))
            {
                return false;
            }
            parts.Add(new Part { name = prog });
            pos = dot + 1;
        }
        while (true)
        {
            // 名前
            var start = pos;
            while ((pos < text.Length) && (text[pos] != '.') && (text[pos] != '['))
            {
                if ((text[pos] == ']') || (text[pos] == ',') || char.IsWhiteSpace(text[pos]))
                {
                    return false;
                }
                pos++;
            }
            if (pos == start)
            {
                return false;
            }
            var part = new Part { name = text.Substring(start, pos - start) };
            // 添字（[1] [1,2] [1][2] のどれも受ける）
            while ((pos < text.Length) && (text[pos] == '['))
            {
                var close = text.IndexOf(']', pos);
                if (close < 0)
                {
                    return false;
                }
                foreach (var s in text.Substring(pos + 1, close - pos - 1).Split(','))
                {
                    if (!uint.TryParse(s.Trim(), out var v))
                    {
                        return false;
                    }
                    part.indices.Add(v);
                }
                pos = close + 1;
            }
            parts.Add(part);
            if (pos >= text.Length)
            {
                return true;
            }
            if (text[pos] != '.')
            {
                return false;
            }
            pos++;
        }
    }

    private static void AddSymbol(List<byte> path, string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        path.Add(0x91);                     // ANSI拡張シンボルセグメント
        path.Add((byte)bytes.Length);
        path.AddRange(bytes);
        if (bytes.Length % 2 != 0)
        {
            path.Add(0x00);                 // 奇数長パディング
        }
    }

    /// <summary>
    /// 要素セグメント。explicitIndex＝名前に書いた添字（0 でも足す）。
    /// そうでなければ今までどおり 0 の時は足さない（配列の先頭から）
    /// </summary>
    private static void AddElement(List<byte> path, long index, bool explicitIndex)
    {
        if (!explicitIndex && (index <= 0))
        {
            return;
        }
        if (index <= 0xFF)
        {
            path.Add(0x28);                 // 8bit添字
            path.Add((byte)index);
        }
        else if (index <= 0xFFFF)
        {
            path.Add(0x29);                 // 16bit添字
            path.Add(0x00);
            path.AddRange(BitConverter.GetBytes((ushort)index));
        }
        else
        {
            path.Add(0x2A);                 // 32bit添字
            path.Add(0x00);
            path.AddRange(BitConverter.GetBytes((uint)index));
        }
    }
}
