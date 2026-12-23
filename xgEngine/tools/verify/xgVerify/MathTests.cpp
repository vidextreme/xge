// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests for the XGE math library (header-only, no engine dependencies).
// Golden values shared with verify/xgVerify.Managed are marked GOLDEN; if one changes,
// update both suites. Run with --golden to print them.

#include <cstdio>
#include <cstring>
#include "Verify.h"
#include "xgMath.h"

using namespace xg;

static void CheckVec3(const Vec3& a, const Vec3& b, float eps, int line)
{
    ++verify::_counts.Checks;
    if (Abs(a.x - b.x) > eps || Abs(a.y - b.y) > eps || Abs(a.z - b.z) > eps)
    {
        ++verify::_counts.Failures;
        printf("FAIL line %d: (%.6f, %.6f, %.6f) != (%.6f, %.6f, %.6f)\n", line, a.x, a.y, a.z, b.x, b.y, b.z);
    }
}
#define XG_CHECK_VEC3(a, b, eps) CheckVec3((a), (b), (eps), __LINE__)

//============================================================
// Golden values (shared with the managed suite)
//============================================================
static void PrintGolden()
{
    Pcg32 rng(42u, 54u);
    printf("PCG seed 42 stream 54:");
    for (int i = 0; i < 6; ++i)
        printf(" 0x%08x", rng.NextUInt());
    printf("\nPCG bounded(100):");
    for (int i = 0; i < 6; ++i)
        printf(" %u", rng.NextUInt(100u));
    printf("\nPCG float:");
    for (int i = 0; i < 3; ++i)
        printf(" %.9g", rng.NextFloat());
    printf("\nHash32(0..2): 0x%08x 0x%08x 0x%08x\n", Hash32(0u), Hash32(1u), Hash32(2u));
    printf("Hash(3,-7,11,99): 0x%08x\n", Hash(3, -7, 11, 99u));
    printf("Ease OutBounce(0.3) %.9g InOutBack(0.7) %.9g OutElastic(0.2) %.9g\n",
        Ease(EaseType::OutBounce, 0.3f), Ease(EaseType::InOutBack, 0.7f), Ease(EaseType::OutElastic, 0.2f));
    float v = 0.0f;
    float x = SmoothDamp(0.0f, 10.0f, v, 0.3f, 1.0f / 60.0f);
    printf("SmoothDamp(0->10, 0.3, 1/60) %.9g v %.9g\n", x, v);
    Spring s;
    s.UpdateCritical(10.0f, 0.2f, 0.1f);
    printf("Spring critical %.9g v %.9g\n", s.Value, s.Velocity);
    Color hsv = Color::FromHSV(0.3f, 0.6f, 0.8f);
    printf("HSV(0.3,0.6,0.8) %.9g %.9g %.9g\n", hsv.r, hsv.g, hsv.b);
}

//============================================================
// Existing-type fixes
//============================================================
static void TestExistingFixes()
{
    // Mat4x4::TransformPoint must apply translation
    Mat4x4 t = Mat4x4::Translation(1.0f, 2.0f, 3.0f);
    XG_CHECK_VEC3(t.TransformPoint(Vec3(1.0f, 1.0f, 1.0f)), Vec3(2.0f, 3.0f, 4.0f), 1e-6f);
    XG_CHECK_VEC3(t.TransformDirection(Vec3(1.0f, 1.0f, 1.0f)), Vec3(1.0f, 1.0f, 1.0f), 1e-6f);

    // AABB transform
    AABB box(Vec3(-1.0f), Vec3(1.0f));
    AABB moved = box.Transform(t);
    XG_CHECK_VEC3(moved.min, Vec3(0.0f, 1.0f, 2.0f), 1e-5f);
    XG_CHECK_VEC3(moved.max, Vec3(2.0f, 3.0f, 4.0f), 1e-5f);

    // AABB <-> Sphere, Ray tests now defined
    XG_CHECK(box.Intersects(Sphere(Vec3(1.5f, 0.0f, 0.0f), 0.6f)));
    XG_CHECK(!box.Intersects(Sphere(Vec3(1.7f, 1.7f, 0.0f), 0.6f)));
    float tn, tf;
    XG_CHECK(box.Intersects(Ray(Vec3(-5.0f, 0.0f, 0.0f), Vec3(1.0f, 0.0f, 0.0f)), tn, tf));
    XG_CHECK_NEAR(tn, 4.0f, 1e-5f);

    // Frustum: D3D (0..1 depth) near plane and sphere straddling one plane but outside another
    Mat4x4 proj = Mat4x4::PerspectiveFovLH(HALF_PI, 1.0f, 1.0f, 100.0f);
    Frustum f = Frustum::FromMatrix(proj);
    XG_CHECK(f.Contains(Vec3(0.0f, 0.0f, 50.0f)) == Frustum::ContainmentType::Contains);
    XG_CHECK(f.Contains(Vec3(0.0f, 0.0f, 0.75f)) == Frustum::ContainmentType::Disjoint);   // in front of near
    XG_CHECK(f.Contains(Vec3(0.0f, 0.0f, 150.0f)) == Frustum::ContainmentType::Disjoint);  // past far
    XG_CHECK(f.Contains(Sphere(Vec3(-5.0f, 0.0f, 1.0f), 0.5f)) == Frustum::ContainmentType::Disjoint);
    XG_CHECK(f.Contains(Sphere(Vec3(0.0f, 0.0f, 50.0f), 1.0f)) == Frustum::ContainmentType::Contains);
    XG_CHECK(f.Contains(Sphere(Vec3(0.0f, 0.0f, 1.0f), 0.5f)) == Frustum::ContainmentType::Intersects);
    XG_CHECK(!f.Intersects(Sphere(Vec3(-5.0f, 0.0f, 1.0f), 0.5f)));
    XG_CHECK(f.Contains(AABB(Vec3(-1.0f, -1.0f, 10.0f), Vec3(1.0f, 1.0f, 12.0f))) == Frustum::ContainmentType::Contains);
    XG_CHECK(f.Contains(OBB(Vec3(0.0f, 0.0f, 20.0f), Vec3(1.0f), Quat::FromAxisAngle(Vec3::UnitY(), 0.7f))) == Frustum::ContainmentType::Contains);
    XG_CHECK(f.Contains(OBB(Vec3(-200.0f, 0.0f, 20.0f), Vec3(1.0f), Quat())) == Frustum::ContainmentType::Disjoint);
}

//============================================================
// Motion
//============================================================
static float SimulateDamp(float fps, float seconds)
{
    float x = 0.0f;
    float dt = 1.0f / fps;
    int steps = static_cast<int>(fps * seconds + 0.5f);
    for (int i = 0; i < steps; ++i)
        x = Damp(x, 10.0f, 5.0f, dt);
    return x;
}

static float SimulateSmoothDamp(float fps, float seconds, float& maxSeen)
{
    float x = 0.0f, v = 0.0f;
    float dt = 1.0f / fps;
    int steps = static_cast<int>(fps * seconds + 0.5f);
    maxSeen = 0.0f;
    for (int i = 0; i < steps; ++i)
    {
        x = SmoothDamp(x, 10.0f, v, 0.3f, dt);
        maxSeen = Max(maxSeen, x);
    }
    return x;
}

