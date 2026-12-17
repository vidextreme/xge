#include "pch.h"
#include "ActorRegistryImpl.h"

namespace xg
{
    ActorRegistryImpl::ActorRegistryImpl(ScriptEngine* engine, uint16_t machineID)
        : _idGen(machineID), _engine(engine)
    {}

    ActorRegistryImpl::~ActorRegistryImpl()
    {
        // Destroy identity nodes
        for (auto& [id, rec] : _actors)
            delete rec.Identity;
    }

    ActorID ActorRegistryImpl::GenerateID()
    {
        return _idGen.Generate();
    }

    SceneNode* ActorRegistryImpl::CreateIdentity(ActorID id)
    {
        auto* node = new SceneNode(id, SceneNode_None);
        _actors[id].Identity = node;
        return node;
    }

    void ActorRegistryImpl::RegisterGraphNode(ActorID id,
        SceneGraph* graph,
        SceneNode* node)
    {
        _actors[id].Memberships.push_back({ graph, node });
    }

    void ActorRegistryImpl::UnregisterGraphNode(ActorID id,
        SceneGraph* graph)
    {
        auto it = _actors.find(id);
        if (it == _actors.end())
            return;

        auto& list = it->second.Memberships;

        list.erase(
            std::remove_if(list.begin(), list.end(),
                [graph](const GraphMembership& m)
                {
                    return m.Graph == graph;
                }),
            list.end()
        );
    }

    SceneNode* ActorRegistryImpl::GetIdentity(ActorID id) const
    {
        auto it = _actors.find(id);
        return (it != _actors.end()) ? it->second.Identity : nullptr;
    }

    SceneNode* ActorRegistryImpl::GetGraphNode(ActorID id,
        SceneGraph* graph) const
    {
        auto it = _actors.find(id);
        if (it == _actors.end())
            return nullptr;

        for (auto& m : it->second.Memberships)
            if (m.Graph == graph)
                return m.Node;

        return nullptr;
    }

    int ActorRegistryImpl::GetMembershipCount(ActorID id) const
    {
        auto it = _actors.find(id);
        return (it != _actors.end()) ? (int)it->second.Memberships.size() : 0;
    }

    bool ActorRegistryImpl::GetMembership(ActorID id,
        int index,
        GraphMembership& outMembership) const
    {
        auto it = _actors.find(id);
        if (it == _actors.end())
            return false;

        auto& list = it->second.Memberships;
        if (index < 0 || index >= (int)list.size())
            return false;

        outMembership = list[index];
        return true;
    }

    void ActorRegistryImpl::AddUpdateCallback(uint32_t moduleId, ActorUpdateFn fn)
    {
        if (!fn)
            return;

        for (auto& entry : _updateCallbacks)
        {
            if (entry.first == moduleId)
            {
                entry.second = fn;
                return;
            }
        }
        _updateCallbacks.emplace_back(moduleId, fn);
    }

    void ActorRegistryImpl::RemoveUpdateCallback(uint32_t moduleId)
    {
        _updateCallbacks.erase(
            std::remove_if(_updateCallbacks.begin(), _updateCallbacks.end(),
                [moduleId](const std::pair<uint32_t, ActorUpdateFn>& entry)
                {
                    return entry.first == moduleId;
                }),
            _updateCallbacks.end()
        );
    }

    void ActorRegistryImpl::UpdateActors(float dt)
    {
        const auto callbacks = _updateCallbacks;
        for (const auto& entry : callbacks)
            entry.second(dt);
    }

    void ActorRegistryImpl::UpdateActorsPerModule(float dt, ActorDeltaFn delta, void* user)
    {
        const auto callbacks = _updateCallbacks;
        for (const auto& entry : callbacks)
        {
            const float moduleDt = delta ? delta(user, entry.first, dt) : dt;
            if (moduleDt >= 0.0f)
                entry.second(moduleDt);
        }
    }

    void ActorRegistryImpl::AddDestroyListener(uint32_t moduleId, ActorDestroyedFn fn, void* user)
    {
        if (!fn)
            return;
        RemoveDestroyListener(moduleId, fn, user);
        _destroyListeners.push_back({ moduleId, fn, user });
    }

    void ActorRegistryImpl::RemoveDestroyListener(uint32_t moduleId, ActorDestroyedFn fn, void* user)
    {
        std::erase_if(_destroyListeners, [&](const DestroyListener& l) { return l.ModuleId == moduleId && l.Fn == fn && l.User == user; });
    }

    void ActorRegistryImpl::RemoveDestroyListeners(uint32_t moduleId)
    {
        std::erase_if(_destroyListeners, [&](const DestroyListener& l) { return l.ModuleId == moduleId; });
        std::erase_if(_activeListeners, [&](const ActiveListener& l) { return l.ModuleId == moduleId; });
        RemoveFixedUpdateCallback(moduleId);
    }

    void ActorRegistryImpl::AddFixedUpdateCallback(uint32_t moduleId, ActorUpdateFn fn)
    {
        if (!fn)
            return;
        for (auto& entry : _fixedUpdateCallbacks)
        {
            if (entry.first == moduleId)
            {
                entry.second = fn;
                return;
            }
        }
        _fixedUpdateCallbacks.emplace_back(moduleId, fn);
    }

    void ActorRegistryImpl::RemoveFixedUpdateCallback(uint32_t moduleId)
    {
        std::erase_if(_fixedUpdateCallbacks, [moduleId](const std::pair<uint32_t, ActorUpdateFn>& entry) { return entry.first == moduleId; });
    }

    void ActorRegistryImpl::UpdateActorsFixedPerModule(float fixedDt, ActorDeltaFn delta, void* user)
    {
        const auto callbacks = _fixedUpdateCallbacks;
        for (const auto& entry : callbacks)
        {
            if (!delta || delta(user, entry.first, fixedDt) >= 0.0f)
                entry.second(fixedDt);
        }
    }

    ScriptEngine* ActorRegistryImpl::GetEngine() const
    {
        return _engine;
    }

    void ActorRegistryImpl::NotifyDestroyed(ActorID id)
    {
        const std::vector<DestroyListener> listeners = _destroyListeners;
        for (const DestroyListener& l : listeners)
            l.Fn(l.User, id);
    }

    void ActorRegistryImpl::AddActiveListener(uint32_t moduleId, ActorActiveFn fn, void* user)
    {
        if (!fn)
            return;
        RemoveActiveListener(moduleId, fn, user);
        _activeListeners.push_back({ moduleId, fn, user });
    }

    void ActorRegistryImpl::RemoveActiveListener(uint32_t moduleId, ActorActiveFn fn, void* user)
    {
        std::erase_if(_activeListeners, [&](const ActiveListener& l) { return l.ModuleId == moduleId && l.Fn == fn && l.User == user; });
    }

    void ActorRegistryImpl::NotifyActiveChanged(ActorID id, bool active)
    {
        const std::vector<ActiveListener> listeners = _activeListeners;
        for (const ActiveListener& l : listeners)
            l.Fn(l.User, id, active);
    }
}
