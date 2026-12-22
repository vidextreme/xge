#include "pch.h"
#include "GameKernel.h"
#include "xgScriptHost.h"
#include "xgScriptEngine.h"
#include "xgSceneGraph.h"
#include "xgSceneGraphFactory.h"
#include "xgSubsystemFactory.h"
#include "xgSceneDriver.h"
#include "xgActorRegistry.h"
#include "xgHierarchyNode.h"
#include "xgActorSystem.h"
#include "xgComponentData.h"
#include "xgEnv.h"
#include "xgLights.h"
#include "xgPhysics.h"
#include "xgAudio.h"
#include "AudioTest.h"
#include "xgTransforms.h"
#include "xgLog.h"
#include "xgRenderer.h"
#include "xgRenderPass.hpp"
#include "xgRenderScene.h"
#include "xgResources.h"
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdio>
#include <cstring>

namespace xg
{
	namespace
	{
		void LoadAudioEvents(ScriptEngine* engine, uint32_t moduleId, const char* dataPath)
		{
			auto* audio = engine->GetSubsystem<AudioSystem>(moduleId);
			if (!audio)
				return;
			const std::string path = std::string(dataPath) + "/AudioEvents.xde";
			std::ifstream file(std::filesystem::path(std::u8string(path.begin(), path.end())), std::ios::binary);
			if (!file)
				return;
			std::vector<uint8_t> data((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
			if (data.empty() || !audio->LoadEventTable(data.data(), data.size()))
				xg::Log(MessageType::Warning, "[Audio] %s isn't a valid audio event table", path.c_str());
		}

		void LogSettings(RenderSceneSystem* scene, uint64_t feature, const char* label)
		{
			char text[512] = {};
			size_t length = 0;
			const uint64_t type = scene->GetRenderFeatureType(feature);
			uint8_t block[256] = {};
			const uint32_t size = scene->GetRenderFeatureSettings(feature, block, sizeof(block));
			for (uint32_t i = 0; type != 0 && length < sizeof(text) - 64; ++i)
			{
				XG_RenderSettingDesc desc = {};
				desc.Size = sizeof(desc);
				if (!scene->GetRenderFeatureTypeSetting(type, i, &desc))
					break;
				float values[4] = {};
				uint32_t count = 1;
				if (desc.Type == XG_RenderSettingInt || desc.Type == XG_RenderSettingBool)
				{
					int32_t number = 0;
					std::memcpy(&number, block + desc.Offset, sizeof(number));
					values[0] = static_cast<float>(number);
				}
				else
				{
					count = desc.Type == XG_RenderSettingFloat ? 1u : desc.Type == XG_RenderSettingFloat2 ? 2u : desc.Type == XG_RenderSettingFloat3 ? 3u : 4u;
					std::memcpy(values, block + desc.Offset, count * sizeof(float));
				}
				length += std::snprintf(text + length, sizeof(text) - length, "%s%s=", i ? " " : "", desc.Name);
				for (uint32_t c = 0; c < count; ++c)
					length += std::snprintf(text + length, sizeof(text) - length, c ? ",%g" : "%g", values[c]);
			}
			xg::Log(xg::MessageType::Info, "[RenderFeature] %s (%u bytes): %s", label, size, text);
		}
	}

	GameKernelModule::GameKernelModule(const char* id, int moduleID, ScriptHost* host, const char* group)
		: ScriptModule(id, moduleID, host, group)
	{}
	GameKernelModule::~GameKernelModule()
	{}

	Subsystem* GameKernelModule::CreateSubsystem(SubsystemFactory* factory, ActorRegistry* actorRegistry, const char* typeKey)
	{
		TypeID type = 0;
		Subsystem* subsystem = factory ? factory->Create(typeKey, *actorRegistry, GetModuleId(), &type) : nullptr;
		if (!subsystem)
		{
			xg::Log(xg::MessageType::Error, "GameKernel: subsystem factory could not create %s", typeKey);
			return nullptr;
		}
		_engine->RegisterSubsystemByTypeID(this, type, subsystem);
		_subsystems.push_back(type);
		return subsystem;
	}

	void GameKernelModule::OnFrame(void* user, const FrameEvent* event)
	{
		static_cast<SceneDriver*>(user)->OnFrame(event);
	}

	bool GameKernelModule::Init(ScriptEngine * engine)
	{
		_engine = engine;
		auto sceneGraphFactory = engine->GetSubsystem<SceneGraphFactory>(this);
		auto actorRegistry = engine->GetSubsystem<ActorRegistry>(this);
		auto subsystemFactory = engine->GetSubsystem<SubsystemFactory>(this);
		if (!sceneGraphFactory || !actorRegistry || !subsystemFactory)
		{
			xg::Log(xg::MessageType::Error, "GameKernel: the root has no scene graph factory, actor registry or subsystem factory");
			return false;
		}

		CreateSubsystem(subsystemFactory, actorRegistry, "system.component");
		CreateSubsystem(subsystemFactory, actorRegistry, "data.transform");
		CreateSubsystem(subsystemFactory, actorRegistry, "data.light");
		CreateSubsystem(subsystemFactory, actorRegistry, "render.mesh");
		CreateSubsystem(subsystemFactory, actorRegistry, "render.scene");
		CreateSubsystem(subsystemFactory, actorRegistry, "render.archetype");
		CreateSubsystem(subsystemFactory, actorRegistry, "sim.physics");
		CreateSubsystem(subsystemFactory, actorRegistry, "sim.audio");

		engine->RegisterSubsystem<SceneGraph>(this, sceneGraphFactory->Create("tree", *actorRegistry));
		_subsystems.push_back(SceneGraph::SuperTypeID);

		_sceneDriver = static_cast<SceneDriver*>(CreateSubsystem(subsystemFactory, actorRegistry, "scene.driver"));
		if (_sceneDriver)
		{
			engine->AddFrameCallback(GetModuleId(), &GameKernelModule::OnFrame, _sceneDriver);
			const FrameEvent attach = { FramePhase::RendererChanged, 0.0f, 0u, 0u, engine->GetRenderer() };
			if (attach.ActiveRenderer)
				_sceneDriver->OnFrame(&attach);
			const EngineConfig* config = engine->GetEngineConfig();
			if (config && config->PhysicsModule && *config->PhysicsModule)
				_sceneDriver->SetPhysicsBackend(config->PhysicsModule);
			if (config && config->AudioModule && *config->AudioModule)
				_sceneDriver->SetAudioBackend(config->AudioModule);
			if (config && config->DataPath && *config->DataPath)
				LoadAudioEvents(engine, GetModuleId(), config->DataPath);
			char audioTest[32] = {};
			if (xg::GetEnv("XG_AUDIO_TEST", audioTest, sizeof(audioTest)) && (!std::strcmp(audioTest, "clips") || !std::strcmp(audioTest, "events") || !std::strcmp(audioTest, "all")))
				RunAudioTest(engine, GetModuleId(), audioTest);
		}
		return true;
	}
	void GameKernelModule::Update(float dt)
	{

	}


	void GameKernelModule::Shutdown()
	{
		if (!_engine)
			return;
		_engine->RemoveFrameCallbacks(GetModuleId());
		_sceneDriver = nullptr;
		for (auto it = _subsystems.rbegin(); it != _subsystems.rend(); ++it)
			_engine->UnregisterSubsystemByTypeID(this, *it);
		_subsystems.clear();
	}
	SceneGraph* GameKernelModule::GetSceneGraph()
	{
		return nullptr;
	}
	void GameKernelModule::OnMessage(const ScriptMessage& msg)
	{}
}

//
// ------------------------------------------------------------
// ScriptHostNative factory
// ------------------------------------------------------------
//
extern "C"
XG_MODULE_EXPORT xg::ScriptModule* XG_CreateScriptModule(const char* id, int moduleID, xg::ScriptHost* host, const char* group)
{
	if (host && host->GetEngine())
		xg::SetLogger(host->GetEngine()->GetLogger());
	xg::SetLogModule(id);
	return new xg::GameKernelModule(id, moduleID, host, group);
}