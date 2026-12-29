// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The XG_Render* C ABI for scripts: debug lines, frame statistics, render features (xgRenderPass.h) and the layout
// checks of the render scene structs (managed RenderLayout.Validate). Every call goes through the engine's
// RenderSceneSystem, so it works whichever renderer backend is loaded, and does nothing harmful without one.
#include "pch.h"
#include "xgLights.h"
#include "xgMeshRenderer.h"
#include "xgRenderScene.h"
#include "xgScriptEngine.h"

namespace
{
    // Raised when an XG_Render* export or a mirrored struct changes; managed code checks it once at startup.
    constexpr int32_t RenderApiVersion = 24;

    xg::RenderSceneSystem* RenderSceneOf(xg::ScriptEngine* engine, uint32_t moduleId)
    {
        return engine ? engine->GetSubsystem<xg::RenderSceneSystem>(moduleId) : nullptr;
    }
}

XG_MODULE_EXPORT int32_t XG_RenderGetApiVersion()
{
    return RenderApiVersion;
}

// The native size of a mirrored struct (xg::RenderTypeId), or 0 for an unknown id.
XG_MODULE_EXPORT int32_t XG_RenderSizeOf(int32_t typeId)
{
    switch (static_cast<xg::RenderTypeId>(typeId))
    {
    case xg::RenderTypeId::CameraData:       return sizeof(xg::CameraData);
    case xg::RenderTypeId::LightData:        return sizeof(xg::LightData);
    case xg::RenderTypeId::DebugLine:        return sizeof(xg::DebugLine);
    case xg::RenderTypeId::RenderStats:      return sizeof(xg::RenderStats);
    case xg::RenderTypeId::MeshRendererData: return sizeof(xg::MeshRendererData);
    case xg::RenderTypeId::SceneRenderSettings: return sizeof(xg::SceneRenderSettings);
    case xg::RenderTypeId::RenderFeatureTypeDesc: return sizeof(XG_RenderFeatureTypeDesc);
    case xg::RenderTypeId::RenderViewInfo:   return sizeof(XG_RenderViewInfo);
    case xg::RenderTypeId::RenderTextureDesc: return sizeof(XG_RenderTextureDesc);
    case xg::RenderTypeId::RenderSetupApi:   return sizeof(XG_RenderSetupApi);
    case xg::RenderTypeId::RenderCommandApi: return sizeof(XG_RenderCommandApi);
    case xg::RenderTypeId::RenderSlotDesc:   return sizeof(XG_RenderSlotDesc);
    case xg::RenderTypeId::RenderFeatureDesc: return sizeof(XG_RenderFeatureDesc);
    case xg::RenderTypeId::RenderFeatureTypeInfo: return sizeof(XG_RenderFeatureTypeInfo);
    case xg::RenderTypeId::RenderSettingDesc: return sizeof(XG_RenderSettingDesc);
    case xg::RenderTypeId::RenderPipelineEntry: return sizeof(XG_RenderPipelineEntry);
    case xg::RenderTypeId::RenderFeatureInfo: return sizeof(XG_RenderFeatureInfo);
    case xg::RenderTypeId::MoodZoneData:     return sizeof(xg::MoodZoneData);
    case xg::RenderTypeId::RenderDrawObjectsDesc: return sizeof(XG_RenderDrawObjectsDesc);
    case xg::RenderTypeId::RenderTexture:    return sizeof(XG_RenderTexture);
    default:                                 return 0;
    }
}

// Adds debug lines to this frame (main thread). Returns 0 past the per-frame limit or without an engine.
XG_MODULE_EXPORT uint32_t XG_RenderDrawLines(xg::ScriptEngine* engine, uint32_t moduleId, const xg::DebugLine* lines, uint32_t count)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->AddDebugLines(lines, count) ? 1u : 0u;
}

// Copies the renderer's last frame into stats (stats->Size set by the caller). Returns 0 before the first frame.
XG_MODULE_EXPORT uint32_t XG_RenderGetStats(xg::ScriptEngine* engine, uint32_t moduleId, xg::RenderStats* stats)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->GetRenderStats(stats) ? 1u : 0u;
}

