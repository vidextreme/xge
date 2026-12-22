// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgPhysics.h"

namespace xg
{
    class SceneGraph;
    class ComponentDataRegistry;

    // What reaches the listener over each ray, and their average. Energy is the share of sound energy per band (low,
    // mid, high) that gets through; 1 = clear.
    struct AcousticTrace
    {
        static constexpr int MaxRays = 5;

        float Energy[3] = { 1.0f, 1.0f, 1.0f };
        int32_t RayCount = 0;
        // Colliders on the straight line.
        int32_t Walls = 0;
        float Listener[3] = {};
        float RayEnds[MaxRays][3] = {};
        float RayEnergy[MaxRays][3] = {};
    };

    struct AcousticQuery
    {
        const float* Listener;
        ActorID ListenerActor;
        const float* Source;
        ActorID SourceActor;
        // 0 = one ray to its centre; else rays to its rim as well.
        float SourceRadius;
        // Off = a wall stops everything.
        bool Transmission;
        uint32_t LayerMask;
    };

    // Casts rays from the listener to a source and multiplies the transmission of every collider on the way. The bodies
    // that the listener and the source belong to don't count.
    class AcousticSolver
    {
    public:
        static constexpr float OpenHz = 20000.0f;

        void SetPhysics(PhysicsSystem* physics, ComponentDataRegistry* data) { _physics = physics; _data = data; }
        bool IsAvailable() const { return _physics && _physics->IsAvailable(); }

        // Rays that Trace casts for a source, for the budget.
        static int32_t CostOf(float sourceRadius) { return sourceRadius > 0.0f ? 1 + 2 * (AcousticTrace::MaxRays - 1) : 1; }
        void Trace(SceneGraph* graph, const AcousticQuery& query, AcousticTrace& out);

        // The gain and low-pass cutoff (OpenHz = open) of what is left of the energy: the low band sets the gain and the
        // drop from low to high the cutoff.
        static void ToFilter(const float* energy, float& gain, float& cutoffHz);

    private:
        // The top actor of the body that actor is part of: its nearest RigidBody ancestor, else itself.
        ActorID BodyRoot(SceneGraph* graph, ActorID actor) const;
        int32_t Cast(SceneGraph* graph, const float* from, const float* to, const AcousticQuery& query, const ActorID* roots, float* energy);

        PhysicsSystem* _physics = nullptr;
        ComponentDataRegistry* _data = nullptr;
    };
}
