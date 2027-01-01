// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests that the scene sends the renderer the draws that changed and only those, and that the renderer's list then holds
// exactly the scene's visible mesh renderers.

#include <algorithm>
#include <array>
#include <cstring>
#include <random>
#include <vector>
#include "NullRenderer.h"
#include "SceneRig.h"
#include "Verify.h"
#include "xgComponentData.h"
#include "xgFrameEvents.h"
#include "xgMeshRenderer.h"
#include "xgResources.h"
#include "xgSceneDriver.h"

using namespace xg;
using verify::SceneRig;

namespace
{
    class DrawRecorder final : public verify::NullRenderer
    {
    public:
        void UpdateSceneDraws(const uint32_t* slots, const SceneDraw* draws, uint32_t count, uint32_t total) override
        {
            ++Calls;
            Sent += count;
            Draws.resize(total);
            for (uint32_t i = 0; i < count; ++i)
            {
                Valid = Valid && slots[i] < total;
                if (slots[i] < total)
                    Draws[slots[i]] = draws[i];
            }
        }

        std::vector<SceneDraw> Draws;
        uint32_t Calls = 0;
        uint32_t Sent = 0;
        bool Valid = true;
    };

    // Model n has n % 3 parts, the meshes n * 10 + part, each one unit further along x.
    ResourceGUID ModelGuid(uint32_t model)
    {
        ResourceGUID guid = {};
        std::memcpy(&guid, &model, sizeof(model));
        return guid;
    }

    bool LoadModel(const ResourceID* id, void*, void** out)
    {
        uint32_t model = 0;
        std::memcpy(&model, id, sizeof(model));
        const int32_t count = static_cast<int32_t>(model % 3);
        auto* parts = new ModelPartInfo[3]();
        for (int32_t p = 0; p < count; ++p)
        {
            parts[p].Mesh = model * 10 + static_cast<uint32_t>(p);
            parts[p].World[0] = parts[p].World[5] = parts[p].World[10] = parts[p].World[15] = 1.0f;
            parts[p].World[12] = static_cast<float>(p);
        }
        *out = new ModelResourceInfo{ count, 1, {}, {}, parts };
        return true;
    }

    void UnloadModel(void* data, void*)
    {
        auto* model = static_cast<ModelResourceInfo*>(data);
        delete[] model->Parts;
        delete model;
    }

    struct TestActor
    {
        ActorID Id = 0;
        float Position[3] = {};
        uint32_t Model = 0;
        bool Hidden = false;
        bool Active = true;
        bool EditorHidden = false;
        uint32_t Layer = 0;
        int32_t Parent = -1;
    };

    using DrawKey = std::array<float, 6>;

    struct DrawScene
    {
        DrawScene() : Rig({ "system.component", "data.transform", "render.mesh", "scene.driver" })
        {
            const ResourceTypeDesc desc = { ModelResourceType, LoadModel, UnloadModel, nullptr, nullptr, ResourceTypeFlags::None };
            ModelType = Rig.Get<ResourceSystem>()->RegisterType(Rig.ModuleId(), &desc);
            Data = Rig.Get<ComponentDataRegistry>();
            Meshes = Rig.Get<MeshRenderSystem>();
        }

        void Frame(Renderer* renderer)
        {
            const FrameEvent event = { FramePhase::PreRender, 0.016f, 0u, 0u, renderer };
            Rig.Get<SceneDriver>()->OnFrame(&event);
        }

        // Frames until nothing is sent any more: a load is seen by the frame after it.
        void Settle(DrawRecorder& recorder)
        {
            for (int i = 0; i < 4; ++i)
                Frame(&recorder);
            recorder.Calls = 0;
            recorder.Sent = 0;
        }

        MeshRendererData& Component(const TestActor& actor)
        {
            return *static_cast<MeshRendererData*>(Data->Get(Meshes->GetDataType(), actor.Id));
        }

