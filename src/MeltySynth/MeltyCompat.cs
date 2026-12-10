using System;

namespace MeltySynth
{
    internal static class MeltyMathF
    {
        public const float PI = (float)Math.PI;
        public static float Abs(float x) { return Math.Abs(x); }
        public static float Acos(float x) { return (float)Math.Acos(x); }
        public static float Asin(float x) { return (float)Math.Asin(x); }
        public static float Atan(float x) { return (float)Math.Atan(x); }
        public static float Atan2(float y, float x) { return (float)Math.Atan2(y, x); }
        public static float Ceiling(float x) { return (float)Math.Ceiling(x); }
        public static float Cos(float x) { return (float)Math.Cos(x); }
        public static float Exp(float x) { return (float)Math.Exp(x); }
        public static float Floor(float x) { return (float)Math.Floor(x); }
        public static float Log(float x) { return (float)Math.Log(x); }
        public static float Log10(float x) { return (float)Math.Log10(x); }
        public static float Max(float a, float b) { return Math.Max(a, b); }
        public static float Min(float a, float b) { return Math.Min(a, b); }
        public static float Pow(float x, float y) { return (float)Math.Pow(x, y); }
        public static float Round(float x) { return (float)Math.Round(x); }
        public static float Sin(float x) { return (float)Math.Sin(x); }
        public static float Sqrt(float x) { return (float)Math.Sqrt(x); }
        public static float Tan(float x) { return (float)Math.Tan(x); }
        public static float Tanh(float x) { return (float)Math.Tanh(x); }
    }

    internal static class MeltyCompat
    {
        private static class EmptyArray<T>
        {
            public static readonly T[] Value = new T[0];
        }
        public static T[] Empty<T>() { return EmptyArray<T>.Value; }
        public static float Clamp(float v, float min, float max) { return v < min ? min : (v > max ? max : v); }
        public static double Clamp(double v, double min, double max) { return v < min ? min : (v > max ? max : v); }
        public static int Clamp(int v, int min, int max) { return v < min ? min : (v > max ? max : v); }
        public static void MeltyClear(this float[] a) { Array.Clear(a, 0, a.Length); }
        public static void MeltyClear(this short[] a) { Array.Clear(a, 0, a.Length); }
        public static T[] MeltySlice<T>(this T[] a, int start, int length)
        {
            var r = new T[length];
            Array.Copy(a, start, r, 0, length);
            return r;
        }
        public static T[] MeltySlice<T>(this T[] a, int start)
        {
            return MeltySlice(a, start, a.Length - start);
        }
    }
}
