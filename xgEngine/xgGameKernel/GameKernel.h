#pragma once
#include "xgScriptModule.h"
#include "xgSceneNode.h"
#include "xgRenderPass.h"
#include "xgResources.h"
#include "xgFrameEvents.h"
#include <vector>

namespace xg
{
	class ActorRegistry;
	class SceneDriver;
	class SubsystemFactory;

	class GameKernelModule : public ScriptModule
	{
	public:
		GameKernelModule(const char* id, int moduleID, ScriptHost* host, const char* group);
		~GameKernelModule() override;
		bool Init(ScriptEngine* engine) override;
		void Update(float dt) override;
		void Shutdown() override;

		bool IsValid() const override { return _isValid; }

		SceneGraph* GetSceneGraph() override;
		void OnMessage(const ScriptMessage& msg) override;
	private:
		Subsystem* CreateSubsystem(SubsystemFactory* factory, ActorRegistry* actorRegistry, const char* typeKey);
		static void OnFrame(void* user, const FrameEvent* event);

		// Interface ids of the subsystems this module registered, in registration order (torn down in reverse)
		std::vector<TypeID> _subsystems;
		SceneDriver* _sceneDriver = nullptr;


		ScriptEngine* _engine = nullptr;
		
		ScriptModule* _gameModule = nullptr;
		
		bool _isValid = true;
	};
}