static void TestMotion()
{
    XG_CHECK_NEAR(InverseLerp(2.0f, 4.0f, 3.0f), 0.5f, 1e-6f);
    XG_CHECK_NEAR(Remap(5.0f, 0.0f, 10.0f, 100.0f, 200.0f), 150.0f, 1e-4f);
    XG_CHECK_NEAR(RemapClamped(20.0f, 0.0f, 10.0f, 100.0f, 200.0f), 200.0f, 1e-4f);
    XG_CHECK_NEAR(MoveTowards(0.0f, 10.0f, 3.0f), 3.0f, 1e-6f);

    // Angles
    XG_CHECK_NEAR(DeltaAngle(DegToRad(359.0f), DegToRad(1.0f)), DegToRad(2.0f), 1e-5f);
    XG_CHECK_NEAR(DeltaAngle(DegToRad(1.0f), DegToRad(359.0f)), DegToRad(-2.0f), 1e-5f);
    XG_CHECK_NEAR(WrapAngle(3.0f * PI), -PI, 1e-5f);
    XG_CHECK_NEAR(LerpAngle(DegToRad(350.0f), DegToRad(10.0f), 0.5f), DegToRad(360.0f), 1e-4f);
    XG_CHECK_NEAR(MoveTowardsAngle(0.0f, DegToRad(-90.0f), DegToRad(10.0f)), DegToRad(-10.0f), 1e-5f);

    // Damp is frame-rate independent
    float expected = 10.0f * (1.0f - expf(-5.0f));
    XG_CHECK_NEAR(SimulateDamp(30.0f, 1.0f), expected, 1e-3f);
    XG_CHECK_NEAR(SimulateDamp(60.0f, 1.0f), expected, 1e-3f);
    XG_CHECK_NEAR(SimulateDamp(144.0f, 1.0f), expected, 1e-3f);

    // SmoothDamp converges similarly at any frame rate and never overshoots
    float m30, m60, m144;
    float s30 = SimulateSmoothDamp(30.0f, 0.5f, m30);
    float s60 = SimulateSmoothDamp(60.0f, 0.5f, m60);
    float s144 = SimulateSmoothDamp(144.0f, 0.5f, m144);
    XG_CHECK_NEAR(s30, s144, 0.1f);
    XG_CHECK_NEAR(s60, s144, 0.05f);
    XG_CHECK(m30 <= 10.0f && m60 <= 10.0f && m144 <= 10.0f);
    SimulateSmoothDamp(60.0f, 5.0f, m60);
    XG_CHECK_NEAR(m60, 10.0f, 1e-3f);

    Vec3 vel;
    Vec3 p = Vec3::Zero();
    for (int i = 0; i < 300; ++i)
        p = SmoothDamp(p, Vec3(10.0f, 0.0f, 0.0f), vel, 0.3f, 1.0f / 60.0f);
    XG_CHECK_VEC3(p, Vec3(10.0f, 0.0f, 0.0f), 1e-3f);

    // Springs
    Spring crit;
    float critMax = 0.0f;
    for (int i = 0; i < 120; ++i)
    {
        crit.UpdateCritical(10.0f, 0.2f, 1.0f / 60.0f);
        critMax = Max(critMax, crit.Value);
    }
    XG_CHECK(critMax <= 10.0f + 1e-4f);
    XG_CHECK_NEAR(crit.Value, 10.0f, 1e-2f);

    Spring bouncy;
    float bouncyMax = 0.0f;
    for (int i = 0; i < 240; ++i)
    {
        bouncy.Update(10.0f, 2.0f, 0.2f, 1.0f / 60.0f);
        bouncyMax = Max(bouncyMax, bouncy.Value);
    }
    XG_CHECK(bouncyMax > 10.5f); // under-damped overshoots

    Spring stiff;
    for (int i = 0; i < 20; ++i)
        stiff.Update(10.0f, 50.0f, 1.0f, 1.0f); // huge dt stays stable
    XG_CHECK(stiff.Value == stiff.Value && Abs(stiff.Value - 10.0f) < 1.0f);

    SpringVec3 sv;
    for (int i = 0; i < 120; ++i)
        sv.UpdateCritical(Vec3(1.0f, 2.0f, 3.0f), 0.1f, 1.0f / 60.0f);
    XG_CHECK_VEC3(sv.Value, Vec3(1.0f, 2.0f, 3.0f), 1e-3f);

    // RotateTowards
    Quat q0 = Quat();
    Quat q1 = Quat::FromAxisAngle(Vec3::UnitY(), DegToRad(90.0f));
    Quat step = RotateTowards(q0, q1, DegToRad(30.0f));
    XG_CHECK_NEAR(q0.Angle(step), DegToRad(30.0f), 1e-4f);
    XG_CHECK(RotateTowards(q0, q1, DegToRad(120.0f)) == q1);

    Vec3 dir = RotateTowards(Vec3(2.0f, 0.0f, 0.0f), Vec3(0.0f, 0.0f, 4.0f), DegToRad(45.0f), 1.0f);
    XG_CHECK_NEAR(dir.Length(), 3.0f, 1e-4f);
    XG_CHECK_NEAR(acosf(dir.Normalized().Dot(Vec3::UnitX())), DegToRad(45.0f), 1e-4f);
    Vec3 opposite = RotateTowards(Vec3(1.0f, 0.0f, 0.0f), Vec3(-1.0f, 0.0f, 0.0f), DegToRad(90.0f), 0.0f);
    XG_CHECK_NEAR(opposite.Dot(Vec3::UnitX()), 0.0f, 1e-4f);
}

//============================================================
// Easing
//============================================================
static void TestEasing()
{
    for (int i = 0; i < static_cast<int>(EaseType::Count); ++i)
    {
        EaseType e = static_cast<EaseType>(i);
        XG_CHECK_NEAR(Ease(e, 0.0f), 0.0f, 1e-5f);
        XG_CHECK_NEAR(Ease(e, 1.0f), 1.0f, 1e-5f);
    }

    // Monotonic curves (everything except Back / Elastic / Bounce)
    const EaseType monotonic[] = {
        EaseType::Linear, EaseType::InQuad, EaseType::OutQuad, EaseType::InOutQuad,
        EaseType::InCubic, EaseType::OutCubic, EaseType::InOutCubic, EaseType::InQuart,
        EaseType::OutQuart, EaseType::InOutQuart, EaseType::InQuint, EaseType::OutQuint,
        EaseType::InOutQuint, EaseType::InSine, EaseType::OutSine, EaseType::InOutSine,
        EaseType::InExpo, EaseType::OutExpo, EaseType::InOutExpo, EaseType::InCirc,
        EaseType::OutCirc, EaseType::InOutCirc };
    for (EaseType e : monotonic)
    {
        float prev = 0.0f;
        bool ok = true;
        for (int s = 1; s <= 100; ++s)
        {
            float v = Ease(e, s / 100.0f);
            if (v < prev - 1e-6f) ok = false;
            prev = v;
        }
        XG_CHECK(ok);
    }

    XG_CHECK(ease::InBack(0.2f) < 0.0f);       // anticipation
    XG_CHECK(ease::OutBack(0.8f) > 1.0f);      // overshoot
    XG_CHECK_NEAR(ease::InOutQuad(0.5f), 0.5f, 1e-6f);
    XG_CHECK_NEAR(Tween(10.0f, 20.0f, 0.5f, EaseType::Linear), 15.0f, 1e-5f);

    // GOLDEN
    XG_CHECK_NEAR(Ease(EaseType::OutBounce, 0.3f), 0.680625081f, 1e-6f);
    XG_CHECK_NEAR(Ease(EaseType::InOutBack, 0.7f), 1.07883346f, 1e-6f);
    XG_CHECK_NEAR(Ease(EaseType::OutElastic, 0.2f), 1.125f, 1e-5f);
}

