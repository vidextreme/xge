// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgSceneNode.h"
#include "xgSubsystem.h"
#include "xgActorRegistry.h"
#include "xgNodeTraits.h"

namespace xg
{
	class ActorRegistry;
    class SceneGraph : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(SceneGraph)
    public:

        virtual ~SceneGraph() = default;

        virtual void RegisterNode(SceneNode* node) = 0;
        virtual void DestroyNode(SceneNode* node) = 0;

        virtual void SetParent(SceneNode* child, SceneNode* parent) = 0;

        virtual void Traverse(SceneNode* root,
            void(*visitor)(SceneNode*)) = 0;

        virtual SceneNode* GetNode(ActorID id) const = 0;
        inline ActorRegistry& GetRegistry() const { return *_registry; }

        // Writes up to capacity ids of parentless nodes in creation (ascending id) order; returns the total root count.
        virtual int CopyRootIds(ActorID* out, int capacity) const = 0;

        // An actor is active in the hierarchy when it and every ancestor are active. SetActive and SetParent update the
        // subtree and report each change through ActorRegistry::NotifyActiveChanged. Returns false for unknown actors.
        virtual bool SetActive(ActorID id, bool active) = 0;
        virtual bool IsActiveSelf(ActorID id) const = 0;
        virtual bool IsActiveInHierarchy(ActorID id) const = 0;

        // Changes whenever a node is added, destroyed, reparented, renamed or has its own active flag, traits or layer
        // set, so callers can
        // keep what they read from the tree. MarkChanged is for changes the graph doesn't see itself (names).
        virtual uint64_t GetVersion() const = 0;
        virtual void MarkChanged() = 0;

        // An actor's own traits. SetTraits gives the bits of mask the values in traits; Those the engine keeps
        // (Inactive, InactiveInHierarchy, HasTransform) are left alone. Returns false for unknown actors, GetTraits None.
        virtual bool SetTraits(ActorID id, NodeTraits mask, NodeTraits traits) = 0;
        virtual NodeTraits GetTraits(ActorID id) const = 0;
        // The one layer the actor is on, 0 to ActorLayerCount - 1. Returns false for unknown actors and layers.
        virtual bool SetLayer(ActorID id, uint32_t layer) = 0;
        virtual uint32_t GetLayer(ActorID id) const = 0;
        // Changes whenever SetTraits or SetLayer change something, so systems can keep what they read.
        virtual uint64_t GetTraitsVersion() const = 0;
        // The actors whose layer changed since the call that returned since (0 at first; an actor can come up more than once):
        // their number, with the first capacity of them in actors. UINT32_MAX: too long ago, so any may have. next: the value
        // for the next call.
        virtual uint32_t GetLayerChanges(uint64_t since, ActorID* actors, uint32_t capacity, uint64_t* next) const = 0;
    protected:
        ActorRegistry* _registry;
    };

    template<typename T>
    T* CreateNode(SceneGraph& graph, ActorID id)
    {
        T* node = new T(id);
        graph.RegisterNode(node);
        return node;
    }

    template<typename T>
    T* CreateNode(SceneGraph& graph)
    {
		auto id = graph.GetRegistry().GenerateID();
        T* node = new T(id);
        graph.RegisterNode(node);
        return node;
    }

} // namespace xg