using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Mechanisms;
using ExMechSetting = Kmx.Core.Settings.ExMechSetting<Kmx.Core.Mechanisms.IFrame>;

namespace Kmx.Shared
{
    /// <summary>
    /// 時刻で動かす時に姿勢を書く所（ノード）を、記録（timeline_&lt;機番&gt;.json）の指し方から見つける。指し方の決まりはここだけに置く（変わったらここを直す）。
    /// 指し方（unity-プランちゃん 12/13）：
    /// - ユニット：mechId＋name で組んだユニットを引き、動作部（KMX の moveObject。MotionInternal が localPosition／localEulerAngles を書く所）を返す。
    ///   主軸に回転中心がある機構はピボット、揺動は指令のダミーが moveObject になる（KmxUnitBuild と同じ）。
    /// - 機構の部品：mechIndex（ExMechInfo.json の中の何番目か。0 から）＋slot（main・guide・pntA・slider・axis0〜。ExMechTestRecord と同じ）。
    ///   スロットの root（回転中心があればピボット、無ければモデル）を返す。path がモデルの物ならモデルを返す。
    /// - チャックの子：子のユニットの name で引き、その動作部を返す（KMX の ApplyChuckChildren が書く所）。親のユニットの name も確かめる。
    /// path は取り違えていないかの確かめだけに使う（合わなければ Warn に書き、見つけた物は返す）。path の書き方は pathOf（KMX の PrefabObjects からの path）
    /// </summary>
    public sealed class TimelineTargets
    {
        readonly KmxUnitBuild build;
        readonly IReadOnlyList<ExMechSetting> exMechs;
        readonly Func<IFrame, string> pathOf;

        /// <summary>見つけた所。Frame＝null は見つからない（Warn に理由）。Warn は見つけたが確かめが合わない時も入る</summary>
        public readonly record struct Hit(IFrame Frame, string Warn)
        {
            public bool Found => Frame != null;
            public static Hit Miss(string why) => new(null, why);
        }

        public TimelineTargets(KmxUnitBuild build, IReadOnlyList<ExMechSetting> exMechs, Func<IFrame, string> pathOf = null)
        {
            this.build = build;
            this.exMechs = exMechs ?? Array.Empty<ExMechSetting>();
            this.pathOf = pathOf ?? ExMechLooseParts.FullPath;
        }

        KmxUnitBuild.Unit UnitOf(string mechId, string name) =>
            build.Units.FirstOrDefault(u => !u.destroyed && u.Def.mechId == mechId && u.Def.name == name);

        string Check(IFrame f, string path, string what) =>
            string.IsNullOrEmpty(path) || pathOf(f) == path ? null : $"{what} の path が違う（記録 {path}・こちら {pathOf(f)}）";

        /// <summary>ユニットの動作部</summary>
        public Hit Unit(string mechId, string name, string movePath)
        {
            var u = UnitOf(mechId, name);
            if (u == null) return Hit.Miss($"ユニット {name} が無い");
            if (u.moveObject == null) return Hit.Miss($"ユニット {name} の動作部が無い");
            return new Hit(u.moveObject, Check(u.moveObject, movePath, $"ユニット {name} の動作部"));
        }

        /// <summary>機構の部品（mechIndex＋slot）</summary>
        public Hit MechPart(int mechIndex, string unitName, string slot, string path)
        {
            if (mechIndex < 0 || mechIndex >= exMechs.Count) return Hit.Miss($"機構 {mechIndex} 番が ExMechInfo に無い");
            var es = exMechs[mechIndex];
            var u = build.Units.FirstOrDefault(x => !x.destroyed && x.exMech == es);
            if (u?.ex == null) return Hit.Miss($"機構 {mechIndex} 番（{es.name}）を組んでいない");
            string warn = unitName != null && unitName != u.Def.name ? $"機構 {mechIndex} 番のユニットの名前が違う（記録 {unitName}・こちら {u.Def.name}）" : null;
            var ax = Slot(u.ex, slot);
            if (ax?.model == null) return Hit.Miss($"機構 {mechIndex} 番（{u.Def.name}）のスロット {slot} にモデルが無い");
            // path がモデルを指していればモデル、それ以外はスロットの root（ピボットかモデル）
            var f = !string.IsNullOrEmpty(path) && ax.pivot != null && pathOf(ax.model) == path ? ax.model : ax.root;
            warn ??= Check(f, path, $"機構 {mechIndex} 番（{u.Def.name}）のスロット {slot}");
            return new Hit(f, warn);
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
        public Hit ChuckChild(string name, string path, string parentName)
        {
            // KMX と同じく、チャックの子は名前だけで引く（chuck.setting = unitSettings.Find(d => d.name == chuck.name)）
            var owner = build.Units.FirstOrDefault(u => u.chuckChildren.Any(c => c.info.name == name && (parentName == null || u.Def.name == parentName)))
                        ?? build.Units.FirstOrDefault(u => u.chuckChildren.Any(c => c.info.name == name));
            if (owner == null) return Hit.Miss($"チャックの子 {name} がどのチャックの設定にも無い");
            var cs = owner.chuckChildren.First(c => c.info.name == name).setting;
            if (cs?.moveObject == null) return Hit.Miss($"チャックの子 {name} のユニットか動作部が無い");
            string warn = parentName != null && parentName != owner.Def.name ? $"チャックの子 {name} の親が違う（記録 {parentName}・こちら {owner.Def.name}）" : null;
            warn ??= Check(cs.moveObject, path, $"チャックの子 {name} の動作部");
            return new Hit(cs.moveObject, warn);
        }
    }
}
