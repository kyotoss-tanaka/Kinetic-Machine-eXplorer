using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// 並行リンク機構の試験に使う数字（入力と答え）を書き出す（2026-12-12）。揺動機構・ピストンクランク機構と同じく、Editor のメニュー
/// 「Kyotoss/機構の試験の数字を書き出す…」で出す所を選んだ時だけ（SwingTestRecord.PrefDir を使う）。
/// 1 ユニット 1 ファイル（parallel_&lt;ユニット&gt;.json）。計算を Core に移す前と後で同じかを並べて見るため。
/// 並行リンク機構は Transform の親子（主軸・アームのモデルに付けた点）で動くので、入力は各スロットの root とモデルのワールドの位置・姿勢、
/// 答えは主軸の角度ごとの各スロットの root のワールドの位置・姿勢と、角度ごとの解の表・ログの全部
/// </summary>
public static class ParallelLinkTestRecord
{
    /// <summary>可動範囲（lo〜hi）を等分する数</summary>
    public const int RangeSamples = 20;

    /// <summary>可動範囲の外も見る角度（±180° をこの刻みで）</summary>
    public const float WideStep = 30f;

    /// <summary>Transform 1 つの様子（ワールドの位置・姿勢と、ローカルの姿勢・オイラー角・親のワールドの姿勢）</summary>
    public struct Pose
    {
        public bool has;
        public Vector3 pos;
        public Quaternion rot;
        public Quaternion localRot;
        public Vector3 localEuler;
        public Quaternion parentRot;

        public static Pose Of(Transform t)
        {
            if (t == null)
            {
                return new Pose();
            }
            return new Pose
            {
                has = true,
                pos = t.position,
                rot = t.rotation,
                localRot = t.localRotation,
                localEuler = t.localEulerAngles,
                parentRot = t.parent != null ? t.parent.rotation : Quaternion.identity,
            };
        }
    }

    /// <summary>スロット 1 つ（root＝回転中心の指定があればピボット、無ければモデル）</summary>
    public struct Slot
    {
        public string name;
        public bool hasModel;
        public bool rootIsModel;
        public Pose root;
        public Pose model;
    }

    /// <summary>入力（Initialize の初め、診断で動かす前に取る）</summary>
    public sealed class Input
    {
        public bool isDouble;
        public Vector3 mainDir;
        public Slot main;
        public List<Slot> slots = new();
        public List<float> rangeValues = new();
        public string rangeSource = "";
        public List<(string part, Quaternion rot, bool pivot)> frames = new();
    }

    /// <summary>主軸の角度 1 つの答え</summary>
    public struct Sample
    {
        public float angle;
        public bool ok;
        public List<Pose> roots;
        public float dev1, dev2;
    }

    /// <summary>答え</summary>
    public sealed class Answer
    {
        public string solver = "";
        public float lo, hi;
        public string rangeNote = "";
        public Vector3 linkN, linkU, linkV;
        public float linkR, rodLenInPlane;
        public Vector2 initJ2;
        public Vector3 initDir1, initDir3;
        public List<Vector3> dirs = new();
        public List<Vector3> offsets = new();
        /// <summary>角度ごとの解の表（TableStep 刻み・−180〜180°）。無ければ空</summary>
        public float tableStep;
        public List<Vector2> tableJ = new();
        public List<float> tablePlate = new();
        /// <summary>スロットごとの、初期化の後の root の親（スロットの番号。−2＝主軸、−1＝スロットではない・モデルなし）。角度ごとの向きは親で決まる（2026-12-12 godot から）</summary>
        public List<int> parentSlots = new();
        public List<Sample> samples = new();
        public string logLine = "";
        public string logFull = "";
    }

