using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using Kmx.Core.Motion;
using Kmx.Core.Settings;

namespace Kmx.Shared
{
    /// <summary>
    /// 内部の時計（ComInner）で動くユニットを、Core の UnitTimeline で回して可動部に当てる（Godot に頼らない。CoreTests でも試す）。
    /// 1 ステップの中の順は KMX と同じ：ComInner（−100）→ ユニット（0）→ ExMechScript（100）→ 見張り（10000〜。まだ無い）。
    /// 論理（UnitTimeline.Step）は刻みごとに回し、可動部へ書くのはフレームの最後に 1 回（Write）。書く順は
    /// ユニット（位置が変わった物だけ。UnitTimeline が Unity の == と同じ判定で applied を変える）→ そのユニットのチャックの子（MotionInternal.ApplyChuckChildren）。
    /// 機構（ExMechRuntime.Renew）は呼ぶ側が Write の後に回す。
    /// 対象は KMX の MotionInternal が時計で動かす物：内部の動作（mode 0・1 で動作表でない）・動作モデルがある・バケットでない。
    /// モード変更（exModeChange）は KMX では位置を機構へ渡す（exScript.SetExTarget）ので、その口ができるまで外す（Skipped に数える）
    /// </summary>
    public sealed class UnitTimelineRunner
    {
        /// <summary>動かすユニット 1 つ</summary>
        public sealed class Entry
        {
            public KmxUnitBuild.Unit Unit;
            public UnitTimeline.Unit Tl;
            public bool IsRotate;
            /// <summary>前のフレームで可動部に書いた位置（初めは読み込みの後の値）</summary>
            public Vec3 Written;
        }

        readonly List<UnitTimeline> _timelines = new();
        readonly List<Entry> _entries = new();
        public IReadOnlyList<Entry> Entries => _entries;
        public IReadOnlyList<UnitTimeline> Timelines => _timelines;
        /// <summary>外したユニット（理由ごとの数）</summary>
        public readonly Dictionary<string, int> Skipped = new();

        /// <param name="units">組んだユニット（KmxUnitBuild.Units。読み込みの後の姿勢で）</param>
        /// <param name="actions">動作設定の全部（ActionInfo.json の並び。ComInner が時間割にする）</param>
        /// <param name="masterCycles">機番 → マスターサイクル</param>
        /// <param name="ioTimings">機番 → InnerProcess.json の行</param>
        /// <param name="internalInputs">機番 → InternalDevice.json のタグ</param>
        /// <param name="isBacket">機番・ユニット名 → バケットか</param>
        /// <param name="armRadiusMm">回転の軸の腕の長さ [mm]（MotionInternal.ArmRadiusMm。可動部・動く向きを渡す）</param>
        public UnitTimelineRunner(IEnumerable<KmxUnitBuild.Unit> units, IReadOnlyList<UnitActionSetting> actions,
            IReadOnlyDictionary<string, int> masterCycles,
            Func<string, IEnumerable<UnitTimeline.IoTiming>> ioTimings, Func<string, IEnumerable<string>> internalInputs,
            Func<string, string, bool> isBacket, Func<IFrame, Vec3, float> armRadiusMm,
            float fixedDeltaTime, float timeRate = 1f,
            UnitTimeline.StepOrder order = UnitTimeline.StepOrder.ComFirst, UnitTimeline.TimeBase timeBase = UnitTimeline.TimeBase.Due,
            Action<string> log = null, Action<string> warn = null)
        {
            var byMech = new Dictionary<string, UnitTimeline>();
            foreach (var u in units)
            {
                var s = u.action;
                if (s == null || !s.isInternal) continue;
                if (u.moveObject == null) { Skip("動作モデルが無い"); continue; }
                if (isBacket != null && isBacket(s.mechId, s.name)) { Skip("バケット"); continue; }
                if (s.exModeChange) { Skip("モード変更（機構へ渡す口がまだ無い）"); continue; }
                if (!byMech.TryGetValue(s.mechId, out var tl))
                {
                    masterCycles.TryGetValue(s.mechId ?? "", out var master);
                    tl = new UnitTimeline(s.mechId, actions, master, ioTimings?.Invoke(s.mechId), internalInputs?.Invoke(s.mechId),
                        fixedDeltaTime, timeRate, order, timeBase);
                    byMech[s.mechId] = tl;
                    _timelines.Add(tl);
                }
                // AxisMotionBase.RenewMoveDir：isRotate はモード 1・3、動く向きは軸（符号なし）
                var isRotate = s.mode == 1 || s.mode == 3;
                var moveDir = UnitPose.MoveDirOf(s.axis);
                var move = u.moveObject;
                foreach (var a in s.actions)
                    MotionPlan.Derive(a, s, s.name, moveDir, s.exModeChange, isRotate, () => armRadiusMm?.Invoke(move, moveDir) ?? 0f, log, warn);
                // MotionInternal.RenewMoveDirCore：初めの位置は組んだ後の可動部の値（回転は localEulerAngles の読み返し、直動は localPosition）
                var inner = isRotate ? move.localEulerAngles : move.localPosition;
                var e = new Entry { Unit = u, IsRotate = isRotate, Tl = tl.AddUnit(s, inner, isRotate, s.exModeChange) };
                e.Written = e.Tl.applied;
                _entries.Add(e);
            }
        }


