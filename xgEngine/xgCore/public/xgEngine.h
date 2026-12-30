// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once

#include "xgHandles.h"
#include "xgWindow.h"
#include "xgRenderer.h"
#include "xgScriptEngine.h"
#include "xgScriptHost.h"
#include "xgEventQueue.h"
#include "xgEventDispatcher.h"
#include "xgLog.h"
#include "xgEngineDef.h"
#include "xgSplash.h"
#include <string>
#include <utility>
#include <vector>
namespace xg
{
    class ScriptModule;
    class ScriptHost;
    class ScriptTree;
	class MessageCodec;
    class Messenger;
	class CodecRegistry;
    class ScriptNode;
    struct Subsystem;
    class LoggerImpl;

#ifdef _MSC_VER
#pragma warning(push)
#pragma warning(disable: 4251 4275)
#endif
    class XG_API Engine : public ScriptEngine
    {
    public:
        Engine();
        ~Engine();

        bool Initialize(const EngineConfig& config);
        bool SetRendererModule(const char* path);

        // The resource types registered against the current renderer (0 without one).
        struct RenderResourceTypes
        {
            uint32_t Texture = 0;
            uint32_t Shader = 0;
            uint32_t Material = 0;
            uint32_t Mood = 0;
        };
        RenderResourceTypes GetRenderResourceTypes() const;

        void Run();
        void Shutdown();

        ScriptModule* AddScriptModule(const char* id,
            const char* path,
            ScriptModule* parent = nullptr, 
            const char* group = nullptr) override;

        ScriptModule* GetScriptModule(const char* id) override;
        void RemoveScriptModule(const char* id) override;
        ScriptModule* GetScriptModule(uint32_t moduleID) override;

        RendererUnique Renderer;
        WindowUnique MainWindow;
        // Startup splash, set by the host before Initialize; Run shows MainWindow and closes it after the first frame.
        SplashScreenUnique Splash;

		TypeRegistry* GetTypeRegistry() override { return _typeRegistry.get(); }

        void AddLogCallback(LogCallback cb) override;
        void RemoveLogCallback(LogCallback cb) override;
        Logger* GetLogger() override;
        const EngineConfig* GetEngineConfig() const override { return &_config; }

		CodecRegistry* GetCodecRegistry(ScriptBackendType backendType) const override;
		PayloadMode GetPayloadMode() const override { return PayloadMode::JSON; }
        DynamicObjectUnique CreateDynamic(const TypeSchema* schema) override;

    private:
        const char* GetDefaultGroupFor(const char* path);

        ScriptHost* FindHostInGroupForBackend(const char* group,
            ScriptBackendType backend);

        ScriptHost* CreateHostFor(ScriptBackendType backend,
            const char* path);

        void RegisterHostInGroup(const char* group,
            ScriptBackendType backend,
            ScriptHost* host);

