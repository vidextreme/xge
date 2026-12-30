// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgPointers.h"
#include <string>
#include <utility>
#include <vector>
#include "xgRenderScene.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* PipelineResourceType = "pipeline";
    // The key of the base pipeline's output transform among a pipeline's Code settings; its Tonemap is the views' default.
    inline constexpr const char* OutputTransformKey = "View.OutputTransform";

    // One setting value of a pipeline: Tier 0 is the feature's (or a code instance's) value, 1..3 a Low..High override.
    struct PipelineSettingValue
    {
        std::string Name;
        uint32_t Tier = 0;
        uint32_t Count = 0;
        float Value[4] = {};
    };

    struct PipelineFeatureData
    {
        std::string Id;
        std::string Type;
        std::string Name;
        bool Enabled = true;
        uint32_t Gap = 0;
        uint32_t Views = 0;
        uint32_t MinTier = 0;
        // Per tier Low..High: 0 the feature's Enabled, 1 on, 2 off.
        uint8_t TierStates[3] = {};
        std::vector<PipelineSettingValue> Settings;
        std::vector<std::pair<std::string, std::string>> Bindings;

        bool RunsAt(uint32_t tier) const;
        // The tier's override, else the feature's value; null when neither sets it.
        const PipelineSettingValue* SettingAt(const std::string& name, uint32_t tier) const;
        // The names set at a tier (the feature's and the tier's), sorted.
        std::vector<std::string> SettingNames(uint32_t tier) const;
    };

    // Stored settings of the instances other modules add from code, by instance key ("<type>" or "<type>/<name>").
    struct PipelineCodeData
    {
        std::string Key;
        std::vector<PipelineSettingValue> Settings;
        // The stored Enabled state: 0 none (the code decides), 1 on, 2 off.
        uint32_t Enabled = 0;
    };

    // A render pipeline's generated data (.xdp, written by xgEditorKit.Managed PipelineAssets).
    struct PipelineData
    {
        // The base pipeline it fills ("xg.Forward" when the data names none).
        std::string Base = "xg.Forward";
        std::vector<PipelineFeatureData> Features;
        std::vector<PipelineCodeData> Code;
    };

    bool ParsePipelineData(const uint8_t* data, uint64_t size, PipelineData& out);

    // Registers the "pipeline" resource type (Async): a job worker reads <file-guid>.xdp into a PipelineData.
    ResourceTypeID RegisterPipelineResources(ResourceSystem& resources, uint32_t moduleId);

    // Keeps a feature registry in step with the assigned pipelines (RenderPipelineSlot): the Scene and Game views run
    // their pipeline, else the default one, and Preview and Thumbnail views the default; an unassigned default is the
    // engine's forward.xgp. The views run their pipeline's base (xg.Forward until its data has loaded). Each enabled feature that runs at the registry's quality tier becomes an instance owned by
    // the engine; a structural change (types, gaps, order, views, names, bindings, which settings are set, a type coming
    // or going) rebuilds them, a value change only rewrites settings. Instances other modules add from code get the
    // settings the pipelines store for their key (Game over Scene over default), over the values their code gave them,
    // whenever such an instance appears or the stored values change; the code's values come back when a stored value is
    // removed. A stored Enabled state holds such an instance on or off while it's stored, over the code's own SetEnabled
    // calls (the pipeline wins); the code's latest state comes back when it's removed. A draft (the editor's unsaved pipeline) runs in place of the pipeline's data; a dropped draft keeps running
    // until the data is current (not stale, not reloading), so a save doesn't flash the old data.
    class RenderPipelines
    {
    public:
        ~RenderPipelines();

        void SetResources(ResourceSystem* resources, ResourceTypeID type, uint32_t moduleId);
        bool Assign(uint32_t slot, const ResourceGUID* pipeline);
        // The pipeline of the scene in use (zero: none): it runs for the Scene and Game views in place of the assigned ones.
        void SetScene(const ResourceGUID& pipeline) { _scene = pipeline; }
        bool SetDraft(const ResourceGUID* pipeline, const void* data, uint64_t size);
        uint64_t FeatureOf(const ResourceGUID* pipeline, const char* id) const;
        bool IsApplied(uint64_t feature) const;
        uint32_t Version() const { return _version; }
        // The Tonemap curve the pipeline of a view kind (0 Scene to 3 Thumbnail) stores for the quality tier; -1 = none.
        int32_t Tonemap(uint32_t kind) const { return _tonemaps[kind]; }
        // The next Update writes every instance's values again and enables it.
        void Restore() { _restore = true; }

        void Update(RenderSceneSystem& scene);
        // Forgets the instances (the registry is going away with its renderer); the next Update adds them again.
        void Forget();
        void ReleaseResources();

    private:
        struct Loaded
        {
            ResourceGUID Guid = {};
            ResourceHandle Handle = 0;
            // The rebuilt data's handle while it loads; it replaces Handle once ready.
            ResourceHandle Next = 0;
            ResourceHandle Logged = 0;
            xgUniquePtr<PipelineData> Draft;
            // The draft was dropped; it runs until the pipeline's data is current.
            bool DropDraft = false;
            bool Reported = false;
            bool Used = false;
        };

        struct Applied
        {
            ResourceGUID Pipeline = {};
            std::string Feature;
            uint64_t Handle = 0;
        };

        struct Wanted
        {
            ResourceGUID Pipeline = {};
            const PipelineFeatureData* Feature = nullptr;
            uint64_t Type = 0;
            uint32_t Views = 0;
            int32_t Order = 0;
        };

        struct CodeState
        {
            std::vector<uint8_t> Original;
            std::string Written;
            // The Enabled state the pipelines hold (0 none, 1 on, 2 off) and the code's latest own state.
            uint32_t Enabled = 0;
            bool CodeEnabled = true;
        };

        Loaded* Find(const ResourceGUID& guid);
        Loaded& Use(const ResourceGUID& guid);
        const PipelineData* DataOf(Loaded& pipeline);
        const PipelineData* ResourceOf(Loaded& pipeline);
        void ReleaseHandles(Loaded& pipeline);
        void Rebuild(RenderSceneSystem& scene, const std::vector<Wanted>& wanted, uint32_t tier);
        void ApplyCode(RenderSceneSystem& scene, const std::vector<const PipelineData*>& ordered);

        ResourceSystem* _resources = nullptr;
        ResourceTypeID _type = 0;
        uint32_t _moduleId = 0;
        ResourceGUID _slots[3] = {};
        ResourceGUID _scene = {};
        int32_t _tonemaps[4] = { -1, -1, -1, -1 };
        std::vector<Loaded> _pipelines;
        std::vector<Applied> _applied;
        std::vector<std::pair<uint64_t, CodeState>> _code;
        std::string _structure;
        std::string _values;
        uint32_t _version = 0;
        bool _restore = false;
        std::string _reportedBase;
    };
}
