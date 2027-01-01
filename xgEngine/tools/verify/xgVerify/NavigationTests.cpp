// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests for baking navmeshes from colliders and for the queries on them, through the navigation system and the Recast
// backend, in a world without a window or renderer.

#include <chrono>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <string>
#include <thread>
#include <vector>
#include "SceneRig.h"
#include "Verify.h"
#include "xgChunkFile.h"
#include "xgComponentData.h"
#include "xgNavigation.h"
#include "xgPhysics.h"
#include "xgResources.h"
#include "xgSceneDriver.h"

using namespace xg;
using verify::SceneRig;

namespace
{
    constexpr float Reach = 1.0f;
    constexpr float Radius = 0.4f;

    struct Point
    {
        float X = 0.0f;
        float Y = 0.0f;
        float Z = 0.0f;

        const float* Data() const { return &X; }
        float* Data() { return &X; }
    };

    float DistanceOf(const Point& a, const Point& b)
    {
        return std::sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
    }

    // An engine with the navigation backend and helpers to fill the scene and ask about it.
    struct World
    {
        SceneRig Rig{ { "system.component", "data.transform", "sim.physics", "sim.navigation", "scene.driver" } };
        ComponentDataRegistry* Data = Rig.Get<ComponentDataRegistry>();
        PhysicsSystem* Physics = Rig.Get<PhysicsSystem>();
        NavigationSystem* Navigation = Rig.Get<NavigationSystem>();
        NavmeshDesc Desc = DefaultNavmeshDesc();
        uint32_t Navmesh = 0;

        World() { Rig.Get<SceneDriver>()->SetNavigationBackend("xgNavigationRecast"); }

        ColliderShapeData* AddShape(ColliderPrimitive shape, Point at, Point size = {}, float radius = 0.0f, float height = 0.0f)
        {
            LastActor = Rig.CreateActor(at.X, at.Y, at.Z)->Id;
            auto* collider = static_cast<ColliderShapeData*>(Data->Add(Physics->GetColliderShapeType(), LastActor));
            *collider = {};
            collider->Shape = shape;
            std::memcpy(collider->Size, size.Data(), sizeof(size));
            collider->Radius = radius;
            collider->Height = height;
            return collider;
        }

        ColliderShapeData* AddBox(Point at, Point size) { return AddShape(ColliderPrimitive::Box, at, size); }

        // Its top at y = 0, around the origin.
        void AddGround(float width, float depth) { AddBox({ 0.0f, -0.5f, 0.0f }, { width, 1.0f, depth }); }

        bool Bake()
        {
            if (Navmesh != 0)
                Navigation->DestroyNavmesh(Navmesh);
            Navmesh = Navigation->CreateNavmesh(&Desc);
            return Navigation->Bake(Navmesh) && Navigation->WaitBake(Navmesh);
        }

        NavmeshInfo Info() const
        {
            NavmeshInfo info = {};
            Navigation->GetInfo(Navmesh, &info);
            return info;
        }

        template<typename T>
        T* AddData(const char* key, Point at, const T& value)
        {
            LastActor = Rig.CreateActor(at.X, at.Y, at.Z)->Id;
            return AddTo(key, LastActor, value);
        }

        template<typename T>
        T* AddTo(const char* key, ActorID actor, const T& value)
        {
            auto* data = static_cast<T*>(Data->Add(Data->FindType(key), actor));
            *data = value;
            return data;
        }

        // Frames of game time, 60 a second.
        void Play(float seconds)
        {
            const auto frames = static_cast<int>(std::lround(seconds * 60.0f));
            for (int i = 0; i < frames; ++i)
                Frame(1.0f / 60.0f);
        }

        void Frame(float dt)
        {
            const_cast<TimeState*>(Rig.GetEngine().GetTime())->DeltaTime = dt;
            FrameEvent event = {};
            event.Dt = 1.0f / 60.0f;
            for (const FramePhase phase : { FramePhase::FixedEnd, FramePhase::PreRender })
            {
                event.Phase = phase;
                Rig.Get<SceneDriver>()->OnFrame(&event);
            }
        }

        // Plays until no tile waits to be rebuilt.
        bool Settle()
        {
            for (int i = 0; i < 600; ++i)
            {
                Frame(1.0f / 60.0f);
                if (Navigation->GetPendingTiles() == 0)
                    return true;
                std::this_thread::sleep_for(std::chrono::milliseconds(5));
            }
            return false;
        }

        ActorID AddSurface(NavigationPlane plane = NavigationPlane::XZ, uint32_t agentType = 0)
        {
            NavSurfaceData surface = {};
            surface.Plane = plane;
            surface.AgentType = agentType;
            AddData(NavSurfaceDataKey, {}, surface);
            Surface = LastActor;
            return Surface;
        }

        bool BakeSurface()
        {
            if (!Navigation->BakeSurface(Surface))
                return false;
            Navmesh = Navigation->GetSurfaceNavmesh(Surface);
            return Navigation->WaitBake(Navmesh);
        }

        ActorID AddAgent(Point at, float speed = 4.0f)
        {
            NavAgentData agent = {};
            agent.Speed = speed;
            agent.Acceleration = 20.0f;
            agent.TurnSpeed = 720.0f;
            agent.StoppingDistance = 0.2f;
            agent.Flags = NavAgentFlags::Avoidance;
            agent.Priority = 50;
            AddData(NavAgentDataKey, at, agent);
            return LastActor;
        }

        Point Where(ActorID actor)
        {
            TransformData world = {};
            Rig.Get<TransformSystem>()->GetWorld(actor, &world);
            return { world.Position[0], world.Position[1], world.Position[2] };
        }

        NavigationAgentInfo Agent(ActorID actor) const
        {
            NavigationAgentInfo info = {};
            Navigation->GetAgent(actor, &info);
            return info;
        }

        bool Has(Point at, float reach = 0.15f, Point* nearest = nullptr)
        {
            Point found;
            const bool has = Navigation->Sample(Navmesh, at.Data(), reach, 0, found.Data());
            if (nearest)
                *nearest = found;
            return has;
        }

        NavigationPathStatus Path(Point from, Point to, float reach = Reach)
        {
            Corners.assign(64, {});
            const NavigationPathStatus status = Navigation->FindPath(Navmesh, from.Data(), to.Data(), reach, 0, Corners[0].Data(), 64, &Result);
            Corners.resize(static_cast<size_t>((std::min)(Result.PointCount, 64)));
            return status;
        }

        ActorID LastActor = 0;
        ActorID Surface = 0;
        std::vector<Point> Corners;
        NavigationPathResult Result = {};
    };

    void TestWithoutBackend()
    {
        SceneRig rig({ "system.component", "data.transform", "sim.physics", "sim.navigation", "scene.driver" });
        NavigationSystem* navigation = rig.Get<NavigationSystem>();
        if (!XG_VERIFY("the navigation system exists", navigation != nullptr))
            return;
        const NavmeshDesc desc = DefaultNavmeshDesc();
        const uint32_t navmesh = navigation->CreateNavmesh(&desc);
        const Point point;
        Point nearest;
        XG_VERIFY("without a backend nothing bakes", !navigation->IsAvailable() && navmesh != 0 && !navigation->Bake(navmesh) && !navigation->WaitBake(navmesh));
        XG_VERIFY("without a backend nothing is found", !navigation->Sample(navmesh, point.Data(), 1.0f, 0, nearest.Data())
            && navigation->FindPath(navmesh, point.Data(), point.Data(), 1.0f, 0, nullptr, 0, nullptr) == NavigationPathStatus::None
            && !navigation->Raycast(navmesh, point.Data(), point.Data(), 1.0f, 0, nullptr));
        XG_VERIFY("a missing backend module is refused", !rig.Get<SceneDriver>()->SetNavigationBackend("xgNoSuchNavigation") && !navigation->IsAvailable());

        NavmeshDesc bad = desc;
        bad.AgentRadius = 0.0f;
        XG_VERIFY("an agent without a radius is refused", navigation->CreateNavmesh(&bad) == 0);
        bad = desc;
        bad.AgentHeight = NAN;
        XG_VERIFY("a height that isn't a number is refused", navigation->CreateNavmesh(&bad) == 0);
        bad = desc;
        bad.Size = 4;
        XG_VERIFY("a description of the wrong size is refused", navigation->CreateNavmesh(&bad) == 0 && navigation->CreateNavmesh(nullptr) == 0);
    }

