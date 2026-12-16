// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Shape member helpers (AABB, Sphere, Ray, Plane, Triangle, OBB, Segment, Capsule), Color formatting and parsing,
// and FloatCurve saving through ReloadState.

using xg;
using xg.math;

internal static partial class Program
{
    private static void TestShapeHelpers()
    {
        AABB box = AABB.Invalid;
        Check(!box.IsValid, "invalid AABB");
        box.Encapsulate(V(-1f, -2f, -3f));
        box.Encapsulate(V(1f, 2f, 3f));
        Check(box.IsValid && box.Size == V(2f, 4f, 6f), "encapsulate");
        Check(MathF.Abs(box.Volume() - 48f) < 1e-5f && MathF.Abs(box.SurfaceArea() - 88f) < 1e-5f, "volume and area");
        Check(box.Contains(V(0.5f, 1f, -2f)) && !box.Contains(V(2f, 0f, 0f)), "AABB contains point");
        Check(box.ClosestPoint(V(5f, 0f, 0f)) == V(1f, 0f, 0f) && MathF.Abs(box.Distance(V(5f, 0f, 0f)) - 4f) < 1e-5f, "AABB closest point");
        Check(box.Intersects(new AABB(V(0.5f, 0f, 0f), V(4f, 1f, 1f))) && !box.Intersects(new AABB(V(1.5f, 0f, 0f), V(4f, 1f, 1f))), "AABB overlap");
        Check(box.Intersects(new Sphere(V(2f, 0f, 0f), 1.1f)) && !box.Intersects(new Sphere(V(3f, 0f, 0f), 1.1f)), "AABB sphere");
        Check(AABB.Intersection(box, new AABB(V(0f, 0f, 0f), V(5f, 5f, 5f))) == new AABB(V(0f, 0f, 0f), V(1f, 2f, 3f)), "AABB intersection");
        Check(!AABB.Intersection(box, new AABB(V(4f, 4f, 4f), V(5f, 5f, 5f))).IsValid, "disjoint intersection");
        AABB moved = box.Transform(Matrix4x4.Scaling(V(2f, 2f, 2f)) * Matrix4x4.Translation(V(10f, 0f, 0f)));
        Check(moved == new AABB(V(8f, -4f, -6f), V(12f, 4f, 6f)), "AABB transform");
        AABB spun = new AABB(V(-1f, -1f, -1f), V(1f, 1f, 1f)).Transform(Matrix4x4.RotationY(MathX.PI * 0.25f));
        Check(MathF.Abs(spun.max.x - MathF.Sqrt(2f)) < 1e-4f && MathF.Abs(spun.max.y - 1f) < 1e-5f, "AABB rotated bounds");

        Sphere sphere = new(V(0f, 0f, 0f), 0f);
        var rng = new Pcg32(77UL);
        Span<Vector3> cloud = stackalloc Vector3[64];
        for (int i = 0; i < cloud.Length; ++i)
        {
            cloud[i] = rng.InBox(V(-4f, -1f, -2f), V(3f, 5f, 2f));
            sphere.Encapsulate(cloud[i]);
        }
        bool all = true;
        foreach (Vector3 p in cloud)
            all &= sphere.Distance(p) <= 1e-4f;
        Check(all, "sphere encapsulates every point");
        Sphere fromPoints = Sphere.FromPoints(cloud);
        all = true;
        foreach (Vector3 p in cloud)
            all &= fromPoints.Distance(p) <= 1e-4f;
        Check(all, "Sphere.FromPoints holds every point");
        Sphere merged = new(V(0f, 0f, 0f), 1f);
        merged.Encapsulate(new Sphere(V(4f, 0f, 0f), 1f));
        Check(MathF.Abs(merged.radius - 3f) < 1e-5f && (merged.center - V(2f, 0f, 0f)).Length() < 1e-5f, "sphere merge");
        Check(new Sphere(V(1f, 0f, 0f), 1f).Transform(Matrix4x4.Scaling(V(3f, 3f, 3f))) == new Sphere(V(3f, 0f, 0f), 3f), "sphere transform");

        int compared = 0;
        for (int i = 0; i < 400; ++i)
        {
            Vector3 center = rng.InBox(V(-3f, -3f, -3f), V(3f, 3f, 3f));
            Vector3 half = rng.InBox(V(0.2f, 0.2f, 0.2f), V(2f, 2f, 2f));
            AABB b = AABB.FromCenterExtents(center, half);
            Vector3 origin = center + rng.OnUnitSphere() * 12f;
            Ray ray = new(origin, rng.InBox(center - half * 1.5f, center + half * 1.5f) - origin);
            bool managed = ray.Raycast(b, out float tm);
            bool native = Geometry.Raycast(ray, new OBB(center, half), out float tn);
            Check(managed == native, "ray-AABB hit matches native OBB");
            if (managed && native)
            {
                Check(MathF.Abs(tm - tn) < 1e-3f, "ray-AABB distance matches native");
                ++compared;
            }
            Vector3 p = rng.InBox(V(-8f, -8f, -8f), V(8f, 8f, 8f));
            OBB obb = new(center, half, Quaternion.FromAxisAngle(rng.OnUnitSphere(), rng.Range(0f, 3f)));
            Check((obb.ClosestPoint(p) - Geometry.ClosestPointOnOBB(p, obb)).Length() < 1e-4f, "OBB closest point matches native");
            Check(obb.Contains(p) == ((Geometry.ClosestPointOnOBB(p, obb) - p).Length() < 1e-5f), "OBB contains");
        }
        Check(compared > 100, "enough ray-AABB hits compared");

        Ray down = new(V(0f, 10f, 0f), V(0f, -1f, 0f));
        Check(down.Raycast(new Sphere(V(0f, 0f, 0f), 2f), out float ts) && MathF.Abs(ts - 8f) < 1e-5f, "ray sphere");
        Check(down.Raycast(new Sphere(V(0f, 0f, 0f), 2f), out RaycastHit sphereHit) && (sphereHit.normal - V(0f, 1f, 0f)).Length() < 1e-5f, "ray sphere hit normal");
        Check(new Ray(V(0f, 0f, 0f), V(1f, 0f, 0f)).Raycast(new Sphere(V(0f, 0f, 0f), 2f), out float inside) && inside == 0f, "ray starts inside sphere");
        Plane ground = Plane.FromPointNormal(V(0f, 1f, 0f), V(0f, 1f, 0f));
        Check(down.Raycast(ground, out float tp) && MathF.Abs(tp - 9f) < 1e-5f, "ray plane");
        Check(!new Ray(V(0f, 10f, 0f), V(0f, 1f, 0f)).Raycast(ground, out float _), "plane behind ray");
        Check(down.Raycast(new AABB(V(-1f, -1f, -1f), V(1f, 1f, 1f)), out RaycastHit boxHit) && boxHit.normal == V(0f, 1f, 0f) && MathF.Abs(boxHit.distance - 9f) < 1e-5f, "ray box hit normal");
        Triangle tri = new(V(-1f, 0f, -1f), V(1f, 0f, -1f), V(0f, 0f, 1f));
        Check(down.Raycast(tri, out RaycastHit triHit) && MathF.Abs(triHit.distance - 10f) < 1e-5f && triHit.normal == V(0f, 1f, 0f), "ray triangle");
        Check(!new Ray(V(5f, 10f, 0f), V(0f, -1f, 0f)).Raycast(tri, out float _), "ray misses triangle");
        Vector3 bary = tri.Barycentric(V(0f, 0f, 0f));
        Check((tri.FromBarycentric(bary) - V(0f, 0f, 0f)).Length() < 1e-5f && tri.ContainsProjected(V(0f, 3f, 0f)) && !tri.ContainsProjected(V(3f, 0f, 0f)), "barycentric");
        Check(MathF.Abs(tri.Area() - 2f) < 1e-5f, "triangle area");
        Check((tri.ClosestPoint(V(0f, 5f, 0f)) - V(0f, 0f, 0f)).Length() < 1e-5f, "triangle closest point");

        Matrix4x4 viewProj = Matrix4x4.LookAtLH(V(0f, 0f, -5f), V(0f, 0f, 0f), V(0f, 1f, 0f)) * Matrix4x4.PerspectiveFovLH(MathX.PI / 3f, 1f, 0.1f, 100f);
        Frustum frustum = Geometry.FrustumFromMatrix(viewProj);
        Check(frustum.Contains(V(0f, 0f, 0f)) && !frustum.Contains(V(0f, 0f, -10f)), "frustum contains point");
        Check(new Ray(V(0f, 0f, -20f), V(0f, 0f, 1f)).Intersects(frustum, out float fn, out float ff) && MathF.Abs(fn - 15.1f) < 1e-2f && MathF.Abs(ff - 115f) < 0.1f, "ray frustum");
        Check(!new Ray(V(0f, 80f, -20f), V(0f, 0f, 1f)).Intersects(frustum, out _, out _), "ray misses frustum");

        Check(MathF.Abs(ground.Transform(Matrix4x4.Translation(V(0f, 2f, 0f))).Distance(V(0f, 3f, 0f))) < 1e-5f, "plane transform");
        Check(MathF.Abs(ground.Translated(V(0f, 2f, 0f)).Distance(V(0f, 3f, 0f))) < 1e-5f, "plane translate");
        Check(ground.Reflect(V(1f, 4f, 2f)) == V(1f, -2f, 2f), "plane reflect");
        Check(ground.Side(V(0f, 3f, 0f)) == PlaneSide.Front && ground.Side(V(0f, -3f, 0f)) == PlaneSide.Back, "plane side");
        Check(ground.Intersects(new Segment(V(0f, 0f, 0f), V(0f, 4f, 0f)), out Vector3 cut, out float tc) && cut == V(0f, 1f, 0f) && MathF.Abs(tc - 0.25f) < 1e-6f, "plane segment");
        Check(new Segment(V(0f, 0f, 0f), V(10f, 0f, 0f)).ClosestPoint(V(3f, 5f, 0f)) == V(3f, 0f, 0f), "segment closest point");
        Capsule cap = new(V(0f, 0f, 0f), V(0f, 2f, 0f), 0.5f);
        Check(cap.Contains(V(0.4f, 1f, 0f)) && !cap.Contains(V(0.6f, 1f, 0f)) && MathF.Abs(cap.Height() - 3f) < 1e-6f, "capsule");
        Check(new Cylinder(V(0f, 0f, 0f), V(0f, 2f, 0f), 0.5f).Contains(V(0.4f, 1.9f, 0f)) && !new Cylinder(V(0f, 0f, 0f), V(0f, 2f, 0f), 0.5f).Contains(V(0f, 2.1f, 0f)), "cylinder");
        Check(new Circle(new Vector2(0f, 0f), 2f).Contains(new Vector2(1f, 1f)), "circle contains");
    }

