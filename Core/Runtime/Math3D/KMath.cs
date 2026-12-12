using System;

namespace Kmx.Core.Math3D
{
    /// <summary>
    /// UnityEngine.Mathf と同じ名前・同じ意味の計算（float）。移すファイルの頭に「using Mathf = Kmx.Core.Math3D.KMath;」と書けば、本文はそのまま使える
    /// </summary>
    public static class KMath
    {
        public const float PI = (float)System.Math.PI;
        public const float Infinity = float.PositiveInfinity;
        public const float NegativeInfinity = float.NegativeInfinity;
        public const float Deg2Rad = PI * 2f / 360f;
        public const float Rad2Deg = 1f / Deg2Rad;

        /// <summary>Unity の Mathf.Epsilon と同じ（float の最小の正の数）</summary>
        public static readonly float Epsilon = float.Epsilon;

        public static float Sin(float f) => (float)System.Math.Sin(f);
        public static float Cos(float f) => (float)System.Math.Cos(f);
        public static float Tan(float f) => (float)System.Math.Tan(f);
        public static float Asin(float f) => (float)System.Math.Asin(f);
        public static float Acos(float f) => (float)System.Math.Acos(f);
        public static float Atan(float f) => (float)System.Math.Atan(f);
        public static float Atan2(float y, float x) => (float)System.Math.Atan2(y, x);
        public static float Sqrt(float f) => (float)System.Math.Sqrt(f);
        public static float Abs(float f) => System.Math.Abs(f);
        public static int Abs(int value) => System.Math.Abs(value);
        public static float Pow(float f, float p) => (float)System.Math.Pow(f, p);
        public static float Exp(float power) => (float)System.Math.Exp(power);
        public static float Log(float f) => (float)System.Math.Log(f);
        public static float Log10(float f) => (float)System.Math.Log10(f);

        public static float Min(float a, float b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static int Min(int a, int b) => a < b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;

        public static float Min(params float[] values)
        {
            if (values.Length == 0) return 0f;
            float m = values[0];
            for (int i = 1; i < values.Length; i++) if (values[i] < m) m = values[i];
            return m;
        }

        public static float Max(params float[] values)
        {
            if (values.Length == 0) return 0f;
            float m = values[0];
            for (int i = 1; i < values.Length; i++) if (values[i] > m) m = values[i];
            return m;
        }

        public static float Ceil(float f) => (float)System.Math.Ceiling(f);
        public static float Floor(float f) => (float)System.Math.Floor(f);
        /// <summary>Unity と同じく、ちょうど .5 は偶数へ（System.Math.Round の既定）</summary>
        public static float Round(float f) => (float)System.Math.Round(f);
        public static int CeilToInt(float f) => (int)System.Math.Ceiling(f);
        public static int FloorToInt(float f) => (int)System.Math.Floor(f);
        public static int RoundToInt(float f) => (int)System.Math.Round(f);

        /// <summary>0 以上なら 1、負なら −1（Unity と同じく 0 は 1）</summary>
        public static float Sign(float f) => f >= 0f ? 1f : -1f;

        public static float Clamp(float value, float min, float max)
        {
            if (value < min) value = min;
            else if (value > max) value = max;
            return value;
        }

        public static int Clamp(int value, int min, int max)
        {
            if (value < min) value = min;
            else if (value > max) value = max;
            return value;
        }

        public static float Clamp01(float value)
        {
            if (value < 0f) return 0f;
            if (value > 1f) return 1f;
            return value;
        }

        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;

        public static float LerpAngle(float a, float b, float t)
        {
            float delta = Repeat(b - a, 360);
            if (delta > 180) delta -= 360;
            return a + delta * Clamp01(t);
        }

        public static float InverseLerp(float a, float b, float value) => a != b ? Clamp01((value - a) / (b - a)) : 0f;

        public static float MoveTowards(float current, float target, float maxDelta)
        {
            if (Abs(target - current) <= maxDelta) return target;
            return current + Sign(target - current) * maxDelta;
        }

        public static float MoveTowardsAngle(float current, float target, float maxDelta)
        {
            float deltaAngle = DeltaAngle(current, target);
            if (-maxDelta < deltaAngle && deltaAngle < maxDelta) return target;
            target = current + deltaAngle;
            return MoveTowards(current, target, maxDelta);
        }

        /// <summary>Unity と同じ「ほぼ等しい」</summary>
        public static bool Approximately(float a, float b) =>
            Abs(b - a) < Max(0.000001f * Max(Abs(a), Abs(b)), Epsilon * 8);

        /// <summary>t を 0〜length に回す</summary>
        public static float Repeat(float t, float length) => Clamp(t - Floor(t / length) * length, 0.0f, length);

        public static float PingPong(float t, float length)
        {
            t = Repeat(t, length * 2f);
            return length - Abs(t - length);
        }

        /// <summary>current から target への最短の角度の差（度・−180〜180）</summary>
        public static float DeltaAngle(float current, float target)
        {
            float delta = Repeat(target - current, 360.0f);
            if (delta > 180.0f) delta -= 360.0f;
            return delta;
        }

        public static bool IsPowerOfTwo(int value) => (value & (value - 1)) == 0;
    }
}
