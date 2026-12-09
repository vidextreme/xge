// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

// Managed mirror of xgBase/math/xgCurves.h: Bezier, Hermite, Catmull-Rom and B-spline segments
// for float, Vector2, Vector3 and Vector4, arc-length tables and keyed float curves. Pure C#;
// XG_CurveEvaluate is kept for the verify suite.

namespace xg.math
{
    public static class Curves
    {
        public static T BezierQuadratic<T>(T p0, T p1, T p2, float t) where T : IAdditionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            float u = 1f - t;
            return p0 * (u * u) + p1 * (2f * u * t) + p2 * (t * t);
        }

        public static T BezierQuadraticTangent<T>(T p0, T p1, T p2, float t)
            where T : IAdditionOperators<T, T, T>, ISubtractionOperators<T, T, T>, IMultiplyOperators<T, float, T>
            => (p1 - p0) * (2f * (1f - t)) + (p2 - p1) * (2f * t);

        public static T BezierCubic<T>(T p0, T p1, T p2, T p3, float t) where T : IAdditionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            float u = 1f - t;
            return p0 * (u * u * u) + p1 * (3f * u * u * t) + p2 * (3f * u * t * t) + p3 * (t * t * t);
        }

        // First derivative (not normalized)
        public static T BezierCubicTangent<T>(T p0, T p1, T p2, T p3, float t)
            where T : IAdditionOperators<T, T, T>, ISubtractionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            float u = 1f - t;
            return (p1 - p0) * (3f * u * u) + (p2 - p1) * (6f * u * t) + (p3 - p2) * (3f * t * t);
        }

        // Splits a cubic Bezier at t into two cubics (de Casteljau); p, left and right hold 4 points
        public static void BezierCubicSplit<T>(ReadOnlySpan<T> p, float t, Span<T> left, Span<T> right)
            where T : IAdditionOperators<T, T, T>, ISubtractionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            T p01 = p[0] + (p[1] - p[0]) * t;
            T p12 = p[1] + (p[2] - p[1]) * t;
            T p23 = p[2] + (p[3] - p[2]) * t;
            T p012 = p01 + (p12 - p01) * t;
            T p123 = p12 + (p23 - p12) * t;
            T mid = p012 + (p123 - p012) * t;
            T p0 = p[0], p3 = p[3];
            left[0] = p0; left[1] = p01; left[2] = p012; left[3] = mid;
            right[0] = mid; right[1] = p123; right[2] = p23; right[3] = p3;
        }

        // Cubic Hermite from p0 (tangent m0) to p1 (tangent m1)
        public static T Hermite<T>(T p0, T m0, T p1, T m1, float t) where T : IAdditionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            float t2 = t * t, t3 = t2 * t;
            return p0 * (2f * t3 - 3f * t2 + 1f) + m0 * (t3 - 2f * t2 + t) + p1 * (-2f * t3 + 3f * t2) + m1 * (t3 - t2);
        }

        public static T HermiteTangent<T>(T p0, T m0, T p1, T m1, float t) where T : IAdditionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            float t2 = t * t;
            return p0 * (6f * t2 - 6f * t) + m0 * (3f * t2 - 4f * t + 1f) + p1 * (-6f * t2 + 6f * t) + m1 * (3f * t2 - 2f * t);
        }

        // Uniform Catmull-Rom segment between p1 and p2
        public static T CatmullRom<T>(T p0, T p1, T p2, T p3, float t)
            where T : IAdditionOperators<T, T, T>, ISubtractionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            float t2 = t * t, t3 = t2 * t;
            return (p1 * 2f + (p2 - p0) * t + (p0 * 2f - p1 * 5f + p2 * 4f - p3) * t2 + (p1 * 3f - p0 - p2 * 3f + p3) * t3) * 0.5f;
        }

        public static T CatmullRomTangent<T>(T p0, T p1, T p2, T p3, float t)
            where T : IAdditionOperators<T, T, T>, ISubtractionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            float t2 = t * t;
            return ((p2 - p0) + (p0 * 2f - p1 * 5f + p2 * 4f - p3) * (2f * t) + (p1 * 3f - p0 - p2 * 3f + p3) * (3f * t2)) * 0.5f;
        }

        // Non-uniform Catmull-Rom (alpha 0 = uniform, 0.5 = centripetal, 1 = chordal)
        public static Vector2 CatmullRomCentripetal(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t, float alpha = 0.5f)
            => CentripetalCore(p0, p1, p2, p3, t,
                (p1 - p0).LengthSquared(), (p2 - p1).LengthSquared(), (p3 - p2).LengthSquared(), alpha);

        public static Vector3 CatmullRomCentripetal(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t, float alpha = 0.5f)
            => CentripetalCore(p0, p1, p2, p3, t,
                (p1 - p0).LengthSquared(), (p2 - p1).LengthSquared(), (p3 - p2).LengthSquared(), alpha);

        private static T CentripetalCore<T>(T p0, T p1, T p2, T p3, float t, float sq01, float sq12, float sq23, float alpha)
            where T : IAdditionOperators<T, T, T>, ISubtractionOperators<T, T, T>, IMultiplyOperators<T, float, T>, IDivisionOperators<T, float, T>
        {
            float d01 = MathF.Pow(sq01, alpha * 0.5f);
            float d12 = MathF.Pow(sq12, alpha * 0.5f);
            float d23 = MathF.Pow(sq23, alpha * 0.5f);
            if (d12 < 1e-6f)
                return p1 + (p2 - p1) * t;
            if (d01 < 1e-6f) d01 = d12;
            if (d23 < 1e-6f) d23 = d12;
            T m1 = ((p1 - p0) / d01 - (p2 - p0) / (d01 + d12)) * d12 + (p2 - p1);
            T m2 = ((p3 - p2) / d23 - (p3 - p1) / (d12 + d23)) * d12 + (p2 - p1);
            return Hermite(p1, m1, p2, m2, t);
        }

        // Uniform cubic B-spline segment (C2, does not pass through the control points)
        public static T BSpline<T>(T p0, T p1, T p2, T p3, float t) where T : IAdditionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            float t2 = t * t, t3 = t2 * t;
            float b0 = (1f - 3f * t + 3f * t2 - t3) / 6f;
            float b1 = (4f - 6f * t2 + 3f * t3) / 6f;
            float b2 = (1f + 3f * t + 3f * t2 - 3f * t3) / 6f;
            float b3 = t3 / 6f;
            return p0 * b0 + p1 * b1 + p2 * b2 + p3 * b3;
        }

        // Catmull-Rom spline through points at u in [0, 1] (endpoints duplicated)
        public static T CatmullRomSpline<T>(ReadOnlySpan<T> points, float u)
            where T : IAdditionOperators<T, T, T>, ISubtractionOperators<T, T, T>, IMultiplyOperators<T, float, T>
        {
            int count = points.Length;
            if (count == 0)
                return default!;
            if (count == 1)
                return points[0];
            float f = MathX.Clamp01(u) * (count - 1);
            int i = Math.Min((int)f, count - 2);
            float t = f - i;
            return CatmullRom(points[Math.Max(i - 1, 0)], points[i], points[i + 1], points[Math.Min(i + 2, count - 1)], t);
        }

        // ------------------------------------------------------------
        // Keyed float curves
        // ------------------------------------------------------------

        // Evaluates keys (sorted by time) at time
        public static float Evaluate(ReadOnlySpan<CurveKey> keys, float time,
            CurveWrapMode preWrap = CurveWrapMode.Clamp, CurveWrapMode postWrap = CurveWrapMode.Clamp)
        {
            int count = keys.Length;
            if (count == 0)
                return 0f;
            if (count == 1)
                return keys[0].value;
            CurveKey first = keys[0], last = keys[count - 1];
            if (time < first.time)
            {
                if (preWrap == CurveWrapMode.Linear)
                    return first.value + first.inTangent * (time - first.time);
                time = WrapTime(time, first.time, last.time, preWrap);
            }
            else if (time > last.time)
            {
                if (postWrap == CurveWrapMode.Linear)
                    return last.value + last.outTangent * (time - last.time);
                time = WrapTime(time, first.time, last.time, postWrap);
            }
            int lo = 0, hi = count - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (keys[mid].time <= time)
                    lo = mid;
                else
                    hi = mid;
            }
            CurveKey a = keys[lo], b = keys[hi];
            float dt = b.time - a.time;
            if (dt <= 0f)
                return b.value;
            return Hermite(a.value, a.outTangent * dt, b.value, b.inTangent * dt, (time - a.time) / dt);
        }

        private static float WrapTime(float time, float start, float end, CurveWrapMode mode)
        {
            float length = end - start;
            if (length <= 0f)
                return start;
            return mode switch
            {
                CurveWrapMode.Loop => start + MathX.Repeat(time - start, length),
                CurveWrapMode.PingPong => start + MathX.PingPong(time - start, length),
                _ => MathX.Clamp(time, start, end),
            };
        }

        // Smooth (Catmull-Rom style) slope through each key's neighbours
        public static void SmoothTangents(Span<CurveKey> keys)
        {
            int count = keys.Length;
            Span<float> slopes = count <= 256 ? stackalloc float[count] : new float[count];
            for (int i = 0; i < count; ++i)
            {
                int a = Math.Max(i - 1, 0), b = Math.Min(i + 1, count - 1);
                float dt = keys[b].time - keys[a].time;
                slopes[i] = dt > 0f ? (keys[b].value - keys[a].value) / dt : 0f;
            }
            for (int i = 0; i < count; ++i)
            {
                keys[i].inTangent = slopes[i];
                keys[i].outTangent = slopes[i];
            }
        }

        // Straight-line tangents (piecewise linear curve)
        public static void LinearTangents(Span<CurveKey> keys)
        {
            int count = keys.Length;
            for (int i = 0; i < count; ++i)
            {
                if (i > 0)
                {
                    float dt = keys[i].time - keys[i - 1].time;
                    keys[i].inTangent = dt > 0f ? (keys[i].value - keys[i - 1].value) / dt : 0f;
                }
                if (i + 1 < count)
                {
                    float dt = keys[i + 1].time - keys[i].time;
                    keys[i].outTangent = dt > 0f ? (keys[i + 1].value - keys[i].value) / dt : 0f;
                }
            }
            if (count > 1)
            {
                keys[0].inTangent = keys[0].outTangent;
                keys[count - 1].outTangent = keys[count - 1].inTangent;
            }
        }
    }

    // One key; tangents are slopes (value per unit time). 16 bytes, matches C++ CurveKey.
    [StructLayout(LayoutKind.Sequential)]
    public struct CurveKey
    {
        public float time;
        public float value;
        public float inTangent;
        public float outTangent;

        public CurveKey(float time, float value, float inTangent = 0f, float outTangent = 0f)
        {
            this.time = time;
            this.value = value;
            this.inTangent = inTangent;
            this.outTangent = outTangent;
        }

        public override readonly string ToString() => $"CurveKey(t {time}, v {value}, in {inTangent}, out {outTangent})";
    }

    // Keyed float curve (tweens, VFX parameters, falloffs); keys stay sorted by time. Inspector-editable and saved in
    // scenes as { "preWrap", "postWrap", "keys": [[time, value, inTangent, outTangent], ...] }.
    public sealed class FloatCurve : ISerializedValue
    {
        private readonly List<CurveKey> _keys = new();

        public CurveWrapMode preWrap = CurveWrapMode.Clamp;
        public CurveWrapMode postWrap = CurveWrapMode.Clamp;

        public FloatCurve() { }

        public FloatCurve(params ReadOnlySpan<CurveKey> keys)
        {
            foreach (CurveKey k in keys)
                AddKey(k);
        }

        public int Count => _keys.Count;
        public CurveKey this[int index] => _keys[index];
        public ReadOnlySpan<CurveKey> Keys => CollectionsMarshal.AsSpan(_keys);

        public float StartTime => _keys.Count > 0 ? _keys[0].time : 0f;
        public float EndTime => _keys.Count > 0 ? _keys[^1].time : 0f;

        public float Evaluate(float time) => Curves.Evaluate(CollectionsMarshal.AsSpan(_keys), time, preWrap, postWrap);

        // Inserts in time order (after any key at the same time); returns the index
        public int AddKey(CurveKey key)
        {
            int i = _keys.Count;
            while (i > 0 && _keys[i - 1].time > key.time)
                --i;
            _keys.Insert(i, key);
            return i;
        }

        public int AddKey(float time, float value) => AddKey(new CurveKey(time, value));

        // Replaces a key and keeps the order; returns its new index
        public int MoveKey(int index, CurveKey key)
        {
            _keys.RemoveAt(index);
            return AddKey(key);
        }

        public void RemoveKey(int index) => _keys.RemoveAt(index);
        public void Clear() => _keys.Clear();

        public void SmoothTangents() => Curves.SmoothTangents(CollectionsMarshal.AsSpan(_keys));
        public void LinearTangents() => Curves.LinearTangents(CollectionsMarshal.AsSpan(_keys));

        public static FloatCurve Constant(float startTime, float endTime, float value)
            => new(new CurveKey(startTime, value), new CurveKey(endTime, value));

        public static FloatCurve Linear(float startTime, float startValue, float endTime, float endValue)
        {
            var c = new FloatCurve(new CurveKey(startTime, startValue), new CurveKey(endTime, endValue));
            c.LinearTangents();
            return c;
        }

        // Flat tangents at both ends (smoothstep shape)
        public static FloatCurve EaseInOut(float startTime, float startValue, float endTime, float endValue)
            => new(new CurveKey(startTime, startValue), new CurveKey(endTime, endValue));

        public FloatCurve Clone()
        {
            FloatCurve copy = new() { preWrap = preWrap, postWrap = postWrap };
            copy._keys.AddRange(_keys);
            return copy;
        }

        public JsonNode WriteJSON()
        {
            JsonArray keys = new();
            foreach (CurveKey k in _keys)
                keys.Add(new JsonArray(JSONNumber.Write(k.time), JSONNumber.Write(k.value), JSONNumber.Write(k.inTangent), JSONNumber.Write(k.outTangent)));
            return new JsonObject { ["preWrap"] = preWrap.ToString(), ["postWrap"] = postWrap.ToString(), ["keys"] = keys };
        }

        public void ReadJSON(JsonNode node)
        {
            if (node is not JsonObject saved)
                throw new FormatException("malformed: expected an object for FloatCurve");
            _keys.Clear();
            if (saved["preWrap"] is JsonValue pre && Enum.TryParse(pre.GetValue<string>(), out CurveWrapMode preMode))
                preWrap = preMode;
            if (saved["postWrap"] is JsonValue post && Enum.TryParse(post.GetValue<string>(), out CurveWrapMode postMode))
                postWrap = postMode;
            if (saved["keys"] is not JsonArray keys)
                return;
            foreach (JsonNode? entry in keys)
            {
                if (entry is not JsonArray k || k.Count < 2 || k[0] is null || k[1] is null)
                    throw new FormatException("malformed: a FloatCurve key needs [time, value, inTangent, outTangent]");
                float tin = k.Count > 2 && k[2] is JsonNode a ? JSONNumber.ReadSingle(a) : 0f;
                float tout = k.Count > 3 && k[3] is JsonNode b ? JSONNumber.ReadSingle(b) : 0f;
                AddKey(new CurveKey(JSONNumber.ReadSingle(k[0]!), JSONNumber.ReadSingle(k[1]!), tin, tout));
            }
        }

        public override string ToString() => $"FloatCurve({_keys.Count} keys, {StartTime}..{EndTime})";
    }

    // Constant-speed parameterization of a curve: maps distance along it to its parameter t
    public sealed class ArcLengthTable
    {
        private readonly float[] _lengths;

        public ArcLengthTable(int samples = 64)
        {
            if (samples < 2)
                throw new ArgumentOutOfRangeException(nameof(samples), "ArcLengthTable needs at least 2 samples");
            _lengths = new float[samples + 1];
        }

        public int Samples => _lengths.Length - 1;
        public float TotalLength { get; private set; }

        // curve(t) returns the position for t in [0, 1]
        public void Build(Func<float, Vector3> curve)
        {
            int samples = Samples;
            Vector3 prev = curve(0f);
            _lengths[0] = 0f;
            for (int i = 1; i <= samples; ++i)
            {
                Vector3 p = curve((float)i / samples);
                _lengths[i] = _lengths[i - 1] + (p - prev).Length();
                prev = p;
            }
            TotalLength = _lengths[samples];
        }

        // Curve parameter t that is the given distance along the curve (clamped)
        public float DistanceToT(float distance)
        {
            if (TotalLength <= 0f || distance <= 0f)
                return 0f;
            if (distance >= TotalLength)
                return 1f;
            int lo = 0, hi = Samples;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (_lengths[mid] < distance)
                    lo = mid;
                else
                    hi = mid;
            }
            float seg = _lengths[hi] - _lengths[lo];
            float f = seg > 0f ? (distance - _lengths[lo]) / seg : 0f;
            return (lo + f) / Samples;
        }

        // t for a normalized distance in [0, 1]
        public float NormalizedToT(float s) => DistanceToT(s * TotalLength);
    }
}
