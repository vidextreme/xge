// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests for the bodies and joints of placed archetypes, through the physics system and the Jolt backend.

#include <algorithm>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>
#include "SceneRig.h"
#include "Verify.h"
#include "xgArchetypeDriver.h"
#include "xgChunkFile.h"
#include "xgComponentData.h"
#include "xgPhysics.h"
#include "xgSceneDriver.h"

using namespace xg;
using verify::SceneRig;

namespace
{
    constexpr uint32_t AllLayers = ~0u;

    class Bytes
    {
    public:
        template<typename T>
        Bytes& Add(const T& value)
        {
            const auto* bytes = reinterpret_cast<const char*>(&value);
            Data.insert(Data.end(), bytes, bytes + sizeof(T));
            return *this;
        }

        void Chunk(uint32_t tag, const Bytes& body)
        {
            const uint64_t padded = (body.Data.size() + 7u) & ~7ull;
            Add(ChunkHeader{ tag, 0, padded, 0 });
            Data.insert(Data.end(), body.Data.begin(), body.Data.end());
            Data.resize(Data.size() + static_cast<size_t>(padded) - body.Data.size());
        }

        std::vector<char> Data;
    };

    struct JointSpec
    {
        PhysicsJointType Type = PhysicsJointType::Hinge;
        int32_t BodyA = -1;
        int32_t BodyB = 0;
        int32_t Node = 0;
        uint32_t Flags = 0;
        uint32_t Axis = 1;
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
        uint32_t Reserved = 0;
    };
    static_assert(sizeof(JointSpec) == 152);

    // A built archetype as the asset pipeline writes it.
    class ArchetypeFile
    {
    public:
        int32_t Node(const char* name, int32_t parent, float x, float y, float z, int32_t follows)
        {
            const float baked[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x, y, z, 1 };
            const TransformData pose = IdentityTransformData();
            _nodes.Add(ResourceGUID{ 7, static_cast<uint64_t>(_nodeCount) + 1 }).Add(parent).Add(0u).Add(0u).Add(static_cast<uint32_t>(_names.Data.size()))
                .Add(0u).Add(-1).Add(ResourceGUID{}).Add(ResourceGUID{}).Add(0ull).Add(baked).Add(pose);
            _names.Data.insert(_names.Data.end(), name, name + std::strlen(name) + 1);
            _follows.push_back(follows);
            return _nodeCount++;
        }

        void Body(PhysicsMotionType motion, int32_t node, bool movesActor = false)
        {
            _bodies.Add(motion).Add(0u).Add(node).Add(movesActor ? 1u : 0u);
            ++_bodyCount;
        }

        void Box(int32_t body, int32_t node, float x, float y, float z, float mass = 0.0f, bool trigger = false)
        {
            const float zero[3] = {};
            _colliders.Add(body).Add(node).Add(PhysicsShapeType::Box).Add(trigger ? 1u : 0u).Add(x).Add(y).Add(z).Add(0.0f).Add(0.0f).Add(zero).Add(zero)
                .Add(mass).Add(ResourceGUID{}).Add(ResourceGUID{}).Add(ResourceGUID{});
            ++_colliderCount;
        }

        void Joint(const JointSpec& joint)
        {
            _joints.Add(joint);
            ++_jointCount;
        }

