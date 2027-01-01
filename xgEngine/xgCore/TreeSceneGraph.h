#pragma once
#include "xgSceneGraph.h"
#include "xgActorRegistry.h"
#include "xgSceneNodeEngine.h"   // mixin-based concrete node

namespace xg
{
    class TreeSceneGraph : public SceneGraph
    {
        XG_DECLARE_SUBSYSTEM(TreeSceneGraph, SceneGraph)
    public:
        explicit TreeSceneGraph(ActorRegistry& registry);

        ~TreeSceneGraph() override;

        void RegisterNode(SceneNode* node) override;
        void DestroyNode(SceneNode* node) override;

        void SetParent(SceneNode* child, SceneNode* parent) override;
        void Traverse(SceneNode* root, void(*visitor)(SceneNode*)) override;

        SceneNode* GetNode(ActorID id) const override;
        int CopyRootIds(ActorID* out, int capacity) const override;
        bool SetActive(ActorID id, bool active) override;
        bool IsActiveSelf(ActorID id) const override;
        bool IsActiveInHierarchy(ActorID id) const override;
        uint64_t GetVersion() const override { return _version; }
        void MarkChanged() override { ++_version; }
        bool SetTraits(ActorID id, NodeTraits mask, NodeTraits traits) override;
        NodeTraits GetTraits(ActorID id) const override;
        bool SetLayer(ActorID id, uint32_t layer) override;
        uint32_t GetLayer(ActorID id) const override;
        uint64_t GetTraitsVersion() const override { return _traitsVersion; }
        uint32_t GetLayerChanges(uint64_t since, ActorID* actors, uint32_t capacity, uint64_t* next) const override;

    private:

        struct Entry
        {
            SceneNodeHierarchy* Links = nullptr;
            SceneNodeTraits* Traits = nullptr;
        };

        // Graph-specific storage
        std::unordered_map<ActorID, Entry> _nodes;
        uint64_t _version = 1;
        uint64_t _traitsVersion = 1;
        // The last layer changes, and how many came before them.
        static constexpr size_t MaxLayerChanges = 16384;
        std::vector<ActorID> _layerChanges;
        uint64_t _layerChangesBefore = 1;

        void AddChild(SceneNodeHierarchy* parent, SceneNodeHierarchy* child);
        void RemoveChild(SceneNodeHierarchy* child);
        void RefreshActive(SceneNodeHierarchy* node);
    };
}