        TestActor Add(float x, float y, float z, uint32_t model)
        {
            TestActor actor;
            actor.Id = Rig.CreateActor(x, y, z)->Id;
            actor.Position[0] = x;
            actor.Position[1] = y;
            actor.Position[2] = z;
            actor.Model = model;
            auto* data = static_cast<MeshRendererData*>(Data->Add(Meshes->GetDataType(), actor.Id));
            *data = {};
            data->Model = ModelGuid(model);
            return actor;
        }

        void Move(TestActor& actor, float x, float y, float z)
        {
            Rig.MoveActor(actor.Id, x, y, z);
            actor.Position[0] = x;
            actor.Position[1] = y;
            actor.Position[2] = z;
        }

        SceneRig Rig;
        ComponentDataRegistry* Data = nullptr;
        MeshRenderSystem* Meshes = nullptr;
        ResourceTypeID ModelType = 0;
    };

    std::vector<DrawKey> Recorded(const DrawRecorder& recorder)
    {
        std::vector<DrawKey> keys;
        for (const SceneDraw& draw : recorder.Draws)
            if (draw.Mesh != 0)
                keys.push_back({ static_cast<float>(draw.Mesh), draw.World[12], draw.World[13], draw.World[14],
                    (static_cast<uint32_t>(draw.Flags) & static_cast<uint32_t>(SceneDrawFlags::EditorHidden)) != 0 ? 1.0f : 0.0f, static_cast<float>(draw.Layer) });
        std::sort(keys.begin(), keys.end());
        return keys;
    }

    std::vector<DrawKey> Expected(const std::vector<TestActor>& actors)
    {
        std::vector<DrawKey> keys;
        for (const TestActor& actor : actors)
        {
            if (actor.Hidden || !actor.Active)
                continue;
            float position[3] = { actor.Position[0], actor.Position[1], actor.Position[2] };
            for (int32_t parent = actor.Parent; parent >= 0; parent = actors[static_cast<size_t>(parent)].Parent)
                for (int axis = 0; axis < 3; ++axis)
                    position[axis] += actors[static_cast<size_t>(parent)].Position[axis];
            for (uint32_t p = 0; p < actor.Model % 3; ++p)
                keys.push_back({ static_cast<float>(actor.Model * 10 + p), position[0] + static_cast<float>(p), position[1], position[2],
                    actor.EditorHidden ? 1.0f : 0.0f, static_cast<float>(actor.Layer) });
        }
        std::sort(keys.begin(), keys.end());
        return keys;
    }

