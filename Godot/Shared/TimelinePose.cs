using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;

namespace Kmx.Shared
{
    /// <summary>
    /// 時刻で動かす所 1 つ（動作部・チャックの子の動作部・機構の部品）の、初めの姿勢と、当てた姿勢を書く所。
    /// 姿勢は IFrame の値（Unity の座標・左手系。Godot では NodeFrame が直す）なので、記録（Unity の localPosition・localRotation）とそのまま比べられる。
    /// 初めの値は KMX の MotionInternal.RenewMoveDir と同じく、組んだ後の localPosition・localEulerAngles（回転の軸の innerPosition）・localRotation を取る。
    /// 書くのは KMX と同じく親のローカル（直動＝localPosition、回転＝localRotation。回転は Core の LocalOf が Quat で返す）
    /// </summary>
    public sealed class TimelinePose
    {
        public readonly IFrame Frame;
        /// <summary>初めの localPosition（直動の innerPosition）</summary>
        public Vec3 InitPos { get; private set; }
        /// <summary>初めの localEulerAngles（回転の innerPosition）</summary>
        public Vec3 InitEuler { get; private set; }
        /// <summary>初めの localRotation</summary>
        public Quat InitRot { get; private set; }

        public TimelinePose(IFrame frame)
        {
            Frame = frame;
            Capture();
        }

        /// <summary>今の姿勢を初めの値にする（組んだ後・読み直しの後に呼ぶ）</summary>
        public void Capture()
        {
            InitPos = Frame.localPosition;
            InitEuler = Frame.localEulerAngles;
            InitRot = Frame.localRotation;
        }

        /// <summary>直動：親のローカルの位置を書く</summary>
        public void SetLocalPosition(Vec3 p) => Frame.localPosition = p;

        /// <summary>回転：親のローカルの向きを書く</summary>
        public void SetLocalRotation(Quat q) => Frame.localRotation = q;

        /// <summary>初めの姿勢に戻す（時刻 0 へ・止めた時の K/J/N の手の動かしの基準）</summary>
        public void Restore()
        {
            Frame.localPosition = InitPos;
            Frame.localRotation = InitRot;
        }
    }
}
