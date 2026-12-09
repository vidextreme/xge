// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Pure C# math against the native reference exports (random inputs, Pcg32 seeded), plus
// curves, noise, packing, camera and the P2 types.

using System.Runtime.CompilerServices;
using xg;
using xg.math;

internal static partial class Program
{
    private static void NearQ(Quaternion a, Quaternion b, float eps, [CallerLineNumber] int line = 0)
    {
        _checks++;
        if (!(MathF.Abs(a.x - b.x) <= eps && MathF.Abs(a.y - b.y) <= eps && MathF.Abs(a.z - b.z) <= eps && MathF.Abs(a.w - b.w) <= eps))
        {
            _failures++;
            Console.WriteLine($"FAIL line {line}: {a} != {b} (eps {eps})");
        }
    }

    private static void SameRotation(Quaternion a, Quaternion b, float eps, [CallerLineNumber] int line = 0)
    {
        _checks++;
        if (!(1f - MathF.Abs(Quaternion.Dot(a.Normalized(), b.Normalized())) <= eps))
        {
            _failures++;
            Console.WriteLine($"FAIL line {line}: rotation {a} != {b} (eps {eps})");
        }
    }

    private static void NearM(Matrix4x4 a, Matrix4x4 b, float eps, [CallerLineNumber] int line = 0)
    {
        _checks++;
        for (int i = 0; i < 16; ++i)
        {
            float d = MathF.Abs(a[i] - b[i]);
            if (!(d <= eps * MathF.Max(1f, MathF.Abs(b[i]))))
            {
                _failures++;
                Console.WriteLine($"FAIL line {line}: matrix element {i}: {a[i]:G9} vs {b[i]:G9} (eps {eps})\n{a}\n--\n{b}");
                return;
            }
        }
    }

    private static Vector3 RandDir(ref Pcg32 rng) => rng.OnUnitSphere();
    private static Vector3 RandVec(ref Pcg32 rng, float range = 10f) => rng.Range(new Vector3(-range), new Vector3(range));
    private static Quaternion RandRot(ref Pcg32 rng) => rng.Rotation();

