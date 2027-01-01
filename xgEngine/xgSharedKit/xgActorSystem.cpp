#include "pch.h"
#include "xgActorSystem.h"
#include "xgHierarchyNode.h"
#include "xgSceneGraph.h"
#include "xgScriptEngine.h"
#include "xgActorRegistry.h"
#include "xgEngineDef.h"

using namespace xg;

constexpr const char* DEFAULT_ACTOR_NAME = "actor";

void _SetActorName(HierarchyNode* hNode, const char* newName)
{
    if (hNode->OwnsName)
        free(const_cast<char*>(hNode->Name));
    hNode->Name = nullptr;
    hNode->OwnsName = false;

    if (!newName || strcmp(newName, DEFAULT_ACTOR_NAME) == 0)
    {
        hNode->Name = DEFAULT_ACTOR_NAME;
        return;
    }

    const size_t len = strlen(newName);
    char* buffer = static_cast<char*>(malloc(len + 1));
    memcpy(buffer, newName, len + 1);
    hNode->Name = buffer;
    hNode->OwnsName = true;
}

ActorID XG_CreateActor(ScriptEngine* engine, uint32_t moduleId)
{
    return XG_CreateActorWithName(engine, DEFAULT_ACTOR_NAME, moduleId);
}

ActorID XG_CreateActorWithName(ScriptEngine* engine, const char* actorName, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine->GetSubsystem<SceneGraph>(moduleId);
    HierarchyNode* node = CreateNode<HierarchyNode>(*sceneGraph);
    _SetActorName(node, actorName);
    return node->Id;
}

const char* XG_GetActorName(ScriptEngine* engine, ActorID id, uint32_t moduleId)
{
	SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
	SceneNode* node = sceneGraph ? sceneGraph->GetNode(id) : nullptr;
	HierarchyNode* hNode = node ? node->Get<HierarchyNode>() : nullptr;
	return hNode ? hNode->Name : nullptr;
}

namespace
{
    SceneNodeHierarchy* HierarchyOf(SceneGraph* sceneGraph, ActorID id)
    {
        SceneNode* node = sceneGraph && id != 0 ? sceneGraph->GetNode(id) : nullptr;
        return node ? node->Get<SceneNodeHierarchy>() : nullptr;
    }
}

int XG_ActorGetRoots(ScriptEngine* engine, ActorID* out, int capacity, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph ? sceneGraph->CopyRootIds(out, capacity) : 0;
}

int XG_ActorGetChildren(ScriptEngine* engine, ActorID id, ActorID* out, int capacity, uint32_t moduleId)
{
    SceneNodeHierarchy* node = HierarchyOf(engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr, id);
    if (!node)
        return 0;
    int count = 0;
    for (SceneNodeHierarchy* child = node->FirstChild; child; child = child->NextSibling)
    {
        if (out && count < capacity)
            out[count] = child->Owner->Id;
        ++count;
    }
    return count;
}

ActorID XG_ActorGetParent(ScriptEngine* engine, ActorID id, uint32_t moduleId)
{
    SceneNodeHierarchy* node = HierarchyOf(engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr, id);
    return node && node->Parent ? node->Parent->Owner->Id : 0;
}

uint64_t XG_ActorGetTreeVersion(ScriptEngine* engine, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph ? sceneGraph->GetVersion() : 0;
}

bool XG_ActorSetParent(ScriptEngine* engine, ActorID child, ActorID parent, uint32_t moduleId)
{
    return XG_ActorSetParentEx(engine, child, parent, true, moduleId);
}

