using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Kmx.CoreTests.Mechanisms
{
    /// <summary>
    /// Unity が書き出した機構の試験の数字（swing_*.json・piston_*.json など）の置き場を探す。
    /// 置き場は環境変数 KMX_TEST_WORK_DIR（作業フォルダ）の下の CAD/Test。その直下（sub＝""）か、下のフォルダを名前で指定する
    /// （例：d974_before_core）。サブフォルダは直下の試験と混ざらないよう、名前で指定した時だけ読む。
    /// </summary>
    public static class TestRecords
    {
        /// <summary>直下と、名前で指定して読むフォルダ（試験の InlineData に並べる物）</summary>
        public const string D974BeforeCore = "d974_before_core";
        /// <summary>D974 の、スライダークランクを直した Core の答え（12/12 22:50。直下が次の再生で上書きされても残るように写した物）</summary>
        public const string D974AfterSliderFix = "d974_after_slider_fix";
        /// <summary>7603 の、ピストン・揺動を Core に移す前の答え（12/12 23:16 の再生。piston・swing は pose 付き、parallel・motion_internal も）</summary>
        public const string Mech7603BeforeCore = "7603_before_core";
        /// <summary>7603 の、新しい Core（f35b227）での答え（12/13 の再生。motion_internal・piston・swing・parallel・loose・timeline）</summary>
        public const string Mech7603AfterCore = "7603_after_core";
        /// <summary>7603 の、KMX を形 C（曲線の経過時間を予定の時刻から数える。refine-URP 628f62f）にした後の答え（12/13 の再生。timeline・motion_internal など）</summary>
        public const string Mech7603AfterC = "7603_after_c";

        /// <summary>客先の名前（ファイル名・部品名）を出してよいか（KMX_TEST_VERBOSE=1 の時だけ）</summary>
        public static bool Verbose => Environment.GetEnvironmentVariable("KMX_TEST_VERBOSE") == "1";

        /// <summary>見つかったファイル（名前の順）。読めない時は null と、飛ばす理由</summary>
        public static List<string> Find(string pattern, string sub, out string skip)
        {
            skip = null;
            var work = Environment.GetEnvironmentVariable("KMX_TEST_WORK_DIR");
            if (string.IsNullOrEmpty(work) || !Directory.Exists(work))
            {
                skip = $"KMX_TEST_WORK_DIR が無いので飛ばす（作業フォルダ。下の CAD/Test{Where(sub)} の {pattern} を読む）";
                return null;
            }
            var dir = Path.Combine(work, "CAD", "Test");
            if (!string.IsNullOrEmpty(sub)) dir = Path.Combine(dir, sub);
            var files = Directory.Exists(dir)
                ? Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.Ordinal).ToList()
                : new List<string>();
            if (files.Count == 0)
            {
                skip = $"CAD/Test{Where(sub)} に {pattern} が無いので飛ばす";
                return null;
            }
            return files;
        }

        static string Where(string sub) => string.IsNullOrEmpty(sub) ? "" : "/" + sub;
    }
}