//============================================================
// Golden values shared with the managed suite
//============================================================
static void TestGolden()
{
    // GOLDEN
    Pcg32 rng(42u, 54u);
    for (int i = 0; i < 6; ++i)
        rng.NextUInt();
    const uint32_t bounded[6] = { 74u, 50u, 89u, 97u, 19u, 11u };
    for (uint32_t expectedValue : bounded)
        XG_CHECK(rng.NextUInt(100u) == expectedValue);
    XG_CHECK_NEAR(rng.NextFloat(), 0.927618504f, 1e-7f);
    XG_CHECK_NEAR(rng.NextFloat(), 0.219272852f, 1e-7f);
    XG_CHECK_NEAR(rng.NextFloat(), 0.170426548f, 1e-7f);

    XG_CHECK(Hash32(0u) == 0x07bb2fe2u);
    XG_CHECK(Hash32(1u) == 0xa8beea3cu);
    XG_CHECK(Hash32(2u) == 0x7a7ecc88u);
    XG_CHECK(Hash(3, -7, 11, 99u) == 0xbb51bf37u);

    float v = 0.0f;
    XG_CHECK_NEAR(SmoothDamp(0.0f, 10.0f, v, 0.3f, 1.0f / 60.0f), 0.0559206009f, 1e-6f);
    XG_CHECK_NEAR(v, 6.6293869f, 1e-5f);

    Spring s;
    s.UpdateCritical(10.0f, 0.2f, 0.1f);
    XG_CHECK_NEAR(s.Value, 1.5341444f, 1e-5f);
    XG_CHECK_NEAR(s.Velocity, 24.0210762f, 1e-4f);

    Color hsv = Color::FromHSV(0.3f, 0.6f, 0.8f);
    XG_CHECK_NEAR(hsv.r, 0.415999979f, 1e-6f);
    XG_CHECK_NEAR(hsv.g, 0.800000012f, 1e-6f);
    XG_CHECK_NEAR(hsv.b, 0.319999993f, 1e-6f);
}

//============================================================
// Random
//============================================================
static void TestRandom()
{
    // GOLDEN: reference PCG32 output (pcg32-demo, seed 42 / stream 54)
    Pcg32 rng(42u, 54u);
    const uint32_t reference[6] = { 0xa15c02b7u, 0x7b47f409u, 0xba1d3330u, 0x83d2f293u, 0xbfa4784bu, 0xcbed606eu };
    for (uint32_t expectedValue : reference)
        XG_CHECK(rng.NextUInt() == expectedValue);

    Pcg32 a(7u), b(7u), c(8u);
    XG_CHECK(a.NextUInt() == b.NextUInt());
    XG_CHECK(a.NextUInt() != c.NextUInt());

    Pcg32 r(123u);
    bool boundedOk = true, rangeOk = true, floatOk = true, sphereOk = true, coneOk = true, triOk = true;
    int counts[4] = {};
    for (int i = 0; i < 10000; ++i)
    {
        if (r.NextUInt(7u) >= 7u) boundedOk = false;
        int v = r.Range(-3, 3);
        if (v < -3 || v >= 3) rangeOk = false;
        float fv = r.NextFloat();
        if (fv < 0.0f || fv >= 1.0f) floatOk = false;
        if (Abs(r.OnUnitSphere().Length() - 1.0f) > 1e-4f) sphereOk = false;
        Vec3 d = r.InCone(Vec3::UnitZ(), DegToRad(20.0f));
        if (acosf(Clamp(d.Dot(Vec3::UnitZ()), -1.0f, 1.0f)) > DegToRad(20.0f) + 1e-3f) coneOk = false;
        Vec3 pt = r.InTriangle(Vec3(0.0f), Vec3(1.0f, 0.0f, 0.0f), Vec3(0.0f, 1.0f, 0.0f));
        if (pt.x < -1e-6f || pt.y < -1e-6f || pt.x + pt.y > 1.0f + 1e-5f) triOk = false;
        const float weights[4] = { 1.0f, 0.0f, 3.0f, -2.0f };
        counts[r.WeightedIndex(weights, 4)]++;
    }
    XG_CHECK(boundedOk);
    XG_CHECK(rangeOk);
    XG_CHECK(floatOk);
    XG_CHECK(sphereOk);
    XG_CHECK(coneOk);
    XG_CHECK(triOk);
    XG_CHECK(counts[1] == 0 && counts[3] == 0);
    XG_CHECK(counts[2] > 2 * counts[0]);
    XG_CHECK(r.WeightedIndex(nullptr, 0) == -1);

    XG_CHECK_NEAR(r.Rotation().Length(), 1.0f, 1e-4f);

    int items[10] = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };
    r.Shuffle(items, 10);
    int sum = 0, mask = 0;
    for (int it : items) { sum += it; mask |= 1 << it; }
    XG_CHECK(sum == 45 && mask == 0x3FF);

    double mean = 0.0;
    for (int i = 0; i < 20000; ++i)
        mean += r.Gaussian(5.0f, 2.0f);
    XG_CHECK_NEAR(mean / 20000.0, 5.0, 0.1);

    XG_CHECK(Hash(1, 2, 3) == Hash(1, 2, 3));
    XG_CHECK(Hash(1, 2, 3) != Hash(1, 2, 4));
    XG_CHECK(HashToFloat(0xFFFFFFFFu) < 1.0f);
}

//============================================================
// Integer vectors, color, rect
//============================================================
static void TestValueTypes()
{
    XG_CHECK(FloorDiv(-1, 16) == -1);
    XG_CHECK(FloorMod(-1, 16) == 15);
    XG_CHECK(FloorDiv(16, 16) == 1);
    XG_CHECK(FloorMod(-17, 16) == 15);
    XG_CHECK(Vec2Int(-1, 33).FloorDiv(16) == Vec2Int(-1, 2));
    XG_CHECK(Vec3Int::ManhattanDistance(Vec3Int(0, 0, 0), Vec3Int(1, -2, 3)) == 6);
    XG_CHECK(Vec3Int::ChebyshevDistance(Vec3Int(0, 0, 0), Vec3Int(1, -2, 3)) == 3);
    XG_CHECK(FloorToVec2Int(Vec2(-0.5f, 1.5f)) == Vec2Int(-1, 1));
    XG_CHECK(Vec3Int::RoundToInt(Vec3(1.5f, -1.5f, 0.4f)) == Vec3Int(2, -2, 0));

    // Color
    Color c(0.2f, 0.5f, 0.9f, 0.5f);
    XG_CHECK(c.ToSRGB().ToLinear().IsApproxEqual(c, 1e-5f));
    float h, s, v;
    c.ToHSV(h, s, v);
    XG_CHECK(Color::FromHSV(h, s, v, c.a).IsApproxEqual(c, 1e-5f));
    XG_CHECK(Color::FromHSV(0.0f, 1.0f, 1.0f) == Color::Red());
    Color32 c32(10, 20, 30, 40);
    XG_CHECK(c32.PackRGBA() == 0x0A141E28u);
    XG_CHECK(c32.PackABGR() == 0x281E140Au);
    XG_CHECK(Color32::UnpackRGBA(c32.PackRGBA()) == c32);
    XG_CHECK(Color32::UnpackABGR(c32.PackABGR()) == c32);
    XG_CHECK(Color::FromColor32(c32).ToColor32() == c32);
    XG_CHECK(Color(1.5f, -1.0f, 0.5f, 1.0f).ToColor32() == Color32(255, 0, 128, 255));
    XG_CHECK_NEAR(Color::White().Luminance(), 1.0f, 1e-5f);

    // Rect
    Rect r1 = Rect::FromXYWH(0.0f, 0.0f, 10.0f, 10.0f);
    Rect r2 = Rect::FromXYWH(5.0f, 5.0f, 10.0f, 10.0f);
    XG_CHECK(r1.Overlaps(r2));
    XG_CHECK(r1.Intersection(r2) == Rect::FromXYWH(5.0f, 5.0f, 5.0f, 5.0f));
    XG_CHECK(!r1.Intersection(Rect::FromXYWH(20.0f, 20.0f, 1.0f, 1.0f)).IsValid());
    XG_CHECK(r1.NormalizedToPoint(Vec2(0.25f, 0.5f)) == Vec2(2.5f, 5.0f));
    XG_CHECK(r1.PointToNormalized(Vec2(2.5f, 5.0f)) == Vec2(0.25f, 0.5f));
    RectInt ri = RectInt::FromXYWH(0, 0, 4, 4);
    XG_CHECK(ri.Contains(Vec2Int(3, 3)) && !ri.Contains(Vec2Int(4, 0)));
    XG_CHECK(!ri.Overlaps(RectInt::FromXYWH(4, 0, 2, 2)));
}

