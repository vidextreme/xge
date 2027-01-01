// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests for ray casts through the physics system and the Jolt backend, in a world without a window or renderer.

#include <cmath>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>
#include "SceneRig.h"
#include "Verify.h"
#include "xgChunkFile.h"
#include "xgComponentData.h"
#include "xgJobs.h"
#include "xgModules.h"
#include "xgPhysics.h"
#include "xgPhysicsBackend.h"
#include "xgSceneDriver.h"

using namespace xg;
using verify::SceneRig;

namespace
{
    constexpr uint32_t AllLayers = ~0u;

    ActorID AddWall(SceneRig& rig, PhysicsSystem* physics, float z, uint32_t layer = 0, ColliderFlags flags = ColliderFlags::None)
    {
        const ActorID actor = rig.CreateActor(0.0f, 0.0f, z)->Id;
        auto* wall = static_cast<ColliderShapeData*>(rig.Get<ComponentDataRegistry>()->Add(physics->GetColliderShapeType(), actor));
        *wall = {};
        wall->Shape = ColliderPrimitive::Box;
        wall->Size[0] = 4.0f;
        wall->Size[1] = 4.0f;
        wall->Size[2] = 0.2f;
        rig.Graph().SetLayer(actor, layer);
        wall->Flags = flags;
        return actor;
    }

    void Settle(SceneRig& rig)
    {
        const FrameEvent step = { FramePhase::FixedStep, 1.0f / 60.0f, 0u, 0u, nullptr };
        rig.Get<SceneDriver>()->OnFrame(&step);
    }

    void TestWalls(SceneRig& rig, PhysicsSystem* physics)
    {
        const ActorID last = AddWall(rig, physics, 9.0f);
        const ActorID first = AddWall(rig, physics, 3.0f);
        const ActorID second = AddWall(rig, physics, 6.0f, 5);
        AddWall(rig, physics, 4.5f, 0, ColliderFlags::Trigger);
        Settle(rig);

        const float origin[3] = { 0.0f, 0.0f, 0.0f };
        const float forward[3] = { 0.0f, 0.0f, 2.0f };
        PhysicsHit hits[8] = {};
        XG_VERIFY("three walls give three hits, without the trigger", physics->RayCastAll(origin, forward, 20.0f, AllLayers, hits, 8) == 3);
        XG_VERIFY("in order, whatever the order they were made in", hits[0].Actor == first && hits[1].Actor == second && hits[2].Actor == last);
        XG_CHECK_NEAR(hits[0].Distance, 2.9f, 1e-3f);
        XG_CHECK_NEAR(hits[1].Distance, 5.9f, 1e-3f);
        XG_CHECK_NEAR(hits[2].Distance, 8.9f, 1e-3f);
        XG_CHECK_NEAR(hits[1].Point[2], 5.9f, 1e-3f);
        XG_CHECK_NEAR(hits[1].Normal[2], -1.0f, 1e-3f);
        XG_VERIFY("each names its collider", hits[0].Collider == PhysicsColliderKind::Shape && hits[2].Collider == PhysicsColliderKind::Shape);

        PhysicsHit one[2] = {};
        XG_VERIFY("a full array keeps the nearest and the total is returned", physics->RayCastAll(origin, forward, 20.0f, AllLayers, one, 1) == 3 &&
            one[0].Actor == first && one[1].Actor == 0);
        XG_VERIFY("no array counts only", physics->RayCastAll(origin, forward, 20.0f, AllLayers, nullptr, 0) == 3);
        XG_VERIFY("the distance ends the ray", physics->RayCastAll(origin, forward, 7.0f, AllLayers, hits, 8) == 2);
        XG_VERIFY("the layer mask leaves walls out", physics->RayCastAll(origin, forward, 20.0f, ~(1u << 5), hits, 8) == 2 && hits[1].Actor == last);
        PhysicsHit closest = {};
        XG_VERIFY("RayCast is the first of them", physics->RayCast(origin, forward, 20.0f, AllLayers, &closest) && closest.Actor == first);
        const float up[3] = { 0.0f, 1.0f, 0.0f };
        const float none[3] = {};
        XG_VERIFY("a ray past the walls hits nothing", physics->RayCastAll(origin, up, 20.0f, AllLayers, hits, 8) == 0);
        XG_VERIFY("a ray without a direction hits nothing", physics->RayCastAll(origin, none, 20.0f, AllLayers, hits, 8) == 0);
    }