        std::vector<char> Pack(const ResourceGUID& guid) const
        {
            Bytes header;
            header.Add(2u).Add(_nodeCount).Add(0u).Add(0u);
            Bytes physics;
            physics.Add(1u).Add(_bodyCount).Add(_colliderCount).Add(_jointCount);
            for (const Bytes* part : { &_bodies, &_colliders, &_joints })
                physics.Data.insert(physics.Data.end(), part->Data.begin(), part->Data.end());
            for (const int32_t follows : _follows)
                physics.Add(follows);
            Bytes chunks;
            chunks.Chunk(MakeChunkTag('O', 'B', 'H', 'D'), header);
            chunks.Chunk(MakeChunkTag('O', 'B', 'N', 'D'), _nodes);
            chunks.Chunk(MakeChunkTag('O', 'B', 'N', 'M'), _names);
            chunks.Chunk(MakeChunkTag('O', 'B', 'P', 'H'), physics);
            Bytes item;
            item.Add(ResourceGUID{ 9, 9 });
            item.Data.insert(item.Data.end(), chunks.Data.begin(), chunks.Data.end());
            Bytes file;
            file.Add(ChunkFileHeader{ ChunkFileMagic, ChunkFileVersion, MakeChunkTag('X', 'D', 'O', ' '), 0, guid });
            file.Chunk(ChunkTagItem, item);
            return file.Data;
        }

        void Write(const std::filesystem::path& folder, const ResourceGUID& guid) const
        {
            const std::vector<char> file = Pack(guid);
            const ResourceID id = { guid, {} };
            char name[ResourceIDTextCapacity] = {};
            FormatResourceID(&id, name, ResourceIDTextCapacity);
            std::ofstream(folder / (std::string(name) + ".xdo"), std::ios::binary).write(file.data(), static_cast<std::streamsize>(file.size()));
        }

    private:
        Bytes _nodes;
        Bytes _names;
        Bytes _bodies;
        Bytes _colliders;
        Bytes _joints;
        std::vector<int32_t> _follows;
        int32_t _nodeCount = 0;
        int32_t _bodyCount = 0;
        int32_t _colliderCount = 0;
        int32_t _jointCount = 0;
    };

    class World
    {
    public:
        World(SceneRig& rig, PhysicsSystem* physics)
            : _rig(rig)
            , _physics(physics)
            , _folder(std::filesystem::temp_directory_path() / "xgVerify.archetypes")
        {
            std::filesystem::create_directories(_folder);
            _source = rig.Get<ResourceSystem>()->AddDirectorySource(rig.ModuleId(), _folder.string().c_str());
        }

        ~World() { _rig.Get<ResourceSystem>()->RemoveSource(_rig.ModuleId(), _source); }

        ActorID Place(const ArchetypeFile& file, float x, float y, float z)
        {
            const ResourceGUID guid = { 0x2222, ++_lastFile };
            file.Write(_folder, guid);
            const ActorID actor = _rig.CreateActor(x, y, z)->Id;
            auto* data = _rig.Get<ComponentDataRegistry>();
            auto* driver = static_cast<ArchetypeDriverData*>(data->Add(data->FindType(ArchetypeDriverDataKey), actor));
            *driver = {};
            driver->Archetype = guid;
            Steps(1, false);
            const ResourceID id = { guid, {} };
            auto* resources = _rig.Get<ResourceSystem>();
            const ResourceHandle handle = resources->Acquire(_rig.ModuleId(), resources->FindType(ArchetypeResourceType), &id);
            resources->Wait(handle);
            Steps(1, false);
            resources->Release(_rig.ModuleId(), handle);
            return actor;
        }

        void Steps(int count, bool simulate = true)
        {
            auto* driver = _rig.Get<SceneDriver>();
            const FrameEvent begin = { FramePhase::FixedBegin, 0.0f, 0u, 0u, nullptr };
            driver->OnFrame(&begin);
            const FrameEvent step = { FramePhase::FixedStep, 1.0f / 60.0f, simulate ? 1u : 0u, 0u, nullptr };
            for (int i = 0; i < count; ++i)
                driver->OnFrame(&step);
        }

        // The Object a ray down from y = 50 hits first, and where; "-" when it misses, "" for an actor's own collider.
        std::string Below(float x, float z, float* y = nullptr)
        {
            const float origin[3] = { x, 50.0f, z };
            const float down[3] = { 0.0f, -1.0f, 0.0f };
            PhysicsHit hit = {};
            if (!_physics->RayCast(origin, down, 200.0f, AllLayers, &hit))
                return "-";
            if (y)
                *y = hit.Point[1];
            return _physics->GetHitElement(hit.Actor, hit.Collider);
        }

        float Height(ActorID actor)
        {
            TransformData world = {};
            _rig.Get<TransformSystem>()->GetWorld(actor, &world);
            return world.Position[1];
        }

    private:
        SceneRig& _rig;
        PhysicsSystem* _physics;
        std::filesystem::path _folder;
        uint32_t _source = 0;
        uint64_t _lastFile = 0;
    };

    void AddFloor(SceneRig& rig, PhysicsSystem* physics)
    {
        const ActorID floor = rig.CreateActor(0.0f, -0.5f, 0.0f)->Id;
        auto* shape = static_cast<ColliderShapeData*>(rig.Get<ComponentDataRegistry>()->Add(physics->GetColliderShapeType(), floor));
        *shape = {};
        shape->Size[0] = shape->Size[2] = 400.0f;
        shape->Size[1] = 1.0f;
    }

    // A crate that is one Dynamic body of two boxes, 4 kg together.
    void TestCrate(PhysicsSystem* physics, World& world)
    {
        ArchetypeFile file;
        file.Node("Crate", -1, 0.0f, 0.0f, 0.0f, 0);
        file.Node("Lid", 0, 0.0f, 1.0f, 0.0f, 0);
        file.Body(PhysicsMotionType::Dynamic, 0, true);
        file.Box(0, 0, 1.0f, 1.0f, 1.0f, 3.0f);
        file.Box(0, 1, 0.5f, 1.0f, 0.5f, 1.0f);
        const ActorID crate = world.Place(file, 0.0f, 5.0f, 0.0f);
        float y = 0.0f;
        XG_VERIFY("a ray names the Object it hits", world.Below(0.0f, 0.0f, &y) == "Lid" && world.Below(0.4f, 0.4f) == "Crate");
        XG_CHECK_NEAR(y, 6.5f, 1e-3f);
        XG_VERIFY("nothing falls outside play", world.Height(crate) == 5.0f);

        world.Steps(1);
        float before[3] = {};
        physics->GetLinearVelocity(crate, before);
        const float push[3] = { 8.0f, 0.0f, 0.0f };
        XG_VERIFY("forces on the actor reach its body", physics->AddForce(crate, push, PhysicsForceMode::Impulse));
        float after[3] = {};
        physics->GetLinearVelocity(crate, after);
        XG_CHECK_NEAR(after[0] - before[0], 2.0f, 1e-3f);
        const float still[3] = { 0.0f, before[1], 0.0f };
        physics->SetLinearVelocity(crate, still);
        world.Steps(180);
        XG_CHECK_NEAR(world.Height(crate), 0.5f, 0.03f);
        world.Below(0.0f, 0.0f, &y);
        XG_CHECK_NEAR(y, 2.0f, 0.03f);
        XG_VERIFY("its own two boxes make no contacts", [&]
        {
            PhysicsContact contacts[32] = {};
            const int32_t count = physics->ReadContacts(contacts, 32);
            for (int32_t i = 0; i < count; ++i)
                if (contacts[i].A == contacts[i].B)
                    return false;
            return true;
        }());
    }

    ArchetypeFile Door(const JointSpec& hinge)
    {
        ArchetypeFile file;
        file.Node("Frame", -1, 0.0f, 0.0f, 0.0f, 0);
        file.Node("Door", 0, 1.0f, 0.0f, 0.0f, 1);
        file.Body(PhysicsMotionType::Static, 0);
        file.Body(PhysicsMotionType::Dynamic, 1);
        file.Box(0, 0, 0.2f, 2.0f, 0.2f);
        file.Box(1, 1, 2.0f, 2.0f, 0.1f, 10.0f);
        file.Joint(hinge);
        return file;
    }

    JointSpec DoorHinge()
    {
        JointSpec hinge;
        hinge.BodyA = 0;
        hinge.BodyB = 1;
        hinge.Node = 1;
        hinge.Anchor[0] = -1.0f;
        hinge.MaxForce = 100.0f;
        return hinge;
    }

    void TestDoors(PhysicsSystem* physics, World& world)
    {
        JointSpec hinge = DoorHinge();
        const ActorID door = world.Place(Door(hinge), 20.0f, 5.0f, 0.0f);
        world.Steps(60);
        XG_VERIFY("a hinged door stays on its frame, overlapping it", world.Below(21.5f, 0.0f) == "Door" && world.Height(door) == 5.0f);
        XG_VERIFY("a motor by name turns it", physics->SetJointMotor(door, "Door", PhysicsMotorMode::Position, 90.0f));
        world.Steps(120);
        XG_VERIFY("a quarter turn puts it across, clockwise from above", world.Below(20.0f, -1.5f) == "Door" && world.Below(21.5f, 0.0f) != "Door");
        XG_VERIFY("the frame has no motor", !physics->SetJointMotor(door, "Frame", PhysicsMotorMode::Position, 0.0f));
        physics->ResetWorld();
        world.Steps(1, false);
        XG_VERIFY("resetting the world closes it", world.Below(21.5f, 0.0f) == "Door");

        hinge.Flags = 1;
        hinge.Min = 0.0f;
        hinge.Max = 45.0f;
        hinge.Motor = PhysicsMotorMode::Velocity;
        hinge.Target = 90.0f;
        world.Place(Door(hinge), 30.0f, 5.0f, 0.0f);
        world.Steps(120);
        const float along = 1.5f * std::sqrt(0.5f);
        XG_VERIFY("limits stop a motor", world.Below(30.0f + along, -along) == "Door");

        hinge.Min = 30.0f;
        hinge.Max = 90.0f;
        hinge.Motor = PhysicsMotorMode::Position;
        hinge.Target = 45.0f;
        world.Place(Door(hinge), 40.0f, 5.0f, 0.0f);
        world.Steps(120);
        XG_VERIFY("a range past 0 keeps its angles", world.Below(40.0f + along, -along) == "Door");
    }

    // A weight held under a Static hook by one joint.
    ActorID Hang(World& world, const JointSpec& joint, float x)
    {
        ArchetypeFile file;
        file.Node("Hook", -1, 0.0f, 0.0f, 0.0f, 0);
        file.Node("Weight", 0, 2.0f, 0.0f, 0.0f, 1);
        file.Body(PhysicsMotionType::Static, 0);
        file.Body(PhysicsMotionType::Dynamic, 1);
        file.Box(0, 0, 0.5f, 0.5f, 0.5f);
        file.Box(1, 1, 0.5f, 0.5f, 0.5f, 10.0f);
        file.Joint(joint);
        return world.Place(file, x, 5.0f, 0.0f);
    }

    int32_t Breaks(PhysicsSystem* physics, ActorID actor, std::string& name)
    {
        PhysicsContact contacts[64] = {};
        const int32_t count = (std::min)(physics->ReadContacts(contacts, 64), 64);
        int32_t breaks = 0;
        for (int32_t i = 0; i < count; ++i)
            if (contacts[i].Event == PhysicsContactEvent::JointBreak && contacts[i].A == actor)
            {
                ++breaks;
                name = physics->GetElementName(actor, static_cast<int32_t>(contacts[i].Element));
            }
        return breaks;
    }

    void TestOtherJoints(PhysicsSystem* physics, World& world)
    {
        JointSpec joint = DoorHinge();
        joint.Type = PhysicsJointType::Fixed;
        const ActorID held = Hang(world, joint, 50.0f);
        joint.BreakForce = 20.0f;
        const ActorID weak = Hang(world, joint, 60.0f);
        world.Steps(30);
        float y = 0.0f;
        std::string name;
        XG_VERIFY("a fixed joint holds its weight", world.Below(52.0f, 0.0f, &y) == "Weight" && Breaks(physics, held, name) == 0);
        XG_CHECK_NEAR(y, 5.25f, 0.02f);
        XG_VERIFY("a weak one breaks once and says where", Breaks(physics, weak, name) == 1 && name == "Weight");
        world.Steps(120);
        world.Below(62.0f, 0.0f, &y);
        XG_CHECK_NEAR(y, 0.5f, 0.03f);

        joint.BreakForce = 0.0f;
        joint.Type = PhysicsJointType::Slider;
        joint.Flags = 1;
        joint.Min = -1.0f;
        joint.Max = 0.0f;
        Hang(world, joint, 70.0f);
        joint.Type = PhysicsJointType::Distance;
        joint.Anchor[0] = 0.0f;
        joint.Min = 0.0f;
        joint.Max = 3.0f;
        Hang(world, joint, 80.0f);
        joint.Type = PhysicsJointType::Ball;
        joint.Anchor[0] = -2.0f;
        joint.Axis = 0;
        joint.Swing = 30.0f;
        joint.Min = joint.Max = 0.0f;
        Hang(world, joint, 90.0f);
        joint.Type = PhysicsJointType::Custom;
        joint.Modes[1] = PhysicsAxisMode::Limited;
        joint.AxisMin[1] = -2.0f;
        Hang(world, joint, 100.0f);
        world.Steps(240);
        world.Below(72.0f, 0.0f, &y);
        XG_CHECK_NEAR(y, 4.25f, 0.03f);
        XG_VERIFY("a rope lets its weight swing under the hook", world.Below(82.0f, 0.0f) != "Weight");
        XG_VERIFY("a ball joint droops to its swing", world.Below(90.0f + 2.0f * std::cos(0.5236f), 0.0f, &y) == "Weight" && y < 4.6f && y > 3.9f);
        world.Below(102.0f, 0.0f, &y);
        XG_CHECK_NEAR(y, 3.25f, 0.03f);
    }

    float SimulatedHeight(PhysicsSystem* physics, uint32_t simulation, int32_t object)
    {
        float world[16] = {};
        return physics->GetSimulationObject(simulation, object, world) ? world[13] : -1000.0f;
    }

    // A lid on a hinge, on a body welded to a static one: it sags to its limit, sleeps, and a pull opens it.
    void TestSimulatedLid(PhysicsSystem* physics)
    {
        ArchetypeFile file;
        file.Node("Base", -1, 0.0f, 0.5f, 0.0f, 0);
        file.Node("Box", 0, 0.0f, 1.5f, 0.0f, 1);
        file.Node("Lid", 1, 0.0f, 2.1f, 0.0f, 2);
        file.Body(PhysicsMotionType::Static, 0);
        file.Body(PhysicsMotionType::Dynamic, 1);
        file.Body(PhysicsMotionType::Dynamic, 2);
        file.Box(0, 0, 1.0f, 1.0f, 1.0f);
        file.Box(1, 1, 1.0f, 1.0f, 1.0f);
        file.Box(2, 2, 1.2f, 0.2f, 1.2f);
        JointSpec weld;
        weld.Type = PhysicsJointType::Fixed;
        weld.BodyA = 0;
        weld.BodyB = 1;
        weld.Node = 1;
        file.Joint(weld);
        JointSpec hinge;
        hinge.BodyA = 1;
        hinge.BodyB = 2;
        hinge.Node = 2;
        hinge.Axis = 2;
        hinge.Flags = 1;
        hinge.Anchor[0] = -0.6f;
        hinge.Anchor[1] = -0.1f;
        hinge.Min = -10.0f;
        hinge.Max = 80.0f;
        file.Joint(hinge);
        const uint32_t simulation = physics->CreateSimulation();
        const std::vector<char> data = file.Pack({ 0x3333, 2 });
        XG_VERIFY("the lid loads", physics->SetSimulationArchetype(simulation, data.data(), data.size()));
        XG_CHECK_NEAR(SimulatedHeight(physics, simulation, 2), 2.1f, 1e-3f);
        for (int i = 0; i < 240; ++i)
            physics->StepSimulation(simulation, 1.0f / 60.0f);
        XG_CHECK_NEAR(SimulatedHeight(physics, simulation, 2), 1.993f, 0.01f);
        const float above[3] = { 0.4f, 10.0f, 0.0f };
        const float down[3] = { 0.0f, -20.0f, 0.0f };
        float point[3] = {};
        XG_VERIFY("a ray takes the lid", physics->GrabSimulation(simulation, above, down, point) == 2);
        point[0] -= 0.5f;
        point[1] += 0.8f;
        physics->MoveSimulationGrab(simulation, point);
        for (int i = 0; i < 180; ++i)
            physics->StepSimulation(simulation, 1.0f / 60.0f);
        XG_VERIFY("a pull opens the lid", SimulatedHeight(physics, simulation, 2) > 2.3f);
        physics->DestroySimulation(simulation);
    }

    // One archetype in a world of its own, as the Archetype Editor plays it.
    void TestSimulation(PhysicsSystem* physics, World& world)
    {
        const auto run = [&](uint32_t simulation, int steps)
        {
            for (int i = 0; i < steps; ++i)
                physics->StepSimulation(simulation, 1.0f / 60.0f);
        };
        const auto load = [&](uint32_t simulation, const ArchetypeFile& file)
        {
            const std::vector<char> data = file.Pack({ 0x3333, 1 });
            return physics->SetSimulationArchetype(simulation, data.data(), data.size());
        };
        ArchetypeFile file;
        file.Node("Stand", -1, 0.0f, 0.0f, 0.0f, 0);
        file.Node("Crate", 0, 0.0f, 3.0f, 0.0f, 1);
        file.Node("Label", 1, 0.0f, 3.5f, 0.0f, 1);
        file.Node("Lift", 0, 50.0f, 1.0f, 0.0f, 2);
        file.Body(PhysicsMotionType::Static, 0);
        file.Body(PhysicsMotionType::Dynamic, 1);
        file.Body(PhysicsMotionType::Kinematic, 3);
        file.Box(0, 0, 20.0f, 1.0f, 20.0f);
        file.Box(1, 1, 1.0f, 1.0f, 1.0f, 10.0f);
        file.Box(2, 3, 1.0f, 1.0f, 1.0f);

        const int32_t bodies = physics->GetBodyCount();
        const uint32_t simulation = physics->CreateSimulation();
        XG_VERIFY("a simulation takes a built archetype", simulation != 0 && load(simulation, file) && !physics->SetSimulationArchetype(simulation, "no", 2));
        run(simulation, 120);
        XG_CHECK_NEAR(SimulatedHeight(physics, simulation, 1), 1.0f, 0.03f);
        XG_CHECK_NEAR(SimulatedHeight(physics, simulation, 2), 1.5f, 0.03f);
        XG_VERIFY("the open world never sees it", physics->GetBodyCount() == bodies && world.Below(0.0f, 500.0f) == "-");

        const float above[3] = { 0.2f, 20.0f, 0.0f };
        const float down[3] = { 0.0f, -40.0f, 0.0f };
        const float aside[3] = { 100.0f, 20.0f, 0.0f };
        float point[3] = {};
        XG_VERIFY("a ray grabs what can move", physics->GrabSimulation(simulation, aside, down, point) == -1 && physics->GrabSimulation(simulation, above, down, point) == 1);
        XG_CHECK_NEAR(point[1], 1.5f, 0.03f);
        point[1] += 3.0f;
        physics->MoveSimulationGrab(simulation, point);
        run(simulation, 180);
        const float held = SimulatedHeight(physics, simulation, 1);
        XG_VERIFY("and pulls it along", std::fabs(held - point[1]) < 1.0f);
        XG_VERIFY("another version keeps where it is", load(simulation, file) && std::fabs(SimulatedHeight(physics, simulation, 1) - held) < 1e-3f);
        run(simulation, 240);
        XG_CHECK_NEAR(SimulatedHeight(physics, simulation, 1), 1.0f, 0.03f);

        float lift[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 50.0f, 4.0f, 0.0f, 1 };
        XG_VERIFY("a script moves a Kinematic Object only", physics->SetSimulationObject(simulation, 3, lift, 1.0f / 60.0f) && !physics->SetSimulationObject(simulation, 1, lift, 1.0f / 60.0f));
        run(simulation, 1);
        XG_CHECK_NEAR(SimulatedHeight(physics, simulation, 3), 4.0f, 1e-3f);

        const ActorID actors[4] = { 0, 0xffff01, 0, 0 };
        physics->SetSimulationActors(simulation, 0xffff00, actors, 4);
        const float jump[3] = { 0.0f, 5.0f, 0.0f };
        XG_VERIFY("forces reach it through its actors", physics->SetLinearVelocity(0xffff01, jump) && !physics->SetLinearVelocity(0xffff02, jump));
        run(simulation, 10);
        XG_VERIFY("and it jumps", SimulatedHeight(physics, simulation, 1) > 1.4f);

        const float push[3] = { 25.0f, 0.0f, 0.0f };
        physics->SetLinearVelocity(0xffff01, push);
        run(simulation, 240);
        XG_VERIFY("without a floor it falls away", SimulatedHeight(physics, simulation, 1) < -5.0f);
        physics->DestroySimulation(simulation);
        XG_VERIFY("a destroyed one is gone", !physics->SetLinearVelocity(0xffff01, jump) && SimulatedHeight(physics, simulation, 1) == -1000.0f);

        const uint32_t floored = physics->CreateSimulation();
        load(floored, file);
        physics->SetSimulationGround(floored, true, -2.0f);
        physics->SetSimulationActors(floored, 0xffff00, actors, 4);
        physics->SetLinearVelocity(0xffff01, push);
        run(floored, 240);
        XG_CHECK_NEAR(SimulatedHeight(physics, floored, 1), -1.5f, 0.05f);
        physics->DestroySimulation(floored);
    }

    // The Object's own bodies, and joints without a body above, follow the placed actor.
    void TestMoving(SceneRig& rig, PhysicsSystem* physics, World& world)
    {
        JointSpec hinge = DoorHinge();
        const ActorID door = world.Place(Door(hinge), 110.0f, 5.0f, 0.0f);
        rig.MoveActor(door, 120.0f, 5.0f, 0.0f);
        world.Steps(1, false);
        XG_VERIFY("editing moves every body with the actor", world.Below(121.5f, 0.0f) == "Door" && world.Below(111.5f, 0.0f) == "");
        world.Steps(1);
        rig.MoveActor(door, 130.0f, 5.0f, 0.0f);
        physics->Teleport(door);
        world.Steps(30);
        XG_VERIFY("so does Teleport while simulating", world.Below(131.5f, 0.0f) == "Door" && world.Below(130.0f, 0.0f) == "Frame");

        ArchetypeFile sign;
        sign.Node("Sign", -1, 0.0f, 0.0f, 0.0f, 0);
        sign.Body(PhysicsMotionType::Dynamic, 0);
        sign.Box(0, 0, 1.0f, 1.0f, 0.1f, 5.0f);
        JointSpec top;
        top.Axis = 0;
        top.Anchor[1] = 0.5f;
        sign.Joint(top);
        world.Place(sign, 140.0f, 5.0f, 0.0f);
        world.Steps(60);
        float y = 0.0f;
        XG_VERIFY("a joint without a body above hangs where the actor is", world.Below(140.0f, 0.0f, &y) == "Sign");
        XG_CHECK_NEAR(y, 5.5f, 0.02f);
    }

