using System.Collections.Generic;
using System.Linq;
using Kmx.Core.Math3D;
using Mathf = Kmx.Core.Math3D.KMath;
using Quaternion = Kmx.Core.Math3D.Quat;
using Vector3 = Kmx.Core.Math3D.Vec3;

namespace Kmx.Core.Mechanisms
{
    /// <summary>機構の診断の答え（ログの 1 行に使う）</summary>
    public sealed class ExMechDiagResult
    {
        /// <summary>入力の範囲（初めからの量。度 または m）。試験の数字の書き出しに使う</summary>
        public float lo;
        public float hi;
        /// <summary>1 行の結果（「回る軸 ワールド X（クランク X・コンロッド Z）、可動範囲 0〜177.8°・ずれ最大 0.00mm」）</summary>
        public string result;
    }

    /// <summary>
    /// 拡張機構の計算の共通（2026-12-12。Unity の ExMechInfo から移した。スライダークランク・レバー・ゼネバが使う）
    /// </summary>
    public static class ExMechCommon
    {
        /// <summary>向きの軸を除く印（X の軸なら (0,1,1)）。Unity の ExMechInfo の mainMask・moveMask などと同じ</summary>
        public static Vector3 Mask(Vector3 dir) => new Vector3(
            ((dir == Vector3.right) || (dir == Vector3.left)) ? 0 : 1,
            ((dir == Vector3.up) || (dir == Vector3.down)) ? 0 : 1,
            ((dir == Vector3.forward) || (dir == Vector3.back)) ? 0 : 1);

        /// <summary>±180°に正規化</summary>
        public static float NormalizeAngle(float angle)
        {
            var tmp = (angle + 360) % 360;
            return tmp > 180 ? tmp - 360 : tmp;
        }

        /// <summary>正規化: −π ≦ a ＜ π（π は −π になる。Unity の ExMechInfo の NormalizeRad のまま）</summary>
        public static float NormalizeRad(float a)
        {
            a = (a + Mathf.PI) % (2f * Mathf.PI);
            if (a < 0)
            {
                a += 2f * Mathf.PI;
            }
            a -= Mathf.PI;
            return a;
        }

        /// <summary>q を軸 axis（ローカル）まわりの符号付きの角度にする（度。±180）</summary>
        public static float SignedAngleAbout(Quaternion q, Vector3 axis)
        {
            q.ToAngleAxis(out var ang, out var ax);
            if (ang > 180f)
            {
                ang -= 360f;
            }
            if (Mathf.Abs(ang) < 1e-4f)
            {
                return 0f;
            }
            return ang * Mathf.Sign(Vector3.Dot(ax, axis));
        }

        /// <summary>
        /// モデルのすぐ下の子で一番遠い点（Z はない前提）。dir の 0 の成分が 0.001 を超える子は除く（dir.x と dir.y が同じ時は除かない）。
        /// 見つかった子を obj に入れる（無ければ obj はそのまま）
        /// </summary>
        public static Vector3 FarPoint(IFrame model, ref IFrame obj, Vector3 dir)
        {
            var point = Vector3.zero;
            var distance = 0f;
            foreach (var child in model.children)
            {
                if (dir.x != dir.y)
                {
                    if (((dir.x == 0) && (System.Math.Abs(child.localPosition.x) > 0.001)) || ((dir.y == 0) && (System.Math.Abs(child.localPosition.y) > 0.001)))
                    {
                        continue;
                    }
                }
                var d = Vector3.Distance(Vector3.zero, Vector3.Scale(child.localPosition, dir));
                if (distance < d)
                {
                    distance = d;
                    point = child.localPosition;
                    obj = child;
                }
            }
            return point;
        }

        /// <summary>跳びの並び（最大 5 つと「ほか n」。無ければ「なし」）</summary>
        public static string JumpsText(List<string> jumps) =>
            jumps.Count == 0 ? "なし" : string.Join("・", jumps.Take(5)) + (jumps.Count > 5 ? $" ほか {jumps.Count - 5}" : "");
    }
}
