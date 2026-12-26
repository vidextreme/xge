// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "ArchetypeSimulation.h"
#include <algorithm>
#include <cstring>

namespace xg
{
    namespace
    {
        constexpr uint64_t ObjectUser = 1;
        constexpr uint64_t GroundUser = 2;
        constexpr float GroundHalfSize = 200.0f;
        constexpr float GroundHalfHeight = 1.0f;
        constexpr float GroundFriction = 0.5f;
        constexpr float GrabFrequency = 4.0f;
        constexpr float GrabDamping = 0.8f;
        constexpr float Upright[4] = { 0.0f, 0.0f, 0.0f, 1.0f };

        bool Meets(const uint32_t* matrix, uint32_t a, uint32_t b)
        {
            return (matrix[a] & (1u << b)) != 0;
        }
    }

    ArchetypeSimulation::ArchetypeSimulation(PhysicsBackend* backend, XG_DestroyPhysicsBackendFunc destroy)
        : _backend(backend)
        , _destroy(destroy)
    {}

    ArchetypeSimulation::~ArchetypeSimulation()
    {
        ReleaseGrab();
        ClearGround();
        _bodies.reset();
        if (_backend && _destroy)
            _destroy(_backend);
    }

    void ArchetypeSimulation::SetObject(std::unique_ptr<ArchetypeResourceData> object, PhysicsShapeSource& source)
    {
        ReleaseGrab();
        auto bodies = std::make_unique<ArchetypeBodies>(_backend, ObjectUser);
        bodies->Update(*object, _actor, source);
        if (_bodies)
            bodies->TakeOver(*_bodies);
        _bodies = std::move(bodies);
        _object = std::move(object);
        _bodies->Follow(_actor, 0.0f);
        _bodies->UpdateNodes();
    }

    void ArchetypeSimulation::ClearGround()
    {
        for (const uint32_t body : _ground)
            _backend->DestroyBody(body);
        _ground.clear();
    }

    void ArchetypeSimulation::SetGround(bool on, float height, const uint32_t* collisionMatrix)
    {
        ClearGround();
        if (!on || !_object || !collisionMatrix)
            return;
        std::vector<uint32_t> layers;
        for (const ArchetypeBody& body : _object->Physics.Bodies)
        {
            const uint32_t layer = body.Layer % PhysicsLayerCount;
            if (body.Motion != PhysicsMotionType::Dynamic
                || std::any_of(layers.begin(), layers.end(), [&](uint32_t ground) { return Meets(collisionMatrix, layer, ground); }))
                continue;
            for (uint32_t ground = 0; ground < PhysicsLayerCount; ++ground)
            {
                if (!Meets(collisionMatrix, layer, ground))
                    continue;
                layers.push_back(ground);
                break;
            }
        }
        for (const uint32_t layer : layers)
        {
            PhysicsBodyDesc desc = {};
            desc.Size = sizeof(PhysicsBodyDesc);
            desc.MotionType = PhysicsMotionType::Static;
            desc.Shape = PhysicsShapeType::Box;
            desc.Layer = layer;
            desc.HalfExtents[0] = desc.HalfExtents[2] = GroundHalfSize;
            desc.HalfExtents[1] = GroundHalfHeight;
            desc.Position[1] = height - GroundHalfHeight;
            std::memcpy(desc.Rotation, Upright, sizeof(desc.Rotation));
            desc.Friction = GroundFriction;
            desc.GravityFactor = 1.0f;
            desc.UserData = GroundUser;
            if (const uint32_t body = _backend->CreateBody(&desc))
                _ground.push_back(body);
        }
    }

    void ArchetypeSimulation::Touch(PhysicsShapeSource& source) const
    {
        if (!_object)
            return;
        for (const ArchetypeCollider& collider : _object->Physics.Colliders)
        {
            source.SurfaceOf(collider.Material);
            if (collider.Shape == PhysicsShapeType::ConvexHull || collider.Shape == PhysicsShapeType::Mesh)
                source.CollisionOf(collider.Mesh, collider.MeshItem);
        }
    }

    void ArchetypeSimulation::Step(float dt, PhysicsShapeSource& source)
    {
        if (!_bodies || dt <= 0.0f)
            return;
        if (_grabJoint == 0)
            _bodies->Update(*_object, _actor, source);
        else
            _backend->MoveKinematic(_grabAnchor, _grabTarget, Upright, dt);
        _bodies->Follow(_actor, dt);
        _backend->Step(dt);

        bool nodesMoved = false;
        _bodies->Read(_actor, nodesMoved);
        _drain.resize(256);
        while (_backend->DrainContacts(_drain.data(), static_cast<int32_t>(_drain.size())) == static_cast<int32_t>(_drain.size()))
        {
        }
        uint32_t broken[32];
        while (_backend->DrainBrokenJoints(broken, 32) == 32)
        {
        }
    }

