// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <string>
#include <vector>
#include "xgRenderScene.h"
#include "xgRenderer.h"
#include "xgResources.h"
#include "xgTransforms.h"
#include "LightSystemImpl.h"
#include "NoCodeFeatures.h"
#include "MoodReverb.h"
#include "MoodStack.h"
#include "RenderPipelines.h"

namespace xg
{
    class RenderSceneSystemImpl : public RenderSceneSystem
    {
        XG_DECLARE_SUBSYSTEM(RenderSceneSystemImpl, RenderSceneSystem)
    public:
        RenderSceneSystemImpl(ComponentDataRegistry* registry, TransformSystem* transforms, uint32_t ownerModuleId);
        ~RenderSceneSystemImpl() override;

        void Shutdown() override;
        // Drops the lines and stops talking to the renderer (the engine calls it before subsystems shut down).
        void Detach();

        DataTypeID GetCameraType() const override { return _cameraType; }
        DataTypeID GetEnvironmentType() const override { return 0; }
        DataTypeID GetMoodZoneType() const override { return _moodZoneType; }
        bool AddDebugLines(const DebugLine* lines, uint32_t count) override;
        uint32_t GetDebugLineCount() const override { return static_cast<uint32_t>(_lines.size()); }
        bool GetRenderStats(RenderStats* stats) const override;
        uint64_t RegisterRenderFeatureType(uint32_t moduleId, const XG_RenderFeatureTypeDesc* desc) override;
        void UnregisterRenderFeatureType(uint64_t type) override;
        uint64_t FindRenderFeatureType(const char* id) const override;
        uint32_t GetRenderFeatureTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const override;
        bool GetRenderFeatureTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const override;
        uint64_t AddRenderFeature(uint32_t moduleId, uint64_t type, const XG_RenderFeatureDesc* desc) override;
        void RemoveRenderFeature(uint64_t feature) override;
        void SetRenderFeatureEnabled(uint64_t feature, bool enabled) override;
        int32_t GetRenderFeatureState(uint64_t feature) const override;
        bool GetRenderFeatureTypeSetting(uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc) const override;
        uint64_t GetRenderFeatureType(uint64_t feature) const override;
        uint32_t GetRenderFeatureSettings(uint64_t feature, void* data, uint32_t size) const override;
        bool SetRenderFeatureSettings(uint64_t feature, uint32_t offset, const void* data, uint32_t size) override;
        uint32_t GetRenderPipelineLayout(XG_RenderPipelineEntry* entries, uint32_t capacity) const override;
        uint32_t GetRenderFeatures(XG_RenderFeatureInfo* infos, uint32_t capacity) const override;
        uint32_t GetRenderQualityTier() const override;
        void SetRenderQualityTier(uint32_t tier) override;
        uint32_t GetRenderFeatureTypeDefaults(uint64_t type, void* data, uint32_t size) const override;
        uint32_t GetRenderFeatureSettingsAt(uint64_t feature, const float* position, void* data, uint32_t size) const override;
        bool SetRenderPipeline(uint32_t slot, const ResourceGUID* pipeline) override { return _pipelines.Assign(slot, pipeline); }
        bool SetRenderPipelineDraft(const ResourceGUID* pipeline, const void* data, uint64_t size) override { return _pipelines.SetDraft(pipeline, data, size); }
        uint64_t GetRenderPipelineFeature(const ResourceGUID* pipeline, const char* featureId) const override { return _pipelines.FeatureOf(pipeline, featureId); }
        bool IsRenderPipelineFeature(uint64_t feature) const override { return _pipelines.IsApplied(feature); }
        uint32_t GetRenderPipelineVersion() const override { return _pipelines.Version(); }
        bool SetRenderBasePipeline(uint32_t viewKinds, const char* base) override;
        const char* GetRenderBasePipeline(uint32_t index) const override;
        uint32_t GetRenderBasePipelineLayout(const char* base, XG_RenderPipelineEntry* entries, uint32_t capacity) const override;
        const char* GetRenderBasePipelineOf(uint32_t viewKind) const override;
        void RestoreRenderPipelines() override { _pipelines.Restore(); }
        void SetPipelineBudget(uint32_t budget) override;
        void SetRenderScale(float scale) override;
        void SetLightShadowAtlas(uint32_t size) override;
        void SetSoftShadows(uint32_t way) override;
        void SetAntiAliasing(uint32_t way) override;
        void SetShadowResolution(uint32_t size) override { _shadowResolution = size; }
        void SetProjectMood(const ResourceGUID* mood) override { _projectMood = mood ? *mood : ResourceGUID{}; }
        bool GetRenderMoodAt(const char* type, const char* setting, const float* position, ResourceGUID* mood) const override;
        void SetSceneRenderSettings(uint32_t moduleId, const SceneRenderSettings* scenes, uint32_t count) override;
        void AddSceneRenderSettings(uint32_t moduleId, const SceneRenderSettings& scene) override;
        uint32_t ReserveSceneId() override { return _stack.ReserveSceneId(); }
        bool RemoveSceneRenderSettings(uint32_t moduleId, uint32_t sceneId) override { return _stack.RemoveScene(moduleId, sceneId); }
        uint32_t GetSceneInUse() const override { return _stack.InUse() ? _stack.InUse()->Id : 0; }
        uint64_t CreateScriptMood(uint32_t moduleId) override;
        bool SetScriptMoodValue(uint64_t mood, const char* type, const char* setting, const float* value) override;
        void ReleaseScriptMood(uint64_t mood) override;
        uint64_t PushMood(uint32_t moduleId, const ResourceGUID* mood, uint64_t scriptMood, float fadeSeconds) override;
        bool PopMood(uint64_t handle, float fadeSeconds) override { return _stack.Pop(handle, fadeSeconds); }
        float GetPushedMoodWeight(uint64_t handle) const override { return _stack.WeightOf(handle); }
        void ClearMoods(uint32_t moduleId) override;
        uint32_t GetMoodStack(const float* position, MoodStackEntry* entries, uint32_t capacity) const override;
        uint32_t GetSceneRenderSettings(SceneRenderSettings* scenes, uint32_t capacity) const override { return _stack.CopyScenes(scenes, capacity); }
        bool GetScriptMoodValue(uint64_t mood, const char* type, const char* setting, float* value) const override;
        void SetMoodDraft(const ResourceGUID* mood, uint64_t scriptMood) override;
        void SetMoodPreview(const MoodPreview* preview) override { _moodPreview = preview ? *preview : MoodPreview{ {}, {}, 0, NoMoodPreview, 0.0f }; }
        float GetRenderScale() const override;

