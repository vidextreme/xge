// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/AntiAliasing.h"
#include "xgLog.h"
#include <cstring>
#include "dxil.pass.fxaa.h"
#include "dxil.pass.smaa.blend.h"
#include "dxil.pass.smaa.edges.h"
#include "dxil.pass.smaa.weights.h"
#include "spv.pass.fxaa.h"
#include "spv.pass.smaa.blend.h"
#include "spv.pass.smaa.edges.h"
#include "spv.pass.smaa.weights.h"

namespace xg {

    namespace
    {
        constexpr rhi::Format EdgeFormat = rhi::Format::RG8Unorm;
        constexpr rhi::Format WeightFormat = rhi::Format::RGBA8Unorm;

        // The parameters of antialiasing.common.hlsli after the inputs.
        struct FilterConstants
        {
            uint32_t Inputs[4] = {};
            float Metrics[4] = {};
        };

        template <size_t DxilVS, size_t DxilPS, size_t SpirvVS, size_t SpirvPS>
        rhi::PipelineHandle CreateFilterPipeline(RenderResources& resources, const char* name, rhi::Format format, const uint8_t (&dxilVS)[DxilVS],
            const uint8_t (&dxilPS)[DxilPS], const uint32_t (&spirvVS)[SpirvVS], const uint32_t (&spirvPS)[SpirvPS])
        {
            const bool dxil = resources.Device->GetCapabilities().Shaders == ShaderFormat::DXIL;
            rhi::GraphicsPipelineDesc desc;
            desc.VS = dxil ? rhi::ShaderBytecode{ dxilVS, sizeof(dxilVS) } : rhi::ShaderBytecode{ spirvVS, sizeof(spirvVS) };
            desc.PS = dxil ? rhi::ShaderBytecode{ dxilPS, sizeof(dxilPS) } : rhi::ShaderBytecode{ spirvPS, sizeof(spirvPS) };
            desc.ColorFormat = format;
            desc.DebugName = name;
            const rhi::PipelineHandle pipeline = resources.Device->CreateGraphicsPipeline(desc);
            if (pipeline)
                resources.Variants.Add(rg::PipelineSource::BuiltIn);
            else
                xg::Log(xg::MessageType::Warning, "[Render] the %s pipeline failed to create; edges stay jagged", name);
            return pipeline;
        }

        bool FxaaReady(RenderResources& resources)
        {
            RenderResources::AntiAliasingPipelines& pipelines = resources.EdgeFilters;
            if (!pipelines.AskedFxaa)
            {
                pipelines.AskedFxaa = true;
                pipelines.Fxaa = CreateFilterPipeline(resources, "FXAA", RenderResources::ViewTargetFormat, shaders::dxil::_passFxaaVS, shaders::dxil::_passFxaaPS,
                    shaders::spirv::_passFxaaVS, shaders::spirv::_passFxaaPS);
            }
            return static_cast<bool>(pipelines.Fxaa);
        }

        bool SmaaReady(RenderResources& resources)
        {
            RenderResources::AntiAliasingPipelines& pipelines = resources.EdgeFilters;
            if (!pipelines.AskedSmaa)
            {
                pipelines.AskedSmaa = true;
                pipelines.Edges = CreateFilterPipeline(resources, "SMAA Edges", EdgeFormat, shaders::dxil::_passSmaaEdgesVS, shaders::dxil::_passSmaaEdgesPS,
                    shaders::spirv::_passSmaaEdgesVS, shaders::spirv::_passSmaaEdgesPS);
                pipelines.Weights = CreateFilterPipeline(resources, "SMAA Weights", WeightFormat, shaders::dxil::_passSmaaWeightsVS, shaders::dxil::_passSmaaWeightsPS,
                    shaders::spirv::_passSmaaWeightsVS, shaders::spirv::_passSmaaWeightsPS);
                pipelines.Blend = CreateFilterPipeline(resources, "SMAA Blend", RenderResources::ViewTargetFormat, shaders::dxil::_passSmaaBlendVS,
                    shaders::dxil::_passSmaaBlendPS, shaders::spirv::_passSmaaBlendVS, shaders::spirv::_passSmaaBlendPS);
            }
            return pipelines.Edges && pipelines.Weights && pipelines.Blend && resources.SmaaArea && resources.SmaaSearch;
        }

