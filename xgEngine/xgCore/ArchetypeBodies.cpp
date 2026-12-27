// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "ArchetypeBodies.h"
#include <cmath>
#include <cstring>
#include "xgQuat.h"
#include "xgVec3.h"

namespace xg
{
    namespace
    {
        constexpr float DegreesToRadians = 0.01745329252f;
        constexpr float MinExtent = 0.001f;
        constexpr float ScaleEpsilon = 1e-4f;
        constexpr float PoseEpsilon = 1e-4f;
        constexpr float DefaultAngularDamping = 0.05f;
        constexpr float Pi = 3.14159265359f;

        float Positive(float value, float fallback)
        {
            return value > 0.0f ? value : fallback;
        }

        Mat4x4 ToMatrix(const float* m)
        {
            Mat4x4 result;
            std::memcpy(&result, m, sizeof(float) * 16);
            return result;
        }

        Mat4x4 RigidMatrix(const float* position, const float* rotation)
        {
            return Mat4x4::RotationQuaternion(Quat(rotation[0], rotation[1], rotation[2], rotation[3]))
                * Mat4x4::Translation(position[0], position[1], position[2]);
        }

        struct Pose
        {
            float Position[3];
            float Rotation[4];
            float Scale[3];
        };

        Pose PoseOf(const Mat4x4& m)
        {
            Vec3 scale;
            Quat rotation;
            Vec3 position;
            m.Decompose(scale, rotation, position);
            return { { position.x, position.y, position.z }, { rotation.x, rotation.y, rotation.z, rotation.w }, { scale.x, scale.y, scale.z } };
        }

        Mat4x4 RigidPart(const Mat4x4& m)
        {
            const Pose pose = PoseOf(m);
            return RigidMatrix(pose.Position, pose.Rotation);
        }

        bool Same(const Mat4x4& a, const Mat4x4& b)
        {
            const auto* x = reinterpret_cast<const float*>(&a);
            const auto* y = reinterpret_cast<const float*>(&b);
            for (int i = 0; i < 16; ++i)
                if (std::fabs(x[i] - y[i]) > PoseEpsilon)
                    return false;
            return true;
        }

        void EulerToQuat(const float* degrees, float* q)
        {
            const float hp = degrees[0] * DegreesToRadians * 0.5f;
            const float hy = degrees[1] * DegreesToRadians * 0.5f;
            const float hr = degrees[2] * DegreesToRadians * 0.5f;
            const float cp = std::cos(hp), sp = std::sin(hp);
            const float cy = std::cos(hy), sy = std::sin(hy);
            const float cr = std::cos(hr), sr = std::sin(hr);
            q[0] = cr * sp * cy + sr * cp * sy;
            q[1] = cr * cp * sy - sr * sp * cy;
            q[2] = sr * cp * cy - cr * sp * sy;
            q[3] = cr * cp * cy + sr * sp * sy;
        }

        float VolumeOf(const PhysicsShapeDesc& shape, const CollisionInfo* collision)
        {
            switch (shape.Shape)
            {
            case PhysicsShapeType::Sphere:
                return 4.0f / 3.0f * Pi * shape.Radius * shape.Radius * shape.Radius;
            case PhysicsShapeType::Capsule:
                return Pi * shape.Radius * shape.Radius * (2.0f * shape.HalfHeight + 4.0f / 3.0f * shape.Radius);
            case PhysicsShapeType::Cylinder:
                return Pi * shape.Radius * shape.Radius * 2.0f * shape.HalfHeight;
            case PhysicsShapeType::ConvexHull:
            {
                float volume = 0.0f;
                for (uint32_t t = 0; collision && t < collision->HullTriangleCount; ++t)
                {
                    const float* a = collision->HullPoints + collision->HullTriangles[t * 3] * 3;
                    const float* b = collision->HullPoints + collision->HullTriangles[t * 3 + 1] * 3;
                    const float* c = collision->HullPoints + collision->HullTriangles[t * 3 + 2] * 3;
                    volume += a[0] * (b[1] * c[2] - b[2] * c[1]) + a[1] * (b[2] * c[0] - b[0] * c[2]) + a[2] * (b[0] * c[1] - b[1] * c[0]);
                }
                return std::fabs(volume * shape.Scale[0] * shape.Scale[1] * shape.Scale[2]) / 6.0f;
            }
            case PhysicsShapeType::Mesh:
                return 0.0f;
            default:
                return 8.0f * shape.HalfExtents[0] * shape.HalfExtents[1] * shape.HalfExtents[2];
            }
        }