//============================================================
// Matrices
//============================================================
// The way the engine reads a transform back (TransformSystemImpl). An optimised build loses x and y here when the compiler
// assumes that DirectXMath's stores can't change floats (see -fno-strict-aliasing in the root CMakeLists.txt).
struct StoredTransform
{
    float Position[3];
    float Scale[3];
};

static StoredTransform ReadTransform(const Mat4x4& matrix)
{
    Vec3 scale;
    Quat rotation;
    Vec3 translation;
    matrix.Decompose(scale, rotation, translation);
    return { { translation.x, translation.y, translation.z }, { scale.x, scale.y, scale.z } };
}

static void TestMatrices()
{
    const StoredTransform stored = ReadTransform(Mat4x4::Scaling(2.0f, 3.0f, 4.0f) * Mat4x4::Translation(5.0f, 7.0f, -12.0f));
    XG_CHECK_VEC3(Vec3(stored.Position[0], stored.Position[1], stored.Position[2]), Vec3(5.0f, 7.0f, -12.0f), 1e-5f);
    XG_CHECK_VEC3(Vec3(stored.Scale[0], stored.Scale[1], stored.Scale[2]), Vec3(2.0f, 3.0f, 4.0f), 1e-5f);

    Quat q = Quat::FromAxisAngle(Vec3(1.0f, 2.0f, 3.0f), 0.8f);
    Mat3x3 rot = Mat3x3::FromQuat(q);
    Vec3 v(0.3f, -1.2f, 2.0f);
    XG_CHECK_VEC3(rot.Transform(v), q.RotateVector(v), 1e-5f);
    XG_CHECK_VEC3(rot.Transform(v), Mat4x4::RotationQuaternion(q).TransformDirection(v), 1e-5f);
    XG_CHECK(rot.ToQuat().IsApproxEqual(q, 1e-5f) || rot.ToQuat().IsApproxEqual(-q, 1e-5f));
    XG_CHECK_NEAR(rot.Determinant(), 1.0f, 1e-5f);

    Mat3x3 m(2.0f, 1.0f, 0.0f, 0.0f, 3.0f, 1.0f, 1.0f, 0.0f, 4.0f);
    XG_CHECK((m * m.Inverse()).IsApproxEqual(Mat3x3::Identity(), 1e-5f));
    Mat3x3 singular = Mat3x3::Zero();
    Mat3x3 out;
    XG_CHECK(!singular.Inverse(out));

    Vec3 a(1.0f, 2.0f, 3.0f), b(-2.0f, 0.5f, 4.0f);
    XG_CHECK_VEC3(Mat3x3::Skew(a).Transform(b), a.Cross(b), 1e-5f);
    XG_CHECK_NEAR(Mat3x3::OuterProduct(a, b).m[1][2], a.y * b.z, 1e-6f);

    // Normal matrix keeps normals perpendicular under non-uniform scale
    Mat4x4 world = Mat4x4::Scaling(1.0f, 4.0f, 1.0f);
    Vec3 tangent = Vec3(1.0f, 1.0f, 0.0f);
    Vec3 normal = Vec3(1.0f, -1.0f, 0.0f);
    Vec3 tw = world.TransformDirection(tangent);
    Vec3 nw = Mat3x3::NormalMatrix(world).Transform(normal);
    XG_CHECK_NEAR(tw.Dot(nw), 0.0f, 1e-5f);

    // Mat3x2 / Transform2D
    Mat3x2 trs = Mat3x2::TRS(Vec2(3.0f, -2.0f), 0.6f, Vec2(2.0f, 0.5f));
    XG_CHECK((trs * trs.Inverse()).IsApproxEqual(Mat3x2::Identity(), 1e-5f));
    Vec2 sc, tr;
    float ro;
    trs.Decompose(sc, ro, tr);
    XG_CHECK_NEAR(sc.x, 2.0f, 1e-5f);
    XG_CHECK_NEAR(sc.y, 0.5f, 1e-5f);
    XG_CHECK_NEAR(ro, 0.6f, 1e-5f);
    XG_CHECK_NEAR(tr.x, 3.0f, 1e-5f);
    XG_CHECK(Mat3x2::Rotation(HALF_PI).TransformPoint(Vec2(1.0f, 0.0f)).y > 0.999f); // CCW

    Transform2D parent(Vec2(10.0f, 0.0f), HALF_PI, Vec2(2.0f, 2.0f));
    Transform2D child(Vec2(1.0f, 0.0f));
    Vec2 viaCombine = parent.Combine(child).TransformPoint(Vec2(0.0f, 0.0f));
    Vec2 viaChain = parent.TransformPoint(child.TransformPoint(Vec2(0.0f, 0.0f)));
    XG_CHECK_NEAR(viaCombine.x, viaChain.x, 1e-4f);
    XG_CHECK_NEAR(viaCombine.y, viaChain.y, 1e-4f);
    XG_CHECK_NEAR(viaChain.y, 2.0f, 1e-4f);
    Vec2 back = parent.InverseTransformPoint(parent.TransformPoint(Vec2(3.0f, 4.0f)));
    XG_CHECK_NEAR(back.x, 3.0f, 1e-4f);
    XG_CHECK_NEAR(back.y, 4.0f, 1e-4f);
}

