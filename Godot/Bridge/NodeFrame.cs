using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using Kmx.Core.Mechanisms;
using UVec3 = Kmx.Core.Math3D.Vec3;   // Unity の値（UnityCoords.cs と同じ）
using UQuat = Kmx.Core.Math3D.Quat;

namespace Kmx.Bridge
{
    /// <summary>
    /// Godot の Node3D を Core の IFrame にする（Unity の TransformFrame に当たる）。値は全部 Unity の座標（左手系・m・度）で出し入れし、
    /// 変換は GodotCoords（式は UnityCoords の 1 か所）を通す。決まりは Unity の Transform と同じ（CoreTests の TestFrame・FrameSpec と同じ）：
    /// - ワールドは親をたどって出す（場面に入っていなくても使える）。親が Node3D でない所（場面の根など）で止める。
    /// - rotation は親から順にローカルの回転を掛けた物（大きさは入れない）。TransformPoint・TransformVector は大きさも掛ける（Godot の Transform3D と同じ）。
    /// - localEulerAngles・eulerAngles は読むたびに姿勢から出す（Core の Quat.eulerAngles。Z→X→Y・0〜360°。ジンバルロックの近くも Unity と同じ）。
    /// - parent を入れる時はワールドの位置・姿勢を保ち、大きさは lossyScale を保つように localScale を直す。null は「場面の根（World）の直下」。
    /// - 同じ Node3D には同じ NodeFrame を返す（Unity の transform と同じく、比べると同じ物）。
    /// </summary>
    public sealed class NodeFrame : IFrame
    {
        static readonly ConditionalWeakTable<Node3D, NodeFrame> Frames = new();

        /// <summary>parent が null の時に付ける所（場面の根）。null の時は親から外すだけ</summary>
        public static Node World;

        public readonly Node3D Node;

        NodeFrame(Node3D node) => Node = node;

        /// <summary>Node3D の IFrame（null なら null）</summary>
        public static NodeFrame Of(Node3D node) => node == null ? null : Frames.GetValue(node, n => new NodeFrame(n));

        /// <summary>新しい Node3D を作って IFrame にする（機構の点・計算の空間。World の直下に入れる）</summary>
        public static IFrame Create(string name)
        {
            var n = new Node3D { Name = name };
            World?.AddChild(n);
            return Of(n);
        }

        public string name => Node.Name;

        // ── ワールド（Godot の値。親をたどる） ──

        static Node3D ParentNode(Node3D n) => n.GetParent() as Node3D;

        static Transform3D GlobalOf(Node3D n)
        {
            var t = n.Transform;
            for (var p = ParentNode(n); p != null; p = ParentNode(p)) t = p.Transform * t;
            return t;
        }

        static Quaternion GlobalRotOf(Node3D n)
        {
            var q = n.Quaternion;
            for (var p = ParentNode(n); p != null; p = ParentNode(p)) q = p.Quaternion * q;
            return q;
        }

        static Vector3 LossyOf(Node3D n)
        {
            var s = n.Scale;
            for (var p = ParentNode(n); p != null; p = ParentNode(p)) s *= p.Scale;
            return s;
        }

        Transform3D ParentGlobal => ParentNode(Node) is { } p ? GlobalOf(p) : Transform3D.Identity;
        Quaternion ParentRot => ParentNode(Node) is { } p ? GlobalRotOf(p) : Quaternion.Identity;

        // ── IFrame（Unity の値） ──

        public UVec3 position
        {
            get => GlobalOf(Node).Origin.ToUnityPosition();
            set => Node.Position = ParentGlobal.AffineInverse() * value.ToGodotPosition();
        }

        public UQuat rotation
        {
            get => GlobalRotOf(Node).ToUnityRotation();
            set => Node.Quaternion = (ParentRot.Inverse() * value.ToGodotRotation()).Normalized();
        }

        public UVec3 localPosition
        {
            get => Node.Position.ToUnityPosition();
            set => Node.Position = value.ToGodotPosition();
        }

        public UQuat localRotation
        {
            get => Node.Quaternion.ToUnityRotation();
            set => Node.Quaternion = value.ToGodotRotation().Normalized();
        }

        public UVec3 localEulerAngles
        {
            get => localRotation.eulerAngles;
            set => localRotation = UQuat.Euler(value);
        }

        public UVec3 eulerAngles
        {
            get => rotation.eulerAngles;
            set => rotation = UQuat.Euler(value);
        }

        public UVec3 localScale
        {
            get => Node.Scale.ToUnityScale();
            set => Node.Scale = value.ToGodotScale();
        }

        public IFrame parent
        {
            get => Node.GetParent() == World ? null : Of(ParentNode(Node));
            set
            {
                var p = (value as NodeFrame)?.Node;
                var target = (Node)p ?? World;
                if (Node.GetParent() == target) return;
                // 自分か自分の下を親にする時は何も変えない（Unity も親子が輪になる付け替えはしない。KMX ではタイムチャートのユニットの入れ物で起きる）
                if (p != null && (p == Node || Node.IsAncestorOf(p))) return;
                var pos = position;
                var rot = rotation;
                var lossy = LossyOf(Node);
                Node.GetParent()?.RemoveChild(Node);
                target?.AddChild(Node);
                position = pos;
                rotation = rot;
                var pl = p != null ? LossyOf(p) : Vector3.One;
                Node.Scale = new Vector3(Div(lossy.X, pl.X), Div(lossy.Y, pl.Y), Div(lossy.Z, pl.Z));
            }
        }

        static float Div(float a, float b) => b != 0f ? a / b : a;

        /// <summary>すぐ下の Node3D の子（付けた順）</summary>
        public IEnumerable<IFrame> children
        {
            get
            {
                foreach (var c in Node.GetChildren())
                {
                    if (c is Node3D n) yield return Of(n);
                }
            }
        }

        public UVec3 TransformPoint(UVec3 p) => (GlobalOf(Node) * p.ToGodotPosition()).ToUnityPosition();
        public UVec3 InverseTransformPoint(UVec3 p) => (GlobalOf(Node).AffineInverse() * p.ToGodotPosition()).ToUnityPosition();
        public UVec3 TransformDirection(UVec3 d) => (GlobalRotOf(Node) * d.ToGodotDirection()).ToUnityDirection();
        public UVec3 InverseTransformDirection(UVec3 d) => (GlobalRotOf(Node).Inverse() * d.ToGodotDirection()).ToUnityDirection();
        public UVec3 TransformVector(UVec3 v) => (GlobalOf(Node).Basis * v.ToGodotDirection()).ToUnityDirection();
        public UVec3 InverseTransformVector(UVec3 v) => (GlobalOf(Node).Basis.Inverse() * v.ToGodotDirection()).ToUnityDirection();

        public override string ToString() => name;
    }
}
