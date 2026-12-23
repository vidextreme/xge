#include "pch.h"
#include "TreeSceneGraph.h"
#include <algorithm>
#include <vector>

namespace xg
{
    TreeSceneGraph::TreeSceneGraph(ActorRegistry& registry)
    {
        _registry = &registry;
    }

    TreeSceneGraph::~TreeSceneGraph()
    {
        // Graph-specific nodes are owned by whoever created them.
        // We only unregister them.
        for (auto& kv : _nodes)
            _registry->UnregisterGraphNode(kv.first, this);
    }

    void TreeSceneGraph::RegisterNode(SceneNode* node)
    {
        // Must have hierarchy mixin
        if (!(node->TypeMask & SceneNode_Hierarchy))
            return;

        auto h = node->Get<SceneNodeHierarchy>();

        h->Owner = node;

        _nodes[node->Id] = h;
        ++_version;

        // Register membership
        _registry->RegisterGraphNode(node->Id, this, node);

        // Default parent = none (user must call SetParent)
    }

    void TreeSceneGraph::DestroyNode(SceneNode* node)
    {
        if (!node || _nodes.find(node->Id) == _nodes.end())
            return;

        std::vector<SceneNodeHierarchy*> order;
        std::vector<SceneNodeHierarchy*> stack{ node->Get<SceneNodeHierarchy>() };
        while (!stack.empty())
        {
            SceneNodeHierarchy* h = stack.back();
            stack.pop_back();
            order.push_back(h);
            for (SceneNodeHierarchy* child = h->FirstChild; child; child = child->NextSibling)
                stack.push_back(child);
        }

        for (auto it = order.rbegin(); it != order.rend(); ++it)
        {
            SceneNodeHierarchy* h = *it;
            SceneNode* owner = h->Owner;
            const ActorID id = owner->Id;
            _registry->NotifyDestroyed(id);
            RemoveChild(h);
            _registry->UnregisterGraphNode(id, this);
            _nodes.erase(id);
            delete owner;
        }
        ++_version;
    }

    void TreeSceneGraph::SetParent(SceneNode* childNode, SceneNode* parentNode)
    {
        auto* child = childNode ? childNode->Get<SceneNodeHierarchy>() : nullptr;
        if (!child)
            return;
        auto* parent = parentNode ? parentNode->Get<SceneNodeHierarchy>() : nullptr;

        RemoveChild(child);
        if (parent)
            AddChild(parent, child);
        ++_version;
        RefreshActive(child);
    }

    void TreeSceneGraph::Traverse(SceneNode* rootNode,
        void(*visitor)(SceneNode*))
    {
        auto* root = rootNode->Get<SceneNodeHierarchy>();
        if (!root)
            return;

        std::vector<SceneNodeHierarchy*> stack{ root };

        while (!stack.empty())
        {
            SceneNodeHierarchy* node = stack.back();
            stack.pop_back();
            SceneNode* snode = node->Owner;
            visitor(snode);

            for (auto* child = node->FirstChild;
                child != nullptr;
                child = child->NextSibling)
            {
                stack.push_back(child);
            }
        }
    }

    SceneNode* TreeSceneGraph::GetNode(ActorID id) const
    {
        auto it = _nodes.find(id);
        return (it != _nodes.end()) ? it->second->Owner : nullptr;
    }

    int TreeSceneGraph::CopyRootIds(ActorID* out, int capacity) const
    {
        std::vector<ActorID> roots;
        roots.reserve(_nodes.size());
        for (const auto& [id, node] : _nodes)
        {
            if (!node->Parent)
                roots.push_back(id);
        }
        std::sort(roots.begin(), roots.end());
        if (out)
        {
            const int count = (std::min)(capacity, static_cast<int>(roots.size()));
            for (int i = 0; i < count; ++i)
                out[i] = roots[i];
        }
        return static_cast<int>(roots.size());
    }

    bool TreeSceneGraph::SetActive(ActorID id, bool active)
    {
        auto it = _nodes.find(id);
        if (it == _nodes.end())
            return false;
        SceneNodeHierarchy* node = it->second;
        if (node->ActiveSelf == active)
            return true;
        node->ActiveSelf = active;
        ++_version;
        RefreshActive(node);
        return true;
    }

    bool TreeSceneGraph::IsActiveSelf(ActorID id) const
    {
        auto it = _nodes.find(id);
        return it != _nodes.end() && it->second->ActiveSelf;
    }

    bool TreeSceneGraph::IsActiveInHierarchy(ActorID id) const
    {
        auto it = _nodes.find(id);
        return it != _nodes.end() && it->second->ActiveInHierarchy;
    }

    void TreeSceneGraph::RefreshActive(SceneNodeHierarchy* node)
    {
        const bool parentActive = !node->Parent || node->Parent->ActiveInHierarchy;
        if (node->ActiveInHierarchy == (parentActive && node->ActiveSelf))
            return;
        std::vector<SceneNodeHierarchy*> stack{ node };
        while (!stack.empty())
        {
            SceneNodeHierarchy* h = stack.back();
            stack.pop_back();
            const bool active = (!h->Parent || h->Parent->ActiveInHierarchy) && h->ActiveSelf;
            if (h->ActiveInHierarchy == active)
                continue;
            h->ActiveInHierarchy = active;
            _registry->NotifyActiveChanged(h->Owner->Id, active);
            for (SceneNodeHierarchy* child = h->LastChild; child; child = child->PrevSibling)
                stack.push_back(child);
        }
    }

    void TreeSceneGraph::AddChild(SceneNodeHierarchy* parent,
        SceneNodeHierarchy* child)
    {
        child->Parent = parent;
        child->NextSibling = nullptr;
        child->PrevSibling = parent->LastChild;
        if (parent->LastChild)
            parent->LastChild->NextSibling = child;
        else
            parent->FirstChild = child;
        parent->LastChild = child;
    }

    void TreeSceneGraph::RemoveChild(SceneNodeHierarchy* child)
    {
        auto* parent = child->Parent;
        if (!parent)
            return;

        if (child->PrevSibling)
            child->PrevSibling->NextSibling = child->NextSibling;
        else
            parent->FirstChild = child->NextSibling;
        if (child->NextSibling)
            child->NextSibling->PrevSibling = child->PrevSibling;
        else
            parent->LastChild = child->PrevSibling;

        child->Parent = nullptr;
        child->NextSibling = nullptr;
        child->PrevSibling = nullptr;
    }
}
