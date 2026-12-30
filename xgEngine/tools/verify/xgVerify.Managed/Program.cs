// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// xgVerify.Managed - tests for the managed libraries: math, assets, settings, scenes and editor models.
// - Golden values are the same as verify/xgVerify/MathTests.cpp (GOLDEN): managed mirrors must match native.
// - P/Invoke smoke tests for the XG_<Op> geometry exports and the existing Vec3/Quat interop.
// xgScriptNative is loaded from gameroot/bin (found by walking up from the exe, or XG_BIN_DIR).

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;

internal static partial class Program
{
    private static int _checks;
    private static int _failures;

    private static void Check(bool condition, string what, [CallerLineNumber] int line = 0)
    {
        _checks++;
        if (!condition)
        {
            _failures++;
            Console.WriteLine($"FAIL line {line}: {what}");
        }
    }

    private static void Near(double actual, double expected, double eps, [CallerArgumentExpression(nameof(actual))] string what = "", [CallerLineNumber] int line = 0)
    {
        _checks++;
        if (!(Math.Abs(actual - expected) <= eps))
        {
            _failures++;
            Console.WriteLine($"FAIL line {line}: {what} = {actual:G9}, expected {expected:G9} (eps {eps})");
        }
    }

    private static void NearV(Vector3 a, Vector3 b, float eps, [CallerLineNumber] int line = 0)
    {
        _checks++;
        if (MathF.Abs(a.x - b.x) > eps || MathF.Abs(a.y - b.y) > eps || MathF.Abs(a.z - b.z) > eps)
        {
            _failures++;
            Console.WriteLine($"FAIL line {line}: {a} != {b}");
        }
    }

    private static Vector3 V(float x, float y, float z) => new(x, y, z);

    // Prints the section first so a native crash still shows where it happened
    private static void Run(string name, Action test)
    {
        Console.WriteLine($"== {name}");
        Console.Out.Flush();
        test();
    }