bool XG_ActorSetParentEx(ScriptEngine* engine, ActorID child, ActorID parent, bool keepWorld, uint32_t moduleId)
{
    TransformSystem* transforms = engine ? engine->GetSubsystem<TransformSystem>(moduleId) : nullptr;
    if (transforms)
        return transforms->SetParent(child, parent, keepWorld);
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    SceneNodeHierarchy* childNode = HierarchyOf(sceneGraph, child);
    if (!childNode)
        return false;
    if (parent == 0)
    {
        sceneGraph->SetParent(childNode->Owner, nullptr);
        return true;
    }
    SceneNodeHierarchy* parentNode = HierarchyOf(sceneGraph, parent);
    if (!parentNode)
        return false;
    for (SceneNodeHierarchy* walk = parentNode; walk; walk = walk->Parent)
    {
        if (walk == childNode)
            return false;
    }
    sceneGraph->SetParent(childNode->Owner, parentNode->Owner);
    return true;
}

void XG_SetActorName(xg::ScriptEngine* engine, xg::ActorID id, const char* newName, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    SceneNode* node = sceneGraph ? sceneGraph->GetNode(id) : nullptr;
    if (HierarchyNode* hNode = node ? node->Get<HierarchyNode>() : nullptr)
    {
        _SetActorName(hNode, newName);
        sceneGraph->MarkChanged();
    }
}

void XG_DestroyActor(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    SceneNode* node = sceneGraph ? sceneGraph->GetNode(id) : nullptr;   
    if (node)
        sceneGraph->DestroyNode(node);
}

void XG_ActorRegisterDestroyListener(xg::ScriptEngine* engine, uint32_t moduleId, XG_ActorDestroyedFn fn, void* user)
{
    if (ActorRegistry* actors = engine ? engine->GetSubsystem<ActorRegistry>(moduleId) : nullptr)
        actors->AddDestroyListener(moduleId, fn, user);
}

void XG_ActorUnregisterDestroyListener(xg::ScriptEngine* engine, uint32_t moduleId, XG_ActorDestroyedFn fn, void* user)
{
    if (ActorRegistry* actors = engine ? engine->GetSubsystem<ActorRegistry>(moduleId) : nullptr)
        actors->RemoveDestroyListener(moduleId, fn, user);
}

bool XG_ActorSetActive(xg::ScriptEngine* engine, xg::ActorID id, bool active, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph && sceneGraph->SetActive(id, active);
}

bool XG_ActorIsActiveSelf(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph && sceneGraph->IsActiveSelf(id);
}

bool XG_ActorIsActiveInHierarchy(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph && sceneGraph->IsActiveInHierarchy(id);
}

bool XG_ActorSetTraits(xg::ScriptEngine* engine, xg::ActorID id, uint32_t mask, uint32_t traits, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph && sceneGraph->SetTraits(id, static_cast<NodeTraits>(mask), static_cast<NodeTraits>(traits));
}

uint32_t XG_ActorGetTraits(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph ? static_cast<uint32_t>(sceneGraph->GetTraits(id)) : 0;
}

bool XG_ActorSetLayer(xg::ScriptEngine* engine, xg::ActorID id, uint32_t layer, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph && sceneGraph->SetLayer(id, layer);
}

uint32_t XG_ActorGetLayer(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    return sceneGraph ? sceneGraph->GetLayer(id) : 0;
}

void XG_ActorRegisterActiveListener(xg::ScriptEngine* engine, uint32_t moduleId, XG_ActorActiveFn fn, void* user)
{
    if (ActorRegistry* actors = engine ? engine->GetSubsystem<ActorRegistry>(moduleId) : nullptr)
        actors->AddActiveListener(moduleId, fn, user);
}

void XG_ActorUnregisterActiveListener(xg::ScriptEngine* engine, uint32_t moduleId, XG_ActorActiveFn fn, void* user)
{
    if (ActorRegistry* actors = engine ? engine->GetSubsystem<ActorRegistry>(moduleId) : nullptr)
        actors->RemoveActiveListener(moduleId, fn, user);
}

namespace
{
    TransformSystem* TransformsOf(ScriptEngine* engine, uint32_t moduleId)
    {
        return engine ? engine->GetSubsystem<TransformSystem>(moduleId) : nullptr;
    }
}

bool XG_TransformAdd(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t && t->Add(id);
}

