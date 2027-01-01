// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgPathUtils.h"
#include "public/xgModules.h"
#include "public/xgEngine.h"
#include "public/xgScriptModule.h"
#include "public/xgScriptHost.h"
#include "MessengerImpl.h"

#include "ScriptTree.h"
#include "ScriptHostNull.h"
#include "ScriptModuleNull.h"

#include "xgTypeRegistry.h"
#include "xgCodecRegistry.h"

#include "EventDispatcherImpl.h"
#include "EventQueueImpl.h"
#include "CodecRegistryImpl.h"
#include "DynamicObjectImpl.h"
#include "ActorRegistryImpl.h"
#include "ResourceSystemImpl.h"
#include "ComponentDataRegistryImpl.h"
#include "TransformSystemImpl.h"
#include "MeshRenderSystemImpl.h"
#include "InputSystemImpl.h"
#include "LightSystemImpl.h"
#include "RenderSceneSystemImpl.h"
#include "ArchetypeDriveSystemImpl.h"
#include "PhysicsSystemImpl.h"
#include "NavigationSystemImpl.h"
#include "AudioSystemImpl.h"
#include "AudioClipResources.h"
#include "PhysicsMaterialResources.h"
#include "NavmeshResources.h"
#include "CollisionResources.h"
#include "ArchetypeResources.h"
#include "FrameTimingsImpl.h"
#include "DispatchGraphImpl.h"
#include "JobSystemImpl.h"
#include "TextureResources.h"
#include "ModelResources.h"
#include "ShaderResources.h"
#include "MoodResources.h"
#include "RenderPipelines.h"
#include "MaterialResources.h"
#include "LoggerImpl.h"
#include "SceneGraphFactoryImpl.h"
#include "SubsystemFactoryImpl.h"
#include "SceneDriverImpl.h"

#include "TreeSceneGraph.h"

#include "CodecJSON.h"
#include "CodecBinary.h"
#include "xgEnv.h"

#include <atomic>
#include <chrono>
#include <functional>
#include <cmath>
#include <cstdlib>
#include <cstring>
#include <string>
#include <set>
#include <thread>
#include <unordered_set>
#include "xgUI.h"
#include "../xgUI/UISystemFactory.h"

namespace xg
{    
    // Internal-only storage (hidden behind void*)
    struct ModuleStorage
    {
        std::unordered_map<std::string, ScriptModule*> Modules;
        // Ids and groups handed to modules, which keep the pointers; elements stay in place until the engine is gone.
        std::unordered_set<std::string> Names;
    };

    struct HostEntry
    {
        std::string       Group;
        ScriptBackendType Backend;
        ScriptHost* Host;
    };

    struct HostStorage
    {
        std::vector<HostEntry> Hosts;
    };

    namespace
    {
        // The engine's built-in assets: engine/data next to the executable (a built game), or <gameroot>/engine/data next to
        // its bin folder, shared by every module, the editor and Play Standalone.
        void AddEngineDataSource(ResourceSystem& resources, uint32_t moduleId)
        {
            char exe[1024];
            if (GetExecutablePath(exe, sizeof(exe)) == 0)
                return;
            std::string folder = exe;
            std::string path;
            for (int up = 0; up < 2; ++up)
            {
                const size_t slash = folder.find_last_of("/\\");
                if (slash == std::string::npos)
                    return;
                folder.resize(slash);
                path = folder + "/engine/data";
                if (resources.AddDirectorySource(moduleId, path.c_str()) != 0)
                {
                    xg::Log(xg::MessageType::Info, "[Resources] Engine data: %s", path.c_str());
                    return;
                }
            }
            xg::Log(xg::MessageType::Warning, "[Resources] Built-in assets are unavailable; build xgEngineData to create %s", path.c_str());
        }
    }

    Engine::Engine()
    {
        _logger = new LoggerImpl();
        xg::SetLogger(_logger);
        xg::SetLogModule("root");

        char stepLimit[16] = {};
        if (xg::GetEnv("XG_UI_TEST_SPLASH_STEP", stepLimit, sizeof(stepLimit)))
            _startupStepLimit = std::atoi(stepLimit);

        _moduleStorage = new ModuleStorage();
        _hostStorage = new HostStorage();

        _timings = new FrameTimingsImpl();
        _scriptTree = new ScriptTree();
        _rootModule = AddScriptModule("root", nullptr, nullptr, "core");
		_rootNode = _scriptTree->FindNode(_rootModule);
        
		RegisterSubsystem(_rootModule, new MessengerImpl(_scriptTree));
        auto* actorRegistry = new ActorRegistryImpl(this);
        RegisterSubsystem(_rootModule, actorRegistry);

        auto* jobs = new JobSystemImpl();
        RegisterSubsystem(_rootModule, jobs);
        auto* resources = new ResourceSystemImpl(jobs);
        RegisterSubsystem(_rootModule, resources);
        AddEngineDataSource(*resources, _rootModule->GetModuleId());
        RegisterArchetypeResources(*resources, _rootModule->GetModuleId());

        auto eventDispatcher = new EventDispatcherImpl();
        RegisterSubsystem(_rootModule, eventDispatcher);

		auto queue = new EventQueueImpl();
        RegisterSubsystem(_rootModule, queue);
        RegisterSubsystem(_rootModule, new InputSystemImpl());

		auto sceneGraphFactory = new SceneGraphFactoryImpl();
        RegisterSubsystem(_rootModule, sceneGraphFactory);
        sceneGraphFactory->RegisterType("tree",
            [](ActorRegistry& reg) -> SceneGraph*
            {
                return new TreeSceneGraph(reg);
            });
        

        RegisterCommonSubsystems();

		_typeRegistry = CreateTypeRegistry();

		_nativeCodecRegistry = new CodecRegistryImpl();
		_coreclrCodecRegistry = new CodecRegistryImpl();

        RegisterTypes_xgEngineDef(_typeRegistry.get());
    }

    Engine::~Engine()
    {
        Shutdown();

        delete static_cast<ModuleStorage*>(_moduleStorage);
        delete static_cast<HostStorage*>(_hostStorage);

        XG_DELETE(_scriptTree)
        XG_DELETE(_timings)
		XG_DELETE(_nativeCodecRegistry)
		XG_DELETE(_coreclrCodecRegistry)

        _moduleStorage = nullptr;
        _hostStorage = nullptr;

        if (xg::GetLogger() == _logger)
            xg::SetLogger(nullptr);
        XG_DELETE(_logger)
    }

    bool Engine::Initialize(const EngineConfig& config)
    {
        _config = config;
        SetFixedUpdate(config.FixedUpdateHz, config.MaxFixedSteps);
        if (config.JobWorkers > 0)
            static_cast<JobSystemImpl*>(GetSubsystem<JobSystem>())->SetWorkerCount(static_cast<uint32_t>(config.JobWorkers));

        // TODO: look for a better place for this!
        xg::ScriptCoreCLRDLL = "xgScriptCoreCLR.dll";
        xg::ScriptNativeDLL = "xgScriptNative.dll";

        if (MainWindow)
        {
            MainWindow->SetEventQueue(GetSubsystem<EventQueue>());
            MainWindow->SetEventDispatcher(GetSubsystem<EventDispatcher>());
        }

        CodecRegistry* registry = GetCodecRegistry(ScriptBackendType::CoreCLR);
        PayloadMode mode = GetPayloadMode();
        if (mode == PayloadMode::JSON)
        {
            // Register generic JSON codec
            registry->RegisterEncoder("*", XG_Encode_JSON_Generic);
            registry->RegisterDecoder("*", XG_Decode_JSON_Generic);
        }
        else if (mode == PayloadMode::BINARY)
        {
            // Register generic binary codec
            registry->RegisterEncoder("*", XG_Encode_Binary_Generic);
            registry->RegisterDecoder("*", XG_Decode_Binary_Generic);
        }
        
        if (ResourceSystem* resources = GetSubsystem<ResourceSystem>(); resources && config.DataPath && *config.DataPath)
        {
            if (resources->AddDirectorySource(_rootModule->GetModuleId(), config.DataPath) != 0)
                xg::Log(xg::MessageType::Info, "Data: %s", config.DataPath);
            else
                xg::Log(xg::MessageType::Warning, "Data folder %s can't be mounted", config.DataPath);
        }
        _softwareRendering = config.SoftwareRendering;
        if (config.RendererModule && !SetRendererModule(config.RendererModule))
            return false;
        if (ResourceSystem* resources = GetSubsystem<ResourceSystem>(); resources && _moodType == 0)
            _moodType = RegisterMoodResources(*resources, _rootModule->GetModuleId(), nullptr);

        if (xg::EnvEquals("XG_JOB_TEST", "1"))
            RunJobTest();

        return true;
    }

    bool Engine::SetRendererModule(const char* path)
    {
        ResourceSystem* resources = GetSubsystem<ResourceSystem>();
        FireFrame(FramePhase::RendererChanged, 0.0f, false);
        if (resources && _materialType != 0)
            resources->UnregisterType(_rootModule->GetModuleId(), _materialType);
        if (resources && _shaderType != 0)
            resources->UnregisterType(_rootModule->GetModuleId(), _shaderType);
        _materialType = 0;
        _shaderType = 0;
        if (resources && _modelType != 0)
            resources->UnregisterType(_rootModule->GetModuleId(), _modelType);
        if (resources && _moodType != 0)
            resources->UnregisterType(_rootModule->GetModuleId(), _moodType);
        _moodType = 0;
        if (resources && _textureType != 0)
            resources->UnregisterType(_rootModule->GetModuleId(), _textureType);
        _textureType = 0;
        _modelType = 0;
        _playerView = 0;
        Renderer.reset();

        xg::RendererDLL = path;
        xg::RendererLib = nullptr;

        Renderer = CreateRenderer(*MainWindow, GetSubsystem<JobSystem>(), _softwareRendering);
        if (!Renderer.valid())
            return false;
        if (resources)
        {
            _textureType = RegisterTextureResources(*resources, _rootModule->GetModuleId(), Renderer.get());
            _modelType = RegisterModelResources(*resources, _rootModule->GetModuleId(), Renderer.get());
            _shaderType = RegisterShaderResources(*resources, _rootModule->GetModuleId(), Renderer.get());
            _materialType = RegisterMaterialResources(*resources, _rootModule->GetModuleId(), Renderer.get(), _shaderType, _textureType);
            _moodType = RegisterMoodResources(*resources, _rootModule->GetModuleId(), Renderer.get());
        }
        FireFrame(FramePhase::RendererChanged, 0.0f, false);
        return true;
    }

    Engine::RenderResourceTypes Engine::GetRenderResourceTypes() const
    {
        return { _textureType, _shaderType, _materialType, _moodType };
    }

    xg::Renderer* Engine::GetRenderer() const
    {
        return Renderer.valid() ? Renderer.get() : nullptr;
    }

    void Engine::AddFrameCallback(uint32_t moduleId, FrameCallback fn, void* user)
    {
        if (fn)
            _frameCallbacks.push_back({ moduleId, fn, user });
    }

    void Engine::RemoveFrameCallbacks(uint32_t moduleId)
    {
        std::erase_if(_frameCallbacks, [moduleId](const FrameCallbackEntry& entry) { return entry.ModuleId == moduleId; });
    }

    void Engine::FireFrame(FramePhase phase, float dt, bool simulate)
    {
        if (_frameCallbacks.empty())
            return;
        const FrameEvent event = { phase, dt, simulate ? 1u : 0u, 0u, GetRenderer() };
        const std::vector<FrameCallbackEntry> callbacks = _frameCallbacks;
        for (const FrameCallbackEntry& entry : callbacks)
            entry.Fn(entry.User, &event);
    }

    namespace
    {
        struct JobTest
        {
            static constexpr int Count = 16;
            std::atomic<int> Ran{ 0 };
            std::mutex Mutex;
            std::set<std::thread::id> Threads;
            std::thread::id Main;
        };

        void RunJobTestWork(void* user)
        {
            auto* test = static_cast<JobTest*>(user);
            std::this_thread::sleep_for(std::chrono::milliseconds(4));
            {
                std::lock_guard<std::mutex> lock(test->Mutex);
                test->Threads.insert(std::this_thread::get_id());
            }
            ++test->Ran;
        }

        void RunJobTestJoin(void* user)
        {
            auto* test = static_cast<JobTest*>(user);
            xg::Log(xg::MessageType::Info, "[Jobs] continuation after %d/%d jobs, on the main thread: %s, worker threads used: %d",
                test->Ran.load(), JobTest::Count, std::this_thread::get_id() == test->Main ? "yes" : "no", static_cast<int>(test->Threads.size()));
            delete test;
        }
    }

    // XG_JOB_TEST=1: fan out worker jobs, join them in a main-thread continuation (run by the first frame's PumpMain).
    void Engine::RunJobTest()
    {
        JobSystem* jobs = GetSubsystem<JobSystem>();
        if (!jobs)
            return;
        auto* test = new JobTest();
        test->Main = std::this_thread::get_id();
        std::vector<JobHandle> work;
        for (int i = 0; i < JobTest::Count; ++i)
        {
            const JobDesc desc{ &RunJobTestWork, test, nullptr, 0, JobQueue::Worker, 0 };
            work.push_back(jobs->Schedule(&desc));
        }
        const JobDesc join{ &RunJobTestJoin, test, work.data(), static_cast<uint32_t>(work.size()), JobQueue::Main, 0 };
        const JobHandle joined = jobs->Schedule(&join);
        xg::Log(xg::MessageType::Info, "[Jobs] %u worker(s), scheduled %d jobs and a continuation (done before the frame: %s)",
            jobs->WorkerCount(), JobTest::Count, jobs->IsDone(joined) ? "yes" : "no");
    }

    static bool IsCoreCLRModule(const char* path)
    {
        return std::string(path).find(".CoreCLR.") != std::string::npos;
    }