        void RegisterCommonSubsystems();
	protected:
		Subsystem* GetSubsystemImpl(TypeID id, ScriptModule* module) override;
		Subsystem* GetSubsystemImpl(TypeID id, const char* moduleID) override;
        Subsystem* GetSubsystemImpl(TypeID id, uint32_t moduleId) override;
		void RegisterSubsystemImpl(ScriptModule* module, TypeID id, Subsystem* system) override;
		bool UnregisterSubsystemImpl(ScriptModule* module, TypeID id) override;
    public:
        ScriptModule* GetParentScriptModule(ScriptModule* module) const override;
        void ReportStartup(const char* step, const char* detail, float progress) override;
        void PumpStartup() override;
        void RunBetweenFrames(void (*fn)(void* user), void* user) override;
        uint32_t AllocateModuleId() override;
        bool AddExternalScriptModule(ScriptModule* module, ScriptModule* parent) override;
        bool SetModulePaused(const char* id, bool paused) override;
        bool IsModulePaused(const char* id) override;
        bool StepModule(const char* id) override;
        void SetActorUpdatesPaused(bool paused) override;
        bool AreActorUpdatesPaused() const override;
        void StepActorUpdates() override;
        void VisitScriptModules(ScriptModuleVisitor visitor, void* user) override;
        bool ShutdownScriptModule(const char* id) override;
        bool StartScriptModule(const char* id) override;
        bool RestartScriptModule(const char* id) override;
        void AddModuleLogCallback(ModuleLogCallback cb) override;
        void RemoveModuleLogCallback(ModuleLogCallback cb) override;
        void SetFixedUpdate(int hz, int maxSteps) override;
        void AddFrameCallback(uint32_t moduleId, FrameCallback fn, void* user) override;
        void RemoveFrameCallbacks(uint32_t moduleId) override;
        xg::Renderer* GetRenderer() const override;
        void SetExitCode(int code) override { _exitCode = code; }
        int GetExitCode() const { return _exitCode; }
        const TimeState* GetTime() const override { return &_time; }
        void SetTimeScale(float scale) override;
        FrameTimings* GetFrameTimings() override;
        void SetModuleDispatchGroup(const char* id, const char* group) override;
    private:
        struct FailedModule
        {
            std::string Id;
            std::string Path;
            std::string ParentId;
            std::string Group;
            std::string Error;
        };
        ScriptModule* LoadThroughHost(const char* id, const char* path, const char* group, std::string& error);
        void RecordFailure(const char* id, const char* path, ScriptModule* parent, const char* group, const char* error);
        void ForgetFailure(const char* id);
        void StopNode(ScriptNode* node);
        bool StartNode(ScriptNode* node);
        ScriptNode* FindModuleNode(const char* id);
        static float ActorFrameDelta(void* user, uint32_t moduleId, float dt);
        static float FixedFrameDelta(void* user, uint32_t moduleId, float fixedDt);
        void RunFixedSteps(float dt);
        void FireFrame(FramePhase phase, float dt, bool simulate);
        bool AttachModule(ScriptModule* module, ScriptModule* parent);
        void DestroyModule(ScriptModule* module);
        void DrainBetweenFrames();
        void CloseSplash();
        void UpdatePlayerView();
        void RunJobTest();

        uint32_t _textureType = 0;
        uint32_t _modelType = 0;
        uint32_t _shaderType = 0;
        uint32_t _materialType = 0;
        uint32_t _moodType = 0;
        struct FrameCallbackEntry
        {
            uint32_t ModuleId = 0;
            FrameCallback Fn = nullptr;
            void* User = nullptr;
        };
        std::vector<FrameCallbackEntry> _frameCallbacks;
        float _fixedAccumulator = 0.0f;
        TimeState _time = { 0.0, 0.0, 0, 1.0f, 0.0f, 0.0f, 1.0f };
        float _timeScale = 1.0f;
        class FrameTimingsImpl* _timings = nullptr;
        class DispatchGraphImpl* _dispatch = nullptr;
        uint64_t _playerView = 0;
        bool _softwareRendering = true;
        int _playerWidth = 0;
        int _playerHeight = 0;
        int _exitCode = 0;
        bool _playerViewFailed = false;

        int _startupSteps = 0;
        int _startupStepLimit = -1;
        float _startupProgress = 0.0f;

        std::unordered_map<TypeID, Subsystem*> _subsystems;

        LoggerImpl* _logger = nullptr;
        EngineConfig _config;

        uint32_t _nextModuleId = 0;
        std::vector<FailedModule> _failedModules;
        std::vector<std::pair<void (*)(void*), void*>> _betweenFrames;
        bool _actorsPaused = false;
        bool _actorStep = false;
        void* _rendererLib = nullptr;

        void* _moduleStorage = nullptr;
        void* _hostStorage = nullptr;

        ScriptTree* _scriptTree = nullptr;
		ScriptModule* _rootModule = nullptr;
		ScriptNode* _rootNode = nullptr;
		xgUnique<TypeRegistry> _typeRegistry;

		CodecRegistry* _nativeCodecRegistry = nullptr;
        CodecRegistry* _coreclrCodecRegistry = nullptr;
    };
#ifdef _MSC_VER
#pragma warning(pop)
#endif
}