    void TestWall()
    {
        World world;
        if (!XG_VERIFY("the Recast backend loads", world.Navigation->IsAvailable()))
            return;
        world.AddGround(20.0f, 20.0f);
        world.AddBox({ -2.0f, 1.5f, 0.0f }, { 16.0f, 3.0f, 3.0f });
        XG_VERIFY("a scene bakes", world.Bake());
        const NavmeshInfo info = world.Info();
        XG_VERIFY("the bake says what it did", info.State == NavmeshState::Ready && info.ColliderCount == 2 && info.PolygonCount > 0 && info.TileCount > 0
            && info.FailedTiles == 0 && info.TilesDone == info.TilesTotal && info.BakeMs > 0.0f);

        Point nearest;
        XG_VERIFY("the open ground is on the navmesh", world.Has({ 0.0f, 0.5f, 6.0f }, 1.0f, &nearest));
        XG_CHECK_NEAR(nearest.Y, 0.0f, 0.1f);
        XG_CHECK_NEAR(nearest.Z, 6.0f, 1.0e-3f);
        XG_VERIFY("too far above it isn't", !world.Has({ 0.0f, 2.0f, 6.0f }, 1.0f));
        XG_VERIFY("there is no ground inside the wall", !world.Has({ -2.0f, 0.0f, 0.0f }, 1.0f));
        XG_VERIFY("an agent's radius from the wall there is none", !world.Has({ 0.0f, 0.0f, 1.5f + Radius * 0.5f }, 0.1f) && world.Has({ 0.0f, 0.0f, 1.5f + Radius * 1.75f }, 0.1f));
        XG_VERIFY("the top of the wall is ground of its own", world.Has({ -2.0f, 3.0f, 0.0f }));

        const Point from = { -6.0f, 0.0f, 6.0f };
        const Point to = { -6.0f, 0.0f, -6.0f };
        XG_VERIFY("a path leads around the wall", world.Path(from, to) == NavigationPathStatus::Complete);
        XG_VERIFY("it starts and ends where asked", world.Corners.size() >= 4 && DistanceOf(world.Corners.front(), from) < 0.1f && DistanceOf(world.Corners.back(), to) < 0.1f);
        float length = 0.0f;
        bool around = true;
        bool turned = false;
        for (size_t i = 0; i < world.Corners.size(); ++i)
        {
            const Point& corner = world.Corners[i];
            length += i > 0 ? DistanceOf(world.Corners[i - 1], corner) : 0.0f;
            const float past = (std::max)(corner.X - 6.0f, 0.0f);
            const float beside = (std::max)(std::fabs(corner.Z) - 1.5f, 0.0f);
            turned = turned || corner.X > 6.0f;
            around = around && std::sqrt(past * past + beside * beside) > Radius * 0.95f && corner.X < 7.5f;
        }
        XG_VERIFY("its corners pass the wall's open end, a radius away", turned && around);
        XG_CHECK_NEAR(length, world.Result.Length, 1.0e-3f);
        const float shortest = 2.0f * std::sqrt(12.4f * 12.4f + 4.1f * 4.1f) + 3.8f;
        XG_VERIFY("it is hardly longer than the shortest way", length > shortest - 0.6f && length < shortest * 1.08f);

        Point two[2];
        NavigationPathResult result = {};
        XG_VERIFY("a short buffer gets the first corners and the full count",
            world.Navigation->FindPath(world.Navmesh, from.Data(), to.Data(), Reach, 0, two[0].Data(), 2, &result) == NavigationPathStatus::Complete
            && result.PointCount == static_cast<int32_t>(world.Corners.size()) && DistanceOf(two[1], world.Corners[1]) < 1.0e-4f);
        XG_VERIFY("a path to where one stands is a path", world.Path(from, from) == NavigationPathStatus::Complete && world.Result.Length < 1.0e-3f);
        XG_VERIFY("no path starts off the navmesh", world.Path({ 50.0f, 0.0f, 0.0f }, to) == NavigationPathStatus::None && world.Result.PointCount == 0);

        XG_VERIFY("the top of the wall can't be reached", world.Path(from, { -2.0f, 3.0f, 0.0f }) == NavigationPathStatus::Partial);
        XG_VERIFY("so the path ends on the ground beside it", !world.Corners.empty() && world.Corners.back().Y < 0.2f && std::fabs(world.Corners.back().Z) < 2.5f);

        NavigationHit hit = {};
        XG_VERIFY("a straight walk into the wall is stopped", !world.Navigation->Raycast(world.Navmesh, from.Data(), to.Data(), Reach, 0, &hit));
        XG_CHECK_NEAR(hit.Point[2], 1.5f + Radius, 0.2f);
        XG_CHECK_NEAR(hit.Normal[2], 1.0f, 0.01f);
        XG_CHECK_NEAR(hit.Distance, 6.0f - hit.Point[2], 0.05f);
        const Point clear = { 7.0f, 0.0f, 7.0f };
        XG_VERIFY("a straight walk over open ground isn't", world.Navigation->Raycast(world.Navmesh, from.Data(), clear.Data(), Reach, 0, &hit));
        XG_CHECK_NEAR(hit.Point[0], 7.0f, 0.01f);
        const Point above = { -6.0f, 8.0f, 4.0f };
        XG_VERIFY("walking below a point isn't reaching it", !world.Navigation->Raycast(world.Navmesh, from.Data(), above.Data(), Reach, 0, &hit));
        XG_VERIFY("walking nowhere is", world.Navigation->Raycast(world.Navmesh, from.Data(), from.Data(), Reach, 0, nullptr));
    }

    void TestSlopesAndSteps()
    {
        World world;
        world.AddGround(40.0f, 20.0f);
        const auto ramp = [&](float z, float degrees)
        {
            const float angle = degrees * 0.0174532925f;
            const float run = 3.0f / std::tan(angle);
            ColliderShapeData* box = world.AddBox({ 0.0f, 0.0f, z }, { 3.0f / std::sin(angle), 0.4f, 3.0f });
            box->Center[0] = -run * 0.5f + 0.2f * std::sin(angle);
            box->Center[1] = 1.5f - 0.2f * std::cos(angle);
            box->Rotation[2] = degrees;
            world.AddBox({ 2.0f, 1.5f, z }, { 4.0f, 3.0f, 3.0f });
        };
        ramp(-5.0f, 30.0f);
        ramp(5.0f, 60.0f);
        world.AddBox({ 14.0f, 0.15f, 0.0f }, { 4.0f, 0.3f, 4.0f });
        world.AddBox({ -14.0f, 0.3f, 0.0f }, { 4.0f, 0.6f, 4.0f });
        XG_VERIFY("ramps and steps bake", world.Bake());
        const Point from = { 10.0f, 0.0f, 0.0f };
        XG_VERIFY("a gentle ramp leads up", world.Path(from, { 2.0f, 3.0f, -5.0f }) == NavigationPathStatus::Complete && world.Corners.back().Y > 2.8f);
        XG_VERIFY("a steep one doesn't", world.Path(from, { 2.0f, 3.0f, 5.0f }) == NavigationPathStatus::Partial);
        XG_VERIFY("a low step is walked up", world.Path(from, { 14.0f, 0.3f, 0.0f }, 0.15f) == NavigationPathStatus::Complete);
        XG_VERIFY("a high one isn't", world.Path(from, { -14.0f, 0.6f, 0.0f }, 0.15f) == NavigationPathStatus::Partial);

        world.Desc.StepHeight = 0.7f;
        world.Desc.MaxSlope = 65.0f;
        XG_VERIFY("a more able agent takes both", world.Bake() && world.Path(from, { 2.0f, 3.0f, 5.0f }) == NavigationPathStatus::Complete
            && world.Path(from, { -14.0f, 0.6f, 0.0f }, 0.15f) == NavigationPathStatus::Complete);
    }