        void ApplySurface(const PhysicsSurface& surface, PhysicsShapeDesc& shape)
        {
            shape.Density = surface.Density;
            shape.Friction = surface.Friction;
            shape.Restitution = surface.Restitution;
            shape.FrictionCombine = surface.FrictionCombine;
            shape.RestitutionCombine = surface.RestitutionCombine;
        }
    }

    bool SameSurface(const PhysicsSurface& a, const PhysicsSurface& b)
    {
        return a.Friction == b.Friction && a.Restitution == b.Restitution && a.Density == b.Density && a.FrictionCombine == b.FrictionCombine
            && a.RestitutionCombine == b.RestitutionCombine;
    }

    bool FillPrimitiveShape(const ColliderShapeData& collider, const PhysicsSurface& surface, const float* scale, PhysicsShapeDesc& shape)
    {
        const float sx = std::fabs(scale[0]);
        const float sy = std::fabs(scale[1]);
        const float sz = std::fabs(scale[2]);
        shape = {};
        shape.Shape = static_cast<PhysicsShapeType>(collider.Shape);
        shape.HalfExtents[0] = (std::max)(Positive(collider.Size[0], 1.0f) * sx * 0.5f, MinExtent);
        shape.HalfExtents[1] = (std::max)(Positive(collider.Size[1], 1.0f) * sy * 0.5f, MinExtent);
        shape.HalfExtents[2] = (std::max)(Positive(collider.Size[2], 1.0f) * sz * 0.5f, MinExtent);
        const float radius = Positive(collider.Radius, 0.5f);
        const float height = Positive(collider.Height, 2.0f);
        switch (collider.Shape)
        {
        case ColliderPrimitive::Sphere:
            shape.Radius = (std::max)(radius * (std::max)({ sx, sy, sz }), MinExtent);
            break;
        case ColliderPrimitive::Capsule:
            shape.Radius = (std::max)(radius * (std::max)(sx, sz), MinExtent);
            shape.HalfHeight = (std::max)(height * sy * 0.5f - shape.Radius, MinExtent);
            break;
        case ColliderPrimitive::Cylinder:
            shape.Radius = (std::max)(radius * (std::max)(sx, sz), MinExtent);
            shape.HalfHeight = (std::max)(height * sy * 0.5f, MinExtent);
            break;
        default:
            shape.Shape = PhysicsShapeType::Box;
            break;
        }
        for (int c = 0; c < 3; ++c)
            shape.Position[c] = collider.Center[c] * scale[c];
        EulerToQuat(collider.Rotation, shape.Rotation);
        std::memcpy(shape.Scale, scale, sizeof(shape.Scale));
        ApplySurface(surface, shape);
        return true;
    }

