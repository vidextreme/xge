// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgStats.h: streaming statistics for profiling and frame
// timing. RunningStats is 40 bytes and matches C++. Pure C#.

namespace xg.math
{
    // Welford's online mean/variance with min/max; Merge combines partial results
    [StructLayout(LayoutKind.Sequential)]
    public struct RunningStats
    {
        public long count;
        public double mean;
        public double m2;
        public double min;
        public double max;

        public void Add(double x)
        {
            ++count;
            double delta = x - mean;
            mean += delta / count;
            m2 += delta * (x - mean);
            if (count == 1)
            {
                min = x;
                max = x;
            }
            else
            {
                min = x < min ? x : min;
                max = x > max ? x : max;
            }
        }

        public void Merge(in RunningStats o)
        {
            if (o.count == 0)
                return;
            if (count == 0)
            {
                this = o;
                return;
            }
            long n = count + o.count;
            double delta = o.mean - mean;
            mean += delta * o.count / n;
            m2 += o.m2 + delta * delta * count * o.count / n;
            min = o.min < min ? o.min : min;
            max = o.max > max ? o.max : max;
            count = n;
        }

        public readonly double Variance => count > 1 ? m2 / count : 0.0;
        public readonly double SampleVariance => count > 1 ? m2 / (count - 1) : 0.0;
        public readonly double StdDev => Math.Sqrt(Variance);
        public void Reset() => this = default;

        public override readonly string ToString() => $"RunningStats(n {count}, mean {mean:G6}, sd {StdDev:G6}, min {min:G6}, max {max:G6})";
    }

    // Compensated summation (Neumaier variant of Kahan)
    public struct KahanSum
    {
        public double sum;
        public double compensation;

        public void Add(double x)
        {
            double t = sum + x;
            if (Math.Abs(sum) >= Math.Abs(x))
                compensation += (sum - t) + x;
            else
                compensation += (x - t) + sum;
            sum = t;
        }

        public readonly double Value => sum + compensation;
        public void Reset() => this = default;
    }

    // Average of the last N samples (ring buffer)
    public sealed class MovingAverage
    {
        private readonly float[] _values;
        private int _next;
        private double _sum;

        public MovingAverage(int capacity)
        {
            if (capacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(capacity), "MovingAverage needs at least one slot");
            _values = new float[capacity];
        }

        public int Capacity => _values.Length;
        public int Count { get; private set; }
        public float Average => Count > 0 ? (float)(_sum / Count) : 0f;

        public void Add(float x)
        {
            if (Count == _values.Length)
                _sum -= _values[_next];
            else
                ++Count;
            _values[_next] = x;
            _sum += x;
            _next = (_next + 1) % _values.Length;
        }

        public void Reset()
        {
            Array.Clear(_values);
            _next = 0;
            Count = 0;
            _sum = 0.0;
        }
    }

    public static class Statistics
    {
        // p in [0, 1], linear interpolation between closest ranks. Reorders data.
        public static float Percentile(Span<float> data, float p)
        {
            int count = data.Length;
            if (count == 0)
                return 0f;
            float rank = MathX.Clamp01(p) * (count - 1);
            int lo = (int)MathF.Floor(rank);
            float frac = rank - lo;
            float a = SelectKth(data, lo);
            if (frac <= 0f || lo + 1 >= count)
                return a;
            float b = data[lo + 1];
            for (int i = lo + 2; i < count; ++i)
                b = MathF.Min(b, data[i]);
            return a + (b - a) * frac;
        }

        public static float Median(Span<float> data) => Percentile(data, 0.5f);

        // Rearranges data so data[k] is the k-th smallest (quickselect, median of three)
        public static float SelectKth(Span<float> data, int k)
        {
            int lo = 0, hi = data.Length - 1;
            while (hi > lo)
            {
                int mid = lo + (hi - lo) / 2;
                if (data[mid] < data[lo]) (data[mid], data[lo]) = (data[lo], data[mid]);
                if (data[hi] < data[lo]) (data[hi], data[lo]) = (data[lo], data[hi]);
                if (data[hi] < data[mid]) (data[hi], data[mid]) = (data[mid], data[hi]);
                float pivot = data[mid];
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (data[i] < pivot) ++i;
                    while (pivot < data[j]) --j;
                    if (i <= j)
                    {
                        (data[i], data[j]) = (data[j], data[i]);
                        ++i;
                        --j;
                    }
                }
                if (k <= j)
                    hi = j;
                else if (k >= i)
                    lo = i;
                else
                    break;
            }
            return data[k];
        }
    }
}
