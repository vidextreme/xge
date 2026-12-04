// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/RenderPipeline.h"
#include <cstring>

namespace xg::rg {

    const char* NameOf(ViewKind kind)
    {
        switch (kind)
        {
        case ViewKind::Scene: return "Scene";
        case ViewKind::Game: return "Game";
        case ViewKind::Preview: return "Preview";
        case ViewKind::Thumbnail: return "Thumbnail";
        }
        return "?";
    }

    RenderFeature& RenderPipeline::Add(xgUniquePtr<RenderFeature> feature)
    {
        _features.push_back(std::move(feature));
        return *_features.back();
    }

    RenderFeature* RenderPipeline::Find(const char* name)
    {
        const uint32_t index = IndexOf(name);
        return index == UINT32_MAX ? nullptr : _features[index].get();
    }

    uint32_t RenderPipeline::IndexOf(const char* name) const
    {
        for (size_t i = 0; i < _features.size(); ++i)
            if (std::strcmp(_features[i]->Name(), name) == 0)
                return static_cast<uint32_t>(i);
        return UINT32_MAX;
    }

    void RenderPipeline::SetupFrame(FrameSetup& setup, FeatureScope scope)
    {
        for (auto& feature : _features)
        {
            if (feature->Scope() != scope || !feature->Enabled() || feature->MinimumTier() > _tier)
                continue;
            setup.Graph.SetFeature(feature->Name());
            feature->SetupFrame(setup);
            setup.Graph.SetFeature(nullptr);
        }
    }

    void RenderPipeline::SetupView(ViewSetup& setup)
    {
        for (size_t i = 0; i < _features.size(); ++i)
        {
            RenderFeature& feature = *_features[i];
            if (feature.Scope() != FeatureScope::View || !feature.Enabled() || feature.MinimumTier() > _tier)
                continue;
            if ((feature.ViewKinds() & ViewKindBit(setup.Kind)) == 0)
                continue;
            if (i < 64 && (setup.DisabledFeatures & (1ull << i)) != 0)
                continue;
            setup.Graph.SetFeature(feature.Name());
            feature.SetupView(setup);
            setup.Graph.SetFeature(nullptr);
        }
    }

    TextureRef AddFullscreenPass(RenderGraph& graph, const char* name, const char* group, TextureRef target, const TextureRef* inputs,
        uint32_t inputCount, rhi::PipelineHandle pipeline, const void* constants, uint32_t constantsSize)
    {
        PassBuilder pass = graph.AddPass(name);
        pass.SetGroup(group);
        for (uint32_t i = 0; i < inputCount; ++i)
            pass.Read(inputs[i]);
        const TextureRef written = pass.WriteColor(target, rhi::LoadOp::Load);
        std::vector<uint8_t> data(static_cast<const uint8_t*>(constants), static_cast<const uint8_t*>(constants) + (constants ? constantsSize : 0));
        pass.SetExecute([pipeline, data](PassContext& context) {
            rhi::CommandList& commands = context.Commands();
            commands.BindPipeline(pipeline);
            if (!data.empty())
                commands.PushConstants(data.data(), static_cast<uint32_t>(data.size()));
            commands.Draw(3);
        });
        return written;
    }

}