        // The renderer features go to (null while none is loaded).
        void SetRenderer(Renderer* renderer);
        // Where cameras with a render texture target find it (the "texture" resource type). Null releases every target
        // (before the type goes away).
        void SetTextureResources(ResourceSystem* resources, ResourceTypeID textureType);
        // Where zones find their moods (the "mood" resource type). Null releases them (before the type goes away).
        void SetMoodResources(ResourceSystem* resources, ResourceTypeID moodType);
        ResourceTypeID GetMoodResourceType() const { return _moodType; }
        // The stack as of the last Submit, sorted: the moods that have loaded, and each scene's part while scenes fade.
        const std::vector<MoodEntry>& GetMoodEntries() const { return _moodEntries; }
        // Where the assigned render pipelines load from (the "pipeline" resource type). Null releases them.
        void SetPipelineResources(ResourceSystem* resources, ResourceTypeID pipelineType);
        // Where the no-code feature types (xg.FullscreenPass, xg.DrawObjects) find the shaders and materials their
        // settings name. Null releases them (before those types go away).
        void SetPassResources(ResourceSystem* resources, ResourceTypeID shaderType, ResourceTypeID materialType);

        // Hands the frame's cameras, sun shadow and debug lines to the renderer and starts collecting the next frame's
        // lines (before Render, after the transform and light updates; lights picks the shadow-casting sun).
        void Submit(Renderer* renderer, const LightSystemImpl* lights, float dt);
        // Reads the renderer's statistics of the frame it just rendered (after Render).
        void ReadStats(Renderer* renderer);
        // As of the last Submit; null without one.
        const SceneCamera* GetMainCamera() const
        {
            for (const SceneCamera& camera : _cameras)
                if ((static_cast<uint32_t>(camera.Flags) & static_cast<uint32_t>(SceneCameraFlags::Main)) != 0)
                    return &camera;
            return nullptr;
        }

    private:
        static constexpr uint32_t MaxDebugLines = 1u << 18;

        // A camera with Target RenderTexture and the texture resource it holds.
        struct TextureTarget
        {
            ActorID Actor = 0;
            ResourceGUID Texture = {};
            ResourceHandle Handle = 0;
            bool Seen = false;
        };