    void TestTriggers(SceneRig& rig, PhysicsSystem* physics, World& world)
    {
        ArchetypeFile file;
        file.Node("Ball", -1, 0.0f, 0.0f, 0.0f, 0);
        file.Body(PhysicsMotionType::Dynamic, 0, true);
        file.Box(0, 0, 0.5f, 0.5f, 0.5f);
        file.Box(0, 0, 3.0f, 3.0f, 3.0f, 0.0f, true);
        const ActorID ball = world.Place(file, 150.0f, 10.0f, 0.0f);
        const ActorID other = rig.CreateActor(150.0f, 1.0f, 1.0f)->Id;
        auto* data = rig.Get<ComponentDataRegistry>();
        auto* shape = static_cast<ColliderShapeData*>(data->Add(physics->GetColliderShapeType(), other));
        *shape = {};
        shape->Size[0] = shape->Size[1] = shape->Size[2] = 0.5f;
        auto* body = static_cast<RigidBodyData*>(data->Add(physics->GetRigidBodyType(), other));
        *body = {};
        body->MotionType = PhysicsMotionType::Dynamic;
        body->GravityFactor = 1.0f;
        int32_t entered = 0;
        int32_t own = 0;
        for (int i = 0; i < 120; ++i)
        {
            world.Steps(1);
            PhysicsContact contacts[64] = {};
            const int32_t count = (std::min)(physics->ReadContacts(contacts, 64), 64);
            for (int32_t c = 0; c < count; ++c)
            {
                own += static_cast<int32_t>(contacts[c].A == contacts[c].B);
                entered += static_cast<int32_t>(contacts[c].Event == PhysicsContactEvent::TriggerEnter
                    && ((contacts[c].A == ball && contacts[c].B == other) || (contacts[c].A == other && contacts[c].B == ball)));
            }
        }
        XG_VERIFY("a trigger falls along with its body and reports others", entered == 1);
        XG_VERIFY("never its own body", own == 0);
        XG_CHECK_NEAR(world.Height(ball), 0.25f, 0.03f);
    }

    void TestKinematic(SceneRig& rig, PhysicsSystem* physics, World& world)
    {
        const ActorID lift = rig.CreateActor(170.0f, 5.0f, 0.0f)->Id;
        auto* data = rig.Get<ComponentDataRegistry>();
        auto* shape = static_cast<ColliderShapeData*>(data->Add(physics->GetColliderShapeType(), lift));
        *shape = {};
        auto* body = static_cast<RigidBodyData*>(data->Add(physics->GetRigidBodyType(), lift));
        *body = {};
        body->MotionType = PhysicsMotionType::Kinematic;
        world.Steps(2);
        rig.MoveActor(lift, 170.0f, 5.1f, 0.0f);
        world.Steps(30);
        float y = 0.0f;
        world.Below(170.0f, 0.0f, &y);
        XG_CHECK_NEAR(y, 5.6f, 1e-3f);
    }

    void RunArchetypePhysics()
    {
        SceneRig rig({ "system.component", "data.transform", "render.archetype", "sim.physics", "scene.driver" });
        PhysicsSystem* physics = rig.Get<PhysicsSystem>();
        SceneDriver* driver = rig.Get<SceneDriver>();
        if (!XG_VERIFY("the scene systems exist", physics && driver && rig.Get<ArchetypeDriveSystem>()))
            return;
        if (!XG_VERIFY("the Jolt backend loads", driver->SetPhysicsBackend("xgPhysicsJolt") && physics->IsAvailable()))
            return;
        World world(rig, physics);
        AddFloor(rig, physics);
        TestCrate(physics, world);
        TestDoors(physics, world);
        TestOtherJoints(physics, world);
        TestMoving(rig, physics, world);
        TestTriggers(rig, physics, world);
        TestKinematic(rig, physics, world);
        TestSimulation(physics, world);
        TestSimulatedLid(physics);
        driver->SetPhysicsBackend(nullptr);
    }

    verify::VerifyGroup _archetypes("archetypes", RunArchetypePhysics);
}
