// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Eye Adaptation (xg.EyeAdaptation) against its formula. Part of main.cpp.

    struct LightProbe
    {
        uint64_t Shader = 0;
        float Values[4] = {};

        static int32_t Setup(void* user, const XG_RenderSetupApi* api, XG_RenderSetupContext* context)
        {
            const uint32_t pass = api->AddPass(context, "Known Light");
            const XG_RenderTexture color = api->WriteColor(context, pass, api->Get(context, 0), XG_RenderDontCare, nullptr);
            api->SetExecute(context, pass, &Execute, user, 0);
            return api->Set(context, 0, color) ? 0 : 1;
        }

        static int32_t Execute(void* user, uint64_t, const XG_RenderCommandApi* api, XG_RenderCommandContext* context)
        {
            const LightProbe& probe = *static_cast<const LightProbe*>(user);
            struct { uint32_t Inputs[4]; float Params[4]; } values = {};
            std::copy(probe.Values, probe.Values + 4, values.Params);
            return api->BindShader(context, probe.Shader) && api->PushConstants(context, &values, sizeof(values)) && api->Draw(context, 3) ? 0 : 1;
        }
    };

    // Reads the published exposure, like a bloom does.
    struct ExposureReader
    {
        uint32_t Runs = 0;

        static int32_t Setup(void* user, const XG_RenderSetupApi* api, XG_RenderSetupContext* context)
        {
            const XG_RenderTexture exposure = api->Get(context, 0);
            static_cast<ExposureReader*>(user)->Runs += exposure.Version != 0;
            return 0;
        }
    };

    template <typename DeviceType, typename... Arguments>
    void TestEyeAdaptation(const char* name, bool deferred, Arguments&&... arguments)
    {
        constexpr uint32_t Side = 256;
        const int problems = _problems;
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return;
        renderer.SetAntiAliasing(static_cast<uint32_t>(AntiAliasing::Off));
        XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, deferred ? "xg.Deferred" : "xg.Forward"));
        renderer.SetRenderViewTonemap(rg::AllViewKinds, static_cast<int32_t>(TonemapCurve::None));
        const uint64_t view = renderer.CreateRenderView(Side, Side);
        renderer.SetRenderViewFlags(view, RenderViewFlags::PlayerView);
        const RenderViewDebug debug = { sizeof(RenderViewDebug), 0, static_cast<uint32_t>(RenderViewDebugFlags::Histogram), 0, 0 };
        renderer.SetRenderViewDebug(view, &debug);

        LightProbe probe;
        const bool dxil = renderer.GetShaderFormat() == ShaderFormat::DXIL;
        const Shader vertex = dxil ? Shader(_dxilVSExposure) : Shader(_spvVSExposure);
        const Shader pixel = dxil ? Shader(_dxilPSExposure) : Shader(_spvPSExposure);
        SurfaceShaderDesc shader = {};
        shader.Size = sizeof(shader);
        shader.Kind = static_cast<uint32_t>(SurfaceShaderKind::Fullscreen);
        shader.VS = vertex.Code().Code;
        shader.VSSize = vertex.Code().Size;
        shader.PS = pixel.Code().Code;
        shader.PSSize = pixel.Code().Size;
        probe.Shader = renderer.CreateSurfaceShader(&shader);
        XG_RenderSlotDesc slot = {};
        slot.Size = sizeof(slot);
        slot.Access = XG_RenderSlotRead | XG_RenderSlotWrite;
        slot.Name = "Target";
        slot.Default = "xg.View.Color";
        XG_RenderFeatureTypeDesc type = {};
        type.Size = sizeof(type);
        type.Id = "test.KnownLight";
        type.Slots = &slot;
        type.SlotCount = 1;
        type.DefaultGap = XG_RenderGapAfterOpaque;
        type.Setup = &LightProbe::Setup;
        XG_RenderFeatureDesc feature = {};
        feature.Size = sizeof(feature);
        feature.Gap = XG_RenderGapDefault;
        feature.User = &probe;
        XG_CHECK(probe.Shader && renderer.AddRenderFeature(7, renderer.RegisterRenderFeatureType(7, &type), &feature) != 0);

        double seconds = 1.0 / 60.0;
        const auto frame = [&](int count = 1) {
            for (int i = 0; i < count; ++i)
            {
                renderer.SetFrameTime(static_cast<float>(seconds));
                renderer.SubmitUI(nullptr);
                renderer.Render();
            }
        };
        const auto light = [&](double value, double lamp = 0.0, double edge = 0.0) {
            probe.Values[0] = static_cast<float>(0.18 * std::exp2(value));
            probe.Values[1] = static_cast<float>(0.18 * std::exp2(lamp));
            probe.Values[2] = static_cast<float>(edge);
        };
        const auto picture = [&]() {
            std::vector<uint8_t> pixels(Side * Side * 4);
            XG_CHECK(renderer.ReadRenderView(view, pixels.data(), pixels.size()));
            return pixels;
        };
        // How far the view had adapted, a few frames ago.
        const auto adapted = [&]() {
            RenderViewHistogram histogram = {};
            histogram.Size = sizeof(histogram);
            XG_CHECK(renderer.GetRenderViewHistogram(view, &histogram));
            return histogram.AdaptationEV;
        };
        const auto settled = [&]() {
            seconds = 0.0;
            frame(6);
            seconds = 1.0 / 60.0;
            return adapted();
        };

        light(-1.0);
        frame(3);
        const std::vector<uint8_t> plain = picture();

        ExposureReader reader;
        slot.Access = XG_RenderSlotRead;
        slot.Default = "xg.View.Exposure";
        type.Id = "test.ExposureReader";
        type.DefaultGap = XG_RenderGapBeforePost;
        type.Setup = &ExposureReader::Setup;
        feature.User = &reader;
        const uint64_t readerType = renderer.RegisterRenderFeatureType(7, &type);
        const uint64_t readerId = renderer.AddRenderFeature(7, readerType, &feature);

        EyeAdaptationSettings settings;
        settings.Strength = 0.0f;
        feature.User = nullptr;
        feature.Settings = &settings;
        feature.SettingsSize = sizeof(settings);
        const uint64_t eye = renderer.AddRenderFeature(XG_RenderBuiltinOwner, renderer.FindRenderFeatureType("xg.EyeAdaptation"), &feature);
        XG_CHECK(readerId != 0 && eye != 0);
        const auto set = [&]() { XG_CHECK(renderer.SetRenderFeatureSettings(eye, 0, &settings, sizeof(settings))); };
        settings.Strength = 1.0f;
        settings.MaxBrighten = settings.MaxDarken = 4.0f;
        set();
        frame(6);
        XG_CHECK(reader.Runs == 6 && std::fabs(adapted() - 1.0f) < 0.005f);
        renderer.RemoveRenderFeature(readerId);
        settings.Strength = 0.0f;
        settings.TimeToDark = settings.TimeToBright = 0.0f;
        set();
        frame(6);
        XG_CHECK(picture() == plain && adapted() == 0.0f);

        // The first frame is there at once, whatever the light; Strength and the limits.
        const struct { double Light; float Strength; float Neutral; float Wanted; } targets[] = { { -3.1, 1.0f, 0.0f, 3.1f }, { 2.37, 1.0f, 0.0f, -2.37f },
            { -2.0, 0.6f, 0.5f, 1.5f }, { -7.5, 1.0f, 0.0f, 4.0f }, { 7.5, 1.0f, 0.0f, -4.0f }, { -1.0, 1.0f, -1.0f, 0.0f } };
        for (const auto& target : targets)
        {
            light(target.Light);
            settings.Strength = target.Strength;
            settings.NeutralBrightness = target.Neutral;
            set();
            const float got = settled();
            if (std::fabs(got - target.Wanted) >= 0.01f)
                std::printf("  light %.2f: %.3f stops, not %.3f\n", target.Light, got, target.Wanted);
            XG_CHECK(std::fabs(got - target.Wanted) < 0.01f);
        }

        // Each frame of a change against the formula, at three frame rates and in both directions.
        settings = {};
        settings.Strength = 1.0f;
        settings.TimeToDark = 1.0f;
        settings.TimeToBright = 0.4f;
        for (const double rate : { 30.0, 60.0, 240.0 })
            for (const bool dark : { true, false })
            {
                const double from = dark ? 1.0 : -2.0;
                const double to = dark ? -2.0 : 1.0;
                const double time = dark ? settings.TimeToDark : settings.TimeToBright;
                EyeAdaptationSettings atOnce = settings;
                atOnce.TimeToDark = atOnce.TimeToBright = 0.0f;
                renderer.SetRenderFeatureSettings(eye, 0, &atOnce, sizeof(atOnce));
                light(from);
                const float start = settled();
                set();
                light(to);
                seconds = 1.0 / rate;
                std::vector<float> values;
                double reached = 0.0;
                double worst = 0.0;
                const int frames = static_cast<int>(rate * time * 1.3) + 8;
                for (int i = 0; i < frames; ++i)
                {
                    frame();
                    const float value = adapted();
                    if (values.empty() && std::fabs(value - start) < 1e-4f)
                        continue;
                    values.push_back(value);
                    const double exact = -to + (to - from) * std::pow(10.0, -static_cast<double>(values.size()) / rate / time);
                    worst = (std::max)(worst, std::fabs(value - exact));
                    if (reached == 0.0 && std::fabs(value + to) <= 0.1 * std::fabs(to - from))
                    {
                        const double before = values.size() > 1 ? values[values.size() - 2] : start;
                        const double part = (std::fabs(before + to) - 0.1 * std::fabs(to - from)) / std::fabs(value - before);
                        reached = (static_cast<double>(values.size()) - 1.0 + part) / rate;
                    }
                }
                std::printf("  %.0f fps, %s: 90%% after %.3f of %.3f s, at most %.4f stops from the formula\n", rate, dark ? "to dark" : "to bright", reached, time, worst);
                XG_CHECK(worst < 0.01 && std::fabs(reached / time - 1.0) < 0.02);
            }

        // Settled, nothing changes any more.
        seconds = 1.0 / 60.0;
        frame(300);
        const std::vector<uint8_t> still = picture();
        const float rest = adapted();
        for (int i = 0; i < 20; ++i)
        {
            frame();
            XG_CHECK(adapted() == rest);
        }
        XG_CHECK(picture() == still);

        // A small bright lamp hardly counts; black changes nothing; when the shares leave nothing the middle counts.
        settings.TimeToDark = settings.TimeToBright = 0.0f;
        set();
        light(-1.0);
        const float without = settled();
        light(-1.0, 7.0, 0.2);
        const float with = settled();
        std::printf("  a lamp 8 stops brighter on 4%% of the view: %.3f stops\n", with - without);
        XG_CHECK(std::fabs(with - without) < 0.1f);
        probe.Values[0] = probe.Values[1] = 0.0f;
        XG_CHECK(std::fabs(settled() - with) < 1e-3f);
        settings.IgnoreDarkest = settings.IgnoreBrightest = 80.0f;
        set();
        light(-1.0, 7.0, 0.5);
        XG_CHECK(std::fabs(settled() - 1.0f) < 0.02f);

        // A cut is there at once, a new size goes on.
        settings = {};
        settings.Strength = 1.0f;
        settings.TimeToDark = settings.TimeToBright = 10.0f;
        set();
        RenderViewCamera camera = {};
        camera.Eye = Vec3(0.0f, 0.0f, 0.0f);
        camera.Target = Vec3(0.0f, 0.0f, 1.0f);
        camera.Up = Vec3(0.0f, 1.0f, 0.0f);
        camera.FovY = 1.0f;
        renderer.SetRenderViewCamera(view, &camera);
        light(-1.0);
        frame(3);
        camera.Eye.x = camera.Target.x = 20.0f;
        renderer.SetRenderViewCamera(view, &camera);
        XG_CHECK(std::fabs(settled() - 1.0f) < 0.01f);
        light(1.0);
        frame(30);
        const float midway = settled();
        XG_CHECK(midway < 0.95f && midway > 0.0f);
        renderer.ResizeRenderView(view, Side / 2, Side);
        const float resized = settled();
        XG_CHECK(std::fabs(resized - midway) < 0.01f);
        camera.Eye.x = camera.Target.x = 40.0f;
        renderer.SetRenderViewCamera(view, &camera);
        XG_CHECK(std::fabs(settled() + 1.0f) < 0.01f);

        // A render texture isn't adapted: the view that shows it does that.
        RenderTargetDesc screen = {};
        screen.Size = sizeof(screen);
        screen.Width = screen.Height = 64;
        screen.Update = RenderTextureUpdate::EveryFrame;
        const uint64_t mirror = renderer.CreateRenderTarget(&screen);
        renderer.SetRenderViewFlags(mirror, RenderViewFlags::PlayerView);
        SceneCamera behind = {};
        behind.Actor = 5;
        behind.Target[2] = 1.0f;
        behind.Up[1] = 1.0f;
        behind.FieldOfView = 1.0f;
        behind.NearZ = 0.1f;
        behind.FarZ = 100.0f;
        behind.ClearColor[3] = 1.0f;
        renderer.SetSceneCameras(&behind, 1);
        renderer.SetRenderTargetCamera(mirror, behind.Actor);
        light(-1.0);
        settings.TimeToDark = settings.TimeToBright = 0.0f;
        std::vector<uint8_t> mirrored[2];
        for (int on = 0; on < 2; ++on)
        {
            settings.Strength = static_cast<float>(on);
            set();
            XG_CHECK(std::fabs(settled() - on) < 0.01f);
            mirrored[on].resize(64 * 64 * 4);
            XG_CHECK(renderer.ReadRenderView(mirror, mirrored[on].data(), mirrored[on].size()));
        }
        const int grey = mirrored[0][(32 * 64 + 32) * 4];
        const int adaptedGrey = mirrored[1][(32 * 64 + 32) * 4];
        std::printf("  a render texture of 0.09: %d of 255, with the view adapted %d\n", grey, adaptedGrey);
        XG_CHECK(std::abs(grey - 85) <= 1 && mirrored[0] == mirrored[1]);

        renderer.SetSceneCameras(nullptr, 0);
        light(1.0);

        // From Strength 0 it starts where the picture is.
        settings.Strength = 0.0f;
        settings.TimeToDark = settings.TimeToBright = 0.01f;
        set();
        frame(20);
        XG_CHECK(settled() == 0.0f);
        settings.Strength = 1.0f;
        settings.TimeToDark = settings.TimeToBright = 10.0f;
        set();
        frame(1);
        const float started = settled();
        XG_CHECK(started < 0.0f && started > -0.05f);

        // An idle graphics card runs at a fraction of its clock, so the limit is a multiple of the output transform in the same frame
        // (0.03 ms at full clock).
        const auto measures = [&](double& milliseconds, double& output) {
            FrameSnapshotInfo info = {};
            info.Size = sizeof(info);
            std::vector<FramePassInfo> passes(64);
            uint32_t count = 0;
            milliseconds = output = 0.0;
            if (renderer.GetFrameSnapshot(&info, passes.data(), 64, nullptr, 0, nullptr, 0))
                for (uint32_t i = 0; i < (std::min)(info.PassCount, 64u); ++i)
                {
                    if (std::strncmp(passes[i].Name, "xg.EyeAdaptation", 16) == 0)
                    {
                        ++count;
                        milliseconds += passes[i].GpuMs;
                    }
                    if (std::strcmp(passes[i].Name, "View.OutputTransform") == 0)
                        output = passes[i].GpuMs;
                }
            return count;
        };
        double milliseconds = 0.0;
        double output = 0.0;
        renderer.ResizeRenderView(view, 1920, 1080);
        const RenderViewDebug none = { sizeof(RenderViewDebug), 0, 0, 0, 0 };
        renderer.SetRenderViewDebug(view, &none);
        std::vector<double> samples;
        std::vector<double> ratios;
        for (int i = 0; i < 100; ++i)
        {
            frame();
            const uint32_t count = measures(milliseconds, output);
            XG_CHECK(i < 8 || count == 2);
            if (i >= 20 && output > 0.0)
            {
                samples.push_back(milliseconds);
                ratios.push_back(milliseconds / output);
            }
        }
        std::sort(samples.begin(), samples.end());
        std::sort(ratios.begin(), ratios.end());
        const double ratio = ratios.empty() ? 1e9 : ratios[ratios.size() / 2];
        std::printf("  1920 x 1080: %.3f ms, %.2f times the output transform\n", samples.empty() ? 0.0 : samples[samples.size() / 2], ratio);
        XG_CHECK(ratio < 3.3);
        std::printf("%s: eye adaptation%s, %d problem(s)\n", name, deferred ? " (deferred)" : "", _problems - problems);
    }
