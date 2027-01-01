// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "SceneDriverImpl.h"
#include "public/xgEngine.h"
#include "xgTransforms.h"
#include "xgResources.h"
#include "MeshRenderSystemImpl.h"
#include "LightSystemImpl.h"
#include "RenderSceneSystemImpl.h"
#include "ArchetypeDriveSystemImpl.h"
#include "PhysicsSystemImpl.h"
#include "AudioSystemImpl.h"
#include "NavigationSystemImpl.h"
#include "xgEventQueue.h"
#include "xgInput.h"
#include "xgUI.h"
#include <algorithm>
#include <cstring>
#include <string>

namespace xg
{
    SceneDriverImpl::SceneDriverImpl(Engine* engine, uint32_t moduleId)
        : _engine(engine)
        , _moduleId(moduleId)
    {}

    void SceneDriverImpl::Bind()
    {
        if (_bound || !_engine)
            return;
        _bound = true;
        _transforms = _engine->GetSubsystem<TransformSystem>(_moduleId);
        _meshes = static_cast<MeshRenderSystemImpl*>(_engine->GetSubsystem<MeshRenderSystem>(_moduleId));
        _lights = static_cast<LightSystemImpl*>(_engine->GetSubsystem<LightSystem>(_moduleId));
        _renderScene = static_cast<RenderSceneSystemImpl*>(_engine->GetSubsystem<RenderSceneSystem>(_moduleId));
        _archetypes = static_cast<ArchetypeDriveSystemImpl*>(_engine->GetSubsystem<ArchetypeDriveSystem>(_moduleId));
        _physics = static_cast<PhysicsSystemImpl*>(_engine->GetSubsystem<PhysicsSystem>(_moduleId));
        _audio = static_cast<AudioSystemImpl*>(_engine->GetSubsystem<AudioSystem>(_moduleId));
        _navigation = static_cast<NavigationSystemImpl*>(_engine->GetSubsystem<NavigationSystem>(_moduleId));
        _ui = _engine->GetSubsystem<ui::UISystem>(_moduleId);
        if (_ui)
            _ui->SetSceneQuery(this);
        if (_physics && _archetypes)
        {
            _physics->SetArchetypes(_archetypes);
            _archetypes->SetPhysics(_physics);
        }
        AddFrameSteps();
        ApplyConfig();
    }

    void SceneDriverImpl::AddFrameSteps()
    {
        if (_transforms)
            _frameSteps.Add({ "Transforms", 0, FrameData_Transforms, [this] { _transforms->Update(); } });
        if (_archetypes)
            _frameSteps.Add({ "Archetypes", 0, FrameData_Transforms | FrameData_Archetypes | FrameData_DrawList | FrameData_Resources, [this]
            {
                UseDrawList();
                if (_meshes)
                    _meshes->TakeLayerChanges(_engine->GetSubsystem<SceneGraph>(_moduleId));
                _archetypes->Update(_renderer, _sceneDraws, _meshes);
                if (_transforms)
                    _transforms->Update();
            } });
        if (_meshes)
            _frameSteps.Add({ "Mesh Renderers", FrameData_Transforms, FrameData_MeshRenderers | FrameData_DrawList | FrameData_Resources, [this]
            {
                UseDrawList();
                _meshes->TakeLayerChanges(_engine->GetSubsystem<SceneGraph>(_moduleId));
                _meshes->Update(_renderer, _sceneDraws, &_frameSteps);
            } });
        _frameSteps.Add({ "Submit Draws", 0, FrameData_DrawList | FrameData_RenderScene, [this]
        {
            UseDrawList();
            if (_renderer)
                _sceneDraws.Submit(*_renderer);
        } });
        if (_lights)
            _frameSteps.Add({ "Lights", FrameData_Transforms | FrameData_LightComponents, FrameData_LightList, [this] { _lights->Collect(); },
                [this] { return _lights->Prepare() >= WorkerLights; }, [this] { _lights->Send(_renderer); } });
        if (_renderScene)
            _frameSteps.Add({ "Render Scene", FrameData_Transforms | FrameData_LightList, FrameData_RenderScene | FrameData_Moods | FrameData_Resources, [this]
            {
                UseMoodResources();
                _renderScene->Submit(_renderer, _lights, _renderDt);
            } });
        if (_audio)
            _frameSteps.Add({ "Audio", FrameData_Transforms | FrameData_Moods, FrameData_Audio | FrameData_Physics | FrameData_Resources, [this]
            {
                if (_renderScene)
                    _audio->SetMoods(_renderScene->GetMoodEntries());
                _audio->Update(_renderDt);
            } });
        if (_ui)
            _frameSteps.Add({ "Game UI", FrameData_Transforms, FrameData_UI | FrameData_Physics | FrameData_RenderScene | FrameData_Resources,
                [this] { _ui->Update(_renderer, _renderDt, _engine->GetTime()->DeltaTime); } });
    }

