// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgSceneNode.h"
#include "xgSubsystem.h"

namespace xg
{
    class SceneGraph;
	class ScriptEngine;

    struct GraphMembership
    {
        SceneGraph* Graph;   // which graph
        SceneNode* Node;    // graph-specific node
    };

    using ActorUpdateFn = void (*)(float dt);
    // The delta time a module's actors update with this frame; negative skips them.
    using ActorDeltaFn = float (*)(void* user, uint32_t moduleId, float dt);
    // Runs once per destroyed actor (children before their parent) while the actor's node still exists.
    using ActorDestroyedFn = void (*)(void* user, ActorID id);
    using ActorActiveFn = void (*)(void* user, ActorID id, bool active);

    class ActorRegistry : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(ActorRegistry)

    public:
        virtual ~ActorRegistry() = default;

        // Generate a new global ActorID
        virtual ActorID GenerateID() = 0;

        // Create identity node (SceneNode base)
        virtual SceneNode* CreateIdentity(ActorID id) = 0;

        // Register graph-specific node
        virtual void RegisterGraphNode(ActorID id,
            SceneGraph* graph,
            SceneNode* node) = 0;

        // Unregister graph-specific node
        virtual void UnregisterGraphNode(ActorID id,
            SceneGraph* graph) = 0;

        // Retrieve identity node
        virtual SceneNode* GetIdentity(ActorID id) const = 0;

        // Retrieve graph-specific node
        virtual SceneNode* GetGraphNode(ActorID id,
            SceneGraph* graph) const = 0;

        // Retrieve all memberships for an actor
        virtual int GetMembershipCount(ActorID id) const = 0;
        virtual bool GetMembership(ActorID id,
            int index,
            GraphMembership& outMembership) const = 0;

        virtual void AddUpdateCallback(uint32_t moduleId, ActorUpdateFn fn) = 0;
        virtual void RemoveUpdateCallback(uint32_t moduleId) = 0;
        virtual void UpdateActors(float dt) = 0;
        // Like UpdateActors, with each module's delta time from delta (null = dt for every module).
        virtual void UpdateActorsPerModule(float dt, ActorDeltaFn delta, void* user) = 0;

        // Listeners are removed with their module (RemoveDestroyListeners runs after the module's Shutdown).
        virtual void AddDestroyListener(uint32_t moduleId, ActorDestroyedFn fn, void* user) = 0;
        virtual void RemoveDestroyListener(uint32_t moduleId, ActorDestroyedFn fn, void* user) = 0;
        virtual void RemoveDestroyListeners(uint32_t moduleId) = 0;
        virtual void NotifyDestroyed(ActorID id) = 0;

        // Fixed-step updates (EngineConfig.FixedUpdateHz): one callback per module, run once per fixed step with the
        // fixed delta time, gated per module by delta like UpdateActorsPerModule. RemoveDestroyListeners also removes them.
        virtual void AddFixedUpdateCallback(uint32_t moduleId, ActorUpdateFn fn) = 0;
        virtual void RemoveFixedUpdateCallback(uint32_t moduleId) = 0;
        virtual void UpdateActorsFixedPerModule(float fixedDt, ActorDeltaFn delta, void* user) = 0;

		virtual ScriptEngine* GetEngine() const = 0;

        // An actor's active-in-hierarchy state changed (the scene graph calls NotifyActiveChanged, parents before
        // children). RemoveDestroyListeners also removes a module's active listeners.
        virtual void AddActiveListener(uint32_t moduleId, ActorActiveFn fn, void* user) = 0;
        virtual void RemoveActiveListener(uint32_t moduleId, ActorActiveFn fn, void* user) = 0;
        virtual void NotifyActiveChanged(ActorID id, bool active) = 0;
    };
}