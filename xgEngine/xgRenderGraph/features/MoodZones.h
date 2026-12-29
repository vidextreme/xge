// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Mood zones (xg::SceneMoodZone): how much a zone applies at a point, and the blend of the moods of every
// zone into one feature instance's settings block. Pure math over the renderer ABI records, so the headless verify
// suite compiles it directly.
#pragma once
#include <map>
#include <string>
#include <string_view>
#include <vector>
#include "xgRenderer.h"
#include "xgRenderPass.h"

namespace xg {

    struct MoodOverride
    {
        std::string Type;
        std::string Setting;
        float Value[4] = {};
    };

    struct MoodOverrides
    {
        uint64_t Id = 0;
        std::vector<MoodOverride> Overrides;
    };

    // One setting of the instance's type (XG_RenderSettingType, byte offset in the block, range when Min < Max).
    struct MoodSettingInfo
    {
        std::string_view Name;
        uint32_t Type = 0;
        uint32_t Offset = 0;
        float Min = 0.0f;
        float Max = 0.0f;
        // A choice: the override takes over at half weight instead of blending.
        bool Switch = false;
    };

    // The sections of a mood the renderer reads itself (XG_RenderFeatureTypeSection types), as settings blocks.
    inline constexpr const char* EnvironmentSectionId = "xg.Environment";
    inline constexpr const char* OutputSectionId = "xg.OutputTransform";

    struct EnvironmentSection
    {
        float Ambient[4];
        float AmbientIntensity;
        float SkyColor[4];
        int32_t Fog;
        float FogColor[4];
        float FogStart;
        float FogDensity;
        float Exposure;
    };

    struct OutputSection
    {
        int32_t Tonemap;
    };

    // The ambient light of a lit view without an environment or an ambient light.
    inline constexpr float DefaultAmbientLight = 0.1f;

    // What the sections hold when nothing sets them.
    EnvironmentSection DefaultEnvironmentSection();

    // The settings of the sections, as feature types declare theirs.
    const std::vector<XG_RenderSettingDesc>& EnvironmentSectionSettings();
    const std::vector<XG_RenderSettingDesc>& OutputSectionSettings();

    // 1 inside the shape, falling to 0 over BlendDistance outside it (0 past it). Weight is applied by
    // BlendMoodSettings.
    float MoodZoneInfluence(const SceneMoodZone& zone, const float* position);

    // Sorts by layer, then priority, keeping the given order between equal ones.
    void SortMoodZones(std::vector<SceneMoodZone>& zones);

    // Blends the overrides of typeId's settings from every zone (sorted by SortMoodZones) that applies at position into
    // block, layer by layer and priority by priority. Zones of equal priority mix: the average of those that set a value,
    // by Weight x influence, covers what is below by 1 - product of (1 - weight). Floats, vectors and colours interpolate,
    // Ints interpolate and round, Bools and Switch settings take the heaviest zone's value from half weight on. The Scene
    // layer holds whole looks (SceneMoodZone). Zones under the layer from are left out. Returns whether any override
    // touched the block (it isn't clamped here); touched gets a bit per setting (the first 32).
    bool BlendMoodSettings(std::string_view typeId, const MoodSettingInfo* settings, uint32_t settingCount, uint8_t* block,
        uint32_t blockSize, const float* position, const std::vector<SceneMoodZone>& zones, const std::vector<MoodOverrides>& moods,
        MoodLayer from = MoodLayer::Project, uint32_t* touched = nullptr);

    // The mood on top of a setting at position: of the highest layer and priority that overrides it there, the heaviest one;
    // 0 = none.
    uint64_t FindMoodAt(std::string_view typeId, std::string_view setting, const float* position, const std::vector<SceneMoodZone>& zones,
        const std::vector<MoodOverrides>& moods, MoodLayer from = MoodLayer::Project);

    // What a view's environment starts from: the scene's own (null: none), whether ambient lights shine in it, the
    // colour the camera clears to, and the pipeline's Tonemap (-1: none).
    struct ViewEnvironmentInput
    {
        const SceneEnvironment* Scene = nullptr;
        bool AmbientLights = false;
        float ClearColor[4] = {};
        int32_t Tonemap = -1;
    };

    // The environment a view is drawn with. Lit: it lights surfaces (ambient light or fog), so the view isn't left with
    // the fixed editor light. HasAmbient: Values.Ambient counts. Values has no shadow settings (those are the scene's).
    struct ViewEnvironment
    {
        SceneEnvironment Values = {};
        bool Lit = false;
        bool HasAmbient = false;
    };

    // The view's environment with the moods at position over it (position null: without moods). A scene environment counts
    // as the scene's own mood, so it lies over the project's.
    ViewEnvironment ResolveViewEnvironment(const ViewEnvironmentInput& input, const float* position, const std::vector<SceneMoodZone>& zones,
        const std::vector<MoodOverrides>& moods);

}
