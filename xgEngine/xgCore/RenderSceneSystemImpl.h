// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <vector>
#include "xgRenderScene.h"
#include "xgRenderer.h"
#include "xgTransforms.h"
#include "LightSystemImpl.h"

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
        DataTypeID GetEnvironmentType() const override { return _environmentType; }
        bool AddDebugLines(const DebugLine* lines, uint32_t count) override;
        uint32_t GetDebugLineCount() const override { return static_cast<uint32_t>(_lines.size()); }
        bool GetRenderStats(RenderStats* stats) const override;

        // Hands the frame's cameras, environment and debug lines to the renderer and starts collecting the next frame's
        // lines (before Render, after the transform and light updates; lights picks the shadow-casting sun).
        void Submit(Renderer* renderer, const LightSystemImpl* lights);
        // Reads the renderer's statistics of the frame it just rendered (after Render).
        void ReadStats(Renderer* renderer);

    private:
        static constexpr uint32_t MaxDebugLines = 1u << 18;

        void CollectCameras();
        bool CollectEnvironment(const LightSystemImpl* lights);

        ComponentDataRegistry* _registry = nullptr;
        TransformSystem* _transforms = nullptr;
        DataTypeID _cameraType = 0;
        DataTypeID _environmentType = 0;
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