    private static int Main()
    {
        NativeLibrary.SetDllImportResolver(typeof(Geometry).Assembly, ResolveNative);
        NativeLibrary.SetDllImportResolver(typeof(Program).Assembly, ResolveNative);

        Run(nameof(TestLayout), TestLayout);
        Run(nameof(TestGolden), TestGolden);
        Run(nameof(TestManagedMirrors), TestManagedMirrors);
        Run(nameof(TestExistingInterop), TestExistingInterop);
        Run(nameof(TestGeometryInterop), TestGeometryInterop);
        Run(nameof(TestMathParity), TestMathParity);
        Run(nameof(TestCameraMath), TestCameraMath);
        Run(nameof(TestCurves), TestCurves);
        Run(nameof(TestNoise), TestNoise);
        Run(nameof(TestPack), TestPack);
        Run(nameof(TestMathExtras), TestMathExtras);
        Run(nameof(TestShapeHelpers), TestShapeHelpers);
        Run(nameof(TestColorParse), TestColorParse);
        Run(nameof(TestFloatCurveSerialization), TestFloatCurveSerialization);
        Run(nameof(TestReferenceSerialization), TestReferenceSerialization);
        Run(nameof(TestEventX), TestEventX);
        Run(nameof(TestAssetMeta), TestAssetMeta);
        Run(nameof(TestAssetItems), TestAssetItems);
        Run(nameof(TestAssetItemTags), TestAssetItemTags);
        Run(nameof(TestModelImportSettings), TestModelImportSettings);
        Run(nameof(TestEditorLayout), TestEditorLayout);
        Run(nameof(TestAssetMetaMigration), TestAssetMetaMigration);
        Run(nameof(TestChunkFile), TestChunkFile);
        Run(nameof(TestAssetPipeline), TestAssetPipeline);
        Run(nameof(TestTextureImport), TestTextureImport);
        Run(nameof(TestResourceID), TestResourceID);
        Run(nameof(TestToolSelection), TestToolSelection);
        Run(nameof(TestShortcuts), TestShortcuts);
        Run(nameof(TestMenuSearch), TestMenuSearch);
        Run(nameof(TestUndoDrafts), TestUndoDrafts);
        Run(nameof(TestNameHint), TestNameHint);
        Run(nameof(TestRaceCheck), TestRaceCheck);
        Run(nameof(TestDensityAnalysis), TestDensityAnalysis);
        Run(nameof(TestComponentOrder), TestComponentOrder);
        Run(nameof(TestPickerModel), TestPickerModel);
        Run(nameof(TestAssetScope), TestAssetScope);
        Run(nameof(TestTagQuery), TestTagQuery);
        Run(nameof(TestKitModel), TestKitModel);
        Run(nameof(TestKitBuild), TestKitBuild);
        Run(nameof(TestKitAssets), TestKitAssets);
        Run(nameof(TestControlPaths), TestControlPaths);
        Run(nameof(TestControlProfileData), TestControlProfileData);
        Run(nameof(TestControlProfile), TestControlProfile);
        Run(nameof(TestControlProfileGamepads), TestControlProfileGamepads);
        Run(nameof(TestControlProfileAsset), TestControlProfileAsset);
        Run(nameof(TestMeshAssets), TestMeshAssets);
        Run(nameof(TestMeshlets), TestMeshlets);
        Run(nameof(TestPrimitiveAssets), TestPrimitiveAssets);
        Run(nameof(TestShaderAnnotations), TestShaderAnnotations);
        Run(nameof(TestMaterialAsset), TestMaterialAsset);
        Run(nameof(TestEmbeddedMeta), TestEmbeddedMeta);
        Run(nameof(TestArchetypeAsset), TestArchetypeAsset);
        Run(nameof(TestArchetypePhysics), TestArchetypePhysics);
        Run(nameof(TestMemberOrder), TestMemberOrder);
        Run(nameof(TestPipelineAsset), TestPipelineAsset);
        Run(nameof(TestRenderTextureAsset), TestRenderTextureAsset);
        Run(nameof(TestMoodAsset), TestMoodAsset);
        Run(nameof(TestColorDecision), TestColorDecision);
        Run(nameof(TestFormerNames), TestFormerNames);
        Run(nameof(TestSceneAsset), TestSceneAsset);
        Run(nameof(TestActorClip), TestActorClip);
        Run(nameof(TestSceneData), TestSceneData);
        Run(nameof(TestPrefabAsset), TestPrefabAsset);
        Run(nameof(TestPrefabCycles), TestPrefabCycles);
        Run(nameof(TestPrefabData), TestPrefabData);
        Run(nameof(TestHiddenFields), TestHiddenFields);
        Run(nameof(TestOperations), TestOperations);
        Run(nameof(TestChoreoFlows), TestChoreoFlows);
        Run(nameof(TestChoreoCompositions), TestChoreoCompositions);
        Run(nameof(TestChoreoReentry), TestChoreoReentry);
        Run(nameof(TestChoreoControl), TestChoreoControl);
        Run(nameof(TestChoreoSignals), TestChoreoSignals);
        Run(nameof(TestChoreoLivesWith), TestChoreoLivesWith);
        Run(nameof(TestChoreoKeepsPlaying), TestChoreoKeepsPlaying);
        Run(nameof(TestChoreoSlots), TestChoreoSlots);
        Run(nameof(TestChoreoFunctions), TestChoreoFunctions);
        Run(nameof(TestChoreoValues), TestChoreoValues);
        Run(nameof(TestChoreoAssets), TestChoreoAssets);
        Run(nameof(TestChoreoBridge), TestChoreoBridge);
        Run(nameof(TestChoreoEdit), TestChoreoEdit);
        Run(nameof(TestChoreoIssues), TestChoreoIssues);
        Run(nameof(TestChoreoArrange), TestChoreoArrange);
        Run(nameof(TestUICatalog), TestUICatalog);
        Run(nameof(TestUIDocumentEdit), TestUIDocumentEdit);
        Run(nameof(TestUIThemeEdit), TestUIThemeEdit);
        Run(nameof(TestUIDesignerEdit), TestUIDesignerEdit);
        Run(nameof(TestUITemplate), TestUITemplate);
        Run(nameof(TestUIAssets), TestUIAssets);
        Run(nameof(TestSerializedFlags), TestSerializedFlags);
        Run(nameof(TestGameSettingsFile), TestGameSettingsFile);
        Run(nameof(TestDispatchSettings), TestDispatchSettings);
        Run(nameof(TestGameFolder), TestGameFolder);
        Run(nameof(TestBuildProfile), TestBuildProfile);
        Run(nameof(TestBuildProfileStore), TestBuildProfileStore);
        Run(nameof(TestBuildHistory), TestBuildHistory);
        Run(nameof(TestWindowsGameFile), TestWindowsGameFile);
        Run(nameof(TestGameIconImage), TestGameIconImage);
        Run(nameof(TestListSelection), TestListSelection);
        Run(nameof(TestJSONNumber), TestJSONNumber);
        Run(nameof(TestAudioEventFile), TestAudioEventFile);
        Run(nameof(TestAudioEventTable), TestAudioEventTable);
        Run(nameof(TestAudioProjectSettings), TestAudioProjectSettings);
        Run(nameof(TestSceneGeometry), TestSceneGeometry);
        Run(nameof(TestSceneGizmos), TestSceneGizmos);
        Run(nameof(TestLightMarkers), TestLightMarkers);
        Run(nameof(TestCameraMarkers), TestCameraMarkers);
        Run(nameof(TestLightRangeLines), TestLightRangeLines);
        Run(nameof(TestPlacementMath), TestPlacementMath);
        Run(nameof(TestIconImage), TestIconImage);
        Run(nameof(TestRichText), TestRichText);
        Run(nameof(TestSettingsModel), TestSettingsModel);
        Run(nameof(TestPhysicsSettings), TestPhysicsSettings);
        Run(nameof(TestNavigationSettings), TestNavigationSettings);
        Run(nameof(TestNavmeshAsset), TestNavmeshAsset);
        Run(nameof(TestNavGrid), TestNavGrid);
        Run(nameof(TestPhysicsMaterialAsset), TestPhysicsMaterialAsset);
        Run(nameof(TestConvexHull3D), TestConvexHull3D);
        Run(nameof(TestRenderFeatureDescriptor), TestRenderFeatureDescriptor);
        Run(nameof(TestRenderFeatureSettings), TestRenderFeatureSettings);
        Run(nameof(TestSunCascadeSettings), TestSunCascadeSettings);
        Run(nameof(TestSceneUpgrade), TestSceneUpgrade);
        Run(nameof(TestLightSizes), TestLightSizes);

        Console.WriteLine($"{_checks} checks, {_failures} failures");
        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------
    // Resource IDs
    // ------------------------------------------------------------
    private static void TestResourceID()
    {
        Check(Unsafe.SizeOf<ResourceGUID>() == 16, "ResourceGUID size");
        Check(Unsafe.SizeOf<ResourceID>() == 32, "ResourceID size");

        const string file = "0123456789abcdef0011223344556677";
        const string chunk = "fedcba98765432107766554433221100";
        Check(ResourceID.TryParse(file, out ResourceID fileOnly), "file-only parse");
        Check(fileOnly.File.Hi == 0x0123456789abcdefUL && fileOnly.File.Lo == 0x0011223344556677UL, "text order maps to Hi, Lo");
        Check(fileOnly.Chunk.IsZero, "file-only chunk is zero");
        Check(fileOnly.ToString() == file, "file-only format");

        string breadcrumb = file + "/" + chunk;
        Check(ResourceID.TryParse(breadcrumb, out ResourceID full), "breadcrumb parse");
        Check(full.Chunk.ToString() == chunk, "chunk text");
        Check(full.ToString() == breadcrumb, "breadcrumb format");
        Check(ResourceID.TryParse(breadcrumb.ToUpperInvariant(), out ResourceID upper) && upper.Equals(full), "uppercase parse");

        string assetGuid = AssetMeta.NewGuid();
        Check(ResourceID.TryParse(assetGuid, out ResourceID asset) && asset.ToString() == assetGuid && asset.File.ToString() == assetGuid, "asset meta GUID");

        string zero = new('0', 32);
        string[] invalid =
        {
            "", file[..31], file + "0", new string('g', 32), file + "/", file + "/" + chunk[..31], file + "/" + chunk + "0",
            "/" + chunk, file + "-" + chunk, zero, zero + "/" + chunk, file + "/" + zero,
        };
        foreach (string text in invalid)
            Check(!ResourceID.TryParse(text, out _), $"rejects '{text}'");
        Check(!ResourceID.TryParse(null, out _), "rejects null");
    }

    // ------------------------------------------------------------
    // Native library lookup
    // ------------------------------------------------------------
    private static IntPtr ResolveNative(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != "xgScriptNative" && name != "xgEditorKernel")
            return IntPtr.Zero;

        string extension = OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so";
        string? dir = Environment.GetEnvironmentVariable("XG_BIN_DIR");
        if (string.IsNullOrEmpty(dir))
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                string candidate = Path.Combine(d.FullName, "gameroot", "bin");
                if (File.Exists(Path.Combine(candidate, "xgScriptNative" + extension)))
                {
                    dir = candidate;
                    break;
                }
            }
        }
        if (string.IsNullOrEmpty(dir))
            throw new DllNotFoundException($"xgScriptNative{extension} not found; build the engine or set XG_BIN_DIR");
        return NativeLibrary.Load(Path.Combine(dir, name + extension));
    }

    // ------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------
    private static void TestLayout()
    {
        Check(Unsafe.SizeOf<Vector3>() == 16, "Vector3 is 16 bytes (C++ alignas(16))");
        try
        {
            MathLayout.Validate();
            Check(true, "layout");
            xg.RenderLayout.Validate();
            Check(true, "render layout");
        }
        catch (Exception e)
        {
            Check(false, e.Message);
        }
    }

    // ------------------------------------------------------------
    // Golden values (identical to the native suite)
    // ------------------------------------------------------------
    private static void TestGolden()
    {
        var rng = new Pcg32(42UL, 54UL);
        uint[] reference = [0xa15c02b7u, 0x7b47f409u, 0xba1d3330u, 0x83d2f293u, 0xbfa4784bu, 0xcbed606eu];
        foreach (uint expected in reference)
            Check(rng.NextUInt() == expected, $"PCG reference 0x{expected:x8}");
        uint[] bounded = [74u, 50u, 89u, 97u, 19u, 11u];
        foreach (uint expected in bounded)
            Check(rng.NextUInt(100u) == expected, $"PCG bounded {expected}");
        Near(rng.NextFloat(), 0.927618504f, 1e-7);
        Near(rng.NextFloat(), 0.219272852f, 1e-7);
        Near(rng.NextFloat(), 0.170426548f, 1e-7);

        Check(Hash.Hash32(0u) == 0x07bb2fe2u, "Hash32(0)");
        Check(Hash.Hash32(1u) == 0xa8beea3cu, "Hash32(1)");
        Check(Hash.Hash32(2u) == 0x7a7ecc88u, "Hash32(2)");
        Check(Hash.Of(3, -7, 11, 99u) == 0xbb51bf37u, "Hash(3,-7,11,99)");

        Near(Ease.Evaluate(EaseType.OutBounce, 0.3f), 0.680625081f, 1e-6);
        Near(Ease.Evaluate(EaseType.InOutBack, 0.7f), 1.07883346f, 1e-6);
        Near(Ease.Evaluate(EaseType.OutElastic, 0.2f), 1.125f, 1e-5);

        float v = 0.0f;
        Near(Motion.SmoothDamp(0.0f, 10.0f, ref v, 0.3f, 1.0f / 60.0f), 0.0559206009f, 1e-6);
        Near(v, 6.6293869f, 1e-5);

        var s = new Spring();
        s.UpdateCritical(10.0f, 0.2f, 0.1f);
        Near(s.Value, 1.5341444f, 1e-5);
        Near(s.Velocity, 24.0210762f, 1e-4);

        Color hsv = Color.FromHSV(0.3f, 0.6f, 0.8f);
        Near(hsv.r, 0.415999979f, 1e-6);
        Near(hsv.g, 0.800000012f, 1e-6);
        Near(hsv.b, 0.319999993f, 1e-6);
    }

    // ------------------------------------------------------------
    // Managed mirrors (same expectations as the native suite)
    // ------------------------------------------------------------
    private static void TestManagedMirrors()
    {
        const float Deg = MathF.PI / 180.0f;

        // Motion
        Near(Motion.DeltaAngle(359.0f * Deg, 1.0f * Deg), 2.0f * Deg, 1e-5);
        Near(Motion.WrapAngle(3.0f * MathF.PI), -MathF.PI, 1e-5);
        Near(Motion.Remap(5.0f, 0.0f, 10.0f, 100.0f, 200.0f), 150.0f, 1e-4);
        float expected = 10.0f * (1.0f - MathF.Exp(-5.0f));
        foreach (float fps in new[] { 30.0f, 60.0f, 144.0f })
        {
            float x = 0.0f;
            for (int i = 0; i < (int)(fps + 0.5f); ++i)
                x = Motion.Damp(x, 10.0f, 5.0f, 1.0f / fps);
            Near(x, expected, 1e-3);
        }

        var q0 = new Quaternion(0f, 0f, 0f, 1f);
        var q1 = VecMath.FromAxisAngle(V(0f, 1f, 0f), 90.0f * Deg);
        Near(VecMath.QuatAngle(q0, Motion.RotateTowards(q0, q1, 30.0f * Deg)), 30.0f * Deg, 1e-4);
        Vector3 dir = Motion.RotateTowards(V(2f, 0f, 0f), V(0f, 0f, 4f), 45.0f * Deg, 1.0f);
        Near(VecMath.Length(dir), 3.0f, 1e-4);

        // Easing endpoints
        for (int i = 0; i < (int)EaseType.Count; ++i)
        {
            Near(Ease.Evaluate((EaseType)i, 0.0f), 0.0f, 1e-5, $"Ease({(EaseType)i}, 0)");
            Near(Ease.Evaluate((EaseType)i, 1.0f), 1.0f, 1e-5, $"Ease({(EaseType)i}, 1)");
        }

        // Random
        var r = new Pcg32(123UL);
        bool sphereOk = true, rangeOk = true;
        for (int i = 0; i < 2000; ++i)
        {
            if (MathF.Abs(VecMath.Length(r.OnUnitSphere()) - 1.0f) > 1e-4f) sphereOk = false;
            int n = r.Range(-3, 3);
            if (n < -3 || n >= 3) rangeOk = false;
        }
        Check(sphereOk, "OnUnitSphere length 1");
        Check(rangeOk, "Range in [-3, 3)");
        Span<int> items = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
        r.Shuffle(items);
        int mask = 0;
        foreach (int it in items) mask |= 1 << it;
        Check(mask == 0x3FF, "Shuffle is a permutation");
        Check(r.WeightedIndex([0f, 0f]) == -1, "WeightedIndex all zero");

        // Integer vectors
        Check(Vector2Int.FloorDiv(-1, 16) == -1 && Vector2Int.FloorMod(-1, 16) == 15, "FloorDiv/FloorMod");
        Check(Vector3Int.ChebyshevDistance(new Vector3Int(0, 0, 0), new Vector3Int(1, -2, 3)) == 3, "Chebyshev");
        Check(new Vector2Int(3, -4).Hash() == unchecked(3u * 73856093u ^ (uint)-4 * 19349663u), "Vector2Int hash");

        // Color
        var c = new Color(0.2f, 0.5f, 0.9f, 0.5f);
        Check(c.ToSRGB().ToLinear().IsApproxEqual(c, 1e-5f), "sRGB round trip");
        c.ToHSV(out float h, out float sat, out float val);
        Check(Color.FromHSV(h, sat, val, c.a).IsApproxEqual(c, 1e-5f), "HSV round trip");
        var c32 = new Color32(10, 20, 30, 40);
        Check(c32.PackRGBA() == 0x0A141E28u && c32.PackABGR() == 0x281E140Au, "Color32 pack");
        Check(Color.FromColor32(c32).ToColor32() == c32, "Color32 round trip");

        // Matrices
        Quaternion q = VecMath.FromAxisAngle(V(1f, 2f, 3f), 0.8f);
        Matrix3x3 rot = Matrix3x3.FromQuaternion(q);
        Vector3 pv = V(0.3f, -1.2f, 2.0f);
        NearV(rot.Transform(pv), VecMath.Rotate(q, pv), 1e-5f);
        NearV(rot.Transform(pv), q.RotateVec3(pv), 1e-5f); // native rotation agrees
        Quaternion back = rot.ToQuaternion();
        Check(MathF.Abs(MathF.Abs(VecMath.QuatDot(back, q)) - 1.0f) < 1e-5f, "Matrix3x3 ToQuaternion round trip");
        var m = new Matrix3x3(2f, 1f, 0f, 0f, 3f, 1f, 1f, 0f, 4f);
        Matrix3x3 ident = m * m.Inverse();
        Near(ident.m00 + ident.m11 + ident.m22, 3.0f, 1e-5);
        Near(ident.m01 + ident.m12 + ident.m20, 0.0f, 1e-5);
        NearV(Matrix3x3.Skew(V(1f, 2f, 3f)).Transform(V(-2f, 0.5f, 4f)), VecMath.Cross(V(1f, 2f, 3f), V(-2f, 0.5f, 4f)), 1e-5f);

        var trs = Matrix3x2.TRS(new Vector2(3f, -2f), 0.6f, new Vector2(2f, 0.5f));
        trs.Decompose(out Vector2 sc, out float ro, out Vector2 tr);
        Near(sc.x, 2.0f, 1e-5);
        Near(sc.y, 0.5f, 1e-5);
        Near(ro, 0.6f, 1e-5);
        Near(tr.x, 3.0f, 1e-5);
        var parent = new Transform2D(new Vector2(10f, 0f), MathF.PI / 2.0f, new Vector2(2f, 2f));
        Vector2 roundTrip = parent.InverseTransformPoint(parent.TransformPoint(new Vector2(3f, 4f)));
        Near(roundTrip.x, 3.0f, 1e-4);
        Near(roundTrip.y, 4.0f, 1e-4);

        // Rect
        Rect r1 = Rect.FromXYWH(0f, 0f, 10f, 10f);
        Rect inter = r1.Intersection(Rect.FromXYWH(5f, 5f, 10f, 10f));
        Check(inter.min.x == 5f && inter.max.x == 10f, "Rect intersection");
        Check(!r1.Intersection(Rect.FromXYWH(20f, 20f, 1f, 1f)).IsValid, "Rect disjoint");
    }

    // ------------------------------------------------------------
    // Existing Vector3 / Quaternion interop (LibraryImport + 16-byte Vector3)
    // ------------------------------------------------------------
    private struct Guarded
    {
        public Vector3 value;
        public uint sentinel;
    }

    private static void TestExistingInterop()
    {
        var g = new Guarded { sentinel = 0xDEADBEEF };
        g.value = V(1f, 0f, 0f).Cross(V(0f, 1f, 0f));
        NearV(g.value, V(0f, 0f, 1f), 1e-6f);
        Check(g.sentinel == 0xDEADBEEF, "sentinel after native Vec3 return");
        g.value = V(1f, 2f, 3f) + V(4f, 5f, 6f);
        NearV(g.value, V(5f, 7f, 9f), 1e-6f);
        Check(g.sentinel == 0xDEADBEEF, "sentinel after native Vec3 add");

        // Vector2 (8 bytes, returned in RAX on both sides)
        Vector2 sum2 = new Vector2(1f, 2f).Add(new Vector2(3f, 4f));
        Check(sum2.x == 4f && sum2.y == 6f, $"native Vec2 add returned {sum2}");
        Vector2 n2 = new Vector2(3f, 4f).Normalized();
        Near(n2.x, 0.6f, 1e-6);
        Near(n2.y, 0.8f, 1e-6);

        // Matrix and quaternion returns
        Matrix4x4 tm = Matrix4x4Extensions.Translation(1f, 2f, 3f);
        Near(tm.m30 + tm.m31 + tm.m32, 6.0f, 1e-6);
        NearV(new Quaternion(0f, 0f, 0f, 1f).RotateVec3(V(1f, 2f, 3f)), V(1f, 2f, 3f), 1e-6f);

        Check(V(0f, 0f, 0f).IsZero(), "IsZero(zero) == true");
        Check(!V(1f, 0f, 0f).IsZero(), "IsZero(x) == false");
        Check(new Quaternion(0f, 0f, 0f, 1f).IsIdentity(), "Quaternion IsIdentity");
        Check(!new Quaternion(0f, 1f, 0f, 0f).IsIdentity(), "Quaternion not identity");
    }

    // ------------------------------------------------------------
    // Geometry exports (same expectations as the native suite)
    // ------------------------------------------------------------
    private static Matrix4x4 PerspectiveFovLH(float fovY, float aspect, float near, float far)
    {
        float h = 1.0f / MathF.Tan(fovY * 0.5f);
        float w = h / aspect;
        float range = far / (far - near);
        return new Matrix4x4
        {
            m00 = w,
            m11 = h,
            m22 = range,
            m23 = 1.0f,
            m32 = -range * near,
        };
    }

    private static void TestGeometryInterop()
    {
        NearV(Geometry.ClosestPointOnSegment(V(0.5f, 1f, 0f), V(0f, 0f, 0f), V(1f, 0f, 0f), out float t), V(0.5f, 0f, 0f), 1e-6f);
        Near(t, 0.5f, 1e-6);

        float d2 = Geometry.ClosestPointsSegmentSegment(new Segment(V(-1f, 0f, 0f), V(1f, 0f, 0f)),
            new Segment(V(0f, -1f, 2f), V(0f, 1f, 2f)), out float s, out float u, out _, out _);
        Near(d2, 4.0f, 1e-5);
        Near(s, 0.5f, 1e-5);
        Near(u, 0.5f, 1e-5);

        var tri = new Triangle(V(0f, 0f, 0f), V(1f, 0f, 0f), V(0f, 1f, 0f));
        NearV(Geometry.ClosestPointOnTriangle(V(1f, 1f, 0f), tri), V(0.5f, 0.5f, 0f), 1e-6f);

        float sqrt2 = MathF.Sqrt(2.0f);
        var r45 = VecMath.FromAxisAngle(V(0f, 0f, 1f), MathF.PI / 4.0f);
        var rotated = new OBB(V(0f, 0f, 0f), V(1f, 1f, 1f), r45);
        Near(Geometry.ClosestPointOnOBB(V(5f, 0f, 0f), rotated).x, sqrt2, 1e-5);
        Near(rotated.ToAABB().max.x, sqrt2, 1e-5);

        var cap = new Capsule(V(0f, -1f, 0f), V(0f, 1f, 0f), 0.5f);
        NearV(Geometry.ClosestPointOnCapsule(V(3f, 0f, 0f), cap), V(0.5f, 0f, 0f), 1e-6f);

        // Overlaps
        Check(new Sphere(V(0.9f, 0f, 0f), 0.5f).Intersects(cap), "sphere-capsule hit");
        Check(!new Sphere(V(1.1f, 0f, 0f), 0.5f).Intersects(cap), "sphere-capsule miss");
        Check(cap.Intersects(new Capsule(V(0.9f, 0f, -1f), V(0.9f, 0f, 1f), 0.5f)), "capsule-capsule hit");
        Check(new Sphere(V(0.1f, 0.1f, 0.4f), 0.5f).Intersects(tri), "sphere-triangle hit");
        var unit = new OBB(V(0f, 0f, 0f), V(1f, 1f, 1f));
        var diag = new OBB(V(1.9f, 1.9f, 0f), V(1f, 1f, 1f), r45);
        Check(unit.Intersects(new OBB(V(2f, 0f, 0f), V(1f, 1f, 1f))), "OBB touching");
        Check(!unit.Intersects(new OBB(V(2.1f, 0f, 0f), V(1f, 1f, 1f))), "OBB separated");
        Check(!unit.Intersects(diag), "OBB diagonal separated (SAT)");
        Check(unit.Intersects(new OBB(V(2.3f, 0f, 0f), V(1f, 1f, 1f), r45)), "OBB rotated corner overlaps");
        Check(!new AABB(V(-1f, -1f, -1f), V(1f, 1f, 1f)).Intersects(diag), "AABB-OBB separated");

        // Plane classification
        Plane ground = Plane.FromPointNormal(V(0f, 0f, 0f), V(0f, 1f, 0f));
        Check(ground.Classify(new Sphere(V(0f, 2f, 0f), 1f)) == PlaneSide.Front, "plane front");
        Check(ground.Classify(new Sphere(V(0f, -2f, 0f), 1f)) == PlaneSide.Back, "plane back");
        Check(ground.Classify(new AABB(V(-1f, -1f, -1f), V(1f, 1f, 1f))) == PlaneSide.Intersecting, "plane AABB straddle");
        Check(ground.Classify(new OBB(V(0f, 1.5f, 0f), V(1f, 1f, 1f), r45)) == PlaneSide.Front, "plane OBB front");

        // Ray casts
        Check(new Ray(V(-5f, 0f, 0f), V(1f, 0f, 0f)).Raycast(rotated, out float hitT), "raycast OBB");
        Near(hitT, 5.0f - sqrt2, 1e-4);
        Check(new Ray(V(-5f, 0f, 0f), V(1f, 0f, 0f)).Raycast(cap, out hitT), "raycast capsule side");
        Near(hitT, 4.5f, 1e-4);
        Check(new Ray(V(0f, 5f, 0f), V(0f, -1f, 0f)).Raycast(cap, out hitT), "raycast capsule cap");
        Near(hitT, 3.5f, 1e-4);
        Check(!new Ray(V(-5f, 0f, 0f), V(-1f, 0f, 0f)).Raycast(cap, out _), "raycast capsule miss");

        // Sweeps
        Check(Geometry.Sweep(new Sphere(V(0f, 0f, 0f), 1f), V(10f, 0f, 0f), new Sphere(V(5f, 0f, 0f), 1f), out SweepHit hit), "sweep sphere-sphere");
        Near(hit.t, 0.3f, 1e-5);
        NearV(hit.normal, V(-1f, 0f, 0f), 1e-5f);
        NearV(hit.point, V(4f, 0f, 0f), 1e-5f);
        Check(Geometry.Sweep(new Sphere(V(0f, 5f, 0f), 1f), V(0f, -10f, 0f), ground, out hit), "sweep sphere-plane");
        Near(hit.t, 0.4f, 1e-5);
        var cube = new AABB(V(-1f, -1f, -1f), V(1f, 1f, 1f));
        Check(Geometry.Sweep(new Sphere(V(5f, 5f, 0f), 0.5f), V(-10f, -10f, 0f), cube, out hit), "sweep sphere-AABB edge");
        Near(hit.t, (5.0f - (1.0f + 0.5f / sqrt2)) / 10.0f, 1e-4);
        Check(!Geometry.Sweep(new Sphere(V(5f, 3f, 0f), 0.5f), V(-10f, 0f, 0f), cube, out _), "sweep sphere-AABB miss");
        Check(Geometry.Sweep(new AABB(V(0f, 0f, 0f), V(1f, 1f, 1f)), V(10f, 0f, 0f), new AABB(V(5f, 0f, 0f), V(6f, 1f, 1f)), out hit), "sweep AABB-AABB");
        Near(hit.t, 0.4f, 1e-5);
        NearV(hit.normal, V(-1f, 0f, 0f), 1e-6f);

        // 2D
        Check(Geometry.SegmentIntersect2D(new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(1f, 0f), out Vector2 ip, out _), "segment 2D hit");
        Near(ip.x, 0.5f, 1e-6);
        Vector2[] uShape = [new(0f, 0f), new(3f, 0f), new(3f, 3f), new(2f, 3f), new(2f, 1f), new(1f, 1f), new(1f, 3f), new(0f, 3f)];
        Check(Geometry.PointInPolygon(uShape, new Vector2(0.5f, 2f)), "point in U arm");
        Check(!Geometry.PointInPolygon(uShape, new Vector2(1.5f, 2f)), "point in U notch");
        Check(new Circle(new Vector2(0f, 0f), 1f).Intersects(new Circle(new Vector2(1.9f, 0f), 1f)), "circle-circle");

        // OBB helpers
        OBB moved = Geometry.OBBFromAABB(cube, Matrix4x4Extensions.Translation(1f, 2f, 3f));
        NearV(moved.center, V(1f, 2f, 3f), 1e-5f);
        NearV(moved.halfExtents, V(1f, 1f, 1f), 1e-5f);

        // Frustum
        Frustum f = Geometry.FrustumFromMatrix(PerspectiveFovLH(MathF.PI / 2.0f, 1.0f, 1.0f, 100.0f));
        Check(f.Contains(new Sphere(V(0f, 0f, 50f), 1f)) == ContainmentType.Contains, "frustum contains");
        Check(f.Contains(new Sphere(V(-5f, 0f, 1f), 0.5f)) == ContainmentType.Disjoint, "frustum straddle-near, outside-left");
        Check(f.Contains(new AABB(V(-1f, -1f, 10f), V(1f, 1f, 12f))) == ContainmentType.Contains, "frustum AABB");
        Check(f.Contains(new OBB(V(-200f, 0f, 20f), V(1f, 1f, 1f))) == ContainmentType.Disjoint, "frustum OBB outside");
        Sphere[] spheres = [new(V(0f, 0f, 50f), 1f), new(V(0f, 0f, 0.5f), 0.1f), new(V(0f, 0f, 1f), 0.5f)];
        Span<byte> visible = stackalloc byte[3];
        Check(Geometry.CullSpheres(f, spheres, visible) == 2, "batch cull count");
        Check(visible[0] == 1 && visible[1] == 0 && visible[2] == 1, "batch cull flags");
    }
    // ------------------------------------------------------------
    // XFG.Core.EventX
    // ------------------------------------------------------------
    private enum EvKey { A, B, Alloc, Threads, Throw }

    private static long _sink;

    private static void TestEventX()
    {
        int calls = 0;
        Action<int> add = v => calls += v;
        XFG.Core.EventX<EvKey, int>.Subscribe(EvKey.A, add);
        XFG.Core.EventX<EvKey, int>.Subscribe(EvKey.A, add);
        Check(XFG.Core.EventX<EvKey, int>.Count(EvKey.A) == 2, "duplicate subscription counted twice");
        XFG.Core.EventX<EvKey, int>.Broadcast(EvKey.A, 3);
        Check(calls == 6, "broadcast reaches both registrations");
        Check(XFG.Core.EventX<EvKey, int>.Unsubscribe(EvKey.A, add), "unsubscribe returns true");
        XFG.Core.EventX<EvKey, int>.Broadcast(EvKey.A, 1);
        Check(calls == 7, "one registration left");
        Check(XFG.Core.EventX<EvKey, int>.Unsubscribe(EvKey.A, add) && !XFG.Core.EventX<EvKey, int>.Unsubscribe(EvKey.A, add), "second unsubscribe true, third false");
        Check(!XFG.Core.EventX<EvKey, int>.HasEvent(EvKey.A), "no handlers left");

        bool threw = false;
        try
        {
            XFG.Core.EventX<EvKey, int>.Subscribe(EvKey.A, null!);
        }
        catch (ArgumentNullException)
        {
            threw = true;
        }
        Check(threw && XFG.Core.EventX<EvKey, int>.Count(EvKey.A) == 0, "null handler rejected without creating an entry");

        int order = 0, second = 0;
        Action<int>? selfRemoving = null;
        selfRemoving = _ =>
        {
            order++;
            XFG.Core.EventX<EvKey, int>.Unsubscribe(EvKey.B, selfRemoving!);
        };
        XFG.Core.EventX<EvKey, int>.Subscribe(EvKey.B, selfRemoving);
        XFG.Core.EventX<EvKey, int>.Subscribe(EvKey.B, _ => second++);
        XFG.Core.EventX<EvKey, int>.Broadcast(EvKey.B, 0);
        XFG.Core.EventX<EvKey, int>.Broadcast(EvKey.B, 0);
        Check(order == 1 && second == 2, "unsubscribing during a broadcast applies from the next one");

        var sub = XFG.Core.EventX<EvKey, int, string>.Subscribe(EvKey.B, (_, _) => { });
        Check(XFG.Core.EventX<EvKey, int, string>.Count(EvKey.B) == 1, "subscription handle registered");
        sub.Dispose();
        Check(XFG.Core.EventX<EvKey, int, string>.Count(EvKey.B) == 0, "Subscription.Dispose unsubscribes");
        default(XFG.Core.Subscription<EvKey, Action>).Dispose();

        int after = 0;
        XFG.Core.EventX<EvKey>.Subscribe(EvKey.Throw, () => throw new InvalidOperationException("expected test exception from EventX handler"));
        XFG.Core.EventX<EvKey>.Subscribe(EvKey.Throw, () => after++);
        XFG.Core.EventX<EvKey>.Broadcast(EvKey.Throw);
        Check(after == 1, "a throwing handler does not stop the others");
        XFG.Core.EventX.ThrowOnHandlerException = true;
        bool propagated = false;
        try
        {
            XFG.Core.EventX<EvKey>.Broadcast(EvKey.Throw);
        }
        catch (InvalidOperationException)
        {
            propagated = true;
        }
        XFG.Core.EventX.ThrowOnHandlerException = false;
        Check(propagated, "ThrowOnHandlerException propagates");

        XFG.Core.EventX<EvKey>.Subscribe(EvKey.Alloc, static () => _sink++);
        XFG.Core.EventX<EvKey, int>.Subscribe(EvKey.Alloc, static a => _sink += a);
        XFG.Core.EventX<EvKey, int, float>.Subscribe(EvKey.Alloc, static (a, b) => _sink += a + (long)b);
        XFG.Core.EventX<EvKey, int, float, Vector3>.Subscribe(EvKey.Alloc, static (a, b, c) => _sink += a + (long)c.x);
        XFG.Core.EventX<EvKey, int, float, Vector3, long>.Subscribe(EvKey.Alloc, static (a, b, c, d) => _sink += d);
        for (int pass = 0; pass < 2; pass++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10_000; i++)
            {
                XFG.Core.EventX<EvKey>.Broadcast(EvKey.Alloc);
                XFG.Core.EventX<EvKey, int>.Broadcast(EvKey.Alloc, i);
                XFG.Core.EventX<EvKey, int, float>.Broadcast(EvKey.Alloc, i, 1.0f);
                XFG.Core.EventX<EvKey, int, float, Vector3>.Broadcast(EvKey.Alloc, i, 1.0f, V(1f, 2f, 3f));
                XFG.Core.EventX<EvKey, int, float, Vector3, long>.Broadcast(EvKey.Alloc, i, 1.0f, V(1f, 2f, 3f), 4L);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (pass == 1)
                Check(allocated == 0, $"broadcast allocates nothing (allocated {allocated} bytes over 50,000 broadcasts)");
        }

        const int threads = 8, perThread = 1000;
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
        {
            Action<int>[] handlers = new Action<int>[perThread];
            for (int i = 0; i < perThread; i++)
            {
                int captured = t * perThread + i;
                handlers[i] = v => _ = v + captured;
                XFG.Core.EventX<EvKey, int>.Subscribe(EvKey.Threads, handlers[i]);
            }
            for (int i = 0; i < perThread; i += 2)
                XFG.Core.EventX<EvKey, int>.Unsubscribe(EvKey.Threads, handlers[i]);
        });
        Check(XFG.Core.EventX<EvKey, int>.Count(EvKey.Threads) == threads * perThread / 2, $"parallel subscribe/unsubscribe keeps every registration ({XFG.Core.EventX<EvKey, int>.Count(EvKey.Threads)})");

        XFG.Core.EventX.ClearAllSystems();
        Check(XFG.Core.EventX<EvKey, int>.Count(EvKey.Threads) == 0 && XFG.Core.EventX<EvKey>.Count(EvKey.Alloc) == 0, "ClearAllSystems clears every bus");
    }

    // ------------------------------------------------------------
    // Asset meta files and reconciling them with asset files
    // ------------------------------------------------------------
    private static void TestAssetMeta()
    {
        AssetMeta meta = new() { Guid = "0123456789abcdef0123456789abcdef", Tags = ["forest", "enemy", "enemy", ""] };
        string json = meta.ToJSON();
        string expected = "{\r\n  \"version\": 2,\r\n  \"guid\": \"0123456789abcdef0123456789abcdef\",\r\n  \"tags\": [\r\n    \"enemy\",\r\n    \"forest\"\r\n  ],\r\n  \"importer\": {\r\n    \"import\": {},\r\n    \"process\": {}\r\n  },\r\n  \"items\": []\r\n}\r\n";
        Check(json == expected, "meta JSON is pretty-printed with sorted, distinct tags:\n" + json);
        AssetMeta parsed = AssetMeta.Parse("{ \"guid\": \"0123456789abcdef0123456789abcdef\", \"tags\": [\"a\"], \"importer\": { \"scale\": 2 }, \"custom\": true }");
        Check(parsed.ImportSettings["scale"]!.GetValue<int>() == 2 && parsed.Importer["scale"] is null, "version 1 importer settings move into import");
        string round = parsed.ToJSON();
        Check(round.Contains("\"custom\": true") && round.Contains("\"scale\": 2"), "unknown keys and importer kept on rewrite");
        Check(AssetMeta.Parse(round).ToJSON() == round, "meta round trip is stable");
        Check(AssetMeta.IsValidGuid(AssetMeta.NewGuid()) && !AssetMeta.IsValidGuid("xyz") && !AssetMeta.IsValidGuid(null), "GUID validation");
        Check(AssetMeta.AssetPathOf("Assets/a.png.xmd") == "Assets/a.png" && AssetMeta.IsMetaPath("A.PNG.XMD") && !AssetMeta.IsMetaPath("a.png.xgm") && AssetMeta.IsLegacyMetaPath("A.PNG.XGM"), "meta paths");

        AssetMove folder = new("Assets/A", "Assets/B", true);
        Check(folder.Apply("Assets/A") == "Assets/B" && folder.Apply("Assets/A/x.png") == "Assets/B/x.png", "folder move applies inside");
        Check(folder.Apply("Assets/AB/x.png") == "Assets/AB/x.png" && folder.Apply("Assets/a/y") == "Assets/B/y", "folder move prefix edges");
        Check(new AssetMove("Assets/A", "Assets/B", false).Apply("Assets/A/x") == "Assets/A/x", "file move doesn't touch children");

        const string g1 = "11111111111111111111111111111111";
        const string g2 = "22222222222222222222222222222222";
        const string g3 = "33333333333333333333333333333333";
        Dictionary<string, AssetCacheState> noCache = new();
        static string? NoHash(string path) => null;
        static string Describe(List<AssetReconcileAction> actions) => string.Join("; ", actions.Select(a => $"{a.Kind} {a.Path} {a.From} {a.Guid}"));

        var actions = AssetReconciler.Reconcile([new("Assets/new.png", 10, 1)], [], noCache, NoHash);
        Check(actions.Count == 1 && actions[0].Kind == AssetReconcileKind.Create, "new asset gets a meta: " + Describe(actions));

        actions = AssetReconciler.Reconcile([new("Assets/b/tree.png", 10, 1)], [new("Assets/a/tree.png", g1)], noCache, NoHash);
        Check(actions.Count == 1 && actions[0] is { Kind: AssetReconcileKind.Recover, Path: "Assets/b/tree.png", From: "Assets/a/tree.png", Guid: g1 },
            "moved without its meta, same name: recovered: " + Describe(actions));

        Dictionary<string, AssetCacheState> cache = new() { [g1] = new("Assets/a/tree.png", 99, 1, "aa") };
        actions = AssetReconciler.Reconcile([new("Assets/b/tree.png", 10, 1)], [new("Assets/a/tree.png", g1)], cache, NoHash);
        Check(actions.Count == 2 && actions.Any(a => a.Kind == AssetReconcileKind.Create) && actions.Any(a => a.Kind == AssetReconcileKind.Delete),
            "moved and edited (size differs): no recovery: " + Describe(actions));

        cache = new() { [g1] = new("Assets/a/tree.png", 10, 1, "aa") };
        actions = AssetReconciler.Reconcile([new("Assets/b/oak.png", 10, 2)], [new("Assets/a/tree.png", g1)], cache, p => p == "Assets/b/oak.png" ? "AA" : null);
        Check(actions.Count == 1 && actions[0] is { Kind: AssetReconcileKind.Recover, Guid: g1 }, "moved and renamed, same hash: recovered: " + Describe(actions));

        actions = AssetReconciler.Reconcile([new("Assets/b/tree.png", 10, 1), new("Assets/c/tree.png", 10, 1)], [new("Assets/a/tree.png", g1)], noCache, NoHash);
        Check(actions.Count(a => a.Kind == AssetReconcileKind.Create) == 2 && actions.Count(a => a.Kind == AssetReconcileKind.Delete) == 1,
            "ambiguous match: two new metas, orphan deleted: " + Describe(actions));

        cache = new() { [g2] = new("Assets/orig.png", 5, 1, null) };
        actions = AssetReconciler.Reconcile([new("Assets/orig.png", 5, 1), new("Assets/copy.png", 5, 1)], [new("Assets/orig.png", g2), new("Assets/copy.png", g2)], cache, NoHash);
        Check(actions.Count == 1 && actions[0] is { Kind: AssetReconcileKind.Regenerate, Path: "Assets/copy.png" }, "duplicate GUID: the copy gets a new one: " + Describe(actions));

        actions = AssetReconciler.Reconcile([new("Assets/x.png", 5, 1)], [new("Assets/x.png", "bad")], noCache, NoHash);
        Check(actions.Count == 1 && actions[0].Kind == AssetReconcileKind.Regenerate, "invalid GUID regenerated: " + Describe(actions));

        actions = AssetReconciler.Reconcile([new("Assets/k.png", 5, 1), new("Assets/m/k.png", 5, 1)], [new("Assets/k.png", g3), new("Assets/old/k.png", g3)], noCache, NoHash);
        Check(actions.Count == 2 && actions.Any(a => a is { Kind: AssetReconcileKind.Create, Path: "Assets/m/k.png" }) && actions.Any(a => a is { Kind: AssetReconcileKind.Delete, Path: "Assets/old/k.png" }),
            "orphan whose GUID is still live is never recovered: " + Describe(actions));

        actions = AssetReconciler.Reconcile([new("Assets/gone.png", 1, 1)], [new("Assets/gone.png", g1), new("Assets/deleted.png", g2)], noCache, NoHash);
        Check(actions.Count == 1 && actions[0] is { Kind: AssetReconcileKind.Delete, Path: "Assets/deleted.png" }, "deleted asset: orphan meta deleted: " + Describe(actions));
    }

    private static void TestAssetItemTags()
    {
        int next = 0;
        string NewGuid() => (++next).ToString("x32");
        AssetItemUpdate first = AssetItemTable.Update([], [new("submesh", "Bear/body"), new("submesh", "Face/eyes")], NewGuid);
        first.Items.First(i => i.Path == "Face/eyes").Tags = AssetItem.NormalizeTags(["Eyes", "face", "eyes", " "]);
        Check(first.Items.First(i => i.Path == "Face/eyes").Tags!.SequenceEqual(["Eyes", "face"]), "item tags are trimmed, de-duplicated ignoring case and sorted");
        string eyes = first.Items.First(i => i.Path == "Face/eyes").Guid;

        AssetItemUpdate off = AssetItemTable.Update(first.Items, [new("submesh", "Bear/body")], NewGuid);
        AssetItem missing = off.Items.First(i => i.Path == "Face/eyes");
        Check(missing.Missing && missing.Guid == eyes && missing.Tags!.SequenceEqual(["Eyes", "face"]), "a missing item keeps its GUID and tags");

        AssetItemUpdate on = AssetItemTable.Update(off.Items, [new("submesh", "Bear/body"), new("submesh", "Face/eyes")], NewGuid);
        AssetItem back = on.Items.First(i => i.Path == "Face/eyes");
        Check(!back.Missing && back.Guid == eyes && back.Tags!.Count == 2, "a recovered item gets its GUID and tags back");
        Check(!AssetItemTable.Update(on.Items, [new("submesh", "Bear/body"), new("submesh", "Face/eyes")], NewGuid).Changed, "a reimport with the same items changes nothing");

        AssetMeta meta = AssetMeta.Create();
        meta.Items = on.Items;
        string json = meta.ToJSON();
        Check(json.Contains("\"tags\": [") && AssetMeta.Parse(json).Items.First(i => i.Guid == eyes).Tags!.Count == 2, "item tags round-trip through the meta");
        Check(AssetMeta.Parse(json).Items.First(i => i.Path == "Bear/body").Tags is null, "items without tags write no tags key");
    }

    private static void TestEditorLayout()
    {
        EditorLayoutFile layout = new()
        {
            Window = new EditorLayoutFile.WindowState(200, 120, 1400, 820, true, false),
            ImGuiText = "[Window][###Scene]\nPos=0,0\nSize=800,600\n",
        };
        layout.Panels.Add(new EditorLayoutFile.PanelEntry { Type = "xgEditor.CoreCLR.NavigatorPanel", State = new System.Text.Json.Nodes.JsonObject { ["folder"] = "Assets/Models" } });
        layout.Panels.Add(new EditorLayoutFile.PanelEntry { Type = "xgEditor.CoreCLR.InspectorPanel", Instance = 1, Open = false });
        string json = layout.ToJSON();
        EditorLayoutFile read = EditorLayoutFile.Parse(json);
        Check(read.Window == layout.Window && read.ImGuiText == layout.ImGuiText && read.ToJSON() == json, "the layout round-trips (window, imgui lines, panels)");
        Check(read.Find("xgEditor.CoreCLR.NavigatorPanel", 0)?.State?["folder"]?.GetValue<string>() == "Assets/Models" &&
            read.Find("xgEditor.CoreCLR.InspectorPanel", 1) is { Open: false }, "panel entries keep instance, open state and their own state");
        Check(json.Contains("\"imgui\": [") && json.Contains("\"Pos=0,0\"") && json.EndsWith("\r\n"), "imgui text is stored as lines, pretty-printed with CRLF");

        EditorLayoutFile.Area[] displays = [new(0, 0, 1920, 1040), new(1920, 0, 2560, 1400)];
        EditorLayoutFile.WindowState onSecond = new(2000, 100, 1200, 800, false, false);
        Check(EditorLayoutFile.Clamp(onSecond, displays) == onSecond, "a window on any display stays where it was");
        EditorLayoutFile.WindowState gone = EditorLayoutFile.Clamp(new(50000, 100, 1200, 800, false, true), displays);
        Check(gone.X == 360 && gone.Y == 120 && gone.Width == 1200 && gone.Fullscreen, "a window off every display is centred on the first one, keeping its flags");
        EditorLayoutFile.WindowState huge = EditorLayoutFile.Clamp(new(-9000, -9000, 4000, 3000, false, false), displays);
        Check(huge.Width == 1920 && huge.Height == 1040 && huge.X == 0 && huge.Y == 0, "an oversized off-screen window shrinks to fit the display");
        Check(EditorLayoutFile.Parse("{}").Window is null && EditorLayoutFile.Parse("{}").Panels.Count == 0, "an empty file gives an empty layout");
    }

    private static void TestModelImportSettings()
    {
        ModelImportSettings defaults = ModelImportSettings.FromJSON(new System.Text.Json.Nodes.JsonObject { ["scale"] = 1 });
        Check(defaults.Scale == 1.0f && !defaults.SourceZUp && !defaults.RecalculateNormals && defaults.IsMeshImported("Any"), "an old meta reads with the defaults");

        ModelImportSettings settings = new() { Scale = 0.01f, UpAxis = "z", Normals = "recalculate" };
        settings.SetMeshImported("Face01", false);
        settings.SetMaterial("372a291c26ba4d0489a8be2bd8ec2e9c", "0123456789abcdef0123456789abcdef");
        System.Text.Json.Nodes.JsonObject import = new() { ["animations"] = new System.Text.Json.Nodes.JsonObject() };
        settings.WriteTo(import);
        ModelImportSettings read = ModelImportSettings.FromJSON(import);
        Check(read.SameAs(settings) && import.ContainsKey("animations"), "settings round-trip and keep keys they don't own");
        Check(!read.IsMeshImported("Face01") && read.IsMeshImported("Bear") && read.MaterialOf("372A291C26BA4D0489A8BE2BD8EC2E9C") == "0123456789abcdef0123456789abcdef" &&
            read.MaterialOf("a8c504fd85254fc29221e8a4ad93c39a") is null && import["submeshes"] is System.Text.Json.Nodes.JsonObject,
            "meshes off and submesh materials (by item GUID) read back");
        ModelImportSettings extract = new() { TextureFolder = "Textures", ExtractOnSave = false };
        extract.MaterialEntry("Wood").Asset = "11111111111111111111111111111111";
        extract.MaterialEntry("Metal").Extract = false;
        extract.TextureEntry("wood.png").Folder = "../Shared";
        extract.MaterialEntry("Glass");
        extract.SetPending("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Wood");
        extract.SetPending("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Metal");
        extract.SetPending("cccccccccccccccccccccccccccccccc", string.Empty);
        System.Text.Json.Nodes.JsonObject extractJson = new();
        extract.WriteTo(extractJson);
        ModelImportSettings extractRead = ModelImportSettings.FromJSON(extractJson);
        Check(extractRead.SameAs(extract) && !extractRead.ExtractOnSave && extractRead.TextureFolder == "Textures" &&
            extractRead.Materials.Count == 2 && !extractRead.Materials.ContainsKey("Glass"),
            "materials, textures, folders and extract on save round-trip; default entries aren't written");
        Check(extractRead.Resolve("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "x", out string? p1) == "11111111111111111111111111111111" && p1 is null,
            "a pending FBX material resolves to its extracted .xcm");
        Check(extractRead.Resolve("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "x", out string? p2) is null && p2 == "Metal", "a material not extracted stays pending");
        Check(extractRead.Resolve("dddddddddddddddddddddddddddddddd", "Wood", out _) == "11111111111111111111111111111111", "a submesh without an entry uses its own FBX material");
        Check(extractRead.Resolve("cccccccccccccccccccccccccccccccc", "Wood", out string? p3) is null && p3 is null, "None stays none");
        Check(ModelImportSettings.ResolveFolder("Assets/Models", ".") == "Assets/Models" && ModelImportSettings.ResolveFolder("Assets/Models", "../Shared") == "Assets/Shared" &&
            ModelImportSettings.ResolveFolder("Assets/Models", "Textures") == "Assets/Models/Textures" && ModelImportSettings.ResolveFolder("Assets", "..") is null,
            "folders resolve relative to the FBX and can't leave Assets");
        Check(ModelImportSettings.RelativeFolder("Assets/Models", "Assets/Models") == "." && ModelImportSettings.RelativeFolder("Assets/Models", "Assets/Shared/Mat") == "../Shared/Mat",
            "folders are stored relative to the FBX");
        read.SetMeshImported("Face01", true);
        Check(read.Meshes.Count == 0 && !read.SameAs(settings), "turning a mesh on drops its entry");

        MeshAssets.RawPart Part(string mesh) => new()
        {
            MeshName = mesh,
            MaterialName = "m",
            Positions = [0, 0, 0, 1, 0, 0, 0, 0, 1],
            Normals = [0, 1, 0, 0, 1, 0, 0, 1, 0],
            Indices = [0, 2, 1],
            Channels = MeshAssets.ChannelNormals,
        };
        List<MeshAssets.RawPart> parts = [Part("Bear"), Part("Face01")];
        List<MeshAssets.RawPart> kept = MeshAssets.ApplySettings(parts, settings, "bear.fbx");
        Check(kept.Count == 1 && kept[0].MeshName == "Bear", "meshes turned off are skipped");
        Check(MathF.Abs(kept[0].Normals![1] - 1.0f) < 1e-5f && MathF.Abs(kept[0].Normals![4] - 1.0f) < 1e-5f, "recalculated normals face the file's normals");
        bool threw = false;
        ModelImportSettings allOff = new();
        allOff.SetMeshImported("Bear", false);
        allOff.SetMeshImported("Face01", false);
        try
        {
            MeshAssets.ApplySettings(parts, allOff, "bear.fbx");
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        Check(threw, "turning every mesh off fails the build with a message");
        List<AssetDataFile> files = MeshAssets.ToRawFiles(kept, []);
        Check(files[0].Items.Count == 1 && files[0].Items[0].Path == "Bear/m", "only imported meshes become submesh items");
    }

    private static void TestAssetItems()
    {
        int next = 0;
        string NewGuid() => (++next).ToString("x32");
        ImportedAssetItem[] imported = [new("mesh", "Root/Body"), new("mesh", "Root/Body"), new("hierarchy", "Root")];

        AssetItemUpdate first = AssetItemTable.Update([], imported, NewGuid);
        Check(first.Changed && first.Items.Count == 3 && first.Assigned.Count == 3, "first import assigns every item");
        Check(first.Assigned[0].Occurrence == 0 && first.Assigned[1].Occurrence == 1 && first.Assigned[0].Guid != first.Assigned[1].Guid, "duplicates fall back to occurrence order");
        Check(first.Warnings.Count == 1 && first.Warnings[0].Contains("share the name"), "duplicate names are reported");
        Check(first.Items[0].Kind == "hierarchy" && first.Items[1].Occurrence == 0 && first.Items[2].Occurrence == 1, "items are sorted");

        AssetItemUpdate again = AssetItemTable.Update(first.Items, imported, NewGuid);
        Check(!again.Changed && again.Assigned.SequenceEqual(first.Assigned), "reimport keeps every GUID");

        AssetItemUpdate renamed = AssetItemTable.Update(first.Items, [new("mesh", "Root/Torso"), new("hierarchy", "Root")], NewGuid);
        Check(renamed.Changed && renamed.Items.Count == 4 && renamed.Items.Count(i => i.Missing) == 2, "renamed item is new, old entries stay as missing");
        Check(renamed.Assigned[0].Guid != first.Assigned[0].Guid && renamed.Assigned[1].Guid == first.Assigned[2].Guid, "rename gets a new GUID, others keep theirs");

        AssetItemUpdate restored = AssetItemTable.Update(renamed.Items, imported, NewGuid);
        Check(restored.Assigned.SequenceEqual(first.Assigned) && restored.Items.Single(i => i.Path == "Root/Torso").Missing, "returning items recover their GUIDs");

        string shared = 7.ToString("x32");
        AssetItemUpdate repaired = AssetItemTable.Update(
            [new AssetItem { Kind = "mesh", Path = "A", Guid = shared }, new AssetItem { Kind = "mesh", Path = "B", Guid = shared }, new AssetItem { Kind = "mesh", Path = "C", Guid = new string('0', 32) }, new AssetItem { Kind = "mesh", Path = "C", Guid = 9.ToString("x32") }],
            [new("mesh", "A"), new("mesh", "B"), new("mesh", "C"), new("", "ignored")], NewGuid);
        Check(repaired.Assigned.Count == 3 && repaired.Assigned.Select(a => a.Guid).Distinct().Count() == 3 && repaired.Assigned.All(a => AssetItemTable.IsValidChunkGuid(a.Guid)), "bad stored GUIDs are repaired");
        Check(repaired.Warnings.Count == 4, "repairs and ignored items are reported: " + string.Join("; ", repaired.Warnings));

        AssetMeta meta = new() { Guid = 1.ToString("x32"), Items = restored.Items };
        AssetMeta parsed = AssetMeta.Parse(meta.ToJSON());
        Check(parsed.ToJSON() == meta.ToJSON() && parsed.Items.Count == restored.Items.Count, "items round trip through the meta");
    }

    private sealed class TestMeshImporter : IAssetImporter
    {
        public int Calls;
        public string Id => "test.mesh";
        public int Version => 1;
        public string DataFolder => "Models";
        public string DataExtension => MeshAssets.ProcessedExtension;
        public bool Accepts(string extension) => extension == ".testmesh";
        public IReadOnlyList<AssetDataFile> Import(string sourcePath, System.Text.Json.Nodes.JsonObject settings)
        {
            Calls++;
            const int big = 66000;
            MeshAssets.RawPart quad = new()
            {
                MeshName = "Body",
                MaterialName = "Skin",
                MeshIndex = 0,
                Channels = MeshAssets.ChannelNormals | MeshAssets.ChannelUV0,
                Positions = [0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0],
                Normals = [0, 0, -1, 0, 0, -1, 0, 0, -1, 0, 0, -1],
                UV0 = [0, 1, 1, 1, 1, 0, 0, 0],
                Indices = [0, 1, 2, 0, 2, 3],
            };
            MeshAssets.RawPart large = new()
            {
                MeshName = "Rock",
                MaterialName = string.Empty,
                MeshIndex = 1,
                MaterialIndex = 2,
                Positions = new float[big * 3],
                Indices = [0, 1, (uint)(big - 1)],
            };
            List<MeshAssets.RawNode> nodes =
            [
                new MeshAssets.RawNode { Name = "Root" },
                new MeshAssets.RawNode { Name = "Body", Parent = 0, Mesh = 0, Local = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 1, 2, 3, 1] },
                new MeshAssets.RawNode { Name = "Rock", Parent = 1, Mesh = 1, Local = [2, 0, 0, 0, 0, 2, 0, 0, 0, 0, 2, 0, 0, 0, 0, 1] },
            ];
            return MeshAssets.ToRawFiles([quad, large], nodes);
        }
    }

    private static (bool Wound, bool Mapped) CheckFaces(MeshAssets.RawPart part)
    {
        bool wound = true;
        bool mapped = true;
        for (int t = 0; t < part.Indices.Length; t += 3)
        {
            int a = (int)part.Indices[t], b = (int)part.Indices[t + 1], c = (int)part.Indices[t + 2];
            System.Numerics.Vector3 At(float[] values, int i, int stride) => new(values[i * stride], values[i * stride + 1], values[i * stride + 2]);
            System.Numerics.Vector3 e1 = At(part.Positions, b, 3) - At(part.Positions, a, 3);
            System.Numerics.Vector3 e2 = At(part.Positions, c, 3) - At(part.Positions, a, 3);
            System.Numerics.Vector3 face = System.Numerics.Vector3.Cross(e1, e2);
            if (face.Length() < 1e-6f)
                continue;
            float u1 = part.UV0![b * 2] - part.UV0[a * 2], v1 = part.UV0[b * 2 + 1] - part.UV0[a * 2 + 1];
            float u2 = part.UV0[c * 2] - part.UV0[a * 2], v2 = part.UV0[c * 2 + 1] - part.UV0[a * 2 + 1];
            float area = u1 * v2 - u2 * v1;
            System.Numerics.Vector3 normal = At(part.Normals!, a, 3) + At(part.Normals!, b, 3) + At(part.Normals!, c, 3);
            System.Numerics.Vector3 alongU = (e1 * v2 - e2 * v1) / area;
            System.Numerics.Vector3 alongV = (e2 * u1 - e1 * u2) / area;
            wound &= System.Numerics.Vector3.Dot(face, normal) > 0.0f;
            mapped &= System.Numerics.Vector3.Dot(System.Numerics.Vector3.Cross(normal, alongU), alongV) > 0.0f
                && System.Numerics.Vector3.Dot(alongU, At(part.Tangents!, a, 4)) > 0.0f;
        }
        return (wound, mapped);
    }

    private static void TestPrimitiveAssets()
    {
        MeshAssets.RawPart cube = PrimitiveMeshes.Build(PrimitiveShape.Cube, 1.0f);
        Check(cube.VertexCount == 24 && cube.Indices.Length == 36, "the cube has 24 vertices and 12 triangles");
        Check(cube.Positions.All(v => MathF.Abs(MathF.Abs(v) - 0.5f) < 1e-5f), "the cube's corners are at +-size/2");
        MeshAssets.RawPart sphere = PrimitiveMeshes.Build(PrimitiveShape.Sphere, 2.0f, 16, 8);
        Check(sphere.VertexCount == 17 * 9 && sphere.Indices.Length == 16 * 8 * 6, "the sphere has (segments+1)*(rings+1) vertices and two triangles per cell");
        bool onSurface = true;
        for (int i = 0; i < sphere.VertexCount; i++)
        {
            float x = sphere.Positions[i * 3], y = sphere.Positions[i * 3 + 1], z = sphere.Positions[i * 3 + 2];
            float nx = sphere.Normals![i * 3], ny = sphere.Normals[i * 3 + 1], nz = sphere.Normals[i * 3 + 2];
            onSurface &= MathF.Abs(MathF.Sqrt(x * x + y * y + z * z) - 1.0f) < 1e-4f && MathF.Abs(nx * nx + ny * ny + nz * nz - 1.0f) < 1e-4f;
        }
        Check(onSurface, "sphere vertices lie at the radius with unit normals");
        MeshAssets.RawPart plane = PrimitiveMeshes.Build(PrimitiveShape.Plane, 10.0f);
        Check(plane.VertexCount == 4 && plane.Indices.Length == 6 && plane.Positions.Where((_, i) => i % 3 == 1).All(y => y == 0.0f) && plane.Positions.Max() == 5.0f,
            "the plane lies on y = 0 with side = size");
        Check(cube.Indices.All(i => i < cube.VertexCount) && sphere.Indices.All(i => i < sphere.VertexCount), "indices are in range");
        foreach (PrimitiveShape shape in Enum.GetValues<PrimitiveShape>())
        {
            (bool wound, bool mapped) = CheckFaces(PrimitiveMeshes.Build(shape, 1.0f, 16, 8));
            Check(wound, $"the {shape} primitive's triangles face along their normals");
            Check(mapped, $"the {shape} primitive's texture isn't mirrored and its tangents follow U");
        }

        string root = Path.Combine(Path.GetTempPath(), "xge-primitive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string guid = "abcdef00000000000000000000000009";
            string source = Path.Combine(root, "ball.xcp");
            File.WriteAllText(source, "{ \"shape\": \"sphere\", \"size\": 1, \"segments\": 8, \"rings\": 4 }");
            AssetMeta meta = new() { Guid = guid };
            AssetPipeline pipeline = new(Path.Combine(root, "data")) { LowerCaseFolders = true };
            PrimitiveAssets.Register(pipeline);
            MeshAssets.Register(pipeline);
            AssetBuildRequest request = new(guid, source, null, meta.ImportSettings, meta.ProcessSettings, meta.Items, items =>
            {
                AssetItemUpdate update = AssetItemTable.Update(meta.Items, items);
                meta.Items = update.Items;
                return update;
            });
            Check(pipeline.Build(request).Status == AssetBuildStatus.Imported, "a .xcp primitive builds");
            string? xdv = pipeline.FindFile(guid, ".xdv");
            Check(xdv is not null && Path.GetFileName(Path.GetDirectoryName(xdv)) == "models", "the model data goes in the lower-case models folder");
            Check(xdv is not null && Resources.ValidateChunkFile(File.ReadAllBytes(xdv)) == ChunkFileStatus.Valid, "the primitive's model data is valid for the native reader");
            Check(meta.Items.Count == 4 && meta.Items.Any(i => i.Kind == MeshAssets.SubmeshKind && i.Path == "sphere/default")
                && meta.Items.Count(i => i.Kind == CollisionAssets.Kind) == 2, "one submesh item, the hierarchy and two collision items");
            string? xdc = pipeline.FindFile(guid, CollisionAssets.ProcessedExtension);
            Check(xdc is not null && CollisionAssets.ReadSummary(xdc) is { HasHull: true, HasMesh: false }, "a sphere primitive cooks a convex hull");

            File.WriteAllText(source, "{ \"shape\": \"teapot\" }");
            AssetBuildResult bad = pipeline.Build(request with { });
            Check(bad.Status == AssetBuildStatus.Failed && bad.Error!.Contains("teapot"), "an unknown shape fails with its name");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void TestMeshlets()
    {
        MeshAssets.RawPart sphere = PrimitiveMeshes.Build(PrimitiveShape.Sphere, 1.0f, 48, 24);
        MeshletSet set = MeshletBuilder.Build(sphere.Positions, sphere.Indices);
        int triangles = sphere.Indices.Length / 3;
        Check(set.Meshlets.Count > 1, "a sphere splits into several meshlets");
        Check(set.Meshlets.All(m => m.VertexCount <= MeshletBuilder.MaxVertices && m.TriangleCount <= MeshletBuilder.MaxTriangles), "meshlets stay within 64 vertices and 124 triangles");
        Check(set.Meshlets.Sum(m => (long)m.TriangleCount) == triangles && set.Triangles.Count == triangles * 3, "every triangle lands in one meshlet");
        HashSet<(uint, uint, uint)> expected = new();
        for (int i = 0; i < triangles; i++)
            expected.Add((sphere.Indices[i * 3], sphere.Indices[i * 3 + 1], sphere.Indices[i * 3 + 2]));
        HashSet<(uint, uint, uint)> found = new();
        bool inside = true;
        bool cone = true;
        foreach (Meshlet m in set.Meshlets)
        {
            for (uint i = 0; i < m.TriangleCount; i++)
            {
                uint[] corner = new uint[3];
                for (int k = 0; k < 3; k++)
                {
                    uint vertex = set.Vertices[(int)(m.VertexOffset + set.Triangles[(int)((m.TriangleOffset + i) * 3 + k)])];
                    corner[k] = vertex;
                    float dx = sphere.Positions[vertex * 3] - m.CenterX, dy = sphere.Positions[vertex * 3 + 1] - m.CenterY, dz = sphere.Positions[vertex * 3 + 2] - m.CenterZ;
                    inside &= MathF.Sqrt(dx * dx + dy * dy + dz * dz) <= m.Radius + 1e-4f;
                }
                found.Add((corner[0], corner[1], corner[2]));
            }
            cone &= m.ConeCutoff > 0.0f && MathF.Abs(m.ConeX * m.ConeX + m.ConeY * m.ConeY + m.ConeZ * m.ConeZ - 1.0f) < 1e-3f;
        }
        Check(found.SetEquals(expected), "meshlet triangles are the mesh's triangles, same winding");
        Check(inside, "every meshlet vertex lies in its bounding sphere");
        Check(cone, "sphere meshlets have a tight, unit normal cone");

        float[] quad = { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 };
        MeshletSet small = MeshletBuilder.Build(quad, new uint[] { 0, 2, 1, 0, 3, 2 });
        Check(small.Meshlets.Count == 1 && small.Meshlets[0].VertexCount == 4 && small.Meshlets[0].TriangleCount == 2, "a quad is one meshlet of 4 vertices");
        Check(MathF.Abs(small.Meshlets[0].ConeCutoff - 1.0f) < 1e-5f && MathF.Abs(MathF.Abs(small.Meshlets[0].ConeZ) - 1.0f) < 1e-5f, "a flat meshlet's cone is its normal");
        var packed = MeshletBuilder.Pack(small);
        Check(packed.Records.Length == MeshletBuilder.RecordSize && packed.Vertices.Length == 16 && packed.Triangles.Length == 8, "packed sizes (records, uint32 vertices, triangles padded to 4)");
        Check(MeshletBuilder.Build(quad, Array.Empty<uint>()).Meshlets.Count == 0, "no triangles, no meshlets");
    }

    private static void TestMeshAssets()
    {
        string root = Path.Combine(Path.GetTempPath(), "xge-mesh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string library = Path.Combine(root, "Library", "Data");
            string source = Path.Combine(root, "rock.testmesh");
            const string guid = "abcdef00000000000000000000000002";
            File.WriteAllText(source, "mesh");
            AssetMeta meta = new() { Guid = guid };
            TestMeshImporter importer = new();
            AssetPipeline pipeline = new(library);
            pipeline.Register(importer);
            MeshAssets.Register(pipeline);
            AssetBuildStatus Build()
            {
                AssetBuildRequest request = new(guid, source, null, meta.ImportSettings, meta.ProcessSettings, meta.Items, items =>
                {
                    AssetItemUpdate update = AssetItemTable.Update(meta.Items, items);
                    meta.Items = update.Items;
                    return update;
                });
                return pipeline.Build(request).Status;
            }

            Check(Build() == AssetBuildStatus.Imported, "mesh build imports");
            Check(pipeline.CanImport("a/b.FBX"), "FBX sources are importable");
            Check(meta.Items.Count == 3 && meta.Items.Count(i => i.Kind == MeshAssets.SubmeshKind) == 2 && meta.Items.Any(i => i.Path == "Body/Skin") && meta.Items.Any(i => i.Path == "Rock/material2"),
                "items are one per submesh (mesh/material path, unnamed materials numbered) plus the hierarchy");
            string[] names = [".xrv", ".xrh", ".xdv", ".xdh"];
            Check(names.All(e => pipeline.FindFile(guid, e) is not null), "raw and processed mesh and hierarchy files are stored");
            byte[] xdv = File.ReadAllBytes(pipeline.FindFile(guid, ".xdv")!);
            byte[] xdh = File.ReadAllBytes(pipeline.FindFile(guid, ".xdh")!);
            Check(Resources.ValidateChunkFile(xdv) == ChunkFileStatus.Valid && Resources.ValidateChunkFile(xdh) == ChunkFileStatus.Valid, "processed files are valid for the native reader");

            ChunkFile meshes = ChunkFile.Parse(xdv);
            ChunkItem body = meshes.Items[0];
            ChunkItem rock = meshes.Items[1];
            byte[] header = body.Chunks.First(c => c.Type == MeshAssets.VertexHeaderChunk).Data;
            Check(BitConverter.ToInt32(header, 0) == 4 && BitConverter.ToInt32(header, 4) == 6 && BitConverter.ToInt32(header, 8) == MeshAssets.Stride,
                "the header has counts and the 52-byte stride");
            byte[] vertices = body.Chunks.First(c => c.Type == MeshAssets.VerticesChunk).Data;
            Check(vertices.Length == 4 * MeshAssets.Stride && BitConverter.ToSingle(vertices, MeshAssets.Stride + 0) == 1.0f && BitConverter.ToSingle(vertices, 20) == -1.0f
                && BitConverter.ToSingle(vertices, 44) == 1.0f && vertices[48] == 255, "vertices interleave position, normal, tangent, uv and color");
            Check(body.Chunks.Any(c => c.Type == MeshAssets.Indices16Chunk) && rock.Chunks.Any(c => c.Type == MeshAssets.Indices32Chunk), "indices are 16-bit when they fit, otherwise 32-bit");
            byte[] rockVertices = rock.Chunks.First(c => c.Type == MeshAssets.VerticesChunk).Data;
            Check(BitConverter.ToSingle(rockVertices, 16) == 1.0f && BitConverter.ToSingle(rockVertices, 24) == 1.0f && BitConverter.ToSingle(rockVertices, 36) == 1.0f,
                "missing normals and tangents get defaults");

            ChunkFile hierarchy = ChunkFile.Parse(xdh);
            byte[] nodes = hierarchy.Items.Single().Chunks.First(c => c.Type == MeshAssets.NodesChunk).Data;
            int count = BitConverter.ToInt32(nodes, 0);
            int rockWorld = 8 + 2 * MeshAssets.ProcessedNodeSize + 144;
            Check(count == 3 && BitConverter.ToSingle(nodes, rockWorld) == 2.0f && BitConverter.ToSingle(nodes, rockWorld + 48) == 1.0f && BitConverter.ToSingle(nodes, rockWorld + 56) == 3.0f,
                "world matrices combine the local transforms down the hierarchy");

            Check(pipeline.ManifestOf(guid)!.Tags.SequenceEqual(["@mesh:normals", "@mesh:uv"]), "mesh import tags");

            meta.ProcessSettings["test"] = 1;
            Check(Build() == AssetBuildStatus.Processed && importer.Calls == 1, "reprocessing reuses the stored raw files");
            string bodyGuid = meta.Items.First(i => i.Path == "Body/Skin").Guid;
            Directory.Delete(Path.Combine(root, "Library"), true);
            Check(Build() == AssetBuildStatus.Imported && meta.Items.First(i => i.Path == "Body/Skin").Guid == bodyGuid, "deleting Library keeps submesh GUIDs");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    private sealed class CountingImporter : IAssetImporter
    {
        public int Calls;
        public string Id => "test.import";
        public int Version { get; set; } = 1;
        public string DataFolder => "Models";
        public string DataExtension => ".xdv";
        public bool Accepts(string extension) => extension == ".src";
        public IReadOnlyList<AssetDataFile> Import(string sourcePath, System.Text.Json.Nodes.JsonObject settings)
        {
            Calls++;
            string text = File.ReadAllText(sourcePath);
            if (text == "bad")
                throw new InvalidDataException("bad source");
            byte[] data = System.Text.Encoding.UTF8.GetBytes(text.Trim());
            return [new AssetDataFile(".xrv", ChunkTag.Make("XRV "), [new AssetDataItem("mesh", "Root/Body", [new ChunkData(ChunkTag.Make("PVEC"), data)])])];
        }
    }

    private sealed class CountingProcessor : IAssetProcessor
    {
        public int Calls;
        public string Id => "test.process";
        public int Version => 1;
        public bool Accepts(string rawExtension) => rawExtension == ".xrv";
        public AssetDataFile Process(AssetDataFile raw, System.Text.Json.Nodes.JsonObject settings)
        {
            Calls++;
            return new AssetDataFile(".xdv", ChunkTag.Make("XDV "), raw.Items.Select(i => new AssetDataItem(i.Kind, i.Path, [new ChunkData(ChunkTag.Make("VTXS"), i.Chunks[0].Data)])).ToList(),
                Tags: ["@test:" + (settings["quality"]?.ToString() ?? "base"), "@Test:Mesh"]);
        }
    }

    private const string SampleShader = """
        #include "surface.common.hlsli"
        //@group Surface
        //@texture Albedo color
        //@param Roughness float 0.5
        //@group Tint
        //@param Tint_color color 1,0.5,0.25,1
        //@texture Tint_mask luminance
        //@param Mask_strength float 1
        float4 PSMain() : SV_Target { return 1; }
        """;

    private static void TestShaderAnnotations()
    {
        ShaderAnnotations parsed = ShaderAnnotations.Parse(SampleShader);
        Check(parsed.Errors.Count == 0, "the sample parses without errors");
        Check(parsed.Groups.SequenceEqual(["Surface", "Tint"]), "groups keep first-use order");
        Check(parsed.Params.Select(p => (p.Name, p.Slot)).SequenceEqual([("Roughness", 0), ("Tint_color", 1), ("Mask_strength", 2)]), "params take slots in declaration order");
        Check(parsed.Textures.Select(t => (t.Name, t.Slot, t.Usage)).SequenceEqual([("Albedo", 0, ShaderTextureUsage.Color), ("Tint_mask", 1, ShaderTextureUsage.Luminance)]), "textures take slots in declaration order");
        ShaderParam tint = parsed.FindParam("Tint_color")!;
        Check(tint.Type == ShaderParamType.Color && tint.Default.SequenceEqual([1.0f, 0.5f, 0.25f, 1.0f]) && tint.Components == 4, "a color default fills xyzw");
        Check(parsed.FindParam("Roughness")!.Default.SequenceEqual([0.5f, 0.0f, 0.0f, 0.0f]), "a float default fills x");
        Check(parsed.Entries("Tint").Select(e => e is ShaderParam p ? p.Name : ((ShaderTexture)e).Name).SequenceEqual(["Tint_color", "Tint_mask", "Mask_strength"]), "a group mixes params and textures in declaration order");
        Check(ShaderAnnotations.DisplayName("Tint_color") == "Tint color", "underscores show as spaces");

        ShaderAnnotations ungrouped = ShaderAnnotations.Parse("//@param Tint color\n//@texture Albedo color");
        Check(ungrouped.Groups.SequenceEqual([ShaderAnnotations.DefaultGroup]) && ungrouped.FindParam("Tint")!.Default.SequenceEqual([1.0f, 1.0f, 1.0f, 1.0f]), "entries before any group go in General; colors default to white");
        Check(ShaderAnnotations.Parse("//@param A vec9").Errors.Count == 1, "an unknown type is an error");
        Check(ShaderAnnotations.Parse("//@param A float\n//@texture A color").Errors.Count == 1, "a name declared twice is an error");
        Check(ShaderAnnotations.Parse("//@param bad-name float").Errors.Count == 1, "names are letters, digits and _");
        Check(ShaderAnnotations.Parse(string.Join("\n", Enumerable.Range(0, 5).Select(i => $"//@param P{i} float"))).Errors.Count == 1, "at most four params");
        Check(ShaderAnnotations.Parse("//@unknown x").Errors.Count == 1, "an unknown annotation is an error");
        Check(ShaderAnnotations.Parse("//@param A float").Tags == ShaderPassTags.Default, "pass tags default to Forward, DepthOnly and ShadowCaster");
        uint[] header = [0x07230203, 0x00010600, 0, 10, 0];
        static byte[] Words(IEnumerable<uint> words) => words.SelectMany(BitConverter.GetBytes).ToArray();
        Check(new uint[] { 0x000100FC, 0x00011140, 0x00011504 }.All(cut => ShaderAssets.CutsPixels(Words(header.Append(0x00020011u).Append(1u).Append(cut)))),
            "a pixel stage that discards is seen as cutting pixels out");
        Check(!ShaderAssets.CutsPixels(Words(header.Append(0x00020011u).Append(0x000100FCu).Append(0x000100FDu))) && !ShaderAssets.CutsPixels([1, 2, 0, 0]),
            "operands and other bytes aren't taken for a discard");
        Check(ShaderAnnotations.Parse("//@tags Forward\n//@tags Outline").Tags == (ShaderPassTags.Forward | ShaderPassTags.Outline), "//@tags lines replace the default and add up");
        Check(ShaderAnnotations.Parse("//@tags Forward Shiny").Errors.Count == 1, "an unknown pass tag is an error");
        Check(ShaderAnnotations.Parse("//@param A float").Kind == SurfaceShaderKind.Surface && ShaderAnnotations.Parse("//@pass fullscreen").Kind == SurfaceShaderKind.Fullscreen, "//@pass fullscreen makes a pass shader");
        Check(ShaderAnnotations.Parse("//@pass sideways").Errors.Count == 1 && ShaderAnnotations.Parse("//@pass fullscreen now").Errors.Count == 1, "//@pass takes surface or fullscreen");
        Check(ShaderAnnotations.UsesEvaluateSurface("XGSurface EvaluateSurface(XGSurfaceInput input) { }")
            && !ShaderAnnotations.UsesEvaluateSurface("float4 PSMain(PSInput input) : SV_Target { }")
            && !ShaderAnnotations.UsesEvaluateSurface("XGSurface EvaluateSurface(XGSurfaceInput i) { }\nfloat4 PSMain(PSInput input) : SV_Target { }"),
            "EvaluateSurface without a PSMain gets the generated entry points");

        ShaderAnnotations options = ShaderAnnotations.Parse("//@param Tiling float2 2,3 notchtags=u,v range=0,16\n"
            + "//@param Fade float 0.35 notchtags=\"near=#c8a040\" range=0,1\n//@param Tint color 1,0.5,0.25,1\n//@param Plain float 1");
        ShaderParam tiling = options.FindParam("Tiling")!;
        Check(options.Errors.Count == 0 && tiling.NotchTags == "u,v" && tiling.Min == 0.0f && tiling.Max == 16.0f && tiling.Default.SequenceEqual([2.0f, 3.0f, 0.0f, 0.0f]),
            "notchtags= and range= are read beside the default");
        Check(options.FindParam("Fade")!.NotchTags == "near=#c8a040", "a quoted notchtags value keeps its colour");
        ShaderParam color = options.FindParam("Tint")!;
        Check(color.NotchTags == "r,g,b,a" && color.HasRange && color.Max == 1.0f, "colour params default to r,g,b,a over 0..1");
        Check(options.FindParam("Plain")!.NotchTags is null && !options.FindParam("Plain")!.HasRange, "params without options have no tags or range");
        Check(ShaderAnnotations.Parse("//@param A float notchtags=\"x, y\"").Errors.Count == 1, "more notch tags than components is an error");
        Check(ShaderAnnotations.Parse("//@param A float range=2,1").Errors.Count == 1, "a range with min >= max is an error");
        Check(ShaderAnnotations.Parse("//@param A float speed=2").Errors.Count == 1, "an unknown option is an error");
        Check(ShaderAnnotations.Parse("//@texture A color range=0,1").Errors.Count == 1, "textures take no options");

        byte[] packed = ShaderAssets.PackParams(parsed.Params);
        Check(packed.Length == 3 * ShaderAssets.ParamRecordSize && Encoding.UTF8.GetString(packed, ShaderAssets.ParamRecordSize, 10) == "Tint_color"
            && BitConverter.ToInt32(packed, ShaderAssets.ParamRecordSize + 36) == 1 && BitConverter.ToSingle(packed, ShaderAssets.ParamRecordSize + 44) == 0.5f,
            "SHPR records hold name, type, slot and default (native ShaderParamInfo layout)");
        Check(ShaderAssets.PackTextures(parsed.Textures).Length == 2 * ShaderAssets.TextureRecordSize, "SHTX records are 40 bytes");
    }

    private sealed class FakeShaderCompiler : IShaderCompiler
    {
        public string Key => Problem is null ? "fake" : "fake;none";
        public string? Problem { get; set; }
        public int Calls;

        public byte[] Compile(byte[] source, string sourceDirectory, string fileName, int stage, int backend, ShaderEntry entry)
        {
            Calls++;
            if (Encoding.UTF8.GetString(source).Contains("SYNTAX ERROR"))
                throw new InvalidDataException($"{fileName}(1): error: syntax error");
            return [(byte)stage, (byte)backend, 0, 0];
        }
    }

    private static void TestMaterialAsset()
    {
        const string shader = "5ade00000000000000000000000000a1";
        const string texture = "2fea62e89b894139bd1b04ec9d1ee318";
        const string chunk = "c39ed6f215e94d1f82e431b61957f9f0";
        MaterialAsset material = new() { Shader = shader };
        material.Params["Tint_color"] = [1.0f, 0.85f, 0.2f, 1.0f];
        material.Textures["Albedo"] = texture;
        material.Textures["Tint_mask"] = texture + "/" + chunk;
        string json = material.ToJSON();
        MaterialAsset parsed = MaterialAsset.Parse(json);
        Check(parsed.SameAs(material) && parsed.Shader == shader && parsed.Params["Tint_color"][1] == 0.85f, "JSON round trip");
        Check(json.EndsWith("\r\n") && json.Contains("\r\n  \"shader\""), "materials are pretty-printed with CRLF");
        Check(MaterialAsset.Parse("{ \"shader\": \"\", \"params\": { \"Roughness\": 0.25 } }").Params["Roughness"][0] == 0.25f, "a scalar param reads as x");
        Check(material.ReferencedGuids().Distinct().Count() == 2, "references: the shader and the texture file");

        MaterialAsset unpacked = MaterialAssets.Unpack(MaterialAssets.Pack(material));
        Check(unpacked.SameAs(material), "pack and unpack keep the shader, params and texture breadcrumbs");
        byte[] header = MaterialAssets.Pack(material)[0].Data;
        ResourceGUID shaderGuid = ResourceID.Parse(shader).File;
        Check(BitConverter.ToUInt64(header, 12) == shaderGuid.Hi && BitConverter.ToUInt64(header, 20) == shaderGuid.Lo, "MTHD stores the shader as a native ResourceGUID");

        MaterialAsset moved = material.Clone();
        Check(moved.ReplaceGuid(texture, "00000000000000000000000000000abc") && moved.Textures["Tint_mask"] == "00000000000000000000000000000abc/" + chunk
            && !material.SameAs(moved), "ReplaceGuid repairs texture breadcrumbs and keeps the chunk");
        Check(moved.ReplaceGuid(shader, "00000000000000000000000000000def") && moved.Shader == "00000000000000000000000000000def", "ReplaceGuid repairs the shader");

        string root = Path.Combine(Path.GetTempPath(), "xge-material-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string library = Path.Combine(root, "Library", "Data");
            FakeShaderCompiler compiler = new();
            AssetPipeline pipeline = new(library);
            ShaderAssets.Register(pipeline, compiler);
            MaterialAssets.Register(pipeline);
            AssetBuildResult BuildAsset(string guid, string path)
            {
                AssetMeta meta = new() { Guid = guid };
                return pipeline.Build(new AssetBuildRequest(guid, path, null, meta.ImportSettings, meta.ProcessSettings, meta.Items, items =>
                {
                    AssetItemUpdate update = AssetItemTable.Update(meta.Items, items);
                    meta.Items = update.Items;
                    return update;
                }));
            }

            string shaderPath = Path.Combine(root, "surface.sample.hlsl");
            File.WriteAllText(shaderPath, SampleShader);
            Check(BuildAsset(shader, shaderPath).Status == AssetBuildStatus.Imported && compiler.Calls == 6, "a shader compiles six times (VS, PS, shadow VS x DXIL, SPIR-V)");
            string xds = pipeline.FindFile(shader, ShaderAssets.ProcessedExtension)!;
            Check(Path.GetFileName(Path.GetDirectoryName(xds)) == "Shaders" && Resources.ValidateChunkFile(File.ReadAllBytes(xds)) == ChunkFileStatus.Valid, "the .xds lands in Shaders and the native reader accepts it");
            List<ChunkData> chunks = ChunkFile.Parse(File.ReadAllBytes(xds)).Items.Single().Chunks;
            Check(chunks.Where(c => c.Type == ShaderAssets.BytecodeChunk).Select(c => c.Extra).Order().SequenceEqual([0x100UL, 0x101UL, 0x102UL, 0x200UL, 0x201UL, 0x202UL]), "SHBC Extra = stage | backend << 8");
            Check(BitConverter.ToUInt32(chunks.Single(c => c.Type == ShaderAssets.TagsChunk).Data) == (uint)ShaderPassTags.Default, "SHTG holds the default pass tags");
            Check(pipeline.ManifestOf(shader)!.Tags.SequenceEqual(["@shader:3params", "@shader:2textures"]), "shader import tags count params and textures");

            File.WriteAllText(shaderPath, SampleShader + "\nSYNTAX ERROR");
            AssetBuildResult failed = BuildAsset(shader, shaderPath);
            Check(failed.Status == AssetBuildStatus.Failed && failed.Error!.Contains("syntax error") && File.Exists(xds), "a compile error fails the build with dxc's message and keeps the last .xds");

            const string passGuid = "0000000000000000000000000000e002";
            string passPath = Path.Combine(root, "pass.sample.hlsl");
            File.WriteAllText(passPath, "//@pass fullscreen\n#include \"pass.common.hlsli\"\nfloat4 PSMain(XGFullscreenOutput input) : SV_Target { return XGSampleInput(0, input.uv); }\n");
            int callsBefore = compiler.Calls;
            Check(BuildAsset(passGuid, passPath).Status == AssetBuildStatus.Imported && compiler.Calls == callsBefore + 4, "a pass shader compiles four times (VS, PS x DXIL, SPIR-V)");
            List<ChunkData> passChunks = ChunkFile.Parse(File.ReadAllBytes(pipeline.FindFile(passGuid, ShaderAssets.ProcessedExtension)!)).Items.Single().Chunks;
            Check(BitConverter.ToUInt32(passChunks.Single(c => c.Type == ShaderAssets.KindChunk).Data) == (uint)SurfaceShaderKind.Fullscreen
                && BitConverter.ToUInt32(passChunks.Single(c => c.Type == ShaderAssets.TagsChunk).Data) == (uint)ShaderPassTags.None
                && pipeline.ManifestOf(passGuid)!.Tags.Contains("@shader:pass"), "a pass shader has SHPK Fullscreen, no pass tags and @shader:pass");
            Check(ShaderAnnotations.IsPassShader(passPath) && !ShaderAnnotations.IsPassShader(shaderPath)
                && !ShaderAnnotations.IsPassShader(Path.Combine(root, "missing.hlsl")), "IsPassShader tells pass shaders from surface shaders, and a missing file is not one");
            File.WriteAllText(passPath, "float4 PSMain() : SV_Target { return 1; }\n");
            File.SetLastWriteTimeUtc(passPath, DateTime.UtcNow.AddSeconds(5));
            Check(!ShaderAnnotations.IsPassShader(passPath), "IsPassShader rereads a changed file");

            const string surfaceGuid = "0000000000000000000000000000e003";
            string surfacePath = Path.Combine(root, "surface.generated.hlsl");
            File.WriteAllText(surfacePath, "#include \"surface.common.hlsli\"\nXGSurface EvaluateSurface(XGSurfaceInput input) { return XGDefaultSurface(input); }\n");
            callsBefore = compiler.Calls;
            Check(BuildAsset(surfaceGuid, surfacePath).Status == AssetBuildStatus.Imported && compiler.Calls == callsBefore + 8, "an EvaluateSurface shader compiles eight times (VS, PS, shadow VS, G-buffer PS x DXIL, SPIR-V)");
            List<ChunkData> surfaceChunks = ChunkFile.Parse(File.ReadAllBytes(pipeline.FindFile(surfaceGuid, ShaderAssets.ProcessedExtension)!)).Items.Single().Chunks;
            Check(surfaceChunks.Where(c => c.Type == ShaderAssets.BytecodeChunk).Select(c => c.Extra).Order().SequenceEqual([0x100UL, 0x101UL, 0x102UL, 0x103UL, 0x200UL, 0x201UL, 0x202UL, 0x203UL]), "the G-buffer stage is SHBC stage 3");

            string missingLibrary = Path.Combine(root, "Missing", "Data");
            AssetBuildResult BuildWith(FakeShaderCompiler with)
            {
                AssetPipeline other = new(missingLibrary);
                ShaderAssets.Register(other, with);
                AssetMeta meta = new() { Guid = surfaceGuid };
                return other.Build(new AssetBuildRequest(surfaceGuid, surfacePath, null, meta.ImportSettings, meta.ProcessSettings, meta.Items, items => AssetItemTable.Update(meta.Items, items)));
            }
            File.WriteAllText(surfacePath, SampleShader);
            FakeShaderCompiler missing = new() { Problem = "not installed" };
            string uncompiled = Path.Combine(missingLibrary, "Shaders", surfaceGuid + ShaderAssets.ProcessedExtension);
            Check(BuildWith(missing).Status == AssetBuildStatus.Imported && missing.Calls == 0 && Resources.ValidateChunkFile(File.ReadAllBytes(uncompiled)) == ChunkFileStatus.Valid,
                "without a compiler a shader still builds a valid .xds");
            List<ChunkData> bare = ChunkFile.Parse(File.ReadAllBytes(uncompiled)).Items.Single().Chunks;
            Check(bare.All(c => c.Type != ShaderAssets.BytecodeChunk) && bare.Single(c => c.Type == ShaderAssets.ParamsChunk).Data.Length == 3 * ShaderAssets.ParamRecordSize
                && bare.Single(c => c.Type == ShaderAssets.TexturesChunk).Data.Length == 2 * ShaderAssets.TextureRecordSize, "it holds the params and textures, and no bytecode");
            Check(File.ReadAllText(uncompiled + ".json").Contains("@shader:uncompiled") && BuildWith(missing).Status == AssetBuildStatus.UpToDate, "it's tagged uncompiled and isn't built again");
            FakeShaderCompiler found = new();
            Check(BuildWith(found).Status is AssetBuildStatus.Imported or AssetBuildStatus.Processed && found.Calls == 6
                && ChunkFile.Parse(File.ReadAllBytes(uncompiled)).Items.Single().Chunks.Count(c => c.Type == ShaderAssets.BytecodeChunk) == 6
                && !File.ReadAllText(uncompiled + ".json").Contains("@shader:uncompiled"), "a shader compiles by itself once the compiler is there");

            const string materialGuid = "0000000000000000000000000000e001";
            string materialPath = Path.Combine(root, "Bear.xcm");
            material.Write(materialPath);
            Check(BuildAsset(materialGuid, materialPath).Status == AssetBuildStatus.Imported, "a material builds");
            string xdm = pipeline.FindFile(materialGuid, MaterialAssets.ProcessedExtension)!;
            Check(Path.GetFileName(Path.GetDirectoryName(xdm)) == "Materials" && Resources.ValidateChunkFile(File.ReadAllBytes(xdm)) == ChunkFileStatus.Valid, "the .xdm lands in Materials and the native reader accepts it");
            Check(MaterialAssets.Unpack(ChunkFile.Parse(File.ReadAllBytes(xdm)).Items.Single().Chunks).SameAs(material), "the .xdm holds the material");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void TestFormerNames()
    {
        Check(ComponentTypeKeys.Current("xg.ObjectDriverComponent, xgSharedKit.Managed") == "xg.ArchetypeDriver, xgSharedKit.Managed",
            "a component saved under its old type name maps to the renamed type");
        Check(ComponentTypeKeys.Current("xg.Camera, xgSharedKit.Managed") == "xg.Camera, xgSharedKit.Managed", "a current type key stays as it is");
        Check(ComponentTypeKeys.Current("xg.NoSuchThing, xgSharedKit.Managed") == "xg.NoSuchThing, xgSharedKit.Managed", "an unknown key stays as it is");
        System.Text.Json.Nodes.JsonObject saved = new()
        {
            ["Object"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "xg.AssetReference", ["value"] = new System.Text.Json.Nodes.JsonObject
                { ["Guid"] = new System.Text.Json.Nodes.JsonObject { ["Hi"] = 0x0f2fa22886f649f7UL, ["Lo"] = 0xa94d567ea25e3059UL } } },
            ["Flags"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "xg.ObjectDriverFlags", ["value"] = "Hidden" },
        };
        object boxed = new ArchetypeDriverData();
        List<string> skipped = ReloadState.ApplyFields(boxed, saved);
        ArchetypeDriverData data = (ArchetypeDriverData)boxed;
        Check(skipped.Count == 0 && data.Archetype.Guid.Hi == 0x0f2fa22886f649f7UL && data.Flags == ArchetypeDriverFlags.Hidden,
            "data saved under the old field name (Object) and enum name (ObjectDriverFlags) applies to the renamed ones");

        Check(ComponentTypeKeys.Current("xg.Volume, xgSharedKit.Managed") == "xg.MoodZone, xgSharedKit.Managed", "a Volume component is a Mood Zone now");
        System.Text.Json.Nodes.JsonObject volume = System.Text.Json.Nodes.JsonNode.Parse("""
            {
              "Profile": { "type": "xg.AssetReference", "value": { "Guid": { "Hi": 2869098062145736295, "Lo": 11001234497638878460 } } },
              "Shape": { "type": "xg.VolumeShape", "value": "Box" },
              "Priority": { "type": "System.Int32", "value": 3 },
              "Weight": { "type": "System.Single", "value": 0.5 },
              "BlendDistance": { "type": "System.Single", "value": 2 },
              "Size": { "type": "xg.math.Vector3", "value": { "x": 3, "y": 4, "z": 5 } }
            }
            """)!.AsObject();
        object zone = MoodZoneData.Default;
        skipped = ReloadState.ApplyFields(zone, volume);
        MoodZoneData moodZone = (MoodZoneData)zone;
        Check(skipped.Count == 0 && moodZone.Mood.ToString() == "27d1157c83f54e6798ac3c7d1289ccfc" && moodZone.Shape == MoodZoneShape.Box
            && moodZone is { Priority: 3, Weight: 0.5f, BlendDistance: 2.0f } && moodZone.Size is { x: 3.0f, y: 4.0f, z: 5.0f },
            $"a Volume's saved values apply to a Mood Zone ({string.Join(", ", skipped)})");
    }

#pragma warning disable CS0649
    private struct Ordered { public float Zeta; public int Alpha; private bool _mid; public double Beta; public bool Mid => _mid; }
#pragma warning restore CS0649

    private static void TestMemberOrder()
    {
        FieldInfo[] fields = typeof(Ordered).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Check(fields.Reverse().InDeclarationOrder().Select(f => f.Name).SequenceEqual(["Zeta", "Alpha", "_mid", "Beta"]), "fields sort in declaration order");
        Check(fields.InDeclarationOrder().Select(f => (int)Marshal.OffsetOf<Ordered>(f.Name)).SequenceEqual(fields.Select(f => (int)Marshal.OffsetOf<Ordered>(f.Name)).Order()), "and so by offset");
    }

    private static void TestPipelineAsset()
    {
        PipelineAsset asset = new() { Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new System.Text.Json.Nodes.JsonArray() } };
        PipelineFeatureAsset adjust = new() { Id = PipelineAsset.NewId(), Type = "sample.ColorAdjust", Gap = RenderGap.AfterPost };
        adjust.Settings["Contrast"] = new[] { 0.1f };
        adjust.Tiers[RenderQualityTier.Low] = new PipelineTierAsset { Enabled = false };
        PipelineFeatureAsset vignette = new() { Id = PipelineAsset.NewId(), Type = "sample.Vignette", Gap = RenderGap.AfterPost, Views = RenderViewKinds.Scene | RenderViewKinds.Game };
        vignette.Settings["Intensity"] = new[] { 0.35f };
        vignette.Tiers[RenderQualityTier.Medium] = new PipelineTierAsset();
        vignette.Tiers[RenderQualityTier.Medium].Settings["Intensity"] = new[] { 0.2f };
        PipelineFeatureAsset outline = new() { Id = PipelineAsset.NewId(), Type = "game.Outline", Gap = RenderGap.AfterOpaque, MinTier = RenderQualityTier.Medium, Name = "Selection" };
        outline.Bindings["Mask"] = "game.Mask";
        asset.Features.AddRange(new[] { adjust, vignette });
        Check(asset.Move(outline.Id, RenderGap.AfterOpaque) == false, "Move needs a feature of the pipeline");
        asset.Features.Add(outline);
        Check(asset.Move(outline.Id, RenderGap.AfterOpaque) && asset.Features[0] == outline, "an earlier gap's feature goes before the later gaps");

        string json = asset.ToJSON();
        PipelineAsset parsed = PipelineAsset.Parse(json);
        Check(parsed.SameAs(asset) && json.Contains("\"meta\"") && json.Contains("\"afterPost\"") && !json.Contains("\"minTier\": \"low\""),
            "JSON round trip with the embedded meta; defaults stay out");
        PipelineFeatureAsset parsedOutline = parsed.Find(outline.Id)!;
        Check(parsedOutline.Name == "Selection" && parsedOutline.MinTier == RenderQualityTier.Medium && parsedOutline.Bindings["Mask"] == "game.Mask",
            "names, minimum tiers and bindings survive");
        Check(!parsed.Find(vignette.Id)!.Tiers.ContainsKey(RenderQualityTier.Low) && parsed.Find(vignette.Id)!.Views == (RenderViewKinds.Scene | RenderViewKinds.Game),
            "views survive and empty tiers stay out");

        Check(!adjust.RunsAt(RenderQualityTier.Low) && adjust.RunsAt(RenderQualityTier.High), "a tier can turn a feature off");
        Check(!outline.RunsAt(RenderQualityTier.Low) && outline.RunsAt(RenderQualityTier.Medium), "the minimum tier");
        Check(vignette.SettingAt("Intensity", RenderQualityTier.Medium)![0] == 0.2f && vignette.SettingAt("Intensity", RenderQualityTier.High)![0] == 0.35f
            && vignette.SettingAt("Smoothness", RenderQualityTier.High) is null, "tier setting overrides fall back to the feature's values");

        Check(asset.Step(vignette.Id, -1) && asset.InGap(RenderGap.AfterPost).First() == vignette && !asset.Step(vignette.Id, -1), "Step swaps within a gap");
        Check(asset.Move(adjust.Id, RenderGap.BeforePost) && asset.Features.IndexOf(adjust) < asset.Features.IndexOf(vignette), "a moved feature lands in its gap's place");
        Check(asset.Move(adjust.Id, RenderGap.AfterPost, vignette.Id) && asset.InGap(RenderGap.AfterPost).First() == adjust, "Move before a feature of the same gap");

        List<RenderFeatureTypeInfo> types = new()
        {
            new(1, "sample.ColorAdjust", "Color Adjustments", 1, RenderGap.AfterPost, RenderGaps.BeforePost | RenderGaps.AfterPost, RenderViewKinds.All, true, 0,
                Array.Empty<RenderFeatureSlotInfo>(), false, Array.Empty<RenderFeatureSettingInfo>(), 0),
            new(2, "sample.Vignette", "Vignette", 1, RenderGap.AfterPost, RenderGaps.None, RenderViewKinds.All, false, 0,
                Array.Empty<RenderFeatureSlotInfo>(), false, Array.Empty<RenderFeatureSettingInfo>(), 0),
        };
        asset.Move(adjust.Id, RenderGap.Overlay);
        asset.Features.Add(new PipelineFeatureAsset { Id = adjust.Id, Type = "sample.ColorAdjust", Gap = RenderGap.AfterPost });
        List<string> problems = asset.Problems(types);
        Check(problems.Count == 5, $"problems: gap, code-only type, unknown type, duplicate key and id ({string.Join("; ", problems)})");
        Check(asset.Problems(null).Count == 2, "without types only the pipeline's own problems");

        PipelineAsset code = new();
        Check(code.CodeSetting("sample.Bloom", "Intensity") is null && !code.ResetCodeSetting("sample.Bloom", "Intensity"), "no stored code settings at first");
        code.SetCodeSetting("sample.Bloom", "Intensity", new[] { 1.25f });
        code.SetCodeSetting("sample.Bloom", "Tint", new[] { 1.0f, 0.5f, 0.25f, 1.0f });
        code.SetCodeSetting("game.Outline/Selection", "Width", new[] { 2.0f });
        string codeJSON = code.ToJSON();
        PipelineAsset codeParsed = PipelineAsset.Parse(codeJSON);
        Check(codeParsed.SameAs(code) && codeJSON.Contains("\"code\"") && codeParsed.Extra.Count == 0, "code settings round trip in their own table");
        Check(codeParsed.CodeSetting("sample.Bloom", "Tint")![1] == 0.5f && codeParsed.CodeSetting("game.Outline/Selection", "Width")![0] == 2.0f, "values by instance key");
        PipelineAsset codeCopy = codeParsed.Clone();
        Check(codeCopy.ResetCodeSetting("game.Outline/Selection", "Width") && !codeCopy.Code.ContainsKey("game.Outline/Selection") && codeParsed.CodeSetting("game.Outline/Selection", "Width") is not null,
            "resetting the last value drops the key, on the clone only");
        Check(!PipelineAsset.Parse("{ \"features\": [] }").ToJSON().Contains("\"code\""), "no code table when nothing is stored");

        PipelineAsset held = codeParsed.Clone();
        Check(held.CodeEnabledState("sample.Bloom") is null && !held.SetCodeEnabled("sample.Bloom", null), "no stored Enabled state at first");
        Check(held.SetCodeEnabled("sample.Bloom", false) && !held.SetCodeEnabled("sample.Bloom", false) && held.SetCodeEnabled("game.Fog", true), "storing Enabled states");
        string heldJSON = held.ToJSON();
        PipelineAsset heldParsed = PipelineAsset.Parse(heldJSON);
        Check(heldParsed.SameAs(held) && heldParsed.CodeEnabledState("sample.Bloom") == false && heldParsed.CodeEnabledState("game.Fog") == true
            && heldParsed.CodeSetting("sample.Bloom", "Intensity")![0] == 1.25f && heldParsed.Code.Count == 2 && !heldParsed.Code.ContainsKey("game.Fog"),
            "Enabled states round trip next to the settings, an Enabled-only key has no settings");
        Check(heldJSON.Contains("\"enabled\": false") && !codeJSON.Contains("\"enabled\""), "saved as enabled in the key's code entry, only when stored");
        Check(heldParsed.CodeKeys.SequenceEqual(new[] { "game.Fog", "game.Outline/Selection", "sample.Bloom" }), "code keys: settings and Enabled states, sorted");
        PipelineAsset released = held.Clone();
        Check(!held.SameAs(codeParsed) && released.SetCodeEnabled("sample.Bloom", null) && released.SetCodeEnabled("game.Fog", null) && released.SameAs(codeParsed),
            "an Enabled state is a change; removing them gives the settings-only pipeline back");
        List<ChunkData> heldChunks = ChunkFile.Parse(PipelineAssets.DataBytes(heldParsed, AssetMeta.NewGuid())).Items.Single().Chunks;
        byte[] heldHeader = heldChunks.Single(c => c.Type == PipelineAssets.HeaderChunk).Data;
        byte[] heldCode = heldChunks.Single(c => c.Type == PipelineAssets.CodeChunk).Data;
        byte[] heldEnabled = heldChunks.Single(c => c.Type == PipelineAssets.CodeEnabledChunk).Data;
        Check(BitConverter.ToInt32(heldHeader, 16) == 3 && heldCode.Length == 3 * PipelineAssets.CodeRecordSize && heldEnabled.Length == 12
            && BitConverter.ToInt32(heldEnabled, 0) == 1 && BitConverter.ToInt32(heldEnabled, 4) == 0 && BitConverter.ToInt32(heldEnabled, 8) == 2
            && BitConverter.ToInt32(heldCode, 8) == 0, "PLCE: one state per code entry in PLCD order (1 on, 0 none, 2 off); an Enabled-only entry has no settings");

        string dataGuid = AssetMeta.NewGuid();
        asset.Code["sample.Bloom"] = new Dictionary<string, float[]> { ["Tint"] = new[] { 1.0f, 0.5f, 0.25f, 1.0f }, ["Intensity"] = new[] { 1.25f } };
        byte[] data = PipelineAssets.DataBytes(asset, dataGuid);
        Check(Resources.ValidateChunkFile(data) == ChunkFileStatus.Valid, "the pipeline data is valid for the native reader");
        ChunkFile file = ChunkFile.Parse(data);
        List<ChunkData> chunks = file.Items.Single().Chunks;
        byte[] header = chunks.Single(c => c.Type == PipelineAssets.HeaderChunk).Data;
        int settingCount = asset.Features.Sum(f => f.Settings.Count + f.Tiers.Values.Sum(t => t.Settings.Count)) + 2;
        Check(file.Kind == PipelineAssets.ProcessedKind && BitConverter.ToInt32(header, 0) == PipelineAssets.LayoutVersion
            && BitConverter.ToInt32(header, 4) == asset.Features.Count && BitConverter.ToInt32(header, 8) == settingCount
            && BitConverter.ToInt32(header, 12) == 1 && BitConverter.ToInt32(header, 16) == 1,
            "header counts: features, settings (code included), bindings, code entries");
        Check(chunks.Single(c => c.Type == PipelineAssets.FeaturesChunk).Data.Length == asset.Features.Count * PipelineAssets.FeatureRecordSize
            && chunks.Single(c => c.Type == PipelineAssets.SettingsChunk).Data.Length == settingCount * PipelineAssets.SettingRecordSize,
            "fixed-size feature and setting records");
        byte[] codeRecords = chunks.Single(c => c.Type == PipelineAssets.CodeChunk).Data;
        byte[] records = chunks.Single(c => c.Type == PipelineAssets.SettingsChunk).Data;
        byte[] strings = chunks.Single(c => c.Type == PipelineAssets.StringsChunk).Data;
        string Text(int offset) => System.Text.Encoding.UTF8.GetString(strings, offset, Array.IndexOf(strings, (byte)0, offset) - offset);
        int firstCode = BitConverter.ToInt32(codeRecords, 4);
        Check(Text(BitConverter.ToInt32(codeRecords, 0)) == "sample.Bloom" && BitConverter.ToInt32(codeRecords, 8) == 2
            && Text(BitConverter.ToInt32(records, firstCode * PipelineAssets.SettingRecordSize)) == "Intensity", "code settings follow, sorted by name");
        Check(header.Length == 24 && BitConverter.ToUInt32(header, 20) == PipelineAssets.NoString, "the default base (xg.Forward) isn't stored");
        PipelineAsset deferred = PipelineAsset.Parse("{ \"base\": \"xg.Deferred\", \"features\": [] }");
        List<ChunkData> deferredChunks = ChunkFile.Parse(PipelineAssets.DataBytes(deferred, dataGuid)).Items.Single().Chunks;
        byte[] deferredStrings = deferredChunks.Single(c => c.Type == PipelineAssets.StringsChunk).Data;
        int baseOffset = BitConverter.ToInt32(deferredChunks.Single(c => c.Type == PipelineAssets.HeaderChunk).Data, 20);
        Check(System.Text.Encoding.UTF8.GetString(deferredStrings, baseOffset, Array.IndexOf(deferredStrings, (byte)0, baseOffset) - baseOffset) == "xg.Deferred"
            && deferred.Problems(null).Count == 0, "a deferred pipeline stores its base");
        Check(PipelineAsset.Parse("{ \"base\": \"xg.Nope\", \"features\": [] }").Problems(null).Any(p => p.Contains("xg.Nope")), "an unknown base is a problem");
        PipelineAsset created = PipelineAsset.Parse(new PipelineAsset().ToJSON());
        Check(created.Base == "xg.Forward" && created.ToJSON().Contains("\"base\": \"xg.Forward\"") && created.Problems(null).Count == 0, "a new pipeline runs xg.Forward");
        foreach ((string old, string current) in new[] { ("Forward", "xg.Forward"), ("Deferred", "xg.Deferred") })
        {
            PipelineAsset renamed = PipelineAsset.Parse($"{{ \"base\": \"{old}\", \"features\": [] }}");
            Check(renamed.Base == current && renamed.ToJSON().Contains($"\"base\": \"{current}\"") && renamed.Problems(null).Count == 0, $"the old base name {old} reads and saves as {current}");
        }
        Check(new[] { PhysicsMaterialAssets.ProcessedExtension, RenderTextureAssets.ProcessedExtension, MoodAssets.ProcessedExtension, TextureAssets.ProcessedExtension, MaterialAssets.ProcessedExtension,
                ShaderAssets.ProcessedExtension, ArchetypeAssets.ProcessedExtension, MeshAssets.ProcessedExtension, MeshAssets.HierarchyExtension, CollisionAssets.ProcessedExtension }
                .All(e => !e.Equals(PipelineAssets.ProcessedExtension, StringComparison.OrdinalIgnoreCase))
            && new[] { PhysicsMaterialAssets.RawExtension, RenderTextureAssets.RawExtension, MoodAssets.RawExtension, TextureAssets.RawExtension, MaterialAssets.RawExtension,
                ShaderAssets.RawExtension, ArchetypeAssets.RawExtension, MeshAssets.RawMeshExtension, MeshAssets.RawHierarchyExtension, CollisionAssets.RawExtension }
                .All(e => !e.Equals(PipelineAssets.RawExtension, StringComparison.OrdinalIgnoreCase)),
            "pipeline data has extensions of its own");

        PipelineAsset noCode = new();
        PipelineFeatureAsset pass = new() { Id = PipelineAsset.NewId(), Type = "xg.FullscreenPass", Gap = RenderGap.AfterPost };
        pass.Assets["Shader"] = "018d9343486d413999b851bfc7d3eff0";
        pass.Settings["Param0"] = new[] { 1.0f, 0.0f, 0.0f, 0.0f };
        noCode.Features.Add(pass);
        string noCodeJson = noCode.ToJSON();
        PipelineFeatureAsset parsedPass = PipelineAsset.Parse(noCodeJson).Features.Single();
        Check(noCodeJson.Contains("\"Shader\": \"018d9343486d413999b851bfc7d3eff0\"") && parsedPass.Assets["Shader"] == pass.Assets["Shader"]
            && !parsedPass.Settings.ContainsKey("Shader") && parsedPass.Settings["Param0"][0] == 1.0f && parsedPass.Clone().Assets.Count == 1,
            "asset settings are GUID strings among the settings, kept apart from numbers");
        Check(PipelineAsset.Parse("{ \"features\": [ { \"type\": \"xg.FullscreenPass\", \"settings\": { \"Shader\": \"nope\" } } ] }").Features.Single().Assets.Count == 0,
            "a setting string that isn't a GUID is dropped");
        List<ChunkData> noCodeChunks = ChunkFile.Parse(PipelineAssets.DataBytes(noCode, dataGuid)).Items.Single().Chunks;
        byte[] noCodeRecords = noCodeChunks.Single(c => c.Type == PipelineAssets.SettingsChunk).Data;
        byte[] noCodeStrings = noCodeChunks.Single(c => c.Type == PipelineAssets.StringsChunk).Data;
        int assetRecord = Enumerable.Range(0, noCodeRecords.Length / PipelineAssets.SettingRecordSize).Single(i =>
        {
            int offset = BitConverter.ToInt32(noCodeRecords, i * PipelineAssets.SettingRecordSize);
            return System.Text.Encoding.UTF8.GetString(noCodeStrings, offset, Array.IndexOf(noCodeStrings, (byte)0, offset) - offset) == "Shader";
        }) * PipelineAssets.SettingRecordSize;
        Check(BitConverter.ToInt32(noCodeRecords, assetRecord + 8) == 4 && BitConverter.ToUInt64(noCodeRecords, assetRecord + 12) == 0x018d9343486d4139UL
            && BitConverter.ToUInt64(noCodeRecords, assetRecord + 20) == 0x99b851bfc7d3eff0UL, "an asset setting packs its GUID bits, Hi then Lo");

        RenderFeatureTypeInfo SlotType(string id, params RenderFeatureSlotInfo[] slots) => new(0, id, id, 1, RenderGap.AfterOpaque, RenderGaps.None,
            RenderViewKinds.Scene, true, 0, slots, false, Array.Empty<RenderFeatureSettingInfo>(), 0);
        RenderFeatureSlotInfo maskSlot = new("Mask", RenderSlotAccess.Write, RenderFormatClass.HDR, "new:game.Mask", false);
        RenderFeatureSlotInfo hdrSlot = new("Target", RenderSlotAccess.ReadWrite, RenderFormatClass.HDR, "xg.View.Color", false);
        RenderFeatureSlotInfo readSlot = new("Mask", RenderSlotAccess.Read, RenderFormatClass.Color, "game.Mask", false);
        RenderFeatureSlotInfo optionalSlot = new("Extra", RenderSlotAccess.Read, RenderFormatClass.Color, "game.Extra", true);
        RenderFeatureSlotInfo depthSlot = new("Depth", RenderSlotAccess.Read, RenderFormatClass.Depth, "xg.View.Depth", false);
        RenderFeatureSlotInfo plainWrite = new("Out", RenderSlotAccess.Write, RenderFormatClass.Color, "", false);
        List<RenderFeatureTypeInfo> slotTypes = new()
        {
            SlotType("game.MaskWriter", maskSlot),
            SlotType("game.Tint", hdrSlot),
            SlotType("game.MaskReader", readSlot, optionalSlot, depthSlot),
            SlotType("game.Writer", plainWrite),
        };
        PipelineAsset slots = new();
        PipelineFeatureAsset writer = new() { Id = PipelineAsset.NewId(), Type = "game.MaskWriter", Gap = RenderGap.AfterOpaque };
        PipelineFeatureAsset reader = new() { Id = PipelineAsset.NewId(), Type = "game.MaskReader", Gap = RenderGap.AfterPost };
        PipelineFeatureAsset lateTint = new() { Id = PipelineAsset.NewId(), Type = "game.Tint", Gap = RenderGap.AfterPost };
        PipelineFeatureAsset early = new() { Id = PipelineAsset.NewId(), Type = "game.MaskReader", Gap = RenderGap.AfterOpaque };
        slots.Features.AddRange(new[] { early, writer, reader, lateTint });
        Check(slots.SlotProblem(writer, maskSlot, slotTypes) is null && slots.SlotProblem(reader, readSlot, slotTypes) is null,
            "a read of an entry an earlier feature publishes is fine");
        Check(slots.SlotProblem(early, readSlot, slotTypes) is string unpublished && unpublished.Contains("no enabled feature"),
            "a read before the feature that publishes it is a problem");
        Check(slots.SlotProblem(early, optionalSlot, slotTypes) is null, "an optional read may name an entry nobody publishes");
        Check(slots.SlotProblem(lateTint, hdrSlot, slotTypes) is string late && late.Contains("HDR"), "an HDR slot after the output transform is a problem");
        Check(slots.SlotProblem(early, depthSlot, slotTypes) is null, "the view depth suits a depth slot");
        reader.Bindings["Depth"] = "xg.View.Color";
        Check(slots.SlotProblem(reader, depthSlot, slotTypes) is string notDepth && notDepth.Contains("takes depth"), "colour bound to a depth slot");
        reader.Bindings["Depth"] = "new:game.Depth";
        Check(slots.SlotProblem(reader, depthSlot, slotTypes) is string notWrite && notWrite.Contains("only write slots"), "only write slots make new entries");
        reader.Bindings.Remove("Depth");
        Check(slots.SlotProblem(reader, readSlot, slotTypes) is null && slots.EntriesFor(reader, readSlot, slotTypes).SequenceEqual(new[] { "xg.View.Color", "xg.View.Exposure", "xg.View.Velocity", "game.Mask" }),
            "a read slot lists the view colour, the exposure, the motion and what earlier features publish");
        reader.Bindings["Depth"] = "xg.View.Velocity";
        Check(slots.SlotProblem(reader, depthSlot, slotTypes) is string notMotion && notMotion.Contains("takes depth"), "the motion isn't depth");
        reader.Bindings.Remove("Depth");
        writer.Bindings[maskSlot.Name] = "xg.View.Velocity";
        Check(slots.SlotProblem(writer, maskSlot, slotTypes) is string readOnlyMotion && readOnlyMotion.Contains("only be read"), "features don't write the motion");
        writer.Bindings.Remove(maskSlot.Name);
        Check(!slots.EntriesFor(reader, depthSlot, slotTypes).Contains("game.Mask"), "a depth slot doesn't list colour entries");
        writer.Enabled = false;
        Check(slots.SlotProblem(reader, readSlot, slotTypes) is not null, "a disabled feature publishes nothing");
        writer.Enabled = true;

        Check(RenderGapOrder.Gaps.SequenceEqual(new[] { RenderGap.BeforeLighting, RenderGap.AfterOpaque, RenderGap.BeforePost, RenderGap.AfterPost, RenderGap.Overlay }),
            "gaps in the order they run, Before Lighting first");
        Check(!RenderGaps.None.Allows(RenderGap.BeforeLighting) && !RenderGaps.All.Allows(RenderGap.BeforeLighting) && RenderGaps.None.Allows(RenderGap.Overlay)
            && RenderGaps.BeforeLighting.Allows(RenderGap.BeforeLighting) && !RenderGaps.BeforeLighting.Allows(RenderGap.AfterOpaque), "only types that name Before Lighting go there");
        RenderFeatureSlotInfo occlusionSlot = new("Occlusion", RenderSlotAccess.Write, RenderFormatClass.Any, "new:xg.View.AmbientOcclusion", false);
        RenderFeatureSlotInfo occlusionRead = new("Light", RenderSlotAccess.Read, RenderFormatClass.Any, "xg.View.AmbientOcclusion", false);
        RenderFeatureTypeInfo occlusionType = new(0, "xg.AmbientOcclusion", "Ambient Occlusion", 1, RenderGap.BeforeLighting, RenderGaps.BeforeLighting, RenderViewKinds.All, true, 0,
            new[] { occlusionSlot }, false, Array.Empty<RenderFeatureSettingInfo>(), 0);
        List<RenderFeatureTypeInfo> occlusionTypes = new() { occlusionType, SlotType("game.LightReader", occlusionRead) };
        PipelineFeatureAsset occlusion = new() { Id = PipelineAsset.NewId(), Type = "xg.AmbientOcclusion", Gap = RenderGap.BeforeLighting };
        PipelineFeatureAsset lightReader = new() { Id = PipelineAsset.NewId(), Type = "game.LightReader", Gap = RenderGap.AfterOpaque };
        PipelineAsset occluded = new();
        occluded.Features.AddRange(new[] { lightReader, occlusion });
        Check(occluded.Move(occlusion.Id, RenderGap.BeforeLighting) && occluded.Features[0] == occlusion, "a Before Lighting feature goes before the other gaps");
        Check(occluded.Problems(occlusionTypes).Count == 0 && occluded.EntriesFor(lightReader, occlusionRead, occlusionTypes).Contains("xg.View.AmbientOcclusion"),
            "a feature may publish the ambient occlusion, and later ones read it");
        PipelineAsset occludedParsed = PipelineAsset.Parse(occluded.ToJSON());
        Check(occludedParsed.SameAs(occluded) && occluded.ToJSON().Contains("\"beforeLighting\"") && occludedParsed.Features[0].Gap == RenderGap.BeforeLighting, "saved as beforeLighting");
        occlusion.Enabled = false;
        Check(occluded.SlotProblem(lightReader, occlusionRead, occlusionTypes) is not null, "without it there is no ambient occlusion to read");
        occlusion.Enabled = true;
        occluded.Move(occlusion.Id, RenderGap.AfterPost);
        Check(occluded.Problems(occlusionTypes).Count > 0, "ambient occlusion can't run after the lighting");
        occlusion.Bindings["Occlusion"] = "new:xg.View.Color";
        Check(occluded.SlotProblem(occlusion, occlusionSlot, occlusionTypes) is not null, "other engine entries can't be published");
        PipelineFeatureAsset named = new() { Id = PipelineAsset.NewId(), Type = "game.Writer", Name = "Glow Pass" };
        Check(PipelineAsset.NewEntryFor(named, plainWrite) == "new:GlowPass.Out" && PipelineAsset.NewEntryFor(writer, maskSlot) == "new:game.Mask"
            && PipelineAsset.NewEntryFor(new PipelineFeatureAsset { Type = "game.Writer" }, plainWrite) == "new:Writer.Out",
            "new entries take the slot's default, else the feature's name or type");
        Check(slots.Problems(slotTypes).Any(p => p.Contains("HDR")), "pipeline problems include the slot problems");
    }

    private static void TestRenderTextureAsset()
    {
        Check(RenderTextureAsset.IsRenderTexture("Assets/Mirror.XRT") && AssetMetaStore.IsEmbedded("Assets/Mirror.xrt"), "the .xrt extension embeds its meta");
        RenderTextureAsset fresh = RenderTextureAsset.Parse("{}");
        Check(fresh.Width == 512 && fresh.Height == 512 && fresh.Update == RenderTextureUpdate.WhenRead && fresh.Meta is null, "defaults: 512 x 512, When Read");

        RenderTextureAsset asset = new() { Width = 640, Height = 360, Update = RenderTextureUpdate.EveryFrame, Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = AssetMeta.NewGuid() } };
        string json = asset.ToJSON();
        RenderTextureAsset parsed = RenderTextureAsset.Parse(json);
        Check(parsed.SameAs(asset) && parsed.Width == 640 && parsed.Update == RenderTextureUpdate.EveryFrame && json.Contains("\"everyFrame\"") && json.Contains("\"rgba8srgb\""),
            "JSON round trip");
        Check(json.IndexOf("\"meta\"") < json.IndexOf("\"width\"") && parsed.Meta?["guid"]?.GetValue<string>() == asset.Meta["guid"]!.GetValue<string>(), "the meta block comes first and survives");
        Check(!asset.ContentJSON().Contains("\"meta\""), "the content hash ignores the meta");

        RenderTextureAsset clamped = RenderTextureAsset.Parse("{ \"width\": 0, \"height\": 100000, \"update\": \"once\", \"note\": \"kept\" }");
        Check(clamped.Width == 1 && clamped.Height == RenderTextureAsset.MaxSize && clamped.Update == RenderTextureUpdate.Once, "sizes clamp to 1..8192");
        Check(clamped.ToJSON().Contains("\"note\": \"kept\""), "unknown keys are kept");
        bool rejected = false;
        try { RenderTextureAsset.Parse("{ \"format\": \"rgba16f\" }"); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "unknown formats are refused");
        Check(clamped.ByteSize == 1L * 8192 * 4 && asset.ByteSize == 640L * 360 * 4, "byte size of the colour target");

        byte[] header = RenderTextureAssets.Header(asset);
        Check(header.Length == 24 && BitConverter.ToInt32(header, 0) == 640 && BitConverter.ToInt32(header, 4) == 360 && BitConverter.ToInt32(header, 8) == 0
            && BitConverter.ToUInt32(header, 12) == (uint)RenderTextureUpdate.EveryFrame && BitConverter.ToInt32(header, 20) == RenderTextureAssets.LayoutVersion,
            "the RTHD header: width, height, format, update, flags, layout");
        Check(RenderTextureAsset.UpdateLabel(RenderTextureUpdate.WhenRead) == "When Read" && RenderTextureAsset.ParseUpdate("EVERYFRAME") == RenderTextureUpdate.EveryFrame,
            "update labels and keys");
    }

    private static void TestMoodAsset()
    {
        const string itemGuid = "e3829f95a80545539b818156b9f0f260";
        AssetMeta saved = AssetMeta.FromJSON(System.Text.Json.Nodes.JsonNode.Parse(
            "{ \"guid\": \"27d1157c83f54e6798ac3c7d1289ccfc\", \"items\": [ { \"kind\": \"profile\", \"path\": \"\", \"guid\": \"" + itemGuid + "\" } ] }")!.AsObject());
        AssetItemUpdate kept = AssetItemTable.Update(saved.Items, new[] { new ImportedAssetItem(MoodAssets.ItemKind, string.Empty) });
        Check(!kept.Changed && kept.Items.Count == 1 && kept.Assigned.Single().Guid == itemGuid, "a meta saved with the kind profile keeps its GUID as a mood, unwritten");

        Check(MoodAsset.IsMood("Assets/Warm.XPP") && AssetMetaStore.IsEmbedded("Assets/Warm.xpp"), "the .xpp extension embeds its meta");
        MoodAsset empty = MoodAsset.Parse("{}");
        Check(empty.Features.Count == 0 && empty.OverrideCount == 0 && empty.Meta is null, "an empty mood");

        MoodAsset asset = new() { Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = AssetMeta.NewGuid() } };
        asset.Set("sample.ColorAdjust", "Saturation", 0.25f);
        asset.Set("sample.ColorAdjust", "Tint", 1.0f, 0.8f, 0.6f, 1.0f);
        asset.Set("sample.Vignette", "Enabled", 1.0f);
        asset.Set("sample.ColorAdjust", "Saturation", 0.5f);
        Check(asset.Features.Count == 2 && asset.OverrideCount == 3 && asset.Find("sample.ColorAdjust")!.Find("Saturation")!.Value[0] == 0.5f, "Set adds and replaces overrides");
        string json = asset.ToJSON();
        MoodAsset parsed = MoodAsset.Parse(json);
        Check(parsed.SameAs(asset) && parsed.Find("sample.ColorAdjust")!.Find("Tint")!.Value.Length == 4, "JSON round trip");
        Check(json.IndexOf("\"meta\"") < json.IndexOf("\"features\"") && !asset.ContentJSON().Contains("\"meta\""), "the meta block comes first; the content hash ignores it");
        Check(json.Contains("\"Saturation\": 0.5"), "a single value is written as a number");

        MoodAsset loose = MoodAsset.Parse("{ \"features\": { \"game.Look\": { \"On\": true, \"Steps\": [3] } }, \"note\": 1 }");
        Check(loose.Find("game.Look")!.Find("On")!.Value[0] == 1.0f && loose.Find("game.Look")!.Find("Steps")!.Value[0] == 3.0f, "bools and arrays read as floats");
        Check(loose.ToJSON().Contains("\"note\": 1"), "unknown keys are kept");
        Check(asset.Remove("sample.Vignette", "Enabled") && asset.Find("sample.Vignette") is null && !asset.Remove("sample.Vignette", "Enabled"), "removing the last override drops the feature");
        bool rejected = false;
        try { MoodAsset.Parse("{ \"features\": { \"game.Look\": { \"Bad\": [1, 2, 3, 4, 5] } } }"); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "more than 4 values are refused");

        List<ChunkData> chunks = MoodAssets.Chunks(parsed);
        Check(chunks.Count == 3 && chunks[0].Type == MoodAssets.HeaderChunk && BitConverter.ToInt32(chunks[0].Data, 0) == MoodAssets.LayoutVersion
            && BitConverter.ToInt32(chunks[0].Data, 4) == 3, "PFHD: layout version and override count");
        byte[] records = chunks[1].Data;
        byte[] strings = chunks[2].Data;
        string At(int offset) => System.Text.Encoding.UTF8.GetString(strings, offset, Array.IndexOf(strings, (byte)0, offset) - offset);
        Check(records.Length == 3 * MoodAssets.RecordSize && At(BitConverter.ToInt32(records, 0)) == "sample.ColorAdjust" && At(BitConverter.ToInt32(records, 4)) == "Saturation"
            && BitConverter.ToSingle(records, 8) == 0.5f && BitConverter.ToSingle(records, 12) == 0.0f, "PFOV records point into PFST");
        Check(BitConverter.ToInt32(records, MoodAssets.RecordSize) == BitConverter.ToInt32(records, 0) && BitConverter.ToSingle(records, MoodAssets.RecordSize + 16) == 0.6f,
            "strings are shared and vectors keep every component");

        int Records(MoodAsset mood) => BitConverter.ToInt32(MoodAssets.Chunks(mood)[0].Data, 4);
        Check(!parsed.Audio && !parsed.ToJSON().Contains("\"audio\""), "moods start without an audio part");
        parsed.Wet = 0.7f;
        Check(parsed.OverrideCount == 3 && Records(parsed) == 3, "reverb values of an audio part that is off change nothing");
        parsed.Audio = true;
        MoodAsset heard = MoodAsset.Parse(parsed.ToJSON());
        Check(heard.Audio && heard.Wet == 0.7f && heard.Decay == MoodAsset.DefaultDecay && heard.SameAs(parsed) && !heard.SameAs(asset), "the audio part round trips");
        Check(Records(heard) == 5, "Wet and Decay are built together");
        heard.Visuals = false;
        Check(Records(heard) == 2 && MoodAsset.Parse(heard.ToJSON()).OverrideCount == 3, "an echo without a look keeps the look's values");
    }

    private static void TestArchetypeAsset()
    {
        const string model = "7d0000000000000000000000000000b1";
        const string material = "8bfa0fa8e2b74e13b9ba4e4cba2a5674";
        List<AssetItem> items = new()
        {
            new AssetItem { Kind = MeshAssets.SubmeshKind, Path = "Body/Fur", Guid = "11000000000000000000000000000001" },
            new AssetItem { Kind = MeshAssets.SubmeshKind, Path = "Body/Eyes", Guid = "11000000000000000000000000000002" },
            new AssetItem { Kind = MeshAssets.SubmeshKind, Path = "Hat/Felt", Guid = "11000000000000000000000000000003" },
            new AssetItem { Kind = MeshAssets.SubmeshKind, Path = "Old/Gone", Guid = "11000000000000000000000000000004", Missing = true },
            new AssetItem { Kind = "hierarchy", Path = "", Guid = "11000000000000000000000000000005" },
        };
        ArchetypeAsset asset = ArchetypeAsset.FromModel("Bear", model, items);
        Check(asset.Objects.Count == 3 && asset.Objects[0].Name == "Bear" && asset.Objects[0].Kind == ArchetypeNodeKind.Proxy, "FromModel: a root proxy and one Mesh Object per mesh");
        ArchetypeNodeAsset body = asset.Objects.First(o => o.Name == "Body");
        Check(body.Parts.Count == 2 && body.Model == model && body.Parent == asset.Objects[0].Id, "FromModel groups submeshes by mesh and skips missing items");
        body.Parts[0].Material = material;
        body.Expose = ArchetypeNodeExpose.Actor;
        asset.Objects[0].Position = new[] { 0.0f, 0.0f, 2.0f };
        asset.Objects[0].Scale = new[] { 2.0f, 2.0f, 2.0f };
        ArchetypeNodeAsset muzzle = new()
        {
            Id = AssetMeta.NewGuid(), Name = "Muzzle", Expose = ArchetypeNodeExpose.Proxy, Parent = body.Id, Position = new[] { 0.0f, 1.0f, 0.0f },
            Rotation = new[] { 0.0f, 0.70710677f, 0.0f, 0.70710677f },
        };
        asset.Objects.Insert(0, muzzle);
        asset.Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new System.Text.Json.Nodes.JsonArray() };

        string json = asset.ToJSON();
        ArchetypeAsset parsed = ArchetypeAsset.Parse(json);
        Check(parsed.SameAs(asset) && json.EndsWith("\r\n") && json.Contains("\"meta\""), "JSON round trip with the embedded meta");
        ArchetypeAsset retagged = parsed.Clone();
        retagged.Meta!["tags"] = new System.Text.Json.Nodes.JsonArray("prop");
        Check(retagged.ContentJSON() == asset.ContentJSON(), "the content JSON ignores the meta");
        Check(asset.ReferencedGuids().Distinct().Count() == 2, "references: the model and the material");

        List<string> errors = new();
        List<ArchetypeNodeAsset> ordered = asset.Ordered(errors);
        Check(errors.Count == 0 && ordered.IndexOf(muzzle) > ordered.IndexOf(body) && ordered[0] == asset.Objects[1], "Ordered puts parents first");

        var (nodes, parts) = ArchetypeAssets.Unpack(ArchetypeAssets.Pack(asset));
        Check(nodes.Count == 4 && parts.Count == 3, "pack: every node, one part per submesh");
        Check(parts.Count(p => p.Material == material) == 1 && parts.All(p => p.Model == model), "parts keep the model and material GUIDs");
        ArchetypeAsset hiddenPart = asset.Clone();
        hiddenPart.Objects.First(o => o.Id == body.Id).Parts[0].Hidden = true;
        ArchetypeAsset hiddenParsed = ArchetypeAsset.Parse(hiddenPart.ToJSON());
        ArchetypePartAsset kept = hiddenParsed.Objects.First(o => o.Id == body.Id).Parts[0];
        Check(kept.Hidden && kept.Material == material && !hiddenParsed.SameAs(asset) && !asset.ToJSON().Contains("\"hidden\""),
            "an unticked part keeps its material and saves \"hidden\" only when set");
        Check(ArchetypeAssets.Unpack(ArchetypeAssets.Pack(hiddenPart)).Parts.Count == 2, "pack leaves hidden parts out");
        ArchetypeAssets.PackedNode packedMuzzle = nodes.First(n => n.Name == "Muzzle");
        Check(packedMuzzle.Expose == ArchetypeNodeExpose.Proxy && packedMuzzle.NameHash == ArchetypeAssets.HashName("Muzzle") && nodes[packedMuzzle.Parent].Name == "Body",
            "nodes keep their name, hash, exposure and parent index");
        float[] baked = packedMuzzle.Baked;
        Check(MathF.Abs(baked[13] - 2.0f) < 1e-4f && MathF.Abs(baked[14] - 2.0f) < 1e-4f && MathF.Abs(baked[12]) < 1e-4f,
            "baked pose composes the parent chain (scale 2, offset z 2)");
        Check(MathF.Abs(baked[2] + 2.0f) < 1e-4f && MathF.Abs(baked[8] - 2.0f) < 1e-4f, "baked pose keeps the rotation (90 degrees around y) and scale");
        int packedBody = nodes.FindIndex(n => n.Name == "Body");
        Check(packedMuzzle.ActorParent == packedBody && MathF.Abs(packedMuzzle.ActorPose[1] - 1.0f) < 1e-4f && MathF.Abs(packedMuzzle.ActorPose[7] - 1.0f) < 1e-4f,
            "the actor pose is relative to the nearest exposed actor (Body), so the root's scale stays out");
        Check(nodes[packedBody].ActorParent == -1 && MathF.Abs(nodes[packedBody].ActorPose[7] - 2.0f) < 1e-4f && MathF.Abs(nodes[packedBody].ActorPose[2] - 2.0f) < 1e-4f,
            "an actor without an exposed ancestor is posed relative to the driver");
        ArchetypeAsset authored = asset.Clone();
        authored.Objects.First(o => o.Name == "Body").Components = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["type"] = "Game.Spin, Game" });
        authored.Objects.First(o => o.Name == "Muzzle").Components = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["type"] = "Game.Ignored, Game" });
        List<(int Node, string JSON)> packedComponents = ArchetypeAssets.UnpackComponents(ArchetypeAssets.Pack(authored));
        Check(packedComponents.Count == 1 && packedComponents[0].Node == packedBody && packedComponents[0].JSON.Contains("Game.Spin"),
            "OBCP holds the authored components of actor nodes only");

        ArchetypeAsset broken = asset.Clone();
        broken.Objects.Add(new ArchetypeNodeAsset { Id = AssetMeta.NewGuid(), Name = "Muzzle", Expose = ArchetypeNodeExpose.Proxy });
        broken.Objects.Add(new ArchetypeNodeAsset { Id = AssetMeta.NewGuid(), Name = "Lost", Parent = AssetMeta.NewGuid() });
        List<string> brokenErrors = new();
        broken.Ordered(brokenErrors);
        Check(brokenErrors.Count == 2, "duplicate exposed names and missing parents are errors");
        bool threw = false;
        try { ArchetypeAssets.Pack(broken); } catch (InvalidDataException) { threw = true; }
        Check(threw, "Pack refuses a broken tree");

        ArchetypeAsset cycle = new();
        string a = AssetMeta.NewGuid(), b = AssetMeta.NewGuid();
        cycle.Objects.Add(new ArchetypeNodeAsset { Id = a, Name = "A", Parent = b });
        cycle.Objects.Add(new ArchetypeNodeAsset { Id = b, Name = "B", Parent = a });
        List<string> cycleErrors = new();
        cycle.Ordered(cycleErrors);
        Check(cycleErrors.Count == 2, "a cycle is an error");

        ArchetypeAsset moved = asset.Clone();
        Check(moved.ReplaceGuid(model, "00000000000000000000000000000abc") && moved.Objects.Where(o => o.Kind == ArchetypeNodeKind.Mesh).All(o => o.Model == "00000000000000000000000000000abc"),
            "ReplaceGuid repairs model references");
    }

    private static void TestArchetypePhysics()
    {
        const string model = "7d0000000000000000000000000000b1";
        ArchetypeAsset chest = new();
        ArchetypeNodeAsset Add(string name, ArchetypeNodeAsset? parent, ArchetypeBody body, params PhysicsShapeType[] shapes)
        {
            ArchetypeNodeAsset node = new() { Id = AssetMeta.NewGuid(), Name = name, Parent = parent?.Id ?? string.Empty, Body = body };
            foreach (PhysicsShapeType shape in shapes)
                node.Colliders.Add(new ArchetypeColliderAsset { Shape = shape, Mesh = shape is PhysicsShapeType.ConvexHull or PhysicsShapeType.Mesh ? model : string.Empty });
            chest.Objects.Add(node);
            return node;
        }
        ArchetypeNodeAsset root = Add("Chest", null, ArchetypeBody.None);
        ArchetypeNodeAsset basis = Add("Base", root, ArchetypeBody.Dynamic, PhysicsShapeType.ConvexHull, PhysicsShapeType.Box);
        ArchetypeNodeAsset locked = Add("Lock", basis, ArchetypeBody.Dynamic, PhysicsShapeType.Box);
        ArchetypeNodeAsset charm = Add("Charm", locked, ArchetypeBody.Dynamic, PhysicsShapeType.Box);
        ArchetypeNodeAsset lid = Add("Lid", basis, ArchetypeBody.Dynamic, PhysicsShapeType.Mesh);
        ArchetypeNodeAsset use = Add("Use Area", root, ArchetypeBody.Dynamic, PhysicsShapeType.Sphere);
        ArchetypeNodeAsset decal = Add("Decal", lid, ArchetypeBody.None);
        use.Colliders[0].Trigger = true;
        locked.Mass = 0.5f;

        ArchetypePhysics fixedOnly = ArchetypePhysics.Of(chest);
        Check(fixedOnly.Bodies.Count == 1 && fixedOnly.Bodies[0].Nodes.Count == 5 && fixedOnly.Joints.Count == 0 && fixedOnly.Bodies[0].MovesActor,
            "similar bodies on Fixed Jointers are one compound, also through an Object without a body");

        charm.JointType = PhysicsJointType.Ball;
        charm.Joint = ArchetypeJointAsset.For(PhysicsJointType.Ball);
        lid.JointType = PhysicsJointType.Hinge;
        lid.Joint = ArchetypeJointAsset.For(PhysicsJointType.Hinge);
        lid.Joint.Anchor = new[] { 0.0f, 0.5f, 0.4f };
        lid.Joint.Max = 110.0f;
        lid.Joint.Motor = PhysicsMotorMode.Position;
        lid.Joint.BreakForce = 500.0f;
        ArchetypePhysics jointed = ArchetypePhysics.Of(chest);
        Check(jointed.Bodies.Count == 3 && jointed.Joints.Count == 2 && jointed.Joints.All(j => j.BodyA == 0 && !j.Held), "a movable Jointer starts a body joined to the one above");
        int At(ArchetypePhysics physics, ArchetypeNodeAsset node) => physics.Nodes.IndexOf(node);
        Check(jointed.Follows[At(jointed, decal)] == jointed.BodyOf[At(jointed, lid)] && jointed.Follows[At(jointed, root)] == -1 && jointed.BodyOf[At(jointed, decal)] == -1,
            "an Object without a body moves with the body above it");
        Check(jointed.Bodies.Count(b => b.MovesActor) == 1 && jointed.Bodies[0].MovesActor, "the actor follows the Dynamic body fixed to the root");

        ArchetypeAsset parsed = ArchetypeAsset.Parse(chest.ToJSON());
        ArchetypeNodeAsset parsedLid = parsed.Objects.First(o => o.Name == "Lid");
        Check(parsed.SameAs(chest) && chest.Clone().SameAs(chest) && parsedLid.JointType == PhysicsJointType.Hinge && parsedLid.Joint.Max == 110.0f
            && parsedLid.Joint.Motor == PhysicsMotorMode.Position && parsedLid.Joint.BreakForce == 500.0f && parsedLid.Colliders[0].Mesh == model
            && parsed.Objects.First(o => o.Name == "Lock").Mass == 0.5f, "physics and Jointer settings survive a JSON round trip and Clone");
        Check(!new ArchetypeAsset { Objects = { new ArchetypeNodeAsset { Id = AssetMeta.NewGuid(), Name = "Plain" } } }.ToJSON().Contains("physics"), "an Object without a body saves no physics");
        Check(chest.ReferencedGuids().Distinct().SequenceEqual(new[] { model }) && parsed.ReplaceGuid(model, "7d0000000000000000000000000000b2")
            && parsed.Objects.First(o => o.Name == "Lid").Colliders[0].Mesh.EndsWith("b2"), "collision models are references");

        List<ChunkData> chunks = ArchetypeAssets.Pack(chest);
        byte[] data = chunks.First(c => c.Type == ArchetypePhysicsData.Chunk).Data;
        var packed = ArchetypePhysicsData.Unpack(data);
        Check(packed.Bodies.Count == 3 && packed.Colliders.Count == 6 && packed.Joints.Count == 2 && packed.Follows.SequenceEqual(jointed.Follows)
            && data.Length == ArchetypePhysicsData.HeaderSize + 3 * ArchetypePhysicsData.BodyRecordSize + 6 * ArchetypePhysicsData.ColliderRecordSize
            + 2 * ArchetypePhysicsData.JointRecordSize + 7 * 4, "OBPH holds the bodies, colliders, joints and what each Object moves with");
        Check(packed.Colliders.First(c => c.Node == At(jointed, lid)).Shape == PhysicsShapeType.ConvexHull && packed.Colliders.Count(c => c.Trigger) == 1
            && packed.Colliders.First(c => c.Node == At(jointed, locked)).Mass == 0.5f && packed.Colliders[0].Mesh == model, "a Dynamic triangle mesh packs as its hull");

        locked.Layer = 3;
        ArchetypePhysics layered = ArchetypePhysics.Of(chest);
        Check(layered.Bodies.Count == 4 && layered.Joints.Count(j => j.Held && j.Type == PhysicsJointType.Fixed) == 1, "another Layer is another body, held by a fixed joint");
        locked.Layer = 0;
        basis.Body = ArchetypeBody.Static;
        ArchetypePhysics pinned = ArchetypePhysics.Of(chest);
        Check(pinned.Bodies.All(b => !b.MovesActor) && pinned.Joints.Count(j => j.Held) == 1 && pinned.Bodies[pinned.Joints.First(j => j.Held).BodyA].Motion == ArchetypeBody.Static,
            "a Static body holds the Dynamic ones fixed to it, and the actor stays");
        basis.Body = ArchetypeBody.None;
        locked.Body = ArchetypeBody.None;
        use.Body = ArchetypeBody.None;
        ArchetypePhysics loose = ArchetypePhysics.Of(chest);
        Check(loose.Bodies.Count == 2 && loose.Joints.All(j => j.BodyA == -1) && loose.Bodies.All(b => !b.MovesActor), "without a body above, a Jointer is anchored where the actor is placed");
        lid.Colliders.Clear();
        Check(ArchetypePhysics.JointOf(lid) == PhysicsJointType.Fixed && ArchetypePhysics.Problems(lid).Count() == 2, "a movable Jointer without a collider acts as Fixed and says so");
        charm.Body = ArchetypeBody.None;
        Check(ArchetypeAssets.Pack(chest).All(c => c.Type != ArchetypePhysicsData.Chunk), "an archetype without bodies has no OBPH");
    }

    private static void TestConvexHull3D()
    {
        static bool Closed(ConvexHull3D hull)
        {
            HashSet<(uint, uint)> edges = new();
            for (int t = 0; t < hull.Triangles.Length; t += 3)
                for (int e = 0; e < 3; e++)
                    if (!edges.Add((hull.Triangles[t + e], hull.Triangles[t + (e + 1) % 3])))
                        return false;
            return edges.All(e => edges.Contains((e.Item2, e.Item1))) && hull.PointCount - edges.Count / 2 + hull.TriangleCount == 2;
        }

        static bool Contains(ConvexHull3D hull, float[] points, float tolerance)
        {
            for (int t = 0; t < hull.Triangles.Length; t += 3)
            {
                Vector3 a = At(hull.Points, (int)hull.Triangles[t]), b = At(hull.Points, (int)hull.Triangles[t + 1]), c = At(hull.Points, (int)hull.Triangles[t + 2]);
                Vector3 n = Vector3.Cross(b - a, c - a).Normalized();
                for (int i = 0; i < points.Length / 3; i++)
                    if (Vector3.Dot(n, At(points, i) - a) > tolerance)
                        return false;
            }
            return true;
        }

        static Vector3 At(float[] p, int i) => new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);

        List<float> cube = new();
        for (int i = 0; i < 8; i++)
            cube.AddRange(new[] { (i & 1) != 0 ? 1.0f : -1.0f, (i & 2) != 0 ? 1.0f : -1.0f, (i & 4) != 0 ? 1.0f : -1.0f });
        cube.AddRange(new[] { 0.0f, 0.0f, 0.0f, 0.5f, 0.2f, -0.3f, 1.0f, 1.0f, 1.0f });
        ConvexHull3D box = ConvexHull3D.Build(cube.ToArray());
        Check(box.IsValid && box.PointCount == 8 && Closed(box) && Contains(box, cube.ToArray(), 1e-4f), $"a cube's hull keeps its 8 corners ({box.PointCount} points, {box.TriangleCount} triangles)");

        Random random = new(7);
        float[] sphere = new float[3000 * 3];
        for (int i = 0; i < 3000; i++)
        {
            Vector3 v = new Vector3((float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1).Normalized() * (float)(0.5 + random.NextDouble() * 0.5);
            sphere[i * 3] = v.x * 3.0f;
            sphere[i * 3 + 1] = v.y + 10.0f;
            sphere[i * 3 + 2] = v.z;
        }
        ConvexHull3D full = ConvexHull3D.Build(sphere, 255);
        Check(full.IsValid && full.PointCount <= 255 && Closed(full), $"a point cloud's hull is closed ({full.PointCount} points)");
        ConvexHull3D limited = ConvexHull3D.Build(sphere, 32);
        Check(limited.IsValid && limited.PointCount <= 32 && Closed(limited), $"the vertex limit holds ({limited.PointCount} of 32)");
        Check(!ConvexHull3D.Build(new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f, 1f, 1f, 0f }).IsValid, "flat points have no hull");

        MeshAssets.RawPart part = new() { MeshName = "Rock", MaterialName = "Stone", Positions = cube.Take(24).ToArray(), Indices = new uint[] { 0, 1, 3, 0, 3, 2, 4, 6, 7, 0, 0, 1 } };
        MeshAssets.RawNode node = new() { Name = "Rock", Mesh = 0, Local = new float[] { 2, 0, 0, 0, 0, 2, 0, 0, 0, 0, 2, 0, 5, 0, 0, 1 } };
        ModelImportSettings settings = new() { Collision = "mesh", MaxHullVertices = 16 };
        AssetDataFile? raw = CollisionAssets.ToRawFile(new[] { part }, new[] { node }, settings);
        Check(raw is not null && raw.Items.Count == 2 && raw.Items[0].Path == "" && raw.Items[1].Path == "Rock", "collision raw data has a combined item and one per mesh");
        List<CollisionAssets.Cooked> cooked = CollisionAssets.Cook(raw!);
        Check(cooked[0].Hull.PointCount == 8 && Math.Abs(cooked[0].Min[0] - 3.0f) < 1e-5f && Math.Abs(cooked[0].Max[0] - 7.0f) < 1e-5f,
            $"the combined hull is placed by the node ({cooked[0].Min[0]}..{cooked[0].Max[0]})");
        Check(cooked[1].Indices.Length == 9 && cooked[1].Vertices.Length == 24, $"the welded mesh drops degenerate triangles ({cooked[1].Indices.Length / 3} triangles)");
        Check(CollisionAssets.ToRawFile(new[] { part }, new[] { node }, new ModelImportSettings()) is null, "collision is off by default");
        JsonObject import = new();
        settings.WriteTo(import);
        ModelImportSettings read = ModelImportSettings.FromJSON(import);
        Check(read.Collision == "mesh" && read.MaxHullVertices == 16 && read.SameAs(settings), "collision settings round-trip");
        new ModelImportSettings().WriteTo(import);
        Check(import["collision"] is null, "default collision settings aren't written");

        MeshAssets.RawPart Shift(string mesh, string material, float dx)
        {
            float[] p = part.Positions.ToArray();
            for (int i = 0; i < p.Length; i += 3)
                p[i] += dx;
            return new MeshAssets.RawPart { MeshName = mesh, MaterialName = material, MeshIndex = 0, Positions = p, Indices = part.Indices };
        }
        MeshAssets.RawPart[] parts = { Shift("A", "x", 0), Shift("A", "y", 10), Shift("B", "x", 20), Shift("C", "x", 30) };
        ModelImportSettings perMesh = new() { Collision = "convex", MaxHullVertices = 64 };
        perMesh.SetCollisionOverride("B", new ModelCollisionOverride { Mode = "mesh", MaxHullVertices = 8 });
        perMesh.SetCollisionOverride("C", new ModelCollisionOverride { Mode = "none" });
        perMesh.SetCollisionOverride("A", new ModelCollisionOverride());
        AssetDataFile? meshes = CollisionAssets.ToRawFile(parts, Array.Empty<MeshAssets.RawNode>(), perMesh);
        Check(meshes is not null && string.Join(",", meshes.Items.Select(i => i.Path)) == ",A,A/x,A/y,B" && perMesh.CollisionMeshes.Count == 2,
            $"one item per mesh, one per submesh of a mesh with several, none for a mesh turned off, default overrides dropped ({string.Join(",", meshes?.Items.Select(i => i.Path) ?? [])})");
        List<CollisionAssets.Cooked> perCooked = CollisionAssets.Cook(meshes!);
        Check(perCooked[1].Mode == CollisionAssets.ModeConvex && perCooked[1].Max[0] > 10.0f && perCooked[1].Vertices.Length == 0, "a mesh item merges its submeshes and follows the model's mode");
        Check(perCooked[2].Max[0] < 5.0f && perCooked[3].Min[0] > 5.0f && perCooked[2].Hull.IsValid && perCooked[3].Mode == CollisionAssets.ModeConvex,
            $"each submesh item holds only its submesh, with the mesh's mode ({perCooked[2].Max[0]}, {perCooked[3].Min[0]})");
        Check(perCooked[4].Mode == CollisionAssets.ModeMesh && perCooked[4].Vertices.Length > 0, "a mesh override cooks its triangles");
        Check(perCooked[0].Max[0] > 30.0f && perCooked[0].Min[0] > -2.0f, $"the combined item still covers the mesh turned off ({perCooked[0].Max[0]})");
        ModelImportSettings onlyOne = new();
        onlyOne.SetCollisionOverride("B", new ModelCollisionOverride { Mode = "convex" });
        AssetDataFile? one = CollisionAssets.ToRawFile(parts, Array.Empty<MeshAssets.RawNode>(), onlyOne);
        List<CollisionAssets.Cooked> oneCooked = one is null ? new() : CollisionAssets.Cook(one);
        Check(one is not null && one.Items.Count == 2 && oneCooked[0].Min[0] > 15.0f && oneCooked[0].Max[0] < 25.0f,
            "with the model's collision off, a mesh turned on still cooks, and the combined item holds only it");
        JsonObject perJson = new();
        perMesh.WriteTo(perJson);
        ModelImportSettings perRead = ModelImportSettings.FromJSON(perJson);
        Check(perRead.SameAs(perMesh) && perRead.CollisionModeOf("B") == "mesh" && perRead.MaxHullOf("B") == 8 && perRead.CollisionModeOf("A") == "convex" && perRead.MaxHullOf("A") == 64,
            "mesh overrides round-trip and fall back to the model's values");
    }

    private static void TestPhysicsMaterialAsset()
    {
        Check(PhysicsMaterialAsset.IsPhysicsMaterial("Assets/Ice.XPM") && AssetMetaStore.IsEmbedded("Assets/Ice.xpm"), "the .xpm extension embeds its meta");
        PhysicsMaterialAsset empty = PhysicsMaterialAsset.Parse("{}");
        Check(empty.Friction == 0.5f && empty.Restitution == 0.0f && empty.Density == 1000.0f && empty.FrictionCombine == PhysicsCombineMode.Average && empty.Problem() is null, "defaults");
        PhysicsMaterialAsset ice = new() { Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid() }, Friction = 0.02f, Restitution = 0.1f, Density = 917.0f, FrictionCombine = PhysicsCombineMode.Minimum };
        string json = ice.ToJSON();
        PhysicsMaterialAsset parsed = PhysicsMaterialAsset.Parse(json);
        Check(parsed.SameAs(ice) && parsed.Meta?["guid"] is not null && json.Contains("\"frictionCombine\": \"minimum\""), "round-trips with its meta");
        PhysicsMaterialAsset loose = PhysicsMaterialAsset.Parse("{ \"restitutionCombine\": \"max\", \"note\": 1 }");
        Check(loose.RestitutionCombine == PhysicsCombineMode.Maximum && loose.Extra["note"] is not null && loose.ToJSON().Contains("\"note\""), "aliases and unknown keys");
        bool threw = false;
        try { PhysicsMaterialAsset.Parse("{ \"frictionCombine\": \"sideways\" }"); }
        catch (InvalidDataException) { threw = true; }
        Check(threw, "an unknown combine mode is an error");
        Check(new PhysicsMaterialAsset { Restitution = 1.5f }.Problem() is not null && new PhysicsMaterialAsset { Density = 0.0f }.Problem() is not null, "bad values are problems");
        byte[] header = PhysicsMaterialAssets.Header(ice);
        Check(header.Length == PhysicsMaterialAssets.HeaderSize && BitConverter.ToInt32(header, 0) == PhysicsMaterialAssets.LayoutVersion
            && BitConverter.ToSingle(header, 4) == 0.02f && BitConverter.ToSingle(header, 12) == 917.0f && BitConverter.ToUInt32(header, 16) == (uint)PhysicsCombineMode.Minimum,
            "the PMHD layout the engine reads");
        Check(empty.Preset == "Generic" && empty.Transmission[0] == 0.1f && BitConverter.ToSingle(header, 24) == 0.1f && BitConverter.ToSingle(header, 32) == 0.03f, "a material without acoustics is Generic");
        PhysicsMaterialAsset wall = new() { Preset = "Rock" };
        PhysicsMaterialAsset rock = PhysicsMaterialAsset.Parse(wall.ToJSON());
        Check(rock.Preset == "Rock" && rock.SameAs(wall) && rock.Clone().Preset == "Rock" && rock.Transmission[1] == 0.002f, "a preset fills the values, and keeps its name beside a twin");
        rock.Transmission[2] = 0.5f;
        Check(rock.Preset.Length == 0 && !rock.SameAs(wall) && !rock.ToJSON().Contains("preset") && wall.Transmission[2] == 0.001f, "other values are no preset");
        Check(PhysicsMaterialAsset.Parse("{ \"acoustics\": { \"preset\": \"wood\" } }").Transmission[0] == 0.07f, "a preset alone is enough");
        threw = false;
        try { PhysicsMaterialAsset.Parse("{ \"acoustics\": { \"transmission\": [1, 2] } }"); }
        catch (InvalidDataException) { threw = true; }
        rock.Transmission[0] = 1.5f;
        Check(threw && rock.Problem() is not null, "bad transmissions are refused");
    }

    private static void TestPhysicsSettings()
    {
        PhysicsProjectSettings defaults = PhysicsProjectSettings.FromJSON(null);
        Check(defaults.Gravity[1] == -9.81f && defaults.FixedUpdateHz == 60 && defaults.Collides(3, 7) && defaults.LayerName(0) == "Default" && defaults.LayerName(5) == "Layer 5", "defaults");
        PhysicsProjectSettings settings = new() { FixedUpdateHz = 50, MaxFixedSteps = 5, VelocitySteps = 12, PositionSteps = 3, AllowSleep = false, DefaultMaterial = "0123456789abcdef0123456789abcdef" };
        settings.Gravity[1] = -4.9f;
        settings.Layers[2] = "Debris";
        settings.SetCollides(2, 0, false);
        JsonObject root = new() { ["future"] = 1 };
        settings.WriteTo(root);
        PhysicsProjectSettings read = PhysicsProjectSettings.FromJSON(JsonNode.Parse(root.ToJsonString())!.AsObject());
        Check(read.Gravity[1] == -4.9f && read.FixedUpdateHz == 50 && read.MaxFixedSteps == 5 && read.VelocitySteps == 12 && read.PositionSteps == 3 && !read.AllowSleep, "values round-trip");
        Check(read.DefaultMaterial == settings.DefaultMaterial && read.LayerName(2) == "Debris" && root["layers"]!.AsArray().Count == 3 && root["future"] is not null, "names, material and unknown keys");
        Check(!read.Collides(2, 0) && !read.Collides(0, 2) && read.Collides(2, 2) && read.CollisionMatrix[5] == ~0u, "the matrix round-trips symmetric");
        JsonObject oneSided = new() { ["collisionMatrix"] = new JsonArray(0xFFFFFFFEL) };
        PhysicsProjectSettings fixedUp = PhysicsProjectSettings.FromJSON(oneSided);
        Check(!fixedUp.Collides(0, 0) && fixedUp.Collides(0, 1) && fixedUp.Collides(1, 0), "a cleared bit clears both directions");
        JsonObject table = settings.ToConfigTable();
        Check(table["layers"] is null && table["fixedUpdateHz"]!.GetValue<int>() == 50, "the player table has no layer names");
        JsonObject clamped = new() { ["fixedUpdateHz"] = 0, ["velocitySteps"] = 500, ["gravity"] = new JsonArray(1, "x") };
        PhysicsProjectSettings bad = PhysicsProjectSettings.FromJSON(clamped);
        Check(bad.FixedUpdateHz == 1 && bad.VelocitySteps == 64 && bad.Gravity[0] == 1 && bad.Gravity[1] == -9.81f, "out-of-range values clamp, bad ones fall back");
    }

    private static void TestSettingsModel()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xgVerify.Settings." + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "Page.json");
            SettingsFile missing = new(path);
            Check(missing.Error is null && !missing.Exists && !missing.HasChanges, "a missing file starts empty");
            missing.Set("speed", 2.5f);
            missing.Set("name", "x");
            Check(missing.HasChanges && missing.Apply() && File.Exists(path) && !missing.HasChanges, "the first Apply creates the file");
            File.WriteAllText(path, "{\n    \"name\": \"x\",\n    \"speed\": 2.5,\n    \"future\": [1, 2]\n}\n");
            SettingsFile file = new(path);
            Check(!file.HasChanges && file.GetString("name") == "x" && file.GetFloat("speed") == 2.5f && file.GetInt("missing", 7) == 7, "values read, no changes after a reformat");
            file.Set("name", "y");
            file.Revert();
            Check(!file.HasChanges && file.GetString("name") == "x", "Revert drops the draft");
            file.Set("on", true);
            Check(file.Apply() && File.ReadAllText(path).Contains("\"future\"") && file.GetBool("on"), "unknown keys kept on Apply");
            SettingsFile page = new(path);
            page.Set("speed", 9.0f);
            page.Remove("on");
            File.WriteAllText(path, "{ \"name\": \"z\", \"speed\": 4, \"future\": [3], \"on\": true, \"added\": 1 }");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
            Check(page.Refresh() && page.GetString("name") == "z" && page.GetInt("added") == 1, "Refresh takes another writer's values");
            Check(page.GetFloat("speed") == 9.0f && !page.Draft.ContainsKey("on") && page.HasChanges, "Refresh keeps edited and removed keys");
            page.Revert();
            Check(!page.HasChanges && page.GetInt("speed") == 4 && page.GetBool("on") && !page.Refresh(), "Revert after Refresh gives the new file");
            string readable = File.ReadAllText(path);
            File.WriteAllText(path, "{ broken");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(10));
            Check(!page.Refresh() && page.Error is null && page.GetString("name") == "z", "Refresh ignores a file it can't read");
            File.WriteAllText(path, readable);
            file.Reload();
            file.Remove("name");
            file.Remove("speed");
            file.Remove("future");
            file.Remove("added");
            file.Remove("on");
            Check(file.Apply() && File.ReadAllText(path).Trim() == "{}" && new SettingsFile(path).Error is null, "removing every key writes an empty object");
            File.WriteAllText(path, "  \r\n");
            SettingsFile blank = new(path);
            Check(blank.Error is null && blank.Exists && !blank.HasChanges, "a blank file reads as empty");
            File.WriteAllText(path, "{ not json");
            byte[] before = File.ReadAllBytes(path);
            SettingsFile broken = new(path);
            broken.Set("name", "z");
            Check(broken.Error is not null && !broken.HasChanges && !broken.Apply() && File.ReadAllBytes(path).SequenceEqual(before), "an unreadable file stays byte-identical");
            File.WriteAllText(path, "[1, 2]");
            Check(new SettingsFile(path).Error is not null, "a file without an object is an error");

            string[] terms = SettingsSearch.Terms("  port  MCP ");
            Check(terms.Length == 2 && !SettingsSearch.Matches(terms, "Server", "Server", "Port", "address")
                && SettingsSearch.Matches(terms, "MCP Server", null, "Port", "") && !SettingsSearch.Matches([], "x"), "every term must match some text");
            Check(SettingsSearch.Matches(SettingsSearch.Terms("TOKEN"), "Connections", "Access", "Token", null), "search ignores case");
            List<(int Start, int Length)> marks = SettingsSearch.Highlights(SettingsSearch.Terms("con ion nn"), "Connections");
            Check(marks.Count == 2 && marks[0] == (0, 4) && marks[1] == (7, 3), $"highlights: {string.Join(",", marks)}");
            marks = SettingsSearch.Highlights(SettingsSearch.Terms("conn nec"), "Connections");
            Check(marks.Count == 1 && marks[0] == (0, 6), $"overlapping highlights merge: {string.Join(",", marks)}");
            marks = SettingsSearch.Highlights(SettingsSearch.Terms("port ser"), "Server > Port");
            Check(marks.Count == 2 && marks[0] == (0, 3) && marks[1] == (9, 4), $"highlights in order: {string.Join(",", marks)}");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static void TestRichText()
    {
        static string Show(string text) => string.Join("|", xg.imui.RichTextParser.Parse(text).Select(b => $"{(b.SpaceBefore ? "_" : "")}{b.Kind.ToString()[0]}{b.Marker}{(b.Depth > 0 ? b.Depth : "")}:"
            + string.Concat(b.Spans.Select(s => (s.Style switch { xg.imui.RichTextStyle.Bold => "B", xg.imui.RichTextStyle.Code => "C", _ => "" }) + $"<{s.Text.Replace("\n", "/")}>" + (s.Link is null ? "" : $"({s.Link})")))));
        void Same(string text, string expected) => Check(Show(text) == expected, $"rich text {text.Replace("\n", "/")}: {Show(text)}");

        Same("", "");
        Same("plain", "P:<plain>");
        Same("a\nb\n\nc", "P:<a>|P:<b>|_P:<c>");
        Same("a\r\nb", "P:<a>|P:<b>");
        Same("x **b** y", "P:<x >B<b>< y>");
        Same("**a `c` b**", "P:B<a >C<c>B< b>");
        Same("`**x**`", "P:C<**x**>");
        Same("**open", "P:<**open>");
        Same("`open", "P:<`open>");
        Same("``", "P:<``>");
        Same("****", "P:<****>");
        Same("2 * 3 ** 4", "P:<2 * 3 ** 4>");
        Same("\\*\\*a\\`\\\\", "P:<**a`\\>");
        Same("[a](b) c", "P:<a>(b)< c>");
        Same("**[a](b)**", "P:B<a>(b)");
        Same("[a] (b) [c]( ) [d", "P:<[a] (b) [c]( ) [d>");
        Same("[x [a](b)", "P:<[x ><a>(b)");
        Same("# Title `c`", "H:B<Title >C<c>");
        Same("#no", "P:<#no>");
        Same("- a\n  - b\n12. c\n-no", "I\u2022:<a>|I\u20221:<b>|I12.:<c>|P:<-no>");
        Same("* **b** c", "I\u2022:B<b>< c>");
        Same("```cs\nint x;\n\n  y\n```\nafter", "C:C<int x;//  y>|_P:<after>");
        Same("a\n```\nstill arriving\n**x", "P:<a>|_C:C<still arriving/**x>");
        Same("```\n```", "C:C<>");
        Same("  ```\n  a\n    b\n  ```", "C:C<a/  b>");
        Same("```a``` b", "P:<``>C<a><`` b>");

        static float Measure(string text, xg.imui.RichTextStyle style) => text.Length * (style == xg.imui.RichTextStyle.Bold ? 12.0f : 10.0f);
        static xg.imui.RichTextLayout Lay(string text, float width) => xg.imui.RichTextLayout.Build(xg.imui.RichTextParser.Parse(text), width, 20.0f, Measure);
        static string Runs(xg.imui.RichTextLayout l) => string.Join("|", l.Runs.Select(r => $"{r.X:0},{r.Y:0} {r.Text}"));
        Check(Runs(Lay("one two three", 80.0f)) == "0,0 one two |0,20 three" && Lay("one two three", 80.0f).Height == 40.0f, "wraps at words: " + Runs(Lay("one two three", 80.0f)));
        Check(Runs(Lay("abcdefghij", 40.0f)) == "0,0 abcd|0,20 efgh|0,40 ij", "breaks long words: " + Runs(Lay("abcdefghij", 40.0f)));
        Check(Runs(Lay("- aa bb", 60.0f)) == "0,0 \u2022|16,0 aa |16,20 bb", "items hang: " + Runs(Lay("- aa bb", 60.0f)));
        xg.imui.RichTextLayout code = Lay("```\nabcdef\ng\n```", 52.0f);
        Check(Runs(code) == "6,6 abcd|6,26 ef|6,46 g" && code.Codes.Count == 1 && code.Codes[0].Text == "abcdef\ng" && code.Height == 72.0f, "code wraps and keeps its text: " + Runs(code));
        xg.imui.RichTextLayout links = Lay("[aa bb](t) **c**", 45.0f);
        Check(links.Links.Count == 1 && links.Runs.Count(r => r.Link == 0) == 2 && links.Runs[^1].Style == xg.imui.RichTextStyle.Bold, "a link over two lines: " + Runs(links));
        Check(Lay("a\n\nb", 100.0f).Height == 40.0f + xg.imui.RichTextLayout.BlockSpacing, "paragraph spacing");
        Check(Runs(Lay("\U0001F600\U0001F600", 5.0f)) == "0,0 \U0001F600|0,20 \U0001F600", "surrogate pairs stay together");
        Check(Lay("", 100.0f).Height == 0.0f, "empty text");

        Random random = new(7);
        const string alphabet = "ab *`[]()#-1.\\\n \t";
        bool sane = true;
        for (int i = 0; i < 4000 && sane; i++)
        {
            string text = string.Concat(Enumerable.Range(0, random.Next(60)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            float width = random.Next(1, 120);
            xg.imui.RichTextLayout layout = Lay(text, width);
            sane = layout.Runs.All(r => r.Y >= 0.0f && r.Y + 20.0f <= layout.Height + 0.01f && (r.Text.Length <= 1 || r.X + r.Width <= width + 0.01f || r.Text.EndsWith('.') || r.X > 0.0f));
            if (!sane)
                Check(false, $"layout of '{text.Replace("\n", "/")}' at {width}");
        }
        Check(sane, "random texts lay out inside their height");
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Lay(string.Concat(Enumerable.Repeat("Some **bold** text with `code` and a [link](x) that goes on.\n", 2000)), 400.0f);
        Lay(new string('[', 20000), 400.0f);
        Lay(new string('`', 20001) + "a", 400.0f);
        Check(clock.ElapsedMilliseconds < 3000, $"long texts stay fast: {clock.ElapsedMilliseconds} ms");
    }

    private static void TestIconImage()
    {
        int w = 100, h = 100;
        byte[] image = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                bool ring = (x - 50) * (x - 50) + (y - 50) * (y - 50) is >= 900 and < 1600;
                byte v = ring ? (byte)0 : (byte)255;
                image[i] = v;
                image[i + 1] = v;
                image[i + 2] = v;
                image[i + 3] = 255;
            }
        int ow = w, oh = h;
        byte[] prepared = xg.editor.IconImage.Prepare(image, ref ow, ref oh, 1000);
        Check(ow == 100 && oh == 100, "images within maxSize keep their size");
        Check(prepared[3] == 0 && prepared[(99 * w + 99) * 4 + 3] == 0, "the edge-connected background becomes transparent");
        Check(prepared[(50 * w + 50) * 4 + 3] == 255 && prepared[(50 * w + 50) * 4] == 255, "an enclosed area of the background colour stays opaque");
        Check(prepared[(50 * w + 15) * 4 + 3] == 255 && prepared[(50 * w + 15) * 4] == 0, "the drawing stays opaque");
        Check(prepared[(10 * w + 50) * 4 + 3] == 0 && prepared[(10 * w + 50) * 4] < 64, "transparent pixels take the colour of their visible neighbours");

        byte[] alpha = (byte[])image.Clone();
        alpha[3] = 0;
        int aw = w, ah = h;
        byte[] kept = xg.editor.IconImage.Prepare(alpha, ref aw, ref ah, 1000);
        Check(kept[(99 * w + 99) * 4 + 3] == 255, "images that already have transparency keep their alpha");

        int sw = w, sh = h;
        byte[] small = xg.editor.IconImage.Prepare(image, ref sw, ref sh, 32);
        Check(sw == 32 && sh == 32 && small.Length == 32 * 32 * 4, "large images shrink to maxSize");
        Check(small[3] == 0 && small[(16 * 32 + 16) * 4 + 3] == 255, "shrinking keeps transparent corners and the opaque centre");
        int ringPixel = (16 * 32 + 4) * 4;
        Check(small[ringPixel + 3] > 0 && small[ringPixel] < 128, "the shrunk ring stays dark where it is visible (no white fringe)");
    }

    private sealed class NumberFields
    {
        public float F = float.NaN;
        public double D = double.NegativeInfinity;
        public float Plain = 0.1f;
        public xg.math.Vector3 V = new(float.PositiveInfinity, 1.5f, float.NaN);
    }

    private static void TestPlacementMath()
    {
        bool Close(Vector3 a, Vector3 b) => (a - b).Length() < 1e-4f;
        Quaternion yaw = Quaternion.FromAxisAngle(new Vector3(0, 1, 0), 0.7f);

        var (upright, keep) = PlacementMath.RestOn(new Vector3(2, 1, -3), new Vector3(0, 0, 1), yaw, 0.5f, false);
        Check(Close(upright, new Vector3(2, 1.5f, -3)), "upright lifts the pivot by bottom along +Y");
        Check(keep == yaw, "upright keeps the source rotation");

        Vector3 slope = new Vector3(1, 1, 0).Normalized();
        var (aligned, turned) = PlacementMath.RestOn(new Vector3(0, 0, 0), slope, Quaternion.Identity, 2.0f, true);
        Check(Close(aligned, slope * 2.0f), "aligned lifts along the normal");
        Check(Close(turned * new Vector3(0, 1, 0), slope), "aligned turns +Y onto the normal");

        var (wall, wallTurn) = PlacementMath.RestOn(new Vector3(5, 1, 0), new Vector3(-1, 0, 0), yaw, 1.0f, true);
        Check(Close(wall, new Vector3(4, 1, 0)), "wall placement lifts out of the wall");
        Check(Close(wallTurn * (yaw.Inverse() * new Vector3(0, 1, 0)), new Vector3(-1, 0, 0)), "aligned keeps the source turn on top of the tilt");

        var (zero, _) = PlacementMath.RestOn(new Vector3(1, 2, 3), default, yaw, 1.0f, true);
        Check(Close(zero, new Vector3(1, 3, 3)), "a zero normal falls back to upright");

        Vector3 a = new(-1, 0, -1), b = new(1, 0, -1), c = new(0, 0, 1);
        float? down = PlacementMath.RayTriangle(new Vector3(0, 5, 0), new Vector3(0, -2, 0), a, b, c);
        Check(down is float t && MathF.Abs(t - 2.5f) < 1e-5f, "ray hits the triangle at t in direction units");
        Check(PlacementMath.RayTriangle(new Vector3(0, -5, 0), new Vector3(0, 1, 0), a, b, c) is float back && MathF.Abs(back - 5) < 1e-5f, "back face hits too");
        Check(PlacementMath.RayTriangle(new Vector3(3, 5, 0), new Vector3(0, -1, 0), a, b, c) is null, "ray beside the triangle misses");
        Check(PlacementMath.RayTriangle(new Vector3(0, 5, 0), new Vector3(0, 1, 0), a, b, c) is null, "triangle behind the ray misses");
        Check(PlacementMath.RayTriangle(new Vector3(0, 5, 0), new Vector3(1, 0, 0), a, b, c) is null, "parallel ray misses");
    }

    private static void TestLightMarkers()
    {
        TransformData world = TransformData.Identity;
        world.PositionZ = 10.0f;
        Vector3 zero = new(0, 0, 0), forward = new(0, 0, 1);
        LightData light = LightData.Default;
        bool Hit(float x, float y, out float distance) => Light.RaycastMarker(light, world, zero, new Vector3(x, y, 0), forward, out distance);

        Check(Hit(0, 0, out float at) && MathF.Abs(at - 10.0f) < 0.001f, "point marker centre");
        Check(Hit(0.3f, 0, out _) && !Hit(0.4f, 0, out _), "point marker edge");
        Check(!Light.RaycastMarker(light, world, zero, zero, new Vector3(0, 0, -1), out _), "marker behind the ray");
        world.ScaleX = world.ScaleY = world.ScaleZ = 5.0f;
        Check(!Hit(0.4f, 0, out _), "scale doesn't grow the marker");
        world.PositionZ = 1000.0f;
        Check(Hit(0.9f, 0, out _) && !Hit(1.1f, 0, out _), "far markers stop growing");

        world = TransformData.Identity;
        world.PositionZ = 10.0f;
        world.RotationY = world.RotationW = MathF.Sqrt(0.5f);
        light.Type = LightType.Spot;
        Check(Hit(0.9f, 0, out _) && !Hit(-0.4f, 0, out _) && !Hit(1.2f, 0, out _), "spot marker points along +Z");
        light.Type = LightType.Directional;
        Check(Hit(1.3f, 0, out _) && !Hit(-0.4f, 0, out _), "directional marker points along +Z");
        world.ScaleZ = -1.0f;
        Check(Hit(-1.3f, 0, out _) && !Hit(0.4f, 0, out _), "mirrored marker");
        light.Type = LightType.Ambient;
        Check(Hit(0, 0.3f, out _) && !Hit(1.0f, 0, out _), "ambient marker");
    }

    private static void TestCameraMarkers()
    {
        TransformData world = TransformData.Identity;
        world.PositionZ = 10.0f;
        Vector3 zero = new(0, 0, 0), forward = new(0, 0, 1);
        bool Hit(float x, float y, out float distance) => Camera.RaycastMarker(world, zero, new Vector3(x, y, 0), forward, out distance);

        Check(Hit(0, 0, out float at) && MathF.Abs(at - 9.44f) < 0.001f, "camera marker, from the back of its body");
        Check(Hit(0.15f, 0, out _) && !Hit(0.17f, 0, out _), "camera marker sides");
        Check(Hit(0, 0.43f, out _) && !Hit(0, 0.45f, out _) && !Hit(0, -0.17f, out _), "camera marker reels are on top");
        Check(!Camera.RaycastMarker(world, zero, zero, new Vector3(0, 0, -1), out _), "camera marker behind the ray");
        Check(!Camera.RaycastMarker(world, new Vector3(0, 0, 10), zero, forward, out _), "no marker for the view's own place");
        world.ScaleX = world.ScaleY = world.ScaleZ = 5.0f;
        Check(!Hit(0.17f, 0, out _), "scale doesn't grow the camera marker");
        world = TransformData.Identity;
        world.PositionZ = 10.0f;
        world.RotationY = world.RotationW = MathF.Sqrt(0.5f);
        Check(Hit(0.2f, 0, out _) && !Hit(0.22f, 0, out _) && Hit(-0.55f, 0, out _) && !Hit(-0.57f, 0, out _), "camera marker looks along +Z");
    }

    private static void TestLightRangeLines()
    {
        TransformData world = TransformData.Identity;
        world.PositionX = 3.0f;
        world.ScaleX = world.ScaleY = world.ScaleZ = 4.0f;
        Vector3 camera = new(3, 0, -10);
        LightData light = LightData.Default;
        light.Range = 5.0f;
        List<DebugLine> Lines()
        {
            List<DebugLine> lines = new();
            Light.RangeLines(light, world, camera, lines);
            return lines;
        }
        float Far(DebugLine line) => MathF.Sqrt((line.ToX - 3) * (line.ToX - 3) + line.ToY * line.ToY + line.ToZ * line.ToZ);

        List<DebugLine> sphere = Lines();
        Check(sphere.Count == 144 && sphere.All(l => MathF.Abs(Far(l) - 5.0f) < 1e-3f), "a point light's lines lie on its range, whatever its scale");
        light.Type = LightType.Spot;
        List<DebugLine> cone = Lines();
        Check(cone.Count > 100 && cone.All(l => Far(l) < 5.001f && l.ToZ >= 0.0f) && cone.Any(l => Far(l) > 4.999f), "a spot light's lines end at its range");
        light.Type = LightType.Directional;
        Check(MathF.Abs(Lines().Max(l => l.ToZ) - 0.35f * 8.0f) < 1e-3f, "a directional light's long rays");
        light.Type = LightType.Ambient;
        Check(Lines().Count == 0, "an ambient light has no range");

        System.Numerics.Vector3 N(float x, float y, float z) => new(x, y, z);
        foreach (float orthographic in new[] { 0.0f, 3.0f })
        {
            ViewProjector view = new(new Rect(new Vector2(0, 0), new Vector2(800, 600)), new Vector3(0, 0, -10), _origin, new Vector3(0, 1, 0), 0.9f, orthographic);
            System.Numerics.Vector3 a = N(-2, 0, 0), b = N(2, 1, 8), middle = N(1, 0.75f, 6);
            view.Project(middle, out Vector2 on);
            Check(view.PixelsToSegment(on, a, b, out float pixels, out var nearest) && pixels < 0.05f && (nearest - middle).Length() < 0.01f, "point on a segment");
            view.Project(a, out Vector2 start);
            Check(view.PixelsToSegment(new Vector2(start.x - 7, start.y), a, b, out pixels, out nearest) && pixels > 6.5f && pixels < 7.1f && (nearest - a).Length() < 0.01f, "point beside the end");
            Check(!view.PixelsToSegment(on, N(0, 0, -20), N(1, 0, -15), out _, out _), "segment behind the camera");
            Check(view.PixelsToSegment(new Vector2(400, 300), N(0, 0, -20), N(0, 0, 5), out pixels, out _) && pixels < 0.05f, "segment through the camera");
        }
    }

    private static readonly Vector3 _origin = new(0, 0, 0);

    private static void TestSceneGizmos()
    {
        System.Numerics.Vector3 N(float x, float y, float z) => new(x, y, z);
        bool Near(System.Numerics.Vector3 a, System.Numerics.Vector3 b) => (a - b).Length() < 2e-3f;
        bool Close(float a, float b) => MathF.Abs(a - b) < 2e-3f;

        ViewProjector view = new(new Rect(new Vector2(10, 20), new Vector2(810, 620)), new Vector3(3, 4, -6), new Vector3(0, 0.5f, 0), new Vector3(0, 1, 0), 0.9f);
        System.Numerics.Vector3 point = N(0.7f, -0.3f, 1.2f);
        Check(view.Project(point, out Vector2 screen), "point in front projects");
        System.Numerics.Vector3 ray = view.Ray(screen);
        Check(Near(view.Eye + ray * (point - view.Eye).Length(), point), "ray through a projected point meets it");
        Check(!view.Project(view.Eye - view.Forward, out _), "point behind doesn't project");
        view.Project(point + view.Right * view.WorldPerPixel(point), out Vector2 next);
        Check(Close(next.x - screen.x, 1.0f), "world per pixel");

        view.Project(N(2, 0, 0), out Vector2 onAxis);
        Check(GizmoMath.AxisPoint(view.Eye, view.Ray(onAxis), N(0, 0, 0), N(1, 0, 0), out float along) && Close(along, 2), "axis point");
        Check(!GizmoMath.AxisPoint(N(0, 0, -5), N(0, 0, 1), N(0, 0, 0), N(0, 0, 1), out _), "axis along the ray");
        view.Project(N(1, 0, 2), out Vector2 onPlane);
        Check(GizmoMath.PlanePoint(view.Eye, view.Ray(onPlane), N(0, 0, 0), N(0, 1, 0), out var hit) && Near(hit, N(1, 0, 2)), "plane point");
        Check(!GizmoMath.PlanePoint(N(0, 1, 0), N(0, 1, 0), N(0, 0, 0), N(0, 1, 0), out _), "plane behind");

        float total = 0, last = 0;
        for (int degrees = 10; degrees <= 400; degrees += 10)
        {
            float a = degrees * MathF.PI / 180;
            float angle = GizmoMath.Angle(N(0, 1, 0), N(1, 0, 0), N(MathF.Cos(a), 0, -MathF.Sin(a)));
            total = GizmoMath.Unwrap(total, last, angle);
            last = angle;
        }
        Check(Close(total, 400 * MathF.PI / 180), "ring angle past a full turn");
        Check(Close(GizmoMath.Snap(0.74f, 0.5f), 0.5f) && Close(GizmoMath.Snap(-0.8f, 0.5f), -1) && GizmoMath.Snap(0.3f, 0) == 0.3f, "snap");
        Check(Close(GizmoMath.SegmentDistance(new Vector2(5, 3), new Vector2(0, 0), new Vector2(10, 0)), 3)
            && Close(GizmoMath.SegmentDistance(new Vector2(13, 4), new Vector2(0, 0), new Vector2(10, 0)), 5), "segment distance");

        foreach (float mirror in new[] { 1.0f, -1.0f })
        {
            var parent = System.Numerics.Matrix4x4.CreateScale(2, 2, 2 * mirror) * System.Numerics.Matrix4x4.CreateFromYawPitchRoll(0.7f, 0.3f, -0.4f)
                * System.Numerics.Matrix4x4.CreateTranslation(5, 6, 7);
            var local = System.Numerics.Quaternion.CreateFromYawPitchRoll(0.2f, 0.9f, 0.1f);
            var axis = System.Numerics.Vector3.Normalize(N(1, 2, 3));
            var turned = GizmoMath.RotateLocal(parent, local, axis, 0.6f);
            var v = N(0.3f, -0.8f, 0.5f);
            var before = System.Numerics.Vector3.TransformNormal(System.Numerics.Vector3.Transform(v, local), parent);
            var after = System.Numerics.Vector3.TransformNormal(System.Numerics.Vector3.Transform(v, turned), parent);
            var expected = System.Numerics.Vector3.Transform(before, System.Numerics.Quaternion.CreateFromAxisAngle(axis, 0.6f));
            Check(Near(after, expected), $"world turn under a parent (mirror {mirror})");
        }
        var stretched = System.Numerics.Matrix4x4.CreateScale(2, 1, 4) * System.Numerics.Matrix4x4.CreateRotationY(0.7f) * System.Numerics.Matrix4x4.CreateTranslation(1, 2, 3);
        Check(GizmoMath.ToLocalPoint(stretched, N(4, 4, 4), out var inside) && Near(System.Numerics.Vector3.Transform(inside, stretched), N(4, 4, 4)), "local point under a stretched parent");
        Check(!GizmoMath.ToLocalPoint(System.Numerics.Matrix4x4.CreateScale(1, 0, 1), N(1, 1, 1), out _), "flat parent has no local point");
        Vector3[] corners = WorldBox.From(new Vector3(-1, -2, -3), new Vector3(1, 2, 3), [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]).Corners();
        Check(corners[0].x == -1 && corners[0].z == -3 && corners[7].y == 2 && corners[7].z == 3, "box corners");
    }

    private static void TestSceneGeometry()
    {
        xg.math.Vector3 V(float x, float y, float z) => new(x, y, z);
        bool Near(float a, float b) => MathF.Abs(a - b) < 1e-3f;
        float[] Place(float x, float y, float z, float yaw = 0.0f, float sx = 1.0f, float sy = 1.0f, float sz = 1.0f)
        {
            float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
            return [c * sx, 0, -s * sx, 0, 0, sy, 0, 0, s * sz, 0, c * sz, 0, x, y, z, 1];
        }
        WorldBox Unit(params float[] m) => WorldBox.From(V(-0.5f, -0.5f, -0.5f), V(0.5f, 0.5f, 0.5f), m);

        WorldBox cube = Unit(Place(0, 0, 0));
        WorldBox turned = Unit(Place(0, 0, 0, MathF.PI / 4));
        Check(Near(cube.Bounds.Min.x, -0.5f) && Near(cube.Bounds.Size.y, 1.0f), "unit box bounds");
        Check(Near(turned.Bounds.Max.x, MathF.Sqrt(0.5f)) && Near(turned.Bounds.Max.y, 0.5f), "turned box bounds");
        Check(cube.Raycast(V(0, 5, 0), V(0, -1, 0), out float d, out xg.math.Vector3 n) && Near(d, 4.5f) && Near(n.y, 1.0f), "ray from above");
        Check(turned.Raycast(V(5, 0, 0), V(-1, 0, 0), out d, out n) && Near(d, 5 - MathF.Sqrt(0.5f)), "ray at a turned edge");
        Check(!turned.Raycast(V(0.6f, 5, 0.6f), V(0, -1, 0), out _, out _), "the corner of a turned box's bounds is empty");
        Check(!cube.Raycast(V(0, 5, 0), V(0, 1, 0), out _, out _) && !cube.Raycast(V(2, 5, 0), V(0, -1, 0), out _, out _), "rays that miss");
        Check(!cube.Raycast(V(0, 0, 0), V(0, -1, 0), out _, out _), "a ray from inside doesn't hit");
        Check(cube.Raycast(V(0, 0.5f, 0), V(0, -1, 0), out d, out _) && Near(d, 0.0f), "a ray from the surface hits");
        Check(!cube.Overlaps(Unit(Place(1, 0, 0))) && cube.Overlaps(Unit(Place(0.99f, 0, 0))), "touching isn't overlapping");
        Check(!turned.Overlaps(Unit(Place(1.05f, 0, 1.05f, MathF.PI / 4))) && turned.Overlaps(Unit(Place(0.6f, 0, 0.6f, MathF.PI / 4))), "turned boxes");
        Check(cube.Overlaps(cube) && Unit(Place(0, 0, 0, 0, 10, 10, 10)).Overlaps(cube), "same and contained");
        WorldBox plane = WorldBox.From(V(-5, 0, -5), V(5, 0, 5), Place(0, 1, 0));
        Check(plane.Raycast(V(1, 5, 1), V(0, -1, 0), out d, out n) && Near(d, 4.0f) && Near(n.y, 1.0f), "a flat box is hit");
        Check(plane.Raycast(V(1, -5, 1), V(0, 1, 0), out d, out n) && Near(d, 6.0f) && Near(n.y, -1.0f), "a flat box is hit from below");
        WorldBox flat = Unit(Place(0, 2, 0, 0, 1, 0, 1));
        Check(flat.Raycast(V(0, 5, 0), V(0, -1, 0), out d, out _) && Near(d, 3.0f), "a zero scale axis");
        Check(!Unit(Place(0, 0, 0, 0, 0, 0, 0)).Raycast(V(1, 5, 0), V(0, -1, 0), out _, out _), "a zero scale box");
        WorldBox mirrored = Unit(Place(0, 0, 0, 0, -2, 1, 1));
        Check(Near(mirrored.Bounds.Max.x, 1.0f) && mirrored.Raycast(V(5, 0, 0), V(-1, 0, 0), out d, out n) && Near(d, 4.0f) && Near(n.x, 1.0f), "a mirrored box");
        WorldBox tiny = Unit(Place(3, 0, 0, 0, 1e-5f, 1e-5f, 1e-5f));
        Check(tiny.Raycast(V(3, 1, 0), V(0, -1, 0), out d, out _) && Near(d, 1.0f), "a tiny box");
        WorldBox sheared = Unit([1, 0, 0, 0, 0.8f, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
        Check(Near(sheared.Bounds.Max.x, 0.9f) && sheared.Raycast(V(0.85f, 5, 0), V(0, -1, 0), out d, out _) && Near(d, 4.5f), "a sheared box falls back to its bounds");
        WorldBox offCenter = WorldBox.From(V(0, 0, 0), V(2, 4, 2), Place(10, 1, 0));
        Check(Near(offCenter.Bounds.Center.x, 11.0f) && offCenter.Raycast(V(11, 9, 1), V(0, -1, 0), out d, out _) && Near(d, 4.0f), "local bounds off the origin");
    }

    [RenderFeature("test.Blur", DisplayName = "Blur", Default = RenderGap.BeforePost, Allowed = RenderGaps.BeforePost | RenderGaps.AfterPost, Views = RenderViewKinds.Game)]
    private sealed class BlurFeature : RenderFeature
    {
        [Slot(RenderSlotAccess.Read, Format = RenderFormatClass.Color, Default = "game.WaterMask")]
        public RenderSlot Source = default;

        [Slot(RenderSlotAccess.Write, Default = "new:game.WaterMaskSoft", Name = "Destination")]
        public RenderSlot Output { get; private set; }

        [Slot(RenderSlotAccess.Read, Format = RenderFormatClass.Depth, Default = "xg.View.Depth", Optional = true)]
        public RenderSlot Depth { get; private set; }

        public float Radius = 4.0f;

        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    [RenderFeature("test.NoSlots")]
    private sealed class PlainFeature : RenderFeature
    {
        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    private sealed class NoAttributeFeature : RenderFeature
    {
        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    [RenderFeature("test.Readonly")]
    private sealed class ReadonlySlotFeature : RenderFeature
    {
        [Slot(RenderSlotAccess.Read)]
        public readonly RenderSlot Source = default;

        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    [RenderFeature("test.WrongType")]
    private sealed class WrongTypeFeature : RenderFeature
    {
        [Slot(RenderSlotAccess.Read)]
        public int Source = 0;

        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    [RenderFeature("test.Duplicate")]
    private sealed class DuplicateSlotFeature : RenderFeature
    {
        [Slot(RenderSlotAccess.Read)]
        public RenderSlot A = default;

        [Slot(RenderSlotAccess.Read, Name = "A")]
        public RenderSlot B { get; private set; }

        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    [RenderFeature("test.Range", Default = RenderGap.Overlay, Allowed = RenderGaps.AfterOpaque)]
    private sealed class OutOfRangeFeature : RenderFeature
    {
        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    private struct BloomSettings
    {
        [Setting(Min = 0.0f, Max = 10.0f, DisplayName = "Bloom Intensity")]
        public float Intensity;
        public int Iterations;
        public bool HighQuality;
        [Setting(Name = "Tint")]
        public Color Color;
        public Vector2 Offset;
        public Vector3 Direction;

        public BloomSettings()
        {
            Intensity = 1.5f;
            Iterations = 4;
            HighQuality = true;
            Color = new Color(1.0f, 0.5f, 0.25f, 1.0f);
            Offset = new Vector2(0.25f, 0.75f);
            Direction = new Vector3(1.0f, 2.0f, 3.0f);
        }
    }

#pragma warning disable CS0649
    private struct BadSettings
    {
        public double Value;
    }

    private struct DuplicateSettings
    {
        public float A;
        [Setting(Name = "A")]
        public float B;
    }
#pragma warning restore CS0649

    [RenderFeature("test.Bloom")]
    private sealed class BloomFeature : RenderFeature<BloomSettings>
    {
        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    [RenderFeature("test.BadSettings")]
    private sealed class BadSettingsFeature : RenderFeature<BadSettings>
    {
        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    [RenderFeature("xg.Reserved")]
    private sealed class ReservedFeature : RenderFeature
    {
        protected internal override void Setup(RenderFeatureBuilder builder) { }
    }

    // Lights saved before they had a size stay as they were; new ones, and overrides of only some fields, keep the default size.
    private static void TestLightSizes()
    {
        Check(Unsafe.SizeOf<LightData>() == 96 && LightData.Default.SourceAngle == 0.5f && LightData.Default.SourceRadius == 0.05f, "new lights have a size");
        LightData sun = LightData.Default;
        (sun.Type, sun.SourceAngle, sun.SourceRadius) = (LightType.Directional, 3.0f, 0.2f);
        JsonObject saved = ReloadState.CaptureFields(sun);
        object read = LightData.Default;
        Check(ReloadState.ApplyFields(read, saved).Count == 0 && ((LightData)read).SourceAngle == 3.0f && ((LightData)read).SourceRadius == 0.2f, "sizes are saved");
        foreach (string name in new[] { "SourceAngle", "SourceRadius", "ShadowProjection" })
            saved.Remove(name);
        read = LightData.Default;
        Check(ReloadState.ApplyFields(read, saved).Count == 0 && ((LightData)read).Type == LightType.Directional && ((LightData)read).SourceAngle == 0.0f
            && ((LightData)read).SourceRadius == 0.0f, "a light saved without a size has none");
        foreach (string name in new[] { "ShadowDistance", "ShadowStrength", "ShadowCascades", "ShadowCascadeSplits", "ShadowBias", "ShadowNormalBias" })
            Check(saved.Remove(name), $"{name} is saved");
        read = LightData.Default;
        ReloadState.ApplyFields(read, saved);
        Check(((LightData)read).SourceAngle == 0.0f && ((LightData)read).SourceRadius == 0.0f && ((LightData)read).ShadowDistance == 50.0f && ((LightData)read).ShadowCascades == 4,
            "one from before the sun's shadow settings has none either, and gets their defaults");
        saved.Remove("Range");
        read = LightData.Default;
        ReloadState.ApplyFields(read, saved);
        Check(((LightData)read).SourceAngle == 0.5f && ((LightData)read).SourceRadius == 0.05f, "changing only some fields keeps the size");
    }

    private static void TestSunCascadeSettings()
    {
        LightData data = LightData.Default;
        Vector3 balanced = SunShadows.Splits(4);
        Check(data.ShadowCascades == 4 && data.ShadowCascadeSplits == balanced, "a new light has four balanced cascades");
        Check(MathF.Abs(balanced.x * 50.0f - 6.4864f) < 1e-3f && MathF.Abs(balanced.y * 50.0f - 13.6180f) < 1e-3f && MathF.Abs(balanced.z * 50.0f - 24.0369f) < 1e-3f,
            "the balanced splits are the ones the renderer uses");
        Check(SunShadows.Splits(4, SunShadows.Even) == new Vector3(0.25f, 0.5f, 0.75f), "even splits");
        Check(SunShadows.Splits(2).y == 1.0f && SunShadows.Splits(1) == new Vector3(1.0f, 1.0f, 1.0f), "splits after the last cascade are 1");
        Check(SunShadows.Splits(4, default(Vector3)) == balanced, "splits of 0 are the balanced ones");
        bool rising = true;
        float[] odd = [0.001f, 0.3f, 0.99f, 5.0f, -1.0f, float.NaN];
        for (int count = 1; count <= SunShadows.MaxCascades; count++)
            foreach (float x in odd)
                foreach (float y in odd)
                    foreach (float z in odd)
                    {
                        Vector3 kept = SunShadows.Splits(count, new Vector3(x, y, z));
                        float[] ends = [0.0f, kept.x, kept.y, kept.z, 1.0f];
                        for (int i = 1; i < count; i++)
                            rising &= ends[i] - ends[i - 1] >= SunShadows.MinCascadeStep - 1e-5f && 1.0f - ends[i] >= SunShadows.MinCascadeStep - 1e-5f;
                    }
        Check(rising, "used splits always rise");
        System.Reflection.FieldInfo field = typeof(LightData).GetField(nameof(LightData.ShadowCascades))!;
        Check(Attribute.IsDefined(field, typeof(ShadowCascadesAttribute)) && !Attribute.IsDefined(field, typeof(RangeAttribute)), "the Inspector draws the number of cascades as buttons");
    }

    // A scene from before moods held the environment: two lights, an Environment actor and three Reverb Zones.
    private static void TestSceneUpgrade()
    {
        const string scene = """
            {
              "version": 1,
              "meta": { "guid": "5c0e0cb82d9d4f0f9a68461829bddb19", "names": {} },
              "groups": [],
              "actors": [
                { "id": "a1", "name": "Sun", "parent": null, "components": [ { "id": "c1", "type": "xg.Light, xgSharedKit.Managed", "fields": {},
                  "data": [ { "Type": { "type": "xg.LightType", "value": "Directional" }, "Flags": { "type": "xg.LightFlags", "value": "CastShadows" }, "Intensity": { "type": "System.Single", "value": 1.2500 } } ] } ] },
                { "id": "a2", "name": "Lamp", "parent": null, "components": [ { "id": "c2", "type": "xg.Light, xgSharedKit.Managed", "fields": {},
                  "data": [ { "Type": { "type": "xg.LightType", "value": "Point" }, "Flags": { "type": "xg.LightFlags", "value": "CastShadows" } } ] } ] },
                { "id": "sky-actor", "name": "Environment", "parent": null, "components": [ { "id": "c3", "type": "xg.SceneEnvironment, xgSharedKit.Managed", "fields": {},
                  "data": [ { "Flags": { "type": "xg.EnvironmentFlags", "value": "Fog, SunShadows" }, "Exposure": { "type": "System.Single", "value": 1.5 },
                    "SkyColor": { "type": "xg.math.Color", "value": { "r": 0.1, "g": 0.2, "b": 0.3, "a": 1 } }, "ShadowDistance": { "type": "System.Single", "value": 36 },
                    "ShadowCascades": { "type": "System.UInt32", "value": 2 }, "ShadowResolution": { "type": "System.UInt32", "value": 4096 }, "Tonemap": { "type": "xg.TonemapCurve", "value": "ACES" } } ] } ] },
                { "id": "a4", "name": "Hall", "parent": null, "components": [ { "id": "c4", "type": "xg.ReverbZone, xgSharedKit.Managed", "fields": {},
                  "data": [ { "Shape": { "type": "xg.ReverbZoneShape", "value": "Sphere" }, "Wet": { "type": "System.Single", "value": 0.5 }, "Decay": { "type": "System.Single", "value": 3 }, "Priority": { "type": "System.Int32", "value": 2 } } ] } ] },
                { "id": "a5", "name": "Porch", "parent": null, "components": [ { "id": "c5", "type": "xg.ReverbZone, xgSharedKit.Managed", "fields": {},
                  "data": [ { "Wet": { "type": "System.Single", "value": 0.5 }, "Decay": { "type": "System.Single", "value": 3 } } ] } ] },
                { "id": "a6", "name": "Closet", "parent": null, "components": [ { "id": "c6", "type": "xg.ReverbZone, xgSharedKit.Managed", "fields": {}, "data": [ {} ] } ] }
              ]
            }
            """;
        static System.Text.Json.Nodes.JsonArray Actors(string text) => System.Text.Json.Nodes.JsonNode.Parse(text)!["actors"]!.AsArray();
        static System.Text.Json.Nodes.JsonNode Data(string text, string id) => Actors(text).Single(a => a!["id"]!.GetValue<string>() == id)!["components"]![0]!["data"]![0]!;

        Check(SceneUpgrade.IsOld(scene) && !SceneUpgrade.IsOld(scene.Replace("xg.SceneEnvironment", "xg.MoodZone").Replace("xg.ReverbZone", "xg.MoodZone")), "old scenes are found");
        SceneUpgrade upgrade = new(_ => null, path => path == "Assets/Moods/Yard.xpp");
        string made = upgrade.Convert("Assets/Scenes/Yard.xcs", scene, "Assets")!;
        Check(!SceneUpgrade.IsOld(made) && upgrade.Convert("Assets/Scenes/Yard.xcs", made, "Assets") is null, "a converted scene has nothing left to convert");
        Check(upgrade.Notes.Count == 0 && upgrade.ShadowResolution == 4096, "the largest Shadow Resolution is reported");
        Check(string.Join(",", upgrade.Moods.Select(m => Path.GetFileName(m.Path)).OrderBy(n => n, StringComparer.Ordinal)) == "Closet.xpp,Hall.xpp,Yard 2.xpp", "a mood for the scene and each echo, never over a file");

        MoodAsset look = MoodAsset.Parse(upgrade.Moods.Single(m => m.Path.Contains("Yard")).Mood.ToJSON());
        MoodFeature environment = look.Find(Moods.EnvironmentSection)!;
        Check(environment.Overrides.Count == 8 && environment.Find("Exposure")!.Value[0] == 1.5f && environment.Find("Fog")!.Value[0] == 1.0f && environment.Find("SkyColor")!.Value[2] == 0.3f
            && environment.Find("AmbientIntensity")!.Value[0] == 0.25f && environment.Find("FogStart")!.Value[0] == 10.0f, "the mood has every environment value, the old defaults where none was saved");
        Check(look.Find(Moods.OutputSection)!.Find("Tonemap")!.Value[0] == (float)TonemapCurve.ACES && !look.Audio, "and a tonemap other than Neutral");
        Check(System.Text.Json.Nodes.JsonNode.Parse(made)!["settings"]!["mood"]!.GetValue<string>() == look.Meta!["guid"]!.GetValue<string>(), "the scene uses it");
        Check(SceneAsset.Parse(made).Settings.Mood == look.Meta!["guid"]!.GetValue<string>() && SceneAsset.Parse(made).Actors.Count == 5, "the empty Environment actor is gone and the scene still reads");

        LightData sun = LightData.Default;
        object read = sun;
        Check(ReloadState.ApplyFields(read, Data(made, "a1").AsObject()).Count == 0, "the sun's fields fit the light");
        sun = (LightData)read;
        Check(sun.ShadowDistance == 36.0f && sun.ShadowCascades == 2 && sun.ShadowStrength == 1.0f && Data(made, "a2")["ShadowDistance"] is null, "the directional light has the shadow, a lamp doesn't");
        Check(made.Contains("1.2500"), "numbers keep their text");

        MoodZoneData Zone(string id)
        {
            object zone = MoodZoneData.Default;
            Check(ReloadState.ApplyFields(zone, Data(made, id).AsObject()).Count == 0, "the zone's fields fit");
            return (MoodZoneData)zone;
        }
        MoodZoneData hall = Zone("a4");
        MoodAsset echo = upgrade.Moods.Single(m => m.Path.Contains("Hall")).Mood;
        Check(hall.Shape == MoodZoneShape.Sphere && hall.Priority == 2 && hall.Weight == 1.0f && hall.Mood.ToString() == echo.Meta!["guid"]!.GetValue<string>(), "a zone keeps its place and names its mood");
        Check(echo.Audio && echo.Wet == 0.5f && echo.Decay == 3.0f && echo.OverrideCount == 0, "whose echo is the old one");
        Check(Zone("a5").Mood.ToString() == hall.Mood.ToString() && Zone("a5").Shape == MoodZoneShape.Box, "zones that sound the same share a mood");
        MoodZoneData closet = Zone("a6");
        Check(closet.BlendDistance == 2.0f && closet.Size == new Vector3(10.0f, 5.0f, 10.0f), "unsaved fields take the old defaults");

        MoodAsset had = new() { Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = "27d1157c83f54e6798ac3c7d1289ccfc" } };
        had.Set("sample.Vignette", "Intensity", 0.3f);
        had.Set(Moods.EnvironmentSection, "Exposure", 4.0f);
        string dark = scene.Replace("\"groups\": []", "\"settings\": { \"mood\": \"27d1157c83f54e6798ac3c7d1289ccfc\", \"priority\": 3 }").Replace("Fog, SunShadows", "None")
            .Replace("\"parent\": null, \"components\": [ { \"id\": \"c1\"", "\"parent\": \"sky-actor\", \"components\": [ { \"id\": \"c1\"");
        upgrade = new SceneUpgrade(_ => had, _ => false);
        made = upgrade.Convert("Assets/Kits/x/Scenes/Yard.xcs", dark, "Assets/Kits/x")!;
        look = upgrade.Moods.Single(m => m.Path == "Assets/Kits/x/Moods/Yard.xpp").Mood;
        Check(look.Find(Moods.EnvironmentSection)!.Find("Exposure")!.Value[0] == 4.0f && look.Find("sample.Vignette") is not null && had.OverrideCount == 2, "a scene that had a mood gets a copy with the rest added");
        Check(SceneAsset.Parse(made).Settings.Priority == 3 && look.Find(Moods.EnvironmentSection)!.Find("Fog")!.Value[0] == 0.0f, "and keeps its other settings");
        Check(Data(made, "a1")["Flags"]!["value"]!.GetValue<string>() == "None" && upgrade.ShadowResolution == 0, "without Sun Shadows the light casts none");
        Check(Actors(made).Any(a => a!["id"]!.GetValue<string>() == "sky-actor"), "an actor with children stays");

        upgrade = new SceneUpgrade(_ => null, _ => false);
        string off = upgrade.Convert("Assets/Yard.xcs", scene.Replace("\"name\": \"Environment\",", "\"name\": \"Environment\", \"active\": false,"), "Assets")!;
        Check(!off.Contains("\"settings\"") && upgrade.Notes.Count == 1, "an environment that was off leaves no mood, and is reported");
        upgrade = new SceneUpgrade(_ => null, _ => false);
        string prefab = upgrade.Convert("Assets/Yard.xcf", scene, "Assets")!;
        Check(prefab.Contains("xg.SceneEnvironment") && prefab.Contains("xg.MoodZone") && upgrade.Notes.Count == 1, "in a prefab only the zones are converted");
    }

    private static void TestRenderFeatureSettings()
    {
        RenderFeatureDescriptor bloom = RenderFeatures.Describe(typeof(BloomFeature));
        Check(bloom.Settings.Select(s => s.Name).SequenceEqual(["Intensity", "Iterations", "HighQuality", "Tint", "Offset", "Direction"]),
            "settings follow the struct's field order, with Name overrides");
        Check(bloom.Settings.Select(s => s.Offset).SequenceEqual([0u, 4u, 8u, 12u, 28u, 36u]) && bloom.SettingsLayout!.Size == 48,
            "settings are packed at 4-byte offsets (Vector3 takes 12 bytes)");
        Check(bloom.Settings[0] == new RenderFeatureSettingInfo("Intensity", "Bloom Intensity", RenderSettingType.Float, 0, 0.0f, 10.0f)
            && bloom.Settings[2].Type == RenderSettingType.Bool && bloom.Settings[3].Type == RenderSettingType.Color && bloom.Settings[3].Size == 16
            && bloom.Settings[5].Type == RenderSettingType.Float3, "types, ranges and display names");
        Check(RenderFeatures.Describe(typeof(PlainFeature)).Settings.Count == 0, "a feature without settings has none");

        RenderSettingsLayout layout = bloom.SettingsLayout!;
        byte[] block = new byte[layout.Size];
        layout.Encode(layout.CreateDefaults(), block);
        Check(BitConverter.ToSingle(block, 0) == 1.5f && BitConverter.ToInt32(block, 4) == 4 && BitConverter.ToInt32(block, 8) == 1
            && BitConverter.ToSingle(block, 16) == 0.5f && BitConverter.ToSingle(block, 32) == 0.75f && BitConverter.ToSingle(block, 44) == 3.0f,
            "the defaults come from the parameterless constructor, bools as 4 bytes");
        BitConverter.GetBytes(7.0f).CopyTo(block, 0);
        BitConverter.GetBytes(0).CopyTo(block, 8);
        BloomSettings decoded = (BloomSettings)layout.Decode(block);
        Check(decoded.Intensity == 7.0f && !decoded.HighQuality && decoded.Iterations == 4 && decoded.Color.g == 0.5f && decoded.Direction.y == 2.0f,
            "a block decodes back into the struct");

        BloomFeature feature = new();
        Check(feature.Settings.Intensity == 1.5f, "an instance starts with the defaults");
        feature.Settings = decoded;
        Check(feature.Settings.Intensity == 7.0f && feature.Handle == 0, "a feature that isn't added keeps its settings locally");
        byte[] encoded = new byte[layout.Size];
        feature.EncodeSettings(encoded);
        Check(encoded.AsSpan().SequenceEqual(block), "the local settings encode into the block Add passes");

        static bool Rejects(Type type)
        {
            try
            {
                RenderFeatures.Describe(type);
                return false;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }
        Check(Rejects(typeof(BadSettingsFeature)), "a settings field of an unsupported type is rejected");
        Check(Rejects(typeof(ReservedFeature)), "ids starting with xg. are the engine's");
        bool duplicate = false;
        try
        {
            RenderSettingsLayout.Of(typeof(DuplicateSettings));
        }
        catch (ArgumentException)
        {
            duplicate = true;
        }
        Check(duplicate, "two settings can't share a name");
    }

    private static void TestRenderFeatureDescriptor()
    {
        RenderFeatureDescriptor blur = RenderFeatures.Describe(typeof(BlurFeature));
        Check(blur.Id == "test.Blur" && blur.DisplayName == "Blur" && blur.Default == RenderGap.BeforePost
            && blur.Allowed == (RenderGaps.BeforePost | RenderGaps.AfterPost) && blur.Views == RenderViewKinds.Game, "a feature type reads its [RenderFeature]");
        Check(blur.Slots.Select(s => s.Name).SequenceEqual(["Source", "Destination", "Depth"]), "slots follow declaration order, fields first, then properties, with Name overrides");
        Check(blur.Slots[0] == new RenderFeatureSlotInfo("Source", RenderSlotAccess.Read, RenderFormatClass.Color, "game.WaterMask", false)
            && blur.Slots[1] == new RenderFeatureSlotInfo("Destination", RenderSlotAccess.Write, RenderFormatClass.Any, "new:game.WaterMaskSoft", false)
            && blur.Slots[2] == new RenderFeatureSlotInfo("Depth", RenderSlotAccess.Read, RenderFormatClass.Depth, "xg.View.Depth", true), "slot access, format, default and optional");

        PlainFeature plain = new();
        RenderFeatureDescriptor plainType = RenderFeatures.Describe(typeof(PlainFeature));
        Check(plainType.Slots.Count == 0 && plainType.DisplayName == "test.NoSlots" && plainType.Default == RenderGap.AfterOpaque
            && plainType.Allowed == RenderGaps.None && plainType.Views == RenderViewKinds.All && !plain.Enabled, "defaults: no slots, the id as the name, AfterOpaque, any gap, every view");

        BlurFeature instance = new();
        Check(!instance.Source.IsValid && !instance.Output.IsValid, "slots start unassigned");
        MethodInfo assign = typeof(RenderFeatureDescriptor).GetMethod("AssignSlots", BindingFlags.Instance | BindingFlags.NonPublic)!;
        assign.Invoke(blur, [instance]);
        Check(instance.Source.IsValid && instance.Source.Index == 0 && instance.Output.Index == 1 && instance.Depth.Index == 2, "the registry assigns slot fields and properties by index");

        static bool Rejects(Type type)
        {
            try
            {
                RenderFeatures.Describe(type);
                return false;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }
        Check(Rejects(typeof(NoAttributeFeature)), "a class without [RenderFeature] is rejected");
        Check(Rejects(typeof(ReadonlySlotFeature)) && Rejects(typeof(WrongTypeFeature)), "[Slot] needs a writable RenderSlot member");
        Check(Rejects(typeof(DuplicateSlotFeature)), "two slots can't share a name");
        Check(Rejects(typeof(OutOfRangeFeature)), "the allowed gaps must include the default gap");
        Check(Rejects(typeof(RenderFeature)), "an abstract class is rejected");
    }

    private static void TestJSONNumber()
    {
        string text = ReloadState.CaptureFields(new NumberFields()).ToJsonString();
        NumberFields read = new() { F = 1, D = 1, Plain = 1, V = default };
        List<string> skipped = ReloadState.ApplyFields(read, System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject());
        Check(skipped.Count == 0 && float.IsNaN(read.F) && double.IsNegativeInfinity(read.D) && read.Plain == 0.1f
            && float.IsPositiveInfinity(read.V.x) && read.V.y == 1.5f && float.IsNaN(read.V.z), "non-finite fields survive a capture");
        Check(ReloadState.CaptureFields(read).ToJsonString() == text, "non-finite capture is stable");
        foreach (string bad in new[] { "5", "\"text\"", "[1]", "null", "{}", "{\"type\":7,\"value\":1}", "{\"type\":\"System.Single\",\"value\":\"x\"}", "{\"type\":\"System.Single\",\"value\":{}}" })
        {
            NumberFields target = new() { F = 3 };
            List<string> reported = ReloadState.ApplyFields(target, System.Text.Json.Nodes.JsonNode.Parse($"{{\"F\":{bad},\"Plain\":{{\"type\":\"System.Single\",\"value\":2}}}}")!.AsObject());
            Check(reported.Count == 1 && target.F == 3 && target.Plain == 2, "malformed field skipped, the others apply: " + bad);
        }
        NumberFields shaped = new();
        Check(ReloadState.ApplyFields(shaped, System.Text.Json.Nodes.JsonNode.Parse("{\"V\":{\"type\":\"xg.math.Vector3\",\"value\":\"1,2,3\"}}")!.AsObject()).Count == 1, "malformed struct value reported");
        foreach (string bad in new[] { "{\"version\":\"x\"}", "{\"version\":1.5}", "{\"actors\":[{\"transform\":{\"position\":[\"x\",0,0]}}]}", "{\"actors\":[{\"transform\":{\"scale\":[{},0,0]}}]}", "{\"a\":1,\"a\":2}" })
        {
            bool refused = false;
            try
            {
                SceneAsset.Parse(bad);
            }
            catch (Exception e) when (e is System.IO.InvalidDataException or System.Text.Json.JsonException)
            {
                refused = true;
            }
            Check(refused, "malformed scene refused: " + bad);
        }
        SceneAsset scene = new() { Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new System.Text.Json.Nodes.JsonArray() } };
        scene.Actors.Add(new SceneActorAsset { Id = SceneAsset.NewActorId(), Name = "Bad", HasTransform = true, Position = new[] { float.NaN, 2.0f, float.NegativeInfinity } });
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"xgverify.{Environment.ProcessId}.xcs");
        try
        {
            scene.Write(path);
            float[] position = SceneAsset.Read(path).Actors[0].Position;
            Check(float.IsNaN(position[0]) && position[1] == 2.0f && float.IsNegativeInfinity(position[2]), "non-finite transform survives a save");
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    private static void TestSceneData()
    {
        SceneAsset scene = new() { Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray() } };
        SceneActorAsset root = new() { Id = SceneAsset.NewActorId(), Name = "Gun", HasTransform = true, Position = new[] { 1.0f, 2.0f, 3.0f }, Locked = true, Icon = "Camera" };
        SceneActorAsset child = new() { Id = SceneAsset.NewActorId(), Name = "Light", Parent = root.Id, Hidden = true };
        child.Extra["future"] = 1;
        root.Components.Add(new SceneComponentAsset { Id = SceneAsset.NewComponentId(), Type = "Game.Recoil, Game",
            Fields = new JsonObject { ["Kick"] = new JsonObject { ["type"] = "System.Single", ["value"] = 0.5 } } });
        SceneComponentAsset data = new() { Id = SceneAsset.NewComponentId(), Type = "Game.Spin, Game" };
        data.Data.Add(new JsonObject { ["Speed"] = new JsonObject { ["type"] = "System.Single", ["value"] = 2.0 } });
        child.Components.Add(data);
        root.Compositions.Add(new SceneCompositionAsset { Node = AssetMeta.NewGuid(), Name = "Slide" });
        SceneGroupAsset group = new() { Id = AssetMeta.NewGuid(), Name = "Props" };
        scene.Groups.Add(group);
        root.Group = group.Id;
        scene.Actors.Add(child);
        scene.Actors.Add(root);

        SceneData built = SceneData.FromAsset(scene);
        Check(built.Actors.Count == 2 && built.Actors[0]["name"]!.GetValue<string>() == "Gun" && built.Actors[1]["parent"]!.GetValue<int>() == 0
            && built.Actors[0]["parent"]!.GetValue<int>() == -1, "actors are parents first with parent indices");
        Check(built.Actors[0]["transform"]?["position"]?[2]?.GetValue<float>() == 3.0f && built.Actors[1]["transform"] is null, "transforms are kept, optional");
        Check(built.ComponentCount == 2 && built.SkippedOverrides == 1, "components counted, composition overrides counted as skipped");
        Check(built.Actors[1]["components"]![0]!["data"]![0]!["Speed"] is not null && built.Actors[0]["components"]![0]!["fields"]!["Kick"] is not null,
            "fields and data elements are kept");
        string json = built.ToJSON();
        Check(!json.Contains("\"id\"") && !json.Contains("\"group") && !json.Contains("\"editor\"") && !json.Contains("future") && !json.Contains("Camera")
            && !json.Contains("compositions"), "editor-only data is stripped");

        List<ChunkData> chunks = SceneDataAssets.Pack(built);
        Check(chunks.Count == 2 && chunks[0].Type == SceneDataAssets.HeaderChunk && BitConverter.ToInt32(chunks[0].Data, 0) == SceneDataAssets.LayoutVersion
            && BitConverter.ToInt32(chunks[0].Data, 4) == 2 && BitConverter.ToInt32(chunks[0].Data, 12) == 1, "SCHD holds the layout, counts and skipped overrides");
        Check(Encoding.UTF8.GetString(chunks[1].Data) == json, "SCAC holds the actors JSON");

        string plain = scene.ToJSON();
        Check(!plain.Contains("\"settings\""), "a scene with default settings writes no settings");
        scene.Settings = new SceneSettingsAsset { Pipeline = AssetMeta.NewGuid(), Mood = AssetMeta.NewGuid(), Behavior = SceneBehavior.RetainCurrent, Priority = 3, BlendDuration = 2.5f };
        scene.Settings.Extra["future"] = 7;
        SceneAsset reread = SceneAsset.Parse(scene.ToJSON());
        Check(reread.SameAs(scene) && reread.Extra.Count == 0 && reread.Settings.Mood == scene.Settings.Mood && reread.Settings.Behavior == SceneBehavior.RetainCurrent
            && reread.Settings.Priority == 3 && reread.Settings.BlendDuration == 2.5f && reread.Settings.Extra["future"]!.GetValue<int>() == 7, "scene settings round-trip with unknown keys");
        SceneAsset copied = scene.Clone();
        copied.Settings.Mood = string.Empty;
        Check(scene.Settings.Mood.Length == 32 && !copied.SameAs(scene), "a clone has its own settings");
        Check(scene.ReferencedGuids().Contains(scene.Settings.Mood) && scene.ReferencedGuids().Contains(scene.Settings.Pipeline), "settings count as references");
        List<ChunkData> withSettings = SceneDataAssets.Pack(SceneData.FromAsset(scene));
        SceneRenderSettings runtime = System.Runtime.InteropServices.MemoryMarshal.Read<SceneRenderSettings>(withSettings[2].Data);
        Check(withSettings.Count == 3 && withSettings[2].Type == SceneDataAssets.SettingsChunk && withSettings[2].Data.Length == 48
            && ResourceID.TryParse(scene.Settings.Mood, out ResourceID moodId) && runtime.Mood.Equals(moodId.File)
            && runtime.Behavior == SceneBehavior.RetainCurrent && runtime.Priority == 3 && runtime.BlendDuration == 2.5f, "SCST holds the settings of a built scene");
        scene.Settings = new SceneSettingsAsset { Priority = 2 };
        Check(SceneDataAssets.Pack(SceneData.FromAsset(scene)).Count == 2, "no SCST without a pipeline or a mood");
        scene.Settings = new SceneSettingsAsset();
        Check(scene.ToJSON() == plain, "default settings leave the file as it was");

        PipelineAsset tiers = new();
        tiers.SetCodeSetting(PipelineAsset.OutputTransformKey, PipelineAsset.TonemapSetting, new[] { 1.0f });
        tiers.SetCodeSetting(PipelineAsset.OutputTransformKey, PipelineAsset.TonemapSetting, new[] { 2.0f }, RenderQualityTier.Low);
        PipelineAsset tiersRead = PipelineAsset.Parse(tiers.ToJSON());
        Check(tiersRead.CodeSetting(PipelineAsset.OutputTransformKey, PipelineAsset.TonemapSetting)![0] == 1.0f
            && tiersRead.CodeSetting(PipelineAsset.OutputTransformKey, PipelineAsset.TonemapSetting, RenderQualityTier.Low)![0] == 2.0f
            && tiersRead.CodeSetting(PipelineAsset.OutputTransformKey, PipelineAsset.TonemapSetting, RenderQualityTier.High) is null, "a code setting keeps its value per tier");
        Check(tiersRead.ResetCodeSetting(PipelineAsset.OutputTransformKey, PipelineAsset.TonemapSetting, RenderQualityTier.Low) && tiersRead.CodeTiers.Count == 0
            && tiersRead.CodeKeys.Count() == 1, "resetting the last tier value drops the tier");

        SceneActorAsset orphan = new() { Id = SceneAsset.NewActorId(), Name = "Orphan", Parent = AssetMeta.NewGuid() };
        scene.Actors.Add(orphan);
        bool threw = false;
        try
        {
            SceneData.FromAsset(scene);
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        Check(threw, "a scene that can't load fails the build");
    }

    private static void TestBuildProfile()
    {
        BuildProfile profile = BuildProfile.Create("Windows Release", BuildSystem.Windows);
        BuildProfile read = BuildProfile.Parse(profile.Name, profile.ToJSON());
        Check(read.ToJSON() == profile.ToJSON() && read.Guid.Length == 32 && read.System == BuildSystem.Windows && !read.Development && !read.Console, "a profile's file reads back");
        Check(profile.ToJSON().Contains("\r\n  \"system\": \"windows\"") && profile.ToJSON().EndsWith("}\r\n", StringComparison.Ordinal), "the file is pretty-printed");

        GameSettingsData project = new() { StartScene = new string('a', 32), WindowTitle = "Game", WindowWidth = 1600, RenderTier = "high", StartsAs = GameSettingsFile.StartsAsMaximised };
        GameSettingsData plain = profile.Apply(project);
        Check(plain == project with { Version = "0.1.0", BuildNumber = 1 }, "without own values the project's settings stay");
        profile.SetOwn(BuildProfile.WindowTitleKey, "Game (dev)");
        profile.SetOwn(BuildProfile.WindowWidthKey, 800);
        profile.SetOwn(BuildProfile.QualityTierKey, "low");
        profile.SetOwn(BuildProfile.StartsAsKey, GameSettingsFile.StartsAsFullscreen);
        profile.SetOwn(BuildProfile.StartSceneKey, new string('b', 32));
        GameSettingsData own = profile.Apply(project);
        Check(own.WindowTitle == "Game (dev)" && own.WindowWidth == 800 && own.WindowHeight == project.WindowHeight && own.RenderTier == "low" && own.StartsAs == "fullscreen" && own.StartScene[0] == 'b', "own values replace the project's");
        Check(profile.Owns(BuildProfile.WindowTitleKey) && !profile.Owns(BuildProfile.ResolutionKey), "a profile knows its own values");
        profile.SetOwn(BuildProfile.WindowTitleKey, string.Empty);
        Check(profile.Apply(project).WindowTitle == "Game", "an empty title is the project's");
        profile.ClearOwn(BuildProfile.WindowWidthKey);
        Check(profile.Apply(project).WindowWidth == 1600, "a value goes back to the project's");

        BuildProfile later = BuildProfile.Parse("Later", "{ \"guid\": \"1\", \"textures\": { \"downscale\": \"half\" }, \"buildNumber\": \"x\", \"defines\": 5, \"own\": { \"futureKey\": [1] } }");
        later.Version = "2.0.0";
        Check(later.ToJSON().Contains("\"downscale\": \"half\"") && later.ToJSON().Contains("futureKey"), "unknown keys are kept");
        Check(later.BuildNumber == 0 && later.Defines.Count == 0 && !later.Shortcut, "values of the wrong type count as missing");
        bool refused = false;
        try { BuildProfile.Parse("List", "[]"); }
        catch (InvalidDataException) { refused = true; }
        Check(refused, "a file that isn't an object is refused");

        Check(later.Downscale == TextureScale.Half && later.Compression == ProfileCompression.Automatic && later.TextureKey == "half" && later.Renderer == BuildProfile.AutomaticRenderer, "texture choices read from an older file");
        BuildProfile graphics = BuildProfile.Create("G", BuildSystem.Windows);
        Check(graphics is { RendererModule: "xgRendererDX12", SoftwareRendering: false, TextureKey: null }, "Windows games draw with DX12 and need a graphics card");
        graphics.Renderer = BuildProfile.VulkanRenderer;
        Check(graphics.RendererModule == "xgRendererVulkan", "a profile picks its renderer");
        graphics.Renderer = BuildProfile.DX12Renderer;
        graphics.System = BuildSystem.Linux;
        Check(graphics is { Renderer: BuildProfile.AutomaticRenderer, RendererModule: "xgRendererVulkan" }, "Linux has no DX12");
        graphics.System = BuildSystem.Windows;
        Check(graphics.Renderer == BuildProfile.DX12Renderer, "the choice is back with the system");
        Check(BuildProfile.Parse("Old", "{ \"system\": \"linux\" }").SoftwareRendering && !BuildProfile.Parse("Old", "{ \"system\": \"windows\" }").SoftwareRendering, "without a value Linux games draw without a graphics card");
        graphics.SoftwareRendering = true;
        Check(BuildProfile.Parse("G", graphics.ToJSON()).SoftwareRendering && graphics.ToJSON().Contains("\"withoutGPU\": \"installed\""), "drawing without a graphics card is stored");
        TextureSettings shared = new() { Type = TextureUsage.Normal }, fixedBC = shared with { Format = TextureCompression.BC };
        Check(graphics.Apply(shared) is { Format: TextureCompression.BC, Scale: TextureScale.None, Type: TextureUsage.Normal }, "a plain profile makes what the editor makes");
        graphics.Compression = ProfileCompression.Uncompressed;
        graphics.Downscale = TextureScale.Quarter;
        Check(graphics.TextureKey == "uncompressed-quarter" && graphics.Apply(shared) is { Format: TextureCompression.Uncompressed, Scale: TextureScale.Quarter, Type: TextureUsage.Normal } && graphics.Apply(fixedBC) == fixedBC, "a texture's own settings win over the profile's");

        BuildProfile release = BuildProfile.Create("A", BuildSystem.Linux), dev = BuildProfile.Create("B", BuildSystem.Linux, true);
        Check(release.ScriptKey == "release" && release.ScriptDefines.Count == 0 && dev.ScriptKey == "development" && dev.ScriptDefines.SequenceEqual(new[] { "DEVELOPMENT" }) && dev.Console, "the two kinds of build");
        release.Defines = new[] { "B", "A" };
        BuildProfile same = release.Copy("Same");
        same.Defines = new[] { "A", "B" };
        Check(release.ScriptKey == same.ScriptKey && release.ScriptKey.StartsWith("release-", StringComparison.Ordinal) && same.Guid != release.Guid, "profiles with the same defines share compiled scripts");
        same.ExcludedKits = new[] { "xg.Kit" };
        Check(release.ScriptKey != same.ScriptKey, "kits change the compiled scripts");
        Check(release.DefineProblem("CHEATS") is null && release.DefineProblem("A") is not null && release.DefineProblem("1A") is not null && release.DefineProblem("A;B") is not null && release.DefineProblem("XGE_EDITOR") is not null, "defines are checked");
        Check(BuildProfile.Default(BuildSystem.Linux).Guid == BuildProfile.Default(BuildSystem.Linux).Guid && BuildProfile.Default(BuildSystem.Linux).Guid != BuildProfile.Default(BuildSystem.Windows).Guid, "the first profile's guid never changes");

        Check(KitProjects.ExcludedValue(new[] { "xg.Sample Kit", "B" }) == ";xg.sample_kit;b;" && KitProjects.ExcludedValue(Array.Empty<string>()).Length == 0, "the excluded kits as a property");
        Check(KitProjects.IncludedCondition("xg.Sample Kit") == "!$(XgeExcludedKits.Contains(';xg.sample_kit;'))", "a kit's condition matches the property");

        GameSettingsData settings = new() { WindowTitle = "Game", StartsAs = GameSettingsFile.StartsAsFullscreen, Version = "1.2.3", BuildNumber = 7 };
        Check(GameSettingsFile.Parse(GameSettingsFile.ToBytes(settings)) == settings, "the player's settings read back");
        byte[] old = GameSettingsFile.ToBytes(new GameSettingsData { WindowTitle = "Game" });
        Check(ChunkFile.Parse(old).Chunks.All(c => c.Type != GameSettingsFile.PlayerChunk) && GameSettingsFile.Parse(old).StartsAs == GameSettingsFile.StartsAsWindow, "a file without them starts in a window");
    }

    private static void TestBuildProfileStore()
    {
        string root = Path.Combine(Path.GetTempPath(), "xgVerify-profiles-" + Guid.NewGuid().ToString("N"));
        BuildProfileStore Open() => new(root, BuildSystem.Windows, Path.Combine(root, "Games", "Circus"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "UserSettings"));
            File.WriteAllText(Path.Combine(root, "UserSettings", "BuildGame.json"), "{ \"folder\": \"D:/Old\" }");
            BuildProfileStore store = Open();
            BuildProfileStore.Entry first = store.Active;
            Check(store.Entries.Count == 1 && first.Profile.Name == "Windows Release" && !first.IsSaved && !first.HasChanges && !Directory.Exists(store.Folder), "a project without profiles has one, and no file");
            Check(store.FolderOf(first) == "D:/Old", "the Build Game window's folder is taken over");
            first.Profile.Version = "0.2.0";
            store.Refresh();
            Check(store.Active.HasChanges && store.Active.Profile.Version == "0.2.0", "edits outlive a refresh");

            BuildProfileStore.Entry dev = store.Add(BuildProfile.Create("Windows Development", BuildSystem.Windows, true));
            Check(File.Exists(store.PathOf("Windows Release")) && File.Exists(store.PathOf("Windows Development")) && store.Entries[0] == dev, "adding one saves the first too, sorted by name");
            Check(store.FolderOf(dev) == Path.Combine(root, "Games", "Circus Windows Development"), "a profile's default folder has its name");
            Check(store.Active == first && Open().Active.Profile.Guid == first.Profile.Guid, "adding one leaves the active one, whatever the names");
            store.SetActive(dev);
            store.SetFolder(dev, "D:/Dev");
            Check(Open().Active.Profile.Guid == dev.Profile.Guid && Open().FolderOf(Open().Active) == "D:/Dev", "the active profile and folders are remembered");

            Check(!store.IsChecked(dev) && !store.IsChecked(first), "nothing is checked at first");
            store.SetChecked(dev, true);
            store.SetChecked(first, true);
            store.SetChecked(first, false);
            Check(Open() is var again && again.IsChecked(again.Find("Windows Development")!) && !again.IsChecked(again.Find("Windows Release")!) && !dev.HasChanges, "checks are remembered per user, not in the profile");

            string guid = dev.Profile.Guid;
            store.Rename(dev, "Testing");
            Check(File.Exists(store.PathOf("Testing")) && !File.Exists(store.PathOf("Windows Development")) && Open().Find("testing")?.Profile.Guid == guid && store.FolderOf(dev) == "D:/Dev" && store.IsChecked(dev), "a rename keeps the guid, folder and check");
            Check(store.NameProblem("windows release") is not null && store.NameProblem("Testing", dev) is null && store.NameProblem("New") is null, "names are taken once");

            dev.Profile.Console = false;
            Check(dev.HasChanges && dev.Saved.Console, "a change waits for Save");
            store.Revert(dev);
            Check(!dev.HasChanges && dev.Profile.Console, "Revert drops it");
            dev.Profile.BuildNumber = 9;
            store.Save(dev);
            Check(!dev.HasChanges && Open().Find("Testing")!.Profile.BuildNumber == 9 && !store.Refresh(), "Save writes it, and that isn't news");

            dev.Profile.Version = "7.7.7";
            store.SaveChange(dev, p => p.Downscale = TextureScale.Half);
            Check(dev.HasChanges && Open().Find("Testing")!.Profile is { Downscale: TextureScale.Half, Version: not "7.7.7" } && dev.Profile is { Downscale: TextureScale.Half, Version: "7.7.7" }, "saving one change leaves the others unsaved");
            store.Revert(dev);

            File.WriteAllText(store.PathOf("Broken"), "{ nope");
            File.Copy(store.PathOf("Testing"), store.PathOf("Zopy"));
            Check(store.Refresh() && store.Errors.Count == 1 && store.Entries.Count == 3 && File.ReadAllText(store.PathOf("Broken")) == "{ nope", "a broken file is reported and left alone");
            Check(store.Entries.Select(e => e.Profile.Guid).Distinct().Count() == 3 && store.Find("Zopy")!.HasChanges, "a copied file gets a guid of its own");
            File.Delete(store.PathOf("Zopy"));
            store.Refresh();
            Check(store.Remove(store.Find("Testing")!) && !File.Exists(store.PathOf("Testing")) && store.Active.Profile.Name == "Windows Release" && !File.ReadAllText(store.UserPath).Contains(guid), "removing the active one falls back and forgets its check");
            Check(!store.Remove(store.Active), "the last one stays");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void TestBuildHistory()
    {
        string path = Path.Combine(Path.GetTempPath(), "xgVerify-history-" + Guid.NewGuid().ToString("N"), "a.json");
        try
        {
            Check(BuildHistory.Load(path).Count == 0, "no history yet");
            BuildRecord Built(int number)
            {
                BuildRecord record = new() { Profile = "Release", Version = "1.0", BuildNumber = number, Built = true, Time = DateTime.UtcNow, Seconds = 3.5 };
                record.Measure(new[] { new BuildFileInfo { File = "a.dll", Kind = BuildFileKind.Engine, Size = 10 }, new BuildFileInfo { File = "b.dll", Kind = BuildFileKind.Engine, Size = 30 },
                    new BuildFileInfo { File = "t.xdt", Kind = BuildFileKind.Textures, Size = 25, From = "Assets/t.png" } }, 2);
                return record;
            }
            BuildHistory.Add(path, Built(1));
            BuildRecord read = BuildHistory.Load(path)[0];
            Check(read.Size == 65 && read.Sizes[BuildFileKind.Engine] == 40 && read.LargestFiles.Select(f => f.File).SequenceEqual(new[] { "b.dll", "t.xdt" }) && read.LargestFiles[1].From == "Assets/t.png", "a build's sizes read back");
            BuildHistory.Add(path, new BuildRecord { Problem = "The scripts didn't compile" });
            Check(BuildHistory.Load(path) is [{ Built: false, Problem.Length: > 0 }, { LargestFiles.Count: 2 }], "a failed build keeps the last good one's files");
            for (int i = 2; i < 40; i++)
                BuildHistory.Add(path, Built(i));
            List<BuildRecord> all = BuildHistory.Load(path);
            Check(all.Count == BuildHistory.MostKept && all[0].BuildNumber == 39 && all[0].LargestFiles.Count == 2 && all[1].LargestFiles.Count == 0, "newest first, and only the newest lists files");
            File.WriteAllText(path, "broken");
            Check(BuildHistory.Load(path).Count == 0, "a damaged history counts as empty");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    private static void TestWindowsGameFile()
    {
        Check(WindowsGameFile.Numbers("1.2.3") == (1, 2, 3) && WindowsGameFile.Numbers("2.5-beta") == (2, 5, 0) && WindowsGameFile.Numbers("next") == (0, 0, 0), "version numbers");
        byte[] info = WindowsGameFile.VersionInfo("Circus", "1.2.3", 7, "Circus.exe");
        Check(BitConverter.ToUInt16(info, 0) == info.Length && BitConverter.ToUInt16(info, 2) == 52 && BitConverter.ToUInt32(info, 40) == 0xFEEF04BD, "a version resource's start");
        string path = Path.Combine(Path.GetTempPath(), "xgVerify-exe-" + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            File.WriteAllText(path, "not a program, but longer than the header of one would be, so that its offsets can be read");
            bool refused = false;
            try { WindowsGameFile.SetConsole(path, true); }
            catch (InvalidDataException) { refused = true; }
            Check(refused, "only Windows programs are changed");
            if (!OperatingSystem.IsWindows())
                return;
            File.Copy(Path.Combine(AppContext.BaseDirectory, "xgVerify.Managed.exe"), path, true);
            WindowsGameFile.SetVersion(path, "Zirkus \u00FC", "1.2.3-beta", 7);
            WindowsGameFile.SetConsole(path, false);
            Check(!WindowsGameFile.HasConsole(path), "no console");
            WindowsGameFile.SetConsole(path, true);
            Check(WindowsGameFile.HasConsole(path), "a console");
            System.Diagnostics.FileVersionInfo version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            Check(version.ProductName == "Zirkus \u00FC" && version.FileDescription == "Zirkus \u00FC" && version.ProductVersion == "1.2.3-beta (7)" && version.FileVersion == "1.2.3.7", "Windows reads the name and version");
            byte[] red = new byte[64 * 64 * 4];
            for (int i = 0; i < red.Length; i += 4)
                (red[i], red[i + 3]) = ((byte)255, (byte)255);
            WindowsGameFile.SetIcon(path, red, 64, 64);
            Check(WindowsGameFile.HasConsole(path) && System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductName == "Zirkus \u00FC", "an icon leaves the version and the console");
            Check(version.FileMajorPart == 1 && version.FileMinorPart == 2 && version.FileBuildPart == 3 && version.FilePrivatePart == 7, "Windows reads the numbers");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void TestGameIconImage()
    {
        Check(GameIconImage.SizesFor(1024, 1024).SequenceEqual(new[] { 16, 24, 32, 48, 64, 128, 256 }), "a large image gives every size");
        Check(GameIconImage.SizesFor(64, 20).SequenceEqual(new[] { 16, 24, 32, 48, 64 }) && GameIconImage.SizesFor(8, 8).SequenceEqual(new[] { 16 }), "no size is larger than the image, but there is always one");
        byte[] wide = new byte[8 * 4 * 4];
        for (int i = 0; i < wide.Length; i += 4)
            (wide[i], wide[i + 1], wide[i + 2], wide[i + 3]) = ((byte)200, (byte)100, (byte)50, (byte)255);
        byte[] square = GameIconImage.Square(wide, 8, 4, 4);
        int At(int x, int y) => (y * 4 + x) * 4;
        Check(square.Length == 64 && square[At(0, 0) + 3] == 0 && square[At(3, 3) + 3] == 0, "a wide image has empty rows above and below");
        Check(square[At(1, 1)] == 200 && square[At(1, 1) + 1] == 100 && square[At(1, 1) + 2] == 50 && square[At(2, 2) + 3] == 255, "and its colours in the middle");
        byte[] half = { 255, 0, 0, 255, 0, 255, 0, 0, 255, 0, 0, 255, 0, 255, 0, 0 };
        Check(GameIconImage.Square(half, 2, 2, 1).SequenceEqual(new byte[] { 255, 0, 0, 128 }), "transparent pixels don't tint the edge");
        Check(GameIconImage.Square(wide, 8, 4, 16)[(8 * 16 + 8) * 4] == 200, "a small image is enlarged");
        byte[] icon = GameIconImage.ToResource(square, 4);
        Check(icon.Length == 40 + 64 + 16 && BitConverter.ToInt32(icon, 8) == 8 && BitConverter.ToInt16(icon, 14) == 32, "an icon's header");
        int second = 40 + (1 * 4 + 1) * 4;
        Check(icon[second] == 50 && icon[second + 1] == 100 && icon[second + 2] == 200 && icon[second + 3] == 255 && icon[40 + 3] == 0, "its rows go from bottom to top, as BGRA");
        byte[] group = GameIconImage.ToGroup(new[] { 16, 256 }, new[] { 10, 20 });
        Check(group.Length == 34 && group[2] == 1 && group[4] == 2 && group[6] == 16 && group[20] == 0 && BitConverter.ToInt32(group, 28) == 20 && group[32] == 2, "a group lists the icons; 256 is written as 0");
    }

    private static void TestListSelection()
    {
        string[] order = { "a", "b", "c", "d" };
        ListSelection list = new();
        string Now() => string.Concat(order.Where(list.Contains)) + ":" + list.Primary;
        void Expect(string state, string what) => Check(Now() == state, $"{what} (is {Now()})");
        list.Keep(order, "b");
        Expect("b:b", "the fallback is selected");
        list.Click("d", false, false, order);
        Expect("d:d", "a click selects one");
        list.Click("a", true, false, order);
        Expect("ad:a", "Ctrl+click adds");
        list.Click("a", true, false, order);
        Expect("d:d", "Ctrl+click again removes, and another one becomes the primary");
        list.Click("d", true, false, order);
        Expect("d:d", "the last one stays");
        list.Click("b", false, true, order);
        Expect("bcd:b", "Shift+click selects a range upwards");
        list.Click("c", false, true, order);
        Expect("cd:c", "a second Shift+click starts from the same row");
        list.Set(new[] { "a", "c" });
        Expect("ac:c", "several at once");
        list.Keep(new[] { "a", "b" }, "b");
        Expect("a:a", "a row that is gone isn't selected");
        list.Keep(new[] { "b" }, "b");
        Expect("b:b", "with none left the fallback is");
        list.Click("c", false, true, order);
        Expect("bc:c", "a range starts at the fallback");
    }

    private static void TestGameFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), "xgVerify-game-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(root, "Game"), work = game + ".building", previous = game + ".previous";
        void Put(string folder, params string[] files)
        {
            foreach (string file in files)
            {
                string path = Path.Combine(folder, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Path.GetFileName(folder) + ":" + file);
            }
        }
        string settings = "data/" + GameSettingsFile.FileName;
        try
        {
            Put(work, "Game.exe", "old.dll", "gameconfig.json", settings, "data/old.xdt");
            GameFolder.WriteList(work);
            Check(GameFolder.Swap(work, game) is null && GameFolder.IsBuilt(game) && !Directory.Exists(work), "the first build moves in");
            Check(GameFolder.Others(game).Count == 0, "a new build has only its own files");

            Put(game, "saves/slot1.sav", "data/mod.xdt", "new.dll", "extra/file", GameFolder.LogName);
            Check(GameFolder.Others(game).SequenceEqual(new[] { "data/mod.xdt", "extra/file", "new.dll", "saves/slot1.sav" }), "added files, without player.log");
            Put(work, "Game.exe", "new.dll", "extra", "gameconfig.json", settings);
            GameFolder.WriteList(work);
            Check(GameFolder.KeepOthers(game, work).SequenceEqual(new[] { "extra/file", "new.dll" }), "the game's own files win");
            Check(GameFolder.Swap(work, game) is null && !Directory.Exists(previous), "the second build replaces the first");
            Check(File.ReadAllText(Path.Combine(game, "saves/slot1.sav")) == "Game:saves/slot1.sav" && File.Exists(Path.Combine(game, "data/mod.xdt")), "added files are kept");
            Check(File.ReadAllText(Path.Combine(game, "new.dll")).StartsWith("Game.building", StringComparison.Ordinal), "the new file is the build's");
            Check(!File.Exists(Path.Combine(game, "old.dll")) && !File.Exists(Path.Combine(game, "data/old.xdt")) && !File.Exists(Path.Combine(game, GameFolder.LogName)), "files of the last build are gone");
            Check(GameFolder.Others(game).SequenceEqual(new[] { "data/mod.xdt", "saves/slot1.sav" }), "kept files stay the user's");

            File.Delete(Path.Combine(game, GameFolder.ListName));
            Check(GameFolder.Others(game).Contains("saves/slot1.sav") && !GameFolder.Others(game).Any(f => f.StartsWith("data/", StringComparison.Ordinal)), "a game without a list");
            File.WriteAllText(Path.Combine(game, GameFolder.ListName), "{ broken");
            Check(GameFolder.Others(game).Contains("saves/slot1.sav"), "a damaged list keeps added files");

            Put(game, "xgCore.dll", "mine.dll");
            Put(work, "Game.exe", "bin/xgCore.dll", "gameconfig.json", settings);
            GameFolder.WriteList(work);
            Check(!GameFolder.KeepOthers(game, work).Contains("xgCore.dll") && !File.Exists(Path.Combine(work, "xgCore.dll")) && File.Exists(Path.Combine(work, "mine.dll")), "an old build's DLLs don't stay next to the program");
            GameFolder.WriteList(game);
            Put(game, "xgPlatform.dll");
            Put(work, "bin/xgPlatform.dll");
            Check(GameFolder.KeepOthers(game, work).SequenceEqual(new[] { "xgPlatform.dll" }), "an added DLL that would replace one in bin is left out");
            Directory.Delete(work, true);

            Directory.Move(game, previous);
            GameFolder.Recover(game);
            Check(GameFolder.IsBuilt(game) && !Directory.Exists(previous), "an interrupted swap is undone");

            Put(previous, "notes.txt");
            Put(work, "gameconfig.json", settings);
            bool refused = false;
            try { GameFolder.Swap(work, game); }
            catch (IOException) { refused = true; }
            Check(refused && File.Exists(Path.Combine(previous, "notes.txt")) && File.Exists(Path.Combine(game, "saves/slot1.sav")), "another folder in the way is left alone");
            Directory.Delete(previous, true);

            if (OperatingSystem.IsWindows())
            {
                bool inUse = false;
                using (File.Open(Path.Combine(game, "Game.exe"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try { GameFolder.Swap(work, game); }
                    catch (IOException e) { inUse = e.Message.Contains("in use", StringComparison.Ordinal); }
                }
                Check(inUse && File.Exists(Path.Combine(game, "saves/slot1.sav")) && !Directory.Exists(previous), "a running game keeps its folder");
            }
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Flags]
    private enum SampleFlags
    {
        None = 0,
        First = 1,
        Second = 2,
        Third = 4,
        Top = int.MinValue,
    }

    [Flags]
    private enum SampleSmallFlags : sbyte
    {
        Low = 1,
        High = sbyte.MinValue,
    }

    private enum SampleMode
    {
        Off,
        On,
        Auto,
    }

    private struct SampleInner
    {
        public SampleFlags Flags;
    }

    private sealed class SampleTarget
    {
        public SampleFlags Flags;
        public SampleSmallFlags Small;
        public SampleInner Inner;
        public SampleMode Mode;
        [ShowIf(nameof(Mode), SampleMode.On, SampleMode.Auto)] public float Shown = 1.0f;
    }

    private static void TestSerializedFlags()
    {
        SampleTarget a = new() { Flags = SampleFlags.First | SampleFlags.Second };
        SampleTarget b = new() { Flags = SampleFlags.Second | SampleFlags.Third | SampleFlags.Top };
        SampleTarget c = new() { Flags = SampleFlags.Second };
        SerializedProperty flags = new SerializedObject(a, new object[] { b, c }).FindProperty("Flags")!;
        Check(flags.FlagBits == (2ul, 0x80000007ul) && flags.HasMixedValue, "flags set in all and in some targets");

        flags.SetFlagBits(1, true);
        Check(a.Flags == (SampleFlags.First | SampleFlags.Second) && b.Flags == (SampleFlags.First | SampleFlags.Second | SampleFlags.Third | SampleFlags.Top)
            && c.Flags == (SampleFlags.First | SampleFlags.Second), "setting a flag keeps each target's others");
        flags.SetFlagBits(2, false);
        Check(a.Flags == SampleFlags.First && b.Flags == (SampleFlags.First | SampleFlags.Third | SampleFlags.Top) && c.Flags == SampleFlags.First,
            "clearing a flag keeps each target's others");
        flags.SetFlagBits(0x80000000, true);
        Check(a.Flags == (SampleFlags.First | SampleFlags.Top) && c.Flags == a.Flags, "the top bit of an int enum");
        flags.SetFlagBits(ulong.MaxValue, false);
        Check(a.Flags == 0 && b.Flags == 0 && c.Flags == 0 && !flags.HasMixedValue && flags.FlagBits == (0ul, 0ul), "clearing every flag");

        a.Small = SampleSmallFlags.High;
        SerializedProperty small = new SerializedObject(a, new object[] { b }).FindProperty("Small")!;
        Check(small.FlagBits == (0ul, 0x80ul), "a negative constant is one bit");
        small.SetFlagBits(0x80, true);
        Check(b.Small == SampleSmallFlags.High && a.Small == SampleSmallFlags.High, "the top bit of an sbyte enum");

        a.Inner.Flags = SampleFlags.Third;
        SerializedProperty inner = new SerializedObject(a, new object[] { b }).FindProperty("Inner")!.Children[0];
        inner.SetFlagBits(1, true);
        Check(a.Inner.Flags == (SampleFlags.First | SampleFlags.Third) && b.Inner.Flags == SampleFlags.First, "flags inside a nested struct");

        SerializedProperty single = new SerializedObject(a).FindProperty("Inner")!.Children[0];
        Check(single.FlagBits == (5ul, 5ul), "one target is never mixed");

        SerializedProperty shown = new SerializedObject(a, new object[] { b }).FindProperty("Shown")!;
        Check(!shown.IsShown, "[ShowIf] hides the field for another value");
        a.Mode = SampleMode.On;
        Check(!shown.IsShown, "[ShowIf] hides the field while the targets differ");
        b.Mode = SampleMode.On;
        Check(shown.IsShown, "[ShowIf] shows the field when every target has the value");
        a.Mode = b.Mode = SampleMode.Auto;
        Check(shown.IsShown, "[ShowIf] takes several values");
    }

    private static void TestDispatchSettings()
    {
        DispatchProjectSettings graph = new();
        Check(graph.Groups.Count == 1 && graph.Groups[0].IsDefault && graph.Problem() is null, "an empty project has Default only");
        Check(graph.Create("Gameplay", DispatchFlow.BeforePhysics) is null && graph.Create("AI", DispatchFlow.BeforePhysics) is null && graph.Create("Crowd", DispatchFlow.BeforePhysics) is null
            && graph.Create("Animation", DispatchFlow.BeforePhysics) is null && graph.Create("Camera", DispatchFlow.AfterPhysics) is null, "creates groups");
        Check(graph.Create("ai", DispatchFlow.BeforePhysics) is not null && graph.Create("", DispatchFlow.BeforePhysics) is not null && graph.Create("1st", DispatchFlow.BeforePhysics) is not null
            && graph.Create(" A", DispatchFlow.BeforePhysics) is not null && graph.Create("A/B", DispatchFlow.BeforePhysics) is not null && graph.Create("Default", DispatchFlow.BeforePhysics) is not null, "refuses bad and taken names");
        Check(graph.Link("Gameplay", "Animation") is null && graph.Link("Gameplay", "AI") is null && graph.Link("Gameplay", "Crowd") is null && graph.Link("AI", "Animation") is null
            && graph.Link("Crowd", "Animation") is null, "links");
        Check(string.Join(" ", graph.InOrder().Select(g => g.Name)) == "Default Gameplay AI Crowd Animation Camera", "runs in the order of the links");
        Check(graph.LinkProblem("Animation", "Gameplay")?.StartsWith("Would close a circle", StringComparison.Ordinal) == true && graph.RunsBefore("Gameplay", "Animation") && !graph.RunsBefore("Animation", "Gameplay"), "refuses a circle");
        Check(graph.LinkProblem("AI", "AI") is not null && graph.LinkProblem("Gameplay", "AI") == "Already linked" && graph.LinkProblem("AI", "Camera") is not null
            && graph.LinkProblem("start", "AI") is not null, "refuses other links");
        graph.Find("AI")!.Parallel = true;
        graph.Find("Crowd")!.Enabled = false;
        graph.Find("Crowd")!.Icon = new EditorIcon("Actor", "#7BD88F");
        graph.Find("Camera")!.Icon = new EditorIcon("Assets/Icons/eye.png", null);
        graph.Arrange();
        Check(graph.Groups.GroupBy(g => (g.Flow, g.X, g.Y)).All(g => g.Count() == 1) && graph.Find("Animation")!.Y > graph.Find("AI")!.Y && graph.Find("AI")!.Y > graph.Find("Gameplay")!.Y
            && graph.Find("AI")!.Y == graph.Find("Crowd")!.Y, "arranges in rows without overlap");

        JsonObject saved = new() { ["Other"] = 5 };
        graph.WriteTo(saved);
        DispatchProjectSettings read = DispatchProjectSettings.FromJSON(JsonNode.Parse(saved.ToJsonString())!.AsObject());
        JsonObject again = new() { ["Other"] = 5 };
        read.WriteTo(again);
        Check(saved.ToJsonString() == again.ToJsonString() && read.Find("AI")!.Parallel && !read.Find("Crowd")!.Enabled && read.Find("Camera")!.Flow == DispatchFlow.AfterPhysics
            && read.Find("Animation")!.X == graph.Find("Animation")!.X, "writes and reads the file, other keys kept");
        string table = graph.ToConfigTable().ToJsonString();
        Check(read.Find("Crowd")!.Icon == new EditorIcon("Actor", "#7BD88F") && read.Find("Camera")!.Icon == new EditorIcon("Assets/Icons/eye.png", null) && read.Find("AI")!.Icon is null, "a group keeps its icon and tint");
        Check(!table.Contains("\"At\"") && !table.Contains("\"Icon") && table.Contains("\"Parallel\":true") && table.Contains("\"Enabled\":false"), "a built game's table has no places");
        List<DispatchGroupSetting> engine = graph.ToEngine();
        Check(engine.Count == 6 && engine.Single(g => g.Name == "AI").Flags == DispatchGroupFlags.Parallel && engine.Single(g => g.Name == "Crowd").Flags == DispatchGroupFlags.Off
            && engine.Single(g => g.Name == "Animation").After.Count == 3, "what the engine gets");

        Check(graph.Rename("AI", "Thinking") is null && graph.Find("Animation")!.After.Contains("Thinking") && !graph.Find("Animation")!.After.Contains("AI") && graph.Find("Thinking")!.After.Contains("Gameplay"), "a rename keeps the links");
        Check(graph.Rename("Default", "Main") is not null && graph.Rename("Thinking", "Crowd") is not null && graph.Remove("Default") is not null && graph.SetFlow("Default", DispatchFlow.AfterPhysics) is not null, "Default stays");
        Check(graph.SetFlow("Thinking", DispatchFlow.AfterPhysics) is null && graph.Find("Thinking")!.After.Count == 0 && !graph.Find("Animation")!.After.Contains("Thinking") && graph.Problem() is null, "a move to the other flow drops the links");
        Check(graph.Unlink("Crowd", "Animation") && !graph.Unlink("Crowd", "Animation"), "removes a link once");
        Check(graph.Remove("Gameplay") is null && graph.Groups.All(g => !g.After.Contains("Gameplay")), "a removed group leaves no links");

        DispatchProjectSettings Broken(string text) => DispatchProjectSettings.FromJSON(JsonNode.Parse(text)!.AsObject());
        Check(Broken("{\"BeforePhysics\":[{\"Name\":\"A\",\"After\":[\"B\"]},{\"Name\":\"B\",\"After\":[\"A\"]}]}").Problem() is not null, "a circle in the file is a problem");
        Check(Broken("{\"BeforePhysics\":[{\"Name\":\"A\",\"After\":[\"C\"]}]}").Problem() is not null, "a link to no group is a problem");
        Check(Broken("{\"BeforePhysics\":[{\"Name\":\"A\"}],\"AfterPhysics\":[{\"Name\":\"B\",\"After\":[\"A\"]}]}").Problem() is not null, "a link between the flows is a problem");
        Check(Broken("{\"BeforePhysics\":[{\"Name\":\"A\"},{\"Name\":\"a\"}]}").Problem() is not null, "a double name is a problem");
        Check(Broken("{\"BeforePhysics\":[{\"Name\":\"Default\",\"Parallel\":true,\"Enabled\":false}]}").Groups[0] is { IsDefault: true, Parallel: false, Enabled: true }, "Default is never parallel or off");
        Check(Broken("{\"BeforePhysics\":5,\"AfterPhysics\":[7,{\"After\":[]},{\"Name\":\"Late\",\"After\":3,\"At\":[1]}]}").Groups.Count == 2, "wrong types are skipped");
    }

    private static void TestGameSettingsFile()
    {
        GameSettingsData settings = new()
        {
            StartScene = "5c0e0cb82d9d4f0f9a68461829bddb19",
            WindowTitle = "Sample Game",
            WindowWidth = 1600,
            WindowHeight = 900,
            RenderTier = "medium",
            RenderPipeline = "787212615d8c4e49bbf0bf9a00000000",
            PhysicsJSON = "{\"gravity\":[0,-9.81,0],\"fixedUpdateHz\":50}",
            AudioJSON = "{\"maxVoices\":32}",
            DispatchJSON = "{\"BeforePhysics\":[{\"Name\":\"AI\",\"Parallel\":true}]}",
            UIJSON = "{\"referenceWidth\":1280}",
        };
        byte[] bytes = GameSettingsFile.ToBytes(settings);
        Check(GameSettingsFile.Parse(bytes) == settings, "round trip");
        foreach (int atlas in new[] { 0, 2048 })
        {
            GameSettingsData sized = settings with { LightShadowAtlas = atlas };
            Check(GameSettingsFile.Parse(GameSettingsFile.ToBytes(sized)) == sized, $"round trip with a light shadow atlas of {atlas}");
        }
        foreach (int resolution in new[] { 1024, 4096 })
        {
            GameSettingsData sharp = settings with { ShadowResolution = resolution };
            Check(GameSettingsFile.Parse(GameSettingsFile.ToBytes(sharp)) == sharp, $"round trip with a shadow resolution of {resolution}");
        }
        foreach (SoftShadows way in Enum.GetValues<SoftShadows>())
        {
            GameSettingsData soft = settings with { SoftShadows = way };
            Check(GameSettingsFile.Parse(GameSettingsFile.ToBytes(soft)) == soft, $"round trip with soft shadows {way}");
        }
        foreach (AntiAliasing way in Enum.GetValues<AntiAliasing>())
        {
            GameSettingsData smooth = settings with { AntiAliasing = way };
            Check(GameSettingsFile.Parse(GameSettingsFile.ToBytes(smooth)) == smooth, $"round trip with anti-aliasing {way}");
        }
        GameSettingsData moody = settings with { RenderMood = "787212615d8c4e49bbf0bf9a00000001" };
        Check(GameSettingsFile.Parse(GameSettingsFile.ToBytes(moody)) == moody, "round trip with a default mood");
        ChunkFile file = ChunkFile.Parse(bytes);
        Check(file.Kind == GameSettingsFile.Kind && file.Items.Count == 0 && file.Chunks.Count == 6 && file.Chunks[0].Data.Length == GameSettingsFile.HeaderSize,
            "file-level GSHD, GSTX, GSPH, GSAU, GSDP and GSUI chunks");
        Check(BitConverter.ToUInt32(file.Chunks[0].Data, 12) == 2 && BitConverter.ToUInt64(file.Chunks[0].Data, 16) == 0x5c0e0cb82d9d4f0fUL, "tier index and GUID Hi first");
        GameSettingsData empty = GameSettingsFile.Parse(GameSettingsFile.ToBytes(new GameSettingsData()));
        Check(empty.StartScene.Length == 0 && empty.RenderPipeline.Length == 0 && empty.RenderTier.Length == 0 && empty.WindowWidth == GameSettingsFile.DefaultWidth
            && empty.LightShadowAtlas == GameSettingsFile.DefaultLightShadowAtlas,
            "no start scene, pipeline or tier");
        byte[] future = (byte[])bytes.Clone();
        BitConverter.TryWriteBytes(future.AsSpan(32 + 24), GameSettingsFile.LayoutVersion + 1);
        bool threw = false;
        try
        {
            GameSettingsFile.Parse(future);
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        Check(threw, "a newer layout is refused");
    }

    private static void TestSceneAsset()
    {
        SceneAsset scene = new() { Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new System.Text.Json.Nodes.JsonArray() } };
        SceneActorAsset root = new() { Id = SceneAsset.NewActorId(), Name = "Gun", HasTransform = true, Position = new[] { 1.0f, 2.0f, 3.0f } };
        SceneActorAsset child = new() { Id = SceneAsset.NewActorId(), Name = "Light", Parent = root.Id };
        SceneComponentAsset driver = new() { Id = SceneAsset.NewComponentId(), Type = "xg.ArchetypeDriver, xgSharedKit.Managed" };
        driver.Data.Add(new System.Text.Json.Nodes.JsonObject
        {
            ["Object"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "xg.AssetReference", ["value"] = new System.Text.Json.Nodes.JsonObject
                { ["Guid"] = new System.Text.Json.Nodes.JsonObject { ["Hi"] = 0x0f2fa22886f649f7UL, ["Lo"] = 0xa94d567ea25e3059UL } } },
        });
        root.Components.Add(driver);
        SceneCompositionAsset slide = new() { Node = AssetMeta.NewGuid(), Name = "Slide" };
        slide.Components.Add(new SceneComponentAsset { Id = SceneAsset.NewComponentId(), Type = "Game.Recoil, Game",
            Fields = new System.Text.Json.Nodes.JsonObject { ["Kick"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "System.Single", ["value"] = 0.5 } } });
        root.Compositions.Add(slide);
        scene.Actors.Add(child);
        scene.Actors.Add(root);
        scene.Extra["future"] = new System.Text.Json.Nodes.JsonObject { ["ambient"] = 0.2 };

        string json = scene.ToJSON();
        SceneAsset parsed = SceneAsset.Parse(json);
        Check(parsed.SameAs(scene) && json.EndsWith("\r\n") && json.Contains("\"meta\""), "JSON round trip with the embedded meta");
        Check(parsed.Extra["future"]?["ambient"]?.GetValue<double>() == 0.2, "unknown top-level keys are kept");
        Check(parsed.Find(root.Id)!.Position[2] == 3.0f && parsed.Find(child.Id)!.HasTransform == false, "transforms are optional per actor");
        Check(parsed.Find(root.Id)!.Compositions[0].Components[0].Fields["Kick"] is not null, "composition overrides round trip");
        Check(SceneAsset.NewComponentId().Length == 16 && SceneAsset.NewActorId().Length == 32, "component ids are 16 hex digits, actor ids 32");

        List<string> errors = new();
        List<SceneActorAsset> ordered = scene.Ordered(errors);
        Check(errors.Count == 0 && ordered[0].Id == root.Id && ordered[1].Id == child.Id, "Ordered puts parents first");
        Check(scene.ReferencedGuids().SequenceEqual(new[] { "0f2fa22886f649f7a94d567ea25e3059" }), "references come from captured { Hi, Lo } values");
        Check(!json.Contains("\"editor\"") && !json.Contains("\"groups\"") && !json.Contains("\"group\""), "no editor block or groups are written while nothing is set");

        SceneAsset flagged = scene.Clone();
        flagged.Hidden = true;
        flagged.Locked = true;
        SceneGroupAsset props = new() { Id = AssetMeta.NewGuid(), Name = "Props", Locked = true };
        SceneGroupAsset lamps = new() { Id = AssetMeta.NewGuid(), Name = "Lamps", Parent = props.Id, Hidden = true };
        flagged.Groups.Add(props);
        flagged.Groups.Add(lamps);
        flagged.Find(root.Id)!.Group = lamps.Id;
        flagged.Find(root.Id)!.Locked = true;
        flagged.Find(child.Id)!.Hidden = true;
        flagged.Find(child.Id)!.Extra["future"] = new System.Text.Json.Nodes.JsonObject { ["x"] = 1 };
        flagged.Find(root.Id)!.Compositions[0].Hidden = true;
        string flaggedJSON = flagged.ToJSON();
        SceneAsset reparsed = SceneAsset.Parse(flaggedJSON);
        Check(reparsed.SameAs(flagged) && reparsed.Hidden && reparsed.Locked, "the scene's editor flags round trip");
        Check(flaggedJSON.Contains("\"groups\"") && !flaggedJSON.Contains("\"folder"), "groups are written under their own names");
        SceneAsset older = SceneAsset.Parse(flaggedJSON.Replace("\"groups\"", "\"folders\"").Replace("\"group\"", "\"folder\""));
        Check(older.SameAs(flagged) && older.ToJSON() == flaggedJSON, "scenes that call groups folders load, and save with the new names");
        Check(reparsed.Groups.Count == 2 && reparsed.Groups[0].Locked && !reparsed.Groups[0].Hidden && reparsed.Groups[1].Parent == props.Id && reparsed.Groups[1].Hidden,
            "groups round trip with their parent and flags, in order");
        Check(reparsed.Find(root.Id)!.Group == lamps.Id && reparsed.Find(root.Id)!.Locked && !reparsed.Find(root.Id)!.Hidden && reparsed.Find(child.Id)!.Hidden,
            "actor groups and editor flags round trip");
        Check(reparsed.Find(child.Id)!.Extra["future"]?["x"]?.GetValue<int>() == 1, "unknown actor keys are kept");
        Check(reparsed.Find(root.Id)!.Compositions[0].Hidden, "a Composition Actor's hidden flag round trips");
        Check(!flaggedJSON.Contains("\"hidden\": false") && !flaggedJSON.Contains("\"locked\": false"), "only set flags are written");

        SceneAsset attached = scene.Clone();
        SceneGroupAsset lights = new() { Id = AssetMeta.NewGuid(), Name = "Lights", Owner = root.Id, Order = 2, Note = "# Lights\n- **one** `lamp`" };
        attached.Groups.Add(lights);
        attached.Find(child.Id)!.Group = lights.Id;
        attached.Find(child.Id)!.Order = 1;
        string attachedJSON = attached.ToJSON();
        SceneAsset attachedBack = SceneAsset.Parse(attachedJSON);
        Check(attachedBack.SameAs(attached) && attachedBack.Groups[0].Owner == root.Id && attachedBack.Groups[0].Order == 2 && attachedBack.Find(child.Id)!.Order == 1,
            "group owners and display order round trip");
        Check(attachedBack.Groups[0].Note == lights.Note && attachedJSON.Contains("\"note\"") && attachedBack.Clone().Groups[0].Note == lights.Note, "group notes round trip");
        Check(!json.Contains("\"order\"") && !json.Contains("\"owner\"") && !json.Contains("\"note\""), "owner, order and note are written only when set");

        SceneAsset iconed = scene.Clone();
        iconed.Find(child.Id)!.Icon = "Camera";
        iconed.Find(child.Id)!.IconColor = "#7CC4FF";
        iconed.Find(root.Id)!.Icon = "Assets/UI/ICONS/enemy.png";
        iconed.Groups.Add(new SceneGroupAsset { Id = AssetMeta.NewGuid(), Name = "Enemies", Icon = "Physics" });
        string iconedJSON = iconed.ToJSON();
        SceneAsset iconedBack = SceneAsset.Parse(iconedJSON);
        Check(iconedBack.SameAs(iconed) && iconedBack.Find(child.Id)!.Icon == "Camera" && iconedBack.Find(child.Id)!.IconColor == "#7CC4FF"
            && iconedBack.Find(root.Id)!.Icon == "Assets/UI/ICONS/enemy.png" && iconedBack.Find(root.Id)!.IconColor.Length == 0 && iconedBack.Groups[0].Icon == "Physics",
            "actor and group icons round trip in the editor block");
        Check(!iconedJSON.Contains("\"hidden\"") && iconedJSON.Contains("\"iconColor\": \"#7CC4FF\""), "an icon alone writes an editor block without flags");

        SceneAsset broken = scene.Clone();
        broken.Actors.Add(new SceneActorAsset { Id = root.Id, Name = "Twin" });
        broken.Actors.Add(new SceneActorAsset { Id = SceneAsset.NewActorId(), Name = "Lost", Parent = SceneAsset.NewActorId() });
        broken.Find(child.Id)!.Components.Add(new SceneComponentAsset { Id = "aa", Type = "A" });
        broken.Find(child.Id)!.Components.Add(new SceneComponentAsset { Id = "aa", Type = "B" });
        List<string> brokenErrors = new();
        broken.Ordered(brokenErrors);
        Check(brokenErrors.Count == 3, "duplicate actor ids, missing parents and duplicate component ids are errors");

        SceneAsset cycle = new();
        string a = SceneAsset.NewActorId(), b = SceneAsset.NewActorId();
        cycle.Actors.Add(new SceneActorAsset { Id = a, Name = "A", Parent = b });
        cycle.Actors.Add(new SceneActorAsset { Id = b, Name = "B", Parent = a });
        List<string> cycleErrors = new();
        cycle.Ordered(cycleErrors);
        Check(cycleErrors.Count == 2, "a cycle is an error");
    }

    private static void TestEmbeddedMeta()
    {
        Check(AssetMetaStore.IsEmbedded("Assets/Bear.xcm") && AssetMetaStore.IsEmbedded("a/b.XCO") && !AssetMetaStore.IsEmbedded("a/b.png") && !AssetMetaStore.IsEmbedded("a/b.xc"),
            "compositions (.xc*) embed their meta, other assets don't");

        string root = Path.Combine(Path.GetTempPath(), "xge-embedded-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string shader = "5ade00000000000000000000000000a1";
            string file = Path.Combine(root, "Bear.xcm");
            MaterialAsset material = new() { Shader = shader };
            material.Params["Tint"] = [1.0f, 0.5f, 0.25f, 1.0f];
            material.Write(file);

            AssetMeta meta = AssetMeta.Create();
            meta.Tags = ["character"];
            Check(AssetMetaStore.Write(file, meta), "writing an embedded meta changes the file");
            string text = File.ReadAllText(file);
            Check(text.IndexOf("\"version\"") < text.IndexOf("\"meta\"") && text.IndexOf("\"meta\"") < text.IndexOf("\"shader\""), "the block sits after version, before the content");
            Check(!text.Contains("importer") && !text.Contains("items"), "the block has no importer and no empty items");
            AssetMeta read = AssetMetaStore.Read(file);
            Check(read.Guid == meta.Guid && read.Tags.SequenceEqual(["character"]), "embedded meta round trip");
            Check(!AssetMetaStore.Write(file, read), "an unchanged meta doesn't rewrite the file");
            MaterialAsset reloaded = MaterialAsset.Read(file);
            Check(reloaded.SameAs(material) && reloaded.Meta?["guid"]?.GetValue<string>() == meta.Guid, "the material keeps its content and carries the meta");
            Check(MaterialAsset.Parse(reloaded.ToJSON()).Meta?["tags"]?.AsArray().Count == 1, "the meta survives a material round trip");

            reloaded.SetNames(new Dictionary<string, string> { [shader] = "Assets/Shaders/surface.tinted.hlsl" });
            Check(reloaded.SameAs(material) && reloaded.Names()[shader] == "Assets/Shaders/surface.tinted.hlsl", "the name tree lives in the meta and doesn't change the content");
            Check(MaterialAssets.Pack(reloaded)[0].Data.SequenceEqual(MaterialAssets.Pack(material)[0].Data), "packing ignores the meta");

            string library = Path.Combine(root, "Library");
            AssetPipeline pipeline = new(library);
            MaterialAssets.Register(pipeline);
            AssetBuildStatus Build()
            {
                AssetMeta current = AssetMetaStore.Read(file);
                return pipeline.Build(new AssetBuildRequest(current.Guid, file, null, current.ImportSettings, current.ProcessSettings, current.Items, items =>
                {
                    AssetItemUpdate update = AssetItemTable.Update(current.Items, items);
                    current.Items = update.Items;
                    AssetMetaStore.Write(file, current);
                    return update;
                })).Status;
            }
            Check(Build() == AssetBuildStatus.Imported && AssetMetaStore.Read(file).Items.Count == 1, "a material builds and its item GUID lands in the embedded meta");
            AssetMeta tagged = AssetMetaStore.Read(file);
            tagged.Tags = ["character", "toon"];
            AssetMetaStore.Write(file, tagged);
            Check(Build() == AssetBuildStatus.UpToDate, "a tag edit rebuilds nothing (the build hashes the content without the meta)");

            string legacy = Path.Combine(root, "Old.xcm");
            File.WriteAllText(legacy, "{\r\n  \"version\": 1,\r\n  \"shader\": \"\",\r\n  \"params\": {},\r\n  \"textures\": {}\r\n}\r\n");
            AssetMeta sidecar = AssetMeta.Create();
            sidecar.Tags = ["legacy"];
            sidecar.Extra = new() { ["names"] = System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, string> { [shader] = "Assets/x.hlsl" }) };
            sidecar.Write(AssetMeta.PathFor(legacy));
            List<(string Asset, string? Problem)> moved = AssetMetaMigration.EmbedSidecars(root);
            MaterialAsset migrated = MaterialAsset.Read(legacy);
            Check(moved.Count == 1 && moved[0].Problem is null && !File.Exists(AssetMeta.PathFor(legacy)), "migration moves a composition's sidecar into the file and deletes it");
            Check(AssetMetaStore.Read(legacy).Guid == sidecar.Guid && migrated.Names()[shader] == "Assets/x.hlsl" && File.ReadAllText(legacy).Contains("\"version\": 2"),
                "the migrated file keeps the GUID, tags and name tree and becomes version 2");
            Check(AssetMetaMigration.EmbedSidecars(root).Count == 0, "migration is idempotent");
        }
        finally
        {
            Directory.Delete(root, true);
        }

        List<AssetReconcileAction> actions = AssetReconciler.Reconcile(
            [new AssetFileState("Assets/New.xcm", 10, 1, true), new AssetFileState("Assets/Copy.xcm", 10, 1, true), new AssetFileState("Assets/Bear.xcm", 10, 1, true)],
            [new AssetMetaState("Assets/Bear.xcm", "00000000000000000000000000000001"), new AssetMetaState("Assets/Copy.xcm", "00000000000000000000000000000001"),
             new AssetMetaState("Assets/Gone/New.xcm", "00000000000000000000000000000002")],
            new Dictionary<string, AssetCacheState>(), _ => null);
        Check(actions.Any(a => a is { Kind: AssetReconcileKind.Create, Path: "Assets/New.xcm" }) && !actions.Any(a => a.Kind == AssetReconcileKind.Recover),
            "an embedded asset without a block gets a new one and never takes an orphan meta, even with the same name");
        Check(actions.Any(a => a is { Kind: AssetReconcileKind.Regenerate, Path: "Assets/Copy.xcm" }), "a copied composition with a duplicate GUID gets a new one");
    }

    private static void TestChunkFile()
    {
        const string fileGuid = "0123456789abcdef0011223344556677";
        const string itemGuid = "fedcba98765432107766554433221100";
        uint positions = ChunkTag.Make("PVEC");
        uint normals = ChunkTag.Make("NVEC");
        Check(positions == 0x43455650u && ChunkTag.Name(positions) == "PVEC", "chunk tag bits match XGCHUNK order");
        ChunkFile file = new()
        {
            Kind = ChunkTag.Make("XRV "),
            FileGuid = fileGuid,
            Chunks = { new ChunkData(ChunkTag.Make("INFO"), [9]) },
            Items = { new ChunkItem(itemGuid, [new ChunkData(positions, [1, 2, 3], 7, 42), new ChunkData(normals, [4, 5, 6, 7, 8, 9, 10, 11])]) },
        };
        byte[] bytes = file.ToBytes();
        Check(bytes.Length % 8 == 0, "chunks are padded to 8 bytes");
        ChunkFile parsed = ChunkFile.Parse(bytes);
        Check(parsed.FileGuid == fileGuid && parsed.Kind == file.Kind && parsed.Items[0].Guid == itemGuid, "managed header round trip");
        Check(parsed.Items[0].Chunks[0] is { Flags: 7, Extra: 42 } && parsed.Items[0].Chunks[0].Data.SequenceEqual(new byte[] { 1, 2, 3 }), "managed chunk round trip");
        Check(parsed.ToBytes().SequenceEqual(bytes), "writing is stable");

        Check(Resources.ValidateChunkFile(bytes) == ChunkFileStatus.Valid, "native reader accepts managed output");
        ResourceGUID item = ResourceID.Parse(fileGuid + "/" + itemGuid).Chunk;
        Check(Resources.FindChunk(bytes, item, normals, out ulong offset, out ulong size) && size == 8 && bytes[(int)offset] == 4, "native reader finds an item's chunk");
        Check(Resources.FindChunk(bytes, default, ChunkTag.Make("INFO"), out offset, out size) && size == 1 && bytes[(int)offset] == 9, "native reader finds a file-level chunk");
        Check(!Resources.FindChunk(bytes, item, ChunkTag.Make("NONE"), out _, out _), "missing type isn't found");

        void Rejected(byte[] data, ChunkFileStatus status, string what)
        {
            Check(Resources.ValidateChunkFile(data) == status, $"native rejects {what}");
            bool threw = false;
            try { ChunkFile.Parse(data); }
            catch (InvalidDataException) { threw = true; }
            Check(threw, $"managed rejects {what}");
        }
        Rejected(bytes[..31], ChunkFileStatus.TooSmall, "a short file");
        byte[] broken = (byte[])bytes.Clone();
        broken[0] = 0;
        Rejected(broken, ChunkFileStatus.BadMagic, "a bad magic");
        broken = (byte[])bytes.Clone();
        broken[4] = 2;
        Rejected(broken, ChunkFileStatus.UnsupportedVersion, "a newer version");
        Rejected(bytes[..^8], ChunkFileStatus.Truncated, "a truncated file");
        broken = (byte[])bytes.Clone();
        BitConverter.TryWriteBytes(broken.AsSpan(40), ulong.MaxValue);
        Rejected(broken, ChunkFileStatus.Truncated, "an oversized chunk");
        ChunkFile repeated = new() { Kind = 1, FileGuid = fileGuid, Items = { new ChunkItem(itemGuid, []), new ChunkItem(itemGuid, []) } };
        Rejected(repeated.ToBytes(), ChunkFileStatus.BadItem, "a repeated item GUID");
    }

    private static void TestAssetPipeline()
    {
        string root = Path.Combine(Path.GetTempPath(), "xge-pipeline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string library = Path.Combine(root, "Library", "Data");
            string source = Path.Combine(root, "dog.src");
            const string guid = "abcdef00000000000000000000000001";
            File.WriteAllText(source, "one");
            AssetMeta meta = new() { Guid = guid };
            CountingImporter importer = new();
            CountingProcessor processor = new();
            AssetPipeline NewPipeline()
            {
                AssetPipeline created = new(library);
                created.Register(importer);
                created.Register(processor);
                return created;
            }
            AssetPipeline pipeline = NewPipeline();
            AssetBuildStatus Build()
            {
                AssetBuildRequest request = new(guid, source, null, meta.ImportSettings, meta.ProcessSettings, meta.Items, items =>
                {
                    AssetItemUpdate update = AssetItemTable.Update(meta.Items, items);
                    meta.Items = update.Items;
                    return update;
                });
                return pipeline.Build(request).Status;
            }

            Check(pipeline.CanImport("a/dog.SRC") == false && pipeline.CanImport("a/dog.src") && Build() == AssetBuildStatus.Imported, "first build imports");
            string chunkGuid = meta.Items.Single().Guid;
            string raw = pipeline.FindFile(guid, ".xrv")!;
            string processed = pipeline.FindFile(guid, ".xdv")!;
            string models = Path.Combine(library, "Models");
            Check(Path.GetFileName(raw) == guid + ".xrv" && Path.GetFileName(processed) == guid + ".xdv" && Path.GetDirectoryName(processed) == models, "Library is addressed by GUID inside a type folder");
            Check(File.Exists(processed + ".json") && Directory.GetDirectories(library).Length == 1 && Directory.GetDirectories(models).Length == 0 && pipeline.ManifestOf(guid)?.Source == "dog.src", "the manifest sits beside the data, with no per-asset folders");
            Check(Resources.ValidateChunkFile(File.ReadAllBytes(processed)) == ChunkFileStatus.Valid, "processed file is valid for the native reader");
            Check(ChunkFile.Parse(File.ReadAllBytes(processed)).Items.Single().Guid == chunkGuid, "processed item uses the kept chunk GUID");
            byte[] first = File.ReadAllBytes(processed);

            Check(pipeline.ManifestOf(guid)!.Tags.SequenceEqual(["@test:base", "@test:mesh"]), "processed tags are recorded in the manifest, lower case and in order");
            Check(pipeline.ReadAllTags().TryGetValue(guid, out IReadOnlyList<string>? allTags) && allTags.Count == 2, "every manifest's tags can be read at once");
            Check(Build() == AssetBuildStatus.UpToDate && importer.Calls == 1 && processor.Calls == 1, "unchanged inputs do nothing");

            meta.ProcessSettings["quality"] = 2;
            Check(Build() == AssetBuildStatus.Processed && importer.Calls == 1 && processor.Calls == 2, "process settings reuse stored raw data");
            Check(pipeline.ManifestOf(guid)!.Tags.Contains("@test:2"), "tags follow the process settings");

            meta.ImportSettings["scale"] = 2;
            Check(Build() == AssetBuildStatus.ManifestUpdated && importer.Calls == 2 && processor.Calls == 2, "import settings with identical raw output skip processing");
            Check(pipeline.ManifestOf(guid)!.Tags.Contains("@test:2"), "reused processed output keeps its tags");

            File.WriteAllText(source, "two");
            Check(Build() == AssetBuildStatus.Imported && importer.Calls == 3 && processor.Calls == 3, "source change rebuilds both stages");
            Check(meta.Items.Single().Guid == chunkGuid, "rebuild keeps the chunk GUID");

            File.WriteAllText(source, "bad");
            byte[] good = File.ReadAllBytes(processed);
            int calls = importer.Calls;
            Check(Build() == AssetBuildStatus.Failed && File.ReadAllBytes(processed).SequenceEqual(good), "failure keeps the last good output");
            Check(Build() == AssetBuildStatus.PreviouslyFailed && importer.Calls == calls + 1, "unchanged failure isn't retried");
            File.WriteAllText(source, "one");
            meta.ImportSettings.Remove("scale");
            meta.ProcessSettings.Remove("quality");
            Check(Build() == AssetBuildStatus.Imported, "fixing the source recovers");

            Directory.Delete(Path.Combine(root, "Library"), true);
            pipeline = NewPipeline();
            Check(Build() == AssetBuildStatus.Imported && meta.Items.Single().Guid == chunkGuid, "deleting Library keeps references");
            Check(File.ReadAllBytes(pipeline.FindFile(guid, ".xdv")!).SequenceEqual(first), "rebuild is byte-identical");

            importer.Version = 2;
            Check(Build() == AssetBuildStatus.ManifestUpdated, "importer version is part of the key");

            string temporary = processed + ".build~";
            string legacy = Path.Combine(library, "ab", guid);
            File.WriteAllText(temporary, "partial");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "manifest.json"), "{}");
            Check(pipeline.RemoveOrphans(new HashSet<string> { guid }) == 0 && !File.Exists(temporary) && !Directory.Exists(Path.Combine(library, "ab")) && File.Exists(pipeline.FindFile(guid, ".xdv")), "live data is kept, temporary files and old folders go");
            Check(pipeline.RemoveOrphans(new HashSet<string>()) == 1 && !Directory.Exists(models), "orphaned data is removed");

            const string failingGuid = "abcdef00000000000000000000000002";
            File.WriteAllText(source, "bad");
            AssetMeta failingMeta = new() { Guid = failingGuid };
            AssetBuildResult failedFirst = pipeline.Build(new AssetBuildRequest(failingGuid, source, null, failingMeta.ImportSettings, failingMeta.ProcessSettings, failingMeta.Items, _ => null));
            Check(failedFirst.Status == AssetBuildStatus.Failed && File.Exists(Path.Combine(models, failingGuid + ".xdv.json")) && pipeline.ManifestOf(failingGuid)?.Error is not null && pipeline.FindFile(failingGuid, ".xdv") is null, "a failed first build records its error");

            AssetPipeline textures = new(Path.Combine(root, "Textures"));
            TextureAssets.Register(textures, _ => new DecodedImage(2, 2, [255, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 255, 0, 255]));
            string image = Path.Combine(root, "cat.png");
            File.WriteAllText(image, "image");
            const string textureGuid = "cdef0000000000000000000000000001";
            AssetMeta defaults = AssetMeta.Create();
            textures.WriteDefaultSettings("Assets/new.png", defaults);
            AssetMeta savedDefaults = AssetMeta.Parse(defaults.ToJSON());
            Check(savedDefaults.ProcessSettings["texture"]?["format"]?.GetValue<string>() == "standard" && savedDefaults.ImportSettings.Count == 0 && TextureSettings.From(savedDefaults.ProcessSettings) == new TextureSettings(), "new texture metas store the default settings");
            AssetMeta unknown = AssetMeta.Create();
            textures.WriteDefaultSettings("Assets/readme.txt", unknown);
            Check(unknown.ProcessSettings.Count == 0, "other files get no texture settings");
            AssetMeta textureMeta = new() { Guid = textureGuid };
            textureMeta.ImportSettings["flipY"] = true;
            textureMeta.ProcessSettings["mipmaps"] = true;
            textureMeta.ProcessSettings["texture"] = new System.Text.Json.Nodes.JsonObject { ["format"] = "uncompressed" };
            AssetBuildResult built = textures.Build(new AssetBuildRequest(textureGuid, image, null, textureMeta.ImportSettings, textureMeta.ProcessSettings, textureMeta.Items, items =>
            {
                AssetItemUpdate update = AssetItemTable.Update(textureMeta.Items, items);
                textureMeta.Items = update.Items;
                return update;
            }));
            Check(built.Status == AssetBuildStatus.Imported, "texture builds: " + built.Error);
            Check(textures.FindFile(textureGuid, TextureAssets.RawExtension) is null, "texture raw data isn't stored");
            ChunkItem texture = ChunkFile.Parse(File.ReadAllBytes(textures.FindFile(textureGuid, TextureAssets.ProcessedExtension)!)).Items.Single();
            byte[] header = texture.Chunks.Single(c => c.Type == TextureAssets.HeaderChunk).Data;
            byte[] pixels = texture.Chunks.Single(c => c.Type == TextureAssets.PixelsChunk).Data;
            Check(BitConverter.ToInt32(header, 0) == 2 && BitConverter.ToInt32(header, 4) == 2 && BitConverter.ToInt32(header, 8) == 2 && BitConverter.ToInt32(header, 12) == 0 && BitConverter.ToInt32(header, 20) == TextureAssets.LayoutVersion, "texture header");
            Check(pixels.Length == 20 && pixels[5] == 255 && pixels[8] == 255 && pixels[16] == 137 && pixels[17] == 137 && pixels[18] == 0 && pixels[19] == 255, "flipY and sRGB-correct mips");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static byte[] TextureBytes(TextureSettings settings, DecodedImage image, out ChunkData header, out ChunkData pixels)
    {
        string root = Path.Combine(Path.GetTempPath(), "xge-texture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "image.png");
            File.WriteAllText(source, "source");
            const string guid = "abcd0000000000000000000000000002";
            AssetMeta meta = new() { Guid = guid };
            settings.WriteTo(meta.ProcessSettings);
            AssetPipeline pipeline = new(Path.Combine(root, "Library"));
            TextureAssets.Register(pipeline, _ => image);
            AssetBuildResult result = pipeline.Build(new AssetBuildRequest(guid, source, null, meta.ImportSettings, meta.ProcessSettings, meta.Items, items =>
            {
                AssetItemUpdate update = AssetItemTable.Update(meta.Items, items);
                meta.Items = update.Items;
                return update;
            }));
            Check(result.Status == AssetBuildStatus.Imported, "texture build: " + result.Error);
            byte[] file = File.ReadAllBytes(pipeline.FindFile(guid, TextureAssets.ProcessedExtension)!);
            Check(Resources.ValidateChunkFile(file) == ChunkFileStatus.Valid, "native reader accepts the texture");
            ChunkItem item = ChunkFile.Parse(file).Items.Single();
            header = item.Chunks.Single(c => c.Type == TextureAssets.HeaderChunk);
            pixels = item.Chunks.Single(c => c.Type == TextureAssets.PixelsChunk);
            return file;
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void DecodeAlphaBlock(ReadOnlySpan<byte> block, Span<byte> output)
    {
        Span<int> values = stackalloc int[8];
        int a = block[0], b = block[1];
        values[0] = a;
        values[1] = b;
        for (int i = 1; i < (a > b ? 7 : 5); i++)
            values[i + 1] = a > b ? ((7 - i) * a + i * b) / 7 : ((5 - i) * a + i * b) / 5;
        if (a <= b)
        {
            values[6] = 0;
            values[7] = 255;
        }
        ulong bits = 0;
        for (int i = 5; i >= 0; i--)
            bits = bits << 8 | block[2 + i];
        for (int i = 0; i < 16; i++)
            output[i] = (byte)values[(int)(bits >> (i * 3)) & 7];
    }

    private static void DecodeColorBlock(ReadOnlySpan<byte> block, Span<byte> rgb)
    {
        int c0 = block[0] | block[1] << 8, c1 = block[2] | block[3] << 8;
        Span<int> colors = stackalloc int[12];
        for (int e = 0; e < 2; e++)
        {
            int c = e == 0 ? c0 : c1;
            colors[e * 3] = (c >> 11 & 31) * 255 / 31;
            colors[e * 3 + 1] = (c >> 5 & 63) * 255 / 63;
            colors[e * 3 + 2] = (c & 31) * 255 / 31;
        }
        for (int ch = 0; ch < 3; ch++)
        {
            colors[6 + ch] = c0 > c1 ? (2 * colors[ch] + colors[3 + ch]) / 3 : (colors[ch] + colors[3 + ch]) / 2;
            colors[9 + ch] = c0 > c1 ? (colors[ch] + 2 * colors[3 + ch]) / 3 : 0;
        }
        uint bits = BitConverter.ToUInt32(block[4..8]);
        for (int i = 0; i < 16; i++)
        {
            int index = (int)(bits >> (i * 2)) & 3;
            for (int ch = 0; ch < 3; ch++)
                rgb[i * 3 + ch] = (byte)colors[index * 3 + ch];
        }
    }

    // Average absolute error per channel between the first encoded mip and the expected RGBA values.
    private static double BlockError(TextureHardwareFormat format, byte[] data, byte[] expected, int width, int height, int channels)
    {
        int blockBytes = TextureFormats.BytesPerBlock(format);
        long total = 0, count = 0;
        Span<byte> rgb = stackalloc byte[48];
        Span<byte> first = stackalloc byte[16];
        Span<byte> second = stackalloc byte[16];
        for (int by = 0; by < height / 4; by++)
        {
            for (int bx = 0; bx < width / 4; bx++)
            {
                ReadOnlySpan<byte> block = data.AsSpan((by * (width / 4) + bx) * blockBytes, blockBytes);
                if (format == TextureHardwareFormat.BC1)
                    DecodeColorBlock(block, rgb);
                else if (format == TextureHardwareFormat.BC3)
                {
                    DecodeAlphaBlock(block, first);
                    DecodeColorBlock(block[8..], rgb);
                }
                else if (format == TextureHardwareFormat.BC4)
                    DecodeAlphaBlock(block, first);
                else
                {
                    DecodeAlphaBlock(block, first);
                    DecodeAlphaBlock(block[8..], second);
                }
                for (int i = 0; i < 16; i++)
                {
                    int source = ((by * 4 + i / 4) * width + bx * 4 + i % 4) * 4;
                    for (int c = 0; c < channels; c++)
                    {
                        int actual = format switch
                        {
                            TextureHardwareFormat.BC4 => first[i],
                            TextureHardwareFormat.BC5 => c == 0 ? first[i] : second[i],
                            TextureHardwareFormat.BC3 when c == 3 => first[i],
                            _ => rgb[i * 3 + c],
                        };
                        total += Math.Abs(actual - expected[source + c]);
                        count++;
                    }
                }
            }
        }
        return (double)total / count;
    }

    private static void TestTextureImport()
    {
        TextureSettings color = new();
        Check(TextureFormats.Resolve(color, false) == TextureHardwareFormat.BC1 && TextureFormats.Resolve(color, true) == TextureHardwareFormat.BC3, "color resolves by alpha");
        Check(TextureFormats.Resolve(color with { Alpha = TextureAlpha.None }, true) == TextureHardwareFormat.BC1, "no alpha forces BC1");
        Check(TextureFormats.Resolve(color with { Alpha = TextureAlpha.Keep }, false) == TextureHardwareFormat.BC3, "keep alpha forces BC3");
        Check(TextureFormats.Resolve(color with { Type = TextureUsage.Normal }, true) == TextureHardwareFormat.BC5, "normal resolves to BC5");
        Check(TextureFormats.Resolve(color with { Type = TextureUsage.Luminance }, true) == TextureHardwareFormat.BC4, "luminance resolves to BC4");
        Check(TextureFormats.Resolve(color with { Format = TextureCompression.Uncompressed, Type = TextureUsage.Normal }, true) == TextureHardwareFormat.RGBA8, "uncompressed resolves to RGBA8");

        TextureBuildPlan plan = TextureFormats.Plan(color, 330, 130, true);
        Check(plan is { Format: TextureHardwareFormat.BC3, Width: 332, Height: 132, MipCount: 9 }, $"block sizes round to multiples of 4: {plan}");
        plan = TextureFormats.Plan(color with { Scale = TextureScale.Half, MipFilter = TextureMipFilter.None }, 512, 512, false);
        Check(plan is { Format: TextureHardwareFormat.BC1, Width: 256, Height: 256, MipCount: 1, ByteSize: 32768 }, $"scale and size: {plan}");
        Check(TextureFormats.ImportTags(color, plan).SequenceEqual(["@texture:color", "@texture:bc1", "@texture:256x256"]), "import tags: usage, format, size");
        TextureSettings alphaColor = color with { Alpha = TextureAlpha.Keep };
        Check(TextureFormats.ImportTags(alphaColor, TextureFormats.Plan(alphaColor, 64, 32, true)).SequenceEqual(["@texture:color", "@texture:bc3", "@texture:64x32", "@texture:alpha"]), "import tags include alpha when kept");
        TextureSettings normal = color with { Type = TextureUsage.Normal, Format = TextureCompression.Uncompressed };
        Check(TextureFormats.ImportTags(normal, TextureFormats.Plan(normal, 30, 30, true)).SequenceEqual(["@texture:normal", "@texture:rgba8", "@texture:30x30"]), "import tags of an uncompressed normal map");

        System.Text.Json.Nodes.JsonObject process = new() { ["mipmaps"] = false, ["custom"] = 1 };
        TextureSettings legacy = TextureSettings.From(process);
        Check(legacy.MipFilter == TextureMipFilter.None, "old mipmaps flag is read");
        legacy.WriteTo(process);
        Check(process["mipmaps"] is null && process["custom"] is not null && TextureSettings.From(process) == legacy, "settings round trip and drop the old flag");
        Check(new TextureSettings().WithText("format=uncompressed,type=normal,flipGreen=true,mipFilter=none") is { Format: TextureCompression.Uncompressed, Type: TextureUsage.Normal, FlipGreen: true, MipFilter: TextureMipFilter.None }, "text settings parse");

        Check(new TextureSettings().FromProfile && new TextureSettings().WithText("scale=half") is { FromProfile: false, Format: TextureCompression.BC, Scale: TextureScale.Half }, "standard with a scale is BC of its own");
        Check(new TextureSettings().WithText("format=bc") is { FromProfile: false, Scale: TextureScale.None } own && own.WithText(string.Empty) == own, "BC at full size can be a texture's own setting");

        TextureImportDraft draft = new(color);
        draft.Draft = color with { Type = TextureUsage.Normal };
        Check(draft.IsDirty, "editing makes the draft dirty");
        draft.Revert();
        Check(!draft.IsDirty && draft.Draft == color, "revert restores the saved settings");
        draft.Draft = color with { Quality = TextureQuality.High };
        draft.MarkApplied();
        Check(!draft.IsDirty && draft.Saved.Quality == TextureQuality.High, "apply makes the draft the saved state");

        const int size = 32;
        byte[] rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int i = (y * size + x) * 4;
                rgba[i] = (byte)(x * 255 / (size - 1));
                rgba[i + 1] = (byte)(y * 255 / (size - 1));
                rgba[i + 2] = (byte)((x + y) * 255 / (2 * size - 2));
                rgba[i + 3] = (byte)(255 - x * 255 / (size - 1));
            }
        DecodedImage image = new(size, size, rgba);
        byte[] opaque = (byte[])rgba.Clone();
        for (int i = 3; i < opaque.Length; i += 4)
            opaque[i] = 255;

        foreach ((TextureSettings settings, DecodedImage source, TextureHardwareFormat format, int channels) in new[]
        {
            (color, new DecodedImage(size, size, opaque), TextureHardwareFormat.BC1, 3),
            (color, image, TextureHardwareFormat.BC3, 4),
            (color with { Type = TextureUsage.Normal, MipFilter = TextureMipFilter.None }, new DecodedImage(size, size, opaque), TextureHardwareFormat.BC5, 0),
        })
        {
            TextureBytes(settings, source, out ChunkData header, out ChunkData pixels);
            Check(pixels.Extra == (ulong)format, $"{format} is recorded in TXPX");
            TextureBuildPlan expected = TextureFormats.Plan(settings, size, size, TextureFormats.HasAlpha(source.Pixels));
            Check(pixels.Data.Length == expected.ByteSize && BitConverter.ToInt32(header.Data, 8) == expected.MipCount, $"{format} size and mip count");
            if (channels > 0)
            {
                double error = BlockError(format, pixels.Data, source.Pixels, size, size, channels);
                Check(error < 8.0, $"{format} average error {error:F2}");
            }
        }

        byte[] gray = new byte[size * size * 4];
        for (int i = 0; i < gray.Length; i += 4)
        {
            gray[i] = gray[i + 1] = gray[i + 2] = (byte)((i / 4 % size) * 255 / (size - 1));
            gray[i + 3] = 255;
        }
        TextureBytes(color with { Type = TextureUsage.Luminance, MipFilter = TextureMipFilter.None }, new DecodedImage(size, size, gray), out _, out ChunkData luminance);
        TextureBytes(color with { Type = TextureUsage.Luminance, Format = TextureCompression.Uncompressed, MipFilter = TextureMipFilter.None }, new DecodedImage(size, size, gray), out _, out ChunkData luminanceReference);
        double luminanceError = BlockError(TextureHardwareFormat.BC4, luminance.Data, luminanceReference.Data, size, size, 1);
        Check(luminance.Extra == (ulong)TextureHardwareFormat.BC4 && luminanceError < 6.0, $"BC4 average error {luminanceError:F2}");

        byte[] normals = new byte[8 * 8 * 4];
        for (int i = 0; i < normals.Length; i += 4)
        {
            bool left = (i / 4 % 8) < 4;
            normals[i] = left ? (byte)217 : (byte)38;
            normals[i + 1] = 128;
            normals[i + 2] = 217;
            normals[i + 3] = 255;
        }
        TextureBytes(color with { Type = TextureUsage.Normal, Format = TextureCompression.Uncompressed }, new DecodedImage(8, 8, normals), out _, out ChunkData normalPixels);
        int offset = normalPixels.Data.Length - 4;
        Vector3 last = V(normalPixels.Data[offset] / 255.0f * 2.0f - 1.0f, normalPixels.Data[offset + 1] / 255.0f * 2.0f - 1.0f, normalPixels.Data[offset + 2] / 255.0f * 2.0f - 1.0f);
        Near(last.Length(), 1.0, 0.02);
    }

    private static void TestAssetMetaMigration()
    {
        string root = Path.Combine(Path.GetTempPath(), "xge-meta-migration-" + Guid.NewGuid().ToString("N"));
        try
        {
            string folder = Path.Combine(root, "Models");
            Directory.CreateDirectory(folder);
            const string g1 = "11111111111111111111111111111111";
            const string g2 = "22222222222222222222222222222222";
            string V1(string guid) => $"{{ \"version\": 1, \"guid\": \"{guid}\", \"tags\": [\"a\"], \"importer\": {{ \"scale\": 2 }}, \"custom\": true }}";
            File.WriteAllText(Path.Combine(folder, "dog.fbx.xgm"), V1(g1));
            File.WriteAllText(Path.Combine(folder, "same.png.xgm"), V1(g1));
            File.WriteAllText(Path.Combine(folder, "same.png.xmd"), V1(g1));
            File.WriteAllText(Path.Combine(folder, "clash.png.xgm"), V1(g1));
            File.WriteAllText(Path.Combine(folder, "clash.png.xmd"), V1(g2));
            File.WriteAllText(Path.Combine(folder, "broken.png.xgm"), "{ not json");

            AssetMetaMigrationResult result = AssetMetaMigration.Run(root);
            Check(result.Migrated == 2 && result.Unreadable == 1 && result.Problems.Count == 1, $"migration counts {result.Migrated}/{result.Unreadable}/{result.Problems.Count}");
            AssetMeta dog = AssetMeta.Read(Path.Combine(folder, "dog.fbx.xmd"));
            Check(!File.Exists(Path.Combine(folder, "dog.fbx.xgm")) && dog.Guid == g1 && dog.Tags.SequenceEqual(["a"]), "GUID and tags survive migration");
            Check(dog.Version == AssetMeta.CurrentVersion && dog.ImportSettings["scale"]!.GetValue<int>() == 2 && dog.ProcessSettings.Count == 0, "settings move into import");
            Check(dog.ToJSON().Contains("\"custom\": true"), "unknown keys survive migration");
            Check(!File.Exists(Path.Combine(folder, "same.png.xgm")), "repeated run removes a finished legacy file");
            Check(File.Exists(Path.Combine(folder, "clash.png.xgm")) && AssetMeta.Read(Path.Combine(folder, "clash.png.xmd")).Guid == g2, "conflict leaves both files");
            Check(File.ReadAllText(Path.Combine(folder, "broken.png.xmd")) == "{ not json", "unreadable meta moves unchanged");
            Check(AssetMetaMigration.Run(root) is { Migrated: 0, Unreadable: 0 }, "second run has nothing to do");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    // ------------------------------------------------------------
    // Tool selections and drivers
    // ------------------------------------------------------------
    private sealed class CountingDriver : IToolDriver
    {
        public CountingDriver(object key) => Key = key;
        public object Key { get; }
        public bool Dirty;
        public int Applied;
        public bool Disposed;
        public bool HasPendingChanges => Dirty;
        public void Apply() { Applied++; Dirty = false; }
        public void Revert() => Dirty = false;
        public void Dispose() => Disposed = true;
    }

    private sealed class ItemTool : ITool
    {
        public readonly List<CountingDriver> Created = new();
        public int Asked;
        public ToolUsability OnSelectItems(object[] selection)
        {
            Asked++;
            return selection.OfType<string>().Any() ? ToolUsability.Usable : ToolUsability.NotApplicable;
        }
        public object? DriverKey(ToolSelection selection) => selection.Last<string>();
        public IToolDriver? CreateDriver(ToolSelection selection)
        {
            CountingDriver driver = new(selection.Last<string>()!);
            Created.Add(driver);
            return driver;
        }
    }

    private sealed class WholeTool : ITool
    {
        public readonly List<CountingDriver> Created = new();
        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;
        public IToolDriver? CreateDriver(ToolSelection selection)
        {
            CountingDriver driver = new(selection);
            Created.Add(driver);
            return driver;
        }
    }

    private sealed class ThrowingTool : ITool
    {
        public ToolUsability OnSelectItems(object[] selection) => throw new InvalidOperationException("usability");
        public IToolDriver? CreateDriver(ToolSelection selection) => throw new InvalidOperationException("driver");
    }

    private sealed class CountingState : IDisposable
    {
        public int Value;
        public bool Disposed;
        public void Dispose() => Disposed = true;
    }

    private static void TestToolSelection()
    {
        List<Exception> errors = new();
        ToolSelection.ErrorHandler = errors.Add;
        try
        {
            ItemTool item = new();
            WholeTool whole = new();

            ToolSelection a = new(["A"]);
            Check(item.Created.Count == 0, "drivers are created lazily");
            CountingDriver driverA = (CountingDriver)a.DriverFor(item)!;
            Check(ReferenceEquals(a.DriverFor(item), driverA) && item.Created.Count == 1, "one driver per tool and key");
            Check(a.Usability(item) == ToolUsability.Usable && a.Usability(item) == ToolUsability.Usable && item.Asked == 1, "usability is asked once");
            CountingDriver wholeA = (CountingDriver)a.DriverFor(whole)!;

            ToolSelection ab = a.Next(["A", 7]);
            a.Release();
            Check(!driverA.Disposed && wholeA.Disposed, "A -> A+7 keeps the item driver and drops the whole-selection one");
            Check(ReferenceEquals(ab.DriverFor(item), driverA) && item.Created.Count == 1, "carried driver is reused, not created again");
            CountingDriver wholeAB = (CountingDriver)ab.DriverFor(whole)!;
            Check(!ReferenceEquals(wholeAB, wholeA) && whole.Created.Count == 2, "whole-selection driver is rebuilt on every change");

            ToolSelection abb = ab.Next(["A", 7, "B"]);
            ab.Release();
            CountingDriver driverB = (CountingDriver)abb.DriverFor(item)!;
            Check(driverB.Key.Equals("B") && !driverA.Disposed, "a new active item gets its own driver, the old one stays while selected");
            Check(abb.Drivers.Count() == 2, "both item drivers are listed");

            driverA.Dirty = true;
            Check(abb.HasPendingChanges, "pending changes are seen");
            Check(abb.PendingOnDeselect(["A", "C"]).Count == 0, "keeping A loses nothing");
            Check(abb.PendingOnDeselect(["B"]).SequenceEqual([driverA]), "deselecting A would lose its draft");

            abb.Retain();
            ToolSelection b = abb.Next(["B"]);
            abb.Release();
            Check(!driverA.Disposed && !abb.IsReleased, "a retained (locked) selection keeps deselected drivers");
            Check(abb.HasPendingChanges && ReferenceEquals(abb.DriverFor(item), driverB), "the locked selection still works");
            foreach (IToolDriver driver in abb.PendingOnDeselect(b.Objects))
                driver.Apply();
            Check(driverA.Applied == 1 && !abb.HasPendingChanges, "pending drivers apply through the selection");
            abb.Release();
            Check(driverA.Disposed && !driverB.Disposed && abb.IsReleased, "the last release disposes only the drivers nobody else holds");
            Check(abb.DriverFor(item) is null, "a released selection makes no drivers");

            b.Release();
            Check(driverB.Disposed, "releasing the last selection disposes the rest");

            ToolSelection empty = new(Array.Empty<object>());
            Check(empty.DriverFor(item) is null && item.Created.Count == 2, "no key, no driver");
            Check(empty.Usability(item) == ToolUsability.NotApplicable, "usability comes from the tool");
            empty.Release();

            ThrowingTool throwing = new();
            ToolSelection t = new(["X"]);
            Check(t.Usability(throwing) == ToolUsability.NotApplicable && t.DriverFor(throwing) is null && errors.Count == 2, "tool exceptions are reported, not thrown");
            t.Release();

            ToolView view = new();
            CountingState first = view.State<CountingState>();
            first.Value = 3;
            CountingState scoped = view.Scope("tool").State<CountingState>();
            Check(ReferenceEquals(view.State<CountingState>(), first) && !ReferenceEquals(scoped, first) && scoped.Value == 0, "view scopes keep separate state");
            Check(ReferenceEquals(view.Scope("tool").State<CountingState>(), scoped), "a scope is kept per key");
            view.Dispose();
            Check(first.Disposed && scoped.Disposed, "disposing a view disposes its states and scopes");
        }
        finally
        {
            ToolSelection.ErrorHandler = null;
        }
    }
}