    void SceneDriverImpl::UseDrawList()
    {
        if (_renderer != _drawnBy)
            _sceneDraws.Reset();
        _drawnBy = _renderer;
    }

    void SceneDriverImpl::ApplyConfig()
    {
        const EngineConfig* config = _engine->GetEngineConfig();
        if (_renderScene && config && config->RenderMood && *config->RenderMood)
        {
            ResourceGUID mood = {};
            if (ParseResourceGUID(config->RenderMood, std::strlen(config->RenderMood), &mood))
                _renderScene->SetProjectMood(&mood);
            else
                xg::Log(xg::MessageType::Warning, "RenderMood \"%s\" isn't an asset GUID", config->RenderMood);
        }
        if (!_renderScene || !config || !config->RenderPipeline || !*config->RenderPipeline)
            return;
        ResourceGUID pipeline = {};
        if (ParseResourceGUID(config->RenderPipeline, std::strlen(config->RenderPipeline), &pipeline) && !IsZero(pipeline))
            _renderScene->SetRenderPipeline(static_cast<uint32_t>(RenderPipelineSlot::Default), &pipeline);
        else
            xg::Log(xg::MessageType::Warning, "RenderPipeline \"%s\" isn't an asset GUID", config->RenderPipeline);
    }

    void SceneDriverImpl::AttachRenderer(Renderer* renderer)
    {
        if (_renderScene)
            _renderScene->SetRenderer(renderer);
        if (_meshes)
            _meshes->SetRenderer(renderer);

        ResourceSystem* resources = _engine->GetSubsystem<ResourceSystem>(_moduleId);
        const Engine::RenderResourceTypes types = _engine->GetRenderResourceTypes();
        if (_renderScene && resources)
        {
            if (types.Texture != 0)
                _renderScene->SetTextureResources(resources, types.Texture);
            if (types.Shader != 0 && types.Material != 0)
                _renderScene->SetPassResources(resources, types.Shader, types.Material);
        }

        UseMoodResources();

        const EngineConfig* config = _engine->GetEngineConfig();
        if (_qualityApplied || !_renderScene || !config)
            return;
        _qualityApplied = true;
        if (config->RenderScale > 0.0f)
            _renderScene->SetRenderScale(config->RenderScale);
        _renderScene->SetLightShadowAtlas(static_cast<uint32_t>((std::max)(config->LightShadowAtlas, 0)));
        _renderScene->SetSoftShadows(static_cast<uint32_t>((std::max)(config->SoftShadows, 0)));
        _renderScene->SetAntiAliasing(static_cast<uint32_t>((std::max)(config->AntiAliasing, 0)));
        if (config->ShadowResolution > 0)
            _renderScene->SetShadowResolution(static_cast<uint32_t>(config->ShadowResolution));
        if (!config->RenderTier || !*config->RenderTier)
            return;
        const std::string tier = config->RenderTier;
        if (tier == "low" || tier == "Low")
            _renderScene->SetRenderQualityTier(XG_RenderQualityLow);
        else if (tier == "medium" || tier == "Medium")
            _renderScene->SetRenderQualityTier(XG_RenderQualityMedium);
        else if (tier == "high" || tier == "High")
            _renderScene->SetRenderQualityTier(XG_RenderQualityHigh);
        else
            xg::Log(xg::MessageType::Warning, "RenderTier \"%s\" isn't low, medium or high", config->RenderTier);
    }

    void SceneDriverImpl::UseMoodResources()
    {
        const uint32_t type = _engine->GetRenderResourceTypes().Mood;
        if (_renderScene && type != 0 && _renderScene->GetMoodResourceType() != type)
            _renderScene->SetMoodResources(_engine->GetSubsystem<ResourceSystem>(_moduleId), type);
    }

    void SceneDriverImpl::DetachRenderer()
    {
        if (_renderScene)
        {
            _renderScene->SetPassResources(nullptr, 0, 0);
            _renderScene->SetTextureResources(nullptr, 0);
            _renderScene->SetMoodResources(nullptr, 0);
            _renderScene->SetRenderer(nullptr);
        }
        if (_meshes)
            _meshes->SetRenderer(nullptr);
        if (_ui)
            _ui->DetachRenderer();
    }

