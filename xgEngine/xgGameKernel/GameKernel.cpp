#include "pch.h"
#include "GameKernel.h"
#include "xgScriptHost.h"
#include "xgScriptEngine.h"
#include "xgSceneGraph.h"
#include "xgSceneGraphFactory.h"
#include "xgActorRegistry.h"
#include "xgHierarchyNode.h"
#include "xgActorSystem.h"
#include "xgComponentData.h"
#include "xgEnv.h"
#include "xgLights.h"
#include "xgLog.h"

namespace xg
{
	GameKernelModule::GameKernelModule(const char* id, int moduleID, ScriptHost* host, const char* group)
		: ScriptModule(id, moduleID, host, group)
	{}
	GameKernelModule::~GameKernelModule()
	{}
	bool GameKernelModule::Init(ScriptEngine * engine)
	{
		auto sceneGraphFactory = engine->GetSubsystem<SceneGraphFactory>(this);
		auto actorRegistry = engine->GetSubsystem<ActorRegistry>(this);
		auto sceneGraph = sceneGraphFactory->Create("tree", *actorRegistry);
		engine->RegisterSubsystem<SceneGraph>(nullptr, sceneGraph);
		_engine = engine;
		if (EnvEquals("XG_LIGHT_TEST", "1"))
			_lightTestFrame = 0;

		return true;
	}
	void GameKernelModule::Update(float dt)
	{
		if (_lightTestFrame >= 0)
			LightTest();
	}

	// XG_LIGHT_TEST=1: adds a point light to the "xg.Light" pool from native code at frame 30, checks at 33 that the
	// light system handed it to the renderer, then removes it; logs [LightTest] lines.
	void GameKernelModule::LightTest()
	{
		const int32_t frame = _lightTestFrame++;
		ComponentDataRegistry* registry = _engine ? _engine->GetSubsystem<ComponentDataRegistry>() : nullptr;
		LightSystem* lights = _engine ? _engine->GetSubsystem<LightSystem>() : nullptr;
		ActorRegistry* actors = _engine ? _engine->GetSubsystem<ActorRegistry>(this) : nullptr;
		if (!registry || !lights || !actors)
		{
			xg::Log(xg::MessageType::Error, "[LightTest] the component data registry, light system or actor registry is missing");
			_lightTestFrame = -1;
			return;
		}
		const DataTypeID type = registry->FindType(LightDataKey);
		if (frame == 30)
		{
			_lightTestBefore = lights->GetLightCount();
			_lightTestActor = actors->GenerateID();
			auto* light = static_cast<LightData*>(registry->Add(type, _lightTestActor));
			if (!light)
			{
				xg::Log(xg::MessageType::Error, "[LightTest] could not add a light to the pool");
				_lightTestFrame = -1;
				return;
			}
			*light = {};
			light->Type = LightType::Point;
			light->Intensity = 0.5f;
			light->Range = 2.0f;
			light->Color = Color(1.0f, 1.0f, 1.0f, 1.0f);
			xg::Log(xg::MessageType::Info, "[LightTest] added a native point light (%d lights before)", _lightTestBefore);
		}
		else if (frame == 33)
		{
			const int32_t count = lights->GetLightCount();
			const bool shown = count == _lightTestBefore + 1;
			xg::Log(shown ? xg::MessageType::Info : xg::MessageType::Error, "[LightTest] %s: %d lights handed to the renderer (%d before)",
				shown ? "the native light shows up" : "the native light is missing", count, _lightTestBefore);
			registry->Remove(type, _lightTestActor);
		}
		else if (frame == 36)
		{
			xg::Log(xg::MessageType::Info, "[LightTest] removed: %d lights", lights->GetLightCount());
			_lightTestFrame = -1;
		}
	}
	void GameKernelModule::Shutdown()
	{}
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
	return new xg::GameKernelModule(id, moduleID, host, group);
}