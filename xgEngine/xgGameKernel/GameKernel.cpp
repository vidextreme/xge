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
#include "xgPhysics.h"
#include "xgTransforms.h"
#include "xgLog.h"
#include "xgRenderer.h"
#include "xgRenderPass.hpp"
#include "xgRenderScene.h"
#include "xgResources.h"
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdio>
#include <cstring>

namespace xg
{
	namespace
	{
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
	bool GameKernelModule::Init(ScriptEngine * engine)
	{
		auto sceneGraphFactory = engine->GetSubsystem<SceneGraphFactory>(this);
		auto actorRegistry = engine->GetSubsystem<ActorRegistry>(this);
		auto sceneGraph = sceneGraphFactory->Create("tree", *actorRegistry);
		engine->RegisterSubsystem<SceneGraph>(this, sceneGraph);
		_engine = engine;

		return true;
	}
	void GameKernelModule::Update(float dt)
	{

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
	xg::SetLogModule(id);
	return new xg::GameKernelModule(id, moduleID, host, group);
}