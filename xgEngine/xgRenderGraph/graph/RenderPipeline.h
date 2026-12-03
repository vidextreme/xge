// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// A render pipeline is an ordered list of features. Frame-scoped features run once per graph (before or after the
// views); view-scoped features run once per view whose kind they accept, adding passes and sharing data through the
// frame and view blackboards.
#pragma once
#include "graph/Blackboard.h"
#include "graph/RenderGraph.h"
#include <memory>
#include <vector>

namespace xg::rg {

    enum class ViewKind : uint8_t { Scene = 0, Game, Preview, Thumbnail };

    inline constexpr uint32_t ViewKindBit(ViewKind kind) { return 1u << static_cast<uint32_t>(kind); }
    inline constexpr uint32_t AllViewKinds = 0xFu;
    const char* NameOf(ViewKind kind);

    enum class FeatureScope : uint8_t { BeforeViews = 0, View, AfterViews };
    enum class QualityTier : uint8_t { Low = 0, Medium, High };

    struct FrameSetup
    {
        RenderGraph& Graph;
        Blackboard& Frame;
    };

    struct ViewSetup
    {
        RenderGraph& Graph;
        Blackboard& Frame;
        Blackboard& View;
        ViewKind Kind = ViewKind::Scene;
        // Bit i set: the pipeline's feature i is off for this view.
        uint64_t DisabledFeatures = 0;
    };

    class RenderFeature
    {
    public:
        RenderFeature(const char* name, FeatureScope scope, uint32_t viewKinds = AllViewKinds, QualityTier minimumTier = QualityTier::Low)
            : _name(name), _scope(scope), _viewKinds(viewKinds), _minimumTier(minimumTier) {}
        virtual ~RenderFeature() = default;

        virtual void SetupFrame(FrameSetup&) {}
        virtual void SetupView(ViewSetup&) {}

        const char* Name() const { return _name; }
        FeatureScope Scope() const { return _scope; }
        uint32_t ViewKinds() const { return _viewKinds; }
        QualityTier MinimumTier() const { return _minimumTier; }
        bool Enabled() const { return _enabled; }
        void SetEnabled(bool enabled) { _enabled = enabled; }

    private:
        const char* _name;
        FeatureScope _scope;
        uint32_t _viewKinds;
        QualityTier _minimumTier;
        bool _enabled = true;
    };

    class RenderPipeline
    {
    public:
        explicit RenderPipeline(const char* name) : _name(name) {}

        RenderFeature& Add(std::unique_ptr<RenderFeature> feature);
        RenderFeature* Find(const char* name);
        uint32_t IndexOf(const char* name) const;

        void SetupFrame(FrameSetup& setup, FeatureScope scope);
        void SetupView(ViewSetup& setup);

        const char* Name() const { return _name; }
        QualityTier Tier() const { return _tier; }
        void SetTier(QualityTier tier) { _tier = tier; }
        const std::vector<std::unique_ptr<RenderFeature>>& Features() const { return _features; }

    private:
        const char* _name;
        QualityTier _tier = QualityTier::High;
        std::vector<std::unique_ptr<RenderFeature>> _features;
    };

    // A raster pass that draws one fullscreen triangle with pipeline into target (load preserved), reading inputs.
    // constants go to the push constants. The pipeline takes no vertex input.
    TextureRef AddFullscreenPass(RenderGraph& graph, const char* name, const char* group, TextureRef target, const TextureRef* inputs,
        uint32_t inputCount, rhi::PipelineHandle pipeline, const void* constants, uint32_t constantsSize);

}