        /// <summary>InnerProcess.json のこの機番の行（ComInner.SetParameter と同じく、サイクル 0 の扱いは UnitTimeline の中）</summary>
        public static List<UnitTimeline.IoTiming> IoTimingsOf(byte[] json, string mechId)
        {
            var list = new List<UnitTimeline.IoTiming>();
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (S(e, "mechId") != mechId) continue;
                list.Add(new UnitTimeline.IoTiming { tag = S(e, "tag"), cycle = (int)D(e, "cycle"), on = (int)D(e, "onTiming"), off = (int)D(e, "offTiming") });
            }
            return list;
        }

        /// <summary>InternalDevice.json のこの機番のタグ（ComInner の internalInputKeys）</summary>
        public static List<string> InternalInputsOf(byte[] json, string mechId)
        {
            var list = new List<string>();
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (S(e, "mechId") != mechId) continue;
                if (e.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array)
                    foreach (var t in tags.EnumerateArray())
                        if (t.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(t.GetString())) list.Add(t.GetString());
            }
            return list;
        }

        static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        static decimal D(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;
        void Skip(string why) => Skipped[why] = Skipped.TryGetValue(why, out var n) ? n + 1 : 1;

        /// <summary>論理の 1 刻み（ComInner → ユニット。機番ごと）</summary>
        public void Step()
        {
            foreach (var tl in _timelines) tl.Step();
        }

        /// <summary>今の時刻 [ms]（どの機番も同じ刻みで進むので、初めの物）</summary>
        public long Time => _timelines.Count > 0 ? _timelines[0].time : 0;

        /// <summary>
        /// フレームの最後に 1 回：位置が変わったユニットの可動部に書き、続けてそのユニットのチャックの子に書く（MotionInternal の「見た目への反映」と同じ順）。
        /// 書いたユニットの数を返す
        /// </summary>
        public int Write()
        {
            int n = 0;
            foreach (var e in _entries)
            {
                var p = e.Tl.applied;
                if (p.Equals(e.Written)) continue;   // applied は UnitTimeline が Unity の == で変えた時だけ替わる。ここはそのままの値で見る
                e.Written = p;
                n++;
                var move = e.Unit.moveObject;
                // KMX：回転は localEulerAngles = position、直動は localPosition = position（Core の LocalOf が Unity と同じ Quat を作る）
                var local = UnitPose.LocalOf(e.IsRotate, p);
                if (e.IsRotate) move.localRotation = local.rotation;
                else move.localPosition = local.position;
                ApplyChuckChildren(e, p);
            }
            return n;
        }

        /// <summary>MotionInternal.ApplyChuckChildren（親の可動部から読んだ今の値 × 向き × 倍率 ＋ オフセット）</summary>
        static void ApplyChuckChildren(Entry e, Vec3 position)
        {
            var u = e.Unit;
            if (u.chuck?.children == null) return;
            var moveDir = UnitPose.MoveDirOf(u.action.axis);
            var parentLocal = e.IsRotate ? u.moveObject.localEulerAngles : u.moveObject.localPosition;
            foreach (var (info, child) in u.chuckChildren)
            {
                var cm = child?.moveObject;
                if (cm == null) continue;   // 子ユニットが見つからない・動作部が無い（KMX も飛ばす）
                var v = UnitPose.ChuckChild(parentLocal, position, info.dir, info.rate, info.offset, moveDir, e.IsRotate, u.action.exModeChange);
                var local = UnitPose.LocalOf(e.IsRotate, v);
                if (e.IsRotate) cm.localRotation = local.rotation;
                else cm.localPosition = local.position;
            }
        }
    }
}
