// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include <Jolt/Jolt.h>
#include <Jolt/RegisterTypes.h>
#include <Jolt/Core/Factory.h>
#include <Jolt/Core/TempAllocator.h>
#include <Jolt/Core/JobSystemThreadPool.h>
#include <Jolt/Core/JobSystemWithBarrier.h>
#include <Jolt/Core/FixedSizeFreeList.h>
#include <Jolt/Physics/PhysicsSettings.h>
#include <Jolt/Physics/PhysicsSystem.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/CylinderShape.h>
#include <Jolt/Physics/Collision/Shape/RotatedTranslatedShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/ScaledShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>
#include <Jolt/Physics/Collision/PhysicsMaterial.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/CollideShape.h>
#include <Jolt/Physics/Collision/CollisionCollectorImpl.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/Shape/EmptyShape.h>
#include <Jolt/Physics/Constraints/FixedConstraint.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/Constraints/SliderConstraint.h>
#include <Jolt/Physics/Constraints/SwingTwistConstraint.h>
#include <Jolt/Physics/Constraints/DistanceConstraint.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>

#include "xgPhysicsBackend.h"
#include "xgJobs.h"
#include "xgLog.h"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <memory>
#include <mutex>
#include <thread>
#include <cstring>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace xg
{
    namespace
    {
        constexpr JPH::uint MaxBodies = 65536;
        constexpr JPH::uint MaxBodyPairs = 65536;
        constexpr JPH::uint MaxContactConstraints = 16384;
        constexpr size_t TempAllocatorBytes = 16 * 1024 * 1024;

        int _factoryUsers = 0;

        void JoltTrace(const char* format, ...)
        {
            char buffer[1024];
            va_list args;
            va_start(args, format);
            std::vsnprintf(buffer, sizeof(buffer), format, args);
            va_end(args);
            xg::Log(MessageType::Info, "[Physics] Jolt: %s", buffer);
        }

#ifdef JPH_ENABLE_ASSERTS
        bool JoltAssertFailed(const char* expression, const char* message, const char* file, JPH::uint line)
        {
            xg::Log(MessageType::Error, "[Physics] Jolt assert %s (%s) at %s:%u", expression, message ? message : "", file, line);
            return false;
        }
#endif

        void AcquireFactory()
        {
            if (_factoryUsers++ > 0)
                return;
            JPH::RegisterDefaultAllocator();
            JPH::Trace = &JoltTrace;
            JPH_IF_ENABLE_ASSERTS(JPH::AssertFailed = &JoltAssertFailed;)
            JPH::Factory::sInstance = new JPH::Factory();
            JPH::RegisterTypes();
        }

        void ReleaseFactory()
        {
            if (--_factoryUsers > 0)
                return;
            JPH::UnregisterTypes();
            delete JPH::Factory::sInstance;
            JPH::Factory::sInstance = nullptr;
        }

        // Jolt's job system on the engine's workers: each queued job runs as one xg job. A thread waiting on a barrier
        // runs the barrier's ready jobs itself, so steps finish even while every worker is busy.
        class EngineJobSystem final : public JPH::JobSystemWithBarrier
        {
        public:
            explicit EngineJobSystem(xg::JobSystem* jobs)
                : JobSystemWithBarrier(JPH::cMaxPhysicsBarriers)
                , _jobs(jobs)
            {
                _pool.Init(JPH::cMaxPhysicsJobs, JPH::cMaxPhysicsJobs);
            }

            int GetMaxConcurrency() const override
            {
                return static_cast<int>(_jobs->WorkerCount()) + 1;
            }

            JobHandle CreateJob(const char* name, JPH::ColorArg color, const JobFunction& function, JPH::uint32 dependencies) override
            {
                Job* job = Allocate(name, color, function, dependencies);
                JobHandle handle(job);
                if (dependencies == 0)
                    QueueJob(job);
                return handle;
            }

            void CreateJobs(const char* name, JPH::ColorArg color, const JobFunction& function, JobHandle* outJobs, JPH::uint32 count,
                JPH::uint32 dependencies) override
            {
                for (JPH::uint32 i = 0; i < count; ++i)
                {
                    Job* job = Allocate(name, color, function, dependencies);
                    outJobs[i] = JobHandle(job);
                    if (dependencies == 0)
                        QueueJob(job);
                }
            }

        protected:
            void QueueJob(Job* job) override
            {
                job->AddRef();
                const xg::JobDesc desc{ &EngineJobSystem::Run, job, nullptr, 0, xg::JobQueue::Worker, 0 };
                if (_jobs->Schedule(&desc) == 0)
                    Run(job);
            }

            void QueueJobs(Job** jobs, JPH::uint count) override
            {
                for (JPH::uint i = 0; i < count; ++i)
                    QueueJob(jobs[i]);
            }

            void FreeJob(Job* job) override
            {
                _pool.DestructObject(job);
            }

        private:
            using Pool = JPH::FixedSizeFreeList<Job>;

            static void Run(void* user)
            {
                Job* job = static_cast<Job*>(user);
                job->Execute();
                job->Release();
            }

            Job* Allocate(const char* name, JPH::ColorArg color, const JobFunction& function, JPH::uint32 dependencies)
            {
                for (;;)
                {
                    const JPH::uint32 index = _pool.ConstructObject(name, color, this, function, dependencies);
                    if (index != Pool::cInvalidObjectIndex)
                        return &_pool.Get(index);
                    std::this_thread::yield();
                }
            }

            xg::JobSystem* _jobs;
            Pool _pool;
        };

        // Object layers: user layer * 2, plus 1 for moving (kinematic and dynamic) bodies. Broad phase layer 0 holds the
        // static bodies, 1 the moving ones.
        JPH::ObjectLayer ObjectLayerOf(uint32_t layer, bool moving)
        {
            return static_cast<JPH::ObjectLayer>((layer % PhysicsLayerCount) * 2 + (moving ? 1 : 0));
        }

        class BroadPhaseLayers final : public JPH::BroadPhaseLayerInterface
        {
        public:
            JPH::uint GetNumBroadPhaseLayers() const override { return 2; }
            JPH::BroadPhaseLayer GetBroadPhaseLayer(JPH::ObjectLayer layer) const override { return JPH::BroadPhaseLayer((layer & 1) ? 1 : 0); }
#if defined(JPH_EXTERNAL_PROFILE) || defined(JPH_PROFILE_ENABLED)
            const char* GetBroadPhaseLayerName(JPH::BroadPhaseLayer layer) const override { return layer.GetValue() ? "Moving" : "Static"; }
#endif
        };

        class ObjectVsBroadPhase final : public JPH::ObjectVsBroadPhaseLayerFilter
        {
        public:
            bool ShouldCollide(JPH::ObjectLayer layer, JPH::BroadPhaseLayer broadPhase) const override
            {
                return (layer & 1) != 0 || broadPhase.GetValue() == 1;
            }
        };

        class LayerPairs final : public JPH::ObjectLayerPairFilter
        {
        public:
            uint32_t Masks[PhysicsLayerCount];

            LayerPairs()
            {
                std::fill(std::begin(Masks), std::end(Masks), ~0u);
            }

            bool ShouldCollide(JPH::ObjectLayer a, JPH::ObjectLayer b) const override
            {
                if ((a & 1) == 0 && (b & 1) == 0)
                    return false;
                return (Masks[a >> 1] & (1u << (b >> 1))) != 0;
            }
        };

        class LayerMaskFilter final : public JPH::ObjectLayerFilter
        {
        public:
            explicit LayerMaskFilter(uint32_t mask) : _mask(mask) {}
            bool ShouldCollide(JPH::ObjectLayer layer) const override { return ((_mask >> (layer >> 1)) & 1u) != 0; }

        private:
            uint32_t _mask;
        };

        class NoSensors final : public JPH::BodyFilter
        {
        public:
            bool ShouldCollideLocked(const JPH::Body& body) const override { return !body.IsSensor(); }
        };

        JPH::Vec3 ToVec3(const float* v)
        {
            return JPH::Vec3(v[0], v[1], v[2]);
        }

        void FromVec3(JPH::Vec3Arg v, float* out)
        {
            out[0] = v.GetX();
            out[1] = v.GetY();
            out[2] = v.GetZ();
        }

        JPH::Quat ToQuat(const float* q)
        {
            const JPH::Quat quat(q[0], q[1], q[2], q[3]);
            const float length = quat.Length();
            return length > 1e-6f ? quat / length : JPH::Quat::sIdentity();
        }

        uint32_t ToHandle(JPH::BodyID id)
        {
            return id.IsInvalid() ? 0 : id.GetIndexAndSequenceNumber() + 1;
        }

        JPH::BodyID ToBodyID(uint32_t handle)
        {
            return handle == 0 ? JPH::BodyID() : JPH::BodyID(handle - 1);
        }

        // A collider surface: friction and restitution with the modes that combine them with another surface's.
        class SurfaceMaterial final : public JPH::PhysicsMaterial
        {
        public:
            SurfaceMaterial(float friction, float restitution, PhysicsCombineMode frictionCombine, PhysicsCombineMode restitutionCombine)
                : Friction(friction), Restitution(restitution), FrictionCombine(frictionCombine), RestitutionCombine(restitutionCombine)
            {
            }

            float Friction;
            float Restitution;
            PhysicsCombineMode FrictionCombine;
            PhysicsCombineMode RestitutionCombine;
        };

        float Combine(float a, float b, PhysicsCombineMode modeA, PhysicsCombineMode modeB)
        {
            switch ((std::max)(modeA, modeB))
            {
            case PhysicsCombineMode::Minimum:
                return (std::min)(a, b);
            case PhysicsCombineMode::Multiply:
                return a * b;
            case PhysicsCombineMode::Maximum:
                return (std::max)(a, b);
            default:
                return 0.5f * (a + b);
            }
        }

        class JoltBackend final : public PhysicsBackend, public JPH::ContactListener
        {
        public:
            explicit JoltBackend(JobSystem* jobs)
            {
                AcquireFactory();
                _temp = std::make_unique<JPH::TempAllocatorImpl>(TempAllocatorBytes);
                if (jobs && jobs->WorkerCount() > 0)
                {
                    _jobSystem = std::make_unique<EngineJobSystem>(jobs);
                }
                else
                {
                    const int threads = (std::max)(static_cast<int>(std::thread::hardware_concurrency()) - 1, 1);
                    _jobSystem = std::make_unique<JPH::JobSystemThreadPool>(JPH::cMaxPhysicsJobs, JPH::cMaxPhysicsBarriers, threads);
                }
                _system = std::make_unique<JPH::PhysicsSystem>();
                _system->Init(MaxBodies, 0, MaxBodyPairs, MaxContactConstraints, _broadPhase, _objectVsBroadPhase, _layerPairs);
                _system->SetContactListener(this);
            }

            ~JoltBackend() override
            {
                for (const auto& [handle, joint] : _joints)
                    _system->RemoveConstraint(joint.Constraint);
                _joints.clear();
                JPH::BodyInterface& bodies = _system->GetBodyInterfaceNoLock();
                for (const auto& [handle, info] : _info)
                {
                    const JPH::BodyID id = ToBodyID(handle);
                    bodies.RemoveBody(id);
                    bodies.DestroyBody(id);
                }
                _info.clear();
                _system.reset();
                _jobSystem.reset();
                _temp.reset();
                ReleaseFactory();
            }

            const char* GetName() const override { return "Jolt " XG_STRINGIFY(JPH_VERSION_MAJOR) "." XG_STRINGIFY(JPH_VERSION_MINOR) "." XG_STRINGIFY(JPH_VERSION_PATCH); }

            uint32_t CreateBody(const PhysicsBodyDesc* desc) override
            {
                if (!desc || desc->Size < PhysicsBodyDescLegacySize)
                    return 0;

                PhysicsShapeDesc legacy = {};
                const PhysicsShapeDesc* shapes = &legacy;
                uint32_t shapeCount = 1;
                if (desc->Size >= PhysicsBodyDescShapesSize && desc->Shapes && desc->ShapeCount > 0)
                {
                    shapes = desc->Shapes;
                    shapeCount = desc->ShapeCount;
                }
                else
                {
                    legacy.Shape = desc->Shape;
                    legacy.Density = desc->Density;
                    std::memcpy(legacy.HalfExtents, desc->HalfExtents, sizeof(legacy.HalfExtents));
                    legacy.Radius = desc->Radius;
                    legacy.HalfHeight = desc->HalfHeight;
                    std::memcpy(legacy.Position, desc->ShapeOffset, sizeof(legacy.Position));
                    legacy.Rotation[3] = 1.0f;
                    legacy.Scale[0] = legacy.Scale[1] = legacy.Scale[2] = 1.0f;
                    legacy.Friction = desc->Friction;
                    legacy.Restitution = desc->Restitution;
                }

                const bool dynamic = desc->MotionType == PhysicsMotionType::Dynamic;
                JPH::RefConst<JPH::Shape> shape;
                if (shapeCount == 1)
                {
                    shape = MakePlacedShape(shapes[0], dynamic);
                }
                else
                {
                    JPH::StaticCompoundShapeSettings compound;
                    for (uint32_t i = 0; i < shapeCount; ++i)
                        if (JPH::RefConst<JPH::Shape> part = MakeShape(shapes[i], dynamic))
                            compound.AddShape(ToVec3(shapes[i].Position), ToQuat(shapes[i].Rotation).Normalized(), part, i);
                    if (!compound.mSubShapes.empty())
                    {
                        const JPH::ShapeSettings::ShapeResult result = compound.Create();
                        if (result.HasError())
                            xg::Log(MessageType::Error, "[Physics] Can't make a compound shape: %s", result.GetError().c_str());
                        else
                            shape = result.Get();
                    }
                }
                if (!shape)
                    return 0;

                const bool moving = desc->MotionType != PhysicsMotionType::Static;
                const JPH::EMotionType motion = desc->MotionType == PhysicsMotionType::Dynamic ? JPH::EMotionType::Dynamic
                    : desc->MotionType == PhysicsMotionType::Kinematic ? JPH::EMotionType::Kinematic : JPH::EMotionType::Static;
                JPH::BodyCreationSettings settings(shape, JPH::RVec3(desc->Position[0], desc->Position[1], desc->Position[2]),
                    ToQuat(desc->Rotation), motion, ObjectLayerOf(desc->Layer, moving));
                const uint32_t flags = static_cast<uint32_t>(desc->BodyFlags);
                const bool sensor = (static_cast<uint32_t>(desc->ShapeFlags) & static_cast<uint32_t>(ColliderFlags::Trigger)) != 0;
                settings.mIsSensor = sensor;
                settings.mCollideKinematicVsNonDynamic = sensor;
                settings.mAllowSleeping = (flags & static_cast<uint32_t>(RigidBodyFlags::NoSleep)) == 0;
                if (flags & static_cast<uint32_t>(RigidBodyFlags::ContinuousCollision))
                    settings.mMotionQuality = JPH::EMotionQuality::LinearCast;
                JPH::EAllowedDOFs dofs = JPH::EAllowedDOFs::All;
                if (flags & static_cast<uint32_t>(RigidBodyFlags::LockRotationX))
                    dofs = dofs & ~JPH::EAllowedDOFs::RotationX;
                if (flags & static_cast<uint32_t>(RigidBodyFlags::LockRotationY))
                    dofs = dofs & ~JPH::EAllowedDOFs::RotationY;
                if (flags & static_cast<uint32_t>(RigidBodyFlags::LockRotationZ))
                    dofs = dofs & ~JPH::EAllowedDOFs::RotationZ;
                settings.mAllowedDOFs = dofs;
                settings.mLinearDamping = desc->LinearDamping;
                settings.mAngularDamping = desc->AngularDamping;
                settings.mGravityFactor = desc->GravityFactor;
                settings.mFriction = desc->Friction;
                settings.mRestitution = desc->Restitution;
                if (desc->Mass > 0.0f && motion == JPH::EMotionType::Dynamic)
                {
                    settings.mOverrideMassProperties = JPH::EOverrideMassProperties::CalculateInertia;
                    settings.mMassPropertiesOverride.mMass = desc->Mass;
                }
                settings.mUserData = desc->UserData;

                JPH::BodyInterface& bodies = _system->GetBodyInterface();
                const JPH::BodyID id = bodies.CreateAndAddBody(settings,
                    motion == JPH::EMotionType::Dynamic ? JPH::EActivation::Activate : JPH::EActivation::DontActivate);
                const uint32_t handle = ToHandle(id);
                if (handle == 0)
                {
                    xg::Log(MessageType::Error, "[Physics] Out of bodies (%u)", MaxBodies);
                    return 0;
                }
                _info[handle] = { desc->UserData, sensor, desc->Size >= PhysicsBodyDescShapesSize ? desc->ShapeBase : 0u };
                return handle;
            }

            uint32_t CreateAnchor(const float* position, const float* rotation) override
            {
                const JPH::BodyCreationSettings settings(new JPH::EmptyShape(), JPH::RVec3(position[0], position[1], position[2]), ToQuat(rotation),
                    JPH::EMotionType::Kinematic, ObjectLayerOf(0, true));
                const uint32_t handle = ToHandle(_system->GetBodyInterface().CreateAndAddBody(settings, JPH::EActivation::DontActivate));
                if (handle != 0)
                    _info[handle] = { 0, false, 0u };
                return handle;
            }

            uint32_t CreateJoint(const PhysicsJointDesc* desc) override
            {
                if (!desc || desc->Size < sizeof(PhysicsJointDesc) || !_info.contains(desc->BodyA) || !_info.contains(desc->BodyB))
                    return 0;
                float zero = 0.0f;
                const JPH::Ref<JPH::TwoBodyConstraintSettings> settings = MakeJoint(*desc, zero);
                Joint joint;
                joint.Constraint = _system->GetBodyInterface().CreateConstraint(settings, ToBodyID(desc->BodyA), ToBodyID(desc->BodyB));
                if (!joint.Constraint)
                    return 0;
                joint.Type = desc->Type;
                joint.BreakForce = desc->BreakForce;
                joint.Zero = zero;
                _system->AddConstraint(joint.Constraint);
                const uint32_t handle = ++_lastJoint;
                _joints[handle] = joint;
                _system->GetBodyInterface().ActivateConstraint(joint.Constraint);
                SetJointMotor(handle, desc->Motor, desc->Target);
                return handle;
            }

            void DestroyJoint(uint32_t handle) override
            {
                auto found = _joints.find(handle);
                if (found == _joints.end())
                    return;
                _system->GetBodyInterface().ActivateConstraint(found->second.Constraint);
                _system->RemoveConstraint(found->second.Constraint);
                _joints.erase(found);
            }

            bool SetJointMotor(uint32_t handle, PhysicsMotorMode mode, float target) override
            {
                auto found = _joints.find(handle);
                if (found == _joints.end())
                    return false;
                const Joint& joint = found->second;
                const JPH::EMotorState state = mode == PhysicsMotorMode::Velocity ? JPH::EMotorState::Velocity
                    : mode == PhysicsMotorMode::Position ? JPH::EMotorState::Position : JPH::EMotorState::Off;
                if (joint.Type == PhysicsJointType::Hinge)
                {
                    auto* hinge = static_cast<JPH::HingeConstraint*>(joint.Constraint.GetPtr());
                    hinge->SetTargetAngularVelocity(JPH::DegreesToRadians(target));
                    hinge->SetTargetAngle(JPH::DegreesToRadians(target - joint.Zero));
                    hinge->SetMotorState(state);
                }
                else if (joint.Type == PhysicsJointType::Slider)
                {
                    auto* slider = static_cast<JPH::SliderConstraint*>(joint.Constraint.GetPtr());
                    slider->SetTargetVelocity(target);
                    slider->SetTargetPosition(target - joint.Zero);
                    slider->SetMotorState(state);
                }
                else
                {
                    return false;
                }
                _system->GetBodyInterface().ActivateConstraint(joint.Constraint);
                return true;
            }

            int32_t DrainBrokenJoints(uint32_t* out, int32_t capacity) override
            {
                const int32_t count = (std::min)(capacity, static_cast<int32_t>(_broken.size()));
                if (count <= 0)
                    return 0;
                std::copy(_broken.begin(), _broken.begin() + count, out);
                _broken.erase(_broken.begin(), _broken.begin() + count);
                return count;
            }

            void IgnoreCollision(uint32_t a, uint32_t b) override
            {
                if (a == 0 || b == 0 || a == b || Ignores(a, b))
                    return;
                _ignored[a].push_back(b);
                _ignored[b].push_back(a);
            }

            void DestroyBody(uint32_t body) override
            {
                auto found = _info.find(body);
                if (found == _info.end())
                    return;
                _retired[body] = found->second;
                _info.erase(found);
                if (auto ignored = _ignored.find(body); ignored != _ignored.end())
                {
                    for (const uint32_t other : ignored->second)
                        std::erase(_ignored[other], body);
                    _ignored.erase(body);
                }
                JPH::BodyInterface& bodies = _system->GetBodyInterface();
                const JPH::BodyID id = ToBodyID(body);
                bodies.RemoveBody(id);
                bodies.DestroyBody(id);
            }

            void SetBodyPose(uint32_t body, const float* position, const float* rotation) override
            {
                JPH::BodyInterface& bodies = _system->GetBodyInterface();
                const JPH::BodyID id = ToBodyID(body);
                const bool isStatic = bodies.GetMotionType(id) == JPH::EMotionType::Static;
                bodies.SetPositionAndRotation(id, JPH::RVec3(position[0], position[1], position[2]), ToQuat(rotation),
                    isStatic ? JPH::EActivation::DontActivate : JPH::EActivation::Activate);
            }

            void MoveKinematic(uint32_t body, const float* position, const float* rotation, float dt) override
            {
                _system->GetBodyInterface().MoveKinematic(ToBodyID(body), JPH::RVec3(position[0], position[1], position[2]), ToQuat(rotation), dt);
                _moving.push_back(body);
            }

            bool GetBodyPose(uint32_t body, float* position, float* rotation) const override
            {
                const JPH::BodyInterface& bodies = _system->GetBodyInterface();
                const JPH::BodyID id = ToBodyID(body);
                if (!bodies.IsAdded(id))
                    return false;
                JPH::RVec3 p;
                JPH::Quat q;
                bodies.GetPositionAndRotation(id, p, q);
                position[0] = static_cast<float>(p.GetX());
                position[1] = static_cast<float>(p.GetY());
                position[2] = static_cast<float>(p.GetZ());
                rotation[0] = q.GetX();
                rotation[1] = q.GetY();
                rotation[2] = q.GetZ();
                rotation[3] = q.GetW();
                return true;
            }

            bool IsBodyActive(uint32_t body) const override
            {
                return _system->GetBodyInterface().IsActive(ToBodyID(body));
            }

            void AddForce(uint32_t body, const float* force, PhysicsForceMode mode) override
            {
                JPH::BodyInterface& bodies = _system->GetBodyInterface();
                const JPH::BodyID id = ToBodyID(body);
                if (mode == PhysicsForceMode::Impulse)
                    bodies.AddImpulse(id, ToVec3(force));
                else if (mode == PhysicsForceMode::Acceleration)
                    bodies.AddForce(id, ToVec3(force) * MassOf(id));
                else
                    bodies.AddForce(id, ToVec3(force));
            }

            void AddTorque(uint32_t body, const float* torque, PhysicsForceMode mode) override
            {
                JPH::BodyInterface& bodies = _system->GetBodyInterface();
                const JPH::BodyID id = ToBodyID(body);
                if (mode == PhysicsForceMode::Impulse)
                    bodies.AddAngularImpulse(id, ToVec3(torque));
                else if (mode == PhysicsForceMode::Acceleration)
                    AddAngularAcceleration(id, ToVec3(torque));
                else
                    bodies.AddTorque(id, ToVec3(torque));
            }

            float MassOf(JPH::BodyID id) const
            {
                const JPH::BodyLockRead lock(_system->GetBodyLockInterface(), id);
                if (!lock.Succeeded() || !lock.GetBody().IsDynamic())
                    return 0.0f;
                const float inverse = lock.GetBody().GetMotionProperties()->GetInverseMass();
                return inverse > 0.0f ? 1.0f / inverse : 0.0f;
            }

            void AddAngularAcceleration(JPH::BodyID id, JPH::Vec3Arg acceleration)
            {
                const JPH::BodyLockWrite lock(_system->GetBodyLockInterface(), id);
                if (!lock.Succeeded() || !lock.GetBody().IsDynamic())
                    return;
                JPH::Body& body = lock.GetBody();
                const JPH::Mat44 inertia = body.GetMotionProperties()->GetLocalSpaceInverseInertia();
                const JPH::Mat44 rotation = JPH::Mat44::sRotation(body.GetRotation());
                const JPH::Mat44 worldInverse = rotation.Multiply3x3(inertia).Multiply3x3RightTransposed(rotation);
                const JPH::Mat44 world = worldInverse.Inversed3x3();
                body.AddTorque(world.Multiply3x3(acceleration));
                _system->GetBodyInterfaceNoLock().ActivateBody(id);
            }

            void SetLinearVelocity(uint32_t body, const float* velocity) override
            {
                _system->GetBodyInterface().SetLinearVelocity(ToBodyID(body), ToVec3(velocity));
            }

            void GetLinearVelocity(uint32_t body, float* velocity) const override
            {
                FromVec3(_system->GetBodyInterface().GetLinearVelocity(ToBodyID(body)), velocity);
            }

            void SetAngularVelocity(uint32_t body, const float* velocity) override
            {
                _system->GetBodyInterface().SetAngularVelocity(ToBodyID(body), ToVec3(velocity));
            }

            void GetAngularVelocity(uint32_t body, float* velocity) const override
            {
                FromVec3(_system->GetBodyInterface().GetAngularVelocity(ToBodyID(body)), velocity);
            }

            void SetGravity(const float* xyz) override
            {
                _system->SetGravity(ToVec3(xyz));
            }

            void SetLayerCollision(uint32_t a, uint32_t b, bool collide) override
            {
                a %= PhysicsLayerCount;
                b %= PhysicsLayerCount;
                if (collide)
                {
                    _layerPairs.Masks[a] |= 1u << b;
                    _layerPairs.Masks[b] |= 1u << a;
                }
                else
                {
                    _layerPairs.Masks[a] &= ~(1u << b);
                    _layerPairs.Masks[b] &= ~(1u << a);
                }
            }

            void OptimizeBroadPhase() override
            {
                _system->OptimizeBroadPhase();
            }

            void Step(float dt) override
            {
                const JPH::EPhysicsUpdateError error = _system->Update(dt, 1, _temp.get(), _jobSystem.get());
                if (error != JPH::EPhysicsUpdateError::None && !_reportedUpdateError)
                {
                    _reportedUpdateError = true;
                    xg::Log(MessageType::Warning, "[Physics] The step ran out of room (error flags 0x%x); raise the body pair or contact limits",
                        static_cast<unsigned>(error));
                }
                _retired.clear();
                for (const uint32_t body : _moving)
                    if (_info.contains(body))
                        _system->GetBodyInterface().SetLinearAndAngularVelocity(ToBodyID(body), JPH::Vec3::sZero(), JPH::Vec3::sZero());
                _moving.clear();
                for (auto& [handle, joint] : _joints)
                {
                    if (joint.BreakForce <= 0.0f || !joint.Constraint->GetEnabled() || !joint.Constraint->IsActive() || ForceOf(joint) <= joint.BreakForce * dt)
                        continue;
                    joint.Constraint->SetEnabled(false);
                    _broken.push_back(handle);
                }
            }

            bool RayCast(const float* origin, const float* ray, uint32_t layerMask, PhysicsBackendHit* hit) const override
            {
                const JPH::RRayCast cast(JPH::RVec3(origin[0], origin[1], origin[2]), ToVec3(ray));
                JPH::RayCastResult result;
                const LayerMaskFilter layers(layerMask);
                const NoSensors noSensors;
                if (!_system->GetNarrowPhaseQuery().CastRay(cast, result, {}, layers, noSensors))
                    return false;
                if (hit)
                    FillHit(cast, result, *hit);
                return true;
            }

            int32_t RayCastAll(const float* origin, const float* ray, uint32_t layerMask, PhysicsBackendHit* out, int32_t capacity) const override
            {
                const JPH::RRayCast cast(JPH::RVec3(origin[0], origin[1], origin[2]), ToVec3(ray));
                JPH::AllHitCollisionCollector<JPH::CastRayCollector> collector;
                const LayerMaskFilter layers(layerMask);
                const NoSensors noSensors;
                _system->GetNarrowPhaseQuery().CastRay(cast, JPH::RayCastSettings(), collector, {}, layers, noSensors);
                collector.Sort();
                std::vector<std::pair<JPH::BodyID, uint32_t>> seen;
                for (const JPH::RayCastResult& result : collector.mHits)
                {
                    const std::pair<JPH::BodyID, uint32_t> shape(result.mBodyID, ShapeIndexOf(result));
                    if (std::find(seen.begin(), seen.end(), shape) != seen.end())
                        continue;
                    if (out && static_cast<int32_t>(seen.size()) < capacity)
                        FillHit(cast, result, out[seen.size()]);
                    seen.push_back(shape);
                }
                return static_cast<int32_t>(seen.size());
            }

            int32_t OverlapSphere(const float* center, float radius, uint32_t layerMask, uint64_t* out, int32_t capacity) const override
            {
                const JPH::SphereShape sphere(radius);
                JPH::AllHitCollisionCollector<JPH::CollideShapeCollector> collector;
                const LayerMaskFilter layers(layerMask);
                _system->GetNarrowPhaseQuery().CollideShape(&sphere, JPH::Vec3::sOne(),
                    JPH::RMat44::sTranslation(JPH::RVec3(center[0], center[1], center[2])), JPH::CollideShapeSettings(), JPH::RVec3::sZero(),
                    collector, {}, layers);
                std::vector<uint64_t> actors;
                const JPH::BodyInterface& bodies = _system->GetBodyInterface();
                for (const JPH::CollideShapeResult& result : collector.mHits)
                {
                    const uint64_t user = bodies.GetUserData(result.mBodyID2);
                    if (std::find(actors.begin(), actors.end(), user) == actors.end())
                        actors.push_back(user);
                }
                const int32_t total = static_cast<int32_t>(actors.size());
                for (int32_t i = 0; out && i < (std::min)(capacity, total); ++i)
                    out[i] = actors[i];
                return total;
            }

            int32_t DrainContacts(PhysicsBackendContact* out, int32_t capacity) override
            {
                std::lock_guard<std::mutex> lock(_contactMutex);
                const int32_t count = (std::min)(capacity, static_cast<int32_t>(_contacts.size()));
                if (count <= 0)
                    return 0;
                std::copy(_contacts.begin(), _contacts.begin() + count, out);
                _contacts.erase(_contacts.begin(), _contacts.begin() + count);
                return count;
            }

            int32_t GetBodyCount() const override
            {
                return static_cast<int32_t>(_system->GetNumBodies());
            }

            int32_t GetActiveBodyCount() const override
            {
                return static_cast<int32_t>(_system->GetNumActiveBodies(JPH::EBodyType::RigidBody));
            }

            void SetSolverSteps(uint32_t velocitySteps, uint32_t positionSteps, bool allowSleep) override
            {
                JPH::PhysicsSettings settings = _system->GetPhysicsSettings();
                settings.mNumVelocitySteps = std::clamp(velocitySteps, 1u, 64u);
                settings.mNumPositionSteps = std::clamp(positionSteps, 1u, 64u);
                settings.mAllowSleeping = allowSleep;
                _system->SetPhysicsSettings(settings);
            }

            JPH::ValidateResult OnContactValidate(const JPH::Body& body1, const JPH::Body& body2, JPH::RVec3Arg, const JPH::CollideShapeResult&) override
            {
                const bool reject = body1.GetUserData() == body2.GetUserData()
                    && (body1.IsSensor() || body2.IsSensor() || Ignores(ToHandle(body1.GetID()), ToHandle(body2.GetID())));
                return reject ? JPH::ValidateResult::RejectAllContactsForThisBodyPair : JPH::ValidateResult::AcceptAllContactsForThisBodyPair;
            }

            void OnContactPersisted(const JPH::Body& body1, const JPH::Body& body2, const JPH::ContactManifold& manifold, JPH::ContactSettings& settings) override
            {
                CombineSurfaces(body1, body2, manifold, settings);
            }

            void OnContactAdded(const JPH::Body& body1, const JPH::Body& body2, const JPH::ContactManifold& manifold, JPH::ContactSettings& settings) override
            {
                CombineSurfaces(body1, body2, manifold, settings);
                if (body1.GetUserData() == body2.GetUserData())
                    return;
                PhysicsBackendContact contact = {};
                contact.UserDataA = body1.GetUserData();
                contact.UserDataB = body2.GetUserData();
                contact.Event = body1.IsSensor() || body2.IsSensor() ? PhysicsContactEvent::TriggerEnter : PhysicsContactEvent::Begin;
                if (!manifold.mRelativeContactPointsOn1.empty())
                {
                    const JPH::RVec3 point = manifold.GetWorldSpaceContactPointOn1(0);
                    contact.Point[0] = static_cast<float>(point.GetX());
                    contact.Point[1] = static_cast<float>(point.GetY());
                    contact.Point[2] = static_cast<float>(point.GetZ());
                }
                FromVec3(manifold.mWorldSpaceNormal, contact.Normal);
                std::lock_guard<std::mutex> lock(_contactMutex);
                _contacts.push_back(contact);
            }

            void OnContactRemoved(const JPH::SubShapeIDPair& pair) override
            {
                const BodyInfo* a = Find(ToHandle(pair.GetBody1ID()));
                const BodyInfo* b = Find(ToHandle(pair.GetBody2ID()));
                if (!a || !b || a->UserData == b->UserData)
                    return;
                PhysicsBackendContact contact = {};
                contact.UserDataA = a->UserData;
                contact.UserDataB = b->UserData;
                contact.Event = a->Sensor || b->Sensor ? PhysicsContactEvent::TriggerExit : PhysicsContactEvent::End;
                std::lock_guard<std::mutex> lock(_contactMutex);
                _contacts.push_back(contact);
            }

        private:
            struct Joint
            {
                JPH::Ref<JPH::TwoBodyConstraint> Constraint;
                PhysicsJointType Type = PhysicsJointType::Fixed;
                float BreakForce = 0.0f;
                // Added to the constraint's own angle or position to give the joint's.
                float Zero = 0.0f;
            };

            bool Ignores(uint32_t a, uint32_t b) const
            {
                const auto found = _ignored.find(a);
                return found != _ignored.end() && std::find(found->second.begin(), found->second.end(), b) != found->second.end();
            }

            // The impulse that kept the joint together in the last step.
            static float ForceOf(const Joint& joint)
            {
                switch (joint.Type)
                {
                case PhysicsJointType::Hinge:
                    return static_cast<const JPH::HingeConstraint*>(joint.Constraint.GetPtr())->GetTotalLambdaPosition().Length();
                case PhysicsJointType::Slider:
                {
                    const auto* slider = static_cast<const JPH::SliderConstraint*>(joint.Constraint.GetPtr());
                    const JPH::Vector<2> across = slider->GetTotalLambdaPosition();
                    return JPH::Vec3(across[0], across[1], slider->GetTotalLambdaPositionLimits()).Length();
                }
                case PhysicsJointType::Ball:
                    return static_cast<const JPH::SwingTwistConstraint*>(joint.Constraint.GetPtr())->GetTotalLambdaPosition().Length();
                case PhysicsJointType::Distance:
                    return std::fabs(static_cast<const JPH::DistanceConstraint*>(joint.Constraint.GetPtr())->GetTotalLambdaPosition());
                case PhysicsJointType::Custom:
                    return static_cast<const JPH::SixDOFConstraint*>(joint.Constraint.GetPtr())->GetTotalLambdaPosition().Length();
                default:
                    return static_cast<const JPH::FixedConstraint*>(joint.Constraint.GetPtr())->GetTotalLambdaPosition().Length();
                }
            }

            // Jolt wants a hinge's and a slider's limits around 0: for a range past it, body A's side moves to the middle of
            // the range, and zero gets the difference.
            static JPH::Ref<JPH::TwoBodyConstraintSettings> MakeJoint(const PhysicsJointDesc& desc, float& zero)
            {
                const JPH::RVec3 anchor(desc.Anchor[0], desc.Anchor[1], desc.Anchor[2]);
                const uint32_t index = desc.Axis % 3;
                const JPH::Vec3 axis = ToVec3(desc.Axes + index * 3);
                const JPH::Vec3 normal = ToVec3(desc.Axes + ((index + 1) % 3) * 3);
                float low = (std::min)(desc.Min, desc.Max);
                float high = (std::max)(desc.Min, desc.Max);
                if (desc.Limits != 0 && (low > 0.0f || high < 0.0f))
                    zero = 0.5f * (low + high);
                const float force = (std::max)(desc.MaxForce, 0.0f);
                switch (desc.Type)
                {
                case PhysicsJointType::Hinge:
                {
                    JPH::Ref<JPH::HingeConstraintSettings> hinge = new JPH::HingeConstraintSettings();
                    hinge->mPoint1 = hinge->mPoint2 = anchor;
                    hinge->mHingeAxis1 = hinge->mHingeAxis2 = axis;
                    hinge->mNormalAxis2 = normal;
                    hinge->mNormalAxis1 = JPH::Quat::sRotation(axis, JPH::DegreesToRadians(zero)) * normal;
                    if (desc.Limits != 0)
                    {
                        hinge->mLimitsMin = JPH::DegreesToRadians(std::clamp(low - zero, -180.0f, 0.0f));
                        hinge->mLimitsMax = JPH::DegreesToRadians(std::clamp(high - zero, 0.0f, 180.0f));
                    }
                    hinge->mMaxFrictionTorque = (std::max)(desc.Friction, 0.0f);
                    hinge->mMotorSettings.SetTorqueLimit(force);
                    return hinge.GetPtr();
                }
                case PhysicsJointType::Slider:
                {
                    JPH::Ref<JPH::SliderConstraintSettings> slider = new JPH::SliderConstraintSettings();
                    slider->mPoint2 = anchor;
                    slider->mPoint1 = anchor + JPH::RVec3(axis * zero);
                    slider->mSliderAxis1 = slider->mSliderAxis2 = axis;
                    slider->mNormalAxis1 = slider->mNormalAxis2 = normal;
                    if (desc.Limits != 0)
                    {
                        slider->mLimitsMin = (std::min)(low - zero, 0.0f);
                        slider->mLimitsMax = (std::max)(high - zero, 0.0f);
                    }
                    slider->mMaxFrictionForce = (std::max)(desc.Friction, 0.0f);
                    slider->mMotorSettings.SetForceLimit(force);
                    return slider.GetPtr();
                }
                case PhysicsJointType::Ball:
                {
                    zero = 0.0f;
                    JPH::Ref<JPH::SwingTwistConstraintSettings> ball = new JPH::SwingTwistConstraintSettings();
                    ball->mPosition1 = ball->mPosition2 = anchor;
                    ball->mTwistAxis1 = ball->mTwistAxis2 = axis;
                    ball->mPlaneAxis1 = ball->mPlaneAxis2 = normal;
                    ball->mNormalHalfConeAngle = ball->mPlaneHalfConeAngle = JPH::DegreesToRadians(std::clamp(desc.Swing, 0.0f, 180.0f));
                    ball->mTwistMinAngle = JPH::DegreesToRadians(std::clamp(low, -180.0f, 180.0f));
                    ball->mTwistMaxAngle = JPH::DegreesToRadians(std::clamp(high, -180.0f, 180.0f));
                    ball->mMaxFrictionTorque = (std::max)(desc.Friction, 0.0f);
                    return ball.GetPtr();
                }
                case PhysicsJointType::Distance:
                {
                    zero = 0.0f;
                    JPH::Ref<JPH::DistanceConstraintSettings> distance = new JPH::DistanceConstraintSettings();
                    distance->mPoint1 = JPH::RVec3(desc.AnchorA[0], desc.AnchorA[1], desc.AnchorA[2]);
                    distance->mPoint2 = anchor;
                    distance->mMinDistance = (std::max)(low, 0.0f);
                    distance->mMaxDistance = (std::max)(high, 0.0f);
                    if (desc.Frequency > 0.0f)
                        distance->mLimitsSpringSettings = JPH::SpringSettings(JPH::ESpringMode::FrequencyAndDamping, desc.Frequency, (std::max)(desc.Damping, 0.0f));
                    return distance.GetPtr();
                }
                case PhysicsJointType::Custom:
                {
                    zero = 0.0f;
                    JPH::Ref<JPH::SixDOFConstraintSettings> custom = new JPH::SixDOFConstraintSettings();
                    custom->mPosition1 = custom->mPosition2 = anchor;
                    custom->mAxisX1 = custom->mAxisX2 = ToVec3(desc.Axes);
                    custom->mAxisY1 = custom->mAxisY2 = ToVec3(desc.Axes + 3);
                    custom->mSwingType = JPH::ESwingType::Pyramid;
                    for (int i = 0; i < 6; ++i)
                    {
                        const auto which = static_cast<JPH::SixDOFConstraintSettings::EAxis>(i);
                        const float limit = i < 3 ? FLT_MAX : JPH::JPH_PI;
                        const float unit = i < 3 ? 1.0f : JPH::JPH_PI / 180.0f;
                        if (desc.Modes[i] == PhysicsAxisMode::Free)
                            custom->MakeFreeAxis(which);
                        else if (desc.Modes[i] == PhysicsAxisMode::Limited)
                            custom->SetLimitedAxis(which, std::clamp((std::min)(desc.AxisMin[i], desc.AxisMax[i]) * unit, -limit, limit),
                                std::clamp((std::max)(desc.AxisMin[i], desc.AxisMax[i]) * unit, -limit, limit));
                        else
                            custom->MakeFixedAxis(which);
                    }
                    return custom.GetPtr();
                }
                default:
                {
                    zero = 0.0f;
                    JPH::Ref<JPH::FixedConstraintSettings> fixed = new JPH::FixedConstraintSettings();
                    fixed->mAutoDetectPoint = true;
                    return fixed.GetPtr();
                }
                }
            }

            static void CombineSurfaces(const JPH::Body& body1, const JPH::Body& body2, const JPH::ContactManifold& manifold, JPH::ContactSettings& settings)
            {
                const JPH::PhysicsMaterial* m1 = body1.GetShape()->GetMaterial(manifold.mSubShapeID1);
                const JPH::PhysicsMaterial* m2 = body2.GetShape()->GetMaterial(manifold.mSubShapeID2);
                const JPH::PhysicsMaterial* fallback = JPH::PhysicsMaterial::sDefault.GetPtr();
                const SurfaceMaterial s1 = m1 && m1 != fallback ? *static_cast<const SurfaceMaterial*>(m1)
                    : SurfaceMaterial(body1.GetFriction(), body1.GetRestitution(), PhysicsCombineMode::Average, PhysicsCombineMode::Average);
                const SurfaceMaterial s2 = m2 && m2 != fallback ? *static_cast<const SurfaceMaterial*>(m2)
                    : SurfaceMaterial(body2.GetFriction(), body2.GetRestitution(), PhysicsCombineMode::Average, PhysicsCombineMode::Average);
                settings.mCombinedFriction = Combine(s1.Friction, s2.Friction, s1.FrictionCombine, s2.FrictionCombine);
                settings.mCombinedRestitution = Combine(s1.Restitution, s2.Restitution, s1.RestitutionCombine, s2.RestitutionCombine);
            }

            const SurfaceMaterial* MaterialFor(const PhysicsShapeDesc& desc)
            {
                for (const JPH::Ref<SurfaceMaterial>& material : _materials)
                    if (material->Friction == desc.Friction && material->Restitution == desc.Restitution
                        && material->FrictionCombine == desc.FrictionCombine && material->RestitutionCombine == desc.RestitutionCombine)
                        return material.GetPtr();
                _materials.push_back(new SurfaceMaterial(desc.Friction, desc.Restitution, desc.FrictionCombine, desc.RestitutionCombine));
                return _materials.back().GetPtr();
            }

            // The shape at the body's origin (Position/Rotation not applied).
            JPH::RefConst<JPH::Shape> MakeShape(const PhysicsShapeDesc& desc, bool dynamic)
            {
                const SurfaceMaterial* material = MaterialFor(desc);
                const float density = desc.Density > 0.0f ? desc.Density : 1000.0f;
                JPH::Ref<JPH::ShapeSettings> settings;
                switch (desc.Shape)
                {
                case PhysicsShapeType::Sphere:
                    settings = new JPH::SphereShapeSettings(desc.Radius, material);
                    break;
                case PhysicsShapeType::Capsule:
                    settings = new JPH::CapsuleShapeSettings(desc.HalfHeight, desc.Radius, material);
                    break;
                case PhysicsShapeType::Cylinder:
                    settings = new JPH::CylinderShapeSettings(desc.HalfHeight, desc.Radius,
                        (std::min)(JPH::cDefaultConvexRadius, 0.5f * (std::min)(desc.HalfHeight, desc.Radius)), material);
                    break;
                case PhysicsShapeType::ConvexHull:
                case PhysicsShapeType::Mesh:
                    return MakePointShape(desc, dynamic, material, density);
                default:
                {
                    const JPH::Vec3 halfExtents = ToVec3(desc.HalfExtents);
                    settings = new JPH::BoxShapeSettings(halfExtents, (std::min)(JPH::cDefaultConvexRadius, 0.5f * halfExtents.ReduceMin()), material);
                    break;
                }
                }
                static_cast<JPH::ConvexShapeSettings*>(settings.GetPtr())->SetDensity(density);
                const JPH::ShapeSettings::ShapeResult result = settings->Create();
                if (result.HasError())
                {
                    xg::Log(MessageType::Error, "[Physics] Can't make a shape: %s", result.GetError().c_str());
                    return nullptr;
                }
                return result.Get();
            }

            JPH::RefConst<JPH::Shape> MakePointShape(const PhysicsShapeDesc& desc, bool dynamic, const SurfaceMaterial* material, float density)
            {
                if (!desc.Points || desc.PointCount < 4)
                    return nullptr;
                bool mesh = desc.Shape == PhysicsShapeType::Mesh && desc.Indices && desc.TriangleCount > 0;
                if (mesh && dynamic)
                {
                    if (_warnedMeshKeys.insert(desc.ShapeKey).second)
                        xg::Log(MessageType::Warning, "[Physics] A triangle mesh collider can't move dynamically; using its convex hull");
                    mesh = false;
                }
                const uint64_t key = desc.ShapeKey == 0 ? 0 : desc.ShapeKey * 31u + reinterpret_cast<uintptr_t>(material) + (mesh ? 1u : 0u)
                    + static_cast<uint64_t>(std::bit_cast<uint32_t>(density)) * 0x9e37'79b9'7f4a'7c15ull;
                JPH::RefConst<JPH::Shape> base;
                if (key != 0)
                    if (auto found = _pointShapes.find(key); found != _pointShapes.end())
                        base = found->second;
                if (!base)
                {
                    JPH::ShapeSettings::ShapeResult result;
                    if (mesh)
                    {
                        JPH::VertexList vertices;
                        vertices.reserve(desc.PointCount);
                        for (uint32_t i = 0; i < desc.PointCount; ++i)
                            vertices.push_back(JPH::Float3(desc.Points[i * 3], desc.Points[i * 3 + 1], desc.Points[i * 3 + 2]));
                        JPH::IndexedTriangleList triangles;
                        triangles.reserve(desc.TriangleCount);
                        for (uint32_t t = 0; t < desc.TriangleCount; ++t)
                        {
                            const uint32_t* index = desc.Indices + t * 3;
                            if (index[0] < desc.PointCount && index[1] < desc.PointCount && index[2] < desc.PointCount)
                                triangles.push_back(JPH::IndexedTriangle(index[0], index[1], index[2], 0));
                        }
                        JPH::PhysicsMaterialList materials;
                        materials.push_back(material);
                        JPH::MeshShapeSettings settings(std::move(vertices), std::move(triangles), std::move(materials));
                        result = settings.Create();
                    }
                    else
                    {
                        JPH::Array<JPH::Vec3> points;
                        points.reserve(desc.PointCount);
                        for (uint32_t i = 0; i < desc.PointCount; ++i)
                            points.push_back(JPH::Vec3(desc.Points[i * 3], desc.Points[i * 3 + 1], desc.Points[i * 3 + 2]));
                        JPH::ConvexHullShapeSettings settings(points, JPH::cDefaultConvexRadius, material);
                        settings.SetDensity(density);
                        result = settings.Create();
                    }
                    if (result.HasError())
                    {
                        xg::Log(MessageType::Error, "[Physics] Can't make a %s shape: %s", mesh ? "mesh" : "convex hull", result.GetError().c_str());
                        return nullptr;
                    }
                    base = result.Get();
                    if (key != 0)
                        _pointShapes[key] = base;
                }
                const JPH::Vec3 scale = ToVec3(desc.Scale);
                if (scale.IsClose(JPH::Vec3::sOne(), 1e-8f) || scale.IsNearZero())
                    return base;
                return new JPH::ScaledShape(base, scale);
            }

            JPH::RefConst<JPH::Shape> MakePlacedShape(const PhysicsShapeDesc& desc, bool dynamic)
            {
                JPH::RefConst<JPH::Shape> shape = MakeShape(desc, dynamic);
                if (!shape)
                    return nullptr;
                const JPH::Vec3 offset = ToVec3(desc.Position);
                const JPH::Quat rotation = ToQuat(desc.Rotation).Normalized();
                if (offset.IsNearZero() && rotation.IsClose(JPH::Quat::sIdentity()))
                    return shape;
                return new JPH::RotatedTranslatedShape(offset, rotation, shape);
            }

            // The index in PhysicsBodyDesc::Shapes of the shape a ray hit, plus its body's ShapeBase.
            uint32_t ShapeIndexOf(const JPH::RayCastResult& result) const
            {
                const BodyInfo* info = Find(ToHandle(result.mBodyID));
                const uint32_t base = info ? info->ShapeBase : 0u;
                const JPH::BodyLockRead lock(_system->GetBodyLockInterface(), result.mBodyID);
                if (!lock.Succeeded() || lock.GetBody().GetShape()->GetSubType() != JPH::EShapeSubType::StaticCompound)
                    return base;
                const auto* compound = static_cast<const JPH::StaticCompoundShape*>(lock.GetBody().GetShape());
                JPH::SubShapeID rest;
                return base + compound->GetCompoundUserData(compound->GetSubShapeIndexFromID(result.mSubShapeID2, rest));
            }

            void FillHit(const JPH::RRayCast& cast, const JPH::RayCastResult& result, PhysicsBackendHit& hit) const
            {
                hit = {};
                const JPH::RVec3 point = cast.GetPointOnRay(result.mFraction);
                hit.Point[0] = static_cast<float>(point.GetX());
                hit.Point[1] = static_cast<float>(point.GetY());
                hit.Point[2] = static_cast<float>(point.GetZ());
                hit.Distance = result.mFraction * cast.mDirection.Length();
                hit.ShapeIndex = ShapeIndexOf(result);
                const JPH::BodyLockRead lock(_system->GetBodyLockInterface(), result.mBodyID);
                if (lock.Succeeded())
                {
                    hit.UserData = lock.GetBody().GetUserData();
                    FromVec3(lock.GetBody().GetWorldSpaceSurfaceNormal(result.mSubShapeID2, point), hit.Normal);
                }
            }

            struct BodyInfo
            {
                uint64_t UserData;
                bool Sensor;
                uint32_t ShapeBase;
            };

            const BodyInfo* Find(uint32_t handle) const
            {
                auto found = _info.find(handle);
                if (found != _info.end())
                    return &found->second;
                auto retired = _retired.find(handle);
                return retired != _retired.end() ? &retired->second : nullptr;
            }

            BroadPhaseLayers _broadPhase;
            ObjectVsBroadPhase _objectVsBroadPhase;
            LayerPairs _layerPairs;
            std::unique_ptr<JPH::TempAllocatorImpl> _temp;
            std::unique_ptr<JPH::JobSystem> _jobSystem;
            std::unique_ptr<JPH::PhysicsSystem> _system;
            std::unordered_map<uint32_t, BodyInfo> _info;
            std::unordered_map<uint32_t, BodyInfo> _retired;
            std::unordered_map<uint32_t, std::vector<uint32_t>> _ignored;
            std::unordered_map<uint32_t, Joint> _joints;
            std::vector<uint32_t> _broken;
            // Kinematic bodies moved for the next step only.
            std::vector<uint32_t> _moving;
            uint32_t _lastJoint = 0;
            std::vector<JPH::Ref<SurfaceMaterial>> _materials;
            std::unordered_map<uint64_t, JPH::RefConst<JPH::Shape>> _pointShapes;
            std::unordered_set<uint64_t> _warnedMeshKeys;
            std::mutex _contactMutex;
            std::vector<PhysicsBackendContact> _contacts;
            bool _reportedUpdateError = false;
        };
    }
}

XG_MODULE_EXPORT void XG_PhysicsSetLogger(xg::Logger* logger)
{
    xg::SetLogger(logger);
    xg::SetLogModule("root");
}

XG_MODULE_EXPORT xg::PhysicsBackend* XG_CreatePhysicsBackend(xg::JobSystem* jobs)
{
    return new xg::JoltBackend(jobs);
}

XG_MODULE_EXPORT void XG_DestroyPhysicsBackend(xg::PhysicsBackend* backend)
{
    delete backend;
}
