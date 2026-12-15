#pragma once
#include "xgScriptModule.h"
#include "xgSceneNode.h"
#include "xgRenderPass.h"
#include "xgResources.h"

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

		// XG_RENDER_FEATURE_TEST=native|cross: what every instance of the "kernel.Grayscale" feature type shares (the type's
		// context): the pass shader (engine/assets/shaders/pass.grayscale.hlsl) and whether setup fails on purpose.
		struct GrayscaleShared
		{
			uint64_t Shader = 0;
			bool Fail = false;
		};
	private:


		ScriptEngine* _engine = nullptr;
		
		ScriptModule* _gameModule = nullptr;
		
		bool _isValid = true;
	};
}

