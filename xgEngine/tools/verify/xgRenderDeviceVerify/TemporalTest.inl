// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// View.Velocity against motion worked out by casting rays, and View.TemporalAA. Part of main.cpp.

    // Row vectors: point * Matrix.
    struct ExactMatrix
    {
        double M[16] = {};

        static ExactMatrix From(const float* values)
        {
            ExactMatrix result;
            std::copy(values, values + 16, result.M);
            return result;
        }

        std::array<double, 4> Apply(const std::array<double, 3>& p) const
        {
            std::array<double, 4> result;
            for (int k = 0; k < 4; ++k)
                result[k] = p[0] * M[k] + p[1] * M[4 + k] + p[2] * M[8 + k] + M[12 + k];
            return result;
        }

        ExactMatrix Inverse() const
        {
            double rows[4][8] = {};
            for (int i = 0; i < 4; ++i)
            {
                for (int k = 0; k < 4; ++k)
                    rows[i][k] = M[i * 4 + k];
                rows[i][4 + i] = 1.0;
            }
            for (int c = 0; c < 4; ++c)
            {
                int pivot = c;
                for (int r = c + 1; r < 4; ++r)
                    if (std::fabs(rows[r][c]) > std::fabs(rows[pivot][c]))
                        pivot = r;
                for (int k = 0; k < 8; ++k)
                    std::swap(rows[pivot][k], rows[c][k]);
                const double scale = 1.0 / rows[c][c];
                for (double& value : rows[c])
                    value *= scale;
                for (int r = 0; r < 4; ++r)
                    for (int k = 7; r != c && k >= 0; --k)
                        rows[r][k] -= rows[r][c] * rows[c][k];
            }
            ExactMatrix result;
            for (int i = 0; i < 4; ++i)
                for (int k = 0; k < 4; ++k)
                    result.M[i * 4 + k] = rows[i][4 + k];
            return result;
        }
    };

    SceneCamera MainCamera(const Vec3& eye, const Vec3& target, float fovY, float orthographic = 0.0f, float alpha = 1.0f)
    {
        SceneCamera camera = {};
        camera.Actor = 1;
        camera.Flags = SceneCameraFlags::Main;
        const float eyes[3] = { eye.x, eye.y, eye.z };
        const float targets[3] = { target.x, target.y, target.z };
        std::copy(eyes, eyes + 3, camera.Eye);
        std::copy(targets, targets + 3, camera.Target);
        camera.Up[1] = 1.0f;
        camera.FieldOfView = fovY;
        camera.OrthographicSize = orthographic;
        camera.NearZ = 0.1f;
        camera.FarZ = 100.0f;
        camera.ClearColor[0] = 0.1f * alpha;
        camera.ClearColor[1] = 0.2f * alpha;
        camera.ClearColor[2] = 0.4f * alpha;
        camera.ClearColor[3] = alpha;
        return camera;
    }

    constexpr RenderViewFlags GameViewFlags = static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::PlayerView) | static_cast<uint32_t>(RenderViewFlags::UseMainCamera));

    // Puts xg.View.Velocity in the picture (device.motion.hlsl).
    struct MotionProbe
    {
        uint64_t Shader = 0;
        XG_RenderTexture Velocity = {};
        float Size[2] = {};

        static int32_t Setup(void* user, const XG_RenderSetupApi* api, XG_RenderSetupContext* context)
        {
            MotionProbe& probe = *static_cast<MotionProbe*>(user);
            XG_RenderViewInfo info = {};
            info.Size = sizeof(info);
            api->GetView(context, &info);
            probe.Size[0] = static_cast<float>(info.Width);
            probe.Size[1] = static_cast<float>(info.Height);
            probe.Velocity = api->Get(context, 0);
            const uint32_t pass = api->AddPass(context, "Show Motion");
            api->Read(context, pass, probe.Velocity);
            const XG_RenderTexture color = api->WriteColor(context, pass, api->Get(context, 1), XG_RenderDontCare, nullptr);
            api->SetExecute(context, pass, &Execute, user, 0);
            return api->Set(context, 1, color) ? 0 : 1;
        }

        static int32_t Execute(void* user, uint64_t, const XG_RenderCommandApi* api, XG_RenderCommandContext* context)
        {
            const MotionProbe& probe = *static_cast<const MotionProbe*>(user);
            struct { uint32_t Inputs[4]; float Params[4]; } values = {};
            values.Inputs[0] = api->TextureIndex(context, probe.Velocity);
            values.Params[0] = probe.Size[0];
            values.Params[1] = probe.Size[1];
            return api->BindShader(context, probe.Shader) && api->PushConstants(context, &values, sizeof(values)) && api->Draw(context, 3) ? 0 : 1;
        }
    };

    // The motion of every pixel is what the camera and the box under it did since the last frame, within a tenth of a pixel, also in the frame a
    // box appears in the place of one that went away and in the frame after everything stopped. With TAA the frame is shifted by a part of
    // a pixel, so there any motion found within a pixel around counts.
    template <typename DeviceType, typename... Arguments>
    void TestMotion(const char* name, int onlyVariant, Arguments&&... arguments)
    {
        constexpr uint32_t W = 480;
        constexpr uint32_t H = 270;
        constexpr uint32_t Boxes = 400;
        constexpr uint32_t Frames = 13;
        const int problems = _problems;
        for (int variant = 0; variant < 6; ++variant)
        {
            if (onlyVariant >= 0 && variant != onlyVariant)
                continue;
            const bool deferred = variant % 2 == 1;
            const bool temporal = variant >= 2;
            const bool flat = variant >= 4;
            _putenv_s("XG_RENDER_OCCLUSION", "1");
            _putenv_s("XG_RENDER_MESHLETS", "1");
            _putenv_s("XG_RENDER_MESHLETS_MIN", "2");
            _putenv_s("XG_RENDER_MESHLET_TRIANGLES", "1");
            _putenv_s("XG_RENDER_ANTI_ALIASING", "");
            HiddenWindow window;
            RendererCore renderer(xgMakeUnique<DeviceType>(arguments...), name);
            const bool ready = renderer.Initialize(window);
            _putenv_s("XG_RENDER_ANTI_ALIASING", "1");
            XG_CHECK(ready);
            if (!ready)
                return;
            renderer.SetAntiAliasing(static_cast<uint32_t>(temporal ? AntiAliasing::TAA : AntiAliasing::Off));
            XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, deferred ? "xg.Deferred" : "xg.Forward"));
            MaterialDesc desc = {};
            desc.Shader = CreateSurface(renderer);
            desc.Params[0] = desc.Params[1] = desc.Params[2] = 0.5f;
            const uint64_t material = renderer.CreateMaterial(&desc);
            const uint64_t meshes[2] = { CreateBox(renderer, true), CreateSplitBox(renderer, 9) };

            MotionProbe probe;
            const bool dxil = renderer.GetShaderFormat() == ShaderFormat::DXIL;
            const Shader vertex = dxil ? Shader(_dxilVSMotion) : Shader(_spvVSMotion);
            const Shader pixel = dxil ? Shader(_dxilPSMotion) : Shader(_spvPSMotion);
            SurfaceShaderDesc shader = {};
            shader.Size = sizeof(shader);
            shader.Kind = static_cast<uint32_t>(SurfaceShaderKind::Fullscreen);
            shader.VS = vertex.Code().Code;
            shader.VSSize = vertex.Code().Size;
            shader.PS = pixel.Code().Code;
            shader.PSSize = pixel.Code().Size;
            probe.Shader = renderer.CreateSurfaceShader(&shader);
            XG_RenderSlotDesc slots[2] = {};
            slots[0].Size = slots[1].Size = sizeof(XG_RenderSlotDesc);
            slots[0].Access = XG_RenderSlotRead;
            slots[0].Name = "Motion";
            slots[0].Default = "xg.View.Velocity";
            slots[1].Access = XG_RenderSlotRead | XG_RenderSlotWrite;
            slots[1].Name = "Target";
            slots[1].Default = "xg.View.Color";
            XG_RenderFeatureTypeDesc type = {};
            type.Size = sizeof(type);
            type.Id = "test.Motion";
            type.Slots = slots;
            type.SlotCount = 2;
            type.DefaultGap = XG_RenderGapAfterPost;
            type.Setup = &MotionProbe::Setup;
            XG_RenderFeatureDesc feature = {};
            feature.Size = sizeof(feature);
            feature.Gap = XG_RenderGapDefault;
            feature.User = &probe;
            XG_CHECK(probe.Shader && renderer.AddRenderFeature(7, renderer.RegisterRenderFeatureType(7, &type), &feature) != 0);

            std::mt19937 random(11);
            std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
            std::vector<SceneDraw> draws(Boxes);
            std::vector<Vec3> speeds(Boxes);
            std::vector<float> turns(Boxes);
            const auto place = [&](uint32_t i, const Vec3& at, float turn, float size) {
                SceneDraw& draw = draws[i];
                draw = {};
                draw.Mesh = meshes[i % 2];
                draw.Material = material;
                draw.World[0] = draw.World[10] = std::cos(turn) * size;
                draw.World[2] = -std::sin(turn) * size;
                draw.World[8] = std::sin(turn) * size;
                draw.World[5] = size * 1.5f;
                draw.World[12] = at.x;
                draw.World[13] = at.y;
                draw.World[14] = at.z;
                draw.World[15] = 1.0f;
                turns[i] = turn;
            };
            std::vector<uint32_t> all(Boxes);
            for (uint32_t i = 0; i < Boxes; ++i)
            {
                all[i] = i;
                place(i, Vec3(unit(random) * 9.0f, unit(random) * 4.0f, 6.0f + 6.0f * unit(random)), unit(random) * 3.0f, 0.5f + 0.2f * unit(random));
                speeds[i] = i % 3 == 0 ? Vec3(unit(random) * 0.15f, unit(random) * 0.15f, unit(random) * 0.15f) : Vec3(0.0f, 0.0f, 0.0f);
            }
            renderer.UpdateSceneDraws(all.data(), draws.data(), Boxes, Boxes);
            const uint64_t view = renderer.CreateRenderView(W, H);
            renderer.SetRenderViewFlags(view, GameViewFlags);

            double worst = 0.0;
            uint32_t compared = 0;
            uint32_t moving = 0;
            uint32_t wrong = 0;
            std::vector<SceneDraw> before = draws;
            ExactMatrix lastCamera;
            std::vector<uint8_t> pixels(static_cast<size_t>(W) * H * 4);
            Vec3 eye(0.3f, 0.4f, -8.0f);
            float turned = 0.0f;
            for (uint32_t frame = 0; frame < Frames; ++frame)
            {
                const bool cameraMoves = (frame >= 2 && frame < 5) || (frame >= 7 && frame < 12);
                const bool boxesMove = frame >= 5 && frame < 11;
                if (cameraMoves)
                {
                    eye = eye + Vec3(0.12f, -0.05f, 0.2f);
                    turned += 0.012f;
                }
                before = draws;
                std::vector<uint32_t> slotsMoved;
                std::vector<SceneDraw> changed;
                for (uint32_t i = 0; boxesMove && i < Boxes; i += 3)
                {
                    const SceneDraw& draw = draws[i];
                    place(i, Vec3(draw.World[12], draw.World[13], draw.World[14]) + speeds[i], turns[i] + 0.03f, draw.World[5] / 1.5f);
                    slotsMoved.push_back(i);
                    changed.push_back(draws[i]);
                }
                if (frame == 9)
                    for (uint32_t i = 0; i < Boxes; i += 9)
                    {
                        slotsMoved.push_back(i);
                        changed.push_back({});
                        const SceneDraw& draw = draws[i];
                        place(i, Vec3(draw.World[13] * 2.0f, draw.World[12] * 0.4f, draw.World[14] - 1.0f), 0.4f, 0.8f);
                        slotsMoved.push_back(i);
                        changed.push_back(draws[i]);
                        before[i] = draws[i];
                    }
                renderer.UpdateSceneDraws(slotsMoved.data(), changed.data(), static_cast<uint32_t>(changed.size()), Boxes);
                const Vec3 target = eye + Vec3(std::sin(turned), 0.0f, std::cos(turned));
                const float orthographic = flat ? 4.0f : 0.0f;
                const SceneCamera main = MainCamera(eye, target, 0.9f, orthographic);
                renderer.SetSceneCameras(&main, 1);
                renderer.SubmitUI(nullptr);
                renderer.Render();
                XG_CHECK(renderer.ReadRenderView(view, pixels.data(), pixels.size()));

                RenderViewCamera camera = {};
                camera.Eye = eye;
                camera.Target = target;
                camera.Up = Vec3(0.0f, 1.0f, 0.0f);
                camera.FovY = 0.9f;
                camera.NearZ = 0.1f;
                camera.FarZ = 100.0f;
                float matrix[16];
                ViewProjectionLH(camera, static_cast<float>(W) / static_cast<float>(H), orthographic, matrix);
                const ExactMatrix toClip = ExactMatrix::From(matrix);
                const ExactMatrix fromClip = toClip.Inverse();
                if (frame == 0)
                    lastCamera = toClip;
                std::vector<ExactMatrix> toBox(Boxes);
                for (uint32_t i = 0; i < Boxes; ++i)
                    toBox[i] = ExactMatrix::From(draws[i].World).Inverse();
                struct Hit { int Box = -1; int Face = -1; std::array<double, 3> Local; };
                const auto cast = [&](double x, double y) {
                    const auto unproject = [&](double z) {
                        const std::array<double, 4> p = fromClip.Apply({ x / W * 2.0 - 1.0, 1.0 - y / H * 2.0, z });
                        return std::array<double, 3>{ p[0] / p[3], p[1] / p[3], p[2] / p[3] };
                    };
                    const std::array<double, 3> from = unproject(0.0);
                    const std::array<double, 3> to = unproject(1.0);
                    Hit hit;
                    hit.Local = to;
                    double nearest = 1.0;
                    for (uint32_t i = 0; i < Boxes; ++i)
                    {
                        const std::array<double, 4> a = toBox[i].Apply(from);
                        const std::array<double, 4> b = toBox[i].Apply(to);
                        double enter = 0.0;
                        double leave = nearest;
                        int face = -1;
                        for (int k = 0; k < 3 && enter < leave; ++k)
                        {
                            const double along = b[k] - a[k];
                            double t0 = (-0.5 - a[k]) / along;
                            double t1 = (0.5 - a[k]) / along;
                            if (t0 > t1)
                                std::swap(t0, t1);
                            if (t0 > enter)
                            {
                                enter = t0;
                                face = k;
                            }
                            leave = (std::min)(leave, t1);
                        }
                        if (face < 0 || enter >= leave)
                            continue;
                        nearest = enter;
                        hit.Box = static_cast<int>(i);
                        hit.Face = face;
                        for (int k = 0; k < 3; ++k)
                            hit.Local[k] = a[k] + (b[k] - a[k]) * enter;
                    }
                    return hit;
                };
                for (uint32_t y = 2; y + 2 < H; y += 7)
                    for (uint32_t x = 2; x + 2 < W; x += 7)
                    {
                        const auto motionOf = [&](const Hit& hit, double atX, double atY) {
                            std::array<double, 3> world = hit.Local;
                            if (hit.Box >= 0)
                            {
                                const std::array<double, 4> last = ExactMatrix::From(before[static_cast<size_t>(hit.Box)].World).Apply(hit.Local);
                                world = { last[0], last[1], last[2] };
                            }
                            const std::array<double, 4> then = lastCamera.Apply(world);
                            return std::array<double, 2>{ atX - (then[0] / then[3] * 0.5 + 0.5) * W, atY - (0.5 - then[1] / then[3] * 0.5) * H };
                        };
                        const Hit hit = cast(x + 0.5, y + 0.5);
                        const std::array<double, 2> motion = motionOf(hit, x + 0.5, y + 0.5);
                        std::array<double, 2> low = motion;
                        std::array<double, 2> high = motion;
                        bool edge = false;
                        for (int side = 0; side < 9 && !edge; ++side)
                        {
                            const double atX = x + 0.5 + side % 3 - 1.0;
                            const double atY = y + 0.5 + side / 3 - 1.0;
                            const Hit beside = cast(atX, atY);
                            edge = beside.Box != hit.Box || beside.Face != hit.Face;
                            const std::array<double, 2> there = motionOf(beside, atX, atY);
                            for (int axis = 0; temporal && axis < 2; ++axis)
                            {
                                low[axis] = (std::min)(low[axis], there[axis]);
                                high[axis] = (std::max)(high[axis], there[axis]);
                            }
                        }
                        if (edge || std::fabs(motion[0]) > 60.0 || std::fabs(motion[1]) > 60.0)
                            continue;
                        const uint8_t* read = pixels.data() + (static_cast<size_t>(y) * W + x) * 4;
                        double off = 0.0;
                        for (int axis = 0; axis < 2; ++axis)
                        {
                            const double shown = (read[axis * 2] * 256 + read[axis * 2 + 1]) / 512.0 - 64.0;
                            off = (std::max)({ off, low[axis] - shown, shown - high[axis] });
                        }
                        ++compared;
                        moving += hit.Box >= 0 && std::memcmp(before[static_cast<size_t>(hit.Box)].World, draws[static_cast<size_t>(hit.Box)].World, sizeof(draws[0].World)) != 0 ? 1 : 0;
                        if (off > 0.1 && wrong++ < 4)
                            std::printf("    frame %u, pixel %u %u, box %d: %.3f %.3f, should be %.3f %.3f\n", frame, x, y, hit.Box, (read[0] * 256 + read[1]) / 512.0 - 64.0,
                                (read[2] * 256 + read[3]) / 512.0 - 64.0, motion[0], motion[1]);
                        worst = (std::max)(worst, off);
                    }
                lastCamera = toClip;
            }
            std::printf("  motion, %s%s%s: %u pixels compared, %u of them on moving boxes, %u wrong, at most %.4f pixels off\n", deferred ? "deferred" : "forward",
                temporal ? ", TAA" : "", flat ? ", orthographic" : "", compared, moving, wrong, worst);
            XG_CHECK(compared > 5000 && moving > 500 && worst < 0.1);
        }
        for (const char* variable : { "XG_RENDER_OCCLUSION", "XG_RENDER_MESHLETS", "XG_RENDER_MESHLETS_MIN", "XG_RENDER_MESHLET_TRIANGLES" })
            _putenv_s(variable, "");
        XG_CHECK(_problems == problems);
    }

    // A still view settles in 16 frames, then nothing changes; what moves leaves nothing behind; a pan flickers less than with SMAA; zooming
    // doesn't start over, and a cut does; views it isn't for get SMAA. Parts: 0 forward, 1 deferred, 2 the rest.
    template <typename DeviceType, typename... Arguments>
    void TestTemporal(const char* name, int onlyPart, Arguments&&... arguments)
    {
        constexpr uint32_t W = 480;
        constexpr uint32_t H = 270;
        constexpr uint32_t Times = 8;
        using Picture = std::vector<uint8_t>;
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
        const uint64_t view = renderer.CreateRenderView(W, H);
        renderer.SetRenderViewFlags(view, GameViewFlags);
        const Vec3 eye(0.4f, 0.8f, -7.0f);
        const auto look = [&](float x, float fov = 0.8f, float z = 0.0f, float alpha = 1.0f) {
            const SceneCamera main = MainCamera(eye + Vec3(x, 0.0f, z), Vec3(x, 0.1f, z), fov, 0.0f, alpha);
            renderer.SetSceneCameras(&main, 1);
        };
        const auto use = [&](AntiAliasing way) { renderer.SetAntiAliasing(static_cast<uint32_t>(way)); };
        const auto truth = [&]() {
            const uint64_t large = renderer.CreateRenderView(W * Times, H * Times);
            renderer.SetRenderViewFlags(large, GameViewFlags);
            use(AntiAliasing::Off);
            const Picture samples = scene.Draw(large, W * Times, H * Times, 1);
            renderer.DestroyRenderView(large);
            std::vector<float> mean(static_cast<size_t>(W) * H * 3);
            for (uint32_t y = 0; y < H * Times; ++y)
                for (uint32_t x = 0; x < W * Times; ++x)
                    for (uint32_t c = 0; c < 3; ++c)
                        mean[(static_cast<size_t>(y / Times) * W + x / Times) * 3 + c] += LinearOf(samples[(static_cast<size_t>(y) * W * Times + x) * 4 + c]) / (Times * Times);
            return mean;
        };
        const auto draw = [&](AntiAliasing way, int frames) {
            use(way);
            return scene.Draw(view, W, H, frames);
        };
        for (const char* base : { "xg.Forward", "xg.Deferred" })
        {
            if (onlyPart >= 0 && onlyPart != (std::strcmp(base, "xg.Forward") == 0 ? 0 : 1))
                continue;
            XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, base));
            look(0.0f);
            const std::vector<float> still = truth();
            const Picture plain = draw(AntiAliasing::Off, 2);
            const Picture smaa = draw(AntiAliasing::SMAA, 2);
            Picture last = draw(AntiAliasing::TAA, 1);
            uint32_t settled = 1;
            for (uint32_t frame = 2; frame <= 48; ++frame)
            {
                const Picture next = scene.Draw(view, W, H, 1);
                if (next != last)
                    settled = frame;
                last = next;
            }
            const double errors[3] = { EdgeError(plain, plain, still), EdgeError(smaa, plain, still), EdgeError(last, plain, still) };
            std::printf("  %s, still: settled after %u frames, error at edges %.2f off, %.2f SMAA, %.2f TAA\n", base, settled, errors[0], errors[1], errors[2]);
            XG_CHECK(settled <= 16 && errors[2] < errors[1]);
            draw(AntiAliasing::Off, 1);
            renderer.SetRenderQualityTier(XG_RenderQualityMedium);
            XG_CHECK(draw(AntiAliasing::ByQualityTier, 2) == smaa);
            renderer.SetRenderQualityTier(XG_RenderQualityHigh);
            XG_CHECK(draw(AntiAliasing::ByQualityTier, 48) == last);

            constexpr float PanSpeed = 0.013f;
            constexpr int PanFrames = 12;
            std::vector<std::vector<float>> truths;
            std::vector<Picture> pans[3];
            for (int i = 0; i < PanFrames; ++i)
            {
                look(PanSpeed * static_cast<float>(i));
                truths.push_back(truth());
            }
            const AntiAliasing ways[3] = { AntiAliasing::Off, AntiAliasing::SMAA, AntiAliasing::TAA };
            for (int way = 0; way < 3; ++way)
            {
                look(-PanSpeed * 12.0f);
                draw(ways[way], 1);
                for (int i = -11; i < PanFrames; ++i)
                {
                    look(PanSpeed * static_cast<float>(i));
                    Picture picture = scene.Draw(view, W, H, 1);
                    if (i >= 0)
                        pans[way].push_back(std::move(picture));
                }
            }
            double flicker[3] = {};
            double error[3] = {};
            for (int way = 0; way < 3; ++way)
            {
                double sum = 0.0;
                uint64_t count = 0;
                for (int i = 1; i < PanFrames; ++i)
                {
                    error[way] += EdgeError(pans[way][i], pans[0][i], truths[i]) / (PanFrames - 1);
                    for (size_t k = 0; k < truths[i].size(); ++k)
                    {
                        const size_t at = k / 3 * 4 + k % 3;
                        const auto encoded = [](float c) { return 255.0 * (c <= 0.0031308f ? c * 12.92f : 1.055f * std::pow(c, 1.0f / 2.4f) - 0.055f); };
                        const double now = encoded(truths[i][k]);
                        const double then = encoded(truths[i - 1][k]);
                        if (std::fabs(pans[0][i][at] - now) <= 4.0 && std::fabs(pans[0][i - 1][at] - then) <= 4.0)
                            continue;
                        const double off = (pans[way][i][at] - now) - (pans[way][i - 1][at] - then);
                        sum += off * off;
                        ++count;
                    }
                }
                flicker[way] = std::sqrt(sum / static_cast<double>((std::max)(count, uint64_t{ 1 })));
            }
            std::printf("  %s, slow pan: flicker %.2f off, %.2f SMAA, %.2f TAA; error at edges %.2f off, %.2f SMAA, %.2f TAA\n", base, flicker[0], flicker[1], flicker[2],
                error[0], error[1], error[2]);
            XG_CHECK(flicker[2] < flicker[1] && error[2] < error[0]);

            look(0.0f);
            draw(AntiAliasing::TAA, 1);
            float fov = 0.8f;
            for (int i = 0; i < 16; ++i)
            {
                fov *= 0.99f;
                look(0.0f, fov);
                last = scene.Draw(view, W, H, 1);
            }
            const std::vector<float> zoomed = truth();
            const Picture zoomedPlain = draw(AntiAliasing::Off, 1);
            const double zoomErrors[2] = { EdgeError(zoomedPlain, zoomedPlain, zoomed), EdgeError(last, zoomedPlain, zoomed) };
            std::printf("  %s, zoom: error at edges %.2f off, %.2f TAA\n", base, zoomErrors[0], zoomErrors[1]);
            XG_CHECK(zoomErrors[1] < zoomErrors[0] * 0.75);

            look(0.0f);
            draw(AntiAliasing::TAA, 10);
            look(20.0f, 0.8f, 3.0f);
            const Picture cut = scene.Draw(view, W, H, 1);
            const uint64_t fresh = renderer.CreateRenderView(W, H);
            renderer.SetRenderViewFlags(fresh, GameViewFlags);
            XG_CHECK(cut == scene.Draw(fresh, W, H, 1));
            renderer.DestroyRenderView(fresh);
        }

        if (onlyPart >= 0 && onlyPart != 2)
            return;
        look(0.0f);
        SceneDraw ball = {};
        ball.Mesh = CreateBall(renderer, MakeBall(24, 12));
        ball.Material = scene.Material;
        ball.World[0] = ball.World[5] = ball.World[10] = 0.5f;
        ball.World[15] = 1.0f;
        const uint32_t ballSlot = 10;
        const auto put = [&](float x) {
            ball.World[12] = x;
            ball.World[13] = 1.4f;
            ball.World[14] = -2.0f;
            renderer.UpdateSceneDraws(&ballSlot, &ball, 1, 11);
        };
        SceneDraw none = {};
        renderer.UpdateSceneDraws(&ballSlot, &none, 1, 11);
        const Picture empty = draw(AntiAliasing::TAA, 24);
        const Picture emptyPlain = draw(AntiAliasing::Off, 1);
        const float speed = 0.17f;
        std::vector<Picture> covers;
        std::vector<Picture> trails;
        for (const AntiAliasing way : { AntiAliasing::Off, AntiAliasing::TAA })
        {
            use(way);
            for (int i = 0; i < 20; ++i)
            {
                put(-2.0f + speed * static_cast<float>(i));
                (way == AntiAliasing::Off ? covers : trails).push_back(scene.Draw(view, W, H, 1));
            }
        }
        uint32_t left = 0;
        uint32_t trail = 0;
        int most = 0;
        for (size_t i = 6; i < trails.size(); ++i)
            for (uint32_t y = 2; y + 2 < H; ++y)
                for (uint32_t x = 2; x + 2 < W; ++x)
                {
                    const auto covered = [&](size_t frame, int64_t u, int64_t v) {
                        const size_t at = static_cast<size_t>((static_cast<int64_t>(y) + v) * W + x + u) * 4;
                        return std::memcmp(&covers[frame][at], &emptyPlain[at], 3) != 0;
                    };
                    if (!covered(i - 2, 0, 0))
                        continue;
                    bool open = true;
                    for (int64_t v = -2; v <= 2 && open; ++v)
                        for (int64_t u = -2; u <= 2 && open; ++u)
                        {
                            const size_t at = static_cast<size_t>((static_cast<int64_t>(y) + v) * W + x + u) * 4;
                            open = !covered(i, u, v) && !covered(i - 1, u, v) && std::memcmp(&emptyPlain[at], &emptyPlain[(static_cast<size_t>(y) * W + x) * 4], 3) == 0;
                        }
                    if (!open)
                        continue;
                    ++left;
                    const size_t at = (static_cast<size_t>(y) * W + x) * 4;
                    int off = 0;
                    for (int c = 0; c < 3; ++c)
                        off = (std::max)(off, std::abs(static_cast<int>(trails[i][at + c]) - empty[at + c]));
                    most = (std::max)(most, off);
                    trail += off > 2 ? 1 : 0;
                }
        std::printf("  moving ball: %u pixels it left two frames ago, %u still show it (at most %d of 255)\n", left, trail, most);
        XG_CHECK(left > 200 && trail == 0);
        renderer.UpdateSceneDraws(&ballSlot, &none, 1, 11);

        const uint64_t other = renderer.CreateRenderView(W, H);
        RenderViewCamera camera = EdgeScene::Camera(1.0f);
        renderer.SetRenderViewCamera(other, &camera);
        for (const RenderViewFlags flags : { RenderViewFlags::None, RenderViewFlags::HideTestScene, static_cast<RenderViewFlags>(static_cast<uint32_t>(GameViewFlags) | static_cast<uint32_t>(RenderViewFlags::NoClear)) })
        {
            renderer.SetRenderViewFlags(other, flags);
            use(AntiAliasing::SMAA);
            scene.Draw(other, W, H);
            const Picture smaa = scene.Draw(other, W, H);
            use(AntiAliasing::TAA);
            XG_CHECK(smaa == scene.Draw(other, W, H));
        }
        renderer.DestroyRenderView(other);
        for (uint32_t mode = 1; mode <= static_cast<uint32_t>(RenderViewDebugMode::LitEdges); ++mode)
        {
            const RenderViewDebug debug = { sizeof(RenderViewDebug), mode, 0, 0, 0 };
            renderer.SetRenderViewDebug(view, &debug);
            const bool temporal = mode == static_cast<uint32_t>(RenderViewDebugMode::Lighting) || mode == static_cast<uint32_t>(RenderViewDebugMode::ShadowCascades);
            XG_CHECK((draw(AntiAliasing::SMAA, 2) != draw(AntiAliasing::TAA, 2)) == temporal);
        }
        const RenderViewDebug normal = { sizeof(RenderViewDebug), 0, 0, 0, 0 };
        renderer.SetRenderViewDebug(view, &normal);

        std::vector<DebugLine> lines;
        for (int i = 0; i < 20; ++i)
            lines.push_back({ { -3.0f, 0.1f * static_cast<float>(i), -3.0f }, 0xFF20C0FFu, { 3.0f, 0.22f * static_cast<float>(i) - 1.0f, -3.0f }, DebugLineFlags::NoDepthTest });
        renderer.UpdateSceneDraws(nullptr, nullptr, 0, 0);
        draw(AntiAliasing::TAA, 3);
        std::vector<Picture> overlays;
        for (int i = 0; i < 4; ++i)
        {
            renderer.SubmitDebugDraw(lines.data(), static_cast<uint32_t>(lines.size()));
            overlays.push_back(scene.Draw(view, W, H, 1));
        }
        renderer.SubmitDebugDraw(nullptr, 0);
        XG_CHECK(overlays[0] == overlays[1] && overlays[0] == overlays[2] && overlays[0] == overlays[3] && overlays[0] != scene.Draw(view, W, H, 1));

        scene.Build(false);
        look(0.0f, 0.8f, 0.0f, 0.0f);
        const uint64_t large = renderer.CreateRenderView(W * Times, H * Times);
        renderer.SetRenderViewFlags(large, GameViewFlags);
        use(AntiAliasing::Off);
        const Picture samples = scene.Draw(large, W * Times, H * Times, 1);
        renderer.DestroyRenderView(large);
        std::vector<int> darkestIn(static_cast<size_t>(W) * H, 255);
        for (size_t i = 0; i < samples.size() / 4; ++i)
            if (samples[i * 4 + 3] == 255)
            {
                int& darkest = darkestIn[i / (W * Times) / Times * W + i % (W * Times) / Times];
                darkest = (std::min)(darkest, static_cast<int>(samples[i * 4]));
            }
        const Picture smooth = draw(AntiAliasing::TAA, 24);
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
                        darkest = (std::min)(darkest, darkestIn[static_cast<size_t>((static_cast<int64_t>(y) + v) * W + x + u)]);
                darker += darkest < 255 && smooth[at] + 12 < darkest ? 1 : 0;
            }
        std::printf("  TAA: %u half see-through pixels at edges, %u darkened by the background\n", between, darker);
        XG_CHECK(between > 500 && darker == 0);
        XG_CHECK(_problems == problems);
    }