    // A built physics material as the asset pipeline writes it; layout 1 has no transmission.
    void WriteMaterial(const std::filesystem::path& folder, const ResourceGUID& guid, uint32_t layout, const float* transmission)
    {
        const float values[3] = { 0.25f, 0.5f, 700.0f };
        const uint32_t modes[2] = {};
        const uint32_t size = layout == 1 ? 24u : 36u;
        const uint32_t padded = (size + 7u) & ~7u;
        std::vector<char> data;
        const auto add = [&](const void* bytes, size_t count) { data.insert(data.end(), static_cast<const char*>(bytes), static_cast<const char*>(bytes) + count); };
        const ChunkFileHeader file = { ChunkFileMagic, ChunkFileVersion, MakeChunkTag('X', 'D', 'F', ' '), 0, guid };
        const ChunkHeader item = { ChunkTagItem, 0, sizeof(ResourceGUID) + sizeof(ChunkHeader) + padded, 0 };
        const ResourceGUID itemGuid = { 9, 9 };
        const ChunkHeader header = { MakeChunkTag('P', 'M', 'H', 'D'), 0, size, 0 };
        add(&file, sizeof(file));
        add(&item, sizeof(item));
        add(&itemGuid, sizeof(itemGuid));
        add(&header, sizeof(header));
        add(&layout, sizeof(layout));
        add(values, sizeof(values));
        add(modes, sizeof(modes));
        if (layout != 1)
            add(transmission, 3 * sizeof(float));
        data.resize(sizeof(file) + sizeof(item) + static_cast<size_t>(item.Size));
        const ResourceID id = { guid, {} };
        char name[ResourceIDTextCapacity] = {};
        FormatResourceID(&id, name, ResourceIDTextCapacity);
        std::ofstream(folder / (std::string(name) + ".xdy"), std::ios::binary).write(data.data(), static_cast<std::streamsize>(data.size()));
    }

    void TestLayers(SceneRig& rig, PhysicsSystem* physics)
    {
        SceneGraph& graph = rig.Graph();
        const float origin[3] = { 0.0f, 0.0f, 90.0f };
        const float forward[3] = { 0.0f, 0.0f, 1.0f };
        const ActorID wall = AddWall(rig, physics, 95.0f);
        Settle(rig);
        PhysicsHit hit = {};
        XG_VERIFY("a wall is on Default", physics->RayCast(origin, forward, 20.0f, 1u, &hit) && hit.Actor == wall && !physics->RayCast(origin, forward, 20.0f, 1u << 4, &hit));
        graph.SetLayer(wall, 4);
        Settle(rig);
        XG_VERIFY("the body follows the actor's layer", !physics->RayCast(origin, forward, 20.0f, 1u, &hit) && physics->RayCast(origin, forward, 20.0f, 1u << 4, &hit) && hit.Actor == wall);

        const ActorID faller = AddWall(rig, physics, 97.0f);
        auto* body = static_cast<RigidBodyData*>(rig.Get<ComponentDataRegistry>()->Add(physics->GetRigidBodyType(), faller));
        *body = {};
        body->MotionType = PhysicsMotionType::Dynamic;
        body->Mass = 1.0f;
        Settle(rig);
        const float push[3] = { 3.0f, 0.0f, 0.0f };
        const float spin[3] = { 0.0f, 2.0f, 0.0f };
        physics->SetLinearVelocity(faller, push);
        physics->SetAngularVelocity(faller, spin);
        graph.SetLayer(faller, 5);
        Settle(rig);
        float velocity[3] = {};
        float turning[3] = {};
        physics->GetLinearVelocity(faller, velocity);
        physics->GetAngularVelocity(faller, turning);
        XG_VERIFY("a moving body changes layer and keeps moving", physics->RayCast(origin, forward, 20.0f, 1u << 5, &hit) && hit.Actor == faller && velocity[0] > 2.5f && turning[1] > 1.5f);

        const bool collided = physics->GetLayerCollision(4, 6);
        physics->SetLayerCollision(4, 6, false);
        const ActorID floor = rig.CreateActor(50.0f, 0.0f, 50.0f)->Id;
        const ActorID box = rig.CreateActor(50.0f, 1.5f, 50.0f)->Id;
        for (const ActorID actor : { floor, box })
        {
            auto* shape = static_cast<ColliderShapeData*>(rig.Get<ComponentDataRegistry>()->Add(physics->GetColliderShapeType(), actor));
            *shape = {};
            shape->Shape = ColliderPrimitive::Box;
            shape->Size[0] = shape->Size[1] = shape->Size[2] = 1.0f;
        }
        auto* falling = static_cast<RigidBodyData*>(rig.Get<ComponentDataRegistry>()->Add(physics->GetRigidBodyType(), box));
        *falling = {};
        falling->MotionType = PhysicsMotionType::Dynamic;
        falling->Mass = 1.0f;
        falling->GravityFactor = 1.0f;
        const auto height = [&]()
        {
            TransformData world = {};
            rig.Get<TransformSystem>()->GetWorld(box, &world);
            return world.Position[1];
        };
        const auto play = [&]
        {
            const FrameEvent step = { FramePhase::FixedStep, 1.0f / 60.0f, 1u, 0u, nullptr };
            for (int i = 0; i < 60; ++i)
                rig.Get<SceneDriver>()->OnFrame(&step);
        };
        play();
        XG_VERIFY("a box falls and rests on the floor", height() > 0.9f && height() < 1.05f);
        graph.SetLayer(floor, 4);
        graph.SetLayer(box, 6);
        play();
        XG_VERIFY("layers that don't collide let it through", height() < 0.0f);
        physics->SetLayerCollision(4, 6, collided);
        for (const ActorID actor : { wall, faller, floor, box })
        {
            rig.Get<ComponentDataRegistry>()->Remove(physics->GetColliderShapeType(), actor);
            rig.Get<ComponentDataRegistry>()->Remove(physics->GetRigidBodyType(), actor);
        }
        Settle(rig);
    }