        // One pass over the whole target that reads up to two textures of the graph and up to two others.
        void AddFilterPass(rg::ViewSetup& setup, const ViewData& view, const char* name, rhi::PipelineHandle pipeline, rg::TextureRef& target, const rg::TextureInfo* created,
            rhi::LoadOp load, rg::TextureRef first, rg::TextureRef second, uint32_t area = 0, uint32_t search = 0)
        {
            rg::PassBuilder pass = setup.Graph.AddPass(name);
            pass.SetGroup(view.Group);
            pass.Read(first);
            if (second)
                pass.Read(second);
            const float none[4] = {};
            target = pass.WriteColor(created ? pass.CreateTexture(*created) : target, load, none);
            FilterConstants constants;
            constants.Inputs[1] = area;
            constants.Inputs[2] = search;
            constants.Metrics[0] = 1.0f / static_cast<float>(view.View->Width);
            constants.Metrics[1] = 1.0f / static_cast<float>(view.View->Height);
            constants.Metrics[2] = static_cast<float>(view.View->Width);
            constants.Metrics[3] = static_cast<float>(view.View->Height);
            pass.SetExecute([pipeline, constants, first, second](rg::PassContext& context) {
                FilterConstants values = constants;
                values.Inputs[0] = context.BindlessIndex(first);
                if (second)
                    values.Inputs[1] = context.BindlessIndex(second);
                rhi::CommandList& commands = context.Commands();
                commands.BindPipeline(pipeline);
                commands.PushConstants(&values, sizeof(values));
                commands.Draw(3);
            });
        }
    }

    bool WantsAntiAliasing(RenderResources& resources, const RenderViewState& state)
    {
        if (resources.AntiAliasing == AntiAliasing::Off || state.Temporal || HasFlag(state.Flags, RenderViewFlags::NoClear) || state.CameraNoClear || state.Width == 0 || state.Height == 0)
            return false;
        switch (state.DebugMode)
        {
        case RenderViewDebugMode::None:
        case RenderViewDebugMode::Lighting:
        case RenderViewDebugMode::ShadowCascades:
        case RenderViewDebugMode::LitWireframe:
            break;
        default:
            return false;
        }
        return resources.AntiAliasing == AntiAliasing::FXAA ? FxaaReady(resources) : SmaaReady(resources);
    }

    void AddAntiAliasing(rg::ViewSetup& setup, RenderResources& resources)
    {
        const ViewData* view = setup.View.Find<ViewData>();
        ViewResources* targets = setup.View.Find<ViewResources>();
        if (!view || !targets || !targets->Color || !targets->Output || targets->Color.Index == targets->Output.Index || !WantsAntiAliasing(resources, *view->View))
            return;
        const RenderResources::AntiAliasingPipelines& pipelines = resources.EdgeFilters;
        const rg::TextureRef picture = targets->Color;
        if (resources.AntiAliasing != AntiAliasing::FXAA)
        {
            rg::TextureInfo info;
            info.Name = "SMAA Edges";
            info.Size = rg::SizeMode::Absolute;
            info.Width = view->View->Width;
            info.Height = view->View->Height;
            info.Format = EdgeFormat;
            rg::TextureRef edges;
            AddFilterPass(setup, *view, "View.AntiAliasing.Edges", pipelines.Edges, edges, &info, rhi::LoadOp::Clear, picture, {});
            info.Name = "SMAA Weights";
            info.Format = WeightFormat;
            rg::TextureRef weights;
            AddFilterPass(setup, *view, "View.AntiAliasing.Weights", pipelines.Weights, weights, &info, rhi::LoadOp::DontCare, edges, {},
                resources.Device->BindlessIndex(resources.SmaaArea), resources.Device->BindlessIndex(resources.SmaaSearch));
            AddFilterPass(setup, *view, "View.AntiAliasing", pipelines.Blend, targets->Output, nullptr, rhi::LoadOp::DontCare, picture, weights);
        }
        else
            AddFilterPass(setup, *view, "View.AntiAliasing", pipelines.Fxaa, targets->Output, nullptr, rhi::LoadOp::DontCare, picture, {});
        targets->Color = targets->Output;
    }

}
