using System;
using System.Globalization;

namespace Kmx.Core.Math3D
{
    /// <summary>
    /// 回転（UnityEngine.Quaternion と同じ名前・同じ意味・同じ計算。float・左手系のまま）。
    /// 掛ける順は Unity と同じ：a * b は「b をしてから a」、q * v は v を回す。角度は度。オイラー角は Unity と同じ Z→X→Y の順
    /// </summary>
    [Serializable]
    public struct Quat : IEquatable<Quat>, IFormattable
    {
        public const float kEpsilon = 0.000001f;

        public float x;
        public float y;
        public float z;
        public float w;

        public Quat(float x, float y, float z, float w)
        {
            this.x = x;
            this.y = y;
            this.z = z;
            this.w = w;
        }

        public float this[int index]
        {
            get
            {
                switch (index)
                {
                    case 0: return x;
                    case 1: return y;
                    case 2: return z;
                    case 3: return w;
                    default: throw new IndexOutOfRangeException("Invalid Quat index!");
                }
            }
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    case 2: z = value; break;
                    case 3: w = value; break;
                    default: throw new IndexOutOfRangeException("Invalid Quat index!");
                }
            }
        }

        public static Quat identity => new Quat(0f, 0f, 0f, 1f);

        public void Set(float newX, float newY, float newZ, float newW)
        {
            x = newX;
            y = newY;
            z = newZ;
            w = newW;
        }

        /// <summary>lhs * rhs：rhs の回転をしてから lhs の回転（Unity と同じ）</summary>
        public static Quat operator *(Quat lhs, Quat rhs) =>
            new Quat(
                lhs.w * rhs.x + lhs.x * rhs.w + lhs.y * rhs.z - lhs.z * rhs.y,
                lhs.w * rhs.y + lhs.y * rhs.w + lhs.z * rhs.x - lhs.x * rhs.z,
                lhs.w * rhs.z + lhs.z * rhs.w + lhs.x * rhs.y - lhs.y * rhs.x,
                lhs.w * rhs.w - lhs.x * rhs.x - lhs.y * rhs.y - lhs.z * rhs.z);

        /// <summary>点（向き）を回す</summary>
        public static Vec3 operator *(Quat rotation, Vec3 point)
        {
            float x = rotation.x * 2f;
            float y = rotation.y * 2f;
            float z = rotation.z * 2f;
            float xx = rotation.x * x;
            float yy = rotation.y * y;
            float zz = rotation.z * z;
            float xy = rotation.x * y;
            float xz = rotation.x * z;
            float yz = rotation.y * z;
            float wx = rotation.w * x;
            float wy = rotation.w * y;
            float wz = rotation.w * z;
            Vec3 res;
            res.x = (1f - (yy + zz)) * point.x + (xy - wz) * point.y + (xz + wy) * point.z;
            res.y = (xy + wz) * point.x + (1f - (xx + zz)) * point.y + (yz - wx) * point.z;
            res.z = (xz - wy) * point.x + (yz + wx) * point.y + (1f - (xx + yy)) * point.z;
            return res;
        }

        private static bool IsEqualUsingDot(float dot) => dot > 1.0f - kEpsilon;

        /// <summary>Unity と同じく、内積が 1−1e-6 を超えれば等しい（同じ回転）</summary>
        public static bool operator ==(Quat lhs, Quat rhs) => IsEqualUsingDot(Dot(lhs, rhs));
        public static bool operator !=(Quat lhs, Quat rhs) => !(lhs == rhs);

        public static float Dot(Quat a, Quat b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        /// <summary>2 つの回転の間の角度（度）</summary>
        public static float Angle(Quat a, Quat b)
        {
            float dot = System.Math.Min(System.Math.Abs(Dot(a, b)), 1.0f);
            return IsEqualUsingDot(dot) ? 0.0f : (float)System.Math.Acos(dot) * 2.0f * KMath.Rad2Deg;
        }

        /// <summary>軸 axis のまわりに angle 度（axis は長さ 1 に直す。長さ 0 なら identity）</summary>
        public static Quat AngleAxis(float angle, Vec3 axis)
        {
            float mag = axis.magnitude;
            if (mag < Vec3.kEpsilon)
            {
                return identity;
            }
            float half = angle * KMath.Deg2Rad * 0.5f;
            float s = (float)System.Math.Sin(half) / mag;
            return new Quat(axis.x * s, axis.y * s, axis.z * s, (float)System.Math.Cos(half));
        }

        /// <summary>回転を角度（度・0〜360）と軸に分ける</summary>
        public void ToAngleAxis(out float angle, out Vec3 axis)
        {
            var q = this;
            if (System.Math.Abs(q.w) > 1.0f)
            {
                q = Normalize(q);
            }
            angle = 2.0f * (float)System.Math.Acos(KMath.Clamp(q.w, -1f, 1f)) * KMath.Rad2Deg;
            float s = (float)System.Math.Sqrt(System.Math.Max(0.0, 1.0 - (double)q.w * q.w));
            axis = s < 0.001f ? new Vec3(1f, 0f, 0f) : new Vec3(q.x / s, q.y / s, q.z / s);
        }

        public static Quat Inverse(Quat rotation)
        {
            float n = rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w;
            if (n < KMath.Epsilon)
            {
                return identity;
            }
            float inv = 1f / n;
            return new Quat(-rotation.x * inv, -rotation.y * inv, -rotation.z * inv, rotation.w * inv);
        }

        public static Quat Normalize(Quat q)
        {
            float mag = (float)System.Math.Sqrt(Dot(q, q));
            if (mag < KMath.Epsilon)
            {
                return identity;
            }
            return new Quat(q.x / mag, q.y / mag, q.z / mag, q.w / mag);
        }

        public void Normalize()
        {
            this = Normalize(this);
        }

        public Quat normalized => Normalize(this);

        /// <summary>オイラー角（度）から。Unity と同じく Z → X → Y の順に回す（q = qY * qX * qZ）</summary>
        public static Quat Euler(float x, float y, float z)
        {
            var qx = AngleAxis(x, Vec3.right);
            var qy = AngleAxis(y, Vec3.up);
            var qz = AngleAxis(z, Vec3.forward);
            return qy * qx * qz;
        }

        public static Quat Euler(Vec3 euler) => Euler(euler.x, euler.y, euler.z);

        /// <summary>オイラー角（度・0〜360。Z → X → Y の順）</summary>
        /// <summary>
        /// eulerAngles がジンバルロックの扱いにする |sin X| の境（2026-12-12 Unity の答えから決めた）。
        /// 試験の記録で、Unity は sin X＝0.999986291（X 89.70°）では普通の式、0.999999407（X 89.94°）ではロックの式（Y＝2·atan2(q.y, q.w)・Z＝0）だった。
        /// 境はこの 2 つの間にあり、正確な値はわからないので、q の式で 0.499999（sin X で 0.999998）にした
        /// </summary>
        public const float GimbalLockSinX = 0.999998f;

        public Vec3 eulerAngles
        {
            get
            {
                var q = Normalize(this);
                float xx = q.x * q.x, yy = q.y * q.y, zz = q.z * q.z;
                float xy = q.x * q.y, xz = q.x * q.z, yz = q.y * q.z;
                float wx = q.w * q.x, wy = q.w * q.y, wz = q.w * q.z;
                float m00 = 1f - 2f * (yy + zz);
                float m02 = 2f * (xz + wy);
                float m10 = 2f * (xy + wz);
                float m11 = 1f - 2f * (xx + zz);
                float m12 = 2f * (yz - wx);
                float m20 = 2f * (xz - wy);
                float m22 = 1f - 2f * (xx + yy);
                float sx = KMath.Clamp(-m12, -1f, 1f);
                float ax = (float)System.Math.Asin(sx);
                float ay, az;
                if (System.Math.Abs(sx) < GimbalLockSinX)
                {
                    ay = (float)System.Math.Atan2(m02, m22);
                    az = (float)System.Math.Atan2(m10, m11);
                }
                else
                {
                    // ジンバルロック（2026-12-12 Unity に合わせた）：X は asin のまま、Z を 0 にして Y＝2·atan2(q.y, q.w)。
                    // X＝±90° ちょうどなら、どんな姿勢も Ry(Y)·Rx(±90°) と書けて、その時 q.y／q.w＝tan(Y/2) になる
                    ay = 2f * (float)System.Math.Atan2(q.y, q.w);
                    az = 0f;
                }
                return new Vec3(Wrap360(ax * KMath.Rad2Deg), Wrap360(ay * KMath.Rad2Deg), Wrap360(az * KMath.Rad2Deg));
            }
            set => this = Euler(value);
        }

        private static float Wrap360(float a)
        {
            a %= 360f;
            if (a < 0f)
            {
                a += 360f;
            }
            return a;
        }

        /// <summary>from の向きを to の向きにする回転</summary>
        public static Quat FromToRotation(Vec3 fromDirection, Vec3 toDirection)
        {
            var v0 = fromDirection.normalized;
            var v1 = toDirection.normalized;
            float d = Vec3.Dot(v0, v1);
            if (d >= 1f - kEpsilon)
            {
                return identity;
            }
            if (d <= -1f + kEpsilon)
            {
                var axis = Vec3.Cross(Vec3.right, v0);
                if (axis.sqrMagnitude < kEpsilon)
                {
                    axis = Vec3.Cross(Vec3.up, v0);
                }
                return AngleAxis(180f, axis);
            }
            float s = (float)System.Math.Sqrt((1f + d) * 2f);
            float invs = 1f / s;
            var c = Vec3.Cross(v0, v1);
            return Normalize(new Quat(c.x * invs, c.y * invs, c.z * invs, s * 0.5f));
        }

        public static Quat LookRotation(Vec3 forward) => LookRotation(forward, Vec3.up);

        /// <summary>前（+Z）を forward に、上（+Y）を upwards に近づける回転</summary>
        public static Quat LookRotation(Vec3 forward, Vec3 upwards)
        {
            var f = forward.normalized;
            if (f.sqrMagnitude < Vec3.kEpsilon)
            {
                return identity;
            }
            var r = Vec3.Cross(upwards, f);
            if (r.sqrMagnitude < Vec3.kEpsilon)
            {
                // 上と前が平行：上の代わりを使う
                r = Vec3.Cross(System.Math.Abs(f.y) < 0.9f ? Vec3.up : Vec3.forward, f);
            }
            r = r.normalized;
            var u = Vec3.Cross(f, r);
            // 列 r・u・f の回転行列 → 四元数
            float m00 = r.x, m01 = u.x, m02 = f.x;
            float m10 = r.y, m11 = u.y, m12 = f.y;
            float m20 = r.z, m21 = u.z, m22 = f.z;
            float tr = m00 + m11 + m22;
            Quat q;
            if (tr > 0f)
            {
                float s = (float)System.Math.Sqrt(tr + 1f) * 2f;
                q = new Quat((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25f * s);
            }
            else if (m00 > m11 && m00 > m22)
            {
                float s = (float)System.Math.Sqrt(1f + m00 - m11 - m22) * 2f;
                q = new Quat(0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s);
            }
            else if (m11 > m22)
            {
                float s = (float)System.Math.Sqrt(1f + m11 - m00 - m22) * 2f;
                q = new Quat((m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m02 - m20) / s);
            }
            else
            {
                float s = (float)System.Math.Sqrt(1f + m22 - m00 - m11) * 2f;
                q = new Quat((m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m10 - m01) / s);
            }
            return Normalize(q);
        }

        public static Quat Slerp(Quat a, Quat b, float t) => SlerpUnclamped(a, b, KMath.Clamp01(t));

        public static Quat SlerpUnclamped(Quat a, Quat b, float t)
        {
            float cos = Dot(a, b);
            if (cos < 0f)
            {
                b = new Quat(-b.x, -b.y, -b.z, -b.w);
                cos = -cos;
            }
            float k0, k1;
            if (cos > 0.9995f)
            {
                k0 = 1f - t;
                k1 = t;
            }
            else
            {
                float th = (float)System.Math.Acos(cos);
                float sin = (float)System.Math.Sin(th);
                k0 = (float)System.Math.Sin((1f - t) * th) / sin;
                k1 = (float)System.Math.Sin(t * th) / sin;
            }
            return Normalize(new Quat(a.x * k0 + b.x * k1, a.y * k0 + b.y * k1, a.z * k0 + b.z * k1, a.w * k0 + b.w * k1));
        }

        public static Quat RotateTowards(Quat from, Quat to, float maxDegreesDelta)
        {
            float angle = Angle(from, to);
            if (angle == 0.0f)
            {
                return to;
            }
            return SlerpUnclamped(from, to, System.Math.Min(1.0f, maxDegreesDelta / angle));
        }

        public bool Equals(Quat other) => x == other.x && y == other.y && z == other.z && w == other.w;
        public override bool Equals(object other) => other is Quat q && Equals(q);
        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2) ^ (w.GetHashCode() >> 1);

        /// <summary>Unity と同じ書き方「(x, y, z, w)」。既定は F5</summary>
        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);

        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format))
            {
                format = "F5";
            }
            if (formatProvider == null)
            {
                formatProvider = CultureInfo.InvariantCulture.NumberFormat;
            }
            return string.Format("({0}, {1}, {2}, {3})", x.ToString(format, formatProvider), y.ToString(format, formatProvider), z.ToString(format, formatProvider), w.ToString(format, formatProvider));
        }
    }
}
