using System;
using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.CoreTests.Frames
{
    /// <summary>FrameSpec の確かめ（xUnit に頼らない。Godot の側でも同じファイルを使うため）。合わない時は FrameSpecException</summary>
    public static class Check
    {
        public static void True(bool ok, string what)
        {
            if (!ok) throw new FrameSpecException(what);
        }

        public static void Same(object e, object a) => True(ReferenceEquals(e, a), $"同じ物でない（答え {e}・こちら {a}）");

        public static void Contains<T>(T x, IEnumerable<T> list) => True(list.Contains(x), $"{x} が無い");

        public static void DoesNotContain<T>(T x, IEnumerable<T> list) => True(!list.Contains(x), $"{x} が有る");

        public static void Equal<T>(IEnumerable<T> e, IEnumerable<T> a) =>
            True(e.SequenceEqual(a), $"並びが違う（答え {string.Join(",", e)}・こちら {string.Join(",", a)}）");
    }

    public sealed class FrameSpecException : Exception
    {
        public FrameSpecException(string message) : base(message) { }
    }

    /// <summary>
    /// IFrame の作りが Unity の Transform と同じ決まりで動くかの試験（作り方に依らない）。
    /// create(name, parent) で枠を作る関数を受けるので、CoreTests の TestFrame と、後で作る Godot の Node3D の IFrame の両方に同じ試験を掛けられる。
    /// 答えは手で出した物（Unity の決まり：localToWorld＝親 × TRS、Euler は Z→X→Y で 0〜360°、parent を入れる時はワールドを保つ）
    /// </summary>
    public static class FrameSpec
    {
        public delegate IFrame Create(string name, IFrame parent);

        const double Tol = 1e-5;

        static void Near(Vec3 e, Vec3 a, string what, double tol = Tol)
        {
            double d = Math.Sqrt((double)(e.x - a.x) * (e.x - a.x) + (double)(e.y - a.y) * (e.y - a.y) + (double)(e.z - a.z) * (e.z - a.z));
            Check.True(d <= tol, $"{what}：答え {e.ToString("F6")}・こちら {a.ToString("F6")}");
        }

        static void SameRot(Quat e, Quat a, string what)
        {
            Check.True(RotDiff(e, a) <= 1e-5, $"{what}：答え {e.ToString("F7")}・こちら {a.ToString("F7")}");
        }

        /// <summary>
        /// 2 つの姿勢の違い（q と −q は同じ姿勢なので近い方の成分の差の最大）。
        /// 内積の acos は 1 の近くで float の丸めが大きく出るので使わない。1e-5 で角度にして約 0.001°
        /// </summary>
        public static double RotDiff(Quat e, Quat a)
        {
            double p = Math.Max(Math.Max(Math.Abs((double)e.x - a.x), Math.Abs((double)e.y - a.y)), Math.Max(Math.Abs((double)e.z - a.z), Math.Abs((double)e.w - a.w)));
            double m = Math.Max(Math.Max(Math.Abs((double)e.x + a.x), Math.Abs((double)e.y + a.y)), Math.Max(Math.Abs((double)e.z + a.z), Math.Abs((double)e.w + a.w)));
            return Math.Min(p, m);
        }

        /// <summary>全部の試験（名前と中身）。xUnit の Theory から 1 つずつ呼ぶ</summary>
        public static readonly IReadOnlyDictionary<string, Action<Create>> All = new Dictionary<string, Action<Create>>
        {
            ["親が無い時はローカルとワールドが同じ"] = c =>
            {
                var a = c("a", null);
                a.localPosition = new Vec3(1, 2, 3);
                a.localRotation = Quat.Euler(10, 20, 30);
                Near(new Vec3(1, 2, 3), a.position, "position");
                SameRot(Quat.Euler(10, 20, 30), a.rotation, "rotation");
            },
            ["子の位置は親の大きさ・回転・位置を順に掛ける"] = c =>
            {
                var p = c("p", null);
                p.localPosition = new Vec3(1, 0, 0);
                p.localRotation = Quat.AngleAxis(90, Vec3.up);   // +X → −Z（Y のまわりに 90°）
                p.localScale = new Vec3(2, 2, 2);
                var k = c("k", p);
                k.localPosition = new Vec3(1, 0, 0);
                // 親の TRS：大きさ 2 で (2,0,0)、回して (0,0,−2)、足して (1,0,−2)
                Near(new Vec3(1, 0, -2), k.position, "position");
                Near(new Vec3(1, 0, -2), p.TransformPoint(new Vec3(1, 0, 0)), "TransformPoint");
                Near(new Vec3(0, 0, -2), p.TransformVector(new Vec3(1, 0, 0)), "TransformVector（位置は足さない・大きさは掛ける）");
                Near(new Vec3(0, 0, -1), p.TransformDirection(new Vec3(1, 0, 0)), "TransformDirection（回転だけ）");
                Near(new Vec3(1, 0, 0), p.InverseTransformPoint(new Vec3(1, 0, -2)), "InverseTransformPoint");
                Near(new Vec3(1, 0, 0), p.InverseTransformVector(new Vec3(0, 0, -2)), "InverseTransformVector");
                Near(new Vec3(1, 0, 0), p.InverseTransformDirection(new Vec3(0, 0, -1)), "InverseTransformDirection");
            },
            ["一様でない大きさは点とベクトルに掛かり向きには掛からない"] = c =>
            {
                var p = c("p", null);
                p.localScale = new Vec3(2, 3, 4);
                p.localRotation = Quat.AngleAxis(90, Vec3.forward);   // +X → +Y
                Near(new Vec3(0, 2, 0), p.TransformVector(Vec3.right), "TransformVector");
                Near(new Vec3(0, 1, 0), p.TransformDirection(Vec3.right), "TransformDirection");
                Near(Vec3.right, p.InverseTransformVector(new Vec3(0, 2, 0)), "InverseTransformVector");
                var k = c("k", p);
                k.localRotation = Quat.AngleAxis(30, Vec3.up);
                SameRot(p.rotation * Quat.AngleAxis(30, Vec3.up), k.rotation, "子の rotation は大きさに依らない");
            },
            ["ワールドの位置・姿勢を入れるとローカルが親から直る"] = c =>
            {
                var p = c("p", null);
                p.localPosition = new Vec3(0, 1, 0);
                p.localRotation = Quat.AngleAxis(-90, Vec3.right);
                p.localScale = new Vec3(0.5f, 0.5f, 0.5f);
                var k = c("k", p);
                k.position = new Vec3(3, 4, 5);
                k.rotation = Quat.Euler(5, 15, 25);
                Near(new Vec3(3, 4, 5), k.position, "position");
                SameRot(Quat.Euler(5, 15, 25), k.rotation, "rotation");
                Near(p.InverseTransformPoint(new Vec3(3, 4, 5)), k.localPosition, "localPosition");
                SameRot(Quat.Inverse(p.rotation) * Quat.Euler(5, 15, 25), k.localRotation, "localRotation");
            },
            ["オイラー角は Z→X→Y の順で読むと 0〜360"] = c =>
            {
                var a = c("a", null);
                a.localEulerAngles = new Vec3(-30, 200, -10);
                // 書いた値ではなく、姿勢から出した 0〜360 の値（330, 200, 350）
                Near(new Vec3(330, 200, 350), a.localEulerAngles, "localEulerAngles", 1e-3);
                SameRot(Quat.AngleAxis(200, Vec3.up) * Quat.AngleAxis(-30, Vec3.right) * Quat.AngleAxis(-10, Vec3.forward), a.localRotation, "Z→X→Y");
                var k = c("k", a);
                k.localEulerAngles = new Vec3(0, 90, 0);
                SameRot(a.rotation * Quat.Euler(0, 90, 0), Quat.Euler(k.eulerAngles), "eulerAngles はワールド");
                k.eulerAngles = new Vec3(10, 0, 0);
                SameRot(Quat.Euler(10, 0, 0), k.rotation, "eulerAngles を入れる");
            },
            ["parent を入れる時はワールドを保つ"] = c =>
            {
                var a = c("a", null);
                a.localPosition = new Vec3(1, 2, 3);
                a.localRotation = Quat.Euler(0, 45, 0);
                var b = c("b", null);
                b.localPosition = new Vec3(-2, 0, 1);
                b.localRotation = Quat.Euler(30, 0, 0);
                b.localScale = new Vec3(2, 2, 2);
                var pos = a.position;
                var rot = a.rotation;
                a.parent = b;
                Check.Same(b, a.parent);
                Check.Contains(a, b.children);
                Near(pos, a.position, "position");
                SameRot(rot, a.rotation, "rotation");
                Near(new Vec3(0.5f, 0.5f, 0.5f), a.localScale, "localScale（親の大きさ 2 の下で、ワールドの大きさ 1 を保つ）");
                Near(new Vec3(1, 0, 0), Quat.Inverse(a.rotation) * a.TransformVector(Vec3.right), "ワールドの大きさ 1");
                // 親を動かすと付いて動く
                b.position = b.position + new Vec3(0, 1, 0);
                Near(pos + new Vec3(0, 1, 0), a.position, "親に付いて動く");
                // 外す
                a.parent = null;
                Check.DoesNotContain(a, b.children);
                Near(pos + new Vec3(0, 1, 0), a.position, "外してもワールドを保つ");
            },
            ["子は付けた順に並ぶ"] = c =>
            {
                var m = c("m", null);
                c("k1", m);
                var k2 = c("k2", null);
                k2.parent = m;
                c("k3", m);
                Check.Equal(new[] { "k1", "k2", "k3" }, m.children.Select(x => x.name).ToArray());
            },
            ["子に付けた点は親が回ると一緒に回る"] = c =>
            {
                var m = c("main", null);
                m.localPosition = new Vec3(0, 0.5f, 0);
                var pt = c("PointA", null);
                pt.position = new Vec3(0.1f, 0.5f, 0);
                pt.parent = m;
                m.localRotation = Quat.AngleAxis(90, Vec3.up);
                Near(new Vec3(0, 0.5f, -0.1f), pt.position, "回した後の点");
            },
            ["自分か自分の下を親にしても何も変わらない"] = c =>
            {
                // KMX のタイムチャートのユニット：動作モデルが入れ物の子なので、PreModelRestruct が入れ物の親に入れ物自身を入れる
                var top = c("top", null);
                var unit = c("unit", top);
                unit.localPosition = new Vec3(1, 0, 0);
                var move = c("move", unit);
                unit.parent = unit;
                unit.parent = move;
                Check.Same(top, unit.parent);
                Check.Same(unit, move.parent);
                Near(new Vec3(1, 0, 0), unit.position, "位置");
                Check.Equal(new[] { "unit" }, top.children.Select(x => x.name).ToArray());
            },
        };
    }
}