    private static void TestColorParse()
    {
        Check(Color32.TryParseHex("#FF8000", out Color32 orange) && orange == new Color32(255, 128, 0, 255), "hex RRGGBB");
        Check(Color32.TryParseHex("#f80c", out Color32 shortHex) && shortHex == new Color32(255, 136, 0, 204), "hex RGBA");
        Check(Color32.TryParseHex("11223344", out Color32 bare) && bare == new Color32(0x11, 0x22, 0x33, 0x44), "hex without #");
        Check(!Color32.TryParseHex("#12345", out _) && !Color32.TryParseHex("#GG0000", out _), "bad hex refused");
        Check(orange.ToHex() == "#FF8000FF" && orange.ToHex(false, true) == "#ff8000", "ToHex");
        Check(Color32.TryParse("Color32(10, 20, 30)", out Color32 c32) && c32 == new Color32(10, 20, 30, 255), "Color32 parse");
        Check(!Color32.TryParse("10, 20, 300", out _) && !Color32.TryParse("1.5 2 3", out _), "Color32 parse range");

        Color c = new(0.25f, 0.5f, 0.75f, 0.125f);
        Check(Color.TryParse(c.ToString(), out Color back) && back.IsApproxEqual(c, 1e-4f), "Color round trip");
        Check(Color.TryParse(c.ToString("R", null), out Color exact) && exact == c, "Color round trip exact");
        Check(Color.TryParse("0.1 0.2 0.3", out Color rgb) && rgb.a == 1f && rgb.IsApproxEqual(new Color(0.1f, 0.2f, 0.3f), 1e-6f), "Color without alpha");
        Check(Color.TryParse("#FF0000", out Color red) && red == Color.Red(), "Color from hex");
        Check(Color.TryParse(" Magenta ", out Color named) && named == Color.Magenta() && Color.Parse("transparent") == Color.Clear(), "named colors");
        Check(new Color(1f, 0.5f, 0f).ToString("X", null) == "#FF8000FF", "Color hex format");
        Check(!Color.TryParse("Color(1, 2)", out _) && !Color.TryParse("purple-ish", out _), "bad Color refused");
    }

