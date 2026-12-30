// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The render feature registry (xgRenderPass.h): feature types registered by modules, the instances that run, and the
// gap features that run them inside the base pipeline. Every table call is checked against the instance's slots; an
// instance that fails or misuses one is disabled and logged once, and whatever it declared in that setup is rolled back,
// so it never breaks the frame.
#pragma once
#include "features/RenderResources.h"
#include "features/MoodZones.h"
#include "features/ColorGrading.h"
#include "xgRenderPass.h"
#include <set>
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

    struct ExternalSetting
    {
        std::string Name;
        std::string DisplayName;
        uint32_t Type = 0;
        uint32_t Offset = 0;
        float Min = 0.0f;
        float Max = 0.0f;
        uint32_t Flags = 0;
    };

    struct ExternalFeatureType
    {
        uint64_t Handle = 0;
        uint32_t Owner = 0;
        std::string Id;
        std::string DisplayName;
        std::string Icon;
        std::string IconColor;
        uint32_t DefaultGap = 0;
        uint32_t AllowedGaps = 0;
        uint32_t ViewKinds = 0;
        uint32_t Flags = 0;
        std::vector<ExternalSlot> Slots;
        std::vector<ExternalSetting> Settings;
        std::vector<uint8_t> SettingDefaults;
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
        // The instance's settings block (the type's SettingDefaults size).
        std::vector<uint8_t> Settings;
        void* User = nullptr;
        // User came from the type's Create, so Destroy frees it.
        bool Created = false;
        bool Enabled = true;
        bool Failed = false;
    };

    // Entries features publish for the ones after them, besides xg.View.Color and xg.View.Depth (view blackboard).
    // The entry a feature publishes to scale the output transform's exposure (red channel of its first texel, linear).
    inline constexpr const char* ExposureEntry = "xg.View.Exposure";
    // The entry the lighting reads: how much ambient light reaches each pixel (red, linear), as large as the view.
    inline constexpr const char* AmbientOcclusionEntry = "xg.View.AmbientOcclusion";

    // How far each pixel moved since the last frame, in uv (red and green; Velocity.h). Features only read it.
    inline constexpr const char* VelocityEntry = "xg.View.Velocity";

    struct ExternalSlots
    {
        std::vector<std::pair<std::string, rg::TextureRef>> Entries;
    };

    // The settings of xg.ColorGrading at the view, for the output transform.
    struct ViewColorGrading
    {
        ColorGradingSettings Settings;
    };

    // What xg.AmbientOcclusion adds to the texture it published: how much it also darkens lights. Another feature's texture has none.
    struct ViewAmbientOcclusion
    {
        uint32_t Texture = UINT32_MAX;
        float DirectLight = 0.0f;
    };

    class ExternalFeatures
    {
    public:
        static constexpr uint64_t TypeHandleBit = 1ull << 63;

        ExternalFeatures();
        // Frees the instances of built-in types; module instances are never called here (their modules may be gone).
        ~ExternalFeatures();
        ExternalFeatures(const ExternalFeatures&) = delete;
        ExternalFeatures& operator=(const ExternalFeatures&) = delete;

        uint64_t RegisterType(uint32_t owner, const XG_RenderFeatureTypeDesc* desc);
        bool UnregisterType(uint64_t type);
        uint64_t FindType(const char* id) const;
        // Fills up to capacity infos (in registration order) and returns how many types there are.
        uint32_t GetTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const;
        bool GetTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const;
        bool GetTypeSetting(uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc) const;
        // Copies up to size bytes of a type's default settings into data; returns the block's size.
        uint32_t GetTypeDefaults(uint64_t type, void* data, uint32_t size) const;

        uint64_t Add(uint32_t owner, uint64_t type, const XG_RenderFeatureDesc* desc);
        bool Remove(uint64_t id);
        // Drops a module's types with all their instances, and the instances it added, without calling the module.
        // Instances it added of other modules' types are freed through those types' Destroy.
        uint32_t UnregisterOwner(uint32_t owner);
        void SetEnabled(uint64_t id, bool enabled);
        int32_t State(uint64_t id) const;
        // Fills up to capacity infos (in run order within each gap) and returns how many instances there are.
        uint32_t GetFeatures(XG_RenderFeatureInfo* infos, uint32_t capacity) const;
        uint64_t TypeOf(uint64_t id) const;
        // Copies up to size bytes of an instance's settings into data; returns the block's size (0: no such instance or
        // no settings).
        uint32_t GetSettings(uint64_t id, void* data, uint32_t size) const;
        // Writes size bytes at offset into an instance's settings, clamping the settings it touches to their range.
        bool SetSettings(uint64_t id, uint32_t offset, const void* data, uint32_t size);

        // Moods and the scene's zones (MoodZones.h). Scene views (world 0) run their instances with
        // the settings blended at their camera.
        uint64_t CreateMood(const RenderMoodDesc* desc);
        void DestroyMood(uint64_t mood);
        void SetMoodZones(const SceneMoodZone* zones, uint32_t count);
        // Changes when anything that decides what features draw does: types, instances, settings, moods, zones.
        uint64_t Version() const { return _version; }
        // Like GetSettings, blended by the zones at position.
        uint32_t GetSettingsAt(uint64_t id, const float* position, void* data, uint32_t size) const;
        // The instance's settings blended at position into out; false when no zone changes them (out is left empty).
        bool BlendAt(const ExternalFeature& feature, const float* position, std::vector<uint8_t>& out) const;

        // The environment of a view that starts from input, with the moods at position over it (null: without moods).
        ViewEnvironment EnvironmentAt(const ViewEnvironmentInput& input, const float* position) const;
        // Like GetSettingsAt for a section type.
        uint32_t GetSectionAt(const ExternalFeatureType& section, const ViewEnvironmentInput& input, const float* position, void* data, uint32_t size) const;
        // The mood on top of a setting at position; the project's mood lies under a scene environment (sceneEnvironment).
        uint64_t MoodAt(const char* type, const char* setting, const float* position, bool sceneEnvironment) const;

        // The renderer's frame counter, given to features (XG_RenderViewInfo::Frame).
        void BeginFrame(uint64_t frame) { _frame = frame; }

        // Whether anything would run in a gap of the view; Ambient Occlusion that darkens nothing doesn't count.
        bool Wants(uint32_t gap, const rg::ViewSetup& setup) const;
        // Whether features of modules run in a gap of the view, which may draw something else every frame.
        bool RunsModules(uint32_t gap, const rg::ViewSetup& setup) const;
        // Whether a feature that can run in the view reads the entry.
        bool Reads(const char* entry, const rg::ViewSetup& setup) const;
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
        void RegisterSection(const char* id, const char* name, const char* icon, const std::vector<XG_RenderSettingDesc>& settings, const void* defaults, uint32_t size);
        // The enabled instances of a gap that a view runs, in order. missing: its stage preview feature isn't there.
        std::vector<uint64_t> InstancesOf(uint32_t gap, uint32_t kind, const RenderViewState& state, bool& missing) const;
        // An instance's settings blended at the camera of a view of the scene (out is left empty when nothing changes them).
        void BlendFor(const ExternalFeature& feature, const ViewData& view, std::vector<uint8_t>& out) const;
        // Warns once about each override of a setting that isn't marked for moods.
        void ReportUnmarked(const MoodOverrides& mood, const ExternalFeatureType& type);

        std::vector<ExternalFeatureType> _types;
        std::vector<ExternalFeature> _features;
        std::vector<MoodOverrides> _moods;
        std::vector<SceneMoodZone> _moodZones;
        std::set<std::string> _reportedUnmarked;
        uint64_t _version = 0;
        uint64_t _nextMood = 1;
        uint64_t _nextType = 1;
        uint64_t _nextId = 1;
        uint64_t _nextSequence = 0;
        uint64_t _frame = 0;
        bool _allDisabled = false;
    };

    // The name of a gap ("Gap.AfterOpaque").
    const char* ExternalGapName(uint32_t gap);

    // Adds Gap.BeforeLighting (before the scene is lit), Gap.AfterOpaque, Gap.BeforePost and Gap.AfterPost (after View.Scene) or Gap.Overlay (after View.DebugLines).
    void AddGapFeature(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& features, uint32_t gap);

}
