using System.Collections.Generic;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.CoreTests.Frames
{
    /// <summary>
    /// CoreTests 用の、Godot・Unity に頼らない Core の IFrame の作り。Unity の Transform の決まりに合わせる：
    /// - ローカルに位置・姿勢・大きさを持ち、ワールドは親をたどって出す（localToWorld＝親の localToWorld × TRS）。
    /// - TransformPoint は大きさも掛ける。TransformDirection は回転だけ。TransformVector は回転と大きさ（位置は足さない）。Inverse はその逆。
    /// - rotation＝親の rotation × localRotation（大きさは向きに入れない）。
    /// - localEulerAngles・eulerAngles は、読むたびに姿勢（クォータニオン）から出す（Z→X→Y の順、0〜360°。Core の Quat.eulerAngles）。
    ///   書いた値をそのまま覚えて返すことはしない（D974 の書き出しの約 4000 の姿勢で、Unity の値は姿勢から出した値と同じだった。TestFrameTests）。
    ///   X が ±90° のごく近く（|sinX| ≥ 0.999998）は、Unity と同じく Z を 0 にして Y＝2·atan2(q.y, q.w)（Core 40bd1ce から）。
    ///   Unity と違う所：−0.0001° より小さい負は Unity はそのまま返す（こちらは 360 近くにする。回転としては同じ）。
    /// - parent を入れる時はワールドの位置・姿勢を保ち、大きさは lossyScale を保つように localScale を直す（Unity と同じく、回った親の一様でない大きさは保てない）。
    /// - lossyScale は、親から順に大きさを掛けた物（回転の入った一様でない大きさの時、Unity の lossyScale も近似）。
    /// </summary>
    public sealed class TestFrame : IFrame
    {
        readonly List<TestFrame> _children = new();
        TestFrame _parent;

        public TestFrame(string name, TestFrame parent = null)
        {
            this.name = name;
            if (parent != null)
            {
                _parent = parent;
                parent._children.Add(this);
            }
        }

        public string name { get; }
        public Vec3 localPosition { get; set; }
        public Quat localRotation { get; set; } = Quat.identity;
        public Vec3 localScale { get; set; } = Vec3.one;

        public IEnumerable<IFrame> children => _children;

        public IFrame parent
        {
            get => _parent;
            set
            {
                var p = (TestFrame)value;
                if (p == _parent) return;
                // 自分か自分の下を親にする時は何も変えない（Unity も親子が輪になる付け替えはしない）
                for (var x = p; x != null; x = x._parent)
                    if (x == this) return;
                var pos = position;
                var rot = rotation;
                var lossy = lossyScale;
                _parent?._children.Remove(this);
                _parent = p;
                p?._children.Add(this);
                position = pos;
                rotation = rot;
                var pl = p != null ? p.lossyScale : Vec3.one;
                localScale = new Vec3(Div(lossy.x, pl.x), Div(lossy.y, pl.y), Div(lossy.z, pl.z));
            }
        }

        static float Div(float a, float b) => b != 0f ? a / b : a;

        public Vec3 position
        {
            get => _parent != null ? _parent.TransformPoint(localPosition) : localPosition;
            set => localPosition = _parent != null ? _parent.InverseTransformPoint(value) : value;
        }

        public Quat rotation
        {
            get => _parent != null ? _parent.rotation * localRotation : localRotation;
            set => localRotation = _parent != null ? Quat.Inverse(_parent.rotation) * value : value;
        }

        public Vec3 lossyScale
        {
            get
            {
                var s = localScale;
                return _parent != null ? Vec3.Scale(_parent.lossyScale, s) : s;
            }
        }

        public Vec3 localEulerAngles
        {
            get => localRotation.eulerAngles;
            set => localRotation = Quat.Euler(value);
        }

        public Vec3 eulerAngles
        {
            get => rotation.eulerAngles;
            set => rotation = Quat.Euler(value);
        }

        public Vec3 TransformPoint(Vec3 p)
        {
            var local = localPosition + localRotation * Vec3.Scale(localScale, p);
            return _parent != null ? _parent.TransformPoint(local) : local;
        }

        public Vec3 TransformVector(Vec3 v)
        {
            var local = localRotation * Vec3.Scale(localScale, v);
            return _parent != null ? _parent.TransformVector(local) : local;
        }

        public Vec3 TransformDirection(Vec3 d) => rotation * d;

        public Vec3 InverseTransformPoint(Vec3 p)
        {
            var inParent = _parent != null ? _parent.InverseTransformPoint(p) : p;
            return DivScale(Quat.Inverse(localRotation) * (inParent - localPosition));
        }

        public Vec3 InverseTransformVector(Vec3 v)
        {
            var inParent = _parent != null ? _parent.InverseTransformVector(v) : v;
            return DivScale(Quat.Inverse(localRotation) * inParent);
        }

        public Vec3 InverseTransformDirection(Vec3 d) => Quat.Inverse(rotation) * d;

        Vec3 DivScale(Vec3 v) => new(Div(v.x, localScale.x), Div(v.y, localScale.y), Div(v.z, localScale.z));

        public override string ToString() => name;
    }
}
