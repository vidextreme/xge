// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgStats.h - Small statistics helpers (profiling, frame timing, telemetry, balancing)
// RunningStats (Welford), KahanSum, MovingAverage and in-place percentiles. No allocation.

#include <cstdint>
#include "xgMathCommon.h"

namespace xg
{
    // Streaming mean, variance, min and max (Welford's algorithm, numerically stable)
    struct RunningStats
    {
        int64_t count = 0;
        double mean = 0.0;
        double m2 = 0.0;
        double min = 0.0;
        double max = 0.0;

        void Add(double x) noexcept
        {
            ++count;
            double delta = x - mean;
            mean += delta / static_cast<double>(count);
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

        // Combines another set of samples (parallel reduction)
        void Merge(const RunningStats& o) noexcept
        {
            if (o.count == 0)
                return;
            if (count == 0)
            {
                *this = o;
                return;
            }
            int64_t n = count + o.count;
            double delta = o.mean - mean;
            mean += delta * static_cast<double>(o.count) / static_cast<double>(n);
            m2 += o.m2 + delta * delta * static_cast<double>(count) * static_cast<double>(o.count) / static_cast<double>(n);
            min = o.min < min ? o.min : min;
            max = o.max > max ? o.max : max;
            count = n;
        }

        double Variance() const noexcept { return count > 1 ? m2 / static_cast<double>(count) : 0.0; }
        double SampleVariance() const noexcept { return count > 1 ? m2 / static_cast<double>(count - 1) : 0.0; }
        double StdDev() const noexcept { return sqrt(Variance()); }
        void Reset() noexcept { *this = RunningStats(); }
    };

    static_assert(std::is_trivially_copyable_v<RunningStats> && sizeof(RunningStats) == 40, "RunningStats layout");

    // Compensated summation (Neumaier variant of Kahan): accurate sums of many small values
    struct KahanSum
    {
        double sum = 0.0;
        double compensation = 0.0;

        void Add(double x) noexcept
        {
            double t = sum + x;
            if (fabs(sum) >= fabs(x))
                compensation += (sum - t) + x;
            else
                compensation += (x - t) + sum;
            sum = t;
        }

        double Value() const noexcept { return sum + compensation; }
        void Reset() noexcept { sum = 0.0; compensation = 0.0; }
    };

    // Average of the last N samples (ring buffer)
    template<int N>
    struct MovingAverage
    {
        static_assert(N > 0, "MovingAverage needs at least one slot");

        float values[N] = {};
        int next = 0;
        int count = 0;
        double sum = 0.0;

        void Add(float x) noexcept
        {
            if (count == N)
                sum -= values[next];
            else
                ++count;
            values[next] = x;
            sum += x;
            next = (next + 1) % N;
        }

        float Average() const noexcept { return count > 0 ? static_cast<float>(sum / count) : 0.0f; }
        int Count() const noexcept { return count; }
        void Reset() noexcept { *this = MovingAverage(); }
    };

    namespace detail
    {
        // Rearranges data so data[k] is the k-th smallest (quickselect, median of three)
        inline float SelectKth(float* data, int count, int k) noexcept
        {
            int lo = 0, hi = count - 1;
            while (hi > lo)
            {
                int mid = lo + (hi - lo) / 2;
                if (data[mid] < data[lo]) Swap(data[mid], data[lo]);
                if (data[hi] < data[lo]) Swap(data[hi], data[lo]);
                if (data[hi] < data[mid]) Swap(data[hi], data[mid]);
                float pivot = data[mid];
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (data[i] < pivot) ++i;
                    while (pivot < data[j]) --j;
                    if (i <= j)
                    {
                        Swap(data[i], data[j]);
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

    // p in [0, 1], linear interpolation between closest ranks. Reorders data.
    inline float Percentile(float* data, int count, float p) noexcept
    {
        if (count <= 0)
            return 0.0f;
        float rank = Clamp(p, 0.0f, 1.0f) * static_cast<float>(count - 1);
        int lo = static_cast<int>(floorf(rank));
        float frac = rank - static_cast<float>(lo);
        float a = detail::SelectKth(data, count, lo);
        if (frac <= 0.0f || lo + 1 >= count)
            return a;
        float b = data[lo + 1];
        for (int i = lo + 2; i < count; ++i)
            b = Min(b, data[i]);
        return a + (b - a) * frac;
    }

    inline float Median(float* data, int count) noexcept { return Percentile(data, count, 0.5f); }
} // namespace xg
