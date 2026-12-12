using System;
using System.Collections.Generic;

namespace Kmx.Shared
{
    /// <summary>
    /// KMX の Transform.Find(path) の写し（ParameterLoader の prefabObj.transform.Find(unitSetting.path) など）。Godot に頼らない（CoreTests でも試す）。
    /// - path は「名前/名前/…」。頭から 1 つずつ、子の中から名前が同じ物を探して下りる
    /// - 同じ名前の兄弟が 2 つ以上ある時は、並びの順に試し、残りの path が最後まで当たった最初の物を返す（Unity の Transform.Find と同じ）
    /// - 空の path は探さない（KMX は path が空なら Find を呼ばない）
    /// 木は番号で表す：roots＝一番上の子（KMX の prefabObj の子＝プレハブ。GLB では glTF の場面の根）、children(i)＝i の子、name(i)＝i の名前。
    /// </summary>
    public static class KmxTransformFind
    {
        /// <summary>見つかった物の番号。無ければ -1</summary>
        public static int Find(string path, IEnumerable<int> roots, Func<int, IEnumerable<int>> children, Func<int, string> name)
            => Find(path, roots, children, name, out _);

        /// <summary>ambiguous＝下りる途中で、同じ名前の兄弟が 2 つ以上あった（並びの順が答えに効く所）</summary>
        public static int Find(string path, IEnumerable<int> roots, Func<int, IEnumerable<int>> children, Func<int, string> name, out bool ambiguous)
        {
            ambiguous = false;
            if (string.IsNullOrEmpty(path)) return -1;
            var parts = path.Split('/');
            bool amb = false;
            int result = Walk(roots, 0);
            ambiguous = amb;
            return result;

            int Walk(IEnumerable<int> level, int depth)
            {
                var seg = parts[depth];
                int matches = 0, found = -1;
                foreach (var c in level)
                {
                    if (!string.Equals(name(c), seg, StringComparison.Ordinal)) continue;
                    matches++;
                    if (found >= 0) continue;   // 当たりはもう出た。同じ名前の兄弟の数だけ数える
                    found = depth == parts.Length - 1 ? c : Walk(children(c), depth + 1);
                }
                if (matches > 1) amb = true;
                return found;
            }
        }
    }
}
