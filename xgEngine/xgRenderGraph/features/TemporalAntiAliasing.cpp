// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/TemporalAntiAliasing.h"
#include "features/Velocity.h"
#include "xgLog.h"
#include <algorithm>
#include <cstring>
#include "dxil.pass.temporal.h"
#include "spv.pass.temporal.h"

namespace xg {

    namespace
    {
        // The places in a pixel a view is drawn at, in turn.
        constexpr uint32_t Places = 16;
        // The new frame's share once enough frames came together, and how far (standard deviations) the past may be off.
        constexpr float Share = 0.1f;
        constexpr float Reach = 1.0f;
        // A still picture: after Settling frames the past is taken as it is for as many more, all counting the same, then the picture
        // stays.
        constexpr uint32_t Settling = 8;

        struct TemporalConstants
        {
            uint32_t Inputs[4] = {};
            float Metrics[4] = {};
            float Values[4] = {};
        };

        float Halton(uint32_t index, uint32_t base)
        {
            float result = 0.0f;
            float part = 1.0f;
            for (; index > 0; index /= base)
            {
                part /= static_cast<float>(base);
                result += part * static_cast<float>(index % base);
            }
            return result;
        }

        // In pixels; the mean of all places is the middle of the pixel.
        void PlaceOf(uint32_t frame, float (&place)[2])
        {
            constexpr uint32_t Bases[2] = { 2, 3 };
            for (int axis = 0; axis < 2; ++axis)
            {
                float mean = 0.0f;
                for (uint32_t i = 1; i <= Places; ++i)
                    mean += Halton(i, Bases[axis]) / static_cast<float>(Places);
                place[axis] = Halton(frame % Places + 1, Bases[axis]) - mean;
            }
        }

        uint64_t PastKey(uint64_t view)
        {
            return 0x54656D7000000000ull ^ view;
        }
    }

    bool WantsTemporalAntiAliasing(RenderResources& resources, const RenderViewState& state, rg::ViewKind kind)
    {
        if (resources.AntiAliasing != AntiAliasing::TAA || kind != rg::ViewKind::Game || state.Target || !resources.History || HasFlag(state.Flags, RenderViewFlags::NoClear)
            || state.CameraNoClear || state.Width == 0 || state.Height == 0 || !resources.CameraVelocityPipeline || !resources.SceneVelocityPipeline
            || (state.DebugMode != RenderViewDebugMode::None && state.DebugMode != RenderViewDebugMode::Lighting && state.DebugMode != RenderViewDebugMode::ShadowCascades))
            return false;
        RenderResources::AntiAliasingPipelines& pipelines = resources.EdgeFilters;
        if (!pipelines.AskedTemporal)
        {
            pipelines.AskedTemporal = true;
            const bool dxil = resources.Device->GetCapabilities().Shaders == ShaderFormat::DXIL;
            rhi::GraphicsPipelineDesc desc;
            desc.VS = dxil ? rhi::ShaderBytecode{ shaders::dxil::_passTemporalVS, sizeof(shaders::dxil::_passTemporalVS) }
                           : rhi::ShaderBytecode{ shaders::spirv::_passTemporalVS, sizeof(shaders::spirv::_passTemporalVS) };
            desc.PS = dxil ? rhi::ShaderBytecode{ shaders::dxil::_passTemporalPS, sizeof(shaders::dxil::_passTemporalPS) }
                           : rhi::ShaderBytecode{ shaders::spirv::_passTemporalPS, sizeof(shaders::spirv::_passTemporalPS) };
            desc.ColorFormat = RenderResources::SceneColorFormat;
            desc.ExtraColorFormats[0] = RenderResources::SceneColorFormat;
            desc.DebugName = "Temporal Anti-Aliasing";
            pipelines.Temporal = resources.Device->CreateGraphicsPipeline(desc);
            if (pipelines.Temporal)
                resources.Variants.Add(rg::PipelineSource::BuiltIn);
            else
                xg::Log(xg::MessageType::Warning, "[Render] the temporal anti-aliasing pipeline failed to create; views get SMAA");
        }
        return static_cast<bool>(pipelines.Temporal);
    }