//============================================================
// Geometry
//============================================================
static void TestGeometry()
{
    // Closest points
    float t;
    XG_CHECK_VEC3(ClosestPointOnSegment(Vec3(0.5f, 1.0f, 0.0f), Vec3(0.0f), Vec3(1.0f, 0.0f, 0.0f), &t), Vec3(0.5f, 0.0f, 0.0f), 1e-6f);
    XG_CHECK_NEAR(t, 0.5f, 1e-6f);
    XG_CHECK_VEC3(ClosestPointOnSegment(Vec3(-3.0f, 0.0f, 0.0f), Vec3(0.0f), Vec3(1.0f, 0.0f, 0.0f)), Vec3(0.0f), 1e-6f);

    float s, u;
    Vec3 c1, c2;
    float d2 = ClosestPointsSegmentSegment(Vec3(-1.0f, 0.0f, 0.0f), Vec3(1.0f, 0.0f, 0.0f),
        Vec3(0.0f, -1.0f, 2.0f), Vec3(0.0f, 1.0f, 2.0f), s, u, c1, c2);
    XG_CHECK_NEAR(d2, 4.0f, 1e-5f);
    XG_CHECK_NEAR(s, 0.5f, 1e-5f);
    XG_CHECK_NEAR(u, 0.5f, 1e-5f);

    Triangle tri(Vec3(0.0f), Vec3(1.0f, 0.0f, 0.0f), Vec3(0.0f, 1.0f, 0.0f));
    XG_CHECK_VEC3(ClosestPointOnTriangle(Vec3(0.2f, 0.2f, 5.0f), tri), Vec3(0.2f, 0.2f, 0.0f), 1e-6f);   // face
    XG_CHECK_VEC3(ClosestPointOnTriangle(Vec3(-1.0f, -1.0f, 0.0f), tri), Vec3(0.0f), 1e-6f);             // vertex
    XG_CHECK_VEC3(ClosestPointOnTriangle(Vec3(1.0f, 1.0f, 0.0f), tri), Vec3(0.5f, 0.5f, 0.0f), 1e-6f);   // edge
    Vec3 bary = tri.Barycentric(Vec3(0.25f, 0.25f, 0.0f));
    XG_CHECK_VEC3(bary, Vec3(0.5f, 0.25f, 0.25f), 1e-6f);

    OBB rotated(Vec3(0.0f), Vec3(1.0f), Quat::FromAxisAngle(Vec3::UnitZ(), QUARTER_PI));
    Vec3 q = ClosestPointOnOBB(Vec3(5.0f, 0.0f, 0.0f), rotated);
    XG_CHECK_NEAR(q.x, constants::SQRT_2, 1e-5f); // corner points along +x after 45 degree rotation
    XG_CHECK(rotated.Contains(Vec3(1.3f, 0.0f, 0.0f)));
    XG_CHECK(!rotated.Contains(Vec3(1.0f, 1.0f, 0.0f)));
    AABB rb = rotated.ToAABB();
    XG_CHECK_NEAR(rb.max.x, constants::SQRT_2, 1e-5f);

    Capsule cap(Vec3(0.0f, -1.0f, 0.0f), Vec3(0.0f, 1.0f, 0.0f), 0.5f);
    XG_CHECK_VEC3(ClosestPointOnCapsule(Vec3(3.0f, 0.0f, 0.0f), cap), Vec3(0.5f, 0.0f, 0.0f), 1e-6f);
    XG_CHECK_VEC3(ClosestPointOnCapsule(Vec3(0.1f, 0.0f, 0.0f), cap), Vec3(0.1f, 0.0f, 0.0f), 1e-6f);

    // Overlaps
    XG_CHECK(Intersects(Sphere(Vec3(0.9f, 0.0f, 0.0f), 0.5f), cap));
    XG_CHECK(!Intersects(Sphere(Vec3(1.1f, 0.0f, 0.0f), 0.5f), cap));
    XG_CHECK(Intersects(cap, Capsule(Vec3(0.9f, 0.0f, -1.0f), Vec3(0.9f, 0.0f, 1.0f), 0.5f)));
    XG_CHECK(!Intersects(cap, Capsule(Vec3(1.1f, 0.0f, -1.0f), Vec3(1.1f, 0.0f, 1.0f), 0.5f)));
    XG_CHECK(Intersects(Sphere(Vec3(0.1f, 0.1f, 0.4f), 0.5f), tri));
    XG_CHECK(!Intersects(Sphere(Vec3(0.1f, 0.1f, 0.6f), 0.5f), tri));

    // OBB vs OBB separating axis test
    OBB unit(Vec3(0.0f), Vec3(1.0f), Quat());
    XG_CHECK(Intersects(unit, OBB(Vec3(1.9f, 0.0f, 0.0f), Vec3(1.0f), Quat())));                  // overlapping
    XG_CHECK(Intersects(unit, OBB(Vec3(2.0f, 0.0f, 0.0f), Vec3(1.0f), Quat())));                  // touching
    XG_CHECK(!Intersects(unit, OBB(Vec3(2.1f, 0.0f, 0.0f), Vec3(1.0f), Quat())));                 // separated
    Quat r45 = Quat::FromAxisAngle(Vec3::UnitZ(), QUARTER_PI);
    OBB diag(Vec3(1.9f, 1.9f, 0.0f), Vec3(1.0f), r45);
    XG_CHECK(unit.ToAABB().Intersects(diag.ToAABB()));                                             // AABBs overlap...
    XG_CHECK(!Intersects(unit, diag));                                                             // ...but the boxes don't
    XG_CHECK(Intersects(unit, OBB(Vec3(2.3f, 0.0f, 0.0f), Vec3(1.0f), r45)));                     // rotated corner pokes in
    XG_CHECK(!Intersects(AABB(Vec3(-1.0f), Vec3(1.0f)), diag));
    XG_CHECK(Intersects(Sphere(Vec3(1.8f, 0.0f, 0.0f), 0.5f), rotated));

    // Plane classification
    Plane ground = Plane::FromPointNormal(Vec3(0.0f), Vec3::UnitY());
    XG_CHECK(Classify(ground, Sphere(Vec3(0.0f, 2.0f, 0.0f), 1.0f)) == PlaneSide::Front);
    XG_CHECK(Classify(ground, Sphere(Vec3(0.0f, -2.0f, 0.0f), 1.0f)) == PlaneSide::Back);
    XG_CHECK(Classify(ground, AABB(Vec3(-1.0f), Vec3(1.0f))) == PlaneSide::Intersecting);
    XG_CHECK(Classify(ground, OBB(Vec3(0.0f, 1.3f, 0.0f), Vec3(1.0f), r45)) == PlaneSide::Intersecting);
    XG_CHECK(Classify(ground, OBB(Vec3(0.0f, 1.5f, 0.0f), Vec3(1.0f), r45)) == PlaneSide::Front);
    XG_CHECK_NEAR(Plane(Vec3(0.0f, 2.0f, 0.0f), -4.0f).Distance(Vec3(0.0f, 5.0f, 0.0f)), 3.0f, 1e-6f);

    // Ray casts
    float hitT;
    XG_CHECK(Raycast(Ray(Vec3(-5.0f, 0.0f, 0.0f), Vec3::UnitX()), rotated, hitT));
    XG_CHECK_NEAR(hitT, 5.0f - constants::SQRT_2, 1e-4f);
    XG_CHECK(!Raycast(Ray(Vec3(-5.0f, 3.0f, 0.0f), Vec3::UnitX()), rotated, hitT));
    XG_CHECK(Raycast(Ray(Vec3(-5.0f, 0.0f, 0.0f), Vec3::UnitX()), cap, hitT));
    XG_CHECK_NEAR(hitT, 4.5f, 1e-4f);
    XG_CHECK(Raycast(Ray(Vec3(0.0f, 5.0f, 0.0f), -Vec3::UnitY()), cap, hitT));
    XG_CHECK_NEAR(hitT, 3.5f, 1e-4f);
    XG_CHECK(Raycast(Ray(Vec3(0.0f, 0.0f, 0.0f), Vec3::UnitX()), cap, hitT));
    XG_CHECK_NEAR(hitT, 0.0f, 1e-6f);
    XG_CHECK(!Raycast(Ray(Vec3(-5.0f, 0.0f, 0.0f), -Vec3::UnitX()), cap, hitT));

    // Sweeps
    SweepHit hit;
    XG_CHECK(Sweep(Sphere(Vec3(0.0f), 1.0f), Vec3(10.0f, 0.0f, 0.0f), Sphere(Vec3(5.0f, 0.0f, 0.0f), 1.0f), hit));
    XG_CHECK_NEAR(hit.t, 0.3f, 1e-5f);
    XG_CHECK_VEC3(hit.normal, Vec3(-1.0f, 0.0f, 0.0f), 1e-5f);
    XG_CHECK_VEC3(hit.point, Vec3(4.0f, 0.0f, 0.0f), 1e-5f);
    XG_CHECK(!Sweep(Sphere(Vec3(0.0f), 1.0f), Vec3(2.0f, 0.0f, 0.0f), Sphere(Vec3(5.0f, 0.0f, 0.0f), 1.0f), hit));
    XG_CHECK(!Sweep(Sphere(Vec3(0.0f), 1.0f), Vec3(-10.0f, 0.0f, 0.0f), Sphere(Vec3(5.0f, 0.0f, 0.0f), 1.0f), hit));

    XG_CHECK(Sweep(Sphere(Vec3(0.0f, 5.0f, 0.0f), 1.0f), Vec3(0.0f, -10.0f, 0.0f), ground, hit));
    XG_CHECK_NEAR(hit.t, 0.4f, 1e-5f);
    XG_CHECK_VEC3(hit.point, Vec3(0.0f), 1e-5f);
    XG_CHECK(!Sweep(Sphere(Vec3(0.0f, 5.0f, 0.0f), 1.0f), Vec3(0.0f, 10.0f, 0.0f), ground, hit));

    AABB cube(Vec3(-1.0f), Vec3(1.0f));
    XG_CHECK(Sweep(Sphere(Vec3(5.0f, 0.0f, 0.0f), 0.5f), Vec3(-10.0f, 0.0f, 0.0f), cube, hit));     // face
    XG_CHECK_NEAR(hit.t, 0.35f, 1e-5f);
    XG_CHECK_VEC3(hit.normal, Vec3(1.0f, 0.0f, 0.0f), 1e-5f);
    XG_CHECK(Sweep(Sphere(Vec3(5.0f, 5.0f, 0.0f), 0.5f), Vec3(-10.0f, -10.0f, 0.0f), cube, hit));   // edge
    XG_CHECK_NEAR(hit.t, (5.0f - (1.0f + 0.5f * constants::INV_SQRT_2)) / 10.0f, 1e-4f);
    XG_CHECK(Sweep(Sphere(Vec3(5.0f, 5.0f, 5.0f), 0.5f), Vec3(-10.0f, -10.0f, -10.0f), cube, hit)); // vertex
    XG_CHECK_NEAR(hit.t, (5.0f - (1.0f + 0.5f * constants::INV_SQRT_3)) / 10.0f, 1e-4f);
    XG_CHECK(!Sweep(Sphere(Vec3(5.0f, 3.0f, 0.0f), 0.5f), Vec3(-10.0f, 0.0f, 0.0f), cube, hit));    // misses

    XG_CHECK(Sweep(AABB(Vec3(0.0f), Vec3(1.0f)), Vec3(10.0f, 0.0f, 0.0f), AABB(Vec3(5.0f, 0.0f, 0.0f), Vec3(6.0f, 1.0f, 1.0f)), hit));
    XG_CHECK_NEAR(hit.t, 0.4f, 1e-5f);
    XG_CHECK_VEC3(hit.normal, Vec3(-1.0f, 0.0f, 0.0f), 1e-6f);
    XG_CHECK(!Sweep(AABB(Vec3(0.0f), Vec3(1.0f)), Vec3(10.0f, 0.0f, 0.0f), AABB(Vec3(5.0f, 2.0f, 0.0f), Vec3(6.0f, 3.0f, 1.0f)), hit));

    // 2D
    Vec2 ip;
    XG_CHECK(SegmentIntersect2D(Vec2(0.0f, 0.0f), Vec2(1.0f, 1.0f), Vec2(0.0f, 1.0f), Vec2(1.0f, 0.0f), &ip));
    XG_CHECK_NEAR(ip.x, 0.5f, 1e-6f);
    XG_CHECK(!SegmentIntersect2D(Vec2(0.0f, 0.0f), Vec2(1.0f, 0.0f), Vec2(0.0f, 1.0f), Vec2(1.0f, 1.0f)));
    const Vec2 uShape[] = { Vec2(0.0f, 0.0f), Vec2(3.0f, 0.0f), Vec2(3.0f, 3.0f), Vec2(2.0f, 3.0f),
                            Vec2(2.0f, 1.0f), Vec2(1.0f, 1.0f), Vec2(1.0f, 3.0f), Vec2(0.0f, 3.0f) };
    XG_CHECK(PointInPolygon(uShape, 8, Vec2(0.5f, 2.0f)));
    XG_CHECK(!PointInPolygon(uShape, 8, Vec2(1.5f, 2.0f))); // inside the notch
    XG_CHECK(PointInPolygon(uShape, 8, Vec2(1.5f, 0.5f)));
    XG_CHECK(PointInTriangle2D(Vec2(0.2f, 0.2f), Vec2(0.0f, 0.0f), Vec2(1.0f, 0.0f), Vec2(0.0f, 1.0f)));
    XG_CHECK(!PointInTriangle2D(Vec2(0.8f, 0.8f), Vec2(0.0f, 0.0f), Vec2(1.0f, 0.0f), Vec2(0.0f, 1.0f)));
    XG_CHECK(Intersects(Circle(Vec2(0.0f, 0.0f), 1.0f), Circle(Vec2(1.9f, 0.0f), 1.0f)));
    XG_CHECK(Intersects(Circle(Vec2(-0.5f, 5.0f), 1.0f), Rect::FromXYWH(0.0f, 0.0f, 10.0f, 10.0f)));
    XG_CHECK(!Intersects(Circle(Vec2(-1.5f, 5.0f), 1.0f), Rect::FromXYWH(0.0f, 0.0f, 10.0f, 10.0f)));
}

