#pragma once
#include "xgActorRegistry.h"

namespace xg
{
    class ActorRegistryImpl : public ActorRegistry
    {
        XG_DECLARE_SUBSYSTEM(ActorRegistryImpl, ActorRegistry)
    public:
        ActorRegistryImpl(ScriptEngine* engine, uint16_t machineID = 1);
        ~ActorRegistryImpl() override;

        ActorID GenerateID() override;
        SceneNode* CreateIdentity(ActorID id) override;

        void RegisterGraphNode(ActorID id,
            SceneGraph* graph,
            SceneNode* node) override;

        void UnregisterGraphNode(ActorID id,
            SceneGraph* graph) override;

        SceneNode* GetIdentity(ActorID id) const override;

        SceneNode* GetGraphNode(ActorID id,
            SceneGraph* graph) const override;

        int GetMembershipCount(ActorID id) const override;
        bool GetMembership(ActorID id,
            int index,
            GraphMembership& outMembership) const override;

        void AddUpdateCallback(uint32_t moduleId, ActorUpdateFn fn) override;
        void RemoveUpdateCallback(uint32_t moduleId) override;
        void UpdateActors(float dt) override;
        void UpdateActorsPerModule(float dt, ActorDeltaFn delta, void* user) override;

        void AddDestroyListener(uint32_t moduleId, ActorDestroyedFn fn, void* user) override;
        void RemoveDestroyListener(uint32_t moduleId, ActorDestroyedFn fn, void* user) override;
        void RemoveDestroyListeners(uint32_t moduleId) override;
        void NotifyDestroyed(ActorID id) override;
        void AddActiveListener(uint32_t moduleId, ActorActiveFn fn, void* user) override;
        void RemoveActiveListener(uint32_t moduleId, ActorActiveFn fn, void* user) override;
        void NotifyActiveChanged(ActorID id, bool active) override;

        void AddFixedUpdateCallback(uint32_t moduleId, ActorUpdateFn fn) override;
        void RemoveFixedUpdateCallback(uint32_t moduleId) override;
        void UpdateActorsFixedPerModule(float fixedDt, ActorDeltaFn delta, void* user) override;

        ScriptEngine* GetEngine() const override;
    private:
        struct ActorRecord
        {
            SceneNode* Identity = nullptr;
            std::vector<GraphMembership> Memberships;
        };

        xgIDGenerator _idGen;
        std::unordered_map<ActorID, ActorRecord> _actors;
        std::vector<std::pair<uint32_t, ActorUpdateFn>> _updateCallbacks;
        std::vector<std::pair<uint32_t, ActorUpdateFn>> _fixedUpdateCallbacks;

        struct DestroyListener
        {
            uint32_t ModuleId;
            ActorDestroyedFn Fn;
            void* User;
        };
        std::vector<DestroyListener> _destroyListeners;

        struct ActiveListener
        {
            uint32_t ModuleId;
            ActorActiveFn Fn;
            void* User;
        };
        std::vector<ActiveListener> _activeListeners;
		ScriptEngine* _engine = nullptr;
    };
}