    // ------------------------------------------------------------
    // Vector / quaternion / matrix: C# vs native
    // ------------------------------------------------------------
    private static void TestMathParity()
    {
        var rng = new Pcg32(1234UL);
        for (int i = 0; i < 200; ++i)
        {
            Vector3 a = RandVec(ref rng), b = RandVec(ref rng);
            float t = rng.NextFloat();
            NearV(a + b, NativeVec3.Add(ref a, ref b), 1e-5f);
            NearV(Vector3.Cross(a, b), NativeVec3.Cross(ref a, ref b), 1e-4f);
            Near(Vector3.Dot(a, b), NativeVec3.Dot(ref a, ref b), 1e-4);
            NearV(a.Normalized(), NativeVec3.Normalized(ref a), 1e-6f);
            NearV(Vector3.Lerp(a, b, t), NativeVec3.Lerp(ref a, ref b, t), 1e-5f);

            Quaternion q = RandRot(ref rng), r = RandRot(ref rng);
            NearQ(q * r, NativeQuat.MulQuat(ref q, ref r), 1e-6f);
            NearV(q * a, NativeQuat.RotateVec3(ref q, ref a), 1e-4f);
            NearQ(q.Inverse(), NativeQuat.Inverse(ref q), 1e-6f);
            NearQ(Quaternion.Slerp(q, r, t), NativeQuat.Slerp(ref q, ref r, t), 1e-5f);
            Quaternion q2 = q * 2.5f;
            NearV(q2 * a, q * a, 1e-4f);

            Vector3 euler = rng.Range(new Vector3(-1.4f, -3f, -3f), new Vector3(1.4f, 3f, 3f));
            for (int o = 0; o <= (int)EulerOrder.ZYX; ++o)
            {
                var order = (EulerOrder)o;
                NativeMathExt.QuatFromEulerOrder(euler, o, out Quaternion nq);
                Quaternion cq = Quaternion.FromEuler(euler, order);
                NearQ(cq, nq, 1e-5f);
                NativeMathExt.QuatToEulerOrder(cq, o, out Vector3 ne);
                NearV(cq.ToEuler(order), ne, 1e-4f);
                SameRotation(Quaternion.FromEuler(cq.ToEuler(order), order), cq, 1e-5f);
            }
            NearQ(Quaternion.FromEuler(euler), Quaternion.FromEuler(euler, EulerOrder.ZXY), 1e-5f);

            Vector3 f = RandDir(ref rng), up = RandDir(ref rng);
            NativeMathExt.QuatLookRotation(f, up, out Quaternion nl);
            Quaternion cl = Quaternion.LookRotation(f, up);
            SameRotation(cl, nl, 1e-5f);
            NearV(cl.Forward(), f, 1e-4f);
            Vector3 g = RandDir(ref rng);
            NativeMathExt.QuatFromToRotation(f, g, out Quaternion nft);
            SameRotation(Quaternion.FromToRotation(f, g), nft, 1e-5f);
            NearV(Quaternion.FromToRotation(f, g) * f, g, 1e-4f);

            Quaternion s = RandRot(ref rng), p = RandRot(ref rng);
            NativeMathExt.QuatSquadIntermediate(p, q, r, out Quaternion nsi);
            Quaternion csi = Quaternion.SquadIntermediate(p, q, r);
            NearQ(csi, nsi, 1e-4f);
            NativeMathExt.QuatSquad(q, csi, s, r, t, out Quaternion nsq);
            NearQ(Quaternion.Squad(q, csi, s, r, t), nsq, 1e-4f);
            NativeMathExt.QuatSwingTwist(q, up.Normalized(), out Quaternion nsw, out Quaternion ntw);
            q.SwingTwist(up.Normalized(), out Quaternion csw, out Quaternion ctw);
            NearQ(csw, nsw, 1e-5f);
            NearQ(ctw, ntw, 1e-5f);
            SameRotation(csw * ctw, q, 1e-5f);
            NearQ(Quaternion.Exp(Quaternion.Log(q)), q, 1e-4f);

            Matrix4x4 m = Matrix4x4.TRS(RandVec(ref rng), q, rng.Range(new Vector3(0.5f), new Vector3(2f)));
            Matrix4x4 n = Matrix4x4.TRS(RandVec(ref rng), r, rng.Range(new Vector3(0.5f), new Vector3(2f)));
            NativeMathExt.TRS(a, q, new Vector3(1.5f, 0.5f, 2f), out Matrix4x4 ntrs);
            NearM(Matrix4x4.TRS(a, q, new Vector3(1.5f, 0.5f, 2f)), ntrs, 1e-5f);
            NearM(m * n, NativeMatrix4x4.Multiply(ref m, ref n), 1e-5f);
            NearM(m.Inverse(), NativeMatrix4x4.Inverse(ref m), 1e-4f);
            Near(m.Determinant(), NativeMatrix4x4.Determinant(ref m), 1e-3 * MathF.Max(1f, MathF.Abs(m.Determinant())));
            NearM(m.Transposed(), NativeMatrix4x4.Transposed(ref m), 0f);
            NearV(m.TransformPoint(a), NativeMatrix4x4.TransformPoint(ref m, ref a), 1e-4f);
            NearV(m.TransformDirection(a), NativeMatrix4x4.TransformDirection(ref m, ref a), 1e-4f);
            NearV(a.Transform(m), NativeVec3.Transform(ref a, ref m), 1e-4f);
            SameRotation(Quaternion.FromRotationMatrix(m), q, 1e-5f);
            SameRotation(m.GetRotation(), q, 1e-5f);
            NearM(m * m.Inverse(), Matrix4x4.Identity(), 1e-4f);
        }

        float fov = 1.1f, aspect = 16f / 9f, zn = 0.1f, zf = 500f;
        for (int k = 0; k <= (int)ProjectionKind.InfiniteReversedZRH; ++k)
        {
            NativeMathExt.Perspective(k, fov, aspect, zn, zf, out Matrix4x4 np);
            NearM(Matrix4x4.Perspective((ProjectionKind)k, fov, aspect, zn, zf), np, 1e-6f);
        }
        NativeMathExt.OrthographicOffCenter(true, -3f, 5f, -2f, 4f, 0.5f, 90f, out Matrix4x4 nol);
        NearM(Matrix4x4.OrthographicOffCenterLH(-3f, 5f, -2f, 4f, 0.5f, 90f), nol, 1e-6f);
        NativeMathExt.OrthographicOffCenter(false, -3f, 5f, -2f, 4f, 0.5f, 90f, out Matrix4x4 nor);
        NearM(Matrix4x4.OrthographicOffCenterRH(-3f, 5f, -2f, 4f, 0.5f, 90f), nor, 1e-6f);
        Vector3 eye = V(3f, 4f, -5f), at = V(-1f, 0.5f, 2f), upv = V(0f, 1f, 0f);
        NativeMathExt.LookAt(true, eye, at, upv, out Matrix4x4 nll);
        NearM(Matrix4x4.LookAtLH(eye, at, upv), nll, 1e-5f);
        NativeMathExt.LookAt(false, eye, at, upv, out Matrix4x4 nlr);
        NearM(Matrix4x4.LookAtRH(eye, at, upv), nlr, 1e-5f);
        NearM(Matrix4x4.RotationX(0.7f), NativeMatrix4x4.RotationX(0.7f), 1e-6f);
        NearM(Matrix4x4.RotationY(0.7f), NativeMatrix4x4.RotationY(0.7f), 1e-6f);
        NearM(Matrix4x4.RotationZ(0.7f), NativeMatrix4x4.RotationZ(0.7f), 1e-6f);

        Matrix4x4 rev = Matrix4x4.PerspectiveFovReversedZLH(fov, aspect, zn, zf);
        Near(rev.TransformCoord(V(0f, 0f, zn)).z, 1.0, 1e-5);
        Near(rev.TransformCoord(V(0f, 0f, zf)).z, 0.0, 1e-5);
        Matrix4x4 inf = Matrix4x4.PerspectiveInfiniteLH(fov, aspect, zn);
        Near(inf.TransformCoord(V(0f, 0f, zn)).z, 0.0, 1e-5);
        Check(inf.TransformCoord(V(0f, 0f, 1e6f)).z < 1f, "infinite projection stays below 1");

        Check(Vector3.Angle(V(1f, 0f, 0f), V(0f, 1f, 0f)) is > 1.5707f and < 1.5709f, "Vector3.Angle 90 degrees");
        Near(Vector3.SignedAngle(V(1f, 0f, 0f), V(0f, 1f, 0f), V(0f, 0f, 1f)), MathF.PI / 2f, 1e-5);
        NearV(Vector3.MoveTowards(V(0f, 0f, 0f), V(10f, 0f, 0f), 3f), V(3f, 0f, 0f), 1e-6f);
        NearV(Vector3.Slerp(V(1f, 0f, 0f), V(0f, 0f, 2f), 0.5f), V(MathF.Sqrt(0.5f), 0f, MathF.Sqrt(0.5f)) * 1.5f, 1e-5f);
        Vector3 nrm = V(0.3f, -0.8f, 0.2f).Normalized();
        Vector3.OrthonormalBasis(nrm, out Vector3 tb, out Vector3 bb);
        Near(Vector3.Dot(tb, nrm), 0.0, 1e-5);
        Near(Vector3.Dot(bb, nrm), 0.0, 1e-5);
        Near(tb.Length(), 1.0, 1e-5);
        Near(Vector2.SignedAngle(new Vector2(1f, 0f), new Vector2(0f, -1f)), -MathF.PI / 2f, 1e-6);

        Check(Vector3.TryParse("Vector3(1, -2.5, 3)", out Vector3 parsed) && parsed == V(1f, -2.5f, 3f), "Vector3.TryParse");
        Check(Vector2.TryParse("[4 5]", out Vector2 p2) && p2 == new Vector2(4f, 5f), "Vector2.TryParse");
        Check(!Vector3.TryParse("1, 2", out _), "Vector3.TryParse rejects 2 components");
        Check(V(1f, 2f, 3f).ToString("F1", null) == "Vector3(1.0, 2.0, 3.0)", $"Vector3 format: {V(1f, 2f, 3f).ToString("F1", null)}");
        Check(Quaternion.TryParse(Quaternion.Identity.ToString(), out Quaternion pq) && pq == Quaternion.Identity, "Quaternion round trip");

        Check(MathX.Approximately(1f, 1f + 1e-7f), "MathX.Approximately");
        Near(MathX.DeltaAngle(350f * MathX.Deg2Rad, 10f * MathX.Deg2Rad), 20f * MathX.Deg2Rad, 1e-5);
        Near(MathX.PingPong(3.5f, 2f), 0.5, 1e-6);
        Near(MathX.Repeat(-0.5f, 2f), 1.5, 1e-6);
        Check(MathX.NextPowerOfTwo(17) == 32 && MathX.PrevPowerOfTwo(17) == 16, "power of two helpers");
    }

    // ------------------------------------------------------------
    // Camera math vs native
    // ------------------------------------------------------------
    private static void TestCameraMath()
    {
        var rng = new Pcg32(77UL);
        Matrix4x4 view = Matrix4x4.LookAtLH(V(2f, 3f, -8f), V(0f, 0f, 0f), V(0f, 1f, 0f));
        var vp = new Viewport(10f, 20f, 1280f, 720f);
        for (int kind = 0; kind <= (int)ProjectionKind.InfiniteReversedZRH; kind += 2)
        {
            bool reversed = kind == (int)ProjectionKind.ReversedZLH || kind == (int)ProjectionKind.InfiniteReversedZLH;
            var depth = new DepthConvention(DepthRange.ZeroToOne, reversed);
            Matrix4x4 viewProj = view * Matrix4x4.Perspective((ProjectionKind)kind, 1.0f, vp.AspectRatio, 0.1f, 300f);
            Matrix4x4 inv = viewProj.Inverse();
            for (int i = 0; i < 50; ++i)
            {
                Vector3 w = rng.Range(V(-3f, -3f, -3f), V(3f, 3f, 3f));
                bool ok = CameraMath.WorldToScreen(w, viewProj, vp, depth, out Vector3 sc);
                bool nok = NativeMathExt.WorldToScreen(w, viewProj, vp, 0, reversed, out Vector3 ns);
                Check(ok == nok && ok, $"WorldToScreen visible kind {kind}");
                NearV(sc, ns, 1e-2f);
                NearV(CameraMath.ScreenToWorld(sc, inv, vp, depth), w, 2e-2f);
                NativeMathExt.ScreenToWorld(sc, inv, vp, 0, reversed, out Vector3 nw);
                NearV(CameraMath.ScreenToWorld(sc, inv, vp, depth), nw, 1e-3f);

                Ray ray = CameraMath.ScreenPointToRay(new Vector2(sc.x, sc.y), inv, vp, depth);
                NativeMathExt.ScreenPointToRay(new Vector2(sc.x, sc.y), inv, vp, 0, reversed, out Ray nray);
                NearV(ray.origin, nray.origin, 1e-3f);
                NearV(ray.direction, nray.direction, 1e-4f);
                Vector3 onRay = Geometry.ClosestPointOnRay(w, ray);
                Check((onRay - w).Length() < 2e-2f, $"picking ray passes through the point (kind {kind})");
            }
            Check(!CameraMath.WorldToScreen(V(2f, 3f, -20f), viewProj, vp, depth, out _), "behind the camera");

            if (kind < (int)ProjectionKind.InfiniteLH)
            {
                Span<Vector3> corners = stackalloc Vector3[8];
                Span<Vector3> native = stackalloc Vector3[8];
                CameraMath.FrustumCorners(inv, corners, depth);
                unsafe
                {
                    fixed (Vector3* p = native)
                        NativeMathExt.FrustumCorners(inv, 0, reversed, p);
                }
                for (int c = 0; c < 8; ++c)
                    NearV(corners[c], native[c], 1e-2f);
            }
        }
        Near(CameraMath.HorizontalFov(CameraMath.VerticalFov(1.2f, 1.5f), 1.5f), 1.2, 1e-5);
    }

