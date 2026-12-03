// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The render feature registry (xgRenderPass.h): feature types registered by modules, the instances that run, and the
// gap features that run them inside the base pipeline. Every table call is checked against the instance's slots; an
// instance that fails or misuses one is disabled and logged once, and whatever it declared in that setup is rolled back,
// so it never breaks the frame.
#pragma once
#include "features/RenderResources.h"
#include "xgRenderPass.h"
#include <string>
#include <unordered_set>
#include <vector>

namespace xg {

    struct ExternalSlot
    {
        std::string Name;
        std::string Default;
        uint32_t Access = 0;
        uint32_t Format = 0;
        uint32_t Flags = 0;
    };

    struct ExternalFeatureType
    {
        uint64_t Handle = 0;
        uint32_t Owner = 0;
        std::string Id;
        std::string DisplayName;
        uint32_t DefaultGap = 0;
        uint32_t AllowedGaps = 0;
        uint32_t ViewKinds = 0;
        uint32_t Flags = 0;
        std::vector<ExternalSlot> Slots;
        XG_RenderSetupFn Setup = nullptr;
        XG_RenderCreateFn Create = nullptr;
        XG_RenderDestroyFn Destroy = nullptr;
        void* User = nullptr;
    };

    // Where a slot's entry is: the view's own colour or depth, or an entry of ExternalSlots.
    struct ExternalBinding
    {
        enum class Kind : uint8_t { ViewColor, ViewDepth, Entry };
        Kind Target = Kind::ViewColor;
        // Entry name ("game.WaterMask"), without "new:".
        std::string Entry;
        // Bound with "new:": the instance publishes the entry.
        bool Creates = false;
    };

    struct ExternalFeature
    {
        uint64_t Id = 0;
        uint32_t Owner = 0;
        uint64_t Type = 0;
        // "<type id>" or "<type id>/<name>", for logs and pass names.
        std::string Key;
        std::string Name;
        uint32_t Gap = 0;
        uint32_t ViewKinds = 0;
        int32_t Order = 0;
        uint64_t Sequence = 0;
        std::vector<ExternalBinding> Bindings;
        void* User = nullptr;
        // User came from the type's Create, so Destroy frees it.
        bool Created = false;
        bool Enabled = true;
        bool Failed = false;
    };

    // Entries features publish for the ones after them, besides xg.View.Color and xg.View.Depth (view blackboard).
    struct ExternalSlots
    {
        std::vector<std::pair<std::string, rg::TextureRef>> Entries;
    };

    class ExternalFeatures
    {
    public:
        static constexpr uint64_t TypeHandleBit = 1ull << 63;

        ExternalFeatures();

        uint64_t RegisterType(uint32_t owner, const XG_RenderFeatureTypeDesc* desc);
        bool UnregisterType(uint64_t type);
        uint64_t FindType(const char* id) const;
        // Fills up to capacity infos (in registration order) and returns how many types there are.
        uint32_t GetTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const;
        bool GetTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const;

        uint64_t Add(uint32_t owner, uint64_t type, const XG_RenderFeatureDesc* desc);
        bool Remove(uint64_t id);
        // Drops a module's types with all their instances, and the instances it added, without calling the module.
        // Instances it added of other modules' types are freed through those types' Destroy.
        uint32_t UnregisterOwner(uint32_t owner);
        void SetEnabled(uint64_t id, bool enabled);
        int32_t State(uint64_t id) const;

        // The renderer's frame counter, given to features (XG_RenderViewInfo::Frame).
        void BeginFrame(uint64_t frame) { _frame = frame; }

        // Runs the instances of a gap for one view (called by the gap features).
        void Run(uint32_t gap, rg::ViewSetup& setup, RenderResources& resources);

        ExternalFeature* Find(uint64_t id);
        const ExternalFeatureType* FindTypeOf(uint64_t type) const;
        void Fail(uint64_t id, const char* stage, const char* reason);
        uint64_t Frame() const { return _frame; }
        bool AllDisabled() const { return _allDisabled; }
        const std::vector<ExternalFeature>& Instances() const { return _features; }

    private:
        void DestroyInstance(const ExternalFeature& feature);

        std::vector<ExternalFeatureType> _types;
        std::vector<ExternalFeature> _features;
        uint64_t _nextType = 1;
        uint64_t _nextId = 1;
        uint64_t _nextSequence = 0;
        uint64_t _frame = 0;
        bool _allDisabled = false;
    };

    // The name of a gap ("Gap.AfterOpaque").
    const char* ExternalGapName(uint32_t gap);

    // Adds Gap.AfterOpaque, Gap.BeforePost and Gap.AfterPost (after View.Scene) or Gap.Overlay (after View.DebugLines).
    void AddGapFeature(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& features, uint32_t gap);

}
