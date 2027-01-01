#pragma once
#include "xgSceneNode.h"
#include "xgTransforms.h"

XG_MODULE_EXPORT xg::ActorID XG_CreateActor(xg::ScriptEngine* engine, uint32_t moduleId);
XG_MODULE_EXPORT xg::ActorID XG_CreateActorWithName(xg::ScriptEngine* engine, const char* actorName, uint32_t moduleId);
// One call for spawning: a named actor under parent (0 = a root; local pose kept), with its own active flag and, when local
// isn't null, a transform with that local pose.
XG_MODULE_EXPORT xg::ActorID XG_ActorCreateEx(xg::ScriptEngine* engine, const char* actorName, xg::ActorID parent, const xg::TransformData* local, bool active, uint32_t moduleId);
XG_MODULE_EXPORT const char* XG_GetActorName(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
XG_MODULE_EXPORT void XG_SetActorName(xg::ScriptEngine* engine, xg::ActorID id, const char* newName, uint32_t moduleId);
XG_MODULE_EXPORT void XG_DestroyActor(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);

// Actor tree (root SceneGraph). The Get functions write up to capacity ids and return the total count.
XG_MODULE_EXPORT int XG_ActorGetRoots(xg::ScriptEngine* engine, xg::ActorID* out, int capacity, uint32_t moduleId);
XG_MODULE_EXPORT int XG_ActorGetChildren(xg::ScriptEngine* engine, xg::ActorID id, xg::ActorID* out, int capacity, uint32_t moduleId);
// Returns 0 when the actor has no parent or does not exist.
XG_MODULE_EXPORT xg::ActorID XG_ActorGetParent(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
// Changes with every actor added, destroyed, reparented, renamed or (de)activated.
XG_MODULE_EXPORT uint64_t XG_ActorGetTreeVersion(xg::ScriptEngine* engine, uint32_t moduleId);
// parent 0 makes the actor a root. Returns false for unknown ids or when parent is the actor or one of its descendants.
XG_MODULE_EXPORT bool XG_ActorSetParent(xg::ScriptEngine* engine, xg::ActorID child, xg::ActorID parent, uint32_t moduleId);
// keepWorld keeps the child's world pose when it has a transform (XG_ActorSetParent passes true).
XG_MODULE_EXPORT bool XG_ActorSetParentEx(xg::ScriptEngine* engine, xg::ActorID child, xg::ActorID parent, bool keepWorld, uint32_t moduleId);

// Destroy listeners run once per destroyed actor (children first) while its node still exists; removed with the module.
typedef void (*XG_ActorDestroyedFn)(void* user, xg::ActorID id);
XG_MODULE_EXPORT void XG_ActorRegisterDestroyListener(xg::ScriptEngine* engine, uint32_t moduleId, XG_ActorDestroyedFn fn, void* user);
XG_MODULE_EXPORT void XG_ActorUnregisterDestroyListener(xg::ScriptEngine* engine, uint32_t moduleId, XG_ActorDestroyedFn fn, void* user);
// Active actors: set an actor's own flag; active in hierarchy = it and every ancestor are active.
XG_MODULE_EXPORT bool XG_ActorSetActive(xg::ScriptEngine* engine, xg::ActorID id, bool active, uint32_t moduleId);
XG_MODULE_EXPORT bool XG_ActorIsActiveSelf(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
XG_MODULE_EXPORT bool XG_ActorIsActiveInHierarchy(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
// An actor's own traits (xg::NodeTraits): the bits of mask get the values in traits. The bits the engine keeps
// (Active's two and HasTransform) don't change. Returns false for unknown actors.
XG_MODULE_EXPORT bool XG_ActorSetTraits(xg::ScriptEngine* engine, xg::ActorID id, uint32_t mask, uint32_t traits, uint32_t moduleId);
XG_MODULE_EXPORT uint32_t XG_ActorGetTraits(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
// The one layer the actor is on, 0 to 31. Returns false for unknown actors and layers.
XG_MODULE_EXPORT bool XG_ActorSetLayer(xg::ScriptEngine* engine, xg::ActorID id, uint32_t layer, uint32_t moduleId);
XG_MODULE_EXPORT uint32_t XG_ActorGetLayer(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
typedef void (*XG_ActorActiveFn)(void* user, xg::ActorID id, bool active);
XG_MODULE_EXPORT void XG_ActorRegisterActiveListener(xg::ScriptEngine* engine, uint32_t moduleId, XG_ActorActiveFn fn, void* user);
XG_MODULE_EXPORT void XG_ActorUnregisterActiveListener(xg::ScriptEngine* engine, uint32_t moduleId, XG_ActorActiveFn fn, void* user);

// Transforms (xg::TransformSystem). Calls return false / 0 for actors without a transform.
XG_MODULE_EXPORT bool XG_TransformAdd(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
XG_MODULE_EXPORT bool XG_TransformRemove(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
XG_MODULE_EXPORT bool XG_TransformHas(xg::ScriptEngine* engine, xg::ActorID id, uint32_t moduleId);
XG_MODULE_EXPORT bool XG_TransformGetLocal(xg::ScriptEngine* engine, xg::ActorID id, xg::TransformData* out, uint32_t moduleId);
XG_MODULE_EXPORT bool XG_TransformSetLocal(xg::ScriptEngine* engine, xg::ActorID id, const xg::TransformData* value, uint32_t moduleId);
XG_MODULE_EXPORT bool XG_TransformGetWorld(xg::ScriptEngine* engine, xg::ActorID id, xg::TransformData* out, uint32_t moduleId);
XG_MODULE_EXPORT bool XG_TransformSetWorld(xg::ScriptEngine* engine, xg::ActorID id, const xg::TransformData* value, uint32_t moduleId);
// Row-major, row vectors (v * M).
XG_MODULE_EXPORT bool XG_TransformGetWorldMatrix(xg::ScriptEngine* engine, xg::ActorID id, float* out16, uint32_t moduleId);
XG_MODULE_EXPORT int XG_TransformGetLocals(xg::ScriptEngine* engine, const xg::ActorID* ids, int count, xg::TransformData* out, uint32_t moduleId);
XG_MODULE_EXPORT int XG_TransformSetLocals(xg::ScriptEngine* engine, const xg::ActorID* ids, int count, const xg::TransformData* values, uint32_t moduleId);
XG_MODULE_EXPORT int XG_TransformGetWorlds(xg::ScriptEngine* engine, const xg::ActorID* ids, int count, xg::TransformData* out, uint32_t moduleId);
XG_MODULE_EXPORT int XG_TransformSetWorlds(xg::ScriptEngine* engine, const xg::ActorID* ids, int count, const xg::TransformData* values, uint32_t moduleId);
XG_MODULE_EXPORT uint64_t XG_TransformGetVersion(xg::ScriptEngine* engine, uint32_t moduleId);
// Writes up to capacity actors whose transform changed after since and returns the total count.
XG_MODULE_EXPORT int XG_TransformCollectChanged(xg::ScriptEngine* engine, uint64_t since, xg::ActorID* out, int capacity, uint32_t moduleId);
// Writes up to capacity actors that have a transform and returns the total count.
XG_MODULE_EXPORT int XG_TransformGetActors(xg::ScriptEngine* engine, xg::ActorID* out, int capacity, uint32_t moduleId);

XG_MODULE_EXPORT void XG_RegisterActorUpdate(xg::ScriptEngine* engine, uint32_t moduleId, void (*update)(float dt));
XG_MODULE_EXPORT void XG_UnregisterActorUpdate(xg::ScriptEngine* engine, uint32_t moduleId);
// Runs once per fixed step (EngineConfig.FixedUpdateHz) with the fixed delta time, while the module's actors update.
XG_MODULE_EXPORT void XG_RegisterActorFixedUpdate(xg::ScriptEngine* engine, uint32_t moduleId, void (*update)(float dt));
XG_MODULE_EXPORT void XG_UnregisterActorFixedUpdate(xg::ScriptEngine* engine, uint32_t moduleId);
// 1 / EngineConfig.FixedUpdateHz (1/60 when unset).
XG_MODULE_EXPORT float XG_GetFixedDeltaTime(xg::ScriptEngine* engine);
// Changes the fixed update rate and the most fixed steps per frame; values <= 0 keep the current one.
XG_MODULE_EXPORT void XG_SetFixedUpdate(xg::ScriptEngine* engine, int hz, int maxSteps);
XG_MODULE_EXPORT int XG_GetMaxFixedSteps(xg::ScriptEngine* engine);

// Component sources: each managed module registers a callback that writes GCHandle values (as intptr_t) for an actor's
// components. runtimeKind tells which runtime owns the handles (1 = CoreCLR, which all its modules share; each
// NativeAOT module has its own and uses its own number); handles are only valid
// inside that runtime and stay valid until the source's next call.
typedef int (*XG_ActorComponentSourceFn)(xg::ActorID id, intptr_t* out, int capacity);
XG_MODULE_EXPORT void XG_ActorRegisterComponentSource(xg::ScriptEngine* engine, uint32_t moduleId, int runtimeKind, XG_ActorComponentSourceFn source);
XG_MODULE_EXPORT void XG_ActorUnregisterComponentSource(xg::ScriptEngine* engine, uint32_t moduleId);
// Writes up to capacity handles from every source of runtimeKind and returns the total count.
XG_MODULE_EXPORT int XG_ActorGetComponentHandles(xg::ScriptEngine* engine, xg::ActorID id, int runtimeKind, intptr_t* out, int capacity);

// Component factories: each managed module registers a callback that adds a component, given its type key
// ("Full.Name, AssemblyName"), to an actor. adopt = 0 asks only modules that already have the actor; adopt = 1 lets a
// module whose own assembly defines the type take the actor id. Returns 1 when added, 0 when not handled, -1 on error.
typedef int (*XG_ActorComponentFactoryFn)(xg::ActorID id, const char* typeKey, int adopt);
XG_MODULE_EXPORT void XG_ActorRegisterComponentFactory(xg::ScriptEngine* engine, uint32_t moduleId, int runtimeKind, XG_ActorComponentFactoryFn factory);
XG_MODULE_EXPORT void XG_ActorUnregisterComponentFactory(xg::ScriptEngine* engine, uint32_t moduleId);
// Adds a component of typeKey to the actor through the factories of runtimeKind: first a module that has the actor,
// then a module that defines the type. Returns 1 when added, 0 when no module handled it, -1 on error.
XG_MODULE_EXPORT int XG_ActorAddComponent(xg::ScriptEngine* engine, xg::ActorID id, const char* typeKey, int runtimeKind);