static void CheckQuatSame(const Quat& a, const Quat& b, float eps, int line)
{
    ++verify::_counts.Checks;
    if (1.0f - Abs(a.Normalized().Dot(b.Normalized())) > eps)
    {
        ++verify::_counts.Failures;
        printf("FAIL line %d: rotation (%.6f, %.6f, %.6f, %.6f) != (%.6f, %.6f, %.6f, %.6f)\n", line, a.x, a.y, a.z, a.w, b.x, b.y, b.z, b.w);
    }
}
#define XG_CHECK_SAME_ROTATION(a, b, eps) CheckQuatSame((a), (b), (eps), __LINE__)

//============================================================
// Quaternion and matrix additions
//============================================================
static void TestRotations()
{
    Pcg32 rng(31u);
    for (int i = 0; i < 200; ++i)
    {
        Vec3 euler = rng.Range(Vec3(-1.4f, -3.0f, -3.0f), Vec3(1.4f, 3.0f, 3.0f));
        for (int o = 0; o <= static_cast<int>(EulerOrder::ZYX); ++o)
        {
            EulerOrder order = static_cast<EulerOrder>(o);
            Quat q = Quat::FromEuler(euler, order);
            XG_CHECK_SAME_ROTATION(Quat::FromEuler(q.ToEuler(order), order), q, 1e-5f);
        }
        Quat def = Quat::FromEuler(euler);
        XG_CHECK_SAME_ROTATION(def, Quat::FromEuler(euler, EulerOrder::ZXY), 1e-5f);
        Quat roll = Quat::FromAxisAngle(Vec3(0.0f, 0.0f, 1.0f), euler.z);
        Quat pitch = Quat::FromAxisAngle(Vec3(1.0f, 0.0f, 0.0f), euler.x);
        Quat yaw = Quat::FromAxisAngle(Vec3(0.0f, 1.0f, 0.0f), euler.y);
        XG_CHECK_SAME_ROTATION(def, yaw * pitch * roll, 1e-5f);

        Vec3 f = rng.OnUnitSphere();
        Vec3 up = rng.OnUnitSphere();
        XG_CHECK_VEC3(Quat::LookRotation(f, up).Forward(), f, 1e-4f);
        Vec3 g = rng.OnUnitSphere();
        XG_CHECK_VEC3(Quat::FromToRotation(f, g).RotateVector(f), g, 1e-4f);

        Quat q = rng.Rotation();
        Quat swing, twist;
        q.SwingTwist(up, swing, twist);
        XG_CHECK_SAME_ROTATION(swing * twist, q, 1e-5f);
        XG_CHECK_NEAR(Vec3(swing.x, swing.y, swing.z).Dot(up), 0.0f, 1e-5f);
        XG_CHECK_SAME_ROTATION(Quat::Exp(Quat::Log(q)), q, 1e-5f);

        Quat r = rng.Rotation();
        Quat a = Quat::SquadIntermediate(rng.Rotation(), q, r);
        Quat b = Quat::SquadIntermediate(q, r, rng.Rotation());
        XG_CHECK_SAME_ROTATION(Quat::Squad(q, a, b, r, 0.0f), q, 1e-5f);
        XG_CHECK_SAME_ROTATION(Quat::Squad(q, a, b, r, 1.0f), r, 1e-5f);

        Vec3 t = rng.Range(Vec3(-5.0f), Vec3(5.0f));
        Vec3 s = rng.Range(Vec3(0.5f), Vec3(2.0f));
        Vec3 p = rng.Range(Vec3(-5.0f), Vec3(5.0f));
        Mat4x4 trs = Mat4x4::TRS(t, q, s);
        Mat4x4 composed = Mat4x4::Scaling(s) * Mat4x4::RotationQuaternion(q) * Mat4x4::Translation(t);
        XG_CHECK(trs.IsApproxEqual(composed, 1e-4f));
        XG_CHECK_SAME_ROTATION(Quat::FromRotationMatrix(trs), q, 1e-5f);
        Transform tr(t, q, s);
        XG_CHECK_VEC3(tr.TransformPoint(p), trs.TransformPoint(p), 1e-4f);
        XG_CHECK_VEC3(tr.InverseTransformPoint(tr.TransformPoint(p)), p, 1e-4f);

        Vec3 n = rng.OnUnitSphere();
        Vec3 tb, bb;
        Vec3::OrthonormalBasis(n, tb, bb);
        XG_CHECK_NEAR(tb.Dot(n), 0.0f, 1e-5f);
        XG_CHECK_NEAR(bb.Dot(n), 0.0f, 1e-5f);
        XG_CHECK_NEAR(tb.Dot(bb), 0.0f, 1e-5f);
        XG_CHECK_VEC3(tb.Cross(bb), n, 1e-4f);
    }
}