    void TestRooms()
    {
        World world;
        world.AddGround(20.0f, 20.0f);
        world.AddBox({ 0.0f, 2.1f, 0.0f }, { 6.0f, 0.2f, 6.0f });
        XG_VERIFY("a tall enough ceiling leaves the ground below it", world.Bake() && world.Has({ 0.0f, 0.0f, 0.0f }) && world.Has({ 0.0f, 2.2f, 0.0f }));
        world.Desc.AgentHeight = 2.5f;
        XG_VERIFY("under a low one there is none", world.Bake() && !world.Has({ 0.0f, 0.0f, 0.0f }, 1.0f) && world.Has({ 0.0f, 2.2f, 0.0f }));
    }

    void TestWhatCounts()
    {
        World world;
        world.AddGround(30.0f, 10.0f);
        const auto obstacle = [&](float x) { return world.AddBox({ x, 1.0f, 0.0f }, { 2.0f, 2.0f, 2.0f }); };
        const auto body = [&](PhysicsMotionType motion, RigidBodyFlags flags = RigidBodyFlags::None)
        {
            auto* data = static_cast<RigidBodyData*>(world.Data->Add(world.Physics->GetRigidBodyType(), world.LastActor));
            *data = {};
            data->MotionType = motion;
            data->Flags = flags;
        };
        obstacle(-12.0f);
        obstacle(-8.0f)->Flags = ColliderFlags::Trigger;
        obstacle(-4.0f);
        body(PhysicsMotionType::Dynamic);
        obstacle(0.0f);
        body(PhysicsMotionType::Kinematic);
        obstacle(4.0f);
        body(PhysicsMotionType::Static);
        obstacle(8.0f);
        body(PhysicsMotionType::Static, RigidBodyFlags::Disabled);
        obstacle(12.0f);
        world.Rig.Graph().SetLayer(world.LastActor, 3);
        XG_VERIFY("colliders bake", world.Bake() && world.Info().ColliderCount == 4);
        XG_VERIFY("a collider without a body and a static body are in the way", !world.Has({ -12.0f, 0.0f, 0.0f }) && !world.Has({ 4.0f, 0.0f, 0.0f }));
        XG_VERIFY("a trigger isn't", world.Has({ -8.0f, 0.0f, 0.0f }));
        XG_VERIFY("moving bodies aren't", world.Has({ -4.0f, 0.0f, 0.0f }) && world.Has({ 0.0f, 0.0f, 0.0f }));
        XG_VERIFY("a disabled body isn't", world.Has({ 8.0f, 0.0f, 0.0f }));
        XG_VERIFY("another layer is, without a mask", !world.Has({ 12.0f, 0.0f, 0.0f }));
        world.Desc.LayerMask = 1u;
        XG_VERIFY("with one it isn't", world.Bake() && world.Info().ColliderCount == 3 && world.Has({ 12.0f, 0.0f, 0.0f }) && !world.Has({ 4.0f, 0.0f, 0.0f }));

        world.Desc.BoundsMin[0] = -6.0f;
        world.Desc.BoundsMin[1] = -1.0f;
        world.Desc.BoundsMin[2] = -3.0f;
        world.Desc.BoundsMax[0] = 2.0f;
        world.Desc.BoundsMax[1] = 5.0f;
        world.Desc.BoundsMax[2] = 5.0f;
        XG_VERIFY("bounds limit the navmesh", world.Bake() && world.Has({ -5.8f, 0.0f, 2.0f }) && !world.Has({ -6.4f, 0.0f, 2.0f }) && world.Has({ 1.8f, 0.0f, 2.0f })
            && !world.Has({ 2.4f, 0.0f, 2.0f }) && world.Has({ 0.0f, 0.0f, -2.8f }) && !world.Has({ 0.0f, 0.0f, -3.4f }));
        XG_VERIFY("the ground's own edge still keeps its distance", world.Has({ 0.0f, 0.0f, 4.4f }) && !world.Has({ 0.0f, 0.0f, 4.9f }));
    }

    void TestShapes()
    {
        World world;
        world.AddGround(30.0f, 10.0f);
        world.AddShape(ColliderPrimitive::Sphere, { -10.0f, 0.5f, 0.0f }, {}, 1.5f);
        world.AddShape(ColliderPrimitive::Capsule, { -5.0f, 1.5f, 0.0f }, {}, 0.8f, 3.0f);
        world.AddShape(ColliderPrimitive::Cylinder, { 0.0f, 1.0f, 0.0f }, {}, 1.5f, 2.0f);
        world.AddBox({ 5.0f, 1.0f, 0.0f }, { 4.0f, 2.0f, 0.5f })->Rotation[1] = 90.0f;
        world.AddBox({ 10.0f, 1.0f, 0.0f }, { 1.0f, 1.0f, 1.0f });
        TransformData local = IdentityTransformData();
        local.Position[0] = 10.0f;
        local.Position[1] = 1.0f;
        local.Scale[0] = 1.0f;
        local.Scale[1] = 2.0f;
        local.Scale[2] = 4.0f;
        world.Rig.Get<TransformSystem>()->SetLocal(world.LastActor, &local);
        XG_VERIFY("every primitive bakes", world.Bake() && world.Info().ColliderCount == 6);
        XG_VERIFY("none has ground inside", !world.Has({ -10.0f, 0.0f, 0.0f }, 0.5f) && !world.Has({ -5.0f, 0.0f, 0.0f }, 0.5f) && !world.Has({ 0.0f, 0.0f, 0.0f }, 0.5f));
        XG_VERIFY("a cylinder keeps agents a radius away", !world.Has({ 1.7f, 0.0f, 0.0f }) && world.Has({ 2.2f, 0.0f, 0.0f }) && world.Has({ 0.0f, 2.0f, 0.0f }));
        XG_VERIFY("a turned box lies the other way", !world.Has({ 5.0f, 0.0f, 1.8f }) && world.Has({ 6.2f, 0.0f, 0.0f }) && world.Has({ 5.0f, 0.0f, 2.8f }));
        XG_VERIFY("a scaled box is as large as it looks", !world.Has({ 10.0f, 0.0f, 1.8f }) && world.Has({ 11.3f, 0.0f, 0.0f }));
    }

    void AddChunk(std::string& file, uint32_t tag, const void* data, size_t size)
    {
        const ChunkHeader header = { tag, 0, size, 0 };
        file.append(reinterpret_cast<const char*>(&header), sizeof(header));
        file.append(static_cast<const char*>(data), size);
        file.append((8 - size % 8) % 8, '\0');
    }

    // A model whose collision is one square of floor, two triangles facing up, 10 m wide.
    void WriteFloorModel(const std::filesystem::path& folder, const char* name, const ResourceGUID& guid)
    {
        const float vertices[12] = { -5.0f, 0.0f, -5.0f, -5.0f, 0.0f, 5.0f, 5.0f, 0.0f, 5.0f, 5.0f, 0.0f, -5.0f };
        const uint32_t indices[6] = { 0, 1, 2, 0, 2, 3 };
        uint32_t head[12] = { 1, 2 };
        const ResourceGUID whole = { 0, 1 };
        std::string item(reinterpret_cast<const char*>(&whole), sizeof(whole));
        AddChunk(item, MakeChunkTag('C', 'L', 'H', 'D'), head, sizeof(head));
        AddChunk(item, MakeChunkTag('M', 'V', 'T', 'X'), vertices, sizeof(vertices));
        AddChunk(item, MakeChunkTag('M', 'I', 'D', 'X'), indices, sizeof(indices));
        const ChunkFileHeader header = { ChunkFileMagic, ChunkFileVersion, MakeChunkTag('X', 'D', 'C', ' '), 0, guid };
        std::string file(reinterpret_cast<const char*>(&header), sizeof(header));
        AddChunk(file, ChunkTagItem, item.data(), item.size());
        std::ofstream(folder / (std::string(name) + ".xdc"), std::ios::binary).write(file.data(), static_cast<std::streamsize>(file.size()));
    }