bool XG_TransformRemove(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t && t->Remove(id);
}

bool XG_TransformHas(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t && t->Has(id);
}

bool XG_TransformGetLocal(xg::ScriptEngine* engine, xg::ActorID id, xg::TransformData* out, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t && t->GetLocal(id, out);
}

bool XG_TransformSetLocal(xg::ScriptEngine* engine, xg::ActorID id, const xg::TransformData* value, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t && t->SetLocal(id, value);
}

bool XG_TransformGetWorld(xg::ScriptEngine* engine, xg::ActorID id, xg::TransformData* out, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t && t->GetWorld(id, out);
}

bool XG_TransformSetWorld(xg::ScriptEngine* engine, xg::ActorID id, const xg::TransformData* value, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t && t->SetWorld(id, value);
}

bool XG_TransformGetWorldMatrix(xg::ScriptEngine* engine, xg::ActorID id, float* out16, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t && t->GetWorldMatrix(id, out16);
}

int XG_TransformGetLocals(xg::ScriptEngine* engine, const xg::ActorID* ids, int count, xg::TransformData* out, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t ? t->GetLocals(ids, count, out) : 0;
}

int XG_TransformSetLocals(xg::ScriptEngine* engine, const xg::ActorID* ids, int count, const xg::TransformData* values, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t ? t->SetLocals(ids, count, values) : 0;
}

int XG_TransformGetWorlds(xg::ScriptEngine* engine, const xg::ActorID* ids, int count, xg::TransformData* out, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t ? t->GetWorlds(ids, count, out) : 0;
}

int XG_TransformSetWorlds(xg::ScriptEngine* engine, const xg::ActorID* ids, int count, const xg::TransformData* values, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t ? t->SetWorlds(ids, count, values) : 0;
}

uint64_t XG_TransformGetVersion(xg::ScriptEngine* engine, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t ? t->GetCurrentVersion() : 0;
}

int XG_TransformCollectChanged(xg::ScriptEngine* engine, uint64_t since, xg::ActorID* out, int capacity, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t ? t->CollectChanged(since, out, capacity) : 0;
}

int XG_TransformGetActors(xg::ScriptEngine* engine, xg::ActorID* out, int capacity, uint32_t moduleId)
{
    TransformSystem* t = TransformsOf(engine, moduleId);
    return t ? t->CopyActors(out, capacity) : 0;
}

void XG_RegisterActorUpdate(xg::ScriptEngine* engine, uint32_t moduleId, void (*update)(float dt))
{
    if (ActorRegistry* actors = engine->GetSubsystem<ActorRegistry>(moduleId))
        actors->AddUpdateCallback(moduleId, update);
}

void XG_UnregisterActorUpdate(xg::ScriptEngine* engine, uint32_t moduleId)
{
    if (ActorRegistry* actors = engine->GetSubsystem<ActorRegistry>(moduleId))
        actors->RemoveUpdateCallback(moduleId);
}

void XG_RegisterActorFixedUpdate(xg::ScriptEngine* engine, uint32_t moduleId, void (*update)(float dt))
{
    if (ActorRegistry* actors = engine->GetSubsystem<ActorRegistry>(moduleId))
        actors->AddFixedUpdateCallback(moduleId, update);
}

void XG_UnregisterActorFixedUpdate(xg::ScriptEngine* engine, uint32_t moduleId)
{
    if (ActorRegistry* actors = engine->GetSubsystem<ActorRegistry>())
        actors->RemoveFixedUpdateCallback(moduleId);
}

void XG_SetFixedUpdate(xg::ScriptEngine* engine, int hz, int maxSteps)
{
    if (engine)
        engine->SetFixedUpdate(hz, maxSteps);
}

int XG_GetMaxFixedSteps(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->MaxFixedSteps > 0 ? config->MaxFixedSteps : 4;
}

float XG_GetFixedDeltaTime(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    const int hz = config && config->FixedUpdateHz > 0 ? config->FixedUpdateHz : 60;
    return 1.0f / static_cast<float>(hz);
}