// Registers a render feature type of moduleId (xgRenderPass.h); 0 for an invalid desc or without a renderer.
XG_MODULE_EXPORT uint64_t XG_RenderRegisterFeatureType(xg::ScriptEngine* engine, uint32_t moduleId, const XG_RenderFeatureTypeDesc* desc)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->RegisterRenderFeatureType(moduleId, desc) : 0;
}

// Unregisters a type and removes its instances.
XG_MODULE_EXPORT void XG_RenderUnregisterFeatureType(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t type)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->UnregisterRenderFeatureType(type);
}

// The registered type with this id (UTF-8), or 0.
XG_MODULE_EXPORT uint64_t XG_RenderFindFeatureType(xg::ScriptEngine* engine, uint32_t moduleId, const char* id)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->FindRenderFeatureType(id) : 0;
}

// Fills up to capacity infos (each with Size set) and returns the number of registered types.
XG_MODULE_EXPORT uint32_t XG_RenderGetFeatureTypes(xg::ScriptEngine* engine, uint32_t moduleId, XG_RenderFeatureTypeInfo* infos, uint32_t capacity)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderFeatureTypes(infos, capacity) : 0;
}

XG_MODULE_EXPORT uint32_t XG_RenderGetFeatureTypeSlot(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->GetRenderFeatureTypeSlot(type, slot, desc) ? 1u : 0u;
}

// Adds an instance of a type for moduleId; 0 for an invalid desc or without a renderer.
XG_MODULE_EXPORT uint64_t XG_RenderAddFeature(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t type, const XG_RenderFeatureDesc* desc)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->AddRenderFeature(moduleId, type, desc) : 0;
}

XG_MODULE_EXPORT void XG_RenderRemoveFeature(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t feature)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->RemoveRenderFeature(feature);
}

XG_MODULE_EXPORT void XG_RenderSetFeatureEnabled(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t feature, uint32_t enabled)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetRenderFeatureEnabled(feature, enabled != 0);
}

// XG_RenderFeatureState.
XG_MODULE_EXPORT int32_t XG_RenderGetFeatureState(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t feature)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderFeatureState(feature) : XG_RenderFeatureUnknown;
}

XG_MODULE_EXPORT uint32_t XG_RenderGetFeatureTypeSetting(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->GetRenderFeatureTypeSetting(type, setting, desc) ? 1u : 0u;
}

// The type of an instance, or 0.
XG_MODULE_EXPORT uint64_t XG_RenderGetFeatureType(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t feature)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderFeatureType(feature) : 0;
}

// Copies up to size bytes of an instance's settings into data; returns the block's size.
XG_MODULE_EXPORT uint32_t XG_RenderGetFeatureSettings(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t feature, void* data, uint32_t size)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderFeatureSettings(feature, data, size) : 0;
}

// Writes size bytes at offset into an instance's settings (clamped to each setting's range).
XG_MODULE_EXPORT uint32_t XG_RenderSetFeatureSettings(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t feature, uint32_t offset, const void* data, uint32_t size)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->SetRenderFeatureSettings(feature, offset, data, size) ? 1u : 0u;
}

// Fills up to capacity entries (each with Size set) with the base pipeline's features in order; returns the count.
XG_MODULE_EXPORT uint32_t XG_RenderGetPipelineLayout(xg::ScriptEngine* engine, uint32_t moduleId, XG_RenderPipelineEntry* entries, uint32_t capacity)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderPipelineLayout(entries, capacity) : 0;
}

// GetRenderPipelineLayout for one base pipeline ("xg.Forward", "xg.Deferred"; null = xg.Forward).
XG_MODULE_EXPORT uint32_t XG_RenderGetBasePipelineLayout(xg::ScriptEngine* engine, uint32_t moduleId, const char* base, XG_RenderPipelineEntry* entries, uint32_t capacity)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderBasePipelineLayout(base, entries, capacity) : 0;
}

// The base pipelines by index (null past the last, or without a renderer).
XG_MODULE_EXPORT const char* XG_RenderGetBasePipeline(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t index)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderBasePipeline(index) : nullptr;
}

// The base pipeline the views of one kind (a single XG_RenderView* bit) run.
XG_MODULE_EXPORT const char* XG_RenderGetBasePipelineOf(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t viewKind)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderBasePipelineOf(viewKind) : nullptr;
}

