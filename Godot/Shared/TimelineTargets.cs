using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Mechanisms;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.Shared
{
    /// <summary>
    /// 時刻で動かす時に姿勢を書く所（ノード）を、記録（timeline_&lt;機番&gt;.json）の指し方から見つける。指し方の決まりはここだけに置く（変わったらここを直す）。
    /// 引き方（unity-プランちゃん 12/13）：
    /// - ユニット：mechId＋name で組んだユニットを引き、動作部（KMX の moveObject。MotionInternal が localPosition／localEulerAngles を書く所）を返す。
    ///   主軸に回転中心がある機構はピボット、揺動は指令のダミーが moveObject になる（KmxUnitBuild と同じ）。
    /// - 機構の部品：mechIndex（ExMechInfo.json の中の何番目か。0 から）＋slot（main・guide・pntA・slider・axis0〜。ExMechTestRecord と同じ）。
    ///   スロットの root（回転中心があればピボット、無ければモデル）とモデルの両方を返す（記録にも両方入る）。
    /// - チャックの子：子のユニットの name で引き、その動作部を返す（KMX の ApplyChuckChildren が書く所）。親のユニットの name も確かめる。
    /// 取り違えの確かめ（CheckPath）：cadPath（読み込んだ時の CAD の path＝設定の JSON の path。KmxUnitBuild.CadPathOf）を主に比べ、
    /// livePath（再生中の今の親をたどった path）も比べる。合わなければ文を返す（見つけた物はそのまま使える）
    /// </summary>
    public sealed class TimelineTargets
    {
        readonly KmxUnitBuild build;
        readonly IReadOnlyList<ExMechSetting> exMechs;
        readonly Func<IFrame, string> livePathOf;

        /// <summary>見つけた所。Frame＝null は見つからない（Warn に理由）。Warn は見つけたが名前の確かめが合わない時も入る</summary>
        public readonly record struct Hit(IFrame Frame, string Warn)
        {
            public bool Found => Frame != null;
            public static Hit Miss(string why) => new(null, why);
        }

        /// <summary>機構の部品のスロット：root（ピボットか、無ければモデル）とモデル</summary>
        public readonly record struct SlotHit(IFrame Root, IFrame Model, string Warn)
        {
            public bool Found => Root != null;
            public static SlotHit Miss(string why) => new(null, null, why);
        }

        /// <param name="livePathOf">今の親をたどった path（記録の livePath と同じ書き方。アプリでは場面の一番上の下から）。null なら一番上からの path</param>
        public TimelineTargets(KmxUnitBuild build, IReadOnlyList<ExMechSetting> exMechs, Func<IFrame, string> livePathOf = null)
        {
            this.build = build;
            this.exMechs = exMechs ?? Array.Empty<ExMechSetting>();
            this.livePathOf = livePathOf ?? ExMechLooseParts.FullPath;
        }

        /// <summary>取り違えの確かめ：cadPath を主に、livePath も比べる（記録に無い物＝null・空は比べない）。合えば null</summary>
        public string CheckPath(IFrame f, string cadPath, string livePath, string what)
        {
            if (f == null) return null;
            var d = new List<string>();
            if (!string.IsNullOrEmpty(cadPath) && build.CadPathOf(f) != cadPath) d.Add($"cadPath（記録 {cadPath}・こちら {build.CadPathOf(f) ?? "無し"}）");
            if (!string.IsNullOrEmpty(livePath) && livePathOf(f) != livePath) d.Add($"livePath（記録 {livePath}・こちら {livePathOf(f)}）");
            return d.Count == 0 ? null : $"{what} の path が違う：" + string.Join("・", d);
        }

        /// <summary>ユニットの動作部</summary>
        public Hit Unit(string mechId, string name)
        {
            var u = build.Units.FirstOrDefault(x => !x.destroyed && x.Def.mechId == mechId && x.Def.name == name);
            if (u == null) return Hit.Miss($"ユニット {name} が無い");
            if (u.moveObject == null) return Hit.Miss($"ユニット {name} の動作部が無い");
            return new Hit(u.moveObject, null);
        }

        /// <summary>機構の部品（mechIndex＋slot）</summary>
        public SlotHit MechPart(int mechIndex, string unitName, string slot)
        {
            if (mechIndex < 0 || mechIndex >= exMechs.Count) return SlotHit.Miss($"機構 {mechIndex} 番が ExMechInfo に無い");
            var es = exMechs[mechIndex];
            var u = build.Units.FirstOrDefault(x => !x.destroyed && x.exMech == es);
            if (u?.ex == null) return SlotHit.Miss($"機構 {mechIndex} 番（{es.name}）を組んでいない");
            var ax = Slot(u.ex, slot);
            if (ax?.model == null) return SlotHit.Miss($"機構 {mechIndex} 番（{u.Def.name}）のスロット {slot} にモデルが無い");
            string warn = unitName != null && unitName != u.Def.name ? $"機構 {mechIndex} 番のユニットの名前が違う（記録 {unitName}・こちら {u.Def.name}）" : null;
            return new SlotHit(ax.root, ax.model, warn);
        }

        /// <summary>ExMechTestRecord のスロットの名前（main・guide・pntA・slider・axis0〜）から軸を引く</summary>
        public static KmxUnitBuild.Axis Slot(KmxUnitBuild.ExMech ex, string slot)
        {
            switch (slot)
            {
                case "main": return ex.mainAxis;
                case "guide": return ex.guideAxis;
                case "pntA": return ex.pntAAxis;
                case "slider": return ex.sliderAxis;
            }
            if (slot != null && slot.StartsWith("axis") && int.TryParse(slot.Substring(4), out var i) && i >= 0 && i < ex.axisInfos.Count)
                return ex.axisInfos[i];
            return null;
        }

        /// <summary>チャックの子の動作部（子のユニットの name。parentName は確かめ）</summary>
        public Hit ChuckChild(string name, string parentName)
        {
            // KMX と同じく、チャックの子は名前だけで引く（chuck.setting = unitSettings.Find(d => d.name == chuck.name)）
            var owner = build.Units.FirstOrDefault(u => u.chuckChildren.Any(c => c.info.name == name && (parentName == null || u.Def.name == parentName)))
                        ?? build.Units.FirstOrDefault(u => u.chuckChildren.Any(c => c.info.name == name));
            if (owner == null) return Hit.Miss($"チャックの子 {name} がどのチャックの設定にも無い");
            var cs = owner.chuckChildren.First(c => c.info.name == name).setting;
            if (cs?.moveObject == null) return Hit.Miss($"チャックの子 {name} のユニットか動作部が無い");
            string warn = parentName != null && parentName != owner.Def.name ? $"チャックの子 {name} の親が違う（記録 {parentName}・こちら {owner.Def.name}）" : null;
            return new Hit(cs.moveObject, warn);
        }
    }
}