namespace xg
{
    namespace
    {
        struct ComponentSource
        {
            ScriptEngine* Engine;
            uint32_t ModuleId;
            int RuntimeKind;
            XG_ActorComponentSourceFn Fn;
        };

        std::vector<ComponentSource> _componentSources;

        struct ComponentFactory
        {
            ScriptEngine* Engine;
            uint32_t ModuleId;
            int RuntimeKind;
            XG_ActorComponentFactoryFn Fn;
        };

        std::vector<ComponentFactory> _componentFactories;
    }
}

void XG_ActorRegisterComponentSource(xg::ScriptEngine* engine, uint32_t moduleId, int runtimeKind, XG_ActorComponentSourceFn source)
{
    XG_ActorUnregisterComponentSource(engine, moduleId);
    if (source)
        xg::_componentSources.push_back({ engine, moduleId, runtimeKind, source });
}

void XG_ActorUnregisterComponentSource(xg::ScriptEngine* engine, uint32_t moduleId)
{
    std::erase_if(xg::_componentSources, [&](const xg::ComponentSource& s) { return s.Engine == engine && s.ModuleId == moduleId; });
}

void XG_ActorRegisterComponentFactory(xg::ScriptEngine* engine, uint32_t moduleId, int runtimeKind, XG_ActorComponentFactoryFn factory)
{
    XG_ActorUnregisterComponentFactory(engine, moduleId);
    if (factory)
        xg::_componentFactories.push_back({ engine, moduleId, runtimeKind, factory });
}

void XG_ActorUnregisterComponentFactory(xg::ScriptEngine* engine, uint32_t moduleId)
{
    std::erase_if(xg::_componentFactories, [&](const xg::ComponentFactory& f) { return f.Engine == engine && f.ModuleId == moduleId; });
}

int XG_ActorAddComponent(xg::ScriptEngine* engine, xg::ActorID id, const char* typeKey, int runtimeKind)
{
    if (!typeKey || !typeKey[0])
        return -1;
    const std::vector<xg::ComponentFactory> factories = xg::_componentFactories;
    for (int adopt = 0; adopt <= 1; ++adopt)
    {
        for (const xg::ComponentFactory& factory : factories)
        {
            if (factory.Engine != engine || factory.RuntimeKind != runtimeKind)
                continue;
            const int result = factory.Fn(id, typeKey, adopt);
            if (result != 0)
                return result;
        }
    }
    return 0;
}

int XG_ActorGetComponentHandles(xg::ScriptEngine* engine, xg::ActorID id, int runtimeKind, intptr_t* out, int capacity)
{
    int total = 0;
    for (const xg::ComponentSource& source : xg::_componentSources)
    {
        if (source.Engine != engine || source.RuntimeKind != runtimeKind)
            continue;
        int room = out ? (std::max)(capacity - total, 0) : 0;
        total += source.Fn(id, room > 0 ? out + total : nullptr, room);
    }
    return total;
}

xg::ActorID XG_ActorCreateEx(xg::ScriptEngine* engine, const char* actorName, xg::ActorID parent, const xg::TransformData* local, bool active, uint32_t moduleId)
{
    SceneGraph* sceneGraph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
    if (!sceneGraph)
        return 0;
    HierarchyNode* node = CreateNode<HierarchyNode>(*sceneGraph);
    _SetActorName(node, actorName);
    const ActorID id = node->Id;
    if (!active)
        sceneGraph->SetActive(id, false);
    TransformSystem* transforms = TransformsOf(engine, moduleId);
    if (parent != 0)
    {
        if (transforms)
            transforms->SetParent(id, parent, false);
        else if (SceneNodeHierarchy* parentNode = HierarchyOf(sceneGraph, parent))
            sceneGraph->SetParent(node, parentNode->Owner);
    }
    if (local && transforms && transforms->Add(id))
        transforms->SetLocal(id, local);
    return id;
}