    void TestTransmission(SceneRig& rig, PhysicsSystem* physics)
    {
        const std::filesystem::path folder = std::filesystem::temp_directory_path() / "xgVerify.materials";
        std::filesystem::create_directories(folder);
        const ResourceGUID old = { 0x1111, 1 };
        const ResourceGUID rock = { 0x1111, 2 };
        const ResourceGUID fallback = { 0x1111, 3 };
        const float rockValues[3] = { 0.015f, 0.002f, 0.001f };
        const float fallbackValues[3] = { 0.5f, 0.4f, 0.3f };
        WriteMaterial(folder, old, 1, nullptr);
        WriteMaterial(folder, rock, 2, rockValues);
        WriteMaterial(folder, fallback, 2, fallbackValues);
        ResourceSystem* resources = rig.Get<ResourceSystem>();
        const uint32_t source = resources->AddDirectorySource(rig.ModuleId(), folder.string().c_str());

        const ActorID plain = AddWall(rig, physics, 30.0f);
        const ActorID layoutOne = AddWall(rig, physics, 31.0f);
        const ActorID layoutTwo = AddWall(rig, physics, 32.0f);
        auto* data = rig.Get<ComponentDataRegistry>();
        const auto shape = [&](ActorID actor) { return static_cast<ColliderShapeData*>(const_cast<void*>(static_cast<const void*>(data->Get(physics->GetColliderShapeType(), actor)))); };
        shape(layoutOne)->Material = old;
        shape(layoutTwo)->Material = rock;
        Settle(rig);
        const auto through = [&](ActorID actor, const float* expected)
        {
            float values[3] = {};
            return physics->GetTransmission(actor, PhysicsColliderKind::Shape, values) && std::memcmp(values, expected, sizeof(values)) == 0;
        };
        XG_VERIFY("a collider without a material is Generic", through(plain, GenericTransmission));
        XG_VERIFY("a material from before acoustics still loads, as Generic", through(layoutOne, GenericTransmission));
        XG_VERIFY("a material gives its own", through(layoutTwo, rockValues));
        PhysicsSettings settings = {};
        physics->GetSettings(&settings);
        settings.DefaultMaterial = fallback;
        physics->ApplySettings(&settings);
        Settle(rig);
        XG_VERIFY("the project's default material comes before Generic", through(plain, fallbackValues) && through(layoutTwo, rockValues));
        float unused[3] = {};
        XG_VERIFY("an actor has no transmission for a collider it hasn't got", !physics->GetTransmission(plain, PhysicsColliderKind::Mesh, unused));
        resources->RemoveSource(rig.ModuleId(), source);
        std::error_code ignored;
        std::filesystem::remove_all(folder, ignored);
    }

