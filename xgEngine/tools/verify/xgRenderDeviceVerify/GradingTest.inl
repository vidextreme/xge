// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Color Grading (xg.ColorGrading) against the CDL and ACEScct worked out in double precision. Part of main.cpp.

    using Color3 = std::array<double, 3>;

    Color3 GradingInput(uint32_t index)
    {
        const auto level = [](uint32_t step) { return step == 0 ? 0.0 : std::exp2(-7.0 + 0.7 * step); };
        return { level(index & 15), level((index >> 4) & 15), level(index >> 8) };
    }

    Color3 Times(const double (&m)[3][3], const Color3& c)
    {
        Color3 result = {};
        for (int r = 0; r < 3; ++r)
            result[r] = m[r][0] * c[0] + m[r][1] * c[1] + m[r][2] * c[2];
        return result;
    }

    // Academy S-2016-001.
    double AcesCct(double linear)
    {
        return linear <= 0.0078125 ? 10.5402377416545 * linear + 0.0729055341958355 : (std::log2(linear) + 9.72) / 17.52;
    }

    double FromAcesCct(double cct)
    {
        return cct <= 0.155251141552511 ? (cct - 0.0729055341958355) / 10.5402377416545 : std::exp2(cct * 17.52 - 9.72);
    }

    // Without the white balance.
    Color3 ExactGrade(const Color3& color, const ColorGradingSettings& settings)
    {
        static const double _toAp1[3][3] = { { 0.6130974024, 0.3395231462, 0.0473794514 }, { 0.0701937225, 0.9163538791, 0.0134523985 }, { 0.0206155929, 0.1095697729, 0.8698146342 } };
        static const double _toRec709[3][3] = { { 1.7050509927, -0.6217921207, -0.0832588720 }, { -0.1302564175, 1.1408047366, -0.0105483191 }, { -0.0240033568, -0.1289689761, 1.1529723329 } };
        Color3 graded = Times(_toAp1, color);
        for (int i = 0; i < 3; ++i)
        {
            const double value = AcesCct(graded[i]) * settings.Slope[i] * settings.Slope[3] + settings.Offset[i] + settings.Offset[3];
            graded[i] = value > 0.0 ? std::pow(value, static_cast<double>(settings.Power[i]) * settings.Power[3]) : value;
        }
        const double luma = 0.2126 * graded[0] + 0.7152 * graded[1] + 0.0722 * graded[2];
        for (double& value : graded)
            value = FromAcesCct(luma + settings.Saturation * (value - luma));
        return Times(_toRec709, graded);
    }

    double SrgbByte(double linear)
    {
        const double c = std::clamp(linear, 0.0, 1.0);
        return 255.0 * (c <= 0.0031308 ? c * 12.92 : 1.055 * std::pow(c, 1.0 / 2.4) - 0.055);
    }

    struct GradingProbe
    {
        uint64_t Shader = 0;

        static int32_t Setup(void* user, const XG_RenderSetupApi* api, XG_RenderSetupContext* context)
        {
            const uint32_t pass = api->AddPass(context, "Known Colors");
            const XG_RenderTexture color = api->WriteColor(context, pass, api->Get(context, 0), XG_RenderDontCare, nullptr);
            api->SetExecute(context, pass, &Execute, user, 0);
            return api->Set(context, 0, color) ? 0 : 1;
        }

        static int32_t Execute(void* user, uint64_t, const XG_RenderCommandApi* api, XG_RenderCommandContext* context)
        {
            return api->BindShader(context, static_cast<const GradingProbe*>(user)->Shader) && api->Draw(context, 3) ? 0 : 1;
        }
    };

    template <typename DeviceType, typename... Arguments>
    void TestColorGrading(const char* name, Arguments&&... arguments)
    {
        constexpr uint32_t Side = 64;
        const int problems = _problems;
        XG_CHECK(std::fabs(AcesCct(0.18) - 0.4135884) < 1e-6 && std::fabs(FromAcesCct(AcesCct(0.18)) - 0.18) < 1e-12);
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return;
        renderer.SetRenderViewTonemap(rg::AllViewKinds, static_cast<int32_t>(TonemapCurve::None));
        const uint64_t view = renderer.CreateRenderView(Side, Side);
        renderer.SetRenderViewFlags(view, RenderViewFlags::PlayerView);
        const auto draw = [&]() {
            for (int frame = 0; frame < 2; ++frame)
            {
                renderer.SubmitUI(nullptr);
                renderer.Render();
            }
            std::vector<uint8_t> pixels(Side * Side * 4);
            XG_CHECK(renderer.ReadRenderView(view, pixels.data(), pixels.size()));
            return pixels;
        };

        GradingProbe probe;
        const bool dxil = renderer.GetShaderFormat() == ShaderFormat::DXIL;
        const Shader vertex = dxil ? Shader(_dxilVSGrading) : Shader(_spvVSGrading);
        const Shader pixel = dxil ? Shader(_dxilPSGrading) : Shader(_spvPSGrading);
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
        type.Id = "test.KnownColors";
        type.Slots = &slot;
        type.SlotCount = 1;
        type.DefaultGap = XG_RenderGapBeforePost;
        type.Setup = &GradingProbe::Setup;
        XG_RenderFeatureDesc feature = {};
        feature.Size = sizeof(feature);
        feature.Gap = XG_RenderGapDefault;
        feature.User = &probe;
        XG_CHECK(probe.Shader && renderer.AddRenderFeature(7, renderer.RegisterRenderFeatureType(7, &type), &feature) != 0);

        const std::vector<uint8_t> plain = draw();
        const uint64_t grading = renderer.FindRenderFeatureType("xg.ColorGrading");
        XG_CHECK(grading != 0);
        feature.User = nullptr;
        const uint64_t added = renderer.AddRenderFeature(XG_RenderBuiltinOwner, grading, &feature);
        XG_CHECK(added != 0 && draw() == plain);
        const auto grade = [&](const ColorGradingSettings& settings) {
            XG_CHECK(renderer.SetRenderFeatureSettings(added, 0, &settings, sizeof(settings)));
            return draw();
        };
        feature.Gap = XG_RenderGapAfterPost;
        XG_CHECK(renderer.AddRenderFeature(XG_RenderBuiltinOwner, grading, &feature) == 0);

        // The furthest any channel is from the exact grade, in 255ths.
        const auto compare = [&](const char* label, const std::vector<uint8_t>& picture, const auto& exact) {
            double worst = 0.0;
            uint32_t inside = 0;
            for (uint32_t i = 0; i < Side * Side; ++i)
            {
                const Color3 color = exact(GradingInput(i));
                for (int c = 0; c < 3; ++c)
                {
                    const double expected = SrgbByte(color[c]);
                    inside += expected > 0.5 && expected < 254.5;
                    worst = (std::max)(worst, std::fabs(picture[i * 4 + c] - expected));
                }
            }
            std::printf("  %s: at most %.2f / 255 off, %u values between black and white\n", label, worst, inside);
            XG_CHECK(worst <= 1.0 && inside > 2000);
        };
        compare("no grade", plain, [](const Color3& color) { return color; });

        ColorGradingSettings settings;
        settings.Slope[3] = 0.8f;
        compare("slope", grade(settings), [&](const Color3& color) { return ExactGrade(color, settings); });
        settings = {};
        settings.Offset[0] = 0.04f;
        settings.Offset[2] = -0.05f;
        settings.Offset[3] = -0.1f;
        compare("offset", grade(settings), [&](const Color3& color) { return ExactGrade(color, settings); });
        settings = {};
        settings.Power[1] = 0.9f;
        settings.Power[3] = 1.4f;
        compare("power", grade(settings), [&](const Color3& color) { return ExactGrade(color, settings); });
        settings = {};
        settings.Saturation = 0.4f;
        compare("saturation", grade(settings), [&](const Color3& color) { return ExactGrade(color, settings); });
        const float slope[4] = { 1.1f, 0.95f, 0.9f, 0.85f };
        const float offset[4] = { -0.02f, 0.01f, 0.03f, 0.02f };
        const float power[4] = { 0.95f, 1.0f, 1.1f, 1.15f };
        std::copy(slope, slope + 4, settings.Slope);
        std::copy(offset, offset + 4, settings.Offset);
        std::copy(power, power + 4, settings.Power);
        settings.Saturation = 1.3f;
        compare("everything", grade(settings), [&](const Color3& color) { return ExactGrade(color, settings); });

        // A white lit by a black body turns into the white of 6500 K. Chromaticities from CIE tables.
        const struct { float Kelvin; double X; double Y; } bodies[] = { { 3000.0f, 0.4369, 0.4041 }, { 6500.0f, 0.3135, 0.3237 }, { 10000.0f, 0.2807, 0.2884 } };
        for (const auto& body : bodies)
        {
            static const double _fromXyz[3][3] = { { 3.2409699419, -1.5373831776, -0.4986107603 }, { -0.9692436363, 1.8759675015, 0.0415550574 }, { 0.0556300797, -0.2039769589, 1.0569715142 } };
            const auto white = [&](double x, double y) { return Times(_fromXyz, { x / y, 1.0, (1.0 - x - y) / y }); };
            const Color3 from = white(body.X, body.Y);
            const Color3 to = white(0.3135, 0.3237);
            ColorGradingSettings balance;
            balance.Temperature = body.Kelvin;
            const GradingConstants constants = MakeGradingConstants(balance);
            const GradingConstants neutral = [] { ColorGradingSettings s; s.Saturation = 0.5f; return MakeGradingConstants(s); }();
            for (int r = 0; body.Kelvin != 6500.0f && r < 3; ++r)
            {
                const double got = constants.ToGrade[r][0] * from[0] + constants.ToGrade[r][1] * from[1] + constants.ToGrade[r][2] * from[2];
                const double wanted = neutral.ToGrade[r][0] * to[0] + neutral.ToGrade[r][1] * to[1] + neutral.ToGrade[r][2] * to[2];
                XG_CHECK(std::fabs(got - wanted) < 0.015);
            }
        }
        const auto middle = [&](const std::vector<uint8_t>& picture) { return &picture[(9 | 9 << 4 | 9 << 8) * 4]; };
        settings = {};
        settings.Temperature = 9000.0f;
        const std::vector<uint8_t> warm = grade(settings);
        XG_CHECK(middle(warm)[0] > middle(warm)[2] + 10);
        settings.Temperature = 4500.0f;
        const std::vector<uint8_t> cool = grade(settings);
        XG_CHECK(middle(cool)[2] > middle(cool)[0] + 10);
        settings.Temperature = 6500.0f;
        settings.Tint = 0.5f;
        const std::vector<uint8_t> magenta = grade(settings);
        XG_CHECK(middle(magenta)[1] + 5 < middle(magenta)[0] && middle(magenta)[1] + 5 < middle(magenta)[2]);

        settings = {};
        grade(settings);
        const RenderMoodOverride overrides[] = { { "xg.ColorGrading", "Slope", { 0.8f, 1.0f, 1.2f, 0.9f } }, { "xg.ColorGrading", "Saturation", { 0.5f } } };
        RenderMoodDesc mood = {};
        mood.Size = sizeof(mood);
        mood.OverrideCount = 2;
        mood.Overrides = overrides;
        SceneMoodZone zone = {};
        zone.Mood = renderer.CreateRenderMood(&mood);
        zone.Shape = MoodZoneShape::Global;
        zone.Layer = MoodLayer::Zone;
        zone.Axes[0] = zone.Axes[4] = zone.Axes[8] = 1.0f;
        for (float weight : { 1.0f, 0.5f })
        {
            zone.Weight = weight;
            renderer.SetSceneMoodZones(&zone, 1);
            ColorGradingSettings mixed;
            for (int i = 0; i < 4; ++i)
                mixed.Slope[i] = 1.0f + (overrides[0].Value[i] - 1.0f) * weight;
            mixed.Saturation = 1.0f - 0.5f * weight;
            compare(weight == 1.0f ? "mood" : "half a mood", draw(), [&](const Color3& color) { return ExactGrade(color, mixed); });
        }
        renderer.SetSceneMoodZones(nullptr, 0);
        XG_CHECK(draw() == plain);
        settings.Saturation = 0.0f;
        XG_CHECK(grade(settings) != plain);
        const RenderViewDebug falseColor = { sizeof(RenderViewDebug), static_cast<uint32_t>(RenderViewDebugMode::FalseColor), 0, 0, 0 };
        renderer.SetRenderViewDebug(view, &falseColor);
        const std::vector<uint8_t> bands = draw();
        renderer.SetRenderFeatureEnabled(added, false);
        XG_CHECK(draw() == bands);
        const RenderViewDebug none = { sizeof(RenderViewDebug), 0, 0, 0, 0 };
        renderer.SetRenderViewDebug(view, &none);
        XG_CHECK(draw() == plain);

        const uint64_t large = renderer.CreateRenderView(1920, 1080);
        renderer.SetRenderViewFlags(large, RenderViewFlags::PlayerView);
        settings.Temperature = 7000.0f;
        renderer.SetRenderFeatureSettings(added, 0, &settings, sizeof(settings));
        double times[2] = {};
        for (int graded = 0; graded < 2; ++graded)
        {
            renderer.SetRenderFeatureEnabled(added, graded != 0);
            std::vector<double> samples;
            for (int frame = 0; frame < 120; ++frame)
            {
                renderer.SubmitUI(nullptr);
                renderer.Render();
                std::vector<uint8_t> pixels(1920 * 1080 * 4);
                if (frame % 10 == 9)
                    renderer.ReadRenderView(large, pixels.data(), pixels.size());
                FrameSnapshotInfo info = {};
                info.Size = sizeof(info);
                std::vector<FramePassInfo> passes(64);
                if (!renderer.GetFrameSnapshot(&info, passes.data(), 64, nullptr, 0, nullptr, 0))
                    continue;
                for (uint32_t i = 0; i < (std::min)(info.PassCount, 64u); ++i)
                    if (std::strcmp(passes[i].Name, "View.OutputTransform") == 0 && passes[i].GpuMs > 0.02f)
                        samples.push_back(passes[i].GpuMs);
            }
            std::sort(samples.begin(), samples.end());
            times[graded] = samples.empty() ? 0.0 : samples[samples.size() / 2];
        }
        std::printf("  output transform at 1920 x 1080: %.3f ms, graded %.3f ms\n", times[0], times[1]);
        std::printf("%s: color grading, %d problem(s)\n", name, _problems - problems);
    }