    private sealed class CurveHolder
    {
        public FloatCurve Falloff = FloatCurve.EaseInOut(0f, 1f, 2f, 0f);
        public FloatCurve? Missing = null;
        public float Scale = 1f;
    }

    private sealed class ReferenceHolder
    {
        public ActorRef Target = new();
        public ComponentRef<Transform> Follow = new();
        public ComponentRef<Transform> Unset = new();
    }

    private static void TestReferenceSerialization()
    {
        ReferenceHolder source = new();
        source.Target.ID = 0x1234UL;
        source.Follow.ID = 0x5678UL;
        System.Text.Json.Nodes.JsonObject captured = ReloadState.CaptureFields(source);
        string text = captured.ToJsonString();
        Check(text.Contains($"\"{ActorRef.Key}\":4660") && text.Contains($"\"{ActorRef.Key}\":22136"), "references capture their actor ids");

        ReferenceHolder read = new();
        List<string> skipped = ReloadState.ApplyFields(read, System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject());
        Check(skipped.Count == 0 && (ulong)read.Target.ID == 0x1234UL && (ulong)read.Follow.ID == 0x5678UL && read.Unset.ID.Value == 0, "references apply back");

        Dictionary<ulong, string> local = new() { [0x1234UL] = "aa", [0x5678UL] = "bb" };
        ActorRef.MapIds(captured, value => value.TryGetValue(out ulong id) && local.TryGetValue(id, out string? name) ? System.Text.Json.Nodes.JsonValue.Create(name) : null);
        string saved = captured.ToJsonString();
        Check(saved.Contains("\"aa\"") && saved.Contains("\"bb\"") && saved.Contains($"\"{ActorRef.Key}\":0"), "MapIds rewrites ids, unknown ones become 0");
        ActorRef.MapIds(captured, value => value.TryGetValue(out string? name) ? System.Text.Json.Nodes.JsonValue.Create(name == "aa" ? 7UL : 9UL) : null);
        ReferenceHolder mapped = new();
        ReloadState.ApplyFields(mapped, captured);
        Check((ulong)mapped.Target.ID == 7UL && (ulong)mapped.Follow.ID == 9UL, "MapIds maps saved ids back");

        ReferenceHolder fromString = new();
        ReloadState.ApplyFields(fromString, System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject());
        Check(fromString.Target.ID.Value == 0, "an unmapped scene id reads as unset");
        ActorRef copy = (ActorRef)SerializedValues.Copy(source.Follow, typeof(ComponentRef<Transform>))!;
        Check(copy is ComponentRef<Transform> && (ulong)copy.ID == 0x5678UL, "SerializedValues.Copy keeps the id");

        ReferenceHolder selfSource = new();
        selfSource.Target.SetSelf();
        selfSource.Follow.SetSelf();
        Check(selfSource.Target.IsSelf && !selfSource.Target.IsSet, "a new self reference is unbound");
        ActorRef.BindSelf(selfSource, new ActorID(0x42UL));
        Check((ulong)selfSource.Target.ID == 0x42UL && (ulong)selfSource.Follow.ID == 0x42UL && selfSource.Unset.ID.Value == 0, "BindSelf points self references at the owner only");
        string selfText = ReloadState.CaptureFields(selfSource).ToJsonString();
        Check(selfText.Contains("\"$actorRef\":\"self\"") && !selfText.Contains("66"), "a bound self reference still saves as self");
        System.Text.Json.Nodes.JsonObject selfCaptured = ReloadState.CaptureFields(selfSource);
        ActorRef.MapIds(selfCaptured, _ => System.Text.Json.Nodes.JsonValue.Create(99UL));
        Check(selfCaptured.ToJsonString().Split("\"self\"").Length == 3, "MapIds leaves self alone");
        ReferenceHolder selfRead = new();
        ReloadState.ApplyFields(selfRead, selfCaptured);
        Check(selfRead.Target.IsSelf && selfRead.Follow.IsSelf && selfRead.Target.ID.Value == 0 && selfRead.Unset.ID.Value == 99, "self applies back unbound without an owner, other refs mapped");
        ActorRef selfCopy = (ActorRef)SerializedValues.Copy(selfSource.Target, typeof(ActorRef))!;
        Check(selfCopy.IsSelf && !ReferenceEquals(selfCopy, selfSource.Target), "SerializedValues.Copy keeps self mode");
        selfCopy.ID = new ActorID(5UL);
        Check(!selfCopy.IsSelf && (ulong)selfCopy.ID == 5UL, "setting an id leaves self mode");
    }

