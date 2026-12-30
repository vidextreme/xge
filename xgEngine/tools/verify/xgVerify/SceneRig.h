// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <functional>
#include <initializer_list>
#include <map>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>
#include "xgActorRegistry.h"
#include "xgEngine.h"
#include "xgHierarchyNode.h"
#include "xgSceneGraph.h"
#include "xgSceneGraphFactory.h"
#include "xgSubsystemFactory.h"
#include "xgTransforms.h"

namespace verify
{
    // A real engine without a window, renderer or game modules, holding the scene systems a group asks for on a
    // code-less module. Tests drive the systems directly, frame by frame.
    class SceneRig
    {
    public:
        explicit SceneRig(std::initializer_list<const char*> systems, int32_t workers = 0)
        {
            _engine.AddLogCallback(LogLine);
            xg::SetLogger(_engine.GetLogger());
            xg::EngineConfig config;
            config.JobWorkers = workers;
            _engine.Initialize(config);
            _module = _engine.AddScriptModule("verify", nullptr, nullptr, "core");
            auto* actors = _engine.GetSubsystem<xg::ActorRegistry>();
            auto* factory = _engine.GetSubsystem<xg::SubsystemFactory>();
            for (const char* system : systems)
            {
                TypeID type = 0;
                xg::Subsystem* created = factory->Create(system, *actors, _module->GetModuleId(), &type);
                if (!created)
                    continue;
                _engine.RegisterSubsystemByTypeID(_module, type, created);
                _types.push_back(type);
            }
            _engine.RegisterSubsystem<xg::SceneGraph>(_module, _engine.GetSubsystem<xg::SceneGraphFactory>()->Create("tree", *actors));
            _types.push_back(xg::SceneGraph::SuperTypeID);
        }

        ~SceneRig()
        {
            for (auto it = _types.rbegin(); it != _types.rend(); ++it)
                _engine.UnregisterSubsystemByTypeID(_module, *it);
        }

        SceneRig(const SceneRig&) = delete;
        SceneRig& operator=(const SceneRig&) = delete;

        template<typename T>
        T* Get() { return _engine.GetSubsystem<T>(_module->GetModuleId()); }

        xg::Engine& GetEngine() { return _engine; }

        uint32_t ModuleId() const { return _module->GetModuleId(); }

        xg::SceneGraph& Graph() { return *Get<xg::SceneGraph>(); }

        xg::HierarchyNode* CreateActor(float x, float y, float z)
        {
            xg::HierarchyNode* node = xg::CreateNode<xg::HierarchyNode>(Graph());
            xg::TransformSystem* transforms = Get<xg::TransformSystem>();
            if (transforms && transforms->Add(node->Id))
            {
                xg::TransformData local = { { x, y, z }, { 0.0f, 0.0f, 0.0f, 1.0f }, { 1.0f, 1.0f, 1.0f } };
                transforms->SetLocal(node->Id, &local);
            }
            return node;
        }

        void MoveActor(xg::ActorID actor, float x, float y, float z)
        {
            xg::TransformData local = {};
            Get<xg::TransformSystem>()->GetLocal(actor, &local);
            local.Position[0] = x;
            local.Position[1] = y;
            local.Position[2] = z;
            Get<xg::TransformSystem>()->SetLocal(actor, &local);
        }

    private:
        static void LogLine(xg::MessageType type, const char* message);

        xg::Engine _engine;
        xg::ScriptModule* _module = nullptr;
        std::vector<TypeID> _types;
    };
}
