// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/AmbientOcclusion.h"
#include "xgLog.h"
#include <algorithm>
#include <cmath>
#include <cstddef>
#include "dxil.pass.sdao.h"
#include "dxil.pass.sdao.blur.h"
#include "dxil.pass.sdao.grow.h"
#include "spv.pass.sdao.h"
#include "spv.pass.sdao.blur.h"
#include "spv.pass.sdao.grow.h"

namespace xg {

    namespace
    {
        constexpr rhi::Format OcclusionFormat = rhi::Format::RGBA8Unorm;

        // The parameters of sdao.common.hlsli and pass.sdao.hlsl after the inputs.
        struct OcclusionConstants
        {
            uint32_t Inputs[4] = {};
            float Right[3] = {};
            float TangentX = 0.0f;
            float Up[3] = {};
            float TangentY = 0.0f;
            float DepthScale = 0.0f;
            float DepthOffset = 0.0f;
            float Perspective = 0.0f;
            float Step = 1.0f;
            float Size[2] = {};
            float Radius = 0.0f;
            float Samples = 0.0f;
            float Intensity = 0.0f;
            float Contrast = 0.0f;
            float Bias = 0.0f;
            float Hardness = 0.0f;
            float FalloffStart = 0.0f;
            float FalloffDistance = 0.0f;
            float FlatDistance = 0.0f;
            float HasNormals = 0.0f;
        };
        static_assert(sizeof(OcclusionConstants) == 112, "OcclusionConstants must match sdao.common.hlsli");

