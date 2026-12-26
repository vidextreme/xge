// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include <string>
#include <vector>
#include "xgArchetypeDriver.h"
#include "xgTransforms.h"
#include "xgResources.h"
#include "xgPhysics.h"

namespace xg
{
    enum class ArchetypeNodeKind : uint32_t
    {
        Mesh = 0,
        Proxy = 1,
    };

    enum class ArchetypeNodeExpose : uint32_t
    {
        None = 0,
        Actor = 1,
        Proxy = 2,
    };

    struct ArchetypeNode
    {
        ResourceGUID Id = {};
        int32_t Parent = -1;
        ArchetypeNodeKind Kind = ArchetypeNodeKind::Mesh;
        ArchetypeNodeExpose Expose = ArchetypeNodeExpose::None;
        uint32_t NameHash = 0;
        std::string Name;
        // Local-to-root matrix of the node (row-major for row vectors), baked at build time.
        float Baked[16] = {};
        // Nearest ancestor exposed as an actor (-1 = the driver's actor) and the node's pose relative to it.
        int32_t ActorParent = -1;
        TransformData ActorPose = {};
        // Authored components of an actor node (a JSON array, empty for none).
        std::string Components;
    };

    // One drawn submesh: the node it hangs on, the model, its submesh item (zero = every part) and its material.
    struct ArchetypePart
    {
        int32_t Node = 0;
        ResourceGUID Model = {};
        ResourceGUID Submesh = {};
        ResourceGUID Material = {};
    };

    // A physics body: the pose of Node is its origin. MovesActor = the placed actor follows it.
    struct ArchetypeBody
    {
        PhysicsMotionType Motion = PhysicsMotionType::Static;
        uint32_t Layer = 0;
        int32_t Node = 0;
        bool MovesActor = false;
    };

    // A collider of Node, placed at Center and turned by Rotation (Euler degrees, local to the node). Mass is the whole
    // node's (0 = from the density).
    struct ArchetypeCollider
    {
        int32_t Body = 0;
        int32_t Node = 0;
        PhysicsShapeType Shape = PhysicsShapeType::Box;
        bool Trigger = false;
        float Size[3] = {};
        float Radius = 0.0f;
        float Height = 0.0f;
        float Center[3] = {};
        float Rotation[3] = {};
        float Mass = 0.0f;
        ResourceGUID Mesh = {};
        ResourceGUID MeshItem = {};
        ResourceGUID Material = {};
    };

    // The Jointer of Node as a joint from BodyA (-1 = where the actor is placed) to BodyB. The settings are those of
    // PhysicsJointDesc, with the anchor and the axes in the node's space.
    struct ArchetypeJoint
    {
        PhysicsJointType Type = PhysicsJointType::Fixed;
        int32_t BodyA = -1;
        int32_t BodyB = 0;
        int32_t Node = 0;
        bool Limits = false;
        bool CollideWithParent = false;
        bool Spring = false;
        uint32_t Axis = 0;
        PhysicsMotorMode Motor = PhysicsMotorMode::Off;
        float Anchor[3] = {};
        float Min = 0.0f;
        float Max = 0.0f;
        float Target = 0.0f;
        float MaxForce = 0.0f;
        float Friction = 0.0f;
        float BreakForce = 0.0f;
        float Frequency = 0.0f;
        float Damping = 0.0f;
        float Swing = 0.0f;
        PhysicsAxisMode Modes[6] = {};
        float AxisMin[6] = {};
        float AxisMax[6] = {};
    };

    struct ArchetypePhysics
    {
        std::vector<ArchetypeBody> Bodies;
        std::vector<ArchetypeCollider> Colliders;
        std::vector<ArchetypeJoint> Joints;
        // Per node, the body it moves with (-1 = the actor). Empty without bodies.
        std::vector<int32_t> Follows;
    };

    // The data of a Ready "archetype" resource (ResourceSystem::GetData), loaded from <guid>.xdo by the asset GUID alone.
    struct ArchetypeResourceData
    {
        std::vector<ArchetypeNode> Nodes;
        std::vector<ArchetypePart> Parts;
        ArchetypePhysics Physics;
    };

    // Reads a built .xdo from memory. False when it isn't valid.
    bool ReadArchetype(const void* data, uint64_t size, ArchetypeResourceData& object);

    // Registers the "archetype" resource type (Async): a job worker reads <guid>.xdo (nodes parents first, parts, names).
    ResourceTypeID RegisterArchetypeResources(ResourceSystem& resources, uint32_t moduleId);

    // FNV-1a over the UTF-8 bytes, as the .xdo stores node names.
    uint32_t HashObjectName(const char* name);
}