//============================================================
// Projections and camera math
//============================================================
static void TestCameraMath()
{
    const float fov = 1.1f, aspect = 1.5f, zn = 0.1f, zf = 400.0f;
    XG_CHECK_NEAR(Mat4x4::PerspectiveFovLH(fov, aspect, zn, zf).TransformCoord(Vec3(0.0f, 0.0f, zn)).z, 0.0f, 1e-5f);
    XG_CHECK_NEAR(Mat4x4::PerspectiveFovLH(fov, aspect, zn, zf).TransformCoord(Vec3(0.0f, 0.0f, zf)).z, 1.0f, 1e-5f);
    XG_CHECK_NEAR(Mat4x4::PerspectiveFovReversedZLH(fov, aspect, zn, zf).TransformCoord(Vec3(0.0f, 0.0f, zn)).z, 1.0f, 1e-5f);
    XG_CHECK_NEAR(Mat4x4::PerspectiveFovReversedZLH(fov, aspect, zn, zf).TransformCoord(Vec3(0.0f, 0.0f, zf)).z, 0.0f, 1e-5f);
    XG_CHECK_NEAR(Mat4x4::PerspectiveFovReversedZRH(fov, aspect, zn, zf).TransformCoord(Vec3(0.0f, 0.0f, -zn)).z, 1.0f, 1e-5f);
    XG_CHECK_NEAR(Mat4x4::PerspectiveInfiniteLH(fov, aspect, zn).TransformCoord(Vec3(0.0f, 0.0f, zn)).z, 0.0f, 1e-5f);
    XG_CHECK_NEAR(Mat4x4::PerspectiveInfiniteRH(fov, aspect, zn).TransformCoord(Vec3(0.0f, 0.0f, -zn)).z, 0.0f, 1e-5f);
    XG_CHECK_NEAR(Mat4x4::PerspectiveInfiniteReversedZLH(fov, aspect, zn).TransformCoord(Vec3(0.0f, 0.0f, zn)).z, 1.0f, 1e-5f);

    Mat4x4 view = Mat4x4::LookAtLH(Vec3(2.0f, 3.0f, -8.0f), Vec3(0.0f), Vec3(0.0f, 1.0f, 0.0f));
    Viewport vp(0.0f, 0.0f, 1280.0f, 720.0f);
    Mat4x4 viewProj = view * Mat4x4::PerspectiveFovReversedZLH(fov, vp.AspectRatio(), zn, zf);
    Mat4x4 inv = viewProj.Inverse();
    DepthConvention depth{ Frustum::DepthRange::ZeroToOne, true };
    Pcg32 rng(12u);
    for (int i = 0; i < 50; ++i)
    {
        Vec3 w = rng.Range(Vec3(-3.0f), Vec3(3.0f));
        Vec3 screen;
        XG_CHECK(WorldToScreen(w, viewProj, vp, screen, depth));
        XG_CHECK_VEC3(ScreenToWorld(screen, inv, vp, depth), w, 2e-2f);
        Ray ray = ScreenPointToRay(Vec2(screen.x, screen.y), inv, vp, depth);
        XG_CHECK((ClosestPointOnRay(w, ray) - w).Length() < 2e-2f);
    }
    Vec3 behind;
    XG_CHECK(!WorldToScreen(Vec3(2.0f, 3.0f, -20.0f), viewProj, vp, behind, depth));

    Vec3 corners[8];
    FrustumCorners(inv, corners, depth);
    Vec3 eyeFwd = (Vec3(0.0f) - Vec3(2.0f, 3.0f, -8.0f)).Normalized();
    XG_CHECK_NEAR((corners[0] - Vec3(2.0f, 3.0f, -8.0f)).Dot(eyeFwd), zn, 1e-3f);
    XG_CHECK_NEAR((corners[7] - Vec3(2.0f, 3.0f, -8.0f)).Dot(eyeFwd), zf, 0.5f);
    XG_CHECK_NEAR(HorizontalFov(VerticalFov(1.2f, 1.5f), 1.5f), 1.2f, 1e-5f);
}

//============================================================
// Curves, noise, packing
//============================================================
static void TestCurvesNoisePack()
{
    CurveKey keys[4] = { CurveKey(0.0f, 0.0f), CurveKey(1.0f, 2.0f), CurveKey(3.0f, -1.0f), CurveKey(4.0f, 0.5f) };
    SmoothCurveTangents(keys, 4);
    for (const CurveKey& k : keys)
        XG_CHECK_NEAR(EvaluateCurve(keys, 4, k.time), k.value, 1e-6f);
    XG_CHECK_NEAR(EvaluateCurve(keys, 4, 4.5f, CurveWrapMode::Clamp, CurveWrapMode::Loop), EvaluateCurve(keys, 4, 0.5f), 1e-5f);
    XG_CHECK_NEAR(EvaluateCurve(keys, 4, 5.0f, CurveWrapMode::Clamp, CurveWrapMode::PingPong), EvaluateCurve(keys, 4, 3.0f), 1e-5f);
    XG_CHECK_NEAR(EvaluateCurve(keys, 4, -2.0f, CurveWrapMode::Linear), keys[0].inTangent * -2.0f, 1e-5f);

    Vec3 p0(0.0f), p1(1.0f, 2.0f, 0.0f), p2(3.0f, 2.0f, 0.0f), p3(4.0f, 0.0f, 0.0f);
    XG_CHECK_VEC3(BezierCubic(p0, p1, p2, p3, 1.0f), p3, 1e-6f);
    XG_CHECK_VEC3(CatmullRom(p0, p1, p2, p3, 0.0f), p1, 1e-6f);
    XG_CHECK_VEC3(CatmullRomCentripetal(p0, p1, p2, p3, 1.0f), p2, 1e-5f);
    ArcLengthTable<128> table;
    table.Build([](float t) { return Vec3(t * 10.0f, 0.0f, 0.0f); });
    XG_CHECK_NEAR(table.totalLength, 10.0f, 1e-4f);
    XG_CHECK_NEAR(table.DistanceToT(2.5f), 0.25f, 1e-4f);

    for (int type = 0; type < 4; ++type)
    {
        NoiseType nt = static_cast<NoiseType>(type);
        float lo = 1e9f, hi = -1e9f;
        Pcg32 rng(5u);
        for (int i = 0; i < 2000; ++i)
        {
            float x = rng.Range(-50.0f, 50.0f), y = rng.Range(-50.0f, 50.0f), z = rng.Range(-50.0f, 50.0f);
            float v = Noise(nt, x, y, z, 9u);
            XG_CHECK(v == Noise(nt, x, y, z, 9u));
            lo = Min(lo, Min(v, Noise(nt, x, y, 9u)));
            hi = Max(hi, Max(v, Noise(nt, x, y, 9u)));
        }
        XG_CHECK(lo >= -1.05f && hi <= 1.05f && hi - lo > 0.3f);
    }

    XG_CHECK(FloatToHalf(1.0f) == 0x3c00u);
    XG_CHECK(FloatToHalf(-2.0f) == 0xc000u);
    XG_CHECK(FloatToHalf(65504.0f) == 0x7bffu);
    XG_CHECK(FloatToHalf(1e6f) == 0x7c00u);
    XG_CHECK_NEAR(HalfToFloat(0x3555u), 0.333251953f, 1e-9f);
    for (int h = 0; h < 0x7c00; h += 3)
        XG_CHECK(FloatToHalf(HalfToFloat(static_cast<uint16_t>(h))) == h);

    Pcg32 rng(77u);
    for (int i = 0; i < 300; ++i)
    {
        Vec3 n = rng.OnUnitSphere();
        XG_CHECK_VEC3(UnpackOct32(PackOct32(n)), n, 1e-4f);
        Quat q = rng.Rotation();
        CheckQuatSame(UnpackQuatSmallest3(PackQuatSmallest3(q)), q, 2e-5f, __LINE__);
        Vec3 rgb = rng.Range(Vec3(0.0f), Vec3(50.0f));
        XG_CHECK_VEC3(UnpackR11G11B10F(PackR11G11B10F(rgb)), rgb, 50.0f * 0.035f);
        XG_CHECK_VEC3(UnpackRGBE(PackRGBE(rgb)), rgb, Max(rgb.x, Max(rgb.y, rgb.z)) / 100.0f);
    }
}

