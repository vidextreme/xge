#include "pch.h"
#include "TreeSceneGraph.h"
#include <algorithm>
#include <vector>

namespace xg
{
    namespace
    {
        SceneNodeTraits* TraitsOf(SceneNodeHierarchy* links)
        {
            return links->Owner->Get<SceneNodeTraits>();
        }

        // Active in the hierarchy: the actor's own flag and its parent's state.
        bool IsActiveUnderParent(SceneNodeHierarchy* links, const SceneNodeTraits* traits)
        {
            return !HasAny(traits->Traits, NodeTraits::Inactive)
                && (!links->Parent || !HasAny(TraitsOf(links->Parent)->Traits, NodeTraits::InactiveInHierarchy));
        }
    }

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
        // Must have the hierarchy and traits mixins
        auto h = node->Get<SceneNodeHierarchy>();
        auto traits = node->Get<SceneNodeTraits>();
        if (!h || !traits)
            return;

        h->Owner = node;
        traits->Owner = node;

        _nodes[node->Id] = { h, traits };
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
        return (it != _nodes.end()) ? it->second.Links->Owner : nullptr;
    }

    int TreeSceneGraph::CopyRootIds(ActorID* out, int capacity) const
    {
        std::vector<ActorID> roots;
        roots.reserve(_nodes.size());
        for (const auto& [id, entry] : _nodes)
        {
            if (!entry.Links->Parent)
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
        SceneNodeTraits* own = it->second.Traits;
        if (HasAny(own->Traits, NodeTraits::Inactive) == !active)
            return true;
        own->Traits = WithTraits(own->Traits, NodeTraits::Inactive, !active);
        ++_version;
        RefreshActive(it->second.Links);
        return true;
    }

    bool TreeSceneGraph::IsActiveSelf(ActorID id) const
    {
        auto it = _nodes.find(id);
        return it != _nodes.end() && !HasAny(it->second.Traits->Traits, NodeTraits::Inactive);
    }

    bool TreeSceneGraph::IsActiveInHierarchy(ActorID id) const
    {
        auto it = _nodes.find(id);
        return it != _nodes.end() && !HasAny(it->second.Traits->Traits, NodeTraits::InactiveInHierarchy);
    }

    bool TreeSceneGraph::SetTraits(ActorID id, NodeTraits mask, NodeTraits traits)
    {
        auto it = _nodes.find(id);
        if (it == _nodes.end())
            return false;
        SceneNodeTraits* own = it->second.Traits;
        const uint32_t bits = static_cast<uint32_t>(mask) & SettableTraits;
        const NodeTraits changed = static_cast<NodeTraits>((static_cast<uint32_t>(own->Traits) & ~bits) | (static_cast<uint32_t>(traits) & bits));
        if (own->Traits == changed)
            return true;
        own->Traits = changed;
        ++_version;
        ++_traitsVersion;
        return true;
    }

    NodeTraits TreeSceneGraph::GetTraits(ActorID id) const
    {
        auto it = _nodes.find(id);
        return it != _nodes.end() ? it->second.Traits->Traits : NodeTraits::None;
    }

    bool TreeSceneGraph::SetLayer(ActorID id, uint32_t layer)
    {
        auto it = _nodes.find(id);
        if (it == _nodes.end() || layer >= ActorLayerCount)
            return false;
        SceneNodeTraits* own = it->second.Traits;
        if (own->Layer == layer)
            return true;
        own->Layer = layer;
        ++_version;
        ++_traitsVersion;
        if (_layerChanges.size() >= MaxLayerChanges)
        {
            _layerChangesBefore += _layerChanges.size();
            _layerChanges.clear();
        }
        _layerChanges.push_back(id);
        return true;
    }

    uint32_t TreeSceneGraph::GetLayerChanges(uint64_t since, ActorID* actors, uint32_t capacity, uint64_t* next) const
    {
        if (next)
            *next = _layerChangesBefore + _layerChanges.size();
        if (since < _layerChangesBefore || since > _layerChangesBefore + _layerChanges.size())
            return UINT32_MAX;
        const size_t first = static_cast<size_t>(since - _layerChangesBefore);
        const size_t count = _layerChanges.size() - first;
        if (actors)
            std::copy_n(_layerChanges.begin() + static_cast<std::ptrdiff_t>(first), (std::min)(count, static_cast<size_t>(capacity)), actors);
        return static_cast<uint32_t>(count);
    }

    uint32_t TreeSceneGraph::GetLayer(ActorID id) const
    {
        auto it = _nodes.find(id);
        return it != _nodes.end() ? it->second.Traits->Layer : 0;
    }

    void TreeSceneGraph::RefreshActive(SceneNodeHierarchy* node)
    {
        std::vector<SceneNodeHierarchy*> stack{ node };
        while (!stack.empty())
        {
            SceneNodeHierarchy* h = stack.back();
            stack.pop_back();
            SceneNodeTraits* own = TraitsOf(h);
            const bool active = IsActiveUnderParent(h, own);
            if (HasAny(own->Traits, NodeTraits::InactiveInHierarchy) == !active)
                continue;
            own->Traits = WithTraits(own->Traits, NodeTraits::InactiveInHierarchy, !active);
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