    /// <summary>root の親が、どのスロットのモデル（か回転中心）か（スロットの番号。−2＝主軸、−1＝スロットではない・親なし）</summary>
    public static int ParentSlot(ExMechInfo info, Transform root)
    {
        var p = root != null ? root.parent : null;
        if (p == null)
        {
            return -1;
        }
        bool Is(ExMechAxisInfo ax) => (ax != null) && (ax.model != null) && ((p == ax.model.transform) || (p == ax.root));
        if (Is(info.mainAxis))
        {
            return -2;
        }
        for (var i = 0; i < info.axisInfos.Count; i++)
        {
            if (Is(info.axisInfos[i]))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>入力を取る（書き出す所が決まっていない時は null）</summary>
    public static Input Capture(ExMechInfo info, bool isDouble)
    {
        if (string.IsNullOrEmpty(SwingTestRecord.Dir))
        {
            return null;
        }
        Slot SlotOf(string name, ExMechAxisInfo ax)
        {
            if ((ax == null) || (ax.model == null))
            {
                return new Slot { name = name };
            }
            var root = ax.root;
            return new Slot
            {
                name = name,
                hasModel = true,
                rootIsModel = root == ax.model.transform,
                root = Pose.Of(root),
                model = Pose.Of(ax.model.transform),
            };
        }
        var partNames = new[] { "アーム1", "アーム2", "リンク1", "アーム3", "プレート", "リンク2" };
        var input = new Input
        {
            isDouble = isDouble,
            mainDir = info.mainDir,
            main = SlotOf("主軸", info.mainAxis),
            rangeValues = new List<float>(info.diagRangeValues),
            rangeSource = info.diagRangeSource ?? "",
        };
        ExMechDiag.AddFrames(input.frames, "主軸", info.mainAxis);
        for (var i = 0; i < info.axisInfos.Count; i++)
        {
            var name = i < partNames.Length ? partNames[i] : $"スロット{i}";
            input.slots.Add(SlotOf(name, info.axisInfos[i]));
            if (i < (isDouble ? 6 : 3))
            {
                ExMechDiag.AddFrames(input.frames, name, info.axisInfos[i]);
            }
        }
        return input;
    }

    public static void Write(string unit, Input input, Answer ans)
    {
        var dir = SwingTestRecord.Dir;
        if (string.IsNullOrEmpty(dir) || (input == null))
        {
            return;
        }
        try
        {
            string F(float f) => SwingTestRecord.F(f);
            string V(Vector3 v) => SwingTestRecord.V(v.ToCore());
            string Q(Quaternion q) => SwingTestRecord.Q(q.ToCore());
            string V2(Vector2 v) => $"[{F(v.x)}, {F(v.y)}]";
            string S(string s) => SwingTestRecord.Str(s ?? "");
            string B(bool b) => b ? "true" : "false";
            string P(Pose p) => p.has
                ? $"{{ \"pos\": {V(p.pos)}, \"rot\": {Q(p.rot)}, \"localRot\": {Q(p.localRot)}, \"localEuler\": {V(p.localEuler)}, \"parentRot\": {Q(p.parentRot)} }}"
                : "null";
            string Sl(Slot s) =>
                $"{{ \"name\": {S(s.name)}, \"hasModel\": {B(s.hasModel)}, \"rootIsModel\": {B(s.rootIsModel)},\n        \"root\": {P(s.root)},\n        \"model\": {P(s.model)} }}";
            string Join<T>(IList<T> list, Func<T, string> f, string sep = ", ")
            {
                var parts = new string[list.Count];
                for (var i = 0; i < list.Count; i++)
                {
                    parts[i] = f(list[i]);
                }
                return string.Join(sep, parts);
            }

            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"unit\": {S(unit)},\n");
            sb.Append("  \"input\": {\n");
            sb.Append($"    \"isDouble\": {B(input.isDouble)},\n");
            sb.Append($"    \"mainDir\": {V(input.mainDir)},\n");
            sb.Append($"    \"main\": {Sl(input.main)},\n");
            sb.Append($"    \"slots\": [\n      {Join(input.slots, Sl, ",\n      ")}\n    ],\n");
            sb.Append($"    \"rangeValues\": [{Join(input.rangeValues, F)}],\n");
            sb.Append($"    \"rangeSource\": {S(input.rangeSource)},\n");
            sb.Append($"    \"frames\": [\n      {Join(input.frames, f => $"{{ \"part\": {S(f.part)}, \"pivot\": {B(f.pivot)}, \"rot\": {Q(f.rot)} }}", ",\n      ")}\n    ]\n");
            sb.Append("  },\n");
            sb.Append("  \"answer\": {\n");
            sb.Append($"    \"solver\": {S(ans.solver)},\n");
            sb.Append($"    \"lo\": {F(ans.lo)},\n    \"hi\": {F(ans.hi)},\n    \"rangeNote\": {S(ans.rangeNote)},\n");
            sb.Append($"    \"linkN\": {V(ans.linkN)},\n    \"linkU\": {V(ans.linkU)},\n    \"linkV\": {V(ans.linkV)},\n");
            sb.Append($"    \"linkR\": {F(ans.linkR)},\n    \"rodLenInPlane\": {F(ans.rodLenInPlane)},\n    \"initJ2\": {V2(ans.initJ2)},\n");
            sb.Append($"    \"initDir1\": {V(ans.initDir1)},\n    \"initDir3\": {V(ans.initDir3)},\n");
            sb.Append($"    \"dirs\": [{Join(ans.dirs, V)}],\n");
            sb.Append($"    \"offsets\": [{Join(ans.offsets, V)}],\n");
            sb.Append($"    \"tableStep\": {F(ans.tableStep)},\n");
            sb.Append($"    \"tableJ\": [{Join(ans.tableJ, V2)}],\n");
            sb.Append($"    \"tablePlate\": [{Join(ans.tablePlate, F)}],\n");
            sb.Append($"    \"parentSlots\": [{Join(ans.parentSlots, n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))}],\n");
            sb.Append("    \"samples\": [\n");
            for (var i = 0; i < ans.samples.Count; i++)
            {
                var s = ans.samples[i];
                sb.Append($"      {{ \"angle\": {F(s.angle)}, \"ok\": {B(s.ok)}, \"dev1\": {F(s.dev1)}, \"dev2\": {F(s.dev2)},\n        \"roots\": [{Join(s.roots, P, ",\n          ")}] }}{(i + 1 < ans.samples.Count ? "," : "")}\n");
            }
            sb.Append("    ],\n");
            sb.Append($"    \"logLine\": {S(ans.logLine)},\n");
            sb.Append($"    \"logFull\": {S(ans.logFull)}\n");
            sb.Append("  }\n}\n");
            Directory.CreateDirectory(dir);
            var safe = string.Concat(unit.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(dir, $"parallel_{safe}.json");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[並行リンク機構] 試験の数字を書き出しました：{path}");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[並行リンク機構] 試験の数字を書き出せません：{ex.Message}");
        }
    }
}