    void PlanTemporalAntiAliasing(ViewData& view, bool still)
    {
        const RenderViewState& state = *view.View;
        const ViewHistory& history = state.History;
        view.TemporalShare = (std::max)(Share, 1.0f / static_cast<float>(history.TemporalFrames + 1));
        view.TemporalKeepsPast = false;
        const uint32_t frames = still ? history.StillFrames : 0;
        if (frames >= Settling * 2)
        {
            view.TemporalShare = 0.0f;
            return;
        }
        if (frames >= Settling)
        {
            view.TemporalShare = 1.0f / static_cast<float>(frames + 1);
            view.TemporalKeepsPast = true;
        }
        float place[2];
        PlaceOf(history.TemporalFrames, place);
        view.Shift[0] = place[0] * 2.0f / static_cast<float>(state.Width);
        view.Shift[1] = place[1] * 2.0f / static_cast<float>(state.Height);
        for (int row = 0; row < 4; ++row)
            for (int axis = 0; axis < 2; ++axis)
                view.ViewProjection[row * 4 + axis] += view.Shift[axis] * view.ViewProjection[row * 4 + 3];
    }

    void AddTemporalAntiAliasing(rg::ViewSetup& setup, RenderResources& resources)
    {
        ViewData* view = setup.View.Find<ViewData>();
        ViewResources* targets = setup.View.Find<ViewResources>();
        if (!view || !view->View->Temporal || !targets || !targets->Color || !targets->Depth)
            return;
        const RenderViewState& state = *view->View;
        const rg::TextureRef velocity = VelocityOf(setup);
        rhi::TextureDesc desc;
        desc.Width = state.Width;
        desc.Height = state.Height;
        desc.Format = RenderResources::SceneColorFormat;
        desc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::ColorTarget;
        desc.DebugName = "Temporal Anti-Aliasing";
        rg::HistoryStore::Pair pair;
        if (!velocity || !resources.History->Acquire(PastKey(state.Id), desc, pair))
            return;
        const bool past = pair.PreviousValid && state.History.TemporalFrames > 0;
        const rg::TextureRef color = targets->Color;
        const rg::TextureRef depth = targets->Depth;
        rg::PassBuilder pass = setup.Graph.AddPass("View.TemporalAA");
        pass.SetGroup(view->Group);
        pass.Read(color);
        pass.Read(depth);
        pass.Read(velocity);
        rg::TextureRef before;
        if (past)
        {
            before = setup.Graph.ImportTexture("Temporal Color (Previous)", pair.Previous, state.Width, state.Height, desc.Format, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
            pass.Read(before);
        }
        const rg::TextureRef kept = setup.Graph.ImportTexture("Temporal Color", pair.Current, state.Width, state.Height, desc.Format, pair.CurrentState, rhi::TextureState::ShaderRead);
        pass.WriteColor(kept, rhi::LoadOp::DontCare);
        rg::TextureInfo info;
        info.Name = "View Smoothed Color";
        info.Size = rg::SizeMode::Absolute;
        info.Width = state.Width;
        info.Height = state.Height;
        info.Format = RenderResources::SceneColorFormat;
        targets->Color = pass.WriteColor(pass.CreateTexture(info), rhi::LoadOp::DontCare);
        TemporalConstants constants;
        constants.Metrics[0] = 1.0f / static_cast<float>(state.Width);
        constants.Metrics[1] = 1.0f / static_cast<float>(state.Height);
        constants.Metrics[2] = static_cast<float>(state.Width);
        constants.Metrics[3] = static_cast<float>(state.Height);
        constants.Values[0] = view->TemporalShare;
        constants.Values[1] = Reach;
        constants.Values[2] = view->TemporalKeepsPast ? 1.0f : 0.0f;
        constants.Values[3] = past ? 1.0f : 0.0f;
        pass.SetExecute([pipeline = resources.EdgeFilters.Temporal, constants, color, before, velocity, depth, past](rg::PassContext& context) {
            TemporalConstants values = constants;
            values.Inputs[0] = context.BindlessIndex(color);
            values.Inputs[1] = past ? context.BindlessIndex(before) : 0;
            values.Inputs[2] = context.BindlessIndex(velocity);
            values.Inputs[3] = context.BindlessIndex(depth);
            rhi::CommandList& commands = context.Commands();
            commands.BindPipeline(pipeline);
            commands.PushConstants(&values, sizeof(values));
            commands.Draw(3);
        });
        view->Smoothed = true;
    }

}
