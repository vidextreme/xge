// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include <vector>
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
        // The portal it is heard through best (0 = none), where the line to the source passes it, and what gets through.
        ActorID Portal = 0;
        float PortalPoint[3] = {};
        float PortalEnergy[3] = {};
    };

    // An opening: a rectangle around Center, half its size along the unit vectors Right and Up.
    struct AcousticPortal
    {
        ActorID Actor;
        float Center[3];
        float Right[3];
        float Up[3];
        float HalfSize[2];
        float Strength;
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
        // For picking a portal: how loud the source is over a longer way.
        float MinDistance;
        float MaxDistance;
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
        // Returns the rays it cast: a source behind a wall also asks the best portals.
        int32_t Trace(SceneGraph* graph, const AcousticQuery& query, const std::vector<AcousticPortal>& portals, AcousticTrace& out);

        // The gain and low-pass cutoff (OpenHz = open) of what is left of the energy: the low band sets the gain and the
        // drop from low to high the cutoff.
        static void ToFilter(const float* energy, float& gain, float& cutoffHz);

    private:
        // The top actor of the body that actor is part of: its nearest RigidBody ancestor, else itself.
        ActorID BodyRoot(SceneGraph* graph, ActorID actor) const;
        int32_t Cast(SceneGraph* graph, const float* from, const float* to, const AcousticQuery& query, const ActorID* roots, float* energy);
        // Listener to source by way of a point in an opening; a collider on both legs counts once.
        void CastThrough(SceneGraph* graph, const float* point, const AcousticQuery& query, const ActorID* roots, float* energy);
        int32_t TracePortals(SceneGraph* graph, const AcousticQuery& query, const ActorID* roots, const std::vector<AcousticPortal>& portals, AcousticTrace& out);

        PhysicsSystem* _physics = nullptr;
        ComponentDataRegistry* _data = nullptr;
    };
}
