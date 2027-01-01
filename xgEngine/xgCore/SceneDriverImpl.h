#pragma once
// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "xgSceneDriver.h"
#include "FrameSteps.h"
#include "SceneDrawList.h"
#include "xgUI.h"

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
    class NavigationSystemImpl;

    class SceneDriverImpl : public SceneDriver, public ui::UISceneQuery
    {
        XG_DECLARE_SUBSYSTEM(SceneDriverImpl, SceneDriver)
    public:
        SceneDriverImpl(Engine* engine, uint32_t moduleId);
        ~SceneDriverImpl() override = default;

        void Shutdown() override;

        void OnFrame(const FrameEvent* event) override;
        bool SetPhysicsBackend(const char* path) override;
        bool SetAudioBackend(const char* path) override;
        bool SetNavigationBackend(const char* path) override;
        void GetDrawOwners(const uint32_t* slots, uint64_t* actors, uint32_t count) const override;

        bool GetCamera(ui::UICamera* camera) override;
        bool IsBlocked(const float* origin, const float* direction, float distance, uint32_t layers, uint64_t actor) override;
        uint32_t GetLayer(uint64_t actor) override;

    private:
        void Bind();
        void ApplyConfig();
        // The systems of FramePhase::PreRender, in their order.
        void AddFrameSteps();
        void UseDrawList();
        void AttachRenderer(Renderer* renderer);
        void DetachRenderer();
        // Moods load with or without a renderer; their resource type changes with it.
        void UseMoodResources();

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
        NavigationSystemImpl* _navigation = nullptr;
        ui::UISystem* _ui = nullptr;

        std::vector<ActorID> _movedObjects;
        SceneDrawList _sceneDraws;
        Renderer* _drawnBy = nullptr;
        // Fewer lights than this are collected on the main thread.
        static constexpr uint32_t WorkerLights = 64;
        FrameSteps _frameSteps;
        Renderer* _renderer = nullptr;
        float _renderDt = 0.0f;
    };
}
