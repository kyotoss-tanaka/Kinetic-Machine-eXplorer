using System;
using System.Globalization;

namespace Kmx.Core.Math3D
{
    /// <summary>
    /// 3 次元のベクトル（UnityEngine.Vector3 と同じ名前・同じ意味・同じ計算。float・左手系のまま）。
    /// Unity と Godot の両方で同じ結果を出すための Core の型。エンジンの型との行き来はエンジン側（ToCore／ToUnity・ToGodot）でする。
    /// 移すファイルの頭に「using Vector3 = Kmx.Core.Math3D.Vec3;」と書けば、本文はほとんどそのまま使える
    /// </summary>
    [Serializable]
    public struct Vec3 : IEquatable<Vec3>, IFormattable
    {
        public const float kEpsilon = 0.00001f;
        public const float kEpsilonNormalSqrt = 1e-15f;

        public float x;
        public float y;
        public float z;

        public Vec3(float x, float y, float z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public Vec3(float x, float y)
        {
            this.x = x;
            this.y = y;
            z = 0f;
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
                    default: throw new IndexOutOfRangeException("Invalid Vec3 index!");
                }
            }
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    case 2: z = value; break;
                    default: throw new IndexOutOfRangeException("Invalid Vec3 index!");
                }
            }
        }

        public static Vec3 zero => new Vec3(0f, 0f, 0f);
        public static Vec3 one => new Vec3(1f, 1f, 1f);
        public static Vec3 up => new Vec3(0f, 1f, 0f);
        public static Vec3 down => new Vec3(0f, -1f, 0f);
        public static Vec3 left => new Vec3(-1f, 0f, 0f);
        public static Vec3 right => new Vec3(1f, 0f, 0f);
        public static Vec3 forward => new Vec3(0f, 0f, 1f);
        public static Vec3 back => new Vec3(0f, 0f, -1f);
        public static Vec3 positiveInfinity => new Vec3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        public static Vec3 negativeInfinity => new Vec3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

        public float magnitude => (float)System.Math.Sqrt(x * x + y * y + z * z);
        public float sqrMagnitude => x * x + y * y + z * z;

        /// <summary>長さ 1 にした物（長さが kEpsilon 以下なら zero。Unity と同じ）</summary>
        public Vec3 normalized => Normalize(this);

        public void Normalize()
        {
            this = Normalize(this);
        }

        public void Set(float newX, float newY, float newZ)
        {
            x = newX;
            y = newY;
            z = newZ;
        }

        public static Vec3 Normalize(Vec3 value)
        {
            float mag = Magnitude(value);
            return mag > kEpsilon ? value / mag : zero;
        }

        public static float Magnitude(Vec3 v) => (float)System.Math.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
        public static float SqrMagnitude(Vec3 v) => v.x * v.x + v.y * v.y + v.z * v.z;

        public static float Dot(Vec3 a, Vec3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

        public static Vec3 Cross(Vec3 a, Vec3 b) =>
            new Vec3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);

        public static Vec3 Scale(Vec3 a, Vec3 b) => new Vec3(a.x * b.x, a.y * b.y, a.z * b.z);

        public void Scale(Vec3 scale)
        {
            x *= scale.x;
            y *= scale.y;
            z *= scale.z;
        }

        public static float Distance(Vec3 a, Vec3 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
            return (float)System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>
        /// 2 つの向きの間の角度（度・0〜180）。atan2(|a×b|, a·b) で、途中は倍精度。
        /// Unity の Vector3.Angle（acos）と違い、0° と 180° の近くでも細かく出る（acos は 0° の近くで float の刻みが 0.02° ほどになる）。
        /// 途中を倍精度にするので、Unity（Mono）と .NET で同じ値になる
        /// </summary>
        public static float Angle(Vec3 from, Vec3 to)
        {
            float denominator = (float)System.Math.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
            if (denominator < kEpsilonNormalSqrt)
            {
                return 0f;
            }
            Cross64(from, to, out double cx, out double cy, out double cz);
            double dot = (double)from.x * to.x + (double)from.y * to.y + (double)from.z * to.z;
            return (float)(System.Math.Atan2(System.Math.Sqrt(cx * cx + cy * cy + cz * cz), dot) * (180.0 / System.Math.PI));
        }

        /// <summary>軸 axis のまわりの符号付きの角度（度・−180〜180。符号は axis・(from×to)。Unity と同じく 0 は＋）</summary>
        public static float SignedAngle(Vec3 from, Vec3 to, Vec3 axis)
        {
            float unsignedAngle = Angle(from, to);
            Cross64(from, to, out double cx, out double cy, out double cz);
            double s = axis.x * cx + axis.y * cy + axis.z * cz;
            return s >= 0 ? unsignedAngle : -unsignedAngle;
        }

        /// <summary>外積（倍精度）</summary>
        static void Cross64(Vec3 a, Vec3 b, out double x, out double y, out double z)
        {
            x = (double)a.y * b.z - (double)a.z * b.y;
            y = (double)a.z * b.x - (double)a.x * b.z;
            z = (double)a.x * b.y - (double)a.y * b.x;
        }

        public static Vec3 Project(Vec3 vector, Vec3 onNormal)
        {
            float sqrMag = Dot(onNormal, onNormal);
            if (sqrMag < KMath.Epsilon)
            {
                return zero;
            }
            float dot = Dot(vector, onNormal);
            return new Vec3(onNormal.x * dot / sqrMag, onNormal.y * dot / sqrMag, onNormal.z * dot / sqrMag);
        }

        public static Vec3 ProjectOnPlane(Vec3 vector, Vec3 planeNormal)
        {
            float sqrMag = Dot(planeNormal, planeNormal);
            if (sqrMag < KMath.Epsilon)
            {
                return vector;
            }
            float dot = Dot(vector, planeNormal);
            return new Vec3(vector.x - planeNormal.x * dot / sqrMag, vector.y - planeNormal.y * dot / sqrMag, vector.z - planeNormal.z * dot / sqrMag);
        }

        public static Vec3 Reflect(Vec3 inDirection, Vec3 inNormal)
        {
            float factor = -2f * Dot(inNormal, inDirection);
            return new Vec3(factor * inNormal.x + inDirection.x, factor * inNormal.y + inDirection.y, factor * inNormal.z + inDirection.z);
        }

        public static Vec3 Lerp(Vec3 a, Vec3 b, float t)
        {
            t = KMath.Clamp01(t);
            return new Vec3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        }

        public static Vec3 LerpUnclamped(Vec3 a, Vec3 b, float t) =>
            new Vec3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);

        public static Vec3 MoveTowards(Vec3 current, Vec3 target, float maxDistanceDelta)
        {
            float toX = target.x - current.x, toY = target.y - current.y, toZ = target.z - current.z;
            float sqdist = toX * toX + toY * toY + toZ * toZ;
            if (sqdist == 0 || (maxDistanceDelta >= 0 && sqdist <= maxDistanceDelta * maxDistanceDelta))
            {
                return target;
            }
            float dist = (float)System.Math.Sqrt(sqdist);
            return new Vec3(current.x + toX / dist * maxDistanceDelta, current.y + toY / dist * maxDistanceDelta, current.z + toZ / dist * maxDistanceDelta);
        }

        public static Vec3 ClampMagnitude(Vec3 vector, float maxLength)
        {
            float sqrmag = vector.sqrMagnitude;
            if (sqrmag > maxLength * maxLength)
            {
                float mag = (float)System.Math.Sqrt(sqrmag);
                return new Vec3(vector.x / mag * maxLength, vector.y / mag * maxLength, vector.z / mag * maxLength);
            }
            return vector;
        }

        public static Vec3 Min(Vec3 a, Vec3 b) => new Vec3(System.Math.Min(a.x, b.x), System.Math.Min(a.y, b.y), System.Math.Min(a.z, b.z));
        public static Vec3 Max(Vec3 a, Vec3 b) => new Vec3(System.Math.Max(a.x, b.x), System.Math.Max(a.y, b.y), System.Math.Max(a.z, b.z));

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vec3 operator -(Vec3 a) => new Vec3(-a.x, -a.y, -a.z);
        public static Vec3 operator *(Vec3 a, float d) => new Vec3(a.x * d, a.y * d, a.z * d);
        public static Vec3 operator *(float d, Vec3 a) => new Vec3(a.x * d, a.y * d, a.z * d);
        public static Vec3 operator /(Vec3 a, float d) => new Vec3(a.x / d, a.y / d, a.z / d);

        /// <summary>Unity と同じく、差の長さの 2 乗が 1e-10 未満なら等しい</summary>
        public static bool operator ==(Vec3 lhs, Vec3 rhs)
        {
            float dx = lhs.x - rhs.x, dy = lhs.y - rhs.y, dz = lhs.z - rhs.z;
            return dx * dx + dy * dy + dz * dz < kEpsilon * kEpsilon;
        }

        public static bool operator !=(Vec3 lhs, Vec3 rhs) => !(lhs == rhs);

        public bool Equals(Vec3 other) => x == other.x && y == other.y && z == other.z;
        public override bool Equals(object other) => other is Vec3 v && Equals(v);
        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2);

        /// <summary>Unity と同じ書き方「(x, y, z)」。既定は F2</summary>
        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);

        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format))
            {
                format = "F2";
            }
            if (formatProvider == null)
            {
                formatProvider = CultureInfo.InvariantCulture.NumberFormat;
            }
            return string.Format("({0}, {1}, {2})", x.ToString(format, formatProvider), y.ToString(format, formatProvider), z.ToString(format, formatProvider));
        }
    }
}