    bool FillMeshShape(const ColliderMeshData& collider, const PhysicsSurface& surface, const CollisionInfo* collision, bool dynamic, const float* scale,
        PhysicsShapeDesc& shape)
    {
        shape = {};
        if (!collision)
            return false;
        const bool mesh = collider.Mode == ColliderMeshMode::TriangleMesh && !dynamic && collision->MeshTriangleCount > 0;
        if (mesh)
        {
            shape.Shape = PhysicsShapeType::Mesh;
            shape.Points = collision->MeshVertices;
            shape.PointCount = collision->MeshVertexCount;
            shape.Indices = collision->MeshIndices;
            shape.TriangleCount = collision->MeshTriangleCount;
        }
        else
        {
            shape.Shape = PhysicsShapeType::ConvexHull;
            shape.Points = collision->HullPoints;
            shape.PointCount = collision->HullPointCount;
        }
        if (!shape.Points || shape.PointCount < 4)
            return false;
        shape.ShapeKey = (collider.Mesh.Hi * 31u + collider.Mesh.Lo) ^ (collider.MeshItem.Hi * 17u + collider.MeshItem.Lo)
            ^ static_cast<uint64_t>(reinterpret_cast<uintptr_t>(collision)) ^ (mesh ? 0x9e37'79b9ull : 0ull);
        for (int c = 0; c < 3; ++c)
            shape.Position[c] = collider.Center[c] * scale[c];
        EulerToQuat(collider.Rotation, shape.Rotation);
        std::memcpy(shape.Scale, scale, sizeof(shape.Scale));
        ApplySurface(surface, shape);
        return true;
    }

    ArchetypeBodies::ArchetypeBodies(PhysicsBackend* backend, uint64_t userData)
        : _backend(backend)
        , _userData(userData)
    {}

    ArchetypeBodies::~ArchetypeBodies()
    {
        Clear();
    }

    void ArchetypeBodies::Clear()
    {
        for (const JointState& joint : _joints)
            if (joint.Id != 0)
                _backend->DestroyJoint(joint.Id);
        for (const BodyState& body : _bodies)
        {
            if (body.Trigger != 0)
                _backend->DestroyBody(body.Trigger);
            if (body.Id != 0)
                _backend->DestroyBody(body.Id);
        }
        if (_anchor != 0)
            _backend->DestroyBody(_anchor);
        _joints.clear();
        _bodies.clear();
        _nodes.clear();
        _offsets.clear();
        _shapes.clear();
        _anchor = 0;
        _object = nullptr;
        _simulated = false;
    }

    bool ArchetypeBodies::Update(const ArchetypeResourceData& object, const TransformData& actor, PhysicsShapeSource& source)
    {
        const std::vector<ArchetypeCollider>& colliders = object.Physics.Colliders;
        bool rebuild = _object != &object || _surfaces.size() != colliders.size();
        for (int c = 0; c < 3; ++c)
            rebuild = rebuild || std::fabs(_scale[c] - actor.Scale[c]) > ScaleEpsilon;
        _surfaces.resize(colliders.size());
        _collisions.resize(colliders.size());
        for (size_t i = 0; i < colliders.size(); ++i)
        {
            const ArchetypeCollider& collider = colliders[i];
            const PhysicsSurface surface = source.SurfaceOf(collider.Material);
            const bool mesh = collider.Shape == PhysicsShapeType::ConvexHull || collider.Shape == PhysicsShapeType::Mesh;
            const CollisionInfo* collision = mesh ? source.CollisionOf(collider.Mesh, collider.MeshItem) : nullptr;
            rebuild = rebuild || !SameSurface(_surfaces[i], surface) || _collisions[i] != collision;
            _surfaces[i] = surface;
            _collisions[i] = collision;
        }
        if (!rebuild)
            return false;

        std::vector<Mat4x4> kept;
        if (_simulated && _object == &object)
            for (const BodyState& body : _bodies)
                kept.push_back(body.World);
        Clear();
        _object = &object;
        std::memcpy(_scale, actor.Scale, sizeof(_scale));
        Build(actor);
        if (!kept.empty())
        {
            _simulated = true;
            for (size_t i = 0; i < kept.size(); ++i)
                if (_bodies[i].Motion == PhysicsMotionType::Dynamic)
                    SetWorld(_bodies[i], kept[i], 0.0f, false);
            UpdateNodes();
        }
        return true;
    }

    void ArchetypeBodies::TakeOver(const ArchetypeBodies& from)
    {
        if (!_object || !from._object || !from._simulated)
            return;
        const auto idOf = [](const ArchetypeResourceData& object, size_t body) { return object.Nodes[static_cast<size_t>(object.Physics.Bodies[body].Node)].Id; };
        for (size_t b = 0; b < _bodies.size(); ++b)
        {
            const ResourceGUID id = idOf(*_object, b);
            for (size_t o = 0; o < from._bodies.size(); ++o)
            {
                const ResourceGUID other = idOf(*from._object, o);
                const BodyState& was = from._bodies[o];
                BodyState& body = _bodies[b];
                if (id.Hi != other.Hi || id.Lo != other.Lo || was.Motion != body.Motion)
                    continue;
                if (body.Motion == PhysicsMotionType::Dynamic && body.Id != 0 && was.Id != 0)
                {
                    SetWorld(body, was.World, 0.0f, false);
                    float velocity[3];
                    _backend->GetLinearVelocity(was.Id, velocity);
                    _backend->SetLinearVelocity(body.Id, velocity);
                    _backend->GetAngularVelocity(was.Id, velocity);
                    _backend->SetAngularVelocity(body.Id, velocity);
                }
                else if (was.Scripted)
                {
                    body.Scripted = true;
                    SetWorld(body, was.World, 0.0f, false);
                }
                break;
            }
        }
        _simulated = true;
        UpdateNodes();
    }

    void ArchetypeBodies::Build(const TransformData& actor)
    {
        _actor = actor;
        const ArchetypePhysics& physics = _object->Physics;
        const Mat4x4 rigid = RigidMatrix(actor.Position, actor.Rotation);
        const Mat4x4 scaling = Mat4x4::Scaling(actor.Scale[0], actor.Scale[1], actor.Scale[2]);
        const size_t nodeCount = _object->Nodes.size();
        std::vector<Mat4x4> placed(nodeCount);
        for (size_t n = 0; n < nodeCount; ++n)
            placed[n] = ToMatrix(_object->Nodes[n].Baked) * scaling;

        _bodies.resize(physics.Bodies.size());
        std::vector<PhysicsShapeDesc> shapes[2];
        std::vector<uint32_t> indices[2];
        for (size_t b = 0; b < physics.Bodies.size(); ++b)
        {
            const ArchetypeBody& source = physics.Bodies[b];
            BodyState& body = _bodies[b];
            body.Motion = source.Motion;
            body.Layer = source.Layer % PhysicsLayerCount;
            body.MovesActor = source.MovesActor;
            body.Frame = RigidPart(placed[static_cast<size_t>(source.Node)]);
            body.World = body.Frame * rigid;
            const Mat4x4 toBody = body.Frame.Inverse();
            for (int kind = 0; kind < 2; ++kind)
            {
                shapes[kind].clear();
                indices[kind].clear();
            }

            int32_t node = -1;
            size_t nodeStart = 0;
            float nodeVolume = 0.0f;
            float nodeMass = 0.0f;
            const auto finishNode = [&]
            {
                if (nodeMass > 0.0f && nodeVolume > 0.0f)
                    for (size_t s = nodeStart; s < shapes[0].size(); ++s)
                        shapes[0][s].Density = nodeMass / nodeVolume;
                nodeStart = shapes[0].size();
                nodeVolume = 0.0f;
            };
            for (size_t i = 0; i < physics.Colliders.size(); ++i)
            {
                const ArchetypeCollider& collider = physics.Colliders[i];
                if (collider.Body != static_cast<int32_t>(b))
                    continue;
                if (collider.Node != node)
                {
                    finishNode();
                    node = collider.Node;
                    nodeMass = collider.Mass;
                }
                const Mat4x4& place = placed[static_cast<size_t>(collider.Node)];
                const Pose pose = PoseOf(place);
                PhysicsShapeDesc shape;
                bool made = false;
                if (collider.Shape == PhysicsShapeType::ConvexHull || collider.Shape == PhysicsShapeType::Mesh)
                {
                    ColliderMeshData mesh = {};
                    mesh.Mode = collider.Shape == PhysicsShapeType::Mesh ? ColliderMeshMode::TriangleMesh : ColliderMeshMode::ConvexHull;
                    mesh.Mesh = collider.Mesh;
                    mesh.MeshItem = collider.MeshItem;
                    std::memcpy(mesh.Center, collider.Center, sizeof(collider.Center));
                    std::memcpy(mesh.Rotation, collider.Rotation, sizeof(collider.Rotation));
                    made = FillMeshShape(mesh, _surfaces[i], _collisions[i], body.Motion == PhysicsMotionType::Dynamic, pose.Scale, shape);
                }
                else
                {
                    ColliderShapeData primitive = {};
                    primitive.Shape = static_cast<ColliderPrimitive>(collider.Shape);
                    std::memcpy(primitive.Size, collider.Size, sizeof(collider.Size));
                    primitive.Radius = collider.Radius;
                    primitive.Height = collider.Height;
                    std::memcpy(primitive.Center, collider.Center, sizeof(collider.Center));
                    std::memcpy(primitive.Rotation, collider.Rotation, sizeof(collider.Rotation));
                    made = FillPrimitiveShape(primitive, _surfaces[i], pose.Scale, shape);
                }
                if (!made)
                    continue;
                const Pose local = PoseOf(RigidMatrix(shape.Position, shape.Rotation) * RigidMatrix(pose.Position, pose.Rotation) * toBody);
                std::memcpy(shape.Position, local.Position, sizeof(shape.Position));
                std::memcpy(shape.Rotation, local.Rotation, sizeof(shape.Rotation));
                const int kind = collider.Trigger ? 1 : 0;
                if (kind == 0)
                    nodeVolume += VolumeOf(shape, _collisions[i]);
                shapes[kind].push_back(shape);
                indices[kind].push_back(static_cast<uint32_t>(i));
            }
            finishNode();

            const Pose world = PoseOf(body.World);
            for (int kind = 0; kind < 2; ++kind)
            {
                if (shapes[kind].empty())
                    continue;
                const bool follower = kind == 1 && body.Id != 0;
                PhysicsBodyDesc desc = {};
                desc.Size = sizeof(PhysicsBodyDesc);
                desc.MotionType = follower && body.Motion == PhysicsMotionType::Dynamic ? PhysicsMotionType::Kinematic : body.Motion;
                desc.ShapeFlags = kind == 1 ? ColliderFlags::Trigger : ColliderFlags::None;
                desc.Layer = body.Layer;
                std::memcpy(desc.Position, world.Position, sizeof(desc.Position));
                std::memcpy(desc.Rotation, world.Rotation, sizeof(desc.Rotation));
                desc.AngularDamping = DefaultAngularDamping;
                desc.GravityFactor = 1.0f;
                desc.Friction = shapes[kind][0].Friction;
                desc.Restitution = shapes[kind][0].Restitution;
                desc.UserData = _userData;
                desc.Shapes = shapes[kind].data();
                desc.ShapeCount = static_cast<uint32_t>(shapes[kind].size());
                desc.ShapeBase = static_cast<uint32_t>(PhysicsColliderKind::Element) + static_cast<uint32_t>(_shapes.size());
                (follower ? body.Trigger : body.Id) = _backend->CreateBody(&desc);
                _shapes.insert(_shapes.end(), indices[kind].begin(), indices[kind].end());
            }
        }

        _offsets.resize(nodeCount);
        _nodes.resize(nodeCount);
        for (size_t n = 0; n < nodeCount; ++n)
        {
            const int32_t follows = physics.Follows[n];
            _offsets[n] = follows >= 0 ? placed[n] * _bodies[static_cast<size_t>(follows)].Frame.Inverse() : placed[n];
        }
        BuildJoints(rigid);
    }

    void ArchetypeBodies::BuildJoints(const Mat4x4& rigid)
    {
        const Mat4x4 scaling = Mat4x4::Scaling(_scale[0], _scale[1], _scale[2]);
        for (const ArchetypeJoint& joint : _object->Physics.Joints)
        {
            JointState& state = _joints.emplace_back();
            state.Node = joint.Node;
            const uint32_t child = _bodies[static_cast<size_t>(joint.BodyB)].Id;
            uint32_t parent = joint.BodyA >= 0 ? _bodies[static_cast<size_t>(joint.BodyA)].Id : 0;
            if (child == 0)
                continue;
            if (parent == 0)
            {
                if (_anchor == 0)
                {
                    const Pose pose = PoseOf(rigid);
                    _anchor = _backend->CreateAnchor(pose.Position, pose.Rotation);
                }
                parent = _anchor;
            }
            const ArchetypeNode& node = _object->Nodes[static_cast<size_t>(joint.Node)];
            const Mat4x4 world = ToMatrix(node.Baked) * scaling * rigid;
            PhysicsJointDesc desc = {};
            desc.Size = sizeof(PhysicsJointDesc);
            desc.Type = joint.Type;
            desc.BodyA = parent;
            desc.BodyB = child;
            const Vec3 anchor = world.TransformPoint(Vec3(joint.Anchor[0], joint.Anchor[1], joint.Anchor[2]));
            const Vec3 above = node.Parent >= 0
                ? (ToMatrix(_object->Nodes[static_cast<size_t>(node.Parent)].Baked) * scaling * rigid).TransformPoint(Vec3(0.0f, 0.0f, 0.0f)) : anchor;
            const Pose turned = PoseOf(world);
            const Quat rotation(turned.Rotation[0], turned.Rotation[1], turned.Rotation[2], turned.Rotation[3]);
            const Vec3 axes[3] = { rotation.RotateVector(Vec3(1.0f, 0.0f, 0.0f)), rotation.RotateVector(Vec3(0.0f, 1.0f, 0.0f)), rotation.RotateVector(Vec3(0.0f, 0.0f, 1.0f)) };
            for (int a = 0; a < 3; ++a)
            {
                desc.Axes[a * 3] = axes[a].x;
                desc.Axes[a * 3 + 1] = axes[a].y;
                desc.Axes[a * 3 + 2] = axes[a].z;
            }
            desc.Anchor[0] = anchor.x;
            desc.Anchor[1] = anchor.y;
            desc.Anchor[2] = anchor.z;
            desc.AnchorA[0] = above.x;
            desc.AnchorA[1] = above.y;
            desc.AnchorA[2] = above.z;
            desc.Axis = joint.Axis;
            desc.Limits = joint.Limits ? 1u : 0u;
            desc.Min = joint.Min;
            desc.Max = joint.Max;
            desc.Motor = joint.Motor;
            desc.Target = joint.Target;
            desc.MaxForce = joint.MaxForce;
            desc.Friction = joint.Friction;
            desc.Swing = joint.Swing;
            desc.Frequency = joint.Spring ? joint.Frequency : 0.0f;
            desc.Damping = joint.Damping;
            desc.BreakForce = joint.BreakForce;
            std::memcpy(desc.Modes, joint.Modes, sizeof(desc.Modes));
            std::memcpy(desc.AxisMin, joint.AxisMin, sizeof(desc.AxisMin));
            std::memcpy(desc.AxisMax, joint.AxisMax, sizeof(desc.AxisMax));
            state.Id = _backend->CreateJoint(&desc);
            if (!joint.CollideWithParent)
                _backend->IgnoreCollision(parent, child);
        }
    }

    void ArchetypeBodies::SetWorld(BodyState& body, const Mat4x4& world, float dt, bool move)
    {
        body.World = world;
        const Pose pose = PoseOf(world);
        for (const uint32_t id : { body.Id, body.Trigger })
        {
            if (id == 0)
                continue;
            if (move)
                _backend->MoveKinematic(id, pose.Position, pose.Rotation, dt);
            else
                _backend->SetBodyPose(id, pose.Position, pose.Rotation);
        }
    }

    void ArchetypeBodies::Place(const TransformData& actor)
    {
        const Mat4x4 rigid = RigidMatrix(actor.Position, actor.Rotation);
        if (!_simulated && Same(rigid, RigidMatrix(_actor.Position, _actor.Rotation)))
            return;
        _simulated = false;
        for (BodyState& body : _bodies)
        {
            const Mat4x4 world = body.Frame * rigid;
            if (!Same(world, body.World))
                SetWorld(body, world, 0.0f, false);
        }
        if (_anchor != 0)
        {
            const Pose pose = PoseOf(rigid);
            _backend->SetBodyPose(_anchor, pose.Position, pose.Rotation);
        }
        _actor = actor;
    }

    void ArchetypeBodies::MoveWith(const TransformData& actor)
    {
        const Mat4x4 rigid = RigidMatrix(actor.Position, actor.Rotation);
        const Mat4x4 before = RigidMatrix(_actor.Position, _actor.Rotation);
        if (Same(rigid, before))
            return;
        const Mat4x4 delta = before.Inverse() * rigid;
        for (BodyState& body : _bodies)
            SetWorld(body, RigidPart(body.World * delta), 0.0f, false);
        if (_anchor != 0)
        {
            const Pose pose = PoseOf(rigid);
            _backend->SetBodyPose(_anchor, pose.Position, pose.Rotation);
        }
        _actor = actor;
        UpdateNodes();
    }

    void ArchetypeBodies::Follow(const TransformData& actor, float dt)
    {
        _simulated = true;
        const Mat4x4 rigid = RigidMatrix(actor.Position, actor.Rotation);
        if (Same(rigid, RigidMatrix(_actor.Position, _actor.Rotation)))
            return;
        if (GetActorBody() != 0)
        {
            MoveWith(actor);
            return;
        }
        for (BodyState& body : _bodies)
            if (body.Motion != PhysicsMotionType::Dynamic && !body.Scripted)
                SetWorld(body, body.Frame * rigid, dt, body.Motion == PhysicsMotionType::Kinematic);
        if (_anchor != 0)
        {
            const Pose pose = PoseOf(rigid);
            _backend->MoveKinematic(_anchor, pose.Position, pose.Rotation, dt);
        }
        _actor = actor;
    }

    bool ArchetypeBodies::IsScripted(int32_t node) const
    {
        const int32_t follows = FollowsOf(node);
        return _simulated && follows >= 0 && _bodies[static_cast<size_t>(follows)].Motion == PhysicsMotionType::Kinematic
            && _object->Physics.Bodies[static_cast<size_t>(follows)].Node == node;
    }

    bool ArchetypeBodies::SetNodePose(int32_t node, const float* world, float dt)
    {
        const int32_t follows = FollowsOf(node);
        if (follows < 0)
            return false;
        BodyState& body = _bodies[static_cast<size_t>(follows)];
        body.Scripted = true;
        const Mat4x4 target = RigidPart(ToMatrix(world));
        if (Same(target, body.World))
            return false;
        SetWorld(body, target, dt, dt > 0.0f);
        UpdateNodes();
        return true;
    }

    int32_t ArchetypeBodies::FollowsOf(int32_t node) const
    {
        return _object && node >= 0 && static_cast<size_t>(node) < _offsets.size() ? _object->Physics.Follows[static_cast<size_t>(node)] : -1;
    }

    bool ArchetypeBodies::Read(TransformData& actor, bool& nodesMoved)
    {
        bool actorMoved = false;
        nodesMoved = false;
        for (BodyState& body : _bodies)
        {
            body.Moving = false;
            if (body.Id == 0 || body.Motion != PhysicsMotionType::Dynamic || !_backend->IsBodyActive(body.Id))
                continue;
            Pose pose = {};
            if (!_backend->GetBodyPose(body.Id, pose.Position, pose.Rotation))
                continue;
            body.Last = body.World;
            body.Moving = true;
            body.World = RigidMatrix(pose.Position, pose.Rotation);
            if (body.Trigger != 0)
                _backend->SetBodyPose(body.Trigger, pose.Position, pose.Rotation);
            if (body.MovesActor)
            {
                const Pose moved = PoseOf(body.Frame.Inverse() * body.World);
                std::memcpy(_actor.Position, moved.Position, sizeof(_actor.Position));
                std::memcpy(_actor.Rotation, moved.Rotation, sizeof(_actor.Rotation));
                actor = _actor;
                std::memcpy(actor.Scale, _scale, sizeof(actor.Scale));
                actorMoved = true;
            }
            else
            {
                nodesMoved = true;
            }
        }
        if (nodesMoved)
            UpdateNodes();
        return actorMoved;
    }

    bool ArchetypeBodies::SmoothNodes(float alpha)
    {
        bool moved = false;
        for (size_t n = 0; _simulated && n < _nodes.size(); ++n)
        {
            const int32_t follows = _object->Physics.Follows[n];
            if (follows < 0)
                continue;
            const BodyState& body = _bodies[static_cast<size_t>(follows)];
            if (!body.Moving || body.MovesActor)
                continue;
            const Pose last = PoseOf(body.Last);
            Pose shown = PoseOf(body.World);
            float dot = 0.0f;
            for (int i = 0; i < 4; ++i)
                dot += last.Rotation[i] * shown.Rotation[i];
            const float side = dot < 0.0f ? -1.0f : 1.0f;
            float length = 0.0f;
            for (int i = 0; i < 3; ++i)
                shown.Position[i] = last.Position[i] + (shown.Position[i] - last.Position[i]) * alpha;
            for (int i = 0; i < 4; ++i)
            {
                shown.Rotation[i] = last.Rotation[i] * side + (shown.Rotation[i] - last.Rotation[i] * side) * alpha;
                length += shown.Rotation[i] * shown.Rotation[i];
            }
            if (length < 1.0e-6f)
                continue;
            for (float& part : shown.Rotation)
                part /= std::sqrt(length);
            _nodes[n] = _offsets[n] * RigidMatrix(shown.Position, shown.Rotation);
            moved = true;
        }
        return moved;
    }

    void ArchetypeBodies::UpdateNodes()
    {
        for (size_t n = 0; n < _nodes.size(); ++n)
            if (const int32_t follows = _object->Physics.Follows[n]; follows >= 0)
                _nodes[n] = _offsets[n] * _bodies[static_cast<size_t>(follows)].World;
    }

    const Mat4x4* ArchetypeBodies::GetNodeWorld(int32_t node) const
    {
        const int32_t follows = _simulated ? FollowsOf(node) : -1;
        if (follows < 0)
            return nullptr;
        const BodyState& body = _bodies[static_cast<size_t>(follows)];
        return body.Scripted || (body.Id != 0 && body.Motion == PhysicsMotionType::Dynamic && !body.MovesActor) ? &_nodes[static_cast<size_t>(node)] : nullptr;
    }

    uint32_t ArchetypeBodies::GetActorBody() const
    {
        for (const BodyState& body : _bodies)
            if (body.MovesActor)
                return body.Id;
        return 0;
    }

    uint32_t ArchetypeBodies::GetNodeBody(int32_t node) const
    {
        const int32_t follows = FollowsOf(node);
        if (follows < 0 || _bodies[static_cast<size_t>(follows)].Motion != PhysicsMotionType::Dynamic)
            return 0;
        return _bodies[static_cast<size_t>(follows)].Id;
    }

    int32_t ArchetypeBodies::GetColliderNode(uint32_t index) const
    {
        return _object && index < _shapes.size() ? _object->Physics.Colliders[_shapes[index]].Node : -1;
    }

    const PhysicsSurface* ArchetypeBodies::GetColliderSurface(uint32_t index) const
    {
        return index < _shapes.size() ? &_surfaces[_shapes[index]] : nullptr;
    }

    int32_t ArchetypeBodies::GetJointNode(uint32_t joint) const
    {
        for (const JointState& state : _joints)
            if (state.Id == joint)
                return state.Node;
        return -1;
    }

    bool ArchetypeBodies::SetMotor(int32_t node, PhysicsMotorMode mode, float target)
    {
        for (const JointState& state : _joints)
            if (state.Node == node && state.Id != 0 && _backend->SetJointMotor(state.Id, mode, target))
                return true;
        return false;
    }
}