    // ------------------------------------------------------------
    // Curves
    // ------------------------------------------------------------
    private static unsafe void TestCurves()
    {
        var curve = new FloatCurve(new CurveKey(0f, 0f), new CurveKey(1f, 2f), new CurveKey(3f, -1f), new CurveKey(4f, 0.5f));
        curve.SmoothTangents();
        CurveKey[] keys = curve.Keys.ToArray();
        CurveKey[] nkeys = [new(0f, 0f), new(1f, 2f), new(3f, -1f), new(4f, 0.5f)];
        fixed (CurveKey* k = nkeys)
            NativeMathExt.CurveSmoothTangents(k, nkeys.Length);
        for (int i = 0; i < keys.Length; ++i)
        {
            Near(keys[i].inTangent, nkeys[i].inTangent, 1e-6);
            Near(keys[i].outTangent, nkeys[i].outTangent, 1e-6);
        }
        foreach (CurveWrapMode pre in Enum.GetValues<CurveWrapMode>())
        foreach (CurveWrapMode post in Enum.GetValues<CurveWrapMode>())
        {
            curve.preWrap = pre;
            curve.postWrap = post;
            for (float t = -5f; t <= 9f; t += 0.37f)
            {
                float native;
                fixed (CurveKey* k = keys)
                    native = NativeMathExt.CurveEvaluate(k, keys.Length, t, (int)pre, (int)post);
                Near(curve.Evaluate(t), native, 1e-5);
            }
        }
        curve.preWrap = curve.postWrap = CurveWrapMode.Clamp;
        Near(curve.Evaluate(1f), 2.0, 1e-6);
        Near(curve.Evaluate(-3f), 0.0, 1e-6);
        Near(FloatCurve.Linear(0f, 0f, 2f, 4f).Evaluate(0.5f), 1.0, 1e-6);
        Near(FloatCurve.EaseInOut(0f, 0f, 1f, 1f).Evaluate(0.5f), 0.5, 1e-6);

        Vector3 p0 = V(0f, 0f, 0f), p1 = V(1f, 2f, 0f), p2 = V(3f, 2f, 0f), p3 = V(4f, 0f, 0f);
        NearV(Curves.BezierCubic(p0, p1, p2, p3, 0f), p0, 1e-6f);
        NearV(Curves.BezierCubic(p0, p1, p2, p3, 1f), p3, 1e-6f);
        NearV(Curves.BezierCubicTangent(p0, p1, p2, p3, 0f), (p1 - p0) * 3f, 1e-5f);
        Span<Vector3> left = stackalloc Vector3[4], right = stackalloc Vector3[4];
        Curves.BezierCubicSplit<Vector3>([p0, p1, p2, p3], 0.3f, left, right);
        NearV(Curves.BezierCubic(left[0], left[1], left[2], left[3], 0.5f), Curves.BezierCubic(p0, p1, p2, p3, 0.15f), 1e-5f);
        NearV(Curves.CatmullRom(p0, p1, p2, p3, 0f), p1, 1e-6f);
        NearV(Curves.CatmullRom(p0, p1, p2, p3, 1f), p2, 1e-6f);
        NearV(Curves.CatmullRomCentripetal(p0, p1, p2, p3, 1f), p2, 1e-5f);
        Near(Curves.Hermite(0f, 0f, 1f, 0f, 0.5f), 0.5, 1e-6);

        var table = new ArcLengthTable(128);
        table.Build(t => V(t * 10f, 0f, 0f));
        Near(table.TotalLength, 10.0, 1e-4);
        Near(table.DistanceToT(2.5f), 0.25, 1e-4);
        table.Build(t => Curves.BezierQuadratic(p0, V(5f, 5f, 0f), V(10f, 0f, 0f), t));
        float tHalf = table.NormalizedToT(0.5f);
        Near(tHalf, 0.5, 1e-3);
    }

