using System.Collections.Generic;
using Kmx.Core.Math3D;

namespace Kmx.Core.Mechanisms
{
    /// <summary>
    /// 部品の座標の枠 1 つ（2026-12-12。Unity の Transform、Godot の Node3D に当たる）。
    /// Transform の親子で動く機構（スライダークランク・レバー・ゼネバ）の計算を Core に置くために、Transform と同じ名前・同じ意味にした。
    /// 大きさ（scale）は 1 とみなす（Unity 側は Transform にそのまま任せる）。
    /// 名前・向きは Unity と同じ（左手系・m・度）
    /// </summary>
    public interface IFrame
    {
        string name { get; }

        Vec3 position { get; set; }
        Quat rotation { get; set; }
        Vec3 localPosition { get; set; }
        Quat localRotation { get; set; }

        /// <summary>
        /// ローカルのオイラー角（Transform に任せる）。Unity は読むたびに今の姿勢から計算し直す（Quat.eulerAngles と同じ式。X は −90〜90 を 0〜360 に、
        /// X が ±90° 近くでは Z＝0）。なので、入れた値がそのまま返るとは限らない（例：(−10, 0, 0) は (350, 0, 0)、(100, 0, 0) は (80, 180, 180) で返る）
        /// </summary>
        Vec3 localEulerAngles { get; set; }

        Vec3 eulerAngles { get; set; }

        /// <summary>ローカルの大きさ（作った枠を 1 に戻すのに使う）</summary>
        Vec3 localScale { get; set; }

        /// <summary>親。入れる時はワールドの位置・姿勢を保つ（Unity の transform.parent ＝ と同じ）</summary>
        IFrame parent { get; set; }

        /// <summary>すぐ下の子（Unity の foreach (Transform c in t) と同じ順）</summary>
        IEnumerable<IFrame> children { get; }

        Vec3 TransformPoint(Vec3 p);
        Vec3 InverseTransformPoint(Vec3 p);
        Vec3 TransformDirection(Vec3 d);
        Vec3 InverseTransformDirection(Vec3 d);
        Vec3 TransformVector(Vec3 v);
        Vec3 InverseTransformVector(Vec3 v);
    }
}