    void SceneDriverImpl::OnFrame(const FrameEvent* event)
    {
        if (!event)
            return;
        Bind();
        Renderer* renderer = event->ActiveRenderer;
        FrameTimings* timings = _engine->GetFrameTimings();
        switch (event->Phase)
        {
        case FramePhase::FixedBegin:
            if (_physics)
                _physics->BeginFrame();
            break;
        case FramePhase::FixedStep:
            if (_physics)
            {
                const FrameTimeScope time(timings, FrameTimeKind::System, "Physics Step");
                _physics->Step(event->Dt, event->Simulate != 0);
                _physics->TakeMovedObjects(_movedObjects);
                if (_archetypes)
                    _archetypes->HoldMoved(_movedObjects);
            }
            break;
        case FramePhase::FixedEnd:
            if (_navigation)
            {
                const FrameTimeScope time(timings, FrameTimeKind::System, "Navigation");
                _navigation->Update(_engine->GetTime()->DeltaTime);
            }
            if (_physics)
            {
                const FrameTimeScope time(timings, FrameTimeKind::System, "Physics Smoothing");
                _physics->Smooth(_engine->GetTime()->FixedAlpha);
                _physics->TakeMovedObjects(_movedObjects);
                if (_archetypes && !_movedObjects.empty())
                    _archetypes->HoldMoved(_movedObjects);
            }
            break;
        case FramePhase::PreRender:
            _renderer = renderer;
            _renderDt = event->Dt;
            _frameSteps.Use(_engine->GetSubsystem<JobSystem>(), timings);
            _frameSteps.Run();
            break;
        case FramePhase::Input:
            if (_ui)
            {
                const EventQueue* queue = _engine->GetSubsystem<EventQueue>();
                _ui->UpdateInput(_engine->GetSubsystem<InputSystem>(), _engine->MainWindow.get(), queue ? queue->Data() : nullptr, queue ? static_cast<int32_t>(queue->Count()) : 0, event->Dt);
            }
            break;
        case FramePhase::PostRender:
            if (_renderScene)
                _renderScene->ReadStats(renderer);
            break;
        case FramePhase::RendererChanged:
            if (renderer)
                AttachRenderer(renderer);
            else
                DetachRenderer();
            break;
        default:
            break;
        }
    }

    bool SceneDriverImpl::SetPhysicsBackend(const char* path)
    {
        Bind();
        return _physics && _physics->SetBackendModule(path);
    }

    bool SceneDriverImpl::SetAudioBackend(const char* path)
    {
        Bind();
        return _audio && _audio->SetBackendModule(path);
    }

    bool SceneDriverImpl::SetNavigationBackend(const char* path)
    {
        Bind();
        return _navigation && _navigation->SetBackendModule(path);
    }

    void SceneDriverImpl::GetDrawOwners(const uint32_t* slots, uint64_t* actors, uint32_t count) const
    {
        for (uint32_t i = 0; slots && actors && i < count; ++i)
            actors[i] = _sceneDraws.OwnerOf(slots[i]);
    }

    bool SceneDriverImpl::GetCamera(ui::UICamera* camera)
    {
        const SceneCamera* main = _renderScene ? _renderScene->GetMainCamera() : nullptr;
        if (!main)
            return false;
        for (int i = 0; i < 3; ++i)
        {
            camera->Eye[i] = main->Eye[i];
            camera->Forward[i] = main->Target[i] - main->Eye[i];
            camera->Up[i] = main->Up[i];
        }
        camera->FieldOfView = main->FieldOfView;
        camera->FovAxis = main->FovAxis;
        camera->OrthographicSize = main->OrthographicSize;
        return true;
    }

    uint32_t SceneDriverImpl::GetLayer(uint64_t actor)
    {
        const SceneGraph* graph = _engine ? _engine->GetSubsystem<SceneGraph>(_moduleId) : nullptr;
        return graph ? graph->GetLayer(actor) : 0;
    }

    bool SceneDriverImpl::IsBlocked(const float* origin, const float* direction, float distance, uint32_t layers, uint64_t actor)
    {
        constexpr float Touching = 0.001f;
        constexpr float Slack = 0.01f;
        if (!_physics || distance <= Slack)
            return false;
        PhysicsHit hits[16] = {};
        const int32_t count = (std::min)(_physics->RayCastAll(origin, direction, distance - Slack, layers, hits, 16), 16);
        for (int32_t i = 0; i < count; ++i)
            if (hits[i].Actor != actor && hits[i].Distance > Touching)
                return true;
        return false;
    }

    void SceneDriverImpl::Shutdown()
    {
        _frameSteps.Clear();
        if (_physics)
            _physics->SetArchetypes(nullptr);
        if (_archetypes)
            _archetypes->Detach();
        if (_meshes)
            _meshes->Detach();
        if (_lights)
            _lights->Detach();
        if (_renderScene)
            _renderScene->Detach();
        _transforms = nullptr;
        _meshes = nullptr;
        _lights = nullptr;
        _renderScene = nullptr;
        _archetypes = nullptr;
        _physics = nullptr;
        _audio = nullptr;
        _navigation = nullptr;
        if (_ui)
        {
            _ui->DetachRenderer();
            _ui->SetSceneQuery(nullptr);
        }
        _ui = nullptr;
        _sceneDraws.Reset();
        _drawnBy = nullptr;
    }
}
