// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The XG_Physics* C ABI for scripts, over the engine's PhysicsSystem. Without a physics backend every call is harmless:
// queries miss and body calls return false.
#include "pch.h"
#include "xgPhysics.h"
#include "xgScriptEngine.h"

namespace
{
    xg::PhysicsSystem* PhysicsOf(xg::ScriptEngine* engine, uint32_t moduleId)
    {
        return engine ? engine->GetSubsystem<xg::PhysicsSystem>(moduleId) : nullptr;
    }
}

XG_MODULE_EXPORT int32_t XG_PhysicsIsAvailable(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->IsAvailable() ? 1 : 0;
}

XG_MODULE_EXPORT const char* XG_PhysicsBackendName(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->GetBackendName() : "";
}

XG_MODULE_EXPORT void XG_PhysicsSetGravity(xg::ScriptEngine* engine, uint32_t moduleId, const float* xyz)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->SetGravity(xyz);
}

XG_MODULE_EXPORT void XG_PhysicsGetGravity(xg::ScriptEngine* engine, uint32_t moduleId, float* xyz)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->GetGravity(xyz);
}

XG_MODULE_EXPORT void XG_PhysicsGetGravityAt(xg::ScriptEngine* engine, uint32_t moduleId, const float* position, uint32_t layer, float* xyz)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->GetGravityAt(position, layer, xyz);
}

XG_MODULE_EXPORT int32_t XG_PhysicsGetCollision(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* model, const xg::ResourceGUID* item, xg::CollisionInfo* info)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->GetCollision(model, item, info) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_PhysicsSetLayerCollision(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t a, uint32_t b, int32_t collide)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->SetLayerCollision(a, b, collide != 0);
}

XG_MODULE_EXPORT int32_t XG_PhysicsGetLayerCollision(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t a, uint32_t b)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->GetLayerCollision(a, b) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsRayCast(xg::ScriptEngine* engine, uint32_t moduleId, const float* origin, const float* direction, float maxDistance,
    uint32_t layerMask, xg::PhysicsHit* hit)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->RayCast(origin, direction, maxDistance, layerMask, hit) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsRayCastAll(xg::ScriptEngine* engine, uint32_t moduleId, const float* origin, const float* direction, float maxDistance,
    uint32_t layerMask, xg::PhysicsHit* out, int32_t capacity)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->RayCastAll(origin, direction, maxDistance, layerMask, out, capacity) : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsOverlapSphere(xg::ScriptEngine* engine, uint32_t moduleId, const float* center, float radius, uint32_t layerMask,
    uint64_t* out, int32_t capacity)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->OverlapSphere(center, radius, layerMask, out, capacity) : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsAddForce(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, const float* force, uint32_t mode)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->AddForce(actor, force, static_cast<xg::PhysicsForceMode>(mode)) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsAddTorque(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, const float* torque, uint32_t mode)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->AddTorque(actor, torque, static_cast<xg::PhysicsForceMode>(mode)) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsSetLinearVelocity(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, const float* velocity)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->SetLinearVelocity(actor, velocity) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsGetLinearVelocity(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, float* velocity)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->GetLinearVelocity(actor, velocity) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsSetAngularVelocity(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, const float* velocity)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->SetAngularVelocity(actor, velocity) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsGetAngularVelocity(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, float* velocity)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->GetAngularVelocity(actor, velocity) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsTeleport(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->Teleport(actor) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_PhysicsReadContacts(xg::ScriptEngine* engine, uint32_t moduleId, xg::PhysicsContact* out, int32_t capacity)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->ReadContacts(out, capacity) : 0;
}

// The Object of the actor's archetype a hit's collider belongs to; "" for the actor's own colliders.
XG_MODULE_EXPORT const char* XG_PhysicsGetHitElement(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, uint32_t collider)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->GetHitElement(actor, static_cast<xg::PhysicsColliderKind>(collider)) : "";
}

// The Object a joint break event is about.
XG_MODULE_EXPORT const char* XG_PhysicsGetElementName(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, uint32_t element)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->GetElementName(actor, static_cast<int32_t>(element)) : "";
}

XG_MODULE_EXPORT int32_t XG_PhysicsGetArchetypeColliders(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, xg::ArchetypeColliderInfo* out, int32_t capacity)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->GetArchetypeColliders(actor, out, out ? capacity : 0) : 0;
}

XG_MODULE_EXPORT uint32_t XG_SimulationCreate(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->CreateSimulation() : 0;
}

XG_MODULE_EXPORT void XG_SimulationDestroy(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->DestroySimulation(simulation);
}

XG_MODULE_EXPORT int32_t XG_SimulationSetArchetype(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation, const void* data, uint64_t size)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->SetSimulationArchetype(simulation, data, size) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_SimulationSetGround(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation, int32_t on, float height)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->SetSimulationGround(simulation, on != 0, height);
}

XG_MODULE_EXPORT void XG_SimulationSetActors(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation, uint64_t root, const uint64_t* objects, int32_t count)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->SetSimulationActors(simulation, root, objects, count);
}

XG_MODULE_EXPORT int32_t XG_SimulationSetObject(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation, int32_t object, const float* world, float dt)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->SetSimulationObject(simulation, object, world, dt) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_SimulationStep(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation, float dt)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->StepSimulation(simulation, dt);
}

XG_MODULE_EXPORT int32_t XG_SimulationGetObject(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation, int32_t object, float* world)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->GetSimulationObject(simulation, object, world) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_SimulationGrab(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation, const float* origin, const float* ray, float* point)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics ? physics->GrabSimulation(simulation, origin, ray, point) : -1;
}

XG_MODULE_EXPORT void XG_SimulationMoveGrab(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t simulation, const float* target)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->MoveSimulationGrab(simulation, target);
}

XG_MODULE_EXPORT int32_t XG_PhysicsSetJointMotor(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, const char* element, uint32_t mode, float target)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    return physics && physics->SetJointMotor(actor, element, static_cast<xg::PhysicsMotorMode>(mode), target) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_PhysicsResetWorld(xg::ScriptEngine* engine, uint32_t moduleId)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->ResetWorld();
}

// Bodies, awake bodies, fixed steps run last frame and their time in milliseconds.
XG_MODULE_EXPORT void XG_PhysicsStats(xg::ScriptEngine* engine, uint32_t moduleId, int32_t* bodies, int32_t* active, int32_t* steps, float* stepMs)
{
    xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId);
    if (bodies)
        *bodies = physics ? physics->GetBodyCount() : 0;
    if (active)
        *active = physics ? physics->GetActiveBodyCount() : 0;
    if (steps)
        *steps = physics ? physics->GetLastStepCount() : 0;
    if (stepMs)
        *stepMs = physics ? physics->GetLastStepMs() : 0.0f;
}

XG_MODULE_EXPORT void XG_PhysicsApplySettings(xg::ScriptEngine* engine, uint32_t moduleId, const xg::PhysicsSettings* settings)
{
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->ApplySettings(settings);
}

XG_MODULE_EXPORT void XG_PhysicsGetSettings(xg::ScriptEngine* engine, uint32_t moduleId, xg::PhysicsSettings* settings)
{
    if (!settings)
        return;
    if (xg::PhysicsSystem* physics = PhysicsOf(engine, moduleId))
        physics->GetSettings(settings);
    else
        *settings = xg::DefaultPhysicsSettings();
}
