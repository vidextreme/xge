// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Part of main.cpp: soft shadows (Light Source Angle and Source Radius) against rays to all over the light, and kept against drawn
// again each frame.

    constexpr const char* SoftNames[] = { "Off", "PCSS 8", "PCSS 16", "O-PCF 8", "O-PCF 16" };

    struct SoftRun
    {
        const char* Label;
        const char* Base;
        LightType Type;
        bool Curved;
        // The tangent of half the sun's angle, or the light's radius.
        float Size;
    };

    float FromScreen(uint8_t value)
    {
        const float c = static_cast<float>(value) / 255.0f;
        return c <= 0.04045f ? c / 12.92f : std::pow((c + 0.055f) / 1.055f, 2.4f);
    }

    // The share of a light with a size that reaches a point.
    float SeenOfLight(const std::vector<SolidBox>& boxes, const SceneLight& light, const Vec3& point, const Vec3& normal)
    {
        constexpr int Rays = 96;
        const bool sun = light.Type == LightType::Directional;
        const Vec3 start = point + normal * 0.004f;
        const Vec3 center = sun ? Vec3(-light.Direction[0], -light.Direction[1], -light.Direction[2])
            : Vec3(light.Position[0] - start.x, light.Position[1] - start.y, light.Position[2] - start.z);
        const Vec3 axis = Normalize(center);
        const Vec3 right = Normalize(Cross(std::fabs(axis.y) > 0.9f ? Vec3(1.0f, 0.0f, 0.0f) : Vec3(0.0f, 1.0f, 0.0f), axis));
        const Vec3 up = Cross(axis, right);
        int seen = 0;
        for (int i = 0; i < Rays; ++i)
        {
            const float reach = light.Position[3] * std::sqrt((static_cast<float>(i) + 0.5f) / Rays);
            const float angle = static_cast<float>(i) * 2.39996323f;
            const Vec3 to = center + right * (reach * std::cos(angle)) + up * (reach * std::sin(angle));
            seen += CastRay(boxes, false, start, to) >= (sun ? 1e29f : 1.0f) ? 1 : 0;
        }
        return static_cast<float>(seen) / Rays;
    }

    // Pictures of one scene: without shadows, without light, and with every way of SoftNames, switched while it runs.
    template <typename DeviceType, typename... Arguments>
    std::vector<std::vector<uint8_t>> DrawSoftShadows(const char* name, const SoftRun& run, const std::vector<SolidBox>& boxes, const RenderViewCamera& camera, SceneLight light,
        Arguments&&... arguments)
    {
        std::vector<std::vector<uint8_t>> pictures;
        _putenv_s("XG_RENDER_OCCLUSION", "0");
        _putenv_s("XG_RENDER_MESHLETS", "0");
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return pictures;
        MaterialDesc desc = {};
        desc.Shader = CreateSurface(renderer);
        desc.Params[0] = desc.Params[1] = desc.Params[2] = 0.8f;
        const uint64_t material = renderer.CreateMaterial(&desc);
        const uint64_t box = CreateSplitBox(renderer, 8);
        const uint64_t large = CreateSplitBox(renderer, 64);
        XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, run.Base));
        const uint64_t view = renderer.CreateRenderView(ShadowWidth, ShadowHeight);
        renderer.SetRenderViewFlags(view, RenderViewFlags::PlayerView);
        renderer.SetRenderViewCamera(view, &camera);
        std::vector<SceneDraw> draws(boxes.size());
        for (size_t i = 0; i < boxes.size(); ++i)
        {
            draws[i].Mesh = boxes[i].Radius > 4.0f ? large : box;
            draws[i].Material = material;
            std::memcpy(draws[i].World, boxes[i].World, sizeof(draws[i].World));
        }
        renderer.SetSceneDraws(draws.data(), static_cast<uint32_t>(draws.size()));
        const bool sun = run.Type == LightType::Directional;
        for (uint32_t picture = 0; picture < 2 + std::size(SoftNames); ++picture)
        {
            SceneLight used = light;
            used.Direction[3] = sun || picture < 2 ? 0.0f : run.Curved ? 2.0f : 1.0f;
            for (int c = 0; c < 3 && picture == 1; ++c)
                used.Color[c] = 0.0f;
            renderer.SetSceneLights(&used, 1);
            SceneEnvironment environment = {};
            environment.Size = sizeof(environment);
            environment.ShadowLight = sun && picture >= 2 ? 0 : -1;
            environment.ShadowResolution = 4096;
            environment.ShadowDistance = 40.0f;
            for (float& value : environment.Ambient)
                value = 0.05f;
            environment.Exposure = 1.0f;
            environment.ShadowBias = 0.0005f;
            environment.ShadowNormalBias = 0.02f;
            environment.ShadowStrength = 1.0f;
            environment.Tonemap = TonemapCurve::None;
            renderer.SetSceneEnvironment(&environment);
            renderer.SetSoftShadows(picture < 2 ? 1u : picture - 1);
            for (int frame = 0; frame < 3; ++frame)
            {
                renderer.SubmitUI(nullptr);
                renderer.Render();
            }
            std::vector<uint8_t>& pixels = pictures.emplace_back(static_cast<size_t>(ShadowWidth) * ShadowHeight * 4);
            XG_CHECK(renderer.ReadRenderView(view, pixels.data(), pixels.size()));
        }
        return pictures;
    }

    template <typename DeviceType, typename... Arguments>
    void TestSoftShadows(const char* name, int only, Arguments&&... arguments)
    {
        const int problems = _problems;
        std::vector<SolidBox> boxes;
        const Vec3 none(0.0f, 0.0f, 0.0f);
        boxes.push_back(MakeBox(Vec3(0.0f, -0.5f, 0.0f), Vec3(40.0f, 1.0f, 40.0f), none));
        boxes.push_back(MakeBox(Vec3(0.0f, 3.0f, 8.0f), Vec3(24.0f, 8.0f, 0.5f), none));
        boxes.push_back(MakeBox(Vec3(-4.0f, 1.0f, 1.0f), Vec3(0.6f, 2.0f, 0.6f), Vec3(0.0f, 0.4f, 0.0f)));
        boxes.push_back(MakeBox(Vec3(4.0f, 0.5f, 1.5f), Vec3(1.0f, 1.0f, 1.0f), Vec3(0.0f, 0.8f, 0.0f)));
        boxes.push_back(MakeBox(Vec3(-1.5f, 2.2f, 2.0f), Vec3(1.8f, 0.15f, 1.2f), Vec3(0.2f, 0.3f, 0.0f)));
        for (const float side : { -0.4f, 0.4f })
            boxes.push_back(MakeBox(Vec3(1.6f + side, 1.3f, 0.0f), Vec3(0.09f, 2.6f, 0.09f), none));
        for (int i = 0; i < 6; ++i)
            boxes.push_back(MakeBox(Vec3(1.6f, 0.35f + 0.4f * static_cast<float>(i), 0.0f), Vec3(0.75f, 0.06f, 0.06f), none));
        RenderViewCamera camera = {};
        camera.Eye = Vec3(-1.0f, 4.5f, -7.0f);
        camera.Target = Vec3(0.2f, 0.4f, 1.5f);
        camera.Up = Vec3(0.0f, 1.0f, 0.0f);
        camera.FovY = 0.95f;
        camera.NearZ = 0.1f;
        camera.FarZ = 100.0f;
        camera.ClearColor = Color(0.0f, 0.0f, 0.0f, 1.0f);
        const Vec3 forward = Normalize(camera.Target - camera.Eye);
        const Vec3 right = Normalize(Cross(camera.Up, forward));
        const Vec3 up = Cross(forward, right);
        const float tangent = std::tan(camera.FovY * 0.5f);
        const SoftRun runs[] = {
            { "sun", "xg.Forward", LightType::Directional, false, 0.05f },
            { "spot", "xg.Deferred", LightType::Spot, false, 0.35f },
            { "point", "xg.Forward", LightType::Point, false, 0.18f },
            { "point, Dual Paraboloid", "xg.Deferred", LightType::Point, true, 0.18f },
        };
        for (const SoftRun& run : runs)
        {
            if (only >= 0 && &run != &runs[static_cast<size_t>(only) % std::size(runs)])
                continue;
            SceneLight light = run.Type == LightType::Point ? MakePoint(Vec3(-0.6f, 4.2f, -2.2f), 18.0f, 14.0f)
                : MakeSpot(Vec3(-2.0f, 7.0f, -3.5f), Vec3(0.3f, -1.0f, 0.65f), 80.0f, 20.0f, 30.0f, true);
            if (run.Type == LightType::Directional)
            {
                light.Type = LightType::Directional;
                const Vec3 direction = Normalize(Vec3(0.35f, -0.8f, 0.45f));
                light.Direction[0] = direction.x;
                light.Direction[1] = direction.y;
                light.Direction[2] = direction.z;
                light.Color[0] = light.Color[1] = light.Color[2] = 0.8f;
            }
            light.Position[3] = run.Size;
            const std::vector<std::vector<uint8_t>> pictures = DrawSoftShadows<DeviceType>(name, run, boxes, camera, light, arguments...);
            if (pictures.size() != 2 + std::size(SoftNames))
                return;
            for (size_t way = 0; way < std::size(SoftNames); ++way)
                SavePicture(name, run.Label, SoftNames[way], pictures[way + 2].data());
            struct Sums
            {
                double Off[5] = {};
                uint32_t Wrong[5] = {};
                uint32_t Partly = 0;
                uint32_t Whole = 0;
            };
            Sums sums[8];
            std::vector<uint8_t> traced(pictures[0].size(), 0);
            std::vector<std::thread> threads;
            for (uint32_t t = 0; t < 8; ++t)
                threads.emplace_back([&, t] {
                    for (uint32_t row = t * 2; row < ShadowHeight; row += 16)
                        for (uint32_t column = 0; column < ShadowWidth; column += 2)
                        {
                            const size_t at = (static_cast<size_t>(row) * ShadowWidth + column) * 4;
                            const float bright = FromScreen(pictures[0][at]);
                            const float unlit = FromScreen(pictures[1][at]);
                            if (bright - unlit < 0.04f || pictures[0][at] > 253)
                                continue;
                            auto ray = [&](float x, float y) {
                                const float across = ((static_cast<float>(column) + 0.5f + x) / ShadowWidth * 2.0f - 1.0f) * tangent * ShadowWidth / ShadowHeight;
                                return forward + right * across + up * ((1.0f - (static_cast<float>(row) + 0.5f + y) / ShadowHeight * 2.0f) * tangent);
                            };
                            Vec3 normal;
                            const Vec3 look = ray(0.0f, 0.0f);
                            const float hit = CastRay(boxes, false, camera.Eye, look, &normal);
                            if (hit > 1e29f)
                                continue;
                            const Vec3 point = camera.Eye + look * hit;
                            bool outline = false;
                            for (int side = 0; side < 4 && !outline; ++side)
                            {
                                const float shift = side % 2 == 0 ? 1.0f : -1.0f;
                                const Vec3 beside = side < 2 ? ray(shift, 0.0f) : ray(0.0f, shift);
                                Vec3 other;
                                const float reach = CastRay(boxes, false, camera.Eye, beside, &other);
                                outline = reach > 1e29f || Dot(other, normal) < 0.999f || std::fabs(Dot(camera.Eye + beside * reach - point, normal)) > 1e-3f;
                            }
                            if (outline)
                                continue;
                            const float seen = SeenOfLight(boxes, light, point, normal);
                            const bool partly = seen > 0.02f && seen < 0.98f;
                            const bool whole = seen <= 0.0f || seen >= 1.0f;
                            traced[at] = traced[at + 1] = traced[at + 2] = static_cast<uint8_t>(seen * 255.0f);
                            sums[t].Partly += partly ? 1 : 0;
                            sums[t].Whole += whole ? 1 : 0;
                            for (size_t way = 0; way < std::size(SoftNames); ++way)
                            {
                                const float shown = (FromScreen(pictures[way + 2][at]) - unlit) / (bright - unlit);
                                sums[t].Off[way] += partly ? std::fabs(shown - seen) : 0.0f;
                                sums[t].Wrong[way] += whole && std::fabs(shown - seen) > 0.25f ? 1 : 0;
                            }
                        }
                });
            for (std::thread& thread : threads)
                thread.join();
            SavePicture(name, run.Label, "rays", traced.data());
            Sums all;
            for (const Sums& part : sums)
            {
                all.Partly += part.Partly;
                all.Whole += part.Whole;
                for (size_t way = 0; way < std::size(SoftNames); ++way)
                {
                    all.Off[way] += part.Off[way];
                    all.Wrong[way] += part.Wrong[way];
                }
            }
            std::printf("  soft shadows, %s: %u pixels in half shadow, %u fully lit or dark\n", run.Label, all.Partly, all.Whole);
            XG_CHECK(all.Partly > 300 && all.Whole > 5000);
            const double sharp = all.Off[0] / all.Partly;
            for (size_t way = 0; way < std::size(SoftNames); ++way)
            {
                const double off = all.Off[way] / all.Partly;
                const double wrong = static_cast<double>(all.Wrong[way]) / all.Whole;
                std::printf("    %-9s %.3f off in half shadow, %.2f%% of the others wrong\n", SoftNames[way], off, wrong * 100.0);
                XG_CHECK(way == 0 || off < sharp * 0.7);
                XG_CHECK(wrong < 0.01);
            }
        }
        XG_CHECK(_problems == problems);
    }

    // Light and sun shadows with a size: keeping what didn't change, with its blocks, has to give the picture of drawing it all.
    template <typename DeviceType, typename... Arguments>
    void TestKeptSoftShadows(const char* name, int only, Arguments&&... arguments)
    {
        const int problems = _problems;
        std::mt19937 random(11);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        std::vector<SolidBox> boxes;
        boxes.push_back(MakeBox(Vec3(0.0f, -0.5f, 0.0f), Vec3(80.0f, 1.0f, 80.0f), Vec3(0.0f, 0.0f, 0.0f)));
        boxes.push_back(MakeBox(Vec3(0.0f, 2.0f, 9.0f), Vec3(20.0f, 6.0f, 0.5f), Vec3(0.0f, 0.1f, 0.0f)));
        for (int i = 0; i < 400; ++i)
            boxes.push_back(MakeBox(Vec3(unit(random) * 9.0f, 0.3f + 1.2f * std::fabs(unit(random)), unit(random) * 7.5f),
                Vec3(0.25f + 0.2f * unit(random), 0.4f + 0.3f * unit(random), 0.25f + 0.2f * unit(random)), Vec3(unit(random), unit(random) * 3.0f, 0.0f)));
        _putenv_s("XG_RENDER_SOFT_SHADOWS", "5");
        if (only < 0 || only % 2 == 0)
        {
            _lightRadius = 0.08f;
            const HeldPictures always = DrawHeldShadows<DeviceType>(name, "xg.Deferred", true, ShadowMode::Always, boxes, arguments...);
            const HeldPictures kept = DrawHeldShadows<DeviceType>(name, "xg.Deferred", true, ShadowMode::Kept, boxes, arguments...);
            uint32_t different = 0;
            for (size_t frame = 0; frame < (std::min)(always.Hashes.size(), kept.Hashes.size()); ++frame)
                different += always.Hashes[frame] != kept.Hashes[frame] ? 1 : 0;
            std::printf("  kept soft light shadows: %u of %u frames differ\n", different, HeldFrames);
            XG_CHECK(always.Hashes.size() == HeldFrames && kept.Hashes.size() == HeldFrames && different == 0);
            _lightRadius = 0.0f;
        }
        if (only < 0 || only % 2 == 1)
        {
            _sunSize = 0.0175f;
            const SunRun run = { "soft", "xg.Forward", true, 4, {}, 2048 };
            const SunPictures always = DrawSunShadows<DeviceType>(name, run, SunMode::Always, boxes, arguments...);
            const SunPictures kept = DrawSunShadows<DeviceType>(name, run, SunMode::Kept, boxes, arguments...);
            uint32_t different = 0;
            uint32_t rounded = 0;
            for (size_t frame = 0; frame < (std::min)(always.Frames.size(), kept.Frames.size()); ++frame)
            {
                uint32_t pixels = 0;
                int most = 0;
                for (size_t i = 0; i < kept.Frames[frame].size(); ++i)
                {
                    const int off = std::abs(kept.Frames[frame][i] - always.Frames[frame][i]);
                    pixels += off != 0 ? 1 : 0;
                    most = (std::max)(most, off);
                }
                rounded += pixels;
                if ((pixels > 40 || most > 40) && different++ < 6)
                    std::printf("    frame %u: %u pixels differ, most by %d\n", static_cast<uint32_t>(frame), pixels, most);
            }
            std::printf("  kept soft sun shadows: %u of %u frames differ (%u pixels rounded)\n", different, SunFrames, rounded);
            XG_CHECK(always.Frames.size() == SunFrames && kept.Frames.size() == SunFrames && different == 0);
            _sunSize = 0.0f;
        }
        _putenv_s("XG_RENDER_SOFT_SHADOWS", "");
        XG_CHECK(_problems == problems);
    }