    // ------------------------------------------------------------
    // Noise (native): determinism, ranges, batch fill
    // ------------------------------------------------------------
    private static void TestNoise()
    {
        foreach (NoiseType type in Enum.GetValues<NoiseType>())
        {
            float lo = float.MaxValue, hi = float.MinValue;
            var rng = new Pcg32(5UL);
            for (int i = 0; i < 2000; ++i)
            {
                float x = rng.Range(-50f, 50f), y = rng.Range(-50f, 50f), z = rng.Range(-50f, 50f);
                float a = Noise.Sample(type, x, y, z, 9u);
                Check(a == Noise.Sample(type, x, y, z, 9u), "noise is deterministic");
                lo = MathF.Min(lo, a);
                hi = MathF.Max(hi, a);
                float b = Noise.Sample(type, x, y, 9u);
                lo = MathF.Min(lo, b);
                hi = MathF.Max(hi, b);
            }
            Check(lo >= -1.05f && hi <= 1.05f, $"{type} range [{lo}, {hi}]");
            Check(hi - lo > 0.3f, $"{type} varies ({lo}..{hi})");
            Check(Noise.Sample(type, 1.3f, 2.7f, 1u) != Noise.Sample(type, 1.3f, 2.7f, 2u), $"{type} depends on the seed");
        }
        Near(Noise.Perlin(3f, 4f), 0.0, 1e-6);

        var settings = new FractalSettings(5, 0.1f, 2f, 0.5f);
        Span<float> grid = stackalloc float[8 * 6];
        Noise.FillFbm(NoiseType.Simplex, 3u, settings, 1f, 2f, 0.5f, 8, 6, grid);
        for (int y = 0; y < 6; ++y)
            for (int x = 0; x < 8; ++x)
                Near(grid[y * 8 + x], Noise.Fbm(NoiseType.Simplex, 1f + x * 0.5f, 2f + y * 0.5f, 3u, settings), 1e-6);
        float r = Noise.Ridged(NoiseType.Perlin, 0.3f, 0.7f, 1.1f, 4u, settings);
        Check(r >= 0f && r <= 1f, $"ridged in [0, 1]: {r}");
        Vector2 warped = Noise.DomainWarp(NoiseType.Value, new Vector2(1f, 2f), 7u, 0.5f, settings);
        Check((warped - new Vector2(1f, 2f)).Length() <= 0.75f, "domain warp stays within amplitude");
    }

