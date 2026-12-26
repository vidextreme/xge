// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <memory>
#include <vector>
#include "ArchetypeBodies.h"

namespace xg
{
    // One archetype simulated on its own, away from every scene: its bodies in a private backend world, an optional floor
    // and a grab that pulls one Object. The physics system owns these and pushes its settings into the backend.
    class ArchetypeSimulation
    {
    public:
        // Takes the backend over; destroy frees it.
        ArchetypeSimulation(PhysicsBackend* backend, XG_DestroyPhysicsBackendFunc destroy);
        ~ArchetypeSimulation();
        ArchetypeSimulation(const ArchetypeSimulation&) = delete;
        ArchetypeSimulation& operator=(const ArchetypeSimulation&) = delete;

        // Plays another version of the archetype. Its bodies keep the poses and speeds they have, by Object.
        void SetObject(std::unique_ptr<ArchetypeResourceData> object, PhysicsShapeSource& source);
        // A floor with its top at height, on a layer every body lands on. False takes it away.
        void SetGround(bool on, float height, const uint32_t* collisionMatrix);
        // Tells source which materials and models are still in use.
        void Touch(PhysicsShapeSource& source) const;
        void Step(float dt, PhysicsShapeSource& source);

        bool GetNodeWorld(int32_t node, float* world) const;
        // Moves a node a script placed. False when its body isn't a script's to move.
        bool SetNode(int32_t node, const float* world, float dt);

        // Takes hold of the dynamic body a ray hits first: its node and the point, -1 for none.
        int32_t Grab(const float* origin, const float* ray, float* point);
        void MoveGrab(const float* target);
        void ReleaseGrab();

        // The actors that stand for the placed actor and its nodes (0 = none), so scripts reach their bodies.
        void SetActors(ActorID root, const ActorID* nodes, int32_t count);
        ActorID GetRoot() const { return _root; }
        bool Holds(ActorID actor) const;
        uint32_t GetDynamicBody(ActorID actor) const;

        PhysicsBackend* GetBackend() const { return _backend; }
        const ArchetypeBodies* GetBodies() const { return _bodies.get(); }
        ArchetypeBodies* GetBodies() { return _bodies.get(); }

    private:
        void ClearGround();

        PhysicsBackend* _backend = nullptr;
        XG_DestroyPhysicsBackendFunc _destroy = nullptr;
        std::unique_ptr<ArchetypeResourceData> _object;
        std::unique_ptr<ArchetypeBodies> _bodies;
        TransformData _actor = IdentityTransformData();
        std::vector<uint32_t> _ground;
        uint32_t _grabAnchor = 0;
        uint32_t _grabJoint = 0;
        float _grabTarget[3] = {};
        ActorID _root = 0;
        std::vector<ActorID> _actors;
        std::vector<PhysicsBackendContact> _drain;
    };
}