        // The view's axes, angles and depth range out of its view-projection; false for one that isn't a camera's.
        bool ReadView(const float (&m)[16], OcclusionConstants& constants)
        {
            const auto column = [&m](int c, float (&axis)[3]) {
                for (int row = 0; row < 3; ++row)
                    axis[row] = m[row * 4 + c];
                return std::sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]);
            };
            float along[3], depth[3];
            const float right = column(0, constants.Right);
            const float up = column(1, constants.Up);
            const float steepness = column(2, depth);
            const float forward = column(3, along);
            if (!(right > 1e-12f) || !(up > 1e-12f) || !(steepness > 1e-12f))
                return false;
            for (int k = 0; k < 3; ++k)
            {
                constants.Right[k] /= right;
                constants.Up[k] /= up;
            }
            constants.TangentX = 1.0f / right;
            constants.TangentY = 1.0f / up;
            constants.Perspective = forward > 0.5f ? 1.0f : 0.0f;
            constants.DepthScale = forward > 0.5f ? depth[0] * along[0] + depth[1] * along[1] + depth[2] * along[2] : steepness;
            constants.DepthOffset = forward > 0.5f ? m[14] - constants.DepthScale * m[15] : 0.0f;
            constants.FlatDistance = constants.TangentY * 1.73f;
            return true;
        }

        template <size_t DxilVS, size_t DxilPS, size_t SpirvVS, size_t SpirvPS>
        rhi::PipelineHandle CreateOcclusionPipeline(RenderResources& resources, const char* name, const uint8_t (&dxilVS)[DxilVS], const uint8_t (&dxilPS)[DxilPS],
            const uint32_t (&spirvVS)[SpirvVS], const uint32_t (&spirvPS)[SpirvPS])
        {
            const bool dxil = resources.Device->GetCapabilities().Shaders == ShaderFormat::DXIL;
            rhi::GraphicsPipelineDesc desc;
            desc.VS = dxil ? rhi::ShaderBytecode{ dxilVS, sizeof(dxilVS) } : rhi::ShaderBytecode{ spirvVS, sizeof(spirvVS) };
            desc.PS = dxil ? rhi::ShaderBytecode{ dxilPS, sizeof(dxilPS) } : rhi::ShaderBytecode{ spirvPS, sizeof(spirvPS) };
            desc.ColorFormat = OcclusionFormat;
            desc.Blend = rhi::BlendMode::Opaque;
            desc.DebugName = name;
            const rhi::PipelineHandle pipeline = resources.Device->CreateGraphicsPipeline(desc);
            if (pipeline)
                resources.Variants.Add(rg::PipelineSource::BuiltIn);
            return pipeline;
        }

        bool PipelinesReady(RenderResources& resources)
        {
            RenderResources::OcclusionPipelines& pipelines = resources.AmbientOcclusion;
            if (!pipelines.Asked)
            {
                pipelines.Asked = true;
                pipelines.Occlusion = CreateOcclusionPipeline(resources, "Ambient Occlusion", shaders::dxil::_passSdaoVS, shaders::dxil::_passSdaoPS,
                    shaders::spirv::_passSdaoVS, shaders::spirv::_passSdaoPS);
                pipelines.Blur = CreateOcclusionPipeline(resources, "Ambient Occlusion Blur", shaders::dxil::_passSdaoBlurVS, shaders::dxil::_passSdaoBlurPS,
                    shaders::spirv::_passSdaoBlurVS, shaders::spirv::_passSdaoBlurPS);
                pipelines.Grow = CreateOcclusionPipeline(resources, "Ambient Occlusion Grow", shaders::dxil::_passSdaoGrowVS, shaders::dxil::_passSdaoGrowPS,
                    shaders::spirv::_passSdaoGrowVS, shaders::spirv::_passSdaoGrowPS);
                if (!pipelines.Occlusion || !pipelines.Blur || !pipelines.Grow)
                    xg::Log(xg::MessageType::Warning, "[Render] an ambient occlusion pipeline failed to create; there is no ambient occlusion");
            }
            return pipelines.Occlusion && pipelines.Blur && pipelines.Grow;
        }
    }

    const std::vector<XG_RenderSettingDesc>& AmbientOcclusionSettingDescs()
    {
        constexpr uint32_t size = sizeof(XG_RenderSettingDesc);
        constexpr uint32_t mood = XG_RenderSettingInMood;
        static const std::vector<XG_RenderSettingDesc> _descs = {
            { size, XG_RenderSettingFloat, offsetof(AmbientOcclusionSettings, Intensity), mood, "Intensity", nullptr, 0.0f, 2.0f },
            { size, XG_RenderSettingFloat, offsetof(AmbientOcclusionSettings, Radius), mood, "Radius", nullptr, 0.05f, 3.0f },
            { size, XG_RenderSettingFloat, offsetof(AmbientOcclusionSettings, Contrast), mood, "Contrast", nullptr, 0.5f, 4.0f },
            { size, XG_RenderSettingFloat, offsetof(AmbientOcclusionSettings, DirectLight), mood, "DirectLight", "Direct Light", 0.0f, 1.0f },
            { size, XG_RenderSettingFloat, offsetof(AmbientOcclusionSettings, FalloffStart), 0, "FalloffStart", "Falloff Start", 0.0f, 1.0f },
            { size, XG_RenderSettingFloat, offsetof(AmbientOcclusionSettings, FalloffDistance), 0, "FalloffDistance", "Falloff Distance", 0.1f, 3.0f },
            { size, XG_RenderSettingFloat, offsetof(AmbientOcclusionSettings, Hardness), 0, "Hardness", nullptr, 1.0f, 60.0f },
            { size, XG_RenderSettingFloat, offsetof(AmbientOcclusionSettings, Bias), 0, "Bias", nullptr, 0.0f, 0.1f },
            { size, XG_RenderSettingInt, offsetof(AmbientOcclusionSettings, Samples), 0, "Samples", nullptr, 8.0f, 16.0f },
            { size, XG_RenderSettingBool, offsetof(AmbientOcclusionSettings, HalfResolution), 0, "HalfResolution", "Half Resolution", 0.0f, 0.0f },
        };
        return _descs;
    }

    rg::TextureRef AddAmbientOcclusion(rg::ViewSetup& setup, RenderResources& resources, const AmbientOcclusionSettings& settings,
        const std::function<rg::PassBuilder(const char*)>& addPass)
    {
        const ViewData* view = setup.View.Find<ViewData>();
        const ViewResources* targets = setup.View.Find<ViewResources>();
        const ViewGBuffer* gbuffer = setup.View.Find<ViewGBuffer>();
        OcclusionConstants constants;
        const bool drawn = (gbuffer && gbuffer->Normal) || setup.View.Find<ViewDepthDrawn>();
        if (!view || !targets || !targets->Depth || !drawn || settings.Intensity <= 0.0f || !ReadView(view->ViewProjection, constants)
            || !PipelinesReady(resources))
            return {};
        const uint32_t width = view->View->Width;
        const uint32_t height = view->View->Height;
        const uint32_t step = settings.HalfResolution != 0 ? 2 : 1;
        constants.Step = static_cast<float>(step);
        constants.Size[0] = static_cast<float>(width);
        constants.Size[1] = static_cast<float>(height);
        constants.Radius = settings.Radius;
        constants.Samples = settings.Samples < 12 ? 8.0f : 16.0f;
        constants.Intensity = settings.Intensity;
        constants.Contrast = settings.Contrast;
        constants.Bias = settings.Bias;
        constants.Hardness = settings.Hardness;
        constants.FalloffStart = settings.FalloffStart;
        constants.FalloffDistance = settings.FalloffDistance;
        const rg::TextureRef normals = gbuffer ? gbuffer->Normal : rg::TextureRef{};
        constants.HasNormals = normals ? 1.0f : 0.0f;

        const auto add = [&](const char* name, rhi::PipelineHandle pipeline, rg::TextureRef first, rg::TextureRef second, uint32_t divisor) {
            rg::PassBuilder pass = addPass(name);
            pass.Read(first);
            if (second)
                pass.Read(second);
            rg::TextureInfo info;
            info.Name = "Ambient Occlusion";
            info.Size = rg::SizeMode::Absolute;
            info.Width = (width + divisor - 1) / divisor;
            info.Height = (height + divisor - 1) / divisor;
            info.Format = OcclusionFormat;
            const rg::TextureRef written = pass.WriteColor(pass.CreateTexture(info), rhi::LoadOp::DontCare);
            pass.SetExecute([pipeline, constants, first, second](rg::PassContext& context) {
                OcclusionConstants values = constants;
                values.Inputs[0] = context.BindlessIndex(first);
                values.Inputs[1] = second ? context.BindlessIndex(second) : rhi::InvalidBindless;
                rhi::CommandList& commands = context.Commands();
                commands.BindPipeline(pipeline);
                commands.PushConstants(&values, sizeof(values));
                commands.Draw(3);
            });
            return written;
        };
        const RenderResources::OcclusionPipelines& pipelines = resources.AmbientOcclusion;
        rg::TextureRef result = add("Occlusion", pipelines.Occlusion, targets->Depth, normals, step);
        result = add("Blur 1", pipelines.Blur, result, {}, step);
        result = add("Blur 2", pipelines.Blur, result, {}, step);
        return step == 1 ? result : add("Grow", pipelines.Grow, result, targets->Depth, 1);
    }

}
