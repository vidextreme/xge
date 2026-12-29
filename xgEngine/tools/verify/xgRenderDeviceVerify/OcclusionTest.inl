// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Part of main.cpp: the built-in Ambient Occlusion feature (xg.AmbientOcclusion) in the renderer's own pipelines: what it darkens, what it
// leaves alone, its settings, and the gap Before Lighting it runs in.

    // The settings block of xg.AmbientOcclusion.
    struct OcclusionSettings
    {
        float Intensity = 1.0f;
        float Radius = 0.6f;
        float Contrast = 1.5f;
        float DirectLight = 0.0f;
        float FalloffStart = 0.2f;
        float FalloffDistance = 1.5f;
        float Hardness = 20.0f;
        float Bias = 0.01f;
        int32_t Samples = 16;
        int32_t HalfResolution = 0;
        float BounceLight = 0.0f;
        float BounceRadius = 2.0f;
    };

    // The pipeline that runs are drawn with when they don't name one.
    const char* _occlusionBase = "xg.Deferred";

    struct OcclusionRun
    {
        const char* Label;
        const char* Base = _occlusionBase;
        bool Feature = true;
        float Ambient = 0.6f;
        float Sun = 0.0f;
        float Orthographic = 0.0f;
        OcclusionSettings Settings;
        bool Enabled = true;
        Vec3 Eye = Vec3(0.3f, 2.2f, -1.5f);
        Vec3 Target = Vec3(0.0f, 0.7f, 4.5f);
        ShaderPassTags Tags = ShaderPassTags::Default;
        // Without its G-buffer stage a shader counts as one with a vertex stage of its own.
        bool GBuffer = true;
        RenderViewDebugMode Debug = RenderViewDebugMode::None;
        // A mood zone that turns the occlusion off: how much of it applies everywhere, or a ball of ZoneRadius around ZoneCenter that
        // blends over 2 m.
        float ZoneWeight = 0.0f;
        float ZoneRadius = 0.0f;
        Vec3 ZoneCenter = Vec3();
        // A red wall and a green box, and the picture without a tonemap.
        bool Colors = false;
        bool Fog = false;
    };

    const Vec3 OcclusionColors[4] = { Vec3(0.8f, 0.8f, 0.8f), Vec3(0.8f, 0.1f, 0.1f), Vec3(0.1f, 0.7f, 0.1f), Vec3(0.8f, 0.8f, 0.8f) };

    // A floor with a wall, a box standing on it and one floating over it.
    std::vector<SolidBox> OcclusionBoxes()
    {
        return {
            MakeBox(Vec3(0.0f, -0.5f, 5.0f), Vec3(40.0f, 1.0f, 40.0f), Vec3()),
            MakeBox(Vec3(0.0f, 2.0f, 6.5f), Vec3(9.0f, 5.0f, 1.0f), Vec3()),
            MakeBox(Vec3(-1.4f, 0.5f, 4.0f), Vec3(1.0f, 1.0f, 1.0f), Vec3(0.0f, 0.5f, 0.0f)),
            MakeBox(Vec3(1.5f, 0.75f, 3.8f), Vec3(1.2f, 1.0f, 1.2f), Vec3(0.0f, 0.3f, 0.0f)),
        };
    }

    template <typename DeviceType, typename... Arguments>
    std::vector<uint8_t> DrawOcclusion(const char* name, const OcclusionRun& run, Arguments&&... arguments)
    {
        _putenv_s("XG_RENDER_OCCLUSION", "1");
        _putenv_s("XG_RENDER_MESHLETS", "0");
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return {};
        MaterialDesc desc = {};
        desc.Shader = CreateSurface(renderer, run.Tags, run.GBuffer);
        desc.Params[0] = desc.Params[1] = desc.Params[2] = 0.8f;
        const uint64_t material = renderer.CreateMaterial(&desc);
        uint64_t materials[4] = { material, material, material, material };
        for (int i = 0; i < 4 && run.Colors; ++i)
        {
            desc.Params[0] = OcclusionColors[i].x;
            desc.Params[1] = OcclusionColors[i].y;
            desc.Params[2] = OcclusionColors[i].z;
            materials[i] = renderer.CreateMaterial(&desc);
        }
        const uint64_t box = CreateBox(renderer, run.Colors);
        const uint64_t view = renderer.CreateRenderView(ShadowWidth, ShadowHeight);
        renderer.SetRenderViewFlags(view, RenderViewFlags::PlayerView);
        XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, run.Base));
        if (run.Orthographic > 0.0f)
            renderer.SetRenderViewProjection(view, run.Orthographic);
        const std::vector<SolidBox> boxes = OcclusionBoxes();
        std::vector<SceneDraw> draws(boxes.size());
        for (size_t i = 0; i < draws.size(); ++i)
        {
            draws[i].Mesh = box;
            draws[i].Material = materials[i & 3];
            std::memcpy(draws[i].World, boxes[i].World, sizeof(draws[i].World));
        }
        renderer.SetSceneDraws(draws.data(), static_cast<uint32_t>(draws.size()));
        SceneLight lights[2] = {};
        lights[0].Type = LightType::Ambient;
        lights[0].Color[0] = lights[0].Color[1] = lights[0].Color[2] = run.Ambient;
        lights[1].Type = LightType::Directional;
        lights[1].Direction[0] = 0.4f;
        lights[1].Direction[1] = -0.8f;
        lights[1].Direction[2] = 0.45f;
        lights[1].Color[0] = lights[1].Color[1] = lights[1].Color[2] = run.Sun;
        renderer.SetSceneLights(lights, 2);
        if (run.Feature)
        {
            const uint64_t type = renderer.FindRenderFeatureType("xg.AmbientOcclusion");
            XG_CHECK(type != 0);
            XG_RenderFeatureDesc feature = {};
            feature.Size = sizeof(feature);
            feature.Gap = XG_RenderGapDefault;
            feature.Settings = &run.Settings;
            feature.SettingsSize = sizeof(run.Settings);
            const uint64_t added = renderer.AddRenderFeature(XG_RenderBuiltinOwner, type, &feature);
            XG_CHECK(added != 0);
            renderer.SetRenderFeatureEnabled(added, run.Enabled);
        }
        if (run.ZoneWeight > 0.0f)
        {
            const RenderMoodOverride none = { "xg.AmbientOcclusion", "Intensity", { 0.0f } };
            RenderMoodDesc mood = {};
            mood.Size = sizeof(mood);
            mood.OverrideCount = 1;
            mood.Overrides = &none;
            SceneMoodZone zone = {};
            zone.Mood = renderer.CreateRenderMood(&mood);
            XG_CHECK(zone.Mood != 0);
            zone.Shape = run.ZoneRadius > 0.0f ? MoodZoneShape::Sphere : MoodZoneShape::Global;
            zone.Weight = run.ZoneWeight;
            zone.BlendDistance = 2.0f;
            zone.Center[0] = run.ZoneCenter.x;
            zone.Center[1] = run.ZoneCenter.y;
            zone.Center[2] = run.ZoneCenter.z;
            zone.Extents[0] = zone.Extents[1] = zone.Extents[2] = run.ZoneRadius;
            zone.Axes[0] = zone.Axes[4] = zone.Axes[8] = 1.0f;
            zone.Layer = MoodLayer::Zone;
            renderer.SetSceneMoodZones(&zone, 1);
        }
        if (run.Colors)
        {
            const RenderMoodOverride values[] = { { "xg.OutputTransform", "Tonemap", { 3.0f } }, { "xg.Environment", "Fog", { run.Fog ? 1.0f : 0.0f } },
                { "xg.Environment", "FogColor", { 0.2f, 0.25f, 0.3f, 1.0f } }, { "xg.Environment", "FogStart", { 1.0f } }, { "xg.Environment", "FogDensity", { 0.1f } },
                { "xg.Environment", "AmbientIntensity", { 0.0f } } };
            RenderMoodDesc mood = {};
            mood.Size = sizeof(mood);
            mood.OverrideCount = static_cast<uint32_t>(std::size(values));
            mood.Overrides = values;
            SceneMoodZone zone = {};
            zone.Mood = renderer.CreateRenderMood(&mood);
            zone.Shape = MoodZoneShape::Global;
            zone.Weight = 1.0f;
            zone.Axes[0] = zone.Axes[4] = zone.Axes[8] = 1.0f;
            zone.Layer = MoodLayer::Project;
            renderer.SetSceneMoodZones(&zone, 1);
        }
        if (run.Debug != RenderViewDebugMode::None)
        {
            RenderViewDebug debug = { sizeof(RenderViewDebug), static_cast<uint32_t>(run.Debug), 0, 0 };
            renderer.SetRenderViewDebug(view, &debug);
        }
        RenderViewCamera camera = {};
        camera.Eye = run.Eye;
        camera.Target = run.Target;
        camera.Up = Vec3(0.0f, 1.0f, 0.0f);
        camera.FovY = 0.9f;
        camera.NearZ = 0.1f;
        camera.FarZ = 200.0f;
        camera.ClearColor = Color(0.1f, 0.2f, 0.3f, 1.0f);
        renderer.SetRenderViewCamera(view, &camera);
        std::vector<uint8_t> pixels(static_cast<size_t>(ShadowWidth) * ShadowHeight * 4);
        for (int frame = 0; frame < 3; ++frame)
        {
            renderer.SubmitUI(nullptr);
            renderer.Render();
        }
        XG_CHECK(renderer.ReadRenderView(view, pixels.data(), pixels.size()));
        SavePicture(name, run.Label, run.Base + 3, pixels.data());
        return pixels;
    }

    uint64_t HashOf(const std::vector<uint8_t>& pixels)
    {
        uint64_t hash = 14695981039346656037ull;
        for (uint8_t value : pixels)
            hash = (hash ^ value) * 1099511628211ull;
        return hash;
    }

    // A feature type that only checks where it may go: it has no passes.
    struct GapProbe
    {
        static int32_t Setup(void* user, const XG_RenderSetupApi*, XG_RenderSetupContext*)
        {
            ++*static_cast<uint32_t*>(user);
            return 0;
        }
    };

    // The gap Before Lighting: types that name no gaps stay out of it, it runs before the others, and a stage preview cut follows that order.
    template <typename DeviceType, typename... Arguments>
    void TestLightingGap(const char* name, Arguments&&... arguments)
    {
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        XG_CHECK(renderer.Initialize(window));
        for (const char* base : { "xg.Forward", "xg.Deferred" })
        {
            XG_RenderPipelineEntry entries[48] = {};
            for (XG_RenderPipelineEntry& entry : entries)
                entry.Size = sizeof(entry);
            const uint32_t count = renderer.GetRenderBasePipelineLayout(base, entries, 48);
            std::vector<uint32_t> gaps;
            for (uint32_t i = 0; i < (std::min)(count, 48u); ++i)
                if (entries[i].Kind == XG_RenderPipelineGap)
                    gaps.push_back(entries[i].Gap);
            const std::vector<uint32_t> expected = { XG_RenderGapBeforeLighting, XG_RenderGapAfterOpaque, XG_RenderGapBeforePost, XG_RenderGapAfterPost, XG_RenderGapOverlay };
            XG_CHECK(gaps == expected);
            for (size_t i = 1; i < gaps.size(); ++i)
                XG_CHECK(XG_RenderGapRunOrder(gaps[i - 1]) < XG_RenderGapRunOrder(gaps[i]));
        }
        XG_RenderFeatureTypeDesc type = {};
        type.Size = sizeof(type);
        type.Setup = &GapProbe::Setup;
        type.Id = "test.Anywhere";
        const uint64_t anywhere = renderer.RegisterRenderFeatureType(7, &type);
        type.Id = "test.Both";
        type.AllowedGaps = (1u << XG_RenderGapBeforeLighting) | (1u << XG_RenderGapAfterOpaque);
        const uint64_t both = renderer.RegisterRenderFeatureType(7, &type);
        type.Id = "test.Wrong";
        type.AllowedGaps = 0;
        type.DefaultGap = XG_RenderGapBeforeLighting;
        const int errors = _problems;
        XG_CHECK(anywhere && both && renderer.RegisterRenderFeatureType(7, &type) == 0);
        uint32_t runs[2] = {};
        XG_RenderFeatureDesc feature = {};
        feature.Size = sizeof(feature);
        feature.Gap = XG_RenderGapBeforeLighting;
        feature.User = &runs[0];
        XG_CHECK(renderer.AddRenderFeature(7, anywhere, &feature) == 0);
        _problems = errors;
        feature.Gap = XG_RenderGapAfterOpaque;
        const uint64_t late = renderer.AddRenderFeature(7, both, &feature);
        feature.Gap = XG_RenderGapBeforeLighting;
        feature.User = &runs[1];
        feature.Name = "early";
        const uint64_t early = renderer.AddRenderFeature(7, both, &feature);
        XG_RenderFeatureInfo infos[2] = {};
        infos[0].Size = infos[1].Size = sizeof(infos[0]);
        XG_CHECK(late && early && renderer.GetRenderFeatures(infos, 2) == 2 && infos[0].Feature == early && infos[1].Feature == late);
        const uint64_t view = renderer.CreateRenderView(64, 64);
        RenderViewCamera camera = {};
        camera.Target = Vec3(0.0f, 0.0f, 1.0f);
        camera.Up = Vec3(0.0f, 1.0f, 0.0f);
        camera.FovY = 1.0f;
        camera.NearZ = 0.1f;
        camera.FarZ = 10.0f;
        renderer.SetRenderViewCamera(view, &camera);
        const uint32_t wanted[4][2] = { { 1, 1 }, { 0, 1 }, { 1, 1 }, { 0, 1 } };
        const std::pair<uint64_t, uint32_t> cuts[4] = { { 0, 0 }, { late, 1 }, { late, 2 }, { early, 2 } };
        for (int i = 0; i < 4; ++i)
        {
            renderer.SetRenderViewStage(view, cuts[i].first, cuts[i].second);
            runs[0] = runs[1] = 0;
            renderer.SubmitUI(nullptr);
            renderer.Render();
            std::vector<uint8_t> pixels(64 * 64 * 4);
            renderer.ReadRenderView(view, pixels.data(), pixels.size());
            XG_CHECK(runs[0] == wanted[i][0] && runs[1] == wanted[i][1]);
        }
    }

    // How far the light a picture kept is from what 128 rays per pixel find, over the open pixels (rays: more than 0.95), those of them along the
    // picture's edges, and the others, and how dark both are on average there.
    struct OcclusionError
    {
        uint32_t OpenPixels = 0;
        float Open = 0.0f;
        float Edge = 0.0f;
        float Dark = 0.0f;
        float Kept = 0.0f;
        float Traced = 0.0f;
    };

    OcclusionError CompareWithRays(const std::vector<uint8_t>& on, const std::vector<uint8_t>& off, const OcclusionRun& run)
    {
        const std::vector<SolidBox> boxes = OcclusionBoxes();
        const float flat = run.Orthographic;
        const Vec3 forward = Normalize(run.Target - run.Eye);
        const Vec3 right = Normalize(Cross(Vec3(0.0f, 1.0f, 0.0f), forward));
        const Vec3 up = Cross(forward, right);
        const float aspect = static_cast<float>(ShadowWidth) / static_cast<float>(ShadowHeight);
        const float reach = flat > 0.0f ? flat : std::tan(0.45f);
        std::mt19937 random(3);
        std::uniform_real_distribution<float> unit(0.0f, 1.0f);
        OcclusionError error;
        uint32_t open = 0, edge = 0, dark = 0;
        for (uint32_t y = 1; y < ShadowHeight; y += 4)
            for (uint32_t x = 1; x < ShadowWidth; x += 4)
            {
                const Vec3 aside = right * (((static_cast<float>(x) + 0.5f) / static_cast<float>(ShadowWidth) * 2.0f - 1.0f) * reach * aspect)
                    + up * ((1.0f - (static_cast<float>(y) + 0.5f) / static_cast<float>(ShadowHeight) * 2.0f) * reach);
                const Vec3 from = flat > 0.0f ? run.Eye + aside : run.Eye;
                const Vec3 to = flat > 0.0f ? forward : forward + aside;
                Vec3 normal;
                const float hit = CastRay(boxes, false, from, to, &normal);
                const size_t at = (static_cast<size_t>(y) * ShadowWidth + x) * 4;
                if (hit > 1e29f || off[at] == 0)
                    continue;
                const Vec3 point = from + to * hit + normal * 0.002f;
                float blocked = 0.0f;
                for (int i = 0; i < 128; ++i)
                {
                    const float turn = unit(random) * 6.2831853f;
                    const float z = unit(random) * 2.0f - 1.0f;
                    const float across = std::sqrt(1.0f - z * z);
                    const float t = CastRay(boxes, false, point, Normalize(normal * 1.0001f + Vec3(across * std::cos(turn), across * std::sin(turn), z))) / run.Settings.Radius;
                    blocked += t < 1.0f ? 1.0f - t * t : 0.0f;
                }
                const float traced = 1.0f - blocked / 128.0f;
                const float kept = FromScreen(on[at]) / FromScreen(off[at]);
                if (traced > 0.95f)
                {
                    error.Open += std::fabs(kept - traced);
                    ++open;
                    if (y < 8 || y + 8 >= ShadowHeight || x < 8 || x + 8 >= ShadowWidth)
                    {
                        error.Edge += std::fabs(kept - traced);
                        ++edge;
                    }
                    continue;
                }
                error.Dark += std::fabs(kept - traced);
                error.Kept += kept;
                error.Traced += traced;
                ++dark;
            }
        error.OpenPixels = open;
        error.Open /= static_cast<float>((std::max)(open, 1u));
        error.Edge /= static_cast<float>((std::max)(edge, 1u));
        for (float* sum : { &error.Dark, &error.Kept, &error.Traced })
            *sum /= static_cast<float>((std::max)(dark, 1u));
        return error;
    }

    // The bounce light a picture got and what 256 rays per pixel find, per color, summed over the picture: all of it, and only what
    // surfaces in the picture send.
    struct BounceSums
    {
        double Got[3] = {};
        double Traced[3] = {};
        double Seen[3] = {};
        // How far each pixel is from its traced light, against that light.
        double Off = 0.0;
        uint32_t Pixels = 0;
    };

    BounceSums CompareBounce(const std::vector<uint8_t>& on, const std::vector<uint8_t>& off, const OcclusionRun& run)
    {
        const std::vector<SolidBox> boxes = OcclusionBoxes();
        const float flat = run.Orthographic;
        const Vec3 forward = Normalize(run.Target - run.Eye);
        const Vec3 right = Normalize(Cross(Vec3(0.0f, 1.0f, 0.0f), forward));
        const Vec3 up = Cross(forward, right);
        const float aspect = static_cast<float>(ShadowWidth) / static_cast<float>(ShadowHeight);
        const float reach = flat > 0.0f ? flat : std::tan(0.45f);
        const Vec3 sun = Normalize(Vec3(-0.4f, 0.8f, -0.45f));
        const auto nearest = [&](const Vec3& from, const Vec3& to, Vec3& normal, int& which) {
            float hit = 1e30f;
            for (int i = 0; i < 4; ++i)
            {
                Vec3 side;
                const float t = CastRay({ boxes[static_cast<size_t>(i)] }, false, from, to, &side);
                if (t < hit)
                {
                    hit = t;
                    normal = side;
                    which = i;
                }
            }
            return hit;
        };
        const uint32_t rows = ShadowHeight / 8;
        std::vector<BounceSums> parts(rows);
        std::vector<std::thread> threads;
        std::atomic<uint32_t> next = 0;
        for (unsigned thread = 0; thread < 8; ++thread)
            threads.emplace_back([&] {
                for (uint32_t row = next++; row < rows; row = next++)
                {
                    std::mt19937 random(row + 1);
                    std::uniform_real_distribution<float> unit(0.0f, 1.0f);
                    BounceSums& sums = parts[row];
                    const uint32_t y = row * 8 + 3;
                    for (uint32_t x = 3; x < ShadowWidth; x += 8)
                    {
                        const Vec3 aside = right * (((static_cast<float>(x) + 0.5f) / static_cast<float>(ShadowWidth) * 2.0f - 1.0f) * reach * aspect)
                            + up * ((1.0f - (static_cast<float>(y) + 0.5f) / static_cast<float>(ShadowHeight) * 2.0f) * reach);
                        const Vec3 from = flat > 0.0f ? run.Eye + aside : run.Eye;
                        const Vec3 to = flat > 0.0f ? forward : forward + aside;
                        Vec3 normal;
                        int own = 0;
                        const float hit = nearest(from, to, normal, own);
                        if (hit > 1e29f)
                            continue;
                        const Vec3 point = from + to * hit + normal * 0.002f;
                        double all[3] = {}, seen[3] = {};
                        for (int i = 0; i < 256; ++i)
                        {
                            const float turn = unit(random) * 6.2831853f;
                            const float z = unit(random) * 2.0f - 1.0f;
                            const float across = std::sqrt(1.0f - z * z);
                            const Vec3 way = Normalize(normal * 1.0001f + Vec3(across * std::cos(turn), across * std::sin(turn), z));
                            Vec3 side;
                            int which = 0;
                            const float t = nearest(point, way, side, which);
                            if (t >= run.Settings.BounceRadius)
                                continue;
                            const Vec3 place = point + way * t + side * 0.002f;
                            const float toward = (std::max)(Dot(side, sun), 0.0f);
                            const float light = run.Ambient + (toward > 0.0f && CastRay(boxes, false, place, sun) > 1e29f ? run.Sun * toward : 0.0f);
                            const float share = t / run.Settings.BounceRadius;
                            const float fade = 1.0f - share * share * share * share;
                            const Vec3 back = place - run.Eye;
                            const float depth = Dot(back, forward);
                            const float wide = flat > 0.0f ? flat : reach * depth;
                            const Vec3 look = flat > 0.0f ? forward * -1.0f : back * -1.0f;
                            const bool shown = depth > 0.1f && std::fabs(Dot(back, right)) < wide * aspect && std::fabs(Dot(back, up)) < wide && Dot(side, look) > 0.0f
                                && CastRay(boxes, false, place, look) > (flat > 0.0f ? 1e29f : 0.99f);
                            const Vec3 color = OcclusionColors[which] * (light * fade * fade / 256.0f);
                            for (int c = 0; c < 3; ++c)
                            {
                                const double value = (&color.x)[c];
                                all[c] += value;
                                seen[c] += shown ? value : 0.0;
                            }
                        }
                        const size_t at = (static_cast<size_t>(y) * ShadowWidth + x) * 4;
                        double apart = 0.0, whole = 0.0;
                        for (int c = 0; c < 3; ++c)
                        {
                            const double albedo = (&OcclusionColors[own].x)[c];
                            const double got = FromScreen(on[at + static_cast<size_t>(c)]) - FromScreen(off[at + static_cast<size_t>(c)]);
                            sums.Got[c] += got;
                            sums.Traced[c] += all[c] * albedo;
                            sums.Seen[c] += seen[c] * albedo;
                            apart += std::fabs(got - seen[c] * albedo);
                            whole += seen[c] * albedo;
                        }
                        sums.Off += apart;
                        ++sums.Pixels;
                    }
                }
            });
        for (std::thread& thread : threads)
            thread.join();
        BounceSums sums;
        for (const BounceSums& part : parts)
        {
            for (int c = 0; c < 3; ++c)
            {
                sums.Got[c] += part.Got[c];
                sums.Traced[c] += part.Traced[c];
                sums.Seen[c] += part.Seen[c];
            }
            sums.Off += part.Off;
            sums.Pixels += part.Pixels;
        }
        return sums;
    }

    // The town in a forward view with ambient occlusion. The depth drawn before the lighting has to be the depth the lighting draws: with only
    // sunlight, which it doesn't darken, every frame is the picture without it. With ambient light no frame depends on occlusion
    // culling or on drawing by meshlet, with bounce light either, which a few frames have none of: no two faces in them face each other.
    template <typename DeviceType, typename... Arguments>
    void TestOcclusionTown(const char* name, Arguments&&... arguments)
    {
        const auto differ = [](const Pictures& a, const Pictures& b) {
            uint32_t different = 0;
            for (size_t i = 0; i < (std::min)(a.Hashes.size(), b.Hashes.size()); ++i)
                different += a.Hashes[i] == b.Hashes[i] ? 0 : 1;
            return a.Hashes.size() == PictureFrames && b.Hashes.size() == PictureFrames ? different : UINT32_MAX;
        };
        const auto draw = [&](const PictureOptions& options) { return DrawPictures<DeviceType>(name, options, arguments...); };
        for (const bool flat : { false, true })
        {
            PictureOptions options;
            options.Orthographic = flat;
            options.Balls = options.Meshlets = true;
            options.Lights = PictureLights::Sun;
            const Pictures plain = draw(options);
            options.AmbientOcclusion = true;
            const Pictures sunlit = draw(options);
            options.Lights = PictureLights::Ambient;
            const Pictures meshlets = draw(options);
            options.Meshlets = false;
            const Pictures whole = draw(options);
            options.AmbientOcclusion = false;
            const Pictures open = draw(options);
            options.AmbientOcclusion = true;
            options.Balls = false;
            const Pictures culled = draw(options);
            options.Occlusion = false;
            const Pictures all = draw(options);
            options.BounceLight = 1.0f;
            const Pictures bouncedAll = draw(options);
            options.Occlusion = true;
            const Pictures bounced = draw(options);
            options.Balls = true;
            const Pictures bouncedWhole = draw(options);
            options.Meshlets = true;
            const Pictures bouncedMeshlets = draw(options);
            std::printf("  town%s, bounce light: frames that differ: with and without occlusion culling %u, by meshlet and whole %u, with and without the bounce %u\n", flat ? " orthographic" : "",
                differ(bounced, bouncedAll), differ(bouncedMeshlets, bouncedWhole), differ(bounced, culled));
            XG_CHECK(differ(bounced, bouncedAll) == 0 && differ(bouncedMeshlets, bouncedWhole) == 0 && differ(bounced, culled) > 60);
            std::printf("  town%s: frames that differ: sunlight with and without %u, by meshlet and whole %u, with and without occlusion culling %u, ambient light with and without %u; by meshlet in %u\n",
                flat ? " orthographic" : "", differ(plain, sunlit), differ(meshlets, whole), differ(culled, all), differ(whole, open), meshlets.MeshletFrames);
            XG_CHECK(differ(plain, sunlit) == 0);
            XG_CHECK(differ(meshlets, whole) == 0);
            XG_CHECK(differ(culled, all) == 0);
            XG_CHECK(differ(whole, open) == PictureFrames);
            XG_CHECK(meshlets.MeshletFrames > 60 && culled.Occluded > 0 && all.Occluded == 0);
        }
    }

    // The parts of TestAmbientOcclusion in the pipeline of _occlusionBase.
    template <typename DeviceType, typename... Arguments>
    void TestOcclusionIn(const char* name, int only, Arguments&&... arguments)
    {
        const auto part = [only](int index) { return only < 0 || only == index; };
        const int problems = _problems;
        const auto draw = [&](const OcclusionRun& run) { return DrawOcclusion<DeviceType>(name, run, arguments...); };
        const auto count = [](const std::vector<uint8_t>& a, const std::vector<uint8_t>& b) {
            size_t different = 0;
            for (size_t i = 0; i < a.size() && i < b.size(); i += 4)
                different += a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2] ? 1 : 0;
            return a.size() == b.size() && !a.empty() ? different : SIZE_MAX;
        };
        // Places in the picture, by where the perspective camera of DrawOcclusion sees them: floor by the wall, floor by the standing box,
        // floor under the floating one's edge, open floor, open wall.
        const Vec3 places[5] = { Vec3(0.2f, 0.0f, 5.94f), Vec3(-1.4f, 0.0f, 3.4f), Vec3(1.45f, 0.0f, 3.25f), Vec3(0.0f, 0.0f, 1.6f), Vec3(0.2f, 1.9f, 6.0f) };
        const auto share = [&](const std::vector<uint8_t>& on, const std::vector<uint8_t>& off, float flat, int place) {
            const OcclusionRun usual = {};
            const Vec3 eye = usual.Eye;
            const Vec3 forward = Normalize(usual.Target - eye);
            const Vec3 right = Normalize(Cross(Vec3(0.0f, 1.0f, 0.0f), forward));
            const Vec3 up = Cross(forward, right);
            const Vec3 to = places[place] - eye;
            const float reach = flat > 0.0f ? flat : std::tan(0.45f) * Dot(to, forward);
            const float aspect = static_cast<float>(ShadowWidth) / static_cast<float>(ShadowHeight);
            const int x = static_cast<int>((Dot(to, right) / (reach * aspect) * 0.5f + 0.5f) * static_cast<float>(ShadowWidth));
            const int y = static_cast<int>((0.5f - Dot(to, up) / reach * 0.5f) * static_cast<float>(ShadowHeight));
            float sum[2] = {};
            for (int dy = -1; dy <= 1; ++dy)
                for (int dx = -1; dx <= 1; ++dx)
                {
                    const size_t at = (static_cast<size_t>(std::clamp(y + dy, 0, static_cast<int>(ShadowHeight) - 1)) * ShadowWidth + static_cast<size_t>(std::clamp(x + dx, 0, static_cast<int>(ShadowWidth) - 1))) * 4;
                    sum[0] += FromScreen(on[at]);
                    sum[1] += FromScreen(off[at]);
                }
            return sum[0] / (std::max)(sum[1], 1e-6f);
        };

        if (part(0) && std::strcmp(_occlusionBase, "xg.Forward") == 0)
            TestLightingGap<DeviceType>(name, arguments...);

        for (const float flat : { 0.0f, 3.0f })
        {
            if (!part(0))
                continue;
            OcclusionRun off = { "off" };
            off.Feature = false;
            off.Sun = 0.7f;
            off.Orthographic = flat;
            std::printf("  %s%s without the feature: %016llx\n", off.Base, flat > 0.0f ? " orthographic" : "", static_cast<unsigned long long>(HashOf(draw(off))));
        }

        std::vector<uint8_t> off[2];
        for (int i = 0; i < 2; ++i)
        {
            if (!(i == 0 ? part(1) || part(3) || part(4) || part(5) : part(1)))
                continue;
            OcclusionRun run = { "ambient" };
            run.Feature = false;
            run.Orthographic = i == 0 ? 0.0f : 3.0f;
            off[i] = draw(run);
        }
        OcclusionError errors;
        const auto show = [&](const OcclusionRun& run, float (&shares)[5]) {
            const std::vector<uint8_t> on = draw(run);
            const std::vector<uint8_t>& plain = off[run.Orthographic > 0.0f ? 1 : 0];
            if (on.empty())
                return on;
            for (int i = 0; i < 5; ++i)
                shares[i] = share(on, plain, run.Orthographic, i);
            std::printf("  %-18s light left: by the wall %.2f, by the box %.2f, under the floating box %.2f, open floor %.2f, open wall %.2f\n", run.Label, shares[0], shares[1],
                shares[2], shares[3], shares[4]);
            if (run.Settings.Intensity == 1.0f && run.Settings.Contrast == 1.5f)
            {
                const OcclusionError error = CompareWithRays(on, plain, run);
                std::printf("  %-18s against rays: open %.3f off, at the edges %.3f, darkened %.3f off (kept %.2f, rays %.2f)\n", "", error.Open, error.Edge,
                    error.Dark, error.Kept, error.Traced);
                errors = error;
            }
            return on;
        };
        const auto darkens = [&](const float (&s)[5]) { return s[0] < 0.8f && s[1] < 0.8f && s[2] < 0.95f && s[3] > 0.95f && s[4] > 0.95f && errors.Open < 0.02f && errors.Edge < 0.03f && errors.Dark < 0.14f; };

        float normal[5] = {}, other[5] = {};
        OcclusionRun run = { "ao" };
        std::vector<uint8_t> on;
        if (part(1) || part(3) || part(4) || part(5))
        {
            on = show(run, normal);
            XG_CHECK(darkens(normal));
        }
        if (part(1))
        {
            run.Label = "ao orthographic";
            run.Orthographic = 3.0f;
            show(run, other);
            XG_CHECK(darkens(other));
        }
        for (int i = 0; i < 3; ++i)
        {
            if (!part(2))
                continue;
            run = { i == 0 ? "ao above" : i == 1 ? "ao above, flat" : "ao along the floor" };
            run.Eye = i == 2 ? Vec3(-12.0f, 3.0f, -14.0f) : Vec3(-0.2f, 5.0f, -1.0f);
            run.Target = i == 2 ? Vec3(-12.0f, 2.75f, -13.0f) : Vec3(-0.2f, 0.0f, 1.0f);
            run.Orthographic = i == 0 ? 0.0f : 2.1f;
            OcclusionRun without = run;
            without.Label = "above";
            without.Feature = false;
            const OcclusionError error = CompareWithRays(draw(run), draw(without), run);
            std::printf("  %-18s against rays: %u open pixels %.3f off, at the edges %.3f, darkened %.3f off (kept %.2f, rays %.2f)\n", run.Label, error.OpenPixels, error.Open, error.Edge, error.Dark,
                error.Kept, error.Traced);
            XG_CHECK(error.OpenPixels > 1000 && error.Open < 0.02f && error.Edge < 0.03f && error.Dark < 0.14f);
        }
        if (part(3))
        {
            run = { "ao half size" };
            run.Settings.HalfResolution = 1;
            show(run, other);
            XG_CHECK(darkens(other) && std::fabs(other[0] - normal[0]) < 0.12f);
            run = { "ao 8 samples" };
            run.Settings.Samples = 8;
            show(run, other);
            XG_CHECK(darkens(other) && std::fabs(other[0] - normal[0]) < 0.08f);
        }
        if (part(4))
        {
            run = { "ao intensity 2" };
            run.Settings.Intensity = 2.0f;
            show(run, other);
            XG_CHECK(other[0] < normal[0] - 0.1f && other[1] < normal[1] - 0.1f);
            run = { "ao intensity 0.5" };
            run.Settings.Intensity = 0.5f;
            show(run, other);
            XG_CHECK(other[0] > normal[0] + 0.05f && other[0] < 0.99f);
            run = { "ao contrast 3" };
            run.Settings.Contrast = 3.0f;
            show(run, other);
            XG_CHECK(other[0] < normal[0] - 0.05f);
            run = { "ao radius 1.5" };
            run.Settings.Radius = 1.5f;
            const std::vector<uint8_t> wide = show(run, other);
            XG_CHECK(count(wide, off[0]) > count(on, off[0]) * 5 / 4);
        }
        const auto changes = [&](const char* label, float OcclusionSettings::* setting, float value) {
            OcclusionRun changed = { label };
            changed.Settings.*setting = value;
            float shares[5] = {};
            const size_t different = count(show(changed, shares), on);
            XG_CHECK(different > 500 && different != SIZE_MAX);
        };
        if (part(5))
        {
            changes("ao falloff start 0", &OcclusionSettings::FalloffStart, 0.0f);
            changes("ao falloff 0.3", &OcclusionSettings::FalloffDistance, 0.3f);
            changes("ao hardness 3", &OcclusionSettings::Hardness, 3.0f);
            changes("ao bias 0.1", &OcclusionSettings::Bias, 0.1f);
        }

        const auto same = [&](OcclusionRun with) {
            OcclusionRun without = with;
            without.Feature = false;
            without.Label = "without";
            const size_t different = count(draw(with), draw(without));
            std::printf("  %-18s %zu pixels changed\n", with.Label, different);
            return different == 0;
        };
        if (part(6))
        {
            run = { "sunlight alone" };
            run.Ambient = 0.0f;
            run.Sun = 0.7f;
            XG_CHECK(same(run));
            const std::vector<uint8_t> sun = draw(run);
            run.Label = "direct light 1";
            run.Settings.DirectLight = 1.0f;
            const std::vector<uint8_t> darkened = draw(run);
            std::printf("  %-18s light left by the box %.2f\n", run.Label, share(darkened, sun, 0.0f, 1));
            XG_CHECK(share(darkened, sun, 0.0f, 1) < 0.8f && share(darkened, sun, 0.0f, 3) > 0.95f);
        }
        if (part(7))
        {
            run = { "intensity 0" };
            run.Settings.Intensity = 0.0f;
            XG_CHECK(same(run));
            run = { "turned off" };
            run.Enabled = false;
            XG_CHECK(same(run));
        }
        if (part(9) && std::strcmp(_occlusionBase, "xg.Forward") == 0)
        {
            run = { "not in DepthOnly" };
            run.Tags = static_cast<ShaderPassTags>(static_cast<uint32_t>(ShaderPassTags::Forward) | static_cast<uint32_t>(ShaderPassTags::ShadowCaster));
            XG_CHECK(same(run));
            run = { "own vertex stage" };
            run.GBuffer = false;
            XG_CHECK(same(run));
            for (const float flat : { 0.0f, 3.0f })
            {
                run = { "both" };
                run.Orthographic = flat;
                const std::vector<uint8_t> forward = draw(run);
                run.Base = "xg.Deferred";
                const std::vector<uint8_t> deferred = draw(run);
                uint64_t sum = 0;
                size_t wrong = 0;
                for (size_t i = 0; i < forward.size() && i < deferred.size(); i += 4)
                {
                    const int apart = std::abs(static_cast<int>(forward[i]) - static_cast<int>(deferred[i]));
                    sum += static_cast<uint64_t>(apart);
                    wrong += apart > 16 ? 1 : 0;
                }
                const size_t pixels = forward.size() / 4;
                std::printf("  forward against deferred%s: %.3f of 255 apart on average, %zu of %zu pixels more than 16\n", flat > 0.0f ? " orthographic" : "",
                    static_cast<double>(sum) / static_cast<double>(pixels), wrong, pixels);
                XG_CHECK(!forward.empty() && forward.size() == deferred.size() && sum < pixels / 2 && wrong < pixels / 200);
            }
        }
        if (part(10))
        {
            run = { "lit" };
            const std::vector<uint8_t> lit = draw(run);
            run.Feature = false;
            const std::vector<uint8_t> plain = draw(run);
            run.Label = "view without";
            run.Debug = RenderViewDebugMode::AmbientOcclusion;
            const std::vector<uint8_t> white = draw(run);
            run.Feature = true;
            run.Label = "view";
            const std::vector<uint8_t> shown = draw(run);
            // What the neutral tonemap takes off colours of 0.08 to 0.76.
            const float shift = 0.04f;
            size_t surfaces = 0, open = 0, wrong = 0;
            for (size_t i = 0; i < shown.size(); i += 4)
            {
                if (white[i] == 0)
                    continue;
                ++surfaces;
                open += white[i] == 255 ? 1 : 0;
                wrong += std::fabs(static_cast<float>(shown[i]) / 255.0f - (FromScreen(lit[i]) + shift) / (FromScreen(plain[i]) + shift)) > 0.02f ? 1 : 0;
            }
            std::printf("  debug view: %zu pixels of surfaces, %zu of them white without the feature, %zu show another share than the lit picture lost\n", surfaces, open, wrong);
            XG_CHECK(surfaces > 50000 && open == surfaces && wrong == 0);

            float faded[3] = {};
            for (int i = 0; i < 3; ++i)
            {
                run = { i == 0 ? "zone 25 %" : i == 1 ? "zone 50 %" : "zone 100 %" };
                run.ZoneWeight = i == 0 ? 0.25f : i == 1 ? 0.5f : 1.0f;
                const std::vector<uint8_t> picture = draw(run);
                faded[i] = share(picture, plain, 0.0f, 0);
                XG_CHECK(i < 2 || count(picture, plain) == 0);
            }
            const float full = share(lit, plain, 0.0f, 0);
            std::printf("  mood zone with intensity 0, light left by the wall: outside %.2f, 25 %% %.2f, 50 %% %.2f, inside %.2f\n", full, faded[0], faded[1], faded[2]);
            XG_CHECK(std::fabs(faded[0] - (1.0f - 0.75f * (1.0f - full))) < 0.02f && std::fabs(faded[1] - (1.0f - 0.5f * (1.0f - full))) < 0.02f);

            float last = 0.0f;
            std::printf("  walking into a zone:");
            for (int step = 0; step <= 4; ++step)
            {
                run = { "walking" };
                run.ZoneWeight = 1.0f;
                run.ZoneRadius = 3.0f;
                run.ZoneCenter = run.Eye + Vec3(0.0f, 0.0f, -5.0f + 0.5f * static_cast<float>(step));
                const float left = share(draw(run), plain, 0.0f, 0);
                std::printf(" %.2f", left);
                XG_CHECK(step == 0 ? std::fabs(left - full) < 0.01f : left > last + 0.02f);
                last = left;
            }
            std::printf("\n");
            XG_CHECK(last == 1.0f);
        }
        if (part(11))
        {
            for (int i = 0; i < 4; ++i)
            {
                run = { i == 0 ? "bounce sunlit" : i == 1 ? "bounce ambient" : i == 2 ? "bounce flat" : "bounce wide" };
                run.Colors = true;
                run.Settings.Intensity = 0.0f;
                run.Ambient = i == 1 ? 0.6f : 0.1f;
                run.Sun = i == 1 ? 0.0f : 0.8f;
                run.Orthographic = i == 2 ? 3.0f : 0.0f;
                run.Settings.BounceRadius = i == 3 ? 5.0f : 2.0f;
                OcclusionRun without = run;
                without.Label = "bounce none";
                const std::vector<uint8_t> dark = draw(without);
                without.Feature = false;
                XG_CHECK(count(dark, draw(without)) == 0);
                run.Settings.BounceLight = 1.0f;
                const std::vector<uint8_t> lit = draw(run);
                const BounceSums sums = CompareBounce(lit, dark, run);
                const double got = sums.Got[0] + sums.Got[1] + sums.Got[2], seen = sums.Seen[0] + sums.Seen[1] + sums.Seen[2];
                std::printf("  %-15s against rays: red %.2f green %.2f blue %.2f of what the picture's surfaces send (%.2f of all), %.2f off per pixel\n", run.Label, sums.Got[0] / sums.Seen[0],
                    sums.Got[1] / sums.Seen[1], sums.Got[2] / sums.Seen[2], got / (sums.Traced[0] + sums.Traced[1] + sums.Traced[2]), sums.Off / seen);
                XG_CHECK(sums.Pixels > 2000 && got > seen * 0.7 && got < seen * 1.3 && sums.Off < seen * 0.5);
            }
        }
        if (part(12))
        {
            // The light added to the picture, summed.
            const auto added = [&](OcclusionRun with) {
                OcclusionRun without = with;
                without.Settings.BounceLight = 0.0f;
                without.Label = "bounce none";
                const std::vector<uint8_t> on = draw(with);
                const std::vector<uint8_t> dark = draw(without);
                double sum = 0.0;
                for (size_t i = 0; i < on.size(); ++i)
                    sum += i % 4 != 3 ? FromScreen(on[i]) - FromScreen(dark[i]) : 0.0f;
                return sum;
            };
            OcclusionRun usual = { "bounce" };
            usual.Colors = true;
            usual.Settings.Intensity = 0.0f;
            usual.Settings.BounceLight = 1.0f;
            usual.Ambient = 0.4f;
            const double once = added(usual);
            run = usual;
            run.Label = "bounce 8 samples";
            run.Settings.Samples = 8;
            const double coarse = added(run);
            run = usual;
            run.Label = "bounce 2";
            // Over several brightnesses, as large even surfaces all round the same way in 8 bits.
            double twice = 0.0, single = 0.0;
            for (int i = 0; i < 5; ++i)
            {
                run.Ambient = 0.3f + 0.037f * static_cast<float>(i);
                run.Settings.BounceLight = 1.0f;
                const double one = added(run);
                run.Settings.BounceLight = 2.0f;
                const double two = added(run);
                single += one;
                twice += two;
            }
            run = usual;
            run.Label = "bounce fog";
            run.Fog = true;
            const double fogged = added(run);
            run = usual;
            run.Label = "bounce with ao";
            run.Settings.Intensity = 1.0f;
            const double darkened = added(run);
            std::printf("  bounce light: 8 samples %.2f of 16, twice %.2f, in fog %.2f, with occlusion %.2f\n", coarse / once, twice / single, fogged / once, darkened / once);
            XG_CHECK(once > 1000.0 && std::fabs(coarse / once - 1.0) < 0.08 && std::fabs(twice / single - 2.0) < 0.05);
            XG_CHECK(fogged / once > 0.4 && fogged / once < 0.8 && darkened / once > 0.7 && darkened / once < 1.0);

            if (std::strcmp(_occlusionBase, "xg.Forward") == 0)
            {
                run = usual;
                run.Label = "bounce own vertex";
                run.GBuffer = false;
                XG_CHECK(same(run));
                for (const float flat : { 0.0f, 3.0f })
                {
                    run = usual;
                    run.Settings.Intensity = 1.0f;
                    run.Orthographic = flat;
                    const std::vector<uint8_t> forward = draw(run);
                    run.Base = "xg.Deferred";
                    const std::vector<uint8_t> deferred = draw(run);
                    int most = 0;
                    size_t apart = 0;
                    for (size_t i = 0; i < forward.size() && i < deferred.size(); ++i)
                    {
                        const int off = std::abs(static_cast<int>(forward[i]) - static_cast<int>(deferred[i]));
                        most = (std::max)(most, off);
                        apart += off > 4 ? 1 : 0;
                    }
                    std::printf("  bounce light, forward against deferred%s: at most %d of 255 apart, %zu values more than 4\n", flat > 0.0f ? " orthographic" : "", most, apart);
                    XG_CHECK(!forward.empty() && forward.size() == deferred.size() && apart < forward.size() / 400);
                }
            }
        }
        XG_CHECK(_problems == problems);
    }

    // only: one part (0 to 12), or all of them (-1); parts 1 to 7 and 10 to 12 run in both pipelines.
    template <typename DeviceType, typename... Arguments>
    void TestAmbientOcclusion(const char* name, int only, Arguments&&... arguments)
    {
        for (const char* base : { "xg.Forward", "xg.Deferred" })
        {
            _occlusionBase = base;
            std::printf("  %s\n", base);
            TestOcclusionIn<DeviceType>(name, only, arguments...);
        }
        if (only < 0 || only == 8)
            TestOcclusionTown<DeviceType>(name, arguments...);
    }
