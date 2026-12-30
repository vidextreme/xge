// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The built-in feature xg.EyeAdaptation (pass.exposure.hlsl): the picture gets used to the light. Counts the brightness of the view's HDR
// colour on the GPU and publishes xg.View.Exposure, which the output transform multiplies the picture with.
#pragma once
#include "features/RenderResources.h"
#include "xgRenderPass.h"
#include <functional>
#include <unordered_map>
#include <vector>

namespace xg {

    inline constexpr const char* EyeAdaptationTypeId = "xg.EyeAdaptation";

    // The feature's settings block. Brightness in stops: 1 is twice as bright, 0 is middle grey.
    struct EyeAdaptationSettings
    {
        // How much of the difference to NeutralBrightness is evened out.
        float Strength = 0.6f;
        float NeutralBrightness = 0.0f;
        float MaxBrighten = 3.0f;
        float MaxDarken = 3.0f;
        // Seconds until 90% of a change is done.
        float TimeToDark = 2.0f;
        float TimeToBright = 0.5f;
        // Percent of the picture left out at each end.
        float IgnoreDarkest = 10.0f;
        float IgnoreBrightest = 10.0f;
    };

    const std::vector<XG_RenderSettingDesc>& EyeAdaptationSettingDescs();

    // What the views keep from frame to frame: a buffer each, with the bins and how far it has adapted.
    class EyeAdaptationStore
    {
    public:
        explicit EyeAdaptationStore(rhi::Device& device) : _device(device) {}
        ~EyeAdaptationStore();
        EyeAdaptationStore(const EyeAdaptationStore&) = delete;
        EyeAdaptationStore& operator=(const EyeAdaptationStore&) = delete;

        struct Entry
        {
            rhi::BufferHandle Buffer;
            // The passes have filled the buffer.
            bool Ready = false;
            uint64_t LastUsed = 0;
            // For how many adaptation times Strength has been 0.
            float Off = 0.0f;
        };

        static constexpr uint64_t BufferBytes = 64 * 8 + 8;
        static constexpr uint64_t KeepFrames = 120;

        // The view's entry for this frame, null when its buffer can't be created. restart: it wasn't used the frame before.
        Entry* Acquire(uint64_t view, bool& restart);
        void EndFrame();
        uint32_t Count() const { return static_cast<uint32_t>(_entries.size()); }

    private:
        rhi::Device& _device;
        std::unordered_map<uint64_t, Entry> _entries;
        uint64_t _frame = 1;
    };

    // Adds the passes (made by addPass from a name) and returns the 1 x 1 texture for xg.View.Exposure; none where the picture keeps its
    // brightness: render textures (the view that shows one adapts), Strength 0, a missing pipeline.
    rg::TextureRef AddEyeAdaptation(rg::ViewSetup& setup, RenderResources& resources, const EyeAdaptationSettings& settings,
        const std::function<rg::PassBuilder(const char*)>& addPass);

}