// Fills up to capacity infos (each with Size set) with the added instances of every module; returns the count.
XG_MODULE_EXPORT uint32_t XG_RenderGetFeatures(xg::ScriptEngine* engine, uint32_t moduleId, XG_RenderFeatureInfo* infos, uint32_t capacity)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderFeatures(infos, capacity) : 0;
}

// XG_RenderQualityTier.
XG_MODULE_EXPORT uint32_t XG_RenderGetQualityTier(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderQualityTier() : XG_RenderQualityHigh;
}

XG_MODULE_EXPORT void XG_RenderSetQualityTier(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t tier)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetRenderQualityTier(tier);
}

// The resolution the 3D views draw at, relative to their size (0 = the renderer's choice); Get gives what it comes to.
XG_MODULE_EXPORT void XG_RenderSetScale(xg::ScriptEngine* engine, uint32_t moduleId, float scale)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetRenderScale(scale);
}

XG_MODULE_EXPORT float XG_RenderGetScale(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderScale() : 1.0f;
}

// The project's pipeline variant budget (0 = none).
XG_MODULE_EXPORT void XG_RenderSetPipelineBudget(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t budget)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetPipelineBudget(budget);
}

// The edge of the texture that holds the shadow maps of point and spot lights (0 = they cast none).
XG_MODULE_EXPORT void XG_RenderSetLightShadowAtlas(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t size)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetLightShadowAtlas(size);
}

// How the shadows of lights with a size are smoothed (a xg::SoftShadows).
XG_MODULE_EXPORT void XG_RenderSetSoftShadows(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t way)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetSoftShadows(way);
}

// How the edges in the views' pictures are smoothed (a xg::AntiAliasing).
XG_MODULE_EXPORT void XG_RenderSetAntiAliasing(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t way)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetAntiAliasing(way);
}

// The width of the texture the sun's cascades share.
XG_MODULE_EXPORT void XG_RenderSetShadowResolution(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t size)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetShadowResolution(size);
}

// The project's default mood by asset GUID (null = none).
XG_MODULE_EXPORT void XG_RenderSetProjectMood(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* mood)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetProjectMood(mood);
}

// The mood on top of a setting for a camera at position (3 floats); 0 when none overrides it there.
XG_MODULE_EXPORT uint32_t XG_RenderGetMoodAt(xg::ScriptEngine* engine, uint32_t moduleId, const char* type, const char* setting, const float* position, xg::ResourceGUID* mood)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->GetRenderMoodAt(type, setting, position, mood) ? 1u : 0u;
}

// The settings of the scenes the module loaded (count 0 clears).
XG_MODULE_EXPORT void XG_RenderSetSceneSettings(xg::ScriptEngine* engine, uint32_t moduleId, const xg::SceneRenderSettings* scenes, uint32_t count)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetSceneRenderSettings(moduleId, scenes, count);
}

XG_MODULE_EXPORT void XG_RenderAddSceneSettings(xg::ScriptEngine* engine, uint32_t moduleId, const xg::SceneRenderSettings* settings)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    if (scene && settings)
        scene->AddSceneRenderSettings(moduleId, *settings);
}

XG_MODULE_EXPORT uint32_t XG_RenderReserveSceneId(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->ReserveSceneId() : 0;
}

XG_MODULE_EXPORT uint32_t XG_RenderRemoveSceneSettings(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t sceneId)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->RemoveSceneRenderSettings(moduleId, sceneId) ? 1u : 0u;
}

XG_MODULE_EXPORT uint32_t XG_RenderGetSceneInUse(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetSceneInUse() : 0;
}

XG_MODULE_EXPORT uint64_t XG_RenderCreateScriptMood(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->CreateScriptMood(moduleId) : 0;
}

// value: 4 floats, or null to drop the override.
XG_MODULE_EXPORT uint32_t XG_RenderSetScriptMoodValue(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t mood, const char* type, const char* setting, const float* value)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->SetScriptMoodValue(mood, type, setting, value) ? 1u : 0u;
}

XG_MODULE_EXPORT void XG_RenderReleaseScriptMood(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t mood)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->ReleaseScriptMood(mood);
}

// Pushes an asset, or a script mood when scriptMood isn't 0. Returns the handle (0: nothing to push).
XG_MODULE_EXPORT uint64_t XG_RenderPushMood(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* mood, uint64_t scriptMood, float fadeSeconds)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->PushMood(moduleId, mood, scriptMood, fadeSeconds) : 0;
}

