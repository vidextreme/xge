// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <map>
#include "xgRenderer.h"

namespace verify
{
    // A renderer that does nothing. Tests override what they want to see.
    class NullRenderer : public xg::Renderer
    {
    public:
        using Color = xg::Color;
        uint64_t CreateUITexture(int32_t, int32_t, const void*) override { return {}; }
        void UpdateUITexture(uint64_t, int32_t, int32_t, int32_t, int32_t, const void*, int32_t) override {}
        void DestroyUITexture(uint64_t) override {}
        void SubmitUI(const xg::UIDrawList*) override {}
        void SetClearColor(const xg::Color&) override {}
        bool SupportsSurfaces() const override { return {}; }
        uint64_t CreateUISurface(xg::Window&) override { return {}; }
        void DestroyUISurface(uint64_t) override {}
        void SubmitUISurface(uint64_t, const xg::UIDrawList*) override {}
        void Render() override {}
        void* GetNativeHandle() const override { return {}; }
        uint64_t CreateRenderView(int32_t, int32_t) override { return {}; }
        bool ResizeRenderView(uint64_t, int32_t, int32_t) override { return {}; }
        void DestroyRenderView(uint64_t) override {}
        void SetRenderViewCamera(uint64_t, const xg::RenderViewCamera*) override {}
        bool SupportsTextureFormat(xg::TextureFormat) const override { return {}; }
        uint64_t CreateTexture(const xg::TextureDesc*, const xg::TextureMip*) override { return {}; }
        void DestroyTexture(uint64_t) override {}
        void SetRenderViewTexture(uint64_t, uint64_t, xg::RenderViewTextureMode) override {}
        uint64_t CreateMesh(const xg::MeshDesc*) override { return {}; }
        uint64_t CreateMeshWithMeshlets(const xg::MeshDesc*, const xg::MeshletsDesc*) override { return {}; }
        void DestroyMesh(uint64_t) override {}
        void SetRenderViewDraws(uint64_t, const xg::RenderViewDraw*, uint32_t) override {}
        xg::ShaderFormat GetShaderFormat() const override { return {}; }
        uint64_t CreateShader(const xg::ShaderDesc*) override { return {}; }
        void DestroyShader(uint64_t) override {}
        uint64_t CreateMaterial(const xg::MaterialDesc*) override { return {}; }
        bool UpdateMaterial(uint64_t, const xg::MaterialDesc*) override { return {}; }
        void DestroyMaterial(uint64_t) override {}
        void SetSceneDraws(const xg::SceneDraw*, uint32_t) override {}
        void SetRenderViewMaterialDraws(uint64_t, const xg::SceneDraw*, uint32_t) override {}
        void SetRenderViewFlags(uint64_t, xg::RenderViewFlags) override {}
        bool ReadRenderView(uint64_t, void*, uint64_t) override { return {}; }
        void SetRenderViewProjection(uint64_t, float) override {}
        void SetSceneLights(const xg::SceneLight*, uint32_t) override {}
        void SubmitDebugDraw(const xg::DebugLine*, uint32_t) override {}
        bool GetRenderStats(xg::RenderStats*) const override { return {}; }
        void SetSceneCameras(const xg::SceneCamera*, uint32_t) override {}
        uint64_t CreateSurfaceShader(const xg::SurfaceShaderDesc*) override { return {}; }
        void SetSceneEnvironment(const xg::SceneEnvironment*) override {}
        uint64_t CreateRenderWorld() override { return {}; }
        void DestroyRenderWorld(uint64_t) override {}
        void SetRenderWorldDraws(uint64_t, const xg::SceneDraw*, uint32_t) override {}
        void SetRenderWorldLights(uint64_t, const xg::SceneLight*, uint32_t) override {}
        void SetRenderWorldEnvironment(uint64_t, const xg::SceneEnvironment*) override {}
        void SetRenderViewWorld(uint64_t, uint64_t) override {}
        uint64_t RegisterRenderFeatureType(uint32_t, const XG_RenderFeatureTypeDesc*) override { return {}; }
        void UnregisterRenderFeatureType(uint64_t) override {}
        uint64_t FindRenderFeatureType(const char*) const override { return {}; }
        uint32_t GetRenderFeatureTypes(XG_RenderFeatureTypeInfo*, uint32_t) const override { return {}; }
        bool GetRenderFeatureTypeSlot(uint64_t, uint32_t, XG_RenderSlotDesc*) const override { return {}; }
        uint64_t AddRenderFeature(uint32_t, uint64_t, const XG_RenderFeatureDesc*) override { return {}; }
        void RemoveRenderFeature(uint64_t) override {}
        void SetRenderFeatureEnabled(uint64_t, bool) override {}
        int32_t GetRenderFeatureState(uint64_t) const override { return {}; }
        uint32_t UnregisterRenderFeatures(uint32_t) override { return {}; }
        bool GetRenderFeatureTypeSetting(uint64_t, uint32_t, XG_RenderSettingDesc*) const override { return {}; }
        uint64_t GetRenderFeatureType(uint64_t) const override { return {}; }
        uint32_t GetRenderFeatureSettings(uint64_t, void*, uint32_t) const override { return {}; }
        bool SetRenderFeatureSettings(uint64_t, uint32_t, const void*, uint32_t) override { return {}; }
        uint32_t GetRenderPipelineLayout(XG_RenderPipelineEntry*, uint32_t) const override { return {}; }
        uint32_t GetRenderFeatures(XG_RenderFeatureInfo*, uint32_t) const override { return {}; }
        uint32_t GetRenderQualityTier() const override { return {}; }
        void SetRenderQualityTier(uint32_t) override {}
        uint32_t GetRenderFeatureTypeDefaults(uint64_t, void*, uint32_t) const override { return {}; }
        uint64_t CreateRenderTarget(const xg::RenderTargetDesc*) override { return {}; }
        void SetRenderTargetCamera(uint64_t, uint64_t) override {}
        uint64_t CreateRenderMood(const xg::RenderMoodDesc*) override { return {}; }
        void DestroyRenderMood(uint64_t) override {}
        void SetSceneMoodZones(const xg::SceneMoodZone*, uint32_t) override {}
        uint32_t GetRenderFeatureSettingsAt(uint64_t, const float*, void*, uint32_t) const override { return {}; }
        bool SetRenderBasePipeline(uint32_t, const char*) override { return {}; }
        const char* GetRenderBasePipeline(uint32_t) const override { return {}; }
        uint32_t GetRenderBasePipelineLayout(const char*, XG_RenderPipelineEntry*, uint32_t) const override { return {}; }
        const char* GetRenderBasePipelineOf(uint32_t) const override { return {}; }
        void SetRenderViewStage(uint64_t, uint64_t, uint32_t) override {}
        bool GetFrameSnapshot(xg::FrameSnapshotInfo*, xg::FramePassInfo*, uint32_t, xg::FrameResourceInfo*, uint32_t, xg::FrameAccessInfo*, uint32_t) override { return {}; }
        void SetPipelineBudget(uint32_t) override {}
        void SetFrameInspect(const xg::FrameInspectDesc*) override {}
        bool GetFrameInspect(xg::FrameInspectInfo*) override { return {}; }
        void SetRenderViewDebug(uint64_t, const xg::RenderViewDebug*) override {}
        bool GetRenderViewHistogram(uint64_t, xg::RenderViewHistogram*) override { return {}; }
        const char* GetLabel() const override { return {}; }
        void SetRenderScale(float) override {}
        float GetRenderScale() const override { return {}; }
        void SetLightShadowAtlas(uint32_t) override {}
        void SetSoftShadows(uint32_t) override {}
        void SetAntiAliasing(uint32_t) override {}
        void SetFrameTime(float) override {}
        void SetRenderViewTonemap(uint32_t, int32_t) override {}
        uint64_t GetRenderMoodAt(const char*, const char*, const float*) const override { return {}; }
        uint32_t GetRenderViewDensity(uint64_t, xg::RenderViewDensity*, xg::RenderViewDensityItem*, uint32_t) override { return 0; }
        void SetRenderViewUI(uint64_t, const xg::UIRenderList*) override {}
        void SetUISurface(uint64_t, const xg::UIRenderList*, const xg::UISurfacePlace*) override {}
        uint32_t GetRenderViews(xg::RenderViewSize*, uint32_t) const override { return 0; }
        void UpdateSceneDraws(const uint32_t*, const xg::SceneDraw*, uint32_t, uint32_t) override {}
    };
}
