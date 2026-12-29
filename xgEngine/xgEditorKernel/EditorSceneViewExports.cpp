// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "EditorSceneViewExports.h"
#include "xgRenderer.h"
#include "xgInteropUtil.h"
#include <unordered_map>

namespace
{
    xg::Renderer* _sceneRenderer = nullptr;
    std::unordered_map<uint64_t, uint64_t> _previewWorlds;

    uint64_t PreviewWorldOf(uint64_t view)
    {
        auto found = _previewWorlds.find(view);
        if (found != _previewWorlds.end())
            return found->second;
        const uint64_t world = _sceneRenderer->CreateRenderWorld();
        if (world == 0)
            return 0;
        _previewWorlds.emplace(view, world);
        _sceneRenderer->SetRenderViewWorld(view, world);
        return world;
    }
}

namespace xg
{
    void SetSceneViewRenderer(Renderer* renderer)
    {
        _sceneRenderer = renderer;
        _previewWorlds.clear();
    }
}

XG_MODULE_EXPORT int XG_EditorHasSceneRenderer(void)
{
    return _sceneRenderer ? 1 : 0;
}

XG_MODULE_EXPORT uint64_t XG_EditorCreateSceneView(int32_t width, int32_t height)
{
    return _sceneRenderer ? _sceneRenderer->CreateRenderView(width, height) : 0;
}

XG_MODULE_EXPORT int XG_EditorResizeSceneView(uint64_t id, int32_t width, int32_t height)
{
    return _sceneRenderer && _sceneRenderer->ResizeRenderView(id, width, height) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_EditorDestroySceneView(uint64_t id)
{
    if (!_sceneRenderer)
        return;
    _sceneRenderer->DestroyRenderView(id);
    auto found = _previewWorlds.find(id);
    if (found != _previewWorlds.end())
    {
        _sceneRenderer->DestroyRenderWorld(found->second);
        _previewWorlds.erase(found);
    }
}

XG_MODULE_EXPORT void XG_EditorSetSceneViewCamera(uint64_t id, const xg::RenderViewCamera* camera)
{
    if (!_sceneRenderer || !camera)
        return;
    const xg::RenderViewCamera local = xg::interop::Load(camera);
    _sceneRenderer->SetRenderViewCamera(id, &local);
}

XG_MODULE_EXPORT void XG_EditorSetSceneViewDraws(uint64_t id, const void* draws, uint32_t count)
{
    if (_sceneRenderer)
        _sceneRenderer->SetRenderViewDraws(id, static_cast<const xg::RenderViewDraw*>(draws), draws ? count : 0);
}

XG_MODULE_EXPORT void XG_EditorSetSceneViewMaterialDraws(uint64_t id, const void* draws, uint32_t count)
{
    if (!_sceneRenderer)
        return;
    if (const uint64_t world = PreviewWorldOf(id))
        _sceneRenderer->SetRenderWorldDraws(world, static_cast<const xg::SceneDraw*>(draws), draws ? count : 0);
    else
        _sceneRenderer->SetRenderViewMaterialDraws(id, static_cast<const xg::SceneDraw*>(draws), draws ? count : 0);
}

XG_MODULE_EXPORT void XG_EditorSetSceneViewFlags(uint64_t id, uint32_t flags)
{
    if (_sceneRenderer)
        _sceneRenderer->SetRenderViewFlags(id, static_cast<xg::RenderViewFlags>(flags));
}

XG_MODULE_EXPORT void XG_EditorSetSceneViewProjection(uint64_t id, float orthographicSize)
{
    if (_sceneRenderer)
        _sceneRenderer->SetRenderViewProjection(id, orthographicSize);
}

XG_MODULE_EXPORT void XG_EditorSetSceneViewStage(uint64_t id, uint64_t feature, uint32_t mode)
{
    if (_sceneRenderer)
        _sceneRenderer->SetRenderViewStage(id, feature, mode);
}

XG_MODULE_EXPORT int32_t XG_EditorGetFrameSnapshot(void* info, void* passes, uint32_t passCapacity, void* resources, uint32_t resourceCapacity,
    void* accesses, uint32_t accessCapacity)
{
    if (!_sceneRenderer || !info)
        return 0;
    return _sceneRenderer->GetFrameSnapshot(static_cast<xg::FrameSnapshotInfo*>(info), static_cast<xg::FramePassInfo*>(passes), passCapacity,
        static_cast<xg::FrameResourceInfo*>(resources), resourceCapacity, static_cast<xg::FrameAccessInfo*>(accesses), accessCapacity) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_EditorSetFrameInspect(const void* desc)
{
    if (_sceneRenderer && desc)
        _sceneRenderer->SetFrameInspect(static_cast<const xg::FrameInspectDesc*>(desc));
}

XG_MODULE_EXPORT int32_t XG_EditorGetFrameInspect(void* info)
{
    return _sceneRenderer && info && _sceneRenderer->GetFrameInspect(static_cast<xg::FrameInspectInfo*>(info)) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_EditorSetSceneViewDebug(uint64_t id, const void* debug)
{
    if (_sceneRenderer && debug)
        _sceneRenderer->SetRenderViewDebug(id, static_cast<const xg::RenderViewDebug*>(debug));
}

XG_MODULE_EXPORT int32_t XG_EditorGetSceneViewHistogram(uint64_t id, void* histogram)
{
    return _sceneRenderer && histogram && _sceneRenderer->GetRenderViewHistogram(id, static_cast<xg::RenderViewHistogram*>(histogram)) ? 1 : 0;
}

XG_MODULE_EXPORT uint32_t XG_EditorGetSceneViewDensity(uint64_t id, void* info, void* items, uint32_t capacity)
{
    return _sceneRenderer && info ? _sceneRenderer->GetRenderViewDensity(id, static_cast<xg::RenderViewDensity*>(info), static_cast<xg::RenderViewDensityItem*>(items), capacity) : 0;
}

XG_MODULE_EXPORT uint64_t XG_EditorCreateMesh(const void* desc)
{
    return _sceneRenderer && desc ? _sceneRenderer->CreateMesh(static_cast<const xg::MeshDesc*>(desc)) : 0;
}

XG_MODULE_EXPORT void XG_EditorDestroyMesh(uint64_t id)
{
    if (_sceneRenderer)
        _sceneRenderer->DestroyMesh(id);
}

XG_MODULE_EXPORT uint64_t XG_EditorCreateMaterial(const void* desc)
{
    return _sceneRenderer && desc ? _sceneRenderer->CreateMaterial(static_cast<const xg::MaterialDesc*>(desc)) : 0;
}

XG_MODULE_EXPORT int XG_EditorUpdateMaterial(uint64_t id, const void* desc)
{
    return _sceneRenderer && desc && _sceneRenderer->UpdateMaterial(id, static_cast<const xg::MaterialDesc*>(desc)) ? 1 : 0;
}

XG_MODULE_EXPORT int XG_EditorReadSceneView(uint64_t id, void* rgba, uint64_t capacity)
{
    return _sceneRenderer && _sceneRenderer->ReadRenderView(id, rgba, capacity) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_EditorDestroyMaterial(uint64_t id)
{
    if (_sceneRenderer)
        _sceneRenderer->DestroyMaterial(id);
}

XG_MODULE_EXPORT void XG_EditorSetSceneViewTexture(uint64_t id, uint64_t textureId, int32_t mode)
{
    if (!_sceneRenderer || mode < 0 || mode > 2)
        return;
    _sceneRenderer->SetRenderViewTexture(id, textureId, static_cast<xg::RenderViewTextureMode>(mode));
}