    // ------------------------------------------------------------
    // Packing: C# bit-identical to native, round-trip bounds
    // ------------------------------------------------------------
    private static void TestPack()
    {
        var rng = new Pcg32(99UL);
        float[] specials = [0f, -0f, 1f, -1f, 65504f, 70000f, 6e-8f, 1e-5f, float.PositiveInfinity, float.NegativeInfinity, 0.1f, 3.14159f];
        foreach (float f in specials)
            Check(Pack.FloatToHalf(f) == NativeMathExt.FloatToHalf(f), $"FloatToHalf({f})");
        Check((Pack.FloatToHalf(float.NaN) & 0x7c00) == 0x7c00 && (Pack.FloatToHalf(float.NaN) & 0x3ff) != 0, "NaN stays NaN");
        for (int h = 0; h < 0x10000; h += 7)
        {
            float a = Pack.HalfToFloat((ushort)h), b = NativeMathExt.HalfToFloat((ushort)h);
            Check(BitConverter.SingleToUInt32Bits(a) == BitConverter.SingleToUInt32Bits(b) || (float.IsNaN(a) && float.IsNaN(b)), $"HalfToFloat({h:x4})");
        }
        for (int i = 0; i < 500; ++i)
        {
            float f = rng.Range(-70000f, 70000f) * MathF.Pow(10f, rng.Range(-6f, 0f));
            ushort hb = Pack.FloatToHalf(f);
            Check(hb == NativeMathExt.FloatToHalf(f), $"FloatToHalf({f:G9})");
            if (MathF.Abs(f) < 65504f && MathF.Abs(f) > 1e-4f)
                Near(Pack.HalfToFloat(hb), f, MathF.Abs(f) * 1e-3);

            Vector3 rgb = rng.Range(V(0f, 0f, 0f), V(50f, 50f, 50f));
            uint packed = Pack.PackR11G11B10F(rgb);
            Check(packed == NativeMathExt.PackR11G11B10F(rgb), "PackR11G11B10F");
            NativeMathExt.UnpackR11G11B10F(packed, out Vector3 nrgb);
            NearV(Pack.UnpackR11G11B10F(packed), nrgb, 0f);
            NearV(Pack.UnpackR11G11B10F(packed), rgb, 50f * 0.035f);

            uint rgbe = Pack.PackRGBE(rgb);
            Check(rgbe == NativeMathExt.PackRGBE(rgb), "PackRGBE");
            NativeMathExt.UnpackRGBE(rgbe, out Vector3 nrgbe);
            NearV(Pack.UnpackRGBE(rgbe), nrgbe, 0f);
            NearV(Pack.UnpackRGBE(rgbe), rgb, MathF.Max(rgb.x, MathF.Max(rgb.y, rgb.z)) / 100f);

            Vector3 n = rng.OnUnitSphere();
            uint oct = Pack.PackOct32(n);
            Check(oct == NativeMathExt.PackOct32(n), "PackOct32");
            NearV(Pack.UnpackOct32(oct), n, 1e-4f);
            NearV(Pack.UnpackOct16(Pack.PackOct16(n)), n, 0.03f);

            Quaternion q = rng.Rotation();
            uint s3 = Pack.PackQuatSmallest3(q);
            Check(s3 == NativeMathExt.PackQuatSmallest3(q), "PackQuatSmallest3");
            NativeMathExt.UnpackQuatSmallest3(s3, out Quaternion nq);
            NearQ(Pack.UnpackQuatSmallest3(s3), nq, 0f);
            SameRotation(Pack.UnpackQuatSmallest3(s3), q, 2e-5f);

            Vector4 c = rng.Range(new Vector4(0f), new Vector4(1f));
            Check(Pack.UnpackUnorm4x8(Pack.PackUnorm4x8(c)).IsEqual(c, 0.5f / 255f + 1e-6f), "Unorm4x8 round trip");
            Vector2 sn = rng.Range(new Vector2(-1f), new Vector2(1f));
            Check(Pack.UnpackSnorm2x16(Pack.PackSnorm2x16(sn)).IsEqual(sn, 0.5f / 32767f + 1e-6f), "Snorm2x16 round trip");
        }
    }