    private static void TestFloatCurveSerialization()
    {
        CurveHolder source = new();
        source.Falloff.AddKey(new CurveKey(1f, 0.8f, -0.5f, -0.25f));
        source.Falloff.preWrap = CurveWrapMode.PingPong;
        source.Falloff.postWrap = CurveWrapMode.Loop;
        string text = ReloadState.CaptureFields(source).ToJsonString();
        Check(text.Contains("\"keys\"") && !text.Contains("Missing"), "curve captured, null curve skipped");

        CurveHolder read = new() { Falloff = FloatCurve.Constant(0f, 1f, 5f) };
        FloatCurve before = read.Falloff;
        List<string> skipped = ReloadState.ApplyFields(read, System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject());
        Check(skipped.Count == 0, "curve applied without skips");
        Check(!ReferenceEquals(before, read.Falloff), "applied curve is a new instance");
        Check(read.Falloff.Count == 3 && read.Falloff.preWrap == CurveWrapMode.PingPong && read.Falloff.postWrap == CurveWrapMode.Loop, "curve keys and wraps restored");
        bool same = true;
        for (int i = 0; i < 3; ++i)
            same &= read.Falloff[i].time == source.Falloff[i].time && read.Falloff[i].value == source.Falloff[i].value &&
                    read.Falloff[i].inTangent == source.Falloff[i].inTangent && read.Falloff[i].outTangent == source.Falloff[i].outTangent;
        Check(same, "curve keys exact");
        for (float t = -3f; t <= 5f; t += 0.37f)
            Check(read.Falloff.Evaluate(t) == source.Falloff.Evaluate(t), "curve evaluates the same");
        Check(ReloadState.CaptureFields(read).ToJsonString() == text, "curve capture is stable");

        FloatCurve copy = (FloatCurve)SerializedValues.Copy(source.Falloff, typeof(FloatCurve))!;
        Check(!ReferenceEquals(copy, source.Falloff) && copy.Count == 3 && copy.Evaluate(0.5f) == source.Falloff.Evaluate(0.5f), "SerializedValues.Copy");
        Check(SerializedValues.Is(typeof(FloatCurve)) && !SerializedValues.Is(typeof(Vector3)) && !SerializedValues.Is(typeof(string)), "SerializedValues.Is");

        CurveHolder bad = new();
        List<string> reported = ReloadState.ApplyFields(bad, System.Text.Json.Nodes.JsonNode.Parse(
            "{\"Falloff\":{\"type\":\"xg.math.FloatCurve\",\"value\":{\"keys\":[[1]]}},\"Scale\":{\"type\":\"System.Single\",\"value\":3}}")!.AsObject());
        Check(reported.Count == 1 && bad.Scale == 3f && bad.Falloff.Count == 2, "malformed curve reported, other fields applied");
    }
}