XG_MODULE_EXPORT uint32_t XG_RenderPopMood(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t handle, float fadeSeconds)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->PopMood(handle, fadeSeconds) ? 1u : 0u;
}

// 0 to 1; negative once the mood is gone.
XG_MODULE_EXPORT float XG_RenderGetPushedMoodWeight(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t handle)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetPushedMoodWeight(handle) : -1.0f;
}

// Drops the scene settings, pushed moods and script moods of a module (target) and ends every scene fade at once.
XG_MODULE_EXPORT void XG_RenderClearMoods(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t target)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->ClearMoods(target);
}

// The mood stack at position (3 floats; a NaN x: outside every zone). Returns the number of entries.
XG_MODULE_EXPORT uint32_t XG_RenderGetMoodStack(xg::ScriptEngine* engine, uint32_t moduleId, const float* position, xg::MoodStackEntry* entries, uint32_t capacity)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetMoodStack(position, entries, capacity) : 0;
}

// The settings of the loaded scenes of all modules. Returns their number.
XG_MODULE_EXPORT uint32_t XG_RenderGetSceneSettings(xg::ScriptEngine* engine, uint32_t moduleId, xg::SceneRenderSettings* scenes, uint32_t capacity)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetSceneRenderSettings(scenes, capacity) : 0;
}

// value: 4 floats. 0 when the script mood doesn't set it.
XG_MODULE_EXPORT uint32_t XG_RenderGetScriptMoodValue(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t mood, const char* type, const char* setting, float* value)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->GetScriptMoodValue(mood, type, setting, value) ? 1u : 0u;
}

// Shows a script mood in place of a mood asset (0: the asset again).
XG_MODULE_EXPORT void XG_RenderSetMoodDraft(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* mood, uint64_t scriptMood)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetMoodDraft(mood, scriptMood);
}

// Null ends the preview.
XG_MODULE_EXPORT void XG_RenderSetMoodPreview(xg::ScriptEngine* engine, uint32_t moduleId, const xg::MoodPreview* preview)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->SetMoodPreview(preview);
}

// Copies up to size bytes of a type's default settings into data; returns the block's size.
XG_MODULE_EXPORT uint32_t XG_RenderGetFeatureTypeDefaults(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t type, void* data, uint32_t size)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderFeatureTypeDefaults(type, data, size) : 0;
}

// An instance's settings as a camera at position (3 floats) sees them through the mood zones.
XG_MODULE_EXPORT uint32_t XG_RenderGetFeatureSettingsAt(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t feature, const float* position, void* data, uint32_t size)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && position ? scene->GetRenderFeatureSettingsAt(feature, position, data, size) : 0;
}

// Assigns a render pipeline (asset GUID, null to unassign) to a xg::RenderPipelineSlot.
XG_MODULE_EXPORT int32_t XG_RenderSetPipeline(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t slot, const xg::ResourceGUID* pipeline)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->SetRenderPipeline(slot, pipeline) ? 1 : 0;
}

// Runs a whole .xdr file in place of a pipeline's data; null data drops the draft.
XG_MODULE_EXPORT int32_t XG_RenderSetPipelineDraft(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* pipeline, const void* data, uint64_t size)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->SetRenderPipelineDraft(pipeline, data, size) ? 1 : 0;
}

// The instance a pipeline feature (by id) runs as, 0 when it isn't running.
XG_MODULE_EXPORT uint64_t XG_RenderGetPipelineFeature(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* pipeline, const char* featureId)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderPipelineFeature(pipeline, featureId) : 0;
}

XG_MODULE_EXPORT int32_t XG_RenderIsPipelineFeature(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t feature)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene && scene->IsRenderPipelineFeature(feature) ? 1 : 0;
}

XG_MODULE_EXPORT uint32_t XG_RenderGetPipelineVersion(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId);
    return scene ? scene->GetRenderPipelineVersion() : 0;
}

// Undoes run-time changes to the pipelines' instances (their values and Enabled) on the next update.
XG_MODULE_EXPORT void XG_RenderRestorePipelines(xg::ScriptEngine* engine, uint32_t moduleId)
{
    if (xg::RenderSceneSystem* scene = RenderSceneOf(engine, moduleId))
        scene->RestoreRenderPipelines();
}