    static ScriptBackendType DetectBackend(const char* path)
    {
        if(path == nullptr)
			return ScriptBackendType::Null;

        if (IsCoreCLRModule(path))
            return ScriptBackendType::CoreCLR;
        
        // TODO: refine as you add more backends
        return ScriptBackendType::Native;
    }

    const char* Engine::GetDefaultGroupFor(const char* path)
    {
        if (!path)
            return "default";

        if (IsCoreCLRModule(path))
            return "coreclr";

        // TODO: refine as you add more backends
        return "native";
    }

    ScriptHost* Engine::FindHostInGroupForBackend(const char* group,
        ScriptBackendType backend)
    {
        if (!group)
            return nullptr;

        auto* hosts = static_cast<HostStorage*>(_hostStorage);
        for (auto& entry : hosts->Hosts)
        {
            if (entry.Group == group && entry.Backend == backend)
                return entry.Host;
        }
        return nullptr;
    }

    ScriptHost* Engine::CreateHostFor(ScriptBackendType backend,
        const char* path)
    {
        if (!path)
            return new ScriptHostNull(this);

        switch (backend)
        {
        case ScriptBackendType::CoreCLR:
            return CreateScriptHostCoreCLR(this, path);

        case ScriptBackendType::Native:
        default:
            return CreateScriptHostNative(this, path);
			//TODO
        }
    }

    void Engine::RegisterHostInGroup(const char* group,
        ScriptBackendType backend,
        ScriptHost* host)
    {
        auto* hosts = static_cast<HostStorage*>(_hostStorage);
        HostEntry entry;
        entry.Group = group ? group : "default";
        entry.Backend = backend;
        entry.Host = host;
        hosts->Hosts.push_back(std::move(entry));
    }

    void Engine::RegisterCommonSubsystems()
    {
        auto subsystemFactory = new SubsystemFactoryImpl();
        RegisterSubsystem(_rootModule, subsystemFactory);

        subsystemFactory->Register<ComponentDataRegistry>("system.component",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* componentData = new ComponentDataRegistryImpl();
                reg.AddDestroyListener(moduleID, [](void* user, ActorID id)
                    {
                        static_cast<ComponentDataRegistry*>(user)->RemoveActor(id);
                    }, componentData);
                reg.AddActiveListener(moduleID, [](void* user, ActorID id, bool active)
                    {
                        static_cast<ComponentDataRegistry*>(user)->SetActorActive(id, active);
                    }, componentData);
                return componentData;
            });

        subsystemFactory->Register<TransformSystem>("data.transform",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = reg.GetEngine();
                auto* componentData = engine->GetSubsystem<ComponentDataRegistry>(moduleID);
                return new TransformSystemImpl(engine, componentData, moduleID);
            });

        subsystemFactory->Register<DispatchGraph>("system.dispatch",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = static_cast<Engine*>(reg.GetEngine());
                auto* graph = new DispatchGraphImpl(engine, engine->GetSubsystem<ComponentDataRegistry>(moduleID), engine->GetSubsystem<JobSystem>(moduleID), engine->_scriptTree);
                auto* messenger = static_cast<MessengerImpl*>(engine->GetSubsystem<Messenger>());
                engine->_dispatch = graph;
                if (messenger)
                    messenger->SetDispatch(graph);
                graph->SetOnShutdown([engine, messenger]()
                    {
                        engine->_dispatch = nullptr;
                        if (messenger)
                            messenger->SetDispatch(nullptr);
                    });
                return graph;
            });

        subsystemFactory->Register<LightSystem>("data.light",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = reg.GetEngine();
                auto* componentData = engine->GetSubsystem<ComponentDataRegistry>(moduleID);
                auto* transformSystem = engine->GetSubsystem<TransformSystem>(moduleID);
                return new LightSystemImpl(componentData, transformSystem, moduleID);
            });

        subsystemFactory->Register<MeshRenderSystem>("render.mesh",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = reg.GetEngine();
				auto* resources = engine->GetSubsystem<ResourceSystem>(moduleID);
                auto* componentData = engine->GetSubsystem<ComponentDataRegistry>(moduleID);
				auto* transformSystem = engine->GetSubsystem<TransformSystem>(moduleID);
                return new MeshRenderSystemImpl(componentData, resources, transformSystem, moduleID);
            });

        subsystemFactory->Register<RenderSceneSystem>("render.scene",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = reg.GetEngine();
                auto* componentData = engine->GetSubsystem<ComponentDataRegistry>(moduleID);
                auto* transformSystem = engine->GetSubsystem<TransformSystem>(moduleID);
                auto* resources = engine->GetSubsystem<ResourceSystem>(moduleID);
                auto* renderScene = new RenderSceneSystemImpl(componentData, transformSystem, moduleID);
                auto pipelineType = RegisterPipelineResources(*resources, moduleID);
                renderScene->SetPipelineResources(resources, pipelineType);
                return renderScene;
            });

        subsystemFactory->Register<ArchetypeDriveSystem>("render.archetype",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = reg.GetEngine();
                auto* componentData = engine->GetSubsystem<ComponentDataRegistry>(moduleID);
                auto* transformSystem = engine->GetSubsystem<TransformSystem>(moduleID);
                auto* resources = engine->GetSubsystem<ResourceSystem>(moduleID);
                return new ArchetypeDriveSystemImpl(engine, componentData, resources, transformSystem, moduleID);
            });

        subsystemFactory->Register<PhysicsSystem>("sim.physics",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = reg.GetEngine();
                auto* componentData = engine->GetSubsystem<ComponentDataRegistry>(moduleID);
                auto* transformSystem = engine->GetSubsystem<TransformSystem>(moduleID);
				auto* jobs = engine->GetSubsystem<JobSystem>(moduleID);
                auto* resources = engine->GetSubsystem<ResourceSystem>(moduleID);
                auto* physicsSystem = new PhysicsSystemImpl(componentData, transformSystem, jobs, moduleID);
                physicsSystem->SetEngine(engine);
                physicsSystem->SetResources(resources, RegisterPhysicsMaterialResources(*resources, moduleID),
                                                RegisterCollisionResources(*resources, moduleID));
                return physicsSystem;
            });

        subsystemFactory->Register<NavigationSystem>("sim.navigation",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = reg.GetEngine();
                auto* resources = engine->GetSubsystem<ResourceSystem>(moduleID);
                auto* navigation = new NavigationSystemImpl(engine->GetSubsystem<ComponentDataRegistry>(moduleID), engine->GetSubsystem<TransformSystem>(moduleID),
                    engine->GetSubsystem<PhysicsSystem>(moduleID), engine->GetSubsystem<JobSystem>(moduleID), moduleID);
                navigation->SetEngine(engine);
                navigation->SetResources(resources, RegisterNavmeshResources(*resources, moduleID));
                return navigation;
            });

        subsystemFactory->Register<AudioSystem>("sim.audio",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                auto* engine = reg.GetEngine();
                auto* audio = new AudioSystemImpl(&reg, engine->GetSubsystem<TransformSystem>(moduleID), moduleID);
                audio->SetComponentData(engine->GetSubsystem<ComponentDataRegistry>(moduleID));
                audio->SetPhysics(engine->GetSubsystem<PhysicsSystem>(moduleID));
                audio->SetJobs(engine->GetSubsystem<JobSystem>(moduleID));
                if (auto* resources = engine->GetSubsystem<ResourceSystem>(moduleID))
                    audio->SetResources(resources, RegisterAudioClipResources(*resources, moduleID));
                return audio;
            });

        subsystemFactory->Register<ui::UISystem>("ui.system",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                return ui::NewUISystem(reg.GetEngine()->GetSubsystem<ResourceSystem>(moduleID), moduleID);
            });

        subsystemFactory->Register<SceneDriver>("scene.driver",
            [](ActorRegistry& reg, uint32_t moduleID) -> Subsystem*
            {
                return new SceneDriverImpl(static_cast<Engine*>(reg.GetEngine()), moduleID);
            });
    }

    Subsystem* Engine::GetSubsystemImpl(TypeID id, ScriptModule* module)
    {
        if (module == nullptr)
            return _rootNode->GetSubsystem(id);

        Subsystem* system = nullptr;
        ScriptNode* node = _scriptTree->FindNode(module);
        if (node)
        {
            system = node->GetSubsystem(id);
        }
        return system;
    }

    Subsystem* Engine::GetSubsystemImpl(TypeID id, const char* moduleID)
    {
		ScriptModule* module = GetScriptModule(moduleID);       

        return GetSubsystemImpl(id, module);
    }

    Subsystem* Engine::GetSubsystemImpl(TypeID id, uint32_t moduleId)
    {
        if (ScriptNode* node = _scriptTree->FindNodeById(moduleId))
            return node->GetSubsystem(id);
        return _rootNode->GetSubsystem(id);
    }

    void Engine::RegisterSubsystemImpl(ScriptModule* module, TypeID id, Subsystem* system)
    {
        if (module == nullptr)
        {
            _rootNode->RegisterSubsystem(id, system);
            return;
        }

        ScriptNode* node = _scriptTree->FindNode(module);
        if (node)
        {
            node->RegisterSubsystem(id, system);
        }
    }

    bool Engine::UnregisterSubsystemImpl(ScriptModule* module, TypeID id)
    {
        if (module == nullptr)
            return _rootNode->ShutdownSubsystem(id);

        ScriptNode* node = _scriptTree->FindNode(module);
        return node ? node->ShutdownSubsystem(id) : false;
    }

    ScriptModule* Engine::GetParentScriptModule(ScriptModule* module) const
    {
        ScriptNode* node = module ? _scriptTree->FindNode(module) : nullptr;
        ScriptNode* parent = node ? node->GetParent() : nullptr;
        return parent ? parent->GetModule() : nullptr;
    }

    static int64_t UnixNowMs()
    {
        using namespace std::chrono;
        return duration_cast<milliseconds>(system_clock::now().time_since_epoch()).count();
    }

    ScriptModule* Engine::LoadThroughHost(const char* id, const char* path, const char* group, std::string& error)
    {
        ScriptBackendType backend = DetectBackend(path);

        ScriptHost* host = FindHostInGroupForBackend(group, backend);
        if (!host)
        {
            host = CreateHostFor(backend, path);
            if (!host)
            {
                error = "Couldn't create a script host for the file";
                xg::Log(xg::MessageType::Error,
                    "Failed to create script host for module: %s - %s",
                    id, path ? path : "");
                return nullptr;
            }

            RegisterHostInGroup(group, backend, host);
        }

        uint32_t newModuleID = ++_nextModuleId;
        ScriptModule* module = host->LoadModule(id, newModuleID, path, group);
        if (!module || !module->IsValid())
        {
            error = "The script host couldn't load the file";
            xg::Log(xg::MessageType::Error,
                "Failed to load script module: %s - %s",
                id, path ? path : "");
            return nullptr;
        }

        host->AddRef();
        return module;
    }

    void Engine::RecordFailure(const char* id, const char* path, ScriptModule* parent, const char* group, const char* error)
    {
        ForgetFailure(id);
        FailedModule failed;
        failed.Id = id;
        failed.Path = path ? path : "";
        failed.ParentId = parent && parent->GetId() ? parent->GetId() : "";
        failed.Group = group ? group : "";
        failed.Error = error ? error : "";
        _failedModules.push_back(std::move(failed));
    }

    void Engine::ForgetFailure(const char* id)
    {
        if (!id)
            return;
        std::erase_if(_failedModules, [id](const FailedModule& failed) { return failed.Id == id; });
    }

    ScriptModule* Engine::AddScriptModule(const char* id,
        const char* path,
        ScriptModule* parent,
        const char* group)
    {
        if (!id)
            return nullptr;

        auto* storage = static_cast<ModuleStorage*>(_moduleStorage);
        if (storage->Modules.contains(id))
        {
            xg::Log(xg::MessageType::Error, "Cannot add script module %s: the id is taken", id);
            return nullptr;
        }
        id = storage->Names.emplace(id).first->c_str();

        if(parent == nullptr)
			parent = _rootModule;

        const char* resolvedGroup = storage->Names.emplace(group ? group : GetDefaultGroupFor(path)).first->c_str();

        const auto start = std::chrono::steady_clock::now();
        std::string error;
        ScriptModule* module = LoadThroughHost(id, path, resolvedGroup, error);
        if (!module)
        {
            RecordFailure(id, path, parent, resolvedGroup, error.c_str());
            return nullptr;
        }

        xg::Log(xg::MessageType::Info,
            "Loaded script module: %s - %s (group: %s)",
            id, path ? path : "", resolvedGroup);

        if (!AttachModule(module, parent))
        {
            RecordFailure(id, path, parent, resolvedGroup, "The module's Init failed");
            return nullptr;
        }

        if (ScriptNode* node = _scriptTree->FindNode(module))
        {
            node->SetSource(path, static_cast<uint8_t>(DetectBackend(path)), false);
            node->MarkLoaded(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count(), UnixNowMs());
        }
        ForgetFailure(id);
        return module;
    }

    uint32_t Engine::AllocateModuleId()
    {
        return ++_nextModuleId;
    }

    bool Engine::AddExternalScriptModule(ScriptModule* module, ScriptModule* parent)
    {
        if (!module)
            return false;
        if (!module->IsValid() || !module->GetId() || GetScriptModule(module->GetId()))
        {
            xg::Log(xg::MessageType::Error, "Cannot add script module %s", module->GetId() ? module->GetId() : "<null>");
            ScriptHost* host = module->GetHost();
            delete module;
            XG_RELEASE_ONE(host);
            return false;
        }
        if (ScriptHost* host = module->GetHost())
            host->AddRef();
        xg::Log(xg::MessageType::Info, "Added script module: %s (id %u)", module->GetId(), module->GetModuleId());
        const auto start = std::chrono::steady_clock::now();
        if (!AttachModule(module, parent ? parent : _rootModule))
            return false;
        if (ScriptNode* node = _scriptTree->FindNode(module))
        {
            node->SetSource(nullptr, static_cast<uint8_t>(ScriptBackendType::CoreCLR), true);
            node->MarkLoaded(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count(), UnixNowMs());
        }
        return true;
    }

    // Registers the module, inserts it into the tree and initializes it (in that order, so parent lookups work during
    // Init). On failure the module is deleted and its host reference released.
    bool Engine::AttachModule(ScriptModule* module, ScriptModule* parent)
    {
        auto* storage = static_cast<ModuleStorage*>(_moduleStorage);
        const char* id = module->GetId();
        ScriptHost* host = module->GetHost();
        storage->Modules[id] = module;

        ScriptNode* node = _scriptTree->AddModule(module, parent);
        if (!node)
        {
            xg::Log(xg::MessageType::Error, "ScriptTree failed to attach module: %s", id);
            storage->Modules.erase(id);
            delete module;
            XG_RELEASE_ONE(host);
            return false;
        }

        if (!module->Initialize(this))
        {
            storage->Modules.erase(id);
            module->Shutdown();
            RemoveFrameCallbacks(module->GetModuleId());
            node->ShutdownAllSubsystems();
            _scriptTree->RemoveModule(module);
            delete module;
            XG_RELEASE_ONE(host);
            return false;
        }

        if (_dispatch)
            _dispatch->ModulesChanged();
        _scriptTree->ForEachNodeRecursive(node, [](ScriptNode* n)
            {
                n->ForEachSubsystem([](Subsystem* system)
                    {
                        system->Initialize();
                    });
            });
        return true;
    }

    // Shuts the module down while its node and subsystems still exist, then releases what it owns and deletes it.
    // The node stays in the tree; the caller removes it.
    void Engine::DestroyModule(ScriptModule* module)
    {
        ScriptHost* host = module->GetHost();
        const uint32_t moduleId = module->GetModuleId();
        module->Shutdown();
        if (_dispatch)
            _dispatch->RemoveSteps(moduleId);
        RemoveFrameCallbacks(module->GetModuleId());
        if (Renderer.valid())
            Renderer->UnregisterRenderFeatures(module->GetModuleId());
        if (JobSystem* jobs = GetSubsystem<JobSystem>())
            jobs->WaitModule(module->GetModuleId());
        if (ResourceSystem* resources = GetSubsystem<ResourceSystem>())
            resources->ReleaseModule(module->GetModuleId());
        if (MeshRenderSystem* meshes = GetSubsystem<MeshRenderSystem>(module))
            meshes->ReleaseRuntimeObjects(module->GetModuleId());
        if (ComponentDataRegistry* componentData = GetSubsystem<ComponentDataRegistry>(module))
            componentData->ReleaseModule(module->GetModuleId());
        if (ui::UISystem* gameUI = GetSubsystem<ui::UISystem>(module))
            gameUI->ReleaseModule(module->GetModuleId());
        if (ActorRegistry* actors = GetSubsystem<ActorRegistry>())
            actors->RemoveDestroyListeners(module->GetModuleId());
        if (ScriptNode* node = _scriptTree->FindNode(module))
            node->ShutdownAllSubsystems();
        delete module;
        _timings->RemoveModule(moduleId);
        XG_RELEASE_ONE(host);
    }

    FrameTimings* Engine::GetFrameTimings()
    {
        return _timings;
    }

    void Engine::SetModuleDispatchGroup(const char* id, const char* group)
    {
        if (ScriptNode* node = FindModuleNode(id))
            node->SetDispatchGroup(group);
        if (_dispatch)
            _dispatch->ModulesChanged();
    }

    void Engine::RunBetweenFrames(void (*fn)(void* user), void* user)
    {
        if (fn)
            _betweenFrames.emplace_back(fn, user);
    }

    ScriptNode* Engine::FindModuleNode(const char* id)
    {
        ScriptModule* module = id ? GetScriptModule(id) : nullptr;
        return module ? _scriptTree->FindNode(module) : nullptr;
    }

    bool Engine::SetModulePaused(const char* id, bool paused)
    {
        ScriptNode* node = FindModuleNode(id);
        if (!node)
            return false;
        node->SetPaused(paused);
        return true;
    }

    bool Engine::IsModulePaused(const char* id)
    {
        ScriptNode* node = FindModuleNode(id);
        return node && node->IsPaused();
    }

    bool Engine::StepModule(const char* id)
    {
        ScriptNode* node = FindModuleNode(id);
        if (!node)
            return false;
        node->RequestStep();
        return true;
    }

    void Engine::SetActorUpdatesPaused(bool paused)
    {
        _actorsPaused = paused;
    }

    bool Engine::AreActorUpdatesPaused() const
    {
        return _actorsPaused;
    }

    void Engine::StepActorUpdates()
    {
        _actorStep = true;
    }

    float Engine::ActorFrameDelta(void* user, uint32_t moduleId, float dt)
    {
        Engine* engine = static_cast<Engine*>(user);
        if (engine->_actorsPaused)
        {
            if (!engine->_actorStep)
                return -1.0f;
            dt = ScriptNode::StepDeltaTime;
        }
        ScriptModule* module = engine->GetScriptModule(moduleId);
        ScriptNode* node = module ? engine->_scriptTree->FindNode(module) : nullptr;
        return node ? node->FrameDelta(dt) : dt;
    }

    float Engine::FixedFrameDelta(void* user, uint32_t moduleId, float fixedDt)
    {
        return ActorFrameDelta(user, moduleId, fixedDt) < 0.0f ? -1.0f : fixedDt;
    }

    void Engine::SetFixedUpdate(int hz, int maxSteps)
    {
        if (hz > 0)
            _config.FixedUpdateHz = (std::min)(hz, 1000);
        if (maxSteps > 0)
            _config.MaxFixedSteps = (std::min)(maxSteps, 64);
    }

    void Engine::SetTimeScale(float scale)
    {
        if (std::isfinite(scale))
            _timeScale = (std::clamp)(scale, 0.0f, MaxTimeScale);
    }

    void Engine::RunFixedSteps(float dt)
    {
        const float fixedDt = 1.0f / static_cast<float>(_config.FixedUpdateHz > 0 ? _config.FixedUpdateHz : 60);
        const int maxSteps = _config.MaxFixedSteps > 0 ? _config.MaxFixedSteps : 4;
        FireFrame(FramePhase::FixedBegin, dt, false);

        int steps = 0;
        if (_actorsPaused)
        {
            _fixedAccumulator = 0.0f;
            steps = _actorStep ? 1 : 0;
        }
        else
        {
            steps = TakeFixedSteps(_fixedAccumulator, dt, fixedDt, maxSteps, _time.Scale);
        }
        _time.FixedAlpha = _actorsPaused ? 1.0f : (std::clamp)(_fixedAccumulator / fixedDt, 0.0f, 1.0f);

        if (steps == 0)
        {
            if (_actorsPaused)
                FireFrame(FramePhase::FixedStep, fixedDt, false);
            return;
        }
        ActorRegistry* actors = GetSubsystem<ActorRegistry>();
        for (int i = 0; i < steps; ++i)
        {
            if (actors)
                actors->UpdateActorsFixedPerModule(fixedDt, &Engine::FixedFrameDelta, this);
            if (_dispatch)
                _dispatch->RunFixed(fixedDt, &Engine::FixedFrameDelta, this);
            FireFrame(FramePhase::FixedStep, fixedDt, true);
        }
    }

    void Engine::DrainBetweenFrames()
    {
        if (_betweenFrames.empty())
            return;
        std::vector<std::pair<void (*)(void*), void*>> pending;
        pending.swap(_betweenFrames);
        for (auto& [fn, user] : pending)
            fn(user);
    }

    ScriptModule* Engine::GetScriptModule(const char* id)
    {
        if (!id)
            return nullptr;

        auto* storage = static_cast<ModuleStorage*>(_moduleStorage);
        auto it = storage->Modules.find(id);

        return (it != storage->Modules.end()) ? it->second : nullptr;
    }

    void Engine::RemoveScriptModule(const char* id)
    {
        if (!id)
            return;

        auto* storage = static_cast<ModuleStorage*>(_moduleStorage);
        auto it = storage->Modules.find(id);
        if (it == storage->Modules.end())
        {
            ForgetFailure(id);
            return;
        }
        ScriptModule* module = it->second;
        if (!module || module == _rootModule)
        {
            if (!module)
                storage->Modules.erase(it);
            return;
        }

        std::vector<ScriptModule*> removed;
        _scriptTree->CollectDescendants(module, removed);
        removed.push_back(module);
        for (ScriptModule* m : removed)
        {
            xg::Log(xg::MessageType::Info, "Removing script module: %s", m->GetId());
            for (auto entry = storage->Modules.begin(); entry != storage->Modules.end(); ++entry)
            {
                if (entry->second == m)
                {
                    storage->Modules.erase(entry);
                    break;
                }
            }
        }
        for (ScriptModule* m : removed)
        {
            const std::string removedId = m->GetId();
            std::erase_if(_failedModules, [&removedId](const FailedModule& failed) { return failed.ParentId == removedId; });
        }
        for (ScriptModule* m : removed)
            DestroyModule(m);
        _scriptTree->RemoveModule(module);
    }

    void Engine::StopNode(ScriptNode* node)
    {
        auto* storage = static_cast<ModuleStorage*>(_moduleStorage);
        ScriptModule* module = node->_module;
        const char* id = storage->Names.emplace(module->GetId()).first->c_str();
        const char* group = storage->Names.emplace(module->GetGroup() ? module->GetGroup() : "").first->c_str();

        DestroyModule(module);

        auto* placeholder = new ScriptModuleNull(id, ++_nextModuleId, group);
        placeholder->Initialize(this);
        storage->Modules[id] = placeholder;
        _scriptTree->SetNodeModule(node, placeholder);
        if (_dispatch)
            _dispatch->ModulesChanged();
        node->_stopped = true;
        node->_lastUpdateMs = 0.0;
    }

    bool Engine::StartNode(ScriptNode* node)
    {
        auto* storage = static_cast<ModuleStorage*>(_moduleStorage);
        ScriptModule* placeholder = node->_module;
        const char* id = placeholder->GetId();
        if (node->_external)
        {
            node->SetError("External modules are started by the module that added them");
            xg::Log(xg::MessageType::Warning, "[Modules] %s can't start by itself: its owner adds it", id);
            return false;
        }

        const std::string path = node->_path;
        const char* group = placeholder->GetGroup();
        const auto start = std::chrono::steady_clock::now();
        std::string error;
        ScriptModule* module = LoadThroughHost(id, path.empty() ? nullptr : path.c_str(), group, error);
        if (!module)
        {
            node->SetError(error.c_str());
            return false;
        }

        ScriptHost* host = module->GetHost();
        storage->Modules[id] = module;
        _scriptTree->SetNodeModule(node, module);
        node->_stopped = false;
        delete placeholder;

        if (!module->Initialize(this))
        {
            module->Shutdown();
            node->ShutdownAllSubsystems();
            delete module;
            XG_RELEASE_ONE(host);
            auto* stopped = new ScriptModuleNull(id, ++_nextModuleId, group);
            stopped->Initialize(this);
            storage->Modules[id] = stopped;
            _scriptTree->SetNodeModule(node, stopped);
            node->_stopped = true;
            node->SetError("The module's Init failed");
            xg::Log(xg::MessageType::Error, "[Modules] %s failed to initialize", id);
            return false;
        }

        node->ForEachSubsystem([](Subsystem* system) { system->Initialize(); });
        node->MarkLoaded(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count(), UnixNowMs());

        for (auto& child : node->_children)
        {
            if (child->_stopped && child->_restartWithParent)
            {
                child->_restartWithParent = false;
                StartNode(child.get());
            }
        }
        return true;
    }

    bool Engine::ShutdownScriptModule(const char* id)
    {
        ScriptNode* node = FindModuleNode(id);
        if (!node || node == _rootNode || node->_stopped)
            return false;

        const auto start = std::chrono::steady_clock::now();
        std::vector<ScriptNode*> order;
        std::function<void(ScriptNode*)> collect = [&](ScriptNode* n)
            {
                for (auto& child : n->_children)
                    collect(child.get());
                order.push_back(n);
            };
        collect(node);

        const std::string name = id;
        for (ScriptNode* n : order)
        {
            if (n != node)
                n->_restartWithParent = !n->_stopped;
            if (!n->_stopped)
                StopNode(n);
        }
        xg::Log(xg::MessageType::Info, "[Modules] %s shut down in %.1f ms", name.c_str(),
            std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count());
        return true;
    }

    bool Engine::StartScriptModule(const char* id)
    {
        if (!id)
            return false;

        const auto start = std::chrono::steady_clock::now();
        ScriptNode* node = FindModuleNode(id);
        if (!node)
        {
            auto failed = std::find_if(_failedModules.begin(), _failedModules.end(),
                [id](const FailedModule& entry) { return entry.Id == id; });
            if (failed == _failedModules.end())
                return false;
            const FailedModule retry = *failed;
            ScriptNode* parentNode = FindModuleNode(retry.ParentId.c_str());
            if (!parentNode || parentNode->_stopped)
                return false;
            const bool started = AddScriptModule(retry.Id.c_str(), retry.Path.empty() ? nullptr : retry.Path.c_str(),
                parentNode->GetModule(), retry.Group.empty() ? nullptr : retry.Group.c_str()) != nullptr;
            if (started)
                xg::Log(xg::MessageType::Info, "[Modules] %s started", retry.Id.c_str());
            return started;
        }

        if (!node->_stopped)
            return false;
        if (node->GetParent() && node->GetParent()->_stopped)
        {
            xg::Log(xg::MessageType::Warning, "[Modules] %s can't start while its parent is shut down", id);
            return false;
        }

        const std::string name = id;
        const bool started = StartNode(node);
        if (started)
            xg::Log(xg::MessageType::Info, "[Modules] %s started in %.1f ms", name.c_str(),
                std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count());
        return started;
    }

    bool Engine::RestartScriptModule(const char* id)
    {
        ScriptNode* node = FindModuleNode(id);
        if (!node || node == _rootNode)
            return false;
        const std::string name = id;
        if (!node->_stopped && !ShutdownScriptModule(name.c_str()))
            return false;
        return StartScriptModule(name.c_str());
    }

    void Engine::VisitScriptModules(ScriptModuleVisitor visitor, void* user)
    {
        if (!visitor)
            return;

        std::unordered_map<std::string, uint32_t> depths;
        std::function<void(ScriptNode*, const char*, uint32_t)> visit = [&](ScriptNode* node, const char* parentId, uint32_t depth)
            {
                ScriptModule* module = node->GetModule();
                if (!module)
                    return;
                ScriptModuleInfo info{};
                info.Size = sizeof(ScriptModuleInfo);
                info.Id = module->GetId() ? module->GetId() : "";
                info.ParentId = parentId;
                info.Path = node->_path.c_str();
                info.Group = module->GetGroup() ? module->GetGroup() : "";
                info.Error = node->_error.c_str();
                info.ModuleId = module->GetModuleId();
                info.Depth = depth;
                info.Backend = static_cast<ScriptBackendType>(node->_backend);
                if (node->_stopped)
                    info.Status = node->_error.empty() ? ScriptModuleStatus::Stopped : ScriptModuleStatus::Failed;
                else
                    info.Status = node->_paused ? ScriptModuleStatus::Paused : ScriptModuleStatus::Running;
                if (node == _rootNode)
                    info.Kind = ScriptModuleKind::Root;
                else if (node->_external)
                    info.Kind = ScriptModuleKind::External;
                else if (node->_path.empty())
                    info.Kind = ScriptModuleKind::Null;
                else
                    info.Kind = ScriptModuleKind::Path;
                info.SubsystemCount = static_cast<uint32_t>(node->GetSubsystemCount());
                info.UpdateCount = node->_updateCount;
                info.LastUpdateMs = node->_lastUpdateMs;
                info.AverageUpdateMs = node->_avgUpdateMs;
                info.LoadMs = node->_loadMs;
                info.LoadedAtUnixMs = node->_loadedAt;
                depths[info.Id] = depth;
                visitor(user, &info);
                for (auto& child : node->_children)
                    visit(child.get(), info.Id, depth + 1);
            };
        if (_rootNode)
            visit(_rootNode, "", 0);

        for (const FailedModule& failed : _failedModules)
        {
            ScriptModuleInfo info{};
            info.Size = sizeof(ScriptModuleInfo);
            info.Id = failed.Id.c_str();
            info.ParentId = failed.ParentId.c_str();
            info.Path = failed.Path.c_str();
            info.Group = failed.Group.c_str();
            info.Error = failed.Error.c_str();
            auto depth = depths.find(failed.ParentId);
            info.Depth = depth != depths.end() ? depth->second + 1 : 1;
            info.Backend = DetectBackend(failed.Path.empty() ? nullptr : failed.Path.c_str());
            info.Status = ScriptModuleStatus::Failed;
            info.Kind = failed.Path.empty() ? ScriptModuleKind::Null : ScriptModuleKind::Path;
            visitor(user, &info);
        }
    }

    void Engine::AddModuleLogCallback(ModuleLogCallback cb)
    {
        if (_logger)
            _logger->AddModuleCallback(cb);
    }

    void Engine::RemoveModuleLogCallback(ModuleLogCallback cb)
    {
        if (_logger)
            _logger->RemoveModuleCallback(cb);
    }

    ScriptModule* Engine::GetScriptModule(uint32_t moduleID)
    {
        ScriptModule* module = nullptr;
        auto* storage = static_cast<ModuleStorage*>(_moduleStorage);
        for (auto& [id, content] : storage->Modules)
        {
            if (content->GetModuleId() == moduleID)
            {
                module = content;
                break;
            }
        }
        return module;
    }

    // A game without a renderer runs at 60 frames a second: no frame is presented, so nothing else paces it.
    void Engine::Run()
    {
        static constexpr float MaxDeltaTime = 0.25f;
        static constexpr float MainJobBudget = 0.008f;

        using Clock = std::chrono::steady_clock;
        EventQueue* eventQueue = GetSubsystem<EventQueue>();
        InputSystem* input = GetSubsystem<InputSystem>();
        Clock::time_point last = Clock::now();

        double splashHold = 0.0;
        char hold[32] = {};
        if (Splash && xg::GetEnv("XG_UI_TEST_SPLASH_HOLD", hold, sizeof(hold)))
            splashHold = (std::max)(std::atof(hold), 0.0);
        const Clock::time_point splashUntil = last + std::chrono::duration_cast<Clock::duration>(std::chrono::duration<double>(splashHold));
        ReportStartup("Ready", "", 1.0f);

        while (!MainWindow->ShouldClose())
        {
            const Clock::time_point now = Clock::now();
            const float frameTime = std::chrono::duration<float>(now - last).count();
            last = now;
            const float dt = (std::min)(frameTime, MaxDeltaTime);
#ifdef _DEBUG
            if (frameTime > MaxDeltaTime)
                xg::Log(xg::MessageType::Info, "Frame took %.2f s; delta capped to %.2f s", frameTime, MaxDeltaTime);
#endif
            AdvanceTime(_time, dt, _timeScale, _actorsPaused, _actorStep, ScriptNode::StepDeltaTime);

            {
                const FrameTimeScope stage(_timings, FrameTimeKind::Stage, "Frame Start");
                if (eventQueue)
                    eventQueue->Clear();
                MainWindow->PollEvents();
                if (input && eventQueue)
                    input->Update(eventQueue->Data(), eventQueue->Count());
                FireFrame(FramePhase::Input, dt, false);

                const FrameTimeScope main(_timings, FrameTimeKind::System, "Main Thread Jobs");
                if (JobSystem* jobs = GetSubsystem<JobSystem>())
                    jobs->PumpMain(MainJobBudget);
            }
            {
                const FrameTimeScope stage(_timings, FrameTimeKind::Stage, "Modules");
                _scriptTree->Update(dt);
            }
            {
                const FrameTimeScope stage(_timings, FrameTimeKind::Stage, "Actor Updates");
                if (ActorRegistry* actors = GetSubsystem<ActorRegistry>())
                    actors->UpdateActorsPerModule(dt * _time.Scale, &Engine::ActorFrameDelta, this);
                if (_dispatch)
                    _dispatch->RunFlow(DispatchFlow::BeforePhysics, dt, dt * _time.Scale, &Engine::ActorFrameDelta, this);
            }
            {
                const FrameTimeScope stage(_timings, FrameTimeKind::Stage, "Fixed Steps");
                RunFixedSteps(dt * _time.Scale);
                FireFrame(FramePhase::FixedEnd, dt, false);
            }
            if (_dispatch)
            {
                const FrameTimeScope stage(_timings, FrameTimeKind::Stage, "After Physics");
                _dispatch->RunFlow(DispatchFlow::AfterPhysics, dt, dt * _time.Scale, &Engine::ActorFrameDelta, this);
            }
            _scriptTree->ClearSteps();
            _actorStep = false;

            DrainBetweenFrames();
            {
                const FrameTimeScope stage(_timings, FrameTimeKind::Stage, "Before Render");
                FireFrame(FramePhase::PreRender, dt, false);
                UpdatePlayerView();
            }
            {
                const FrameTimeScope stage(_timings, FrameTimeKind::Stage, "Render");
                if (Renderer)
                    Renderer->Render();
            }
            {
                const FrameTimeScope stage(_timings, FrameTimeKind::Stage, "Frame End");
                FireFrame(FramePhase::PostRender, dt, false);
                if (ResourceSystem* resources = GetSubsystem<ResourceSystem>())
                    resources->Collect();
            }

            if (Splash)
            {
                if (Clock::now() >= splashUntil)
                    CloseSplash();
                else
                    Splash->Pump();
            }
            _timings->EndFrame();

            if (_config.PlayerView && !Renderer)
                std::this_thread::sleep_until(now + std::chrono::microseconds(16667));
        }
        CloseSplash();
    }

    void Engine::UpdatePlayerView()
    {
        if (!_config.PlayerView || _playerViewFailed || !Renderer || !MainWindow || MainWindow->IsMinimized())
            return;
        const int width = (std::max)(MainWindow->GetWidth(), 1);
        const int height = (std::max)(MainWindow->GetHeight(), 1);
        if (!_playerView)
        {
            _playerView = Renderer->CreateRenderView(width, height);
            if (!_playerView)
            {
                _playerViewFailed = true;
                xg::Log(xg::MessageType::Warning, "The player view can't be created; the window stays empty");
                return;
            }
            Renderer->SetRenderViewFlags(_playerView, static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::UseMainCamera) | static_cast<uint32_t>(RenderViewFlags::PlayerView)));
            xg::Log(xg::MessageType::Info, "Player view %dx%d", width, height);
        }
        else if (width != _playerWidth || height != _playerHeight)
            Renderer->ResizeRenderView(_playerView, width, height);
        _playerWidth = width;
        _playerHeight = height;

        const float w = static_cast<float>(width);
        const float h = static_cast<float>(height);
        const Color32 white(255, 255, 255, 255);
        const UIVertex vertices[4] = {
            { Vec2(0.0f, 0.0f), Vec2(0.0f, 0.0f), white },
            { Vec2(w, 0.0f), Vec2(1.0f, 0.0f), white },
            { Vec2(w, h), Vec2(1.0f, 1.0f), white },
            { Vec2(0.0f, h), Vec2(0.0f, 1.0f), white },
        };
        const uint16_t indices[6] = { 0, 1, 2, 0, 2, 3 };
        const UIDrawCommand command = { Rect(Vec2(0.0f, 0.0f), Vec2(w, h)), _playerView, 0, 0, 6 };
        UIDrawList list = {};
        list.Vertices = vertices;
        list.VertexCount = 4;
        list.Indices = indices;
        list.IndexCount = 6;
        list.Commands = &command;
        list.CommandCount = 1;
        list.DisplayPos = Vec2(0.0f, 0.0f);
        list.DisplaySize = Vec2(w, h);
        list.FramebufferScale = Vec2(1.0f, 1.0f);
        Renderer->SubmitUI(&list);
    }

    void Engine::CloseSplash()
    {
        if (!Splash)
            return;
        if (MainWindow)
            MainWindow->Show();
        Splash.reset();
    }

    void Engine::ReportStartup(const char* step, const char* detail, float progress)
    {
        if (!Splash)
            return;
        if (_startupStepLimit >= 0 && _startupSteps > _startupStepLimit)
            return;
        if (step && _startupStepLimit >= 0 && ++_startupSteps > _startupStepLimit)
            return;
        if (!std::isnan(progress))
            _startupProgress = progress;
        Splash->SetStep(step, _startupProgress);
        if (detail)
            Splash->SetDetail(detail);
        Splash->Pump();
    }

    void Engine::PumpStartup()
    {
        if (Splash)
            Splash->Pump();
    }

    void Engine::Shutdown()
    {
        auto* storage = static_cast<ModuleStorage*>(_moduleStorage);

        std::vector<ScriptModule*> modules;
        modules.reserve(storage->Modules.size());
        for (auto& pair : storage->Modules)
        {
            if (pair.second)
                modules.push_back(pair.second);
        }
        storage->Modules.clear();

        std::sort(modules.begin(), modules.end(), [](ScriptModule* a, ScriptModule* b)
            {
                return a->GetModuleId() > b->GetModuleId();
            });

        for (ScriptModule* module : modules)
        {
            if (ScriptNode* node = _scriptTree->FindNode(module))
                node->ShutdownAllSubsystems();

            ScriptHost* host = module->GetHost();
            module->Shutdown();
            RemoveFrameCallbacks(module->GetModuleId());
            if (Renderer.valid())
                Renderer->UnregisterRenderFeatures(module->GetModuleId());
            if (JobSystem* jobs = GetSubsystem<JobSystem>())
                jobs->WaitModule(module->GetModuleId());
            if (ResourceSystem* resources = GetSubsystem<ResourceSystem>())
                resources->ReleaseModule(module->GetModuleId());
            if (ComponentDataRegistry* componentData = GetSubsystem<ComponentDataRegistry>(module))
                componentData->ReleaseModule(module->GetModuleId());
            if (ui::UISystem* gameUI = GetSubsystem<ui::UISystem>(module))
                gameUI->ReleaseModule(module->GetModuleId());
            if (ActorRegistry* actors = GetSubsystem<ActorRegistry>())
                actors->RemoveDestroyListeners(module->GetModuleId());
            delete module;
            XG_RELEASE_ONE(host);
        }

        if (JobSystem* jobs = GetSubsystem<JobSystem>())
            jobs->WaitIdle();
        _scriptTree->Shutdown();

        // Destroy hosts
        auto* hosts = static_cast<HostStorage*>(_hostStorage);
        for (auto& entry : hosts->Hosts)
        {
            XG_SAFE_RELEASE(entry.Host);
        }
        hosts->Hosts.clear();

        // Renderer cleanup
        _playerView = 0;
        Renderer.reset();        

        xg::RendererLib = nullptr;
    }

    void Engine::AddLogCallback(LogCallback cb)
    {
        _logger->AddCallback(cb);
    }

    void Engine::RemoveLogCallback(LogCallback cb)
    {
        _logger->RemoveCallback(cb);
    }

    Logger* Engine::GetLogger()
    {
        return _logger;
    }

    CodecRegistry* Engine::GetCodecRegistry(ScriptBackendType backendType) const
    {
        switch (backendType)
        {
        case xg::ScriptBackendType::CoreCLR:
            return _coreclrCodecRegistry;
        case xg::ScriptBackendType::Native:
			return _nativeCodecRegistry;
        default:
            break;
        }
        return nullptr;
    }

    XG_DECLARE_UNIQUE_TYPE(DynamicObjectImpl)
    DynamicObjectUnique Engine::CreateDynamic(const TypeSchema* schema)
    {
        return DynamicObjectUnique(
            xgUniqueHandle{ MakeDynamicObjectImplUniqueHandle(new DynamicObjectImpl(schema)) }
        );
    }

}
