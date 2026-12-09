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
		void LightTest();
		void PhysicsTest(float dt);
		void RenderFeatureTest();
		void SampleFeatureTest();

		ScriptEngine* _engine = nullptr;
		int32_t _lightTestFrame = -1;
		ActorID _lightTestActor = 0;
		int32_t _lightTestBefore = 0;
		int32_t _physicsTestFrame = -1;
		int32_t _physicsTestPhase = 0;
		float _physicsTestTime = 0.0f;
		bool _physicsTestWasPaused = false;
		int64_t _physicsTestCalls = 0;
		ActorID _physicsTestGround = 0;
		ActorID _physicsTestSpheres[10] = {};
		ScriptModule* _gameModule = nullptr;
		int32_t _featureTestFrame = -1;
		GrayscaleShared _grayscale;
		ResourceHandle _grayscaleShader = {};
		uint64_t _grayscaleType = 0;
		uint64_t _grayscaleFeature = 0;
		bool _grayscaleInstance = false;
		bool _grayscaleHalf = false;
		int32_t _sampleTestFrame = -1;
		int32_t _sampleTestStart = -1;
		bool _sampleTestOff = false;
		uint64_t _sampleAdjust = 0;
		uint64_t _sampleVignette = 0;
		int32_t _featureStateFrame = 0;
		bool _isValid = true;
	};
}

