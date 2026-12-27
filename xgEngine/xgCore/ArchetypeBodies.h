// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include <vector>
#include "ArchetypeResources.h"
#include "xgMat4x4.h"
#include "xgPhysicsBackend.h"

namespace xg
{
    // What a collider's physics material gives it (low, mid, high transmission).
    struct PhysicsSurface
    {
        float Friction = 0.0f;
        float Restitution = 0.0f;
        float Density = 0.0f;
        PhysicsCombineMode FrictionCombine = PhysicsCombineMode::Average;
        PhysicsCombineMode RestitutionCombine = PhysicsCombineMode::Average;
        float Transmission[3] = {};
    };

    // Where an archetype's colliders find their physics materials and cooked models. Collision is null until it's loaded.
    class PhysicsShapeSource
    {
    public:
        virtual PhysicsSurface SurfaceOf(const ResourceGUID& material) = 0;
        virtual const CollisionInfo* CollisionOf(const ResourceGUID& model, const ResourceGUID& item) = 0;

    protected:
        ~PhysicsShapeSource() = default;
    };

    // The same to the simulation (the transmission only matters to sound).
    bool SameSurface(const PhysicsSurface& a, const PhysicsSurface& b);

    // The backend shape of a collider, scaled and placed relative to what holds it. False without a shape.
    bool FillPrimitiveShape(const ColliderShapeData& collider, const PhysicsSurface& surface, const float* scale, PhysicsShapeDesc& shape);
    bool FillMeshShape(const ColliderMeshData& collider, const PhysicsSurface& surface, const CollisionInfo* collision, bool dynamic, const float* scale,
        PhysicsShapeDesc& shape);

    // The bodies and joints of one placed archetype. Its actor is posed with Place (every body, for editing) or Follow
    // (before a step: static and kinematic bodies go to it, dynamic ones keep simulating); Read takes the simulated
    // poses after a step. Nodes that move on their own (part of a dynamic body the actor doesn't follow) then have a
    // world matrix of their own.
    class ArchetypeBodies
    {
    public:
        ArchetypeBodies(PhysicsBackend* backend, uint64_t userData);
        ~ArchetypeBodies();
        ArchetypeBodies(const ArchetypeBodies&) = delete;
        ArchetypeBodies& operator=(const ArchetypeBodies&) = delete;

        // Makes the bodies when they aren't made yet, or again when the archetype, the actor's scale, a material or a
        // cooked model changed (their simulated poses are kept). True when it made them.
        bool Update(const ArchetypeResourceData& object, const TransformData& actor, PhysicsShapeSource& source);
        void Clear();

        // The simulated poses and speeds of another version of the same archetype's bodies, by the Object each stands for.
        void TakeOver(const ArchetypeBodies& from);

        // Every body to its authored pose at the actor.
        void Place(const TransformData& actor);
        // Moves everything along with the actor, simulated poses and all.
        void MoveWith(const TransformData& actor);
        void Follow(const TransformData& actor, float dt);
        // A node a script may move: the one a kinematic body stands for, while simulating.
        bool IsScripted(int32_t node) const;
        // Moves the kinematic body of such a node, by the node's world matrix (at once when dt is 0). False when it's there
        // already.
        bool SetNodePose(int32_t node, const float* world, float dt);
        // True once Follow has run, until Place or Clear.
        bool IsSimulated() const { return _simulated; }
        // Returns whether the actor moved (its new pose in actor), and whether any node did.
        bool Read(TransformData& actor, bool& nodesMoved);

        // Places the nodes of dynamic bodies between the last two steps, for drawing. False when none of them moved.
        bool SmoothNodes(float alpha);

        // The world matrix of a node that moves on its own; null for one that follows the actor.
        const Mat4x4* GetNodeWorld(int32_t node) const;

        // The dynamic body the actor follows, else 0.
        uint32_t GetActorBody() const;
        // The dynamic body a node is part of or moves with, else 0.
        uint32_t GetNodeBody(int32_t node) const;
        // The node of a collider index reported by a ray hit (after ShapeBase), -1 for a bad one.
        int32_t GetColliderNode(uint32_t index) const;
        const PhysicsSurface* GetColliderSurface(uint32_t index) const;
        // The Object whose Jointer a joint is, -1 when it isn't one of these.
        int32_t GetJointNode(uint32_t joint) const;
        bool SetMotor(int32_t node, PhysicsMotorMode mode, float target);

        // Calls visit(body id, layer) for every dynamic body.
        template<typename Visit>
        void ForEachDynamic(Visit&& visit) const
        {
            for (const BodyState& body : _bodies)
                if (body.Id != 0 && body.Motion == PhysicsMotionType::Dynamic)
                    visit(body.Id, body.Layer);
        }
        // Calls visit(body id) for every solid and trigger body.
        template<typename Visit>
        void ForEachBody(Visit&& visit) const
        {
            for (const BodyState& body : _bodies)
            {
                if (body.Id != 0)
                    visit(body.Id);
                if (body.Trigger != 0)
                    visit(body.Trigger);
            }
        }

        const ArchetypeResourceData* GetObject() const { return _object; }
        // Places every node from the bodies' poses.
        void UpdateNodes();

    private:
        struct BodyState
        {
            // The solid body, or the trigger one when every collider is a trigger.
            uint32_t Id = 0;
            // The trigger body that follows Id.
            uint32_t Trigger = 0;
            PhysicsMotionType Motion = PhysicsMotionType::Static;
            uint32_t Layer = 0;
            bool MovesActor = false;
            // Kinematic, and placed by a script from now on.
            bool Scripted = false;
            // Its pose relative to the actor's position and rotation, as authored.
            Mat4x4 Frame = Mat4x4::Identity();
            Mat4x4 World = Mat4x4::Identity();
            // Where it was the step before, while it moves.
            Mat4x4 Last = Mat4x4::Identity();
            bool Moving = false;
        };

        struct JointState
        {
            uint32_t Id = 0;
            int32_t Node = -1;
        };

        void Build(const TransformData& actor);
        void BuildJoints(const Mat4x4& rigid);
        void SetWorld(BodyState& body, const Mat4x4& world, float dt, bool move);
        int32_t FollowsOf(int32_t node) const;

        PhysicsBackend* _backend = nullptr;
        uint64_t _userData = 0;
        const ArchetypeResourceData* _object = nullptr;
        float _scale[3] = { 1.0f, 1.0f, 1.0f };
        TransformData _actor = {};
        std::vector<PhysicsSurface> _surfaces;
        std::vector<const CollisionInfo*> _collisions;
        std::vector<BodyState> _bodies;
        std::vector<JointState> _joints;
        uint32_t _anchor = 0;
        // Per node: its matrix relative to the body it moves with.
        std::vector<Mat4x4> _offsets;
        std::vector<Mat4x4> _nodes;
        std::vector<uint32_t> _shapes;
        bool _simulated = false;
    };
}
