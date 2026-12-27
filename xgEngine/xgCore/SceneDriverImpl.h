#pragma once
// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "xgSceneDriver.h"
#include "SceneDrawList.h"

namespace xg
{
    class Engine;
    class TransformSystem;
    class MeshRenderSystemImpl;
    class LightSystemImpl;
    class RenderSceneSystemImpl;
    class ArchetypeDriveSystemImpl;
    class PhysicsSystemImpl;
    class AudioSystemImpl;

    namespace ui
    {
        class UISystem;
    }

    class SceneDriverImpl : public SceneDriver
    {
        XG_DECLARE_SUBSYSTEM(SceneDriverImpl, SceneDriver)
    public:
        SceneDriverImpl(Engine* engine, uint32_t moduleId);
        ~SceneDriverImpl() override = default;

        void Shutdown() override;

        void OnFrame(const FrameEvent* event) override;
        bool SetPhysicsBackend(const char* path) override;
        bool SetAudioBackend(const char* path) override;

    private:
        void Bind();
        void ApplyConfig();
        void AttachRenderer(Renderer* renderer);
        void DetachRenderer();

        Engine* _engine = nullptr;
        uint32_t _moduleId = 0;
        bool _bound = false;
        bool _qualityApplied = false;

        TransformSystem* _transforms = nullptr;
        MeshRenderSystemImpl* _meshes = nullptr;
        LightSystemImpl* _lights = nullptr;
        RenderSceneSystemImpl* _renderScene = nullptr;
        ArchetypeDriveSystemImpl* _archetypes = nullptr;
        PhysicsSystemImpl* _physics = nullptr;
        AudioSystemImpl* _audio = nullptr;
        ui::UISystem* _ui = nullptr;

        std::vector<ActorID> _movedObjects;
        SceneDrawList _sceneDraws;
        Renderer* _drawnBy = nullptr;
    };
}
