#pragma once
#include "xgScriptModule.h"
#include "xgSceneNode.h"

namespace xg
{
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
		void LightTest();

		ScriptEngine* _engine = nullptr;
		int32_t _lightTestFrame = -1;
		ActorID _lightTestActor = 0;
		int32_t _lightTestBefore = 0;
		ScriptModule* _gameModule = nullptr;
		bool _isValid = true;
	};
}

