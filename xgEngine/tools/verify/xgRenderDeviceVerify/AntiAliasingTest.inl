// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// View.AntiAliasing and the soft lines (scene.lines.hlsl) through the whole renderer. Part of main.cpp.

    float LinearOf(uint8_t value)
    {
        const float c = static_cast<float>(value) / 255.0f;
        return c <= 0.04045f ? c / 12.92f : std::pow((c + 0.055f) / 1.055f, 2.4f);
    }

    // Slanted boxes over a flat ground, drawn by the renderer in one view.
    struct EdgeScene
    {
        RendererCore& Renderer;
        uint64_t Box = 0;
        uint64_t Material = 0;

        void Build(bool ground)
        {
            Box = CreateBox(Renderer, true);
            MaterialDesc desc = {};
            desc.Shader = CreateSurface(Renderer);
            desc.Params[0] = 0.9f;
            desc.Params[1] = 0.7f;
            desc.Params[2] = 0.3f;
            Material = Renderer.CreateMaterial(&desc);
            std::vector<SceneDraw> draws;
            const auto add = [&](float x, float y, float z, float turn, float width, float height) {
                SceneDraw draw = {};
                draw.Mesh = Box;
                draw.Material = Material;
                draw.World[0] = std::cos(turn) * width;
                draw.World[1] = std::sin(turn) * width;
                draw.World[4] = -std::sin(turn) * height;
                draw.World[5] = std::cos(turn) * height;
                draw.World[10] = width;
                draw.World[12] = x;
                draw.World[13] = y;
                draw.World[14] = z;
                draw.World[15] = 1.0f;
                draws.push_back(draw);
            };
            for (int i = 0; i < 9; ++i)
                add(-4.0f + static_cast<float>(i), 0.3f * static_cast<float>(i % 3), static_cast<float>(i % 4), 0.13f * static_cast<float>(i) + 0.05f, 0.5f, 2.2f);
            if (ground)
                add(0.0f, -1.6f, 4.0f, 0.03f, 30.0f, 0.2f);
            std::vector<uint32_t> slots(draws.size());
            for (uint32_t i = 0; i < slots.size(); ++i)
                slots[i] = i;
            Renderer.UpdateSceneDraws(slots.data(), draws.data(), static_cast<uint32_t>(draws.size()), static_cast<uint32_t>(draws.size()));
        }

        static RenderViewCamera Camera(float alpha)
        {
            RenderViewCamera camera = {};
            camera.Eye = Vec3(0.4f, 0.8f, -7.0f);
            camera.Target = Vec3(0.0f, 0.1f, 0.0f);
            camera.Up = Vec3(0.0f, 1.0f, 0.0f);
            camera.FovY = 0.8f;
            camera.NearZ = 0.1f;
            camera.FarZ = 100.0f;
            camera.ClearColor = Color(0.1f, 0.2f, 0.4f, alpha);
            return camera;
        }

        std::vector<uint8_t> Draw(uint64_t view, uint32_t width, uint32_t height, int frames = 3)
        {
            for (int frame = 0; frame < frames; ++frame)
            {
                Renderer.SubmitUI(nullptr);
                Renderer.Render();
            }
            std::vector<uint8_t> pixels(static_cast<size_t>(width) * height * 4);
            XG_CHECK(Renderer.ReadRenderView(view, pixels.data(), pixels.size()));
            return pixels;
        }
    };

    // The error of a picture against one drawn 8 x 8 times as large, over the pixels where the plain picture is wrong.
    double EdgeError(const std::vector<uint8_t>& picture, const std::vector<uint8_t>& plain, const std::vector<float>& truth)
    {
        double sum = 0.0;
        uint64_t count = 0;
        for (size_t i = 0; i < truth.size(); ++i)
        {
            const float encoded = truth[i] <= 0.0031308f ? truth[i] * 12.92f : 1.055f * std::pow(truth[i], 1.0f / 2.4f) - 0.055f;
            const size_t at = i / 3 * 4 + i % 3;
            if (std::fabs(plain[at] - encoded * 255.0f) <= 4.0f)
                continue;
            const double off = picture[at] - encoded * 255.0;
            sum += off * off;
            ++count;
        }
        return std::sqrt(sum / static_cast<double>((std::max)(count, uint64_t{ 1 })));
    }

    // Edges get closer to a picture drawn 8 x 8 times as large, in both pipelines. What has to stay to the bit does: views that keep
    // their picture, debug views, everything that is drawn after the filter. See-through backgrounds keep the color of what is
    // before them, and the quality tier picks the way.
    template <typename DeviceType, typename... Arguments>
    void TestAntiAliasing(const char* name, Arguments&&... arguments)
    {
        constexpr uint32_t W = 480;
        constexpr uint32_t H = 270;
        constexpr uint32_t Times = 8;
        const int problems = _problems;
        _putenv_s("XG_RENDER_ANTI_ALIASING", "");
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        _putenv_s("XG_RENDER_ANTI_ALIASING", "1");
        XG_CHECK(ready);
        if (!ready)
            return;
        EdgeScene scene{ renderer };
        scene.Build(true);
        const RenderViewFlags player = RenderViewFlags::PlayerView;
        const uint64_t view = renderer.CreateRenderView(W, H);
        renderer.SetRenderViewFlags(view, player);
        RenderViewCamera camera = EdgeScene::Camera(1.0f);
        renderer.SetRenderViewCamera(view, &camera);
        const auto with = [&](AntiAliasing way) {
            renderer.SetAntiAliasing(static_cast<uint32_t>(way));
            return scene.Draw(view, W, H);
        };
        for (const char* base : { "xg.Forward", "xg.Deferred" })
        {
            XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, base));
            const std::vector<uint8_t> plain = with(AntiAliasing::Off);
            const uint64_t large = renderer.CreateRenderView(W * Times, H * Times);
            renderer.SetRenderViewFlags(large, player);
            renderer.SetRenderViewCamera(large, &camera);
            const std::vector<uint8_t> samples = scene.Draw(large, W * Times, H * Times);
            renderer.DestroyRenderView(large);
            std::vector<float> truth(static_cast<size_t>(W) * H * 3);
            for (uint32_t y = 0; y < H * Times; ++y)
                for (uint32_t x = 0; x < W * Times; ++x)
                    for (uint32_t c = 0; c < 3; ++c)
                        truth[(static_cast<size_t>(y / Times) * W + x / Times) * 3 + c] += LinearOf(samples[(static_cast<size_t>(y) * W * Times + x) * 4 + c]) / (Times * Times);
            const std::vector<uint8_t> fxaa = with(AntiAliasing::FXAA);
            const std::vector<uint8_t> smaa = with(AntiAliasing::SMAA);
            const double errors[3] = { EdgeError(plain, plain, truth), EdgeError(fxaa, plain, truth), EdgeError(smaa, plain, truth) };
            std::printf("  %s: error at edges %.2f off, %.2f FXAA, %.2f SMAA\n", base, errors[0], errors[1], errors[2]);
            XG_CHECK(errors[1] < errors[0] * 0.5 && errors[2] < errors[0] * 0.5);
            XG_CHECK(with(AntiAliasing::Off) == plain);

            renderer.SetRenderQualityTier(XG_RenderQualityLow);
            XG_CHECK(with(AntiAliasing::ByQualityTier) == with(AntiAliasing::FXAA));
            renderer.SetRenderQualityTier(XG_RenderQualityMedium);
            XG_CHECK(with(AntiAliasing::ByQualityTier) == with(AntiAliasing::SMAA));
            renderer.SetRenderQualityTier(XG_RenderQualityHigh);
            XG_CHECK(with(AntiAliasing::ByQualityTier) == smaa);

            for (uint32_t mode = 0; mode <= static_cast<uint32_t>(RenderViewDebugMode::LitEdges); ++mode)
            {
                const RenderViewDebug debug = { sizeof(RenderViewDebug), mode, 0, 0, 0 };
                renderer.SetRenderViewDebug(view, &debug);
                const bool smoothed = mode == static_cast<uint32_t>(RenderViewDebugMode::None) || mode == static_cast<uint32_t>(RenderViewDebugMode::Lighting)
                    || mode == static_cast<uint32_t>(RenderViewDebugMode::ShadowCascades) || mode == static_cast<uint32_t>(RenderViewDebugMode::LitWireframe);
                XG_CHECK((with(AntiAliasing::Off) != with(AntiAliasing::SMAA)) == smoothed);
            }
            const RenderViewDebug none = { sizeof(RenderViewDebug), 0, 0, 0, 0 };
            renderer.SetRenderViewDebug(view, &none);
        }

        renderer.SetRenderScale(0.5f);
        const std::vector<uint8_t> half = with(AntiAliasing::Off);
        XG_CHECK(half != with(AntiAliasing::SMAA) && half != with(AntiAliasing::FXAA));
        renderer.SetRenderScale(1.0f);

        renderer.SetRenderViewFlags(view, static_cast<RenderViewFlags>(static_cast<uint32_t>(player) | static_cast<uint32_t>(RenderViewFlags::NoClear)));
        with(AntiAliasing::Off);
        const std::vector<uint8_t> kept = with(AntiAliasing::Off);
        XG_CHECK(kept == with(AntiAliasing::SMAA) && kept == with(AntiAliasing::FXAA));
        renderer.SetRenderViewFlags(view, player);

        renderer.UpdateSceneDraws(nullptr, nullptr, 0, 0);
        scene.Build(false);
        camera = EdgeScene::Camera(0.0f);
        camera.ClearColor = Color(0.0f, 0.0f, 0.0f, 0.0f);
        renderer.SetRenderViewCamera(view, &camera);
        const std::vector<uint8_t> cut = with(AntiAliasing::Off);
        for (const AntiAliasing way : { AntiAliasing::FXAA, AntiAliasing::SMAA })
        {
            const std::vector<uint8_t> smooth = with(way);
            uint32_t between = 0;
            uint32_t darker = 0;
            for (uint32_t y = 1; y + 1 < H; ++y)
                for (uint32_t x = 1; x + 1 < W; ++x)
                {
                    const size_t at = (static_cast<size_t>(y) * W + x) * 4;
                    if (smooth[at + 3] < 24 || smooth[at + 3] == 255)
                        continue;
                    ++between;
                    int darkest = 255;
                    for (int v = -1; v <= 1; ++v)
                        for (int u = -1; u <= 1; ++u)
                        {
                            const size_t beside = at + static_cast<size_t>(static_cast<int64_t>(v) * W * 4 + u * 4);
                            if (cut[beside + 3] == 255)
                                darkest = (std::min)(darkest, static_cast<int>(cut[beside]));
                        }
                    darker += darkest < 255 && smooth[at] + 12 < darkest ? 1 : 0;
                }
            std::printf("  %s: %u half see-through pixels at edges, %u darkened by the background\n", way == AntiAliasing::FXAA ? "FXAA" : "SMAA", between, darker);
            XG_CHECK(between > 500 && darker == 0);
        }

        renderer.UpdateSceneDraws(nullptr, nullptr, 0, 0);
        std::vector<DebugLine> lines;
        for (int i = 0; i < 40; ++i)
            lines.push_back({ { -3.0f, 0.05f * static_cast<float>(i), 0.0f }, 0xFF20C0FFu, { 3.0f, 0.11f * static_cast<float>(i) - 1.0f, 2.0f }, DebugLineFlags::None });
        renderer.SetRenderViewFlags(view, RenderViewFlags::None);
        const auto withLines = [&](AntiAliasing way) {
            renderer.SetAntiAliasing(static_cast<uint32_t>(way));
            renderer.SubmitDebugDraw(lines.data(), static_cast<uint32_t>(lines.size()));
            return scene.Draw(view, W, H, 1);
        };
        renderer.SetRenderViewFlags(view, RenderViewFlags::HideTestScene);
        const std::vector<uint8_t> over = withLines(AntiAliasing::Off);
        XG_CHECK(over == withLines(AntiAliasing::SMAA) && over == withLines(AntiAliasing::FXAA));
        renderer.SubmitDebugDraw(nullptr, 0);
        XG_CHECK(over != with(AntiAliasing::Off));
        XG_CHECK(_problems == problems);
    }

    // Lines are one pixel wide at every angle, whole where they lie on a surface, gone behind one, leave the view's alpha alone, also when
    // they pass the camera, and 10,000 of them are cheap.
    template <typename DeviceType, typename... Arguments>
    void TestLines(const char* name, Arguments&&... arguments)
    {
        constexpr uint32_t W = 480;
        constexpr uint32_t H = 270;
        const int problems = _problems;
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return;
        EdgeScene scene{ renderer };
        uint64_t view = renderer.CreateRenderView(W, H);
        renderer.SetRenderViewFlags(view, RenderViewFlags::HideTestScene);
        RenderViewCamera camera = EdgeScene::Camera(1.0f);
        camera.Eye = Vec3(0.0f, 0.0f, -10.0f);
        camera.Target = Vec3(0.0f, 0.0f, 0.0f);
        camera.ClearColor = Color(0.0f, 0.0f, 0.0f, 1.0f);
        renderer.SetRenderViewCamera(view, &camera);
        const auto light = [&](const std::vector<DebugLine>& lines, bool alpha = true) {
            renderer.SubmitDebugDraw(lines.data(), static_cast<uint32_t>(lines.size()));
            const std::vector<uint8_t> pixels = scene.Draw(view, W, H, 1);
            double sum = 0.0;
            bool whole = true;
            for (size_t i = 0; i < pixels.size(); i += 4)
            {
                sum += LinearOf(pixels[i]);
                whole = whole && pixels[i + 3] == 255;
            }
            XG_CHECK(!alpha || whole);
            return sum;
        };
        for (const bool orthographic : { false, true })
        {
            renderer.SetRenderViewProjection(view, orthographic ? 4.0f : 0.0f);
            const double pixels = H * 0.5 / (orthographic ? 4.0 : 10.0 * std::tan(0.4));
            double thinnest = 1e9;
            double widest = 0.0;
            for (int i = 0; i < 36; ++i)
            {
                const float angle = static_cast<float>(i) * 3.14159265f / 36.0f + 0.01f;
                const float x = 3.0f * std::cos(angle);
                const float y = 3.0f * std::sin(angle);
                const double width = light({ { { -x, -y, 0.0f }, 0xFFFFFFFFu, { x, y, 0.0f }, i % 2 ? DebugLineFlags::NoDepthTest : DebugLineFlags::None } }) / (6.0 * pixels);
                thinnest = (std::min)(thinnest, width);
                widest = (std::max)(widest, width);
            }
            std::printf("  %s: lines %.3f to %.3f pixels wide\n", orthographic ? "orthographic" : "perspective", thinnest, widest);
            XG_CHECK(thinnest > 0.97 && widest < 1.03);
        }
        renderer.SetRenderViewProjection(view, 0.0f);
        const double passing = light({ { { 0.3f, -0.5f, -20.0f }, 0xFFFFFFFFu, { 0.0f, 0.0f, 5.0f }, DebugLineFlags::None } });
        const double behind = light({ { { 0.3f, -0.5f, -20.0f }, 0xFFFFFFFFu, { 0.0f, 0.0f, -11.0f }, DebugLineFlags::None } });
        XG_CHECK(passing > 50.0 && passing < 600.0 && behind == 0.0);

        const uint64_t box = CreateBox(renderer, true);
        MaterialDesc desc = {};
        desc.Shader = CreateSurface(renderer);
        const uint64_t black = renderer.CreateMaterial(&desc);
        double least = 1.0;
        double steep = 1.0;
        double hidden = 0.0;
        for (int i = 0; i < 8; ++i)
        {
            const float turn = 0.15f + 0.17f * static_cast<float>(i);
            const float c = std::cos(turn);
            const float s = std::sin(turn);
            SceneDraw draw = {};
            draw.Mesh = box;
            draw.Material = black;
            draw.World[0] = draw.World[10] = 3.0f * c;
            draw.World[2] = -3.0f * s;
            draw.World[8] = 3.0f * s;
            draw.World[5] = 3.0f;
            draw.World[15] = 1.0f;
            const uint32_t slot = 0;
            renderer.UpdateSceneDraws(&slot, &draw, 1, 1);
            const auto at = [&](float x, float y, float z) { return Vec3(3.0f * (x * c + z * s), 3.0f * y, 3.0f * (z * c - x * s)); };
            const auto line = [&](Vec3 a, Vec3 b, DebugLineFlags flags) { return DebugLine{ { a.x, a.y, a.z }, 0xFFFFFFFFu, { b.x, b.y, b.z }, flags }; };
            const std::pair<Vec3, Vec3> onFront[] = { { at(-0.4f, -0.4f, -0.5f), at(0.4f, 0.3f, -0.5f) }, { at(-0.4f, 0.2f, -0.5f), at(0.4f, 0.2f, -0.5f) }, { at(0.1f, -0.4f, -0.5f), at(0.1f, 0.4f, -0.5f) } };
            for (const auto& [a, b] : onFront)
            {
                const double full = light({ line(a, b, DebugLineFlags::NoDepthTest) });
                double& worst = turn < 1.05f ? least : steep;
                worst = (std::min)(worst, light({ line(a, b, DebugLineFlags::None) }) / full);
            }
            hidden = (std::max)(hidden, light({ line(at(-0.3f, -0.3f, 0.45f), at(0.3f, 0.3f, 0.45f), DebugLineFlags::None) }));
        }
        std::printf("  on a surface up to 60 degrees at least %.1f%% of a line is drawn, up to 77 degrees %.1f%%, behind one %.3f pixels\n", least * 100.0, steep * 100.0,
            hidden);
        XG_CHECK(least > 0.97 && hidden == 0.0);

        renderer.DestroyRenderView(view);
        view = renderer.CreateRenderView(1920, 1080);
        renderer.SetRenderViewFlags(view, RenderViewFlags::HideTestScene);
        renderer.SetRenderViewCamera(view, &camera);
        std::mt19937 random(3);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        std::vector<DebugLine> many(10000);
        for (DebugLine& line : many)
        {
            const float x = 6.0f * unit(random), y = 4.0f * unit(random), z = 4.0f * unit(random);
            line = { { x, y, z }, 0xFFFFFFFFu, { x + 0.3f * unit(random), y + 0.3f * unit(random), z + 0.3f * unit(random) }, DebugLineFlags::None };
        }
        double medians[2] = {};
        for (int with = 0; with < 2; ++with)
        {
            std::vector<float> times;
            for (int frame = 0; frame < 60; ++frame)
            {
                renderer.SubmitDebugDraw(many.data(), with ? static_cast<uint32_t>(many.size()) : 0);
                renderer.SubmitUI(nullptr);
                renderer.Render();
                RenderStats stats = {};
                stats.Size = sizeof(stats);
                if (renderer.GetRenderStats(&stats) && frame > 15)
                    times.push_back(stats.GpuMs);
            }
            XG_CHECK(!times.empty());
            std::sort(times.begin(), times.end());
            medians[with] = times.empty() ? 0.0 : times[times.size() / 2];
        }
        std::printf("  10,000 lines: %.3f ms (a view without %.3f, with %.3f)\n", medians[1] - medians[0], medians[0], medians[1]);
        XG_CHECK(_problems == problems);
    }