    PhysicsShapeDesc BoxAt(float z)
    {
        PhysicsShapeDesc box = {};
        box.Shape = PhysicsShapeType::Box;
        box.Density = 1000.0f;
        box.HalfExtents[0] = box.HalfExtents[1] = 1.0f;
        box.HalfExtents[2] = 0.1f;
        box.Position[2] = z;
        box.Rotation[3] = 1.0f;
        box.Scale[0] = box.Scale[1] = box.Scale[2] = 1.0f;
        return box;
    }

    // One body with two shapes, the second nearer, whose mesh the ray crosses twice.
    void TestCompound(SceneRig& rig)
    {
        const ModuleHandle module = LoadModule("xgPhysicsJolt");
        const auto create = reinterpret_cast<XG_CreatePhysicsBackendFunc>(module ? GetSymbol(module, "XG_CreatePhysicsBackend") : nullptr);
        const auto destroy = reinterpret_cast<XG_DestroyPhysicsBackendFunc>(module ? GetSymbol(module, "XG_DestroyPhysicsBackend") : nullptr);
        if (!XG_VERIFY("the backend's exports exist", create && destroy))
            return;
        PhysicsBackend* backend = create(rig.Get<JobSystem>());

        const float points[] = { -1, -1, 0, 1, -1, 0, 0, 1, 0, -1, -1, 1, 1, -1, 1, 0, 1, 1 };
        const uint32_t indices[] = { 0, 2, 1, 3, 5, 4 };
        PhysicsShapeDesc shapes[2] = { BoxAt(8.0f), BoxAt(2.0f) };
        shapes[1].Shape = PhysicsShapeType::Mesh;
        shapes[1].Points = points;
        shapes[1].PointCount = 6;
        shapes[1].Indices = indices;
        shapes[1].TriangleCount = 2;
        shapes[1].ShapeKey = 1;
        PhysicsBodyDesc desc = {};
        desc.Size = sizeof(PhysicsBodyDesc);
        desc.MotionType = PhysicsMotionType::Static;
        desc.Rotation[3] = 1.0f;
        desc.UserData = 77;
        desc.Shapes = shapes;
        desc.ShapeCount = 2;
        const uint32_t body = backend->CreateBody(&desc);
        const float origin[3] = { 0.0f, 0.0f, 0.0f };
        const float ray[3] = { 0.0f, 0.0f, 20.0f };
        PhysicsBackendHit hits[4] = {};
        XG_VERIFY("a body's two shapes are two hits, each once", body != 0 && backend->RayCastAll(origin, ray, AllLayers, hits, 4) == 2);
        XG_VERIFY("each with its shape's index", hits[0].ShapeIndex == 1 && hits[1].ShapeIndex == 0 && hits[0].UserData == 77 && hits[1].UserData == 77);
        XG_CHECK_NEAR(hits[0].Distance, 2.0f, 1e-3f);
        XG_CHECK_NEAR(hits[1].Distance, 7.9f, 1e-3f);
        destroy(backend);
    }