    void TestChangedOnly()
    {
        DrawScene scene;
        if (!XG_VERIFY("the draw systems exist", scene.Data && scene.Meshes && scene.ModelType != 0))
            return;
        DrawRecorder recorder;
        std::vector<TestActor> actors;
        for (uint32_t i = 0; i < 100; ++i)
            actors.push_back(scene.Add(static_cast<float>(i), 0.0f, 0.0f, 1));
        scene.Settle(recorder);
        XG_CHECK(recorder.Valid && recorder.Draws.size() == 100 && Recorded(recorder) == Expected(actors));
        XG_CHECK(scene.Meshes->GetDrawCount() == 100);

        scene.Frame(&recorder);
        XG_VERIFY("a still scene sends nothing", recorder.Calls == 0);

        const std::vector<SceneDraw> before = recorder.Draws;
        scene.Move(actors[40], 5.0f, 6.0f, 7.0f);
        scene.Frame(&recorder);
        uint32_t differ = 0;
        for (size_t i = 0; i < before.size(); ++i)
            differ += std::memcmp(&before[i], &recorder.Draws[i], sizeof(SceneDraw)) != 0 ? 1u : 0u;
        XG_VERIFY("a moved actor sends its one draw, in its slot", recorder.Sent == 1 && differ == 1 && Recorded(recorder) == Expected(actors));

        recorder.Sent = 0;
        scene.Component(actors[41]).Flags = MeshRendererFlags::Hidden;
        actors[41].Hidden = true;
        scene.Frame(&recorder);
        XG_VERIFY("data written through a pointer is noticed", recorder.Sent == 1 && Recorded(recorder) == Expected(actors));

        recorder.Sent = 0;
        scene.Meshes->SetEditorHidden(&actors[3].Id, 1);
        actors[3].EditorHidden = true;
        scene.Frame(&recorder);
        scene.Meshes->SetEditorHidden(&actors[3].Id, 1);
        scene.Frame(&recorder);
        XG_VERIFY("hiding in the editor sends one draw, once", recorder.Sent == 1 && Recorded(recorder) == Expected(actors));

        recorder.Sent = 0;
        scene.Rig.Graph().SetLayer(actors[5].Id, 9);
        actors[5].Layer = 9;
        scene.Frame(&recorder);
        scene.Rig.Graph().SetLayer(actors[5].Id, 9);
        scene.Rig.Graph().SetTraits(actors[6].Id, NodeTraits::IgnoreNavigation, NodeTraits::IgnoreNavigation);
        scene.Frame(&recorder);
        XG_VERIFY("a new layer sends one draw, once", recorder.Sent == 1 && Recorded(recorder) == Expected(actors));
        for (uint32_t i = 0; i < 20000; ++i)
            scene.Rig.Graph().SetLayer(actors[7].Id, i % 2);
        scene.Rig.Graph().SetLayer(actors[8].Id, 4);
        actors[7].Layer = 1;
        actors[8].Layer = 4;
        scene.Frame(&recorder);
        XG_VERIFY("more changes than it keeps are all found", Recorded(recorder) == Expected(actors));

        const ResourceGUID guid = ModelGuid(1);
        scene.Rig.Get<ResourceSystem>()->Invalidate(&guid);
        scene.Frame(&recorder);
        XG_VERIFY("a rebuilt model is drawn again", Recorded(recorder) == Expected(actors));

        DrawRecorder second;
        scene.Settle(second);
        XG_VERIFY("another renderer gets everything", second.Valid && Recorded(second) == Expected(actors));
        scene.Frame(nullptr);
        DrawRecorder third;
        scene.Settle(third);
        XG_VERIFY("also after a time without one", Recorded(third) == Expected(actors) && scene.Meshes->GetDrawCount() == 99);
        for (const TestActor& actor : actors)
            scene.Data->Remove(scene.Meshes->GetDataType(), actor.Id);
        scene.Frame(&third);
        XG_VERIFY("without mesh renderers the list is empty", third.Draws.empty() && scene.Meshes->GetDrawCount() == 0);
    }

