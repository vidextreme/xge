// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstddef>
#include <cstdint>
#include "xgBase.h"
#include "xgPhysics.h"

namespace xg
{
    class JobSystem;
    class Logger;

    // What a physics backend module (EngineConfig.PhysicsModule) implements for the engine's
    // PhysicsSystem. Only C types cross: poses are float triples and xyzw quaternions in world space, bodies are
    // backend ids (0 = none) carrying the engine's 64-bit user value. Called on the main thread only; a backend may use
    // the engine's job workers inside Step. New virtuals are appended.
    // One shape of a body. Dimensions already carry the actor's world scale; Position and Rotation (xyzw) place the
    // shape in the body. ConvexHull and Mesh shapes read Points (xyz floats, PointCount of them; Scale applies) and, for
    // Mesh, Indices (3 per triangle); ShapeKey (non-zero) lets the backend reuse a cooked shape for the same points.
    struct PhysicsShapeDesc
    {
        PhysicsShapeType Shape;
        float Density;
        float HalfExtents[3];
        float Radius;
        float HalfHeight;
        float Position[3];
        float Rotation[4];
        float Scale[3];
        float Friction;
        float Restitution;
        PhysicsCombineMode FrictionCombine;
        PhysicsCombineMode RestitutionCombine;
        const float* Points;
        const uint32_t* Indices;
        uint32_t PointCount;
        uint32_t TriangleCount;
        uint64_t ShapeKey;
    };

    struct PhysicsBodyDesc
    {
        uint32_t Size;
        PhysicsMotionType MotionType;
        RigidBodyFlags BodyFlags;
        PhysicsShapeType Shape;
        ColliderFlags ShapeFlags;
        uint32_t Layer;
        // Shape dimensions with the actor's world scale already applied; ShapeOffset is local to the body.
        float HalfExtents[3];
        float Radius;
        float HalfHeight;
        float ShapeOffset[3];
        float Position[3];
        float Rotation[4];
        float Mass;
        float LinearDamping;
        float AngularDamping;
        float GravityFactor;
        float Friction;
        float Restitution;
        float Density;
        uint32_t Reserved;
        uint64_t UserData;
        // Size >= PhysicsBodyDescShapesSize: the body's shapes (one or more, a compound when more). Without them the
        // single shape above is used.
        const PhysicsShapeDesc* Shapes;
        uint32_t ShapeCount;
        // Added to the shape indices ray hits report (PhysicsBackendHit::ShapeIndex), to tell an actor's bodies apart.
        uint32_t ShapeBase;
    };

    inline constexpr uint32_t PhysicsBodyDescLegacySize = static_cast<uint32_t>(offsetof(PhysicsBodyDesc, Shapes));
    inline constexpr uint32_t PhysicsBodyDescShapesSize = static_cast<uint32_t>(sizeof(PhysicsBodyDesc));

    struct PhysicsBackendHit
    {
        uint64_t UserData;
        float Point[3];
        float Normal[3];
        float Distance;
        // The hit shape's index in PhysicsBodyDesc::Shapes, plus the body's ShapeBase.
        uint32_t ShapeIndex;
    };

    struct PhysicsBackendContact
    {
        uint64_t UserDataA;
        uint64_t UserDataB;
        PhysicsContactEvent Event;
        float Point[3];
        float Normal[3];
        uint32_t Reserved;
    };

    // A joint between two bodies at their current poses, which are its zero: limits and motor targets are measured from
    // them, in degrees (metres for a Slider, a Distance and the moves of a Custom joint). Anchors and axes are in world
    // space.
    struct PhysicsJointDesc
    {
        uint32_t Size;
        PhysicsJointType Type;
        uint32_t BodyA;
        uint32_t BodyB;
        // Distance measures from AnchorA (on body A) to Anchor (on body B); the others only use Anchor.
        float AnchorA[3];
        float Anchor[3];
        // The X, Y and Z axes (unit length); Axis picks the one a Hinge turns around, a Slider moves along or a Ball twists
        // around.
        float Axes[9];
        uint32_t Axis;
        // Hinge and Slider: Min and Max count. Ball (twist) and Distance always use them.
        uint32_t Limits;
        float Min;
        float Max;
        PhysicsMotorMode Motor;
        float Target;
        // The motor's: newtons, or newton-metres for a Hinge.
        float MaxForce;
        float Friction;
        // Ball: how far it swings from the twist axis.
        float Swing;
        // Distance: the limits spring back when Frequency (Hz) is above 0.
        float Frequency;
        float Damping;
        // Newtons; 0 never breaks.
        float BreakForce;
        // Custom: move X, Y, Z, then turn X, Y, Z.
        PhysicsAxisMode Modes[6];
        float AxisMin[6];
        float AxisMax[6];
    };

    class PhysicsBackend
    {
    public:
        virtual ~PhysicsBackend() = default;

        virtual const char* GetName() const = 0;

        virtual uint32_t CreateBody(const PhysicsBodyDesc* desc) = 0;
        virtual void DestroyBody(uint32_t body) = 0;
        // Teleports the body (velocity kept). Wakes a dynamic body.
        virtual void SetBodyPose(uint32_t body, const float* position, const float* rotation) = 0;
        // Kinematic bodies: reaches the pose by the end of the next step of dt seconds, pushing what's in the way.
        virtual void MoveKinematic(uint32_t body, const float* position, const float* rotation, float dt) = 0;
        virtual bool GetBodyPose(uint32_t body, float* position, float* rotation) const = 0;
        virtual bool IsBodyActive(uint32_t body) const = 0;

        virtual void AddForce(uint32_t body, const float* force, PhysicsForceMode mode) = 0;
        virtual void AddTorque(uint32_t body, const float* torque, PhysicsForceMode mode) = 0;
        virtual void SetLinearVelocity(uint32_t body, const float* velocity) = 0;
        virtual void GetLinearVelocity(uint32_t body, float* velocity) const = 0;
        virtual void SetAngularVelocity(uint32_t body, const float* velocity) = 0;
        virtual void GetAngularVelocity(uint32_t body, float* velocity) const = 0;

        virtual void SetGravity(const float* xyz) = 0;
        virtual void SetLayerCollision(uint32_t a, uint32_t b, bool collide) = 0;

        // Call after adding many bodies at once (before the next step).
        virtual void OptimizeBroadPhase() = 0;
        virtual void Step(float dt) = 0;

        // ray = direction * maxDistance; layerMask has one bit per layer. Triggers are ignored.
        virtual bool RayCast(const float* origin, const float* ray, uint32_t layerMask, PhysicsBackendHit* hit) const = 0;
        virtual int32_t OverlapSphere(const float* center, float radius, uint32_t layerMask, uint64_t* out, int32_t capacity) const = 0;

        // Moves the events raised since the last call into out (up to capacity, the rest stay) and returns how many.
        virtual int32_t DrainContacts(PhysicsBackendContact* out, int32_t capacity) = 0;

        virtual int32_t GetBodyCount() const = 0;
        virtual int32_t GetActiveBodyCount() const = 0;

        virtual void SetSolverSteps(uint32_t velocitySteps, uint32_t positionSteps, bool allowSleep) = 0;

        // Every shape the ray enters, nearest first, once per shape of a body: writes up to capacity and returns the
        // total count. ray and layerMask as in RayCast; triggers are ignored.
        virtual int32_t RayCastAll(const float* origin, const float* ray, uint32_t layerMask, PhysicsBackendHit* out, int32_t capacity) const = 0;

        // A kinematic body without a shape, to hold joints where nothing else does. Destroyed with DestroyBody.
        virtual uint32_t CreateAnchor(const float* position, const float* rotation) = 0;
        // Returns 0 when it can't be made. Destroy a body's joints before the body.
        virtual uint32_t CreateJoint(const PhysicsJointDesc* desc) = 0;
        virtual void DestroyJoint(uint32_t joint) = 0;
        // Hinge and Slider; false for the others. Target as in PhysicsJointDesc.
        virtual bool SetJointMotor(uint32_t joint, PhysicsMotorMode mode, float target) = 0;
        // Moves the joints that broke since the last call into out (up to capacity, the rest stay) and returns how many. A
        // broken joint does nothing until it is destroyed.
        virtual int32_t DrainBrokenJoints(uint32_t* out, int32_t capacity) = 0;
        // Two bodies that never touch, whatever their layers. Bodies with the same user value never raise contact events
        // between them, and a trigger never reports them.
        virtual void IgnoreCollision(uint32_t a, uint32_t b) = 0;
    };

    XG_DECLARE_MODULE_FUNCTION(XG_CreatePhysicsBackend, PhysicsBackend*, JobSystem*);
    XG_DECLARE_MODULE_FUNCTION(XG_DestroyPhysicsBackend, void, PhysicsBackend*);
    // Optional: backend modules link their own xgBase, so the engine hands them its logger before XG_CreatePhysicsBackend.
    XG_DECLARE_MODULE_FUNCTION(XG_PhysicsSetLogger, void, Logger*);
}
