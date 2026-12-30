// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests of the engine systems before Render: steps that touch the same data never overlap, and the scene sent to the
// renderer is the same bytes with one worker, with many, and when too little changed to use them.

#include <algorithm>
#include <cmath>
#include <cstring>
#include <random>
#include <thread>
#include <vector>
#include "../../../xgCore/FrameSteps.h"
#include "NullRenderer.h"
#include "SceneRig.h"
#include "Verify.h"
#include "xgComponentData.h"
#include "xgFrameEvents.h"
#include "xgFrameTimings.h"
#include "xgLights.h"
#include "xgMeshRenderer.h"
#include "xgResources.h"
#include "xgSceneDriver.h"

using namespace xg;
using verify::SceneRig;

namespace
{
    void Work(int microseconds)
    {
        const int64_t until = FrameTimeNow() + microseconds * 1000ll;
        while (FrameTimeNow() < until) {}
    }

    void TestOrder()
    {
        xg::Engine engine;
        engine.Initialize(EngineConfig());
        JobSystem* jobs = engine.GetSubsystem<JobSystem>();
        std::mt19937 random(11);
        uint32_t overlaps = 0;
        uint32_t missed = 0;
        uint32_t misplaced = 0;
        uint32_t onWorkers = 0;
        const std::thread::id main = std::this_thread::get_id();
        for (int round = 0; round < 200; ++round)
        {
            constexpr uint32_t Count = 10;
            struct Seen
            {
                uint32_t Reads = 0;
                uint32_t Writes = 0;
                int64_t Start = 0;
                int64_t End = 0;
                bool Worker = false;
                int Runs = 0;
                int Finishes = 0;
            };
            Seen seen[Count];
            std::vector<uint32_t> mainOrder;
            FrameSteps steps;
            for (uint32_t i = 0; i < Count; ++i)
            {
                seen[i].Reads = 1u << (random() % 6);
                seen[i].Writes = random() % 3 == 0 ? 0u : 1u << (random() % 6);
                const int length = static_cast<int>(random() % 60);
                FrameStep step;
                step.Name = "test";
                step.Reads = seen[i].Reads;
                step.Writes = seen[i].Writes;
                const bool worker = random() % 2 == 0;
                step.Run = [&seen, &mainOrder, &main, i, length, worker]
                {
                    seen[i].Start = FrameTimeNow();
                    Work(length);
                    seen[i].Worker = std::this_thread::get_id() != main;
                    ++seen[i].Runs;
                    if (!worker)
                        mainOrder.push_back(i);
                    seen[i].End = FrameTimeNow();
                };
                if (worker)
                {
                    const bool worth = random() % 4 != 0;
                    step.Prepare = [worth] { return worth; };
                    step.Finish = [&seen, i] { ++seen[i].Finishes; };
                }
                steps.Add(std::move(step));
            }
            steps.Use(jobs, nullptr);
            steps.Run();
            for (uint32_t i = 0; i < Count; ++i)
            {
                missed += seen[i].Runs == 1 ? 0u : 1u;
                onWorkers += seen[i].Worker ? 1u : 0u;
                for (uint32_t j = 0; j < i; ++j)
                {
                    const bool same = (seen[j].Writes & (seen[i].Reads | seen[i].Writes)) != 0 || (seen[j].Reads & seen[i].Writes) != 0;
                    overlaps += same && seen[i].Start < seen[j].End ? 1u : 0u;
                }
            }
            for (size_t i = 1; i < mainOrder.size(); ++i)
                misplaced += mainOrder[i - 1] < mainOrder[i] ? 0u : 1u;
        }
        XG_VERIFY("steps that touch the same data keep their order", overlaps == 0);
        XG_VERIFY("every step runs once, main steps in order", missed == 0 && misplaced == 0);
        XG_VERIFY("some steps really ran on workers", onWorkers > 0);

        std::vector<uint32_t> hits(10000, 0);
        FrameSteps split;
        split.Add({ "split", 0, 1, [&]
        {
            split.ForEachBatch(static_cast<uint32_t>(hits.size()), 64, [&hits](uint32_t begin, uint32_t end)
            {
                for (uint32_t i = begin; i < end; ++i)
                    ++hits[i];
            });
        } });
        split.Use(jobs, nullptr);
        split.Run();
        XG_VERIFY("batches cover everything once", std::all_of(hits.begin(), hits.end(), [](uint32_t n) { return n == 1; }));
        FrameTimings* timings = engine.GetFrameTimings();
        XG_CHECK(!timings->AreSpansOn() && timings->GetSpans(nullptr, 0) == 0);
    }

