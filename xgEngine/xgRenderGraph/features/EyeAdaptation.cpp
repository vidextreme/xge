// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/EyeAdaptation.h"
#include <algorithm>
#include <cmath>
#include <cstddef>

namespace xg {

    namespace {
        // pass.exposure.hlsl.
        struct ExposureConstants
        {
            uint32_t Color = 0;
            uint32_t Buffer = 0;
            uint32_t Output = 0;
            uint32_t Step = 0;
            float Width = 0.0f;
            float Height = 0.0f;
            float Strength = 0.0f;
            float Neutral = 0.0f;
            float MaxBrighten = 0.0f;
            float MaxDarken = 0.0f;
            float ShareToDark = 0.0f;
            float ShareToBright = 0.0f;
            float IgnoreDarkest = 0.0f;
            float IgnoreBrightest = 0.0f;
            // 0 goes on, 1 takes the target at once, 2 starts from an exposure that changes nothing.
            float Start = 0.0f;
            float Padding = 0.0f;
        };
        static_assert(sizeof(ExposureConstants) == 64, "ExposureConstants is XGInputs and XGParams[0..2]");

        // Of the way left, what a frame goes: 90% of the way after time.
        float ShareOf(float seconds, float time)
        {
            constexpr float ln10 = 2.302585f;
            return time > 0.0f ? 1.0f - std::exp(-seconds * ln10 / time) : 1.0f;
        }

        // After this many adaptation times nothing is left of a change.
        constexpr float TimesToSettle = 5.0f;
    }

    const std::vector<XG_RenderSettingDesc>& EyeAdaptationSettingDescs()
    {
        constexpr uint32_t size = sizeof(XG_RenderSettingDesc);
        constexpr uint32_t mood = XG_RenderSettingInMood;
        static const std::vector<XG_RenderSettingDesc> _descs = {
            { size, XG_RenderSettingFloat, offsetof(EyeAdaptationSettings, Strength), mood, "Strength", nullptr, 0.0f, 1.0f },
            { size, XG_RenderSettingFloat, offsetof(EyeAdaptationSettings, NeutralBrightness), mood, "NeutralBrightness", "Neutral Brightness", -8.0f, 8.0f },
            { size, XG_RenderSettingFloat, offsetof(EyeAdaptationSettings, MaxBrighten), mood, "MaxBrighten", "Max Brighten", 0.0f, 8.0f },
            { size, XG_RenderSettingFloat, offsetof(EyeAdaptationSettings, MaxDarken), mood, "MaxDarken", "Max Darken", 0.0f, 8.0f },
            { size, XG_RenderSettingFloat, offsetof(EyeAdaptationSettings, TimeToDark), mood, "TimeToDark", "Time to Dark", 0.0f, 30.0f },
            { size, XG_RenderSettingFloat, offsetof(EyeAdaptationSettings, TimeToBright), mood, "TimeToBright", "Time to Bright", 0.0f, 30.0f },
            { size, XG_RenderSettingFloat, offsetof(EyeAdaptationSettings, IgnoreDarkest), 0, "IgnoreDarkest", "Ignore Darkest", 0.0f, 100.0f },
            { size, XG_RenderSettingFloat, offsetof(EyeAdaptationSettings, IgnoreBrightest), 0, "IgnoreBrightest", "Ignore Brightest", 0.0f, 100.0f },
        };
        return _descs;
    }

    EyeAdaptationStore::~EyeAdaptationStore()
    {
        for (auto& [view, entry] : _entries)
            if (entry.Buffer)
                _device.DestroyBuffer(entry.Buffer);
    }

    EyeAdaptationStore::Entry* EyeAdaptationStore::Acquire(uint64_t view, bool& restart)
    {
        Entry& entry = _entries[view];
        restart = entry.LastUsed + 1 != _frame;
        entry.LastUsed = _frame;
        if (!entry.Buffer)
            entry.Buffer = _device.CreateBuffer({ BufferBytes, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Device, "Eye Adaptation" });
        return entry.Buffer ? &entry : nullptr;
    }

    void EyeAdaptationStore::EndFrame()
    {
        for (auto entry = _entries.begin(); entry != _entries.end();)
        {
            if (_frame - entry->second.LastUsed <= KeepFrames)
            {
                ++entry;
                continue;
            }
            if (entry->second.Buffer)
                _device.DestroyBuffer(entry->second.Buffer);
            entry = _entries.erase(entry);
        }
        ++_frame;
    }