        // A mood zones use, with the resource it holds.
        struct MoodUse
        {
            ResourceGUID Mood = {};
            ResourceHandle Handle = 0;
            // The rebuilt mood while it loads; it replaces Handle once ready.
            ResourceHandle Next = 0;
            bool Seen = false;
        };

        void CollectCameras();
        // A mood made by a script and the renderer's copy of it (made again after a change).
        struct ScriptMood
        {
            struct Value
            {
                std::string Type;
                std::string Setting;
                float Data[4] = {};
            };
            uint64_t Id = 0;
            uint32_t ModuleId = 0;
            uint64_t Rendered = 0;
            bool Changed = true;
            bool Released = false;
            MoodReverb Reverb;
            std::vector<Value> Values;
        };

        void CollectMoodZones();
        // Whether a mood asset has loaded, or never will.
        bool IsMoodSettled(const ResourceGUID& mood);
        ScriptMood* FindScriptMood(uint64_t id);
        // What a mood in the stack holds. Ready: it has loaded, or it was made by a script.
        struct MoodContent
        {
            bool Ready = false;
            uint64_t Rendered = 0;
            MoodReverb Reverb;
        };
        MoodContent UseScriptMood(uint64_t id);
        // Drops the released script moods that aren't pushed anymore.
        void PruneScriptMoods();
        // A mood asset, or the draft in its place.
        MoodContent UseMood(const ResourceGUID& mood);
        MoodContent UseMoodAsset(const ResourceGUID& mood);
        MoodEntry& AddMood(const MoodContent& mood, const ResourceGUID& asset, const SceneMoodZone& zone, uint64_t id, ActorID actor = 0);
        // How much is left of what lies over the project's look while the preview fades down to it.
        float PreviewKeeps(MoodLayer layer, uint64_t id, float weight) const;
        static SceneMoodZone LayerZone(MoodLayer layer, float weight, int32_t priority);
        void ReleaseMood(const MoodUse& use);
        void SubmitTonemaps();
        void ReleaseMoods();
        bool CollectSun(const LightSystemImpl* lights);
        void UseTarget(ActorID actor, const ResourceGUID& texture);
        void ReleaseTargets();
        void SubmitTargets(Renderer* renderer);

        ComponentDataRegistry* _registry = nullptr;
        TransformSystem* _transforms = nullptr;
        Renderer* _renderer = nullptr;
        uint32_t _pipelineBudget = 0;
        bool _hasPipelineBudget = false;
        float _renderScale = 0.0f;
        uint32_t _lightShadowAtlas = 4096;
        uint32_t _shadowResolution = 2048;
        uint32_t _softShadows = 0;
        uint32_t _antiAliasing = 0;
        DataTypeID _cameraType = 0;
        DataTypeID _moodZoneType = 0;
        ResourceSystem* _moodResources = nullptr;
        ResourceTypeID _moodType = 0;
        std::vector<MoodUse> _moods;
        RenderPipelines _pipelines;
        NoCodeFeatures _noCode;
        std::vector<SceneMoodZone> _moodZones;
        std::vector<MoodEntry> _moodEntries;
        ResourceGUID _projectMood = {};
        MoodStack _stack;
        std::vector<ScriptMood> _scriptMoods;
        struct MoodDraft
        {
            ResourceGUID Mood = {};
            uint64_t Script = 0;
        };
        std::vector<MoodDraft> _moodDrafts;
        static constexpr uint32_t NoMoodPreview = 0xffffffffu;
        MoodPreview _moodPreview = { {}, {}, 0, NoMoodPreview, 0.0f };
        uint64_t _nextScriptMood = 1;
        int32_t _sentTonemaps[4] = { -1, -1, -1, -1 };
        bool _moodZonesSubmitted = false;
        uint32_t _moduleId = 0;
        ResourceSystem* _resources = nullptr;
        ResourceTypeID _textureType = 0;
        std::vector<TextureTarget> _targets;
        std::vector<uint64_t> _boundTextures;
        std::vector<SceneCamera> _cameras;
        bool _camerasSubmitted = false;
        SceneEnvironment _environment = {};
        bool _hasEnvironment = false;
        bool _environmentSubmitted = false;
        std::vector<DebugLine> _lines;
        bool _submitted = false;
        bool _overflowReported = false;
        RenderStats _stats = {};
        bool _hasStats = false;
        bool _detached = false;
    };
}