    bool ArchetypeSimulation::GetNodeWorld(int32_t node, float* world) const
    {
        if (!_object || !world || node < 0 || static_cast<size_t>(node) >= _object->Nodes.size())
            return false;
        const Mat4x4* live = _bodies ? _bodies->GetNodeWorld(node) : nullptr;
        Mat4x4 placed;
        if (!live)
        {
            std::memcpy(&placed, _object->Nodes[static_cast<size_t>(node)].Baked, sizeof(placed));
            placed = placed * Mat4x4::Scaling(_actor.Scale[0], _actor.Scale[1], _actor.Scale[2])
                * Mat4x4::RotationQuaternion(Quat(_actor.Rotation[0], _actor.Rotation[1], _actor.Rotation[2], _actor.Rotation[3]))
                * Mat4x4::Translation(_actor.Position[0], _actor.Position[1], _actor.Position[2]);
            live = &placed;
        }
        std::memcpy(world, live, sizeof(float) * 16);
        return true;
    }

    bool ArchetypeSimulation::SetNode(int32_t node, const float* world, float dt)
    {
        if (!_bodies || !world || !_bodies->IsScripted(node))
            return false;
        _bodies->SetNodePose(node, world, dt);
        return true;
    }

    int32_t ArchetypeSimulation::Grab(const float* origin, const float* ray, float* point)
    {
        ReleaseGrab();
        PhysicsBackendHit hit = {};
        if (!_bodies || !origin || !ray || !_backend->RayCast(origin, ray, ~0u, &hit) || hit.UserData != ObjectUser)
            return -1;
        const int32_t node = _bodies->GetColliderNode(hit.ShapeIndex - static_cast<uint32_t>(PhysicsColliderKind::Element));
        const uint32_t body = _bodies->GetNodeBody(node);
        if (body == 0)
            return -1;
        std::memcpy(_grabTarget, hit.Point, sizeof(_grabTarget));
        _grabAnchor = _backend->CreateAnchor(hit.Point, Upright);
        PhysicsJointDesc desc = {};
        desc.Size = sizeof(PhysicsJointDesc);
        desc.Type = PhysicsJointType::Distance;
        desc.BodyA = _grabAnchor;
        desc.BodyB = body;
        std::memcpy(desc.Anchor, hit.Point, sizeof(desc.Anchor));
        std::memcpy(desc.AnchorA, hit.Point, sizeof(desc.AnchorA));
        desc.Axes[0] = desc.Axes[4] = desc.Axes[8] = 1.0f;
        desc.Frequency = GrabFrequency;
        desc.Damping = GrabDamping;
        _grabJoint = _backend->CreateJoint(&desc);
        if (point)
            std::memcpy(point, hit.Point, sizeof(hit.Point));
        return node;
    }

    void ArchetypeSimulation::MoveGrab(const float* target)
    {
        if (_grabJoint != 0 && target)
            std::memcpy(_grabTarget, target, sizeof(_grabTarget));
    }

    void ArchetypeSimulation::ReleaseGrab()
    {
        if (_grabJoint != 0)
            _backend->DestroyJoint(_grabJoint);
        if (_grabAnchor != 0)
            _backend->DestroyBody(_grabAnchor);
        _grabJoint = 0;
        _grabAnchor = 0;
    }

    void ArchetypeSimulation::SetActors(ActorID root, const ActorID* nodes, int32_t count)
    {
        _root = root;
        _actors.clear();
        if (nodes && count > 0)
            _actors.assign(nodes, nodes + count);
    }

    bool ArchetypeSimulation::Holds(ActorID actor) const
    {
        return actor != 0 && (actor == _root || std::find(_actors.begin(), _actors.end(), actor) != _actors.end());
    }

    uint32_t ArchetypeSimulation::GetDynamicBody(ActorID actor) const
    {
        if (!_bodies || actor == 0)
            return 0;
        if (actor == _root)
            return _bodies->GetActorBody();
        const auto found = std::find(_actors.begin(), _actors.end(), actor);
        return found == _actors.end() ? 0 : _bodies->GetNodeBody(static_cast<int32_t>(found - _actors.begin()));
    }
}