    rg::TextureRef AddEyeAdaptation(rg::ViewSetup& setup, RenderResources& resources, const EyeAdaptationSettings& settings,
        const std::function<rg::PassBuilder(const char*)>& addPass)
    {
        const ViewData* view = setup.View.Find<ViewData>();
        const ViewResources* targets = setup.View.Find<ViewResources>();
        if (!view || !targets || !targets->Color || !resources.ExposurePipeline || !resources.EyeAdaptation || view->View->Target || view->View->UIOnly)
            return {};
        const RenderViewState& state = *view->View;
        const float seconds = resources.FrameSeconds;
        const float slowest = (std::max)(settings.TimeToDark, settings.TimeToBright);
        bool restart = false;
        EyeAdaptationStore::Entry* entry = resources.EyeAdaptation->Acquire(state.Id, restart);
        if (!entry)
            return {};
        restart = restart || state.History.Cut || !entry->Ready;
        const bool wasOff = entry->Off >= TimesToSettle;
        if (settings.Strength > 0.0f)
            entry->Off = 0.0f;
        else if (restart || slowest <= 0.0f)
            entry->Off = TimesToSettle;
        else
            entry->Off = (std::min)(entry->Off + seconds / slowest, TimesToSettle);
        if (entry->Off >= TimesToSettle)
            return {};
        const uint32_t index = resources.Device->BufferIndex(entry->Buffer);
        if (index == rhi::InvalidBindless)
            return {};

        ExposureConstants constants;
        constants.Buffer = index;
        constants.Width = static_cast<float>(state.Width);
        constants.Height = static_cast<float>(state.Height);
        constants.Strength = settings.Strength;
        constants.Neutral = settings.NeutralBrightness;
        constants.MaxBrighten = settings.MaxBrighten;
        constants.MaxDarken = settings.MaxDarken;
        constants.ShareToDark = ShareOf(seconds, settings.TimeToDark);
        constants.ShareToBright = ShareOf(seconds, settings.TimeToBright);
        constants.IgnoreDarkest = settings.IgnoreDarkest * 0.01f;
        constants.IgnoreBrightest = settings.IgnoreBrightest * 0.01f;
        constants.Start = restart && !wasOff ? 1.0f : wasOff ? 2.0f : 0.0f;

        const rhi::PipelineHandle pipeline = resources.ExposurePipeline;
        const rg::TextureRef color = targets->Color;
        rg::BufferRef buffer = setup.Graph.ImportBuffer("Eye Adaptation", entry->Buffer, EyeAdaptationStore::BufferBytes,
            entry->Ready ? rhi::BufferState::Storage : rhi::BufferState::Undefined, rhi::BufferState::Storage);
        entry->Ready = true;
        rg::PassBuilder measure = addPass("Measure");
        measure.Read(color);
        buffer = measure.Write(buffer, rg::BufferAccess::StorageWrite);
        measure.SetExecute([pipeline, constants, color, buffer, width = state.Width, height = state.Height](rg::PassContext& context) {
            constexpr uint32_t groupPixels = 32;
            ExposureConstants values = constants;
            values.Color = context.BindlessIndex(color) | RenderResources::LinearInputBit;
            rhi::CommandList& commands = context.Commands();
            commands.BindPipeline(pipeline);
            commands.PushConstants(&values, sizeof(values));
            commands.Dispatch(1, 1, 1);
            commands.BufferBarrier(context.Buffer(buffer), rhi::BufferState::Storage, rhi::BufferState::Storage);
            values.Step = 1;
            commands.PushConstants(&values, sizeof(values));
            commands.Dispatch((width + groupPixels - 1) / groupPixels, (height + groupPixels - 1) / groupPixels, 1);
        });
        rg::PassBuilder adapt = addPass("Adapt");
        rg::TextureInfo info;
        info.Name = "View Exposure";
        info.Size = rg::SizeMode::Absolute;
        info.Width = 1;
        info.Height = 1;
        info.Format = RenderResources::SceneColorFormat;
        buffer = adapt.Write(buffer, rg::BufferAccess::StorageWrite);
        const rg::TextureRef exposure = adapt.WriteStorage(adapt.CreateTexture(info), rhi::LoadOp::DontCare);
        adapt.SetExecute([pipeline, constants, exposure](rg::PassContext& context) {
            ExposureConstants values = constants;
            values.Output = context.StorageIndex(exposure) | RenderResources::LinearInputBit;
            values.Step = 2;
            rhi::CommandList& commands = context.Commands();
            commands.BindPipeline(pipeline);
            commands.PushConstants(&values, sizeof(values));
            commands.Dispatch(1, 1, 1);
        });
        return exposure;
    }

}
