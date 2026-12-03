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
#include "xgRenderer.h"
#include "xgRenderPass.hpp"
#include "xgRenderScene.h"
#include "xgResources.h"
#include <cstring>

namespace xg
{
	namespace
	{
		constexpr const char* GrayscaleShaderGuid = "018d9343486d413999b851bfc7d3eff0";

		struct GrayscaleConstants
		{
			uint32_t Inputs[4];
			float Params[4];
		};

		// The "kernel.Grayscale" feature type: mixes the view colour to its luminance (gray transient, then Copy back).
		class Grayscale final : public render::Feature
		{
		public:
			enum : uint32_t { Target };
			static constexpr render::Slot Slots[] = {
				{ "Target", render::SlotAccess::ReadWrite, render::FormatClass::Color, "xg.View.Color" },
			};

			explicit Grayscale(void* shared) : _shared(static_cast<const GameKernelModule::GrayscaleShared*>(shared)) {}

			bool Setup(render::FeatureBuilder& f) override
			{
				if (_shared->Fail)
					return false;
				if (_shared->Shader == 0)
					return true;
				const render::Texture color = f.Get(Target);
				render::Texture gray = f.CreateTexture("Grayscale");
				render::PassBuilder pass = f.AddPass("Grayscale");
				pass.Read(color);
				gray = pass.WriteColor(gray, render::LoadOp::DontCare);
				pass.SetExecute<&Grayscale::Execute>((static_cast<uint64_t>(color.Value.Index) << 32) | color.Value.Version);
				return f.Set(Target, f.Copy("CopyBack", gray, color));
			}

			bool Execute(render::PassCommands& commands, uint64_t data)
			{
				const render::Texture input = { { static_cast<uint32_t>(data >> 32), static_cast<uint32_t>(data) } };
				const GrayscaleConstants constants = { { commands.TextureIndex(input), 0, 0, 0 }, { 1.0f, 0.0f, 0.0f, 0.0f } };
				return commands.BindShader(_shared->Shader) && commands.PushConstants(constants) && commands.DrawFullscreen();
			}

		private:
			const GameKernelModule::GrayscaleShared* _shared;
		};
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
		engine->RegisterSubsystem<SceneGraph>(nullptr, sceneGraph);
		_engine = engine;
		if (EnvEquals("XG_LIGHT_TEST", "1"))
			_lightTestFrame = 0;
		char featureTest[32] = {};
		if (GetEnv("XG_RENDER_FEATURE_TEST", featureTest, sizeof(featureTest)) && (std::strncmp(featureTest, "native", 6) == 0 || std::strncmp(featureTest, "cross", 5) == 0))
		{
			_featureTestFrame = 0;
			_grayscaleInstance = featureTest[0] == 'n';
			_grayscale.Fail = std::strstr(featureTest, "throw") != nullptr;
		}

		return true;
	}
	void GameKernelModule::Update(float dt)
	{
		if (_lightTestFrame >= 0)
			LightTest();
		if (_featureTestFrame >= 0)
			RenderFeatureTest();
	}

	// XG_RENDER_FEATURE_TEST=native[,throw] or cross: loads the built-in grayscale pass shader and registers the
	// "kernel.Grayscale" feature type (Scene and Game views). native also adds an instance (made by the type's Create) and
	// logs its state 60 frames later (throw: its setup fails, so it is disabled); cross leaves adding one to the managed
	// editor module (RenderFeatureSmoke). Logs [RenderFeature].
	void GameKernelModule::RenderFeatureTest()
	{
		const int32_t frame = _featureTestFrame++;
		ResourceSystem* resources = _engine ? _engine->GetSubsystem<ResourceSystem>() : nullptr;
		RenderSceneSystem* scene = _engine ? _engine->GetSubsystem<RenderSceneSystem>() : nullptr;
		if (!resources || !scene)
		{
			xg::Log(xg::MessageType::Error, "[RenderFeature] the resource system or render scene is missing");
			_featureTestFrame = -1;
			return;
		}
		if (frame == 10)
		{
			ResourceID id = {};
			const ResourceTypeID type = resources->FindType(ShaderResourceType);
			if (type == 0 || !ParseResourceID(GrayscaleShaderGuid, &id))
			{
				xg::Log(xg::MessageType::Error, "[RenderFeature] no shader resources");
				_featureTestFrame = -1;
				return;
			}
			_grayscaleShader = resources->Acquire(GetModuleId(), type, &id);
		}
		else if (frame > 10 && _grayscaleType == 0)
		{
			const ResourceState state = resources->GetState(_grayscaleShader);
			if (state == ResourceState::Pending)
				return;
			const auto* info = state == ResourceState::Ready ? static_cast<const ShaderResourceInfo*>(resources->GetData(_grayscaleShader)) : nullptr;
			if (!info)
			{
				xg::Log(xg::MessageType::Error, "[RenderFeature] the grayscale pass shader didn't load (engine data built?)");
				_featureTestFrame = -1;
				return;
			}
			_grayscale.Shader = info->ShaderId;
			_grayscaleType = render::RegisterFeatureType<Grayscale>(scene, GetModuleId(),
				{ "kernel.Grayscale", "Grayscale (native)", render::Gap::AfterOpaque, 0, render::Scene | render::Game }, &_grayscale);
			if (_grayscaleType == 0)
			{
				xg::Log(xg::MessageType::Error, "[RenderFeature] the native grayscale type failed to register");
				_featureTestFrame = -1;
				return;
			}
			if (!_grayscaleInstance)
			{
				xg::Log(xg::MessageType::Info, "[RenderFeature] native grayscale type registered (shader %llu)", static_cast<unsigned long long>(info->ShaderId));
				_featureTestFrame = -1;
				return;
			}
			_grayscaleFeature = render::AddFeature(scene, GetModuleId(), _grayscaleType);
			xg::Log(_grayscaleFeature ? xg::MessageType::Info : xg::MessageType::Error, "[RenderFeature] native grayscale %s (shader %llu)",
				_grayscaleFeature ? "added" : "failed to add", static_cast<unsigned long long>(info->ShaderId));
			_featureStateFrame = frame + 60;
		}
		else if (_grayscaleFeature != 0 && frame == _featureStateFrame)
		{
			static const char* const names[] = { "disabled", "enabled", "failed" };
			const int32_t state = render::State(scene, _grayscaleFeature);
			xg::Log(xg::MessageType::Info, "[RenderFeature] native grayscale is %s", state >= 0 && state <= 2 ? names[state] : "unknown");
			_featureTestFrame = -1;
		}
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