// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgComponentData.h"
#include "xgResources.h"

namespace xg
{
    XG_ENUM()
    enum class PhysicsMotionType : uint32_t
    {
        // Moved by the simulation: gravity, forces and contacts.
        Dynamic = 0,
        // Moved by its transform (gameplay or animation); pushes dynamic bodies but isn't pushed back.
        Kinematic = 1,
        // Never moves; the cheapest body. A collider without a rigid body is static too.
        Static = 2,
    };

    XG_ENUM(flags)
    enum class RigidBodyFlags : uint32_t
    {
        None = 0,
        // Continuous collision detection, for fast and small bodies that could pass through thin walls.
        ContinuousCollision = 1u << 0,
        // The body never goes to sleep.
        NoSleep = 1u << 1,
        LockRotationX = 1u << 2,
        LockRotationY = 1u << 3,
        LockRotationZ = 1u << 4,
        // The body is removed from the simulation while set.
        Disabled = 1u << 5,
    };

    // The shapes a physics backend builds (PhysicsShapeDesc::Shape).
    XG_ENUM()
    enum class PhysicsShapeType : uint32_t
    {
        Box = 0,
        Sphere = 1,
        Capsule = 2,
        Cylinder = 3,
        ConvexHull = 4,
        Mesh = 5,
    };

    XG_ENUM()
    enum class ColliderPrimitive : uint32_t
    {
        // Size is the full extent on each axis.
        Box = 0,
        // Radius.
        Sphere = 1,
        // Radius and Height (the full height along the actor's Y, end caps included).
        Capsule = 2,
        // Radius and Height (along the actor's Y).
        Cylinder = 3,
    };

    XG_ENUM()
    enum class ColliderMeshMode : uint32_t
    {
        // The convex hull cooked from the model; works on any body.
        ConvexHull = 0,
        // The model's triangles; static and kinematic bodies only (a dynamic body uses the convex hull).
        TriangleMesh = 1,
    };

    // How the friction or restitution of two touching colliders combine. When the two differ, the later one in this
    // list wins.
    XG_ENUM()
    enum class PhysicsCombineMode : uint32_t
    {
        Average = 0,
        Minimum = 1,
        Multiply = 2,
        Maximum = 3,
    };

    XG_ENUM(flags)
    enum class ColliderFlags : uint32_t
    {
        None = 0,
        // Reports overlaps (trigger enter and exit) without colliding.
        Trigger = 1u << 0,
    };

    // How an archetype's Jointer lets its element move against its parent.
    XG_ENUM()
    enum class PhysicsJointType : uint32_t
    {
        Fixed = 0,
        // Turns around one axis.
        Hinge = 1,
        // Moves along one axis.
        Slider = 2,
        // Swings and twists around a point.
        Ball = 3,
        // Keeps a distance, stiff or springy.
        Distance = 4,
        // Locks, limits or frees each of the six axes.
        Custom = 5,
    };

    XG_ENUM()
    enum class PhysicsMotorMode : uint32_t
    {
        Off = 0,
        // Target is a speed (degrees or metres per second).
        Velocity = 1,
        // Target is a position (degrees or metres from the authored pose).
        Position = 2,
    };

    XG_ENUM()
    enum class PhysicsAxisMode : uint32_t
    {
        Locked = 0,
        Limited = 1,
        Free = 2,
    };

    // Physical properties of an actor's body; its shape comes from the actor's ColliderShape and ColliderMesh. Mass 0
    // derives the mass from the colliders' volume and their physics materials' density. Lives in the "xg.RigidBody" pool.
    XG_SERIALIZABLE(managed, key = "xg.RigidBody")
    struct RigidBodyData
    {
        PhysicsMotionType MotionType;
        RigidBodyFlags Flags;
        XG_FIELD(min = 0, max = 100000, notch = "kg", tooltip = "0 = from the colliders' volume and material density.")
        float Mass;
        XG_FIELD(min = 0, max = 100, notch = "1/s", tooltip = "How fast linear velocity fades, per second.")
        float LinearDamping;
        XG_FIELD(min = 0, max = 100, notch = "1/s", tooltip = "How fast angular velocity fades, per second.")
        float AngularDamping;
        XG_FIELD(min = -10, max = 10, notch = "×g", tooltip = "Multiplies gravity for this body (0 = floats).")
        float GravityFactor;
        XG_FIELD(hide)
        uint32_t Reserved[2];
    };
    static_assert(sizeof(RigidBodyData) == 32, "RigidBodyData is mirrored in managed code");

    inline constexpr const char* RigidBodyDataKey = "xg.RigidBody";

    // A primitive collision shape, placed at Center and turned by Rotation (Euler degrees, local to the actor) and
    // scaled by the actor's world scale. How the surface behaves (friction, bounce, density) comes from Material, a
    // physics material asset; without one, the project's default material, then built-in values. Layer picks the
    // collision layer (0..31). An actor's ColliderShape and ColliderMesh make one body: static without a RigidBody;
    // its layer and trigger flag come from the ColliderShape when it has both. Lives in the "xg.ColliderShape" pool.
    XG_SERIALIZABLE(managed, key = "xg.ColliderShape")
    struct ColliderShapeData
    {
        ColliderPrimitive Shape;
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "Box: the full extent on each axis, in metres.")
        float Size[4];
        XG_FIELD(min = 0, max = 10000, notch = "m", tooltip = "Sphere, Capsule and Cylinder.")
        float Radius;
        XG_FIELD(min = 0, max = 10000, notch = "m", tooltip = "Capsule and Cylinder: the full height along Y, end caps included.")
        float Height;
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "Offset from the actor, in metres.")
        float Center[4];
        XG_FIELD(type = Vector3, notch = "x°,y°,z°", tooltip = "Euler angles in degrees, local to the actor.")
        float Rotation[4];
        XG_FIELD(hide)
        uint32_t Padding;
        XG_FIELD(type = AssetReference, asset = physicsmaterial, tooltip = "Friction, bounce and density. None = the project's default material.")
        ResourceGUID Material;
        XG_FIELD(min = 0, max = 31, attr = PhysicsLayer)
        uint32_t Layer;
        ColliderFlags Flags;
        XG_FIELD(hide)
        uint32_t Reserved[2];
    };
    static_assert(sizeof(ColliderShapeData) == 96, "ColliderShapeData is mirrored in managed code");

    inline constexpr const char* ColliderShapeDataKey = "xg.ColliderShape";

    // A collision shape cooked from a model (turn on Collision in its import settings): its convex hull or its
    // triangles, placed at Center and turned by Rotation (Euler degrees) and scaled by the actor's world scale.
    // MeshItem picks one mesh's collision item (zero = the whole model). Material and Layer work as on ColliderShape.
    // Lives in the "xg.ColliderMesh" pool.
    XG_SERIALIZABLE(managed, key = "xg.ColliderMesh")
    struct ColliderMeshData
    {
        ColliderMeshMode Mode;
        XG_FIELD(hide)
        uint32_t Padding;
        XG_FIELD(type = AssetReference, asset = mesh, attr = CollisionMesh, tooltip = "A model with Collision turned on in its import settings.")
        ResourceGUID Mesh;
        XG_FIELD(attr = CollisionItem, tooltip = "Whole Model, or one mesh of the model with its own collision.")
        ResourceGUID MeshItem;
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "Offset from the actor, in metres.")
        float Center[4];
        XG_FIELD(type = Vector3, notch = "x°,y°,z°", tooltip = "Euler angles in degrees, local to the actor.")
        float Rotation[4];
        XG_FIELD(type = AssetReference, asset = physicsmaterial, tooltip = "Friction, bounce and density. None = the project's default material.")
        ResourceGUID Material;
        XG_FIELD(min = 0, max = 31, attr = PhysicsLayer)
        uint32_t Layer;
        ColliderFlags Flags;
        XG_FIELD(hide)
        uint32_t Reserved[2];
    };
    static_assert(sizeof(ColliderMeshData) == 104, "ColliderMeshData is mirrored in managed code");

    inline constexpr const char* ColliderMeshDataKey = "xg.ColliderMesh";

    inline constexpr uint32_t PhysicsLayerCount = 32;

    XG_ENUM()
    enum class PhysicsZoneShape : uint32_t
    {
        // Everywhere.
        Global = 0,
        // Size is the full extent on each axis, turned with the actor.
        Box = 1,
        // Size X is the diameter.
        Sphere = 2,
    };

    XG_ENUM(flags)
    enum class PhysicsZoneFlags : uint32_t
    {
        None = 0,
        // Gravity replaces the world's gravity inside the zone.
        OverrideGravity = 1u << 0,
        // Gravity pulls toward the zone's centre with the strength of Gravity's length (planets).
        PointGravity = 1u << 1,
    };

    // A region that changes how dynamic bodies move inside it: gravity, drag and wind (an acceleration). Zones blend
    // like render volumes: lowest Priority first, each by Weight times its influence (1 inside, fading to 0 over
    // BlendDistance outside). LayerMask picks the collider layers it affects (0 = every layer). Lives in the
    // "xg.PhysicsZone" pool.
    XG_SERIALIZABLE(managed, key = "xg.PhysicsZone")
    struct PhysicsZoneData
    {
        PhysicsZoneShape Shape;
        PhysicsZoneFlags Flags;
        int32_t Priority;
        XG_FIELD(min = 0, max = 1)
        float Weight;
        XG_FIELD(min = 0, max = 1000, notch = "m", tooltip = "How far outside the zone its effect fades to nothing.")
        float BlendDistance;
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "Box: the full extent on each axis, in metres. Sphere: x is the diameter.")
        float Size[4];
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "In m/s². With Point Gravity, its length is the pull toward the centre.")
        float Gravity[4];
        XG_FIELD(min = 0, max = 100, notch = "1/s", tooltip = "How fast linear velocity fades inside the zone, per second.")
        float LinearDrag;
        XG_FIELD(min = 0, max = 100, notch = "1/s", tooltip = "How fast angular velocity fades inside the zone, per second.")
        float AngularDrag;
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "An acceleration in m/s², whatever the body's mass.")
        float Wind[4];
        XG_FIELD(tooltip = "One bit per collider layer it affects; 0 = every layer.")
        uint32_t LayerMask;
        XG_FIELD(hide)
        uint32_t Reserved[4];
    };
    static_assert(sizeof(PhysicsZoneData) == 96, "PhysicsZoneData is mirrored in managed code");

    inline constexpr const char* PhysicsZoneDataKey = "xg.PhysicsZone";

    inline constexpr const char* CollisionResourceType = "collision";

    // Collision cooked from a model (.xdc): a convex hull and, in mesh mode, a triangle mesh, in model space. Mode is
    // 1 (convex) or 2 (mesh). Pointers stay valid while the resource is held.
    struct CollisionInfo
    {
        const float* HullPoints;
        const uint32_t* HullTriangles;
        const float* MeshVertices;
        const uint32_t* MeshIndices;
        uint32_t HullPointCount;
        uint32_t HullTriangleCount;
        uint32_t MeshVertexCount;
        uint32_t MeshTriangleCount;
        uint32_t Mode;
        uint32_t Reserved;
        float BoundsMin[3];
        float BoundsMax[3];
    };

    // The project's physics settings (the editor's ProjectSettings/Physics.json, the player's "PhysicsSettings" config
    // table), applied with PhysicsSystem::ApplySettings. CollisionMatrix has one mask per layer, one bit per layer it
    // collides with. DefaultMaterial is the physics material of colliders without one (zero = built-in values).
    XG_SERIALIZABLE(managed)
    struct PhysicsSettings
    {
        XG_FIELD(suffix = XYZ)
        float Gravity[3];
        XG_FIELD(min = 1, max = 64)
        uint32_t VelocitySteps;
        XG_FIELD(min = 1, max = 64)
        uint32_t PositionSteps;
        uint32_t AllowSleep;
        XG_FIELD(type = AssetReference, asset = physicsmaterial)
        ResourceGUID DefaultMaterial;
        XG_FIELD(hide)
        uint32_t CollisionMatrix[PhysicsLayerCount];
    };
    static_assert(sizeof(PhysicsSettings) == 168, "PhysicsSettings is mirrored in managed code");

    inline PhysicsSettings DefaultPhysicsSettings()
    {
        PhysicsSettings settings = {};
        settings.Gravity[1] = -9.81f;
        settings.VelocitySteps = 10;
        settings.PositionSteps = 2;
        settings.AllowSleep = 1;
        for (uint32_t& mask : settings.CollisionMatrix)
            mask = ~0u;
        return settings;
    }

    enum class PhysicsForceMode : uint32_t
    {
        // Applied over the next fixed step (newtons, or newton-metres for torque).
        Force = 0,
        // Applied at once (newton-seconds).
        Impulse = 1,
        // Applied over the next fixed step regardless of mass (m/s^2, or rad/s^2 for torque).
        Acceleration = 2,
    };

    // The share of sound energy (low, mid, high) that gets through a collider without a physics material.
    inline constexpr float GenericTransmission[3] = { 0.1f, 0.05f, 0.03f };

    // Which of an actor's colliders a ray hit.
    XG_ENUM()
    enum class PhysicsColliderKind : uint32_t
    {
        // The actor's ColliderShape.
        Shape = 0,
        // The actor's ColliderMesh.
        Mesh = 1,
        // This and every value above: a collider of the actor's archetype (PhysicsSystem::GetHitElement names its Object).
        Element = 2,
    };

    // A collider of a placed archetype and where its Object is now, for drawing it.
    struct ArchetypeColliderInfo
    {
        // Row-major, row vectors.
        float World[16];
        uint32_t Shape;
        int32_t Body;
        int32_t Object;
        uint32_t Trigger;
        float Size[3];
        float Radius;
        float Height;
        float Center[3];
        float Rotation[3];
        // Whether its body is Dynamic (a triangle mesh collides as its hull then).
        uint32_t Dynamic;
        ResourceGUID Mesh;
        ResourceGUID MeshItem;
    };
    static_assert(sizeof(ArchetypeColliderInfo) == 160, "ArchetypeColliderInfo is mirrored in managed code");

    // A ray or shape cast result. Point and Normal are in world space.
    struct PhysicsHit
    {
        ActorID Actor;
        float Point[3];
        float Normal[3];
        float Distance;
        PhysicsColliderKind Collider;
    };
    static_assert(sizeof(PhysicsHit) == 40, "PhysicsHit is mirrored in managed code");

    enum class PhysicsContactEvent : uint32_t
    {
        Begin = 0,
        End = 1,
        TriggerEnter = 2,
        TriggerExit = 3,
        // A Jointer of an archetype broke: A and B are the placed actor, Element its Object.
        JointBreak = 4,
    };

    // A contact or trigger event of this frame's fixed steps. Point and Normal (from A to B) are zero for End and
    // TriggerExit.
    struct PhysicsContact
    {
        ActorID A;
        ActorID B;
        PhysicsContactEvent Event;
        float Point[3];
        float Normal[3];
        // JointBreak only (PhysicsSystem::GetElementName).
        uint32_t Element;
    };
    static_assert(sizeof(PhysicsContact) == 48, "PhysicsContact is mirrored in managed code");

    // The engine's physics: one world made from the "xg.RigidBody", "xg.ColliderShape" and "xg.ColliderMesh" pools, stepped at the fixed update
    // rate while actor updates run (play mode in the editor). The simulation comes from the backend module named by
    // EngineConfig.PhysicsModule; without one, IsAvailable is false, queries miss and the rest does nothing. Body poses
    // follow the actors' world transforms: static and kinematic bodies are moved to them, dynamic bodies write theirs
    // back (and are teleported when gameplay moves them). Main thread only.
    class PhysicsSystem : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(PhysicsSystem)

    public:
        virtual ~PhysicsSystem() = default;

        virtual bool IsAvailable() const = 0;
        // "" without a backend.
        virtual const char* GetBackendName() const = 0;
        virtual DataTypeID GetRigidBodyType() const = 0;
        virtual DataTypeID GetColliderShapeType() const = 0;
        virtual DataTypeID GetColliderMeshType() const = 0;

        virtual void SetGravity(const float* xyz) = 0;
        virtual void GetGravity(float* xyz) const = 0;
        virtual void SetLayerCollision(uint32_t a, uint32_t b, bool collide) = 0;
        virtual bool GetLayerCollision(uint32_t a, uint32_t b) const = 0;

        // direction need not be normalized. Triggers are ignored. layerMask has one bit per layer.
        virtual bool RayCast(const float* origin, const float* direction, float maxDistance, uint32_t layerMask, PhysicsHit* hit) = 0;
        // Writes up to capacity actors whose bodies overlap the sphere and returns the total count.
        virtual int32_t OverlapSphere(const float* center, float radius, uint32_t layerMask, ActorID* out, int32_t capacity) = 0;

        // Dynamic bodies only; false for an actor without one.
        virtual bool AddForce(ActorID actor, const float* force, PhysicsForceMode mode) = 0;
        virtual bool AddTorque(ActorID actor, const float* torque, PhysicsForceMode mode) = 0;
        virtual bool SetLinearVelocity(ActorID actor, const float* velocity) = 0;
        virtual bool GetLinearVelocity(ActorID actor, float* velocity) = 0;
        virtual bool SetAngularVelocity(ActorID actor, const float* velocity) = 0;
        virtual bool GetAngularVelocity(ActorID actor, float* velocity) = 0;
        // Moves the body to the actor's current world transform now, keeping its velocity.
        virtual bool Teleport(ActorID actor) = 0;

        // This frame's contact and trigger events: writes up to capacity and returns the total count.
        virtual int32_t ReadContacts(PhysicsContact* out, int32_t capacity) const = 0;

        // Destroys every body; they are made again from the pools before the next step (velocities start at zero).
        virtual void ResetWorld() = 0;

        virtual int32_t GetBodyCount() const = 0;
        virtual int32_t GetActiveBodyCount() const = 0;
        // Fixed steps run last frame and the time they took.
        virtual int32_t GetLastStepCount() const = 0;
        virtual float GetLastStepMs() const = 0;

        // Gravity, solver steps, sleeping, the default material and the layer matrix in one call.
        virtual void ApplySettings(const PhysicsSettings* settings) = 0;
        virtual void GetSettings(PhysicsSettings* settings) const = 0;

        virtual DataTypeID GetZoneType() const = 0;
        // The gravity a body on layer would feel at position (world gravity blended with the zones), xyz.
        virtual void GetGravityAt(const float* position, uint32_t layer, float* gravity) = 0;
        // The cooked collision of a model item (zero item = the whole model) as the physics system holds it; false while
        // it isn't loaded. The pointers stay valid until the next fixed step.
        virtual bool GetCollision(const ResourceGUID* model, const ResourceGUID* item, CollisionInfo* info) = 0;

        // Every collider the ray enters, nearest first, once per collider: writes up to capacity and returns the total
        // count. Triggers are ignored. layerMask has one bit per layer.
        virtual int32_t RayCastAll(const float* origin, const float* direction, float maxDistance, uint32_t layerMask, PhysicsHit* out, int32_t capacity) = 0;

        // The share of sound energy per band (low, mid, high; 0..1) that gets through an actor's collider, from its physics
        // material, else the project's default one, else GenericTransmission. False for a collider that isn't simulated.
        virtual bool GetTransmission(ActorID actor, PhysicsColliderKind collider, float* transmission) const = 0;

        // The Object of the actor's archetype that a hit's collider belongs to; "" when it's one of the actor's own
        // colliders. Valid until the next fixed step.
        virtual const char* GetHitElement(ActorID actor, PhysicsColliderKind collider) const = 0;
        // The Object a JointBreak event is about.
        virtual const char* GetElementName(ActorID actor, int32_t element) const = 0;
        // Drives the Hinge or Slider of an Object of the actor's archetype: degrees (or metres) a second for Velocity, an
        // angle (or a distance) for Position. False when it has no such joint.
        virtual bool SetJointMotor(ActorID actor, const char* element, PhysicsMotorMode mode, float target) = 0;
        // The colliders of the actor's archetype, by body. Writes up to capacity and returns how many there are.
        virtual int32_t GetArchetypeColliders(ActorID actor, ArchetypeColliderInfo* out, int32_t capacity) const = 0;

        // Simulations: one archetype each, in a physics world of its own that no scene, ray or contact sees, with this
        // system's settings (the Archetype Editor's Simulate). Objects are numbered as in the .xdo, matrices are world ones.
        // 0 without a backend.
        virtual uint32_t CreateSimulation() = 0;
        virtual void DestroySimulation(uint32_t simulation) = 0;
        // Reads a built .xdo from memory. On a later call the bodies keep the poses and speeds they have, by Object.
        virtual bool SetSimulationArchetype(uint32_t simulation, const void* data, uint64_t size) = 0;
        // A floor with its top at height. Call it after the archetype.
        virtual void SetSimulationGround(uint32_t simulation, bool on, float height) = 0;
        // The actors that stand for the placed actor and for each Object (0 = none): forces, velocities and motors set on
        // them reach the simulation.
        virtual void SetSimulationActors(uint32_t simulation, ActorID root, const ActorID* objects, int32_t count) = 0;
        // Moves the Kinematic body an Object stands for, by the end of a step of dt seconds (0 = at once). False for an
        // Object that isn't a script's to move.
        virtual bool SetSimulationObject(uint32_t simulation, int32_t object, const float* world, float dt) = 0;
        virtual void StepSimulation(uint32_t simulation, float dt) = 0;
        virtual bool GetSimulationObject(uint32_t simulation, int32_t object, float* world) const = 0;
        // Takes hold of the Dynamic body a ray hits first; returns its Object and the point, -1 for none.
        virtual int32_t GrabSimulation(uint32_t simulation, const float* origin, const float* ray, float* point) = 0;
        // Where the held point is pulled to; null lets go.
        virtual void MoveSimulationGrab(uint32_t simulation, const float* target) = 0;

        // Before drawing: shows the actors of dynamic bodies alpha (0..1) of the way from their second last fixed step to
        // the last one. The next frame's fixed update starts from where they really are.
        virtual void Smooth(float alpha) = 0;
    };
}
