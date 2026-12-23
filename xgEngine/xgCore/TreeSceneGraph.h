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

    private:

        // Graph-specific storage (SceneNode* → SceneNodeHierarchy*)
        std::unordered_map<ActorID, SceneNodeHierarchy*> _nodes;
        uint64_t _version = 1;

        void AddChild(SceneNodeHierarchy* parent, SceneNodeHierarchy* child);
        void RemoveChild(SceneNodeHierarchy* child);
        void RefreshActive(SceneNodeHierarchy* node);
    };
}