    // A falling box is drawn between its last two steps, and is back where it really is before the next one.
    void TestSmoothing(SceneRig& rig, PhysicsSystem* physics)
    {
        const ActorID box = AddWall(rig, physics, 0.0f);
        rig.MoveActor(box, 500.0f, 100.0f, 0.0f);
        auto* body = static_cast<RigidBodyData*>(rig.Get<ComponentDataRegistry>()->Add(physics->GetRigidBodyType(), box));
        *body = {};
        body->MotionType = PhysicsMotionType::Dynamic;
        body->Mass = 1.0f;
        body->GravityFactor = 1.0f;
        TransformSystem* transforms = rig.Get<TransformSystem>();
        const auto height = [&]
        {
            TransformData world = {};
            transforms->GetWorld(box, &world);
            return world.Position[1];
        };
        const FrameEvent begin = { FramePhase::FixedBegin, 1.0f / 60.0f, 0u, 0u, nullptr };
        const FrameEvent step = { FramePhase::FixedStep, 1.0f / 60.0f, 1u, 0u, nullptr };
        SceneDriver* driver = rig.Get<SceneDriver>();
        for (int i = 0; i < 20; ++i)
        {
            driver->OnFrame(&begin);
            driver->OnFrame(&step);
        }
        const float before = height();
        driver->OnFrame(&step);
        const float after = height();
        XG_VERIFY("the box falls", after < before - 0.01f);
        physics->Smooth(0.25f);
        XG_CHECK_NEAR(height(), before + (after - before) * 0.25f, 1e-4);
        driver->OnFrame(&begin);
        XG_CHECK_NEAR(height(), after, 1e-5);
        physics->Smooth(0.75f);
        XG_CHECK_NEAR(height(), before + (after - before) * 0.75f, 1e-4);
        rig.MoveActor(box, 500.0f, 200.0f, 0.0f);
        driver->OnFrame(&begin);
        XG_VERIFY("what a script moved stays where it put it", height() == 200.0f);
        physics->Smooth(0.5f);
        XG_VERIFY("and isn't smoothed from where it was", height() == 200.0f);
        driver->OnFrame(&step);
        XG_VERIFY("it falls on from there", height() < 200.0f && height() > 199.0f);
        const ActorID floor = AddWall(rig, physics, 0.0f);
        auto* ground = static_cast<ColliderShapeData*>(rig.Get<ComponentDataRegistry>()->Get(physics->GetColliderShapeType(), floor));
        ground->Size[0] = 40.0f;
        ground->Size[1] = 1.0f;
        ground->Size[2] = 40.0f;
        rig.MoveActor(floor, 500.0f, 193.0f, 0.0f);
        for (int i = 0; i < 900; ++i)
        {
            driver->OnFrame(&begin);
            driver->OnFrame(&step);
        }
        XG_VERIFY("it lands", height() > 193.5f && height() < 196.0f);
        XG_VERIFY("a body at rest falls asleep", physics->GetActiveBodyCount() == 0);
        rig.Get<ComponentDataRegistry>()->Release(physics->GetColliderShapeType(), floor);
        rig.Get<ComponentDataRegistry>()->Release(physics->GetRigidBodyType(), box);
        rig.Get<ComponentDataRegistry>()->Release(physics->GetColliderShapeType(), box);
    }

    void TestTime(SceneRig& rig)
    {
        constexpr float Frame = 1.0f / 60.0f;
        for (const float scale : { 0.0f, 0.25f, 1.0f, 2.0f })
        {
            TimeState time = {};
            float accumulator = 0.0f;
            int steps = 0;
            for (int i = 0; i < 600; ++i)
            {
                AdvanceTime(time, Frame, scale, false, false, Frame);
                steps += TakeFixedSteps(accumulator, time.DeltaTime, Frame, 4, scale);
            }
            XG_CHECK_NEAR(time.UnscaledElapsed, 10.0, 0.001);
            XG_CHECK_NEAR(time.Elapsed, 10.0 * scale, 0.001);
            XG_CHECK(time.FrameCount == 600);
            XG_CHECK_NEAR(steps, 600.0 * scale, 1.0);
        }
        TimeState time = {};
        AdvanceTime(time, Frame, 1.0f, true, false, 0.5f);
        XG_VERIFY("paused, game time stands still", time.DeltaTime == 0.0f && time.UnscaledDeltaTime == Frame);
        AdvanceTime(time, Frame, 1.0f, true, true, 0.5f);
        XG_VERIFY("a step is a frame of its own length", time.DeltaTime == 0.5f && time.Elapsed == 0.5);
        float accumulator = 0.0f;
        XG_VERIFY("a slow frame at double speed takes twice the steps at most", TakeFixedSteps(accumulator, 10.0f, Frame, 4, 2.0f) == 8);
        XG_CHECK(rig.GetEngine().GetTime()->Scale == 1.0f);
    }

    void RunPhysics()
    {
        SceneRig rig({ "system.component", "data.transform", "sim.physics", "scene.driver" });
        PhysicsSystem* physics = rig.Get<PhysicsSystem>();
        SceneDriver* driver = rig.Get<SceneDriver>();
        if (!XG_VERIFY("the scene systems exist", physics && driver))
            return;
        PhysicsHit hit = {};
        const float axis[3] = { 0.0f, 0.0f, 1.0f };
        XG_VERIFY("without a backend a ray hits nothing", physics->RayCastAll(axis, axis, 10.0f, AllLayers, &hit, 1) == 0);
        if (!XG_VERIFY("the Jolt backend loads", driver->SetPhysicsBackend("xgPhysicsJolt") && physics->IsAvailable()))
            return;
        TestWalls(rig, physics);
        TestLayers(rig, physics);
        TestTransmission(rig, physics);
        TestSmoothing(rig, physics);
        TestTime(rig);
        driver->SetPhysicsBackend(nullptr);
        TestCompound(rig);
    }

    verify::VerifyGroup _physics("physics", RunPhysics);
}