//============================================================
// 2D, dual quaternions, doubles, statistics, fitting
//============================================================
static void TestMathExtras()
{
    Mat2x2 m2 = Mat2x2::Rotation(0.6f) * Mat2x2::Scaling(Vec2(2.0f, 3.0f));
    XG_CHECK((m2 * m2.Inverse()).IsApproxEqual(Mat2x2::Identity(), 1e-5f));
    XG_CHECK_NEAR(Mat2x2::Rotation(0.6f).ToAngle(), 0.6f, 1e-6f);

    Sphere grown(Vec3::Zero(), 0.0f);
    grown.Encapsulate(Vec3(4.0f, 0.0f, 0.0f));
    XG_CHECK_NEAR(grown.radius, 2.0f, 1e-6f);
    XG_CHECK(grown.Contains(Vec3::Zero()) && grown.Contains(Vec3(4.0f, 0.0f, 0.0f)));
    Sphere empty = Sphere::Invalid();
    empty.Encapsulate(Vec3(1.0f, 2.0f, 3.0f));
    XG_CHECK(empty.radius == 0.0f && empty.center == Vec3(1.0f, 2.0f, 3.0f));

    Pcg32 rng(4242u);
    for (int i = 0; i < 50; ++i)
    {
        Quat q = rng.Rotation();
        Vec3 t = rng.Range(Vec3(-5.0f), Vec3(5.0f));
        Vec3 p = rng.Range(Vec3(-5.0f), Vec3(5.0f));
        DualQuat dq = DualQuat::FromRotationTranslation(q, t);
        XG_CHECK_VEC3(dq.Translation(), t, 1e-4f);
        XG_CHECK_VEC3(dq.TransformPoint(p), Mat4x4::TRS(t, q, Vec3::One()).TransformPoint(p), 1e-3f);
        XG_CHECK_VEC3(dq.Inverse().TransformPoint(dq.TransformPoint(p)), p, 1e-3f);
    }

    Vec3d far(1e7, -2e7, 3.5e6);
    Vec3d origin = Vec3d::SnapOrigin(far, 1024.0);
    Vec3 rel = (far + Vec3(0.125f, 0.25f, 0.5f)).ToRelative(origin);
    XG_CHECK((Vec3d::FromRelative(origin, rel) - (far + Vec3(0.125f, 0.25f, 0.5f))).Length() < 1e-6);

    RunningStats all, a, b;
    KahanSum kahan;
    MovingAverage<4> avg;
    for (int i = 1; i <= 10; ++i)
    {
        all.Add(i);
        (i <= 4 ? a : b).Add(i);
        kahan.Add(0.1);
        avg.Add(static_cast<float>(i));
    }
    a.Merge(b);
    XG_CHECK_NEAR(all.mean, 5.5, 1e-12);
    XG_CHECK_NEAR(all.Variance(), 8.25, 1e-12);
    XG_CHECK_NEAR(a.Variance(), all.Variance(), 1e-12);
    XG_CHECK_NEAR(kahan.Value(), 1.0, 1e-15);
    XG_CHECK_NEAR(avg.Average(), 8.5f, 1e-6f);
    float data[5] = { 9.0f, 1.0f, 5.0f, 3.0f, 7.0f };
    XG_CHECK_NEAR(Median(data, 5), 5.0f, 0.0f);

    Vec2 square[4] = { Vec2(0.0f, 0.0f), Vec2(2.0f, 0.0f), Vec2(2.0f, 2.0f), Vec2(0.0f, 2.0f) };
    XG_CHECK_NEAR(PolygonSignedArea(square, 4), 4.0f, 1e-6f);
    XG_CHECK(PolygonIsConvex(square, 4));
    Vec2 cloud[100];
    for (Vec2& c : cloud)
        c = rng.InsideUnitCircle() * 5.0f;
    Vec2 hull[101];
    int hn = ConvexHull2D(cloud, 100, hull);
    XG_CHECK(hn >= 3 && PolygonIsConvex(hull, hn) && PolygonIsCounterClockwise(hull, hn));

    Plane pa(Vec3(1.0f, 0.0f, 0.0f), -1.0f), pb(Vec3(0.0f, 1.0f, 0.0f), -2.0f), pc(Vec3(0.0f, 0.0f, 1.0f), -3.0f);
    Vec3 corner;
    XG_CHECK(IntersectPlanes(pa, pb, pc, corner));
    XG_CHECK_VEC3(corner, Vec3(1.0f, 2.0f, 3.0f), 1e-5f);
    Vec3 linePoint, lineDir;
    XG_CHECK(IntersectPlanes(pa, pb, linePoint, lineDir));
    XG_CHECK_NEAR(pa.normal.Dot(linePoint) + pa.distance, 0.0f, 1e-5f);
    XG_CHECK_NEAR(pb.normal.Dot(linePoint) + pb.distance, 0.0f, 1e-5f);

    Vec3 pts[300];
    Quat boxRot = Quat::FromEuler(Vec3(0.3f, 0.6f, 0.2f));
    for (Vec3& p : pts)
        p = boxRot.RotateVector(rng.Range(Vec3(-4.0f, -1.0f, -0.5f), Vec3(4.0f, 1.0f, 0.5f))) + Vec3(1.0f, 2.0f, 3.0f);
    OBB obb = OBBFromPoints(pts, 300);
    XG_CHECK(obb.halfExtents.x * obb.halfExtents.y * obb.halfExtents.z < 4.6f * 1.1f * 0.6f * 1.3f);
    Sphere sphere = SphereFromPoints(pts, 300);
    bool inside = true;
    for (const Vec3& p : pts)
        inside = inside && (p - sphere.center).Length() <= sphere.radius + 1e-3f;
    XG_CHECK(inside);
    XG_CHECK(Intersects(Capsule(Vec3(-5.0f, 0.0f, 0.0f), Vec3(5.0f, 0.0f, 0.0f), 0.5f), AABB(Vec3(-1.0f, 0.2f, -1.0f), Vec3(1.0f, 2.0f, 1.0f))));
    XG_CHECK(!Intersects(Capsule(Vec3(-5.0f, 3.0f, 0.0f), Vec3(5.0f, 3.0f, 0.0f), 0.5f), AABB(Vec3(-1.0f, 0.2f, -1.0f), Vec3(1.0f, 2.0f, 1.0f))));

    XG_CHECK(Vec3UInt::Unflatten(Vec3UInt::Flatten(Vec3UInt(3u, 2u, 5u), Vec3UInt(4u, 5u, 6u)), Vec3UInt(4u, 5u, 6u)) == Vec3UInt(3u, 2u, 5u));
    XG_CHECK(AllLess(Vec3(0.0f), Vec3(1.0f)) && !AnyGreater(Vec3(0.0f), Vec3(1.0f)));
    XG_CHECK_NEAR(Repeat(-0.5f, 2.0f), 1.5f, 1e-6f);
    XG_CHECK_NEAR(PingPong(3.5f, 2.0f), 0.5f, 1e-6f);
    XG_CHECK(Approximately(1.0f, 1.0f + 1e-7f));
}

static void RunMath()
{
    TestExistingFixes();
    TestMotion();
    TestEasing();
    TestGolden();
    TestRandom();
    TestValueTypes();
    TestMatrices();
    TestGeometry();
    TestRotations();
    TestCameraMath();
    TestCurvesNoisePack();
    TestMathExtras();
}

static verify::VerifyGroup _math("math", RunMath, PrintGolden);