    void TestModels()
    {
        const std::filesystem::path folder = std::filesystem::temp_directory_path()
            / ("xgVerify.navigation." + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
        std::filesystem::remove_all(folder);
        std::filesystem::create_directories(folder);
        const char* name = "00000000000000000000000000000a11";
        ResourceGUID guid = {};
        ParseResourceGUID(name, std::strlen(name), &guid);
        WriteFloorModel(folder, name, guid);

        World world;
        ResourceSystem* resources = world.Rig.Get<ResourceSystem>();
        resources->AddDirectorySource(world.Rig.ModuleId(), folder.string().c_str());
        const auto add = [&](float x, float mirror, const ResourceGUID& model)
        {
            const ActorID actor = world.Rig.CreateActor(x, 0.0f, 0.0f)->Id;
            TransformData local = IdentityTransformData();
            local.Position[0] = x;
            local.Scale[0] = mirror;
            world.Rig.Get<TransformSystem>()->SetLocal(actor, &local);
            auto* mesh = static_cast<ColliderMeshData*>(world.Data->Add(world.Physics->GetColliderMeshType(), actor));
            *mesh = {};
            mesh->Mode = ColliderMeshMode::TriangleMesh;
            mesh->Mesh = model;
        };
        add(0.0f, 1.0f, guid);
        add(20.0f, -1.0f, guid);
        add(40.0f, 1.0f, { 0, 0xbad });
        const ResourceID id = { guid, {} };
        const ResourceHandle handle = resources->Acquire(world.Rig.ModuleId(), resources->FindType(CollisionResourceType), &id);
        XG_VERIFY("the model loads", resources->Wait(handle) == ResourceState::Ready);
        XG_VERIFY("a model's triangles are ground", world.Bake() && world.Info().ColliderCount == 2 && world.Has({ 2.0f, 0.0f, 0.0f }));
        XG_VERIFY("a model without collision is reported", world.Info().MissingCollisions == 1);
        XG_VERIFY("a mirrored one's too", world.Has({ 22.0f, 0.0f, 0.0f }));
        XG_VERIFY("with nothing between them", !world.Has({ 10.0f, 0.0f, 0.0f }, 1.0f));
        resources->Release(world.Rig.ModuleId(), handle);
        std::filesystem::remove_all(folder);
    }

    void TestTopDown()
    {
        World ground;
        ground.AddGround(20.0f, 20.0f);
        ground.AddBox({ -2.0f, 1.5f, 0.0f }, { 16.0f, 3.0f, 3.0f });
        World flat;
        flat.Desc.Plane = NavigationPlane::XY;
        flat.AddBox({ 0.0f, 0.0f, 0.5f }, { 20.0f, 20.0f, 1.0f });
        flat.AddBox({ -2.0f, 0.0f, -1.5f }, { 16.0f, 3.0f, 3.0f });
        XG_VERIFY("a top-down level bakes", ground.Bake() && flat.Bake());
        Point nearest;
        XG_VERIFY("its floor is the XY plane", flat.Has({ 0.0f, 6.0f, -0.4f }, 1.0f, &nearest));
        XG_CHECK_NEAR(nearest.Y, 6.0f, 1.0e-3f);
        XG_CHECK_NEAR(nearest.Z, 0.0f, 0.1f);
        XG_VERIFY("a path in it goes around", flat.Path({ -6.0f, 6.0f, 0.0f }, { -6.0f, -6.0f, 0.0f }) == NavigationPathStatus::Complete
            && ground.Path({ -6.0f, 0.0f, 6.0f }, { -6.0f, 0.0f, -6.0f }) == NavigationPathStatus::Complete);
        bool same = flat.Corners.size() == ground.Corners.size();
        for (size_t i = 0; same && i < flat.Corners.size(); ++i)
            same = DistanceOf({ flat.Corners[i].X, -flat.Corners[i].Z, flat.Corners[i].Y }, ground.Corners[i]) < 1.0e-3f;
        XG_VERIFY("just as in the same level on XZ", same);
        NavigationHit hit = {};
        const Point from = { -6.0f, 6.0f, 0.0f };
        const Point to = { -6.0f, -6.0f, 0.0f };
        XG_VERIFY("and so does a wall in the way", !flat.Navigation->Raycast(flat.Navmesh, from.Data(), to.Data(), Reach, 0, &hit) && hit.Normal[1] > 0.99f);
    }

    void TestTiles()
    {
        World world;
        world.AddGround(100.0f, 100.0f);
        world.Desc.TileCells = 32;
        XG_VERIFY("a level of many tiles bakes", world.Bake() && world.Info().TileCount > 400 && world.Info().FailedTiles == 0);
        XG_VERIFY("a path crosses them all", world.Path({ -48.0f, 0.0f, -48.0f }, { 48.0f, 0.0f, 48.0f }) == NavigationPathStatus::Complete);
        XG_CHECK_NEAR(world.Result.Length, 96.0f * std::sqrt(2.0f), 0.5f);
        NavigationHit hit = {};
        const Point from = { -48.0f, 0.0f, -48.0f };
        const Point to = { 48.0f, 0.0f, 48.0f };
        XG_VERIFY("and so does a straight walk, through the corners of the tiles", world.Navigation->Raycast(world.Navmesh, from.Data(), to.Data(), Reach, 0, &hit));
        bool clear = true;
        for (int i = 0; i < 360; ++i)
        {
            const float angle = static_cast<float>(i) * 0.0174532925f;
            const Point around = { std::cos(angle) * 48.0f, 0.0f, std::sin(angle) * 48.0f };
            const Point center;
            clear = clear && world.Navigation->Raycast(world.Navmesh, center.Data(), around.Data(), Reach, 0, nullptr);
        }
        XG_VERIFY("in every direction", clear);

        world.Desc.CellSize = 0.001f;
        world.Desc.TileCells = 16;
        XG_VERIFY("too many tiles are refused", !world.Bake() && world.Info().State == NavmeshState::Failed);
    }

    void TestBaking()
    {
        World world;
        world.AddGround(20.0f, 20.0f);
        XG_VERIFY("the first bake is done", world.Bake());
        world.AddBox({ 0.0f, 1.0f, 0.0f }, { 4.0f, 2.0f, 4.0f });
        XG_VERIFY("another starts", world.Navigation->Bake(world.Navmesh) && world.Info().State == NavmeshState::Baking);
        XG_VERIFY("the last navmesh answers meanwhile", world.Has({ 0.0f, 0.0f, 0.0f }));
        const FrameEvent frame = { FramePhase::FixedEnd, 1.0f / 60.0f, 0u, 0u, nullptr };
        const auto start = std::chrono::steady_clock::now();
        while (world.Info().State == NavmeshState::Baking && std::chrono::steady_clock::now() - start < std::chrono::seconds(20))
            world.Rig.Get<SceneDriver>()->OnFrame(&frame);
        XG_VERIFY("a later frame swaps the new one in", world.Info().State == NavmeshState::Ready && !world.Has({ 0.0f, 0.0f, 0.0f }));

        world.Navigation->Bake(world.Navmesh);
        world.Navigation->CancelBake(world.Navmesh);
        XG_VERIFY("a cancelled bake leaves the last navmesh", world.Info().State == NavmeshState::Ready && world.Has({ 5.0f, 0.0f, 0.0f }));
        world.Navigation->Bake(world.Navmesh);
        XG_VERIFY("a second bake takes the place of a running one", world.Navigation->Bake(world.Navmesh) && world.Navigation->WaitBake(world.Navmesh));
        world.Navigation->Bake(world.Navmesh);
        world.Navigation->DestroyNavmesh(world.Navmesh);
        XG_VERIFY("a navmesh can go while it bakes", !world.Has({ 5.0f, 0.0f, 0.0f }));

        world.Navmesh = world.Navigation->CreateNavmesh(&world.Desc);
        world.Navigation->Bake(world.Navmesh);
        world.Rig.Get<SceneDriver>()->SetNavigationBackend(nullptr);
        XG_VERIFY("so can the backend", !world.Navigation->IsAvailable() && world.Info().State == NavmeshState::Empty && !world.Has({ 5.0f, 0.0f, 0.0f }));

        World empty;
        XG_VERIFY("an empty scene bakes to an empty navmesh", empty.Bake() && empty.Info().PolygonCount == 0 && !empty.Has({ 0.0f, 0.0f, 0.0f }, 5.0f));
    }

    void TestAreas()
    {
        World world;
        world.AddGround(20.0f, 20.0f);
        world.AddData(NavAreaDataKey, { 0.0f, 0.0f, 0.0f }, NavAreaData{ 3, {}, { 4.0f, 2.0f, 16.0f } });
        world.AddSurface();
        NavigationSettings settings = DefaultNavigationSettings();
        settings.AreaCosts[3] = 10.0f;
        world.Navigation->SetSettings(&settings);
        XG_VERIFY("a surface bakes", world.BakeSurface());
        const Point from = { -8.0f, 0.0f, 0.0f };
        const Point to = { 8.0f, 0.0f, 0.0f };
        XG_VERIFY("an agent walks around ground that costs more", world.Path(from, to) == NavigationPathStatus::Complete && world.Result.Length > 20.0f);
        XG_CHECK_NEAR(world.Result.Cost, world.Result.Length, 0.1f);
        settings.AreaCosts[3] = 1.1f;
        world.Navigation->SetSettings(&settings);
        XG_VERIFY("a new cost needs no bake", world.Path(from, to) == NavigationPathStatus::Complete && world.Result.Length < 16.1f);
        XG_CHECK_NEAR(world.Result.Cost, 16.4f, 0.1f);
        Point nearest;
        NavigationPathResult result = {};
        world.Navigation->FindPath(world.Navmesh, from.Data(), to.Data(), Reach, 1u << 3, nullptr, 0, &result);
        XG_VERIFY("an agent that may not enter it walks around", result.Status == NavigationPathStatus::Complete && result.Length > 20.0f);
        const Point middle;
        XG_VERIFY("and finds no ground there", !world.Navigation->Sample(world.Navmesh, middle.Data(), 1.0f, 1u << 3, nearest.Data()) && world.Has(middle));

        World blocked;
        blocked.AddGround(20.0f, 20.0f);
        blocked.AddData(NavAreaDataKey, {}, NavAreaData{ NavigationAreaNotWalkable, {}, { 4.0f, 1.0f, 4.0f } });
        blocked.AddSurface();
        blocked.BakeSurface();
        XG_VERIFY("a Not Walkable area is a hole", !blocked.Has(middle, 1.0f) && !blocked.Has({ 2.0f + Radius * 0.5f, 0.0f, 0.0f }, 0.1f) && blocked.Has({ 2.0f + Radius * 1.75f, 0.0f, 0.0f }, 0.1f));

        World turned;
        turned.AddGround(20.0f, 20.0f);
        turned.AddData(NavAreaDataKey, {}, NavAreaData{ 4, {}, { 8.0f, 2.0f, 2.0f } });
        TransformData local = { { 0.0f, 0.0f, 0.0f }, { 0.0f, 0.38268343f, 0.0f, 0.92387953f }, { 1.0f, 1.0f, 1.0f } };
        turned.Rig.Get<TransformSystem>()->SetLocal(turned.LastActor, &local);
        turned.AddSurface();
        turned.BakeSurface();
        const Point along = { 2.0f, 0.0f, -2.0f };
        const Point across = { 2.0f, 0.0f, 2.0f };
        XG_VERIFY("an area turns with its actor", !turned.Navigation->Sample(turned.Navmesh, along.Data(), 0.3f, 1u << 4, nearest.Data())
            && turned.Navigation->Sample(turned.Navmesh, across.Data(), 0.3f, 1u << 4, nearest.Data()));

        NavigationTileMesh tile = {};
        int32_t triangles = 0;
        int32_t mud = 0;
        float edges = 0.0f;
        for (int32_t i = 0; world.Navigation->GetTile(world.Navmesh, i, &tile); ++i)
        {
            std::vector<float> corners(static_cast<size_t>(tile.TriangleCount) * 9);
            std::vector<uint32_t> areas(static_cast<size_t>(tile.TriangleCount));
            std::vector<float> lines(static_cast<size_t>(tile.EdgeCount) * 6);
            NavigationTileMesh full = {};
            full.Triangles = corners.data();
            full.Areas = areas.data();
            full.TriangleCapacity = tile.TriangleCount;
            full.Edges = lines.data();
            full.EdgeCapacity = tile.EdgeCount;
            world.Navigation->GetTile(world.Navmesh, i, &full);
            triangles += full.TriangleCount;
            for (size_t t = 0; t < areas.size(); ++t)
                mud += areas[t] == 3 && std::fabs(corners[t * 9]) < 2.3f;
            for (size_t e = 0; e < lines.size(); e += 6)
                edges += std::hypot(lines[e] - lines[e + 3], lines[e + 2] - lines[e + 5]);
            tile = {};
        }
        XG_VERIFY("its tiles can be drawn", triangles > 0 && mud > 0);
        XG_CHECK_NEAR(edges, 4.0f * (20.0f - 2.0f * Radius), 0.8f);
    }

    void TestLinks()
    {
        const Point low = { -8.0f, 0.0f, 0.0f };
        const Point high = { 6.0f, 3.0f, 0.0f };
        for (const bool both : { false, true })
        {
            World world;
            world.AddGround(20.0f, 10.0f);
            world.AddBox({ 6.0f, 1.5f, 0.0f }, { 6.0f, 3.0f, 10.0f });
            world.AddSurface();
            XG_VERIFY("without a link the ledge is out of reach", world.BakeSurface() && world.Path(low, high) == NavigationPathStatus::Partial);
            NavLinkData link = {};
            const Point start = { 0.0f, 0.0f, 0.0f };
            const Point end = { -2.0f, -3.0f, 0.0f };
            std::memcpy(link.Start, start.Data(), sizeof(start));
            std::memcpy(link.End, end.Data(), sizeof(end));
            link.Direction = both ? NavLinkDirection::BothWays : NavLinkDirection::OneWay;
            link.Area = 2;
            world.AddData(NavLinkDataKey, { 4.0f, 3.0f, 0.0f }, link);
            NavigationInputs now = {};
            NavigationInputs baked = {};
            world.Navigation->GetSurfaceInputs(world.Surface, &now);
            world.Navigation->GetBakedInputs(world.Surface, &baked);
            XG_VERIFY("a new link makes the navmesh out of date", now.Links != baked.Links && now.Colliders == baked.Colliders && now.Areas == baked.Areas);
            world.BakeSurface();
            XG_VERIFY("a link leads down", world.Path(high, low) == NavigationPathStatus::Complete && world.Result.LinkCount == 1);
            XG_VERIFY("its area costs", world.Result.Cost > world.Result.Length + 3.0f);
            XG_VERIFY("and up only when it goes both ways", (world.Path(low, high) == NavigationPathStatus::Complete) == both);
            NavigationPathResult result = {};
            world.Navigation->FindPath(world.Navmesh, high.Data(), low.Data(), Reach, 1u << 2, nullptr, 0, &result);
            XG_VERIFY("an agent that may not jump doesn't", result.Status == NavigationPathStatus::Partial);

            const ActorID agent = world.AddAgent(high);
            world.Frame(1.0f / 60.0f);
            world.Navigation->MoveAgent(agent, low.Data());
            bool linked = false;
            for (int i = 0; i < 600 && world.Agent(agent).Status != NavigationAgentStatus::Arrived; ++i)
            {
                world.Frame(1.0f / 60.0f);
                linked = linked || world.Agent(agent).IsOnLink != 0;
            }
            XG_VERIFY("an agent crosses it", linked && world.Agent(agent).Status == NavigationAgentStatus::Arrived && std::fabs(world.Where(agent).Y) < 0.2f);
        }
    }

    void TestSaving()
    {
        World world;
        world.AddGround(40.0f, 40.0f);
        world.AddBox({ 0.0f, 1.0f, 0.0f }, { 4.0f, 2.0f, 30.0f });
        world.AddSurface();
        XG_VERIFY("a baked surface can be saved", world.BakeSurface());
        const uint64_t size = world.Navigation->SaveSurface(world.Surface, nullptr, 0);
        std::vector<uint8_t> bytes(size);
        XG_VERIFY("into a buffer", size > 200 && world.Navigation->SaveSurface(world.Surface, bytes.data(), size - 1) == size && bytes[0] == 0
            && world.Navigation->SaveSurface(world.Surface, bytes.data(), size) == size && bytes[0] == 'X');
        std::vector<uint8_t> again(size);
        world.BakeSurface();
        world.Navigation->SaveSurface(world.Surface, again.data(), size);
        XG_VERIFY("the same scene gives the same file", again == bytes);

        const std::filesystem::path root = std::filesystem::temp_directory_path() / ("xgVerify.navmesh." + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
        std::filesystem::create_directories(root);
        const ResourceGUID guid = { 0x1234, 0x5678 };
        const auto write = [&](const std::vector<uint8_t>& navmesh)
        {
            std::vector<uint8_t> file;
            const auto put = [&](const void* data, size_t count) { file.insert(file.end(), static_cast<const uint8_t*>(data), static_cast<const uint8_t*>(data) + count); };
            const ChunkHeader inner = { MakeChunkTag('N', 'V', 'M', 'S'), 0, navmesh.size(), 0 };
            const ResourceGUID item = { 0, 1 };
            const ChunkHeader outer = { ChunkTagItem, 0, sizeof(item) + sizeof(inner) + navmesh.size(), 0 };
            ChunkFileHeader header = {};
            header.Magic = ChunkFileMagic;
            header.Version = ChunkFileVersion;
            put(&header, sizeof(header));
            put(&outer, sizeof(outer));
            put(&item, sizeof(item));
            put(&inner, sizeof(inner));
            put(navmesh.data(), navmesh.size());
            char text[ResourceIDTextCapacity] = {};
            const ResourceID id = { guid, {} };
            FormatResourceID(&id, text, ResourceIDTextCapacity);
            std::ofstream(root / (std::string(text) + ".xdn"), std::ios::binary).write(reinterpret_cast<const char*>(file.data()), static_cast<std::streamsize>(file.size()));
        };
        write(bytes);

        World other;
        auto* resources = other.Rig.Get<ResourceSystem>();
        resources->AddDirectorySource(other.Rig.ModuleId(), root.string().c_str());
        other.AddSurface();
        const auto surface = [&] { return static_cast<NavSurfaceData*>(other.Data->Get(other.Data->FindType(NavSurfaceDataKey), other.Surface)); };
        surface()->Navmesh = guid;
        other.Frame(0.0f);
        other.Navmesh = other.Navigation->GetSurfaceNavmesh(other.Surface);
        const NavmeshInfo info = other.Info();
        world.Navmesh = world.Navigation->GetSurfaceNavmesh(world.Surface);
        XG_VERIFY("another scene loads it", info.State == NavmeshState::Ready && info.TileCount == world.Info().TileCount && info.PolygonCount == world.Info().PolygonCount
            && info.ColliderCount == 2);
        const Point from = { -10.0f, 0.0f, 0.0f };
        const Point to = { 10.0f, 0.0f, 0.0f };
        world.Path(from, to);
        XG_VERIFY("and finds the same path", other.Path(from, to) == NavigationPathStatus::Complete && std::fabs(other.Result.Length - world.Result.Length) < 1.0e-4f);
        NavigationInputs saved = {};
        NavigationInputs now = {};
        XG_VERIFY("it knows what it was baked from", other.Navigation->GetBakedInputs(other.Surface, &saved) && world.Navigation->GetSurfaceInputs(world.Surface, &now)
            && std::memcmp(&saved, &now, sizeof(now)) == 0);
        XG_VERIFY("by agent type", other.Navigation->FindNavmesh(0, from.Data(), 1.0f) == other.Navmesh && other.Navigation->FindNavmesh(1, from.Data(), 1.0f) == 0);

        surface()->Navmesh = {};
        other.Frame(0.0f);
        XG_VERIFY("without the asset it is gone", other.Navigation->GetSurfaceNavmesh(other.Surface) == 0);

        for (size_t at = 0; at < bytes.size(); at += bytes.size() / 40)
        {
            std::vector<uint8_t> cut(bytes.begin(), bytes.begin() + static_cast<std::ptrdiff_t>(at));
            write(cut);
            resources->Invalidate(&guid);
            surface()->Navmesh = guid;
            other.Frame(0.0f);
            surface()->Navmesh = {};
            other.Frame(0.0f);
        }
        write(std::vector<uint8_t>(bytes.begin(), bytes.begin() + static_cast<std::ptrdiff_t>(bytes.size() / 2)));
        resources->Invalidate(&guid);
        surface()->Navmesh = guid;
        other.Frame(0.0f);
        XG_VERIFY("a file that was cut short is refused", other.Navigation->GetSurfaceNavmesh(other.Surface) == 0);
        std::error_code ignored;
        std::filesystem::remove_all(root, ignored);

        world.AddBox({ 15.0f, 0.5f, 0.0f }, { 1.0f, 1.0f, 1.0f });
        NavigationInputs changed = {};
        world.Navigation->GetSurfaceInputs(world.Surface, &changed);
        XG_VERIFY("a new collider makes it out of date", changed.Colliders != now.Colliders && changed.Surface == now.Surface && changed.AgentType == now.AgentType);
        const ActorID box = world.LastActor;
        world.Rig.MoveActor(box, 15.0f, 0.5f, 0.1f);
        NavigationInputs moved = {};
        world.Navigation->GetSurfaceInputs(world.Surface, &moved);
        XG_VERIFY("so does one that moved", moved.Colliders != changed.Colliders);
        world.Data->Remove(world.Physics->GetColliderShapeType(), box);
        world.Navigation->GetSurfaceInputs(world.Surface, &moved);
        XG_VERIFY("and putting everything back makes it fit again", std::memcmp(&moved, &now, sizeof(now)) == 0);
        NavigationSettings settings = DefaultNavigationSettings();
        settings.AgentTypes[0].Radius = 0.5f;
        world.Navigation->SetSettings(&settings);
        world.Navigation->GetSurfaceInputs(world.Surface, &moved);
        XG_VERIFY("a new agent size makes it out of date", moved.AgentType != now.AgentType && moved.Colliders == now.Colliders);
        world.Navigation->ClearSurface(world.Surface);
        XG_VERIFY("a cleared surface has no navmesh", world.Navigation->GetSurfaceNavmesh(world.Surface) == 0);
    }

    void TestAgents()
    {
        World world;
        world.AddGround(30.0f, 30.0f);
        world.AddBox({ 0.0f, 1.5f, 0.0f }, { 2.0f, 3.0f, 16.0f });
        world.AddSurface();
        world.BakeSurface();
        const ActorID agent = world.AddAgent({ -8.0f, 0.9f, 0.0f });
        const Point to = { 8.0f, 0.0f, 0.0f };
        XG_VERIFY("an agent takes a target", world.Navigation->MoveAgent(agent, to.Data()) && world.Agent(agent).Status == NavigationAgentStatus::Moving);
        XG_VERIFY("other actors don't", !world.Navigation->MoveAgent(world.Surface, to.Data()));
        world.Frame(0.0f);
        XG_VERIFY("paused it stands still", DistanceOf(world.Where(agent), { -8.0f, 0.9f, 0.0f }) < 1.0e-4f);

        bool clear = true;
        bool level = true;
        float fastest = 0.0f;
        Point last = world.Where(agent);
        int frames = 0;
        for (; frames < 1200 && world.Agent(agent).Status != NavigationAgentStatus::Arrived; ++frames)
        {
            world.Frame(1.0f / 60.0f);
            const Point at = world.Where(agent);
            clear = clear && !(std::fabs(at.X) < 1.0f + Radius * 0.8f && std::fabs(at.Z) < 8.0f + Radius * 0.8f);
            level = level && std::fabs(at.Y - 0.9f) < 0.15f;
            fastest = (std::max)(fastest, DistanceOf(at, last) * 60.0f);
            last = at;
        }
        XG_VERIFY("it arrives", world.Agent(agent).Status == NavigationAgentStatus::Arrived && std::hypot(last.X - 8.0f, last.Z) < 0.3f);
        XG_VERIFY("around the wall, not through it", clear);
        XG_VERIFY("its middle keeps its height over the ground", level);
        XG_VERIFY("no faster than its speed", fastest < 4.2f && fastest > 3.5f);
        TransformData pose = {};
        world.Rig.Get<TransformSystem>()->GetWorld(agent, &pose);
        XG_VERIFY("it turned, upright", std::fabs(pose.Rotation[0]) < 1.0e-3f && std::fabs(pose.Rotation[2]) < 1.0e-3f && std::fabs(pose.Rotation[1]) > 0.1f);
        world.Play(1.0f);
        XG_VERIFY("then it stays", DistanceOf(world.Where(agent), last) < 0.3f && world.Agent(agent).Status == NavigationAgentStatus::Arrived);

        world.Navigation->MoveAgent(agent, Point{ -8.0f, 0.0f, 0.0f }.Data());
        world.Play(0.5f);
        world.Navigation->StopAgent(agent);
        world.Play(1.0f);
        last = world.Where(agent);
        world.Play(0.5f);
        XG_VERIFY("it stops when told", world.Agent(agent).Status == NavigationAgentStatus::Idle && DistanceOf(world.Where(agent), last) < 0.01f);
        world.Rig.MoveActor(agent, 8.0f, 0.9f, 10.0f);
        world.Play(0.2f);
        XG_VERIFY("the game can put it elsewhere", DistanceOf(world.Where(agent), { 8.0f, 0.9f, 10.0f }) < 0.1f);
        world.Rig.MoveActor(agent, 80.0f, 0.9f, 10.0f);
        world.Play(0.2f);
        XG_VERIFY("off the navmesh it says so", world.Agent(agent).Status == NavigationAgentStatus::OffNavmesh);

        World meeting;
        meeting.AddGround(30.0f, 30.0f);
        meeting.AddSurface();
        meeting.BakeSurface();
        const ActorID left = meeting.AddAgent({ -6.0f, 0.0f, 0.0f });
        const ActorID right = meeting.AddAgent({ 6.0f, 0.0f, 0.05f });
        static_cast<NavAgentData*>(meeting.Data->Get(meeting.Data->FindType(NavAgentDataKey), right))->Priority = 10;
        meeting.Navigation->MoveAgent(left, Point{ 6.0f, 0.0f, 0.0f }.Data());
        meeting.Navigation->MoveAgent(right, Point{ -6.0f, 0.0f, 0.0f }.Data());
        float nearest = 100.0f;
        float leftAside = 0.0f;
        float rightAside = 0.0f;
        for (int i = 0; i < 600; ++i)
        {
            meeting.Frame(1.0f / 60.0f);
            const Point a = meeting.Where(left);
            const Point b = meeting.Where(right);
            nearest = (std::min)(nearest, DistanceOf(a, b));
            leftAside = (std::max)(leftAside, std::fabs(a.Z));
            rightAside = (std::max)(rightAside, std::fabs(b.Z));
        }
        XG_VERIFY("two agents pass each other", meeting.Agent(left).Status == NavigationAgentStatus::Arrived && meeting.Agent(right).Status == NavigationAgentStatus::Arrived
            && nearest > Radius * 1.6f);
        XG_VERIFY("the one with the lower priority gives way", rightAside > 0.5f && leftAside < 0.2f);

        meeting.Navigation->ResetPlay();
        XG_VERIFY("when play stops they forget their targets", meeting.Agent(left).Status == NavigationAgentStatus::Idle);

        World island;
        island.AddGround(10.0f, 10.0f);
        island.AddBox({ 20.0f, -0.5f, 0.0f }, { 10.0f, 1.0f, 10.0f });
        island.AddSurface();
        island.BakeSurface();
        const ActorID lost = island.AddAgent({ 0.0f, 0.0f, 0.0f });
        island.Navigation->MoveAgent(lost, Point{ 20.0f, 0.0f, 0.0f }.Data());
        island.Play(4.0f);
        XG_VERIFY("it goes as near as it can and says so", island.Agent(lost).Status == NavigationAgentStatus::Unreachable && island.Where(lost).X > 4.0f);

        World flat;
        flat.AddBox({ 0.0f, 0.0f, 0.5f }, { 30.0f, 30.0f, 1.0f });
        flat.AddBox({ 0.0f, 0.0f, -0.5f }, { 2.0f, 10.0f, 1.0f });
        flat.AddSurface(NavigationPlane::XY);
        XG_VERIFY("a top-down surface bakes", flat.BakeSurface());
        const ActorID top = flat.AddAgent({ -6.0f, 0.0f, -0.2f });
        flat.Navigation->MoveAgent(top, Point{ 6.0f, 0.0f, 0.0f }.Data());
        flat.Play(1.0f);
        flat.Rig.Get<TransformSystem>()->GetWorld(top, &pose);
        const float speed = std::hypot(flat.Agent(top).Velocity[0], flat.Agent(top).Velocity[1]);
        const float ahead[2] = { -2.0f * pose.Rotation[2] * pose.Rotation[3], 1.0f - 2.0f * pose.Rotation[2] * pose.Rotation[2] };
        XG_VERIFY("its agents face where they go, turning around Z", speed > 2.0f && std::fabs(pose.Rotation[0]) < 1.0e-3f && std::fabs(pose.Rotation[1]) < 1.0e-3f
            && (ahead[0] * flat.Agent(top).Velocity[0] + ahead[1] * flat.Agent(top).Velocity[1]) / speed > 0.9f);
        flat.Play(5.0f);
        XG_VERIFY("and arrive at the same depth", flat.Agent(top).Status == NavigationAgentStatus::Arrived && std::fabs(flat.Where(top).Z + 0.2f) < 0.15f);
    }

    void TestObstacles()
    {
        World world;
        world.AddGround(60.0f, 20.0f);
        world.AddBox({ 0.0f, 1.5f, -6.0f }, { 1.0f, 3.0f, 8.0f });
        world.AddBox({ 0.0f, 1.5f, 6.0f }, { 1.0f, 3.0f, 8.0f });
        world.AddSurface();
        world.BakeSurface();
        const uint64_t size = world.Navigation->SaveSurface(world.Surface, nullptr, 0);
        const int32_t polygons = world.Info().PolygonCount;
        const Point from = { -20.0f, 0.0f, 0.0f };
        const Point to = { 20.0f, 0.0f, 0.0f };
        const Point door = { 0.0f, 0.0f, 0.0f };
        XG_VERIFY("a door stands open", world.Path(from, to) == NavigationPathStatus::Complete);
        world.AddData(NavObstacleDataKey, { 0.0f, 1.0f, 0.0f }, NavObstacleData{ NavObstacleShape::Box, 0.0f, 0.0f, 0, { 1.0f, 2.0f, 5.0f } });
        const ActorID obstacle = world.LastActor;
        world.Frame(0.0f);
        XG_VERIFY("an obstacle waits for the game to run", world.Navigation->GetPendingTiles() == 0 && world.Has(door));
        const ActorID agent = world.AddAgent(from);
        world.Navigation->MoveAgent(agent, to.Data());
        XG_VERIFY("then it cuts a hole", world.Settle() && !world.Has(door, 0.8f) && world.Path(from, to) == NavigationPathStatus::Partial);
        world.Play(7.0f);
        XG_VERIFY("an agent can't get through", world.Agent(agent).Status == NavigationAgentStatus::Unreachable && world.Where(agent).X < -0.5f);
        world.Rig.MoveActor(obstacle, 0.0f, 1.0f, 20.0f);
        XG_VERIFY("moving it away opens the way", world.Settle() && world.Has(door) && world.Path(from, to) == NavigationPathStatus::Complete);
        world.Play(9.0f);
        XG_VERIFY("and the agent goes on", world.Agent(agent).Status == NavigationAgentStatus::Arrived);
        world.Rig.MoveActor(obstacle, 10.0f, 1.0f, 0.0f);
        const uint32_t version = world.Navigation->GetNavmeshVersion(world.Navmesh);
        world.Settle();
        XG_VERIFY("a change can be noticed", world.Navigation->GetNavmeshVersion(world.Navmesh) != version && !world.Has({ 10.0f, 0.0f, 0.0f }, 0.3f));
        world.Navigation->ResetPlay();
        XG_VERIFY("when play stops the navmesh is as it was baked", world.Has({ 10.0f, 0.0f, 0.0f }) && world.Has(door) && world.Info().PolygonCount == polygons
            && world.Navigation->SaveSurface(world.Surface, nullptr, 0) == size);
        world.Frame(1.0f / 60.0f);
        world.Frame(0.0f);
        XG_VERIFY("the rest of that frame doesn't cut the hole again", world.Navigation->GetPendingTiles() == 0 && world.Has({ 10.0f, 0.0f, 0.0f }) && world.Info().PolygonCount == polygons);

        World changing;
        changing.AddGround(20.0f, 20.0f);
        changing.AddSurface();
        changing.BakeSurface();
        changing.Frame(1.0f / 60.0f);
        changing.AddBox({ 5.0f, 1.0f, 5.0f }, { 2.0f, 2.0f, 2.0f });
        const Point low = { 4.0f, 0.0f, 4.0f };
        const Point high = { 6.0f, 2.0f, 6.0f };
        changing.Navigation->Rebuild(low.Data(), high.Data());
        XG_VERIFY("the game can add ground and rebuild", changing.Settle() && !changing.Has({ 5.0f, 0.0f, 5.0f }, 0.3f) && changing.Has({ -5.0f, 0.0f, -5.0f }));

        World round;
        round.AddBox({ 0.0f, 0.0f, 0.5f }, { 20.0f, 20.0f, 1.0f });
        round.AddSurface(NavigationPlane::XY);
        round.BakeSurface();
        round.AddData(NavObstacleDataKey, { 3.0f, 3.0f, 0.0f }, NavObstacleData{ NavObstacleShape::Cylinder, 1.0f, 2.0f, 0, {} });
        XG_VERIFY("a cylinder stands up on a top-down surface too", round.Settle() && !round.Has({ 3.0f, 3.0f, 0.0f }, 0.9f) && !round.Has({ 4.2f, 3.0f, 0.0f }, 0.1f)
            && round.Has({ 4.7f, 3.0f, 0.0f }, 0.1f) && round.Has({ 3.0f, 4.7f, 0.0f }, 0.1f));
    }

    void TestTraits()
    {
        constexpr NodeTraits Climbable = static_cast<NodeTraits>(1u << 9);
        constexpr NodeTraits Flammable = static_cast<NodeTraits>(1u << 8);
        World world;
        world.AddGround(40.0f, 20.0f);
        world.AddSurface();
        const auto obstacle = [&](float x, NodeTraits traits)
        {
            world.AddBox({ x, 1.0f, 0.0f }, { 2.0f, 2.0f, 2.0f });
            world.Rig.Graph().SetTraits(world.LastActor, traits, traits);
            return world.LastActor;
        };
        obstacle(-10.0f, NodeTraits::None);
        const ActorID skipped = obstacle(-5.0f, NodeTraits::IgnoreNavigation);
        const ActorID climbable = obstacle(0.0f, Climbable);
        obstacle(5.0f, Flammable);
        const auto surface = [&] { return static_cast<NavSurfaceData*>(world.Data->Get(world.Data->FindType(NavSurfaceDataKey), world.Surface)); };
        XG_VERIFY("an ignored actor is left out of the bake", world.BakeSurface() && world.Info().ColliderCount == 4 && world.Has({ -5.0f, 0.0f, 0.0f }) && !world.Has({ -10.0f, 0.0f, 0.0f })
            && !world.Has({ 0.0f, 0.0f, 0.0f }) && !world.Has({ 5.0f, 0.0f, 0.0f }));

        NavigationInputs baked = {};
        NavigationInputs now = {};
        const auto fits = [&]
        {
            world.Navigation->GetBakedInputs(world.Surface, &baked);
            world.Navigation->GetSurfaceInputs(world.Surface, &now);
            return std::memcmp(&baked, &now, sizeof(now)) == 0;
        };
        XG_VERIFY("the bake is up to date", fits());
        world.Rig.MoveActor(skipped, -5.0f, 1.0f, 3.0f);
        XG_VERIFY("moving an ignored actor keeps it so", fits());
        world.Rig.Graph().SetTraits(skipped, NodeTraits::IgnoreNavigation, NodeTraits::None);
        XG_VERIFY("including it again makes it out of date", !fits() && now.Colliders != baked.Colliders);
        world.Rig.Graph().SetTraits(skipped, NodeTraits::IgnoreNavigation, NodeTraits::IgnoreNavigation);
        XG_VERIFY("and ignoring it once more fits", fits());

        surface()->IgnoredTraits = Climbable;
        XG_VERIFY("new ignored traits make it out of date", !fits() && now.Surface != baked.Surface);
        XG_VERIFY("a surface leaves out the traits it ignores", world.BakeSurface() && world.Info().ColliderCount == 3 && world.Has({ 0.0f, 0.0f, 0.0f }) && !world.Has({ 5.0f, 0.0f, 0.0f })
            && world.Has({ -5.0f, 0.0f, 3.0f }) && fits());
        world.Rig.MoveActor(climbable, 0.0f, 1.0f, 5.0f);
        XG_VERIFY("moving one of those keeps it up to date", fits());

        world.Frame(1.0f / 60.0f);
        world.Rig.Graph().SetTraits(climbable, Climbable, NodeTraits::None);
        const Point low = { -2.0f, 0.0f, 3.0f };
        const Point high = { 2.0f, 2.0f, 7.0f };
        world.Navigation->Rebuild(low.Data(), high.Data());
        XG_VERIFY("a rebuild reads the traits too", world.Settle() && !world.Has({ 0.0f, 0.0f, 5.0f }, 0.3f) && world.Has({ -5.0f, 0.0f, 3.0f }));
    }

    void RunNavigation()
    {
        TestWithoutBackend();
        TestWall();
        TestSlopesAndSteps();
        TestRooms();
        TestWhatCounts();
        TestShapes();
        TestModels();
        TestTopDown();
        TestTiles();
        TestBaking();
        TestAreas();
        TestLinks();
        TestSaving();
        TestAgents();
        TestObstacles();
        TestTraits();
    }

    verify::VerifyGroup _navigation("navigation", RunNavigation);
}