    class SceneRecorder final : public verify::NullRenderer
    {
    public:
        void UpdateSceneDraws(const uint32_t* slots, const SceneDraw* draws, uint32_t count, uint32_t total) override
        {
            Draws.resize(total);
            for (uint32_t i = 0; i < count; ++i)
                Draws[slots[i]] = draws[i];
            Slots.insert(Slots.end(), slots, slots + count);
        }

        void SetSceneLights(const SceneLight* lights, uint32_t count) override { Lights.assign(lights, lights + count); }

        std::vector<SceneDraw> Draws;
        std::vector<uint32_t> Slots;
        std::vector<SceneLight> Lights;
    };

    bool LoadParts(const ResourceID* id, void*, void** out)
    {
        uint32_t model = 0;
        std::memcpy(&model, id, sizeof(model));
        const int32_t count = 1 + static_cast<int32_t>(model % 3);
        auto* parts = new ModelPartInfo[3]();
        for (int32_t p = 0; p < count; ++p)
        {
            parts[p].Mesh = model * 10 + static_cast<uint32_t>(p);
            parts[p].World[0] = parts[p].World[5] = parts[p].World[10] = parts[p].World[15] = 1.0f;
            parts[p].World[12] = 0.37f * static_cast<float>(p);
        }
        *out = new ModelResourceInfo{ count, 1, {}, {}, parts };
        return true;
    }

    void UnloadParts(void* data, void*)
    {
        auto* model = static_cast<ModelResourceInfo*>(data);
        delete[] model->Parts;
        delete model;
    }

    // The same random scene for every number of workers.
    struct BigScene
    {
        static constexpr uint32_t Actors = 3000;

        explicit BigScene(int32_t workers) : Rig({ "system.component", "data.transform", "render.mesh", "data.light", "scene.driver" }, workers)
        {
            const ResourceTypeDesc desc = { ModelResourceType, LoadParts, UnloadParts, nullptr, nullptr, ResourceTypeFlags::None };
            auto* resources = Rig.Get<ResourceSystem>();
            const ResourceTypeID type = resources->RegisterType(Rig.ModuleId(), &desc);
            for (uint32_t model = 1; model <= 9; ++model)
            {
                ResourceID id = {};
                std::memcpy(&id, &model, sizeof(model));
                resources->Wait(resources->Acquire(Rig.ModuleId(), type, &id));
            }
            Data = Rig.Get<ComponentDataRegistry>();
            Meshes = Rig.Get<MeshRenderSystem>();
            Lights = Rig.Get<LightSystem>();
            if (!Data || !Meshes || !Lights)
                return;
            for (uint32_t i = 0; i < Actors; ++i)
            {
                const ActorID actor = Rig.CreateActor(Next(), Next(), Next())->Id;
                Ids.push_back(actor);
                SetModel(actor, 1 + Random() % 9);
                if (i % 5 == 4)
                    Rig.Get<TransformSystem>()->SetParent(actor, Ids[i - 3], false);
                if (i % 10 == 0)
                {
                    auto* light = static_cast<LightData*>(Data->Add(Lights->GetDataType(), actor));
                    light->Type = i % 20 == 0 ? LightType::Point : LightType::Spot;
                    light->Intensity = Next();
                    light->Range = Next();
                    light->Color = { 1.0f, 0.5f, 0.25f, 1.0f };
                }
            }
        }

        float Next() { return static_cast<float>(Random() % 100000) * 0.01f; }

        void SetModel(ActorID actor, uint32_t model)
        {
            auto* data = static_cast<MeshRendererData*>(Data->Add(Meshes->GetDataType(), actor));
            *data = {};
            std::memcpy(&data->Model, &model, sizeof(model));
        }

        void Frame()
        {
            const FrameEvent event = { FramePhase::PreRender, 0.016f, 0u, 0u, &Recorder };
            Rig.Get<SceneDriver>()->OnFrame(&event);
        }

        void Change(uint32_t count)
        {
            std::vector<ActorID> hidden;
            for (uint32_t i = 0; i < count; ++i)
            {
                const ActorID actor = Ids[Random() % Ids.size()];
                auto* data = static_cast<MeshRendererData*>(Data->Get(Meshes->GetDataType(), actor));
                switch (Random() % 24)
                {
                case 0:
                    data->Flags = data->Flags == MeshRendererFlags::Hidden ? MeshRendererFlags::None : MeshRendererFlags::Hidden;
                    break;
                case 1:
                {
                    const uint32_t model = 1 + Random() % 9;
                    std::memcpy(&data->Model, &model, sizeof(model));
                    break;
                }
                case 2:
                    Data->Remove(Meshes->GetDataType(), actor);
                    SetModel(actor, 1 + Random() % 9);
                    break;
                case 3:
                    hidden.push_back(actor);
                    break;
                default:
                    Rig.MoveActor(actor, Next(), Next(), Next());
                    break;
                }
            }
            Meshes->SetEditorHidden(hidden.data(), static_cast<uint32_t>(hidden.size()));
        }