    // ------------------------------------------------------------
    // P1/P2 types and helpers
    // ------------------------------------------------------------
    private static void TestMathExtras()
    {
        var rng = new Pcg32(4242UL);

        Matrix2x2 m2 = Matrix2x2.Rotation(0.6f) * Matrix2x2.Scaling(new Vector2(2f, 3f));
        Check((m2 * m2.Inverse()).IsEqual(Matrix2x2.Identity, 1e-5f), "Matrix2x2 inverse");
        Near(Matrix2x2.Rotation(0.6f).ToAngle(), 0.6, 1e-6);
        Check((new Vector2(1f, 0f) * Matrix2x2.Rotation(MathF.PI / 2f)).IsEqual(new Vector2(0f, 1f), 1e-6f), "Matrix2x2 rotates CCW");
        Check(new Vector2(1f, 0f).Rotate(MathF.PI / 2f).IsEqual(new Vector2(0f, 1f), 1e-6f), "Vector2.Rotate CCW");

        for (int i = 0; i < 50; ++i)
        {
            Quaternion q = rng.Rotation();
            Vector3 t = RandVec(ref rng), p = RandVec(ref rng);
            var dq = DualQuaternion.FromRotationTranslation(q, t);
            NearV(dq.Translation, t, 1e-4f);
            NearV(dq.TransformPoint(p), Matrix4x4.TRS(t, q, new Vector3(1f)).TransformPoint(p), 1e-3f);
            var dq2 = DualQuaternion.FromRotationTranslation(rng.Rotation(), RandVec(ref rng));
            NearV((dq * dq2).TransformPoint(p), dq.TransformPoint(dq2.TransformPoint(p)), 1e-3f);
            NearV(dq.Inverse().TransformPoint(dq.TransformPoint(p)), p, 1e-3f);
            ReadOnlySpan<DualQuaternion> items = [dq, dq2];
            ReadOnlySpan<float> weights = [0.3f, 0.7f];
            DualQuaternion blend = DualQuaternion.Blend(items, weights);
            unsafe
            {
                fixed (DualQuaternion* d = items)
                fixed (float* w = weights)
                {
                    NativeMathExt.DualQuatBlend(d, w, 2, out DualQuaternion nb);
                    NearQ(blend.real, nb.real, 1e-5f);
                    NearQ(blend.dual, nb.dual, 1e-4f);
                }
            }
        }

        var trs = new TransformTRS(V(1f, 2f, 3f), Quaternion.Euler(10f, 40f, -20f), new Vector3(2f));
        Vector3 lp = V(0.5f, -1f, 4f);
        NearV(trs.InverseTransformPoint(trs.TransformPoint(lp)), lp, 1e-4f);
        NearV(trs.TransformPoint(lp), trs.ToMatrix().TransformPoint(lp), 1e-4f);
        NearV(trs.Inverse().TransformPoint(trs.TransformPoint(lp)), lp, 1e-4f);
        Check(TransformTRS.FromMatrix(trs.ToMatrix()).IsEqual(trs, 1e-4f), "TransformTRS matrix round trip");
        var child = new TransformTRS(V(0f, 1f, 0f), Quaternion.Euler(0f, 90f, 0f));
        NearV((trs * child).TransformPoint(lp), trs.TransformPoint(child.TransformPoint(lp)), 1e-4f);

        var far = new Vector3d(1e7, -2e7, 3.5e6);
        Vector3d origin = Vector3d.SnapOrigin(far, 1024.0);
        Vector3 rel = (far + V(0.125f, 0.25f, 0.5f)).ToRelative(origin);
        Check((Vector3d.FromRelative(origin, rel) - (far + V(0.125f, 0.25f, 0.5f))).Length() < 1e-6, "Vector3d rebasing");

        var stats = new RunningStats();
        var a = new RunningStats();
        var b = new RunningStats();
        var kahan = new KahanSum();
        var avg = new MovingAverage(4);
        for (int i = 1; i <= 10; ++i)
        {
            stats.Add(i);
            if (i <= 4) a.Add(i); else b.Add(i);
            kahan.Add(0.1);
            avg.Add(i);
        }
        a.Merge(b);
        Near(stats.mean, 5.5, 1e-12);
        Near(stats.Variance, 8.25, 1e-12);
        Near(a.mean, stats.mean, 1e-12);
        Near(a.Variance, stats.Variance, 1e-12);
        Check(stats.min == 1 && stats.max == 10, "RunningStats min/max");
        Near(kahan.Value, 1.0, 1e-15);
        Near(avg.Average, 8.5, 1e-6);
        float[] data = [9f, 1f, 5f, 3f, 7f];
        Near(Statistics.Median(data), 5.0, 0);
        Near(Statistics.Percentile(data, 0.25f), 3.0, 0);
        Near(Statistics.Percentile(data, 0.9f), 8.2, 1e-5);

        Vector2[] square = [new(0f, 0f), new(2f, 0f), new(2f, 2f), new(0f, 2f)];
        Near(Polygon.SignedArea(square), 4.0, 1e-6);
        Check(Polygon.IsCounterClockwise(square) && Polygon.IsConvex(square), "square is CCW and convex");
        Check(Polygon.Centroid(square).IsEqual(new Vector2(1f, 1f), 1e-6f), "square centroid");
        Vector2[] cloud = new Vector2[200];
        for (int i = 0; i < cloud.Length; ++i)
            cloud[i] = rng.InsideUnitCircle() * 5f;
        Vector2[] hull = new Vector2[cloud.Length + 1];
        int hn = Polygon.ConvexHull(cloud, hull);
        Check(hn >= 3 && Polygon.IsConvex(hull.AsSpan(0, hn)) && Polygon.IsCounterClockwise(hull.AsSpan(0, hn)), $"convex hull of {hn} points");
        foreach (Vector2 p in cloud)
            Check(Polygon.Contains(hull.AsSpan(0, hn), p) || hull.AsSpan(0, hn).Contains(p) || MinEdgeDistance(hull.AsSpan(0, hn), p) < 1e-4f, "hull contains the cloud");

        Vector3[] pts = new Vector3[300];
        Quaternion boxRot = Quaternion.Euler(20f, 35f, 10f);
        for (int i = 0; i < pts.Length; ++i)
            pts[i] = boxRot * rng.Range(V(-4f, -1f, -0.5f), V(4f, 1f, 0.5f)) + V(1f, 2f, 3f);
        OBB obb = Geometry.OBBFromPoints(pts);
        Check(obb.halfExtents.x * obb.halfExtents.y * obb.halfExtents.z < 4.6f * 1.1f * 0.6f * 1.3f, $"OBB fits tightly {obb.halfExtents}");
        Sphere sphere = Geometry.SphereFromPoints(pts);
        AABB box = Geometry.AABBFromPoints(pts);
        foreach (Vector3 p in pts)
        {
            Check((p - sphere.center).Length() <= sphere.radius + 1e-3f, "sphere contains the points");
            Check(VectorCompare.AllGreaterEqual(p, box.min) && VectorCompare.AllLessEqual(p, box.max), "AABB contains the points");
        }

        Vector2[] disk = new Vector2[400];
        var drng = new Pcg32(8UL);
        int dn = drng.PoissonDisk2D(20f, 10f, 1f, disk);
        Check(dn > 50, $"Poisson disk produced {dn} points");
        for (int i = 0; i < dn; ++i)
            for (int j = i + 1; j < dn; ++j)
                Check(Vector2.DistanceSquared(disk[i], disk[j]) >= 0.999f, "Poisson disk spacing");

        var p1 = new Plane(V(1f, 0f, 0f), -1f);
        var p2 = new Plane(V(0f, 1f, 0f), -2f);
        var p3 = new Plane(V(0f, 0f, 1f), -3f);
        Check(Geometry.IntersectPlanes(p1, p2, p3, out Vector3 corner) && corner.IsEqual(V(1f, 2f, 3f), 1e-5f), $"three planes meet at {corner}");
        Check(NativeMathExt.IntersectPlanes3(p1, p2, p3, out Vector3 ncorner) && ncorner.IsEqual(corner, 1e-5f), "native three planes");
        Check(Geometry.IntersectPlanes(p1, p2, out Vector3 linePoint, out Vector3 lineDir), "two planes meet");
        Near(p1.Distance(linePoint), 0.0, 1e-5);
        Near(p2.Distance(linePoint), 0.0, 1e-5);
        Near(MathF.Abs(lineDir.z), 1.0, 1e-5);
        Check(Geometry.IntersectCircles(new Circle(new Vector2(0f, 0f), 1f), new Circle(new Vector2(1f, 0f), 1f), out Vector2 c0, out Vector2 c1) == 2, "two circles meet twice");
        Near(c0.x, 0.5, 1e-5);
        Near(MathF.Abs(c0.y), MathF.Sqrt(0.75f), 1e-5);
        Check(Geometry.ClosestPointsLines(V(0f, 0f, 0f), V(1f, 0f, 0f), V(0f, 1f, 5f), V(0f, 0f, 1f), out float s, out float tt) && MathF.Abs(s) < 1e-6f && MathF.Abs(tt + 5f) < 1e-5f, "closest points of skew lines");
        Check(Geometry.Intersects(new Capsule(V(-5f, 0f, 0f), V(5f, 0f, 0f), 0.5f), new AABB(V(-1f, 0.2f, -1f), V(1f, 2f, 1f))), "capsule overlaps box");
        Check(!Geometry.Intersects(new Capsule(V(-5f, 3f, 0f), V(5f, 3f, 0f), 0.5f), new AABB(V(-1f, 0.2f, -1f), V(1f, 2f, 1f))), "capsule misses box");

        Vector3[] src = [V(1f, 2f, 3f), V(-4f, 0.5f, 2f)];
        Vector3[] dst = new Vector3[2];
        Matrix4x4 bm = Matrix4x4.TRS(V(3f, 0f, -1f), Quaternion.Euler(0f, 45f, 0f), new Vector3(2f));
        Geometry.TransformPoints(bm, src, dst);
        for (int i = 0; i < 2; ++i)
            NearV(dst[i], bm.TransformPoint(src[i]), 1e-4f);

        var dims = new Vector3UInt(4u, 5u, 6u);
        Check(Vector3UInt.Unflatten(Vector3UInt.Flatten(new Vector3UInt(3u, 2u, 5u), dims), dims) == new Vector3UInt(3u, 2u, 5u), "Flatten/Unflatten");
        Check(Vector2UInt.DivideRoundUp(new Vector2UInt(1920u, 1080u), new Vector2UInt(8u, 8u)) == new Vector2UInt(240u, 135u), "DivideRoundUp");
        Check(new Vector4Int(-7, 7, 0, -1).FloorDiv(4) == new Vector4Int(-2, 1, 0, -1), "Vector4Int FloorDiv");
        Check(new Vector4Int(-7, 7, 0, -1).FloorMod(4) == new Vector4Int(1, 3, 0, 3), "Vector4Int FloorMod");

        var r2 = new Pcg32(3UL);
        for (int i = 0; i < 100; ++i)
        {
            Vector3 nrm = r2.OnUnitSphere();
            Check(Vector3.Dot(r2.CosineHemisphere(nrm), nrm) >= -1e-5f, "cosine hemisphere");
            Check(Vector3.Dot(r2.OnUnitHemisphere(nrm), nrm) >= 0f, "hemisphere");
            float ring = r2.InAnnulus(2f, 3f).Length();
            Check(ring >= 2f - 1e-4f && ring <= 3f + 1e-4f, "annulus");
        }
        Check(Hash.Of(0x123456789ABCDEFUL) == Hash.Of(0x123456789ABCDEFUL) && Hash.Of(1UL) != Hash.Of(1UL << 32), "64-bit hash");
    }

    private static float MinEdgeDistance(ReadOnlySpan<Vector2> poly, Vector2 p)
    {
        float best = float.MaxValue;
        for (int i = 0; i < poly.Length; ++i)
        {
            Vector2 a = poly[i], b = poly[(i + 1) % poly.Length];
            Vector2 ab = b - a;
            float t = MathX.Clamp01(Vector2.Dot(p - a, ab) / MathF.Max(ab.LengthSquared(), 1e-12f));
            best = MathF.Min(best, Vector2.Distance(a + ab * t, p));
        }
        return best;
    }
}