    void TestRandomChanges()
    {
        DrawScene scene;
        DrawRecorder recorder;
        std::vector<TestActor> actors;
        std::mt19937 random(7);
        auto coordinate = [&random] { return static_cast<float>(random() % 1000); };
        for (int i = 0; i < 40; ++i)
            actors.push_back(scene.Add(coordinate(), coordinate(), coordinate(), 1 + random() % 6));
        for (int i = 10; i < 40; i += 3)
        {
            actors[static_cast<size_t>(i)].Parent = i - 10;
            scene.Rig.Get<TransformSystem>()->SetParent(actors[static_cast<size_t>(i)].Id, actors[static_cast<size_t>(i - 10)].Id, false);
        }
        scene.Settle(recorder);
        uint32_t wrong = Recorded(recorder) == Expected(actors) ? 0u : 1u;
        uint32_t misowned = 0;
        for (int step = 0; step < 600; ++step)
        {
            for (uint32_t change = random() % 5; change > 0; --change)
            {
                TestActor& actor = actors[random() % actors.size()];
                switch (random() % 7)
                {
                case 0:
                    scene.Move(actor, coordinate(), coordinate(), coordinate());
                    break;
                case 1:
                    actor.Hidden = !actor.Hidden;
                    scene.Component(actor).Flags = actor.Hidden ? MeshRendererFlags::Hidden : MeshRendererFlags::None;
                    break;
                case 2:
                    actor.Model = 1 + random() % 6;
                    scene.Component(actor).Model = ModelGuid(actor.Model);
                    break;
                case 6:
                    actor.Layer = random() % 32;
                    scene.Rig.Graph().SetLayer(actor.Id, actor.Layer);
                    break;
                case 3:
                    actor.Active = !actor.Active;
                    scene.Data->SetActorActive(actor.Id, actor.Active);
                    break;
                case 4:
                {
                    std::vector<ActorID> hidden;
                    actor.EditorHidden = !actor.EditorHidden;
                    for (const TestActor& other : actors)
                        if (other.EditorHidden)
                            hidden.push_back(other.Id);
                    scene.Meshes->SetEditorHidden(hidden.data(), static_cast<uint32_t>(hidden.size()));
                    break;
                }
                default:
                {
                    scene.Data->Remove(scene.Meshes->GetDataType(), actor.Id);
                    actor.Model = 1 + random() % 6;
                    actor.Hidden = false;
                    auto* data = static_cast<MeshRendererData*>(scene.Data->Add(scene.Meshes->GetDataType(), actor.Id));
                    *data = {};
                    data->Model = ModelGuid(actor.Model);
                    break;
                }
                }
            }
            scene.Frame(&recorder);
            const std::vector<DrawKey> expected = Expected(actors);
            wrong += Recorded(recorder) != expected || scene.Meshes->GetDrawCount() != static_cast<int32_t>(expected.size()) ? 1u : 0u;
            for (uint32_t slot = 0; slot < recorder.Draws.size(); ++slot)
            {
                uint64_t owner = UINT64_MAX;
                scene.Rig.Get<SceneDriver>()->GetDrawOwners(&slot, &owner, 1);
                const auto actor = std::find_if(actors.begin(), actors.end(), [&](const TestActor& a) { return a.Id == owner; });
                const uint64_t mesh = recorder.Draws[slot].Mesh;
                misowned += mesh == 0 ? (owner != 0 ? 1u : 0u) : actor == actors.end() || actor->Model != mesh / 10 ? 1u : 0u;
            }
        }
        XG_VERIFY("every draw knows its actor", misowned == 0);
        XG_VERIFY("600 frames of random changes give the scene's draws", wrong == 0 && recorder.Valid);
        if (wrong != 0)
            printf("     %u frames differ\n", wrong);
    }

    void TestTouched()
    {
        DrawScene scene;
        const DataTypeID type = scene.Meshes->GetDataType();
        std::vector<TestActor> actors;
        for (int i = 0; i < 5; ++i)
            actors.push_back(scene.Add(0.0f, 0.0f, 0.0f, 1));
        uint32_t slots[8] = {};
        XG_CHECK(scene.Data->TakeTouched(type, slots, 8) == 5);
        XG_CHECK(scene.Data->TakeTouched(type, slots, 8) == 0);
        uint32_t count = 0;
        uint32_t active = 0;
        XG_CHECK(scene.Data->PeekDense(type, nullptr, &count, &active) && count == 5 && active == 5);
        XG_CHECK(scene.Data->TakeTouched(type, slots, 8) == 0);
        scene.Data->Get(type, actors[3].Id);
        XG_CHECK(scene.Data->TakeTouched(type, slots, 8) == 1 && slots[0] == static_cast<uint32_t>(scene.Data->GetSlot(type, actors[3].Id)));
        scene.Data->GetDenseActive(type, nullptr, &count);
        XG_CHECK(scene.Data->TakeTouched(type, slots, 2) == 2 && scene.Data->TakeTouched(type, slots, 8) == 3);
        scene.Data->Get(type, actors[4].Id);
        scene.Data->Remove(type, actors[0].Id);
        XG_VERIFY("a touch moves with its element", scene.Data->TakeTouched(type, slots, 8) >= 1
            && slots[0] == static_cast<uint32_t>(scene.Data->GetSlot(type, actors[4].Id)));
        scene.Data->SetActorActive(actors[2].Id, false);
        const uint32_t taken = scene.Data->TakeTouched(type, slots, 8);
        XG_VERIFY("turning an actor off touches it", std::find(slots, slots + taken, static_cast<uint32_t>(scene.Data->GetSlot(type, actors[2].Id))) != slots + taken);
    }

    void RunDraws()
    {
        TestTouched();
        TestChangedOnly();
        TestRandomChanges();
    }

    verify::VerifyGroup _draws("draws", RunDraws);
}