        SceneRig Rig;
        std::mt19937 Random{ 5 };
        std::vector<ActorID> Ids;
        ComponentDataRegistry* Data = nullptr;
        MeshRenderSystem* Meshes = nullptr;
        LightSystem* Lights = nullptr;
        SceneRecorder Recorder;
    };

    template<typename T>
    bool SameBytes(const std::vector<T>& a, const std::vector<T>& b)
    {
        return a.size() == b.size() && (a.empty() || std::memcmp(a.data(), b.data(), a.size() * sizeof(T)) == 0);
    }

    // The world position of every actor's first part and the number of draws, worked out without the draw list.
    bool MatchesScene(BigScene& scene)
    {
        int32_t draws = 0;
        std::vector<bool> used(scene.Recorder.Draws.size(), false);
        for (size_t slot = 0; slot < scene.Recorder.Draws.size(); ++slot)
        {
            const SceneDraw& draw = scene.Recorder.Draws[slot];
            if (draw.Mesh == 0)
                continue;
            ++draws;
            const uint32_t index = static_cast<uint32_t>(slot);
            uint64_t owner = 0;
            scene.Rig.Get<SceneDriver>()->GetDrawOwners(&index, &owner, 1);
            float world[16] = {};
            if (!scene.Rig.Get<TransformSystem>()->GetWorldMatrix(owner, world))
                return false;
            const auto* data = static_cast<const MeshRendererData*>(scene.Data->Get(scene.Meshes->GetDataType(), owner));
            uint32_t model = 0;
            std::memcpy(&model, &data->Model, sizeof(model));
            const float offset = 0.37f * static_cast<float>(draw.Mesh % 10);
            if (draw.Mesh / 10 != model || std::fabs(draw.World[12] - world[12] - offset) > 0.01f || draw.World[13] != world[13] || draw.World[14] != world[14])
                return false;
        }
        return draws > 0 && draws == scene.Meshes->GetDrawCount();
    }

    void TestSameScene()
    {
        BigScene one(1);
        BigScene many(0);
        if (!XG_VERIFY("the scene systems exist", one.Data && one.Meshes && one.Lights))
            return;
        uint32_t differ = 0;
        uint32_t order = 0;
        uint32_t wrong = 0;
        for (int frame = 0; frame < 60; ++frame)
        {
            const uint32_t changes = frame % 3 == 0 ? 2500u : frame % 3 == 1 ? 900u : 40u;
            one.Change(changes);
            many.Change(changes);
            one.Recorder.Slots.clear();
            many.Recorder.Slots.clear();
            one.Frame();
            many.Frame();
            differ += SameBytes(one.Recorder.Draws, many.Recorder.Draws) && SameBytes(one.Recorder.Lights, many.Recorder.Lights) ? 0u : 1u;
            std::sort(one.Recorder.Slots.begin(), one.Recorder.Slots.end());
            std::sort(many.Recorder.Slots.begin(), many.Recorder.Slots.end());
            order += one.Recorder.Slots == many.Recorder.Slots ? 0u : 1u;
            wrong += MatchesScene(one) && MatchesScene(many) ? 0u : 1u;
        }
        XG_VERIFY("one worker and many send the same bytes", differ == 0);
        XG_VERIFY("and the same slots", order == 0);
        XG_VERIFY("and it is the scene", wrong == 0);
        XG_CHECK(many.Recorder.Lights.size() == BigScene::Actors / 10);
    }

    void TestSpans()
    {
        BigScene scene(0);
        FrameTimings* timings = scene.Rig.GetEngine().GetFrameTimings();
        for (int i = 0; i < 4; ++i)
            scene.Frame();
        timings->SetOn(true);
        timings->SetSpansOn(true);
        XG_CHECK(!timings->AreSpansOn());
        XG_CHECK(timings->GetSpans(nullptr, 0) == 0 && timings->GetSpanFrameMs() == 0.0);
    }

    void RunFrameSteps()
    {
        TestOrder();
        TestSameScene();
        TestSpans();
    }

    verify::VerifyGroup _frameSteps("framesteps", RunFrameSteps);
}
