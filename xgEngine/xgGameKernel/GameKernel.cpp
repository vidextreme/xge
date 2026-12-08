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
#include <cstddef>
#include <cstdio>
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

			struct Settings
			{
				float Amount = 1.0f;
			};
			static constexpr render::Setting SettingFields[] = {
				{ "Amount", render::SettingType::Float, offsetof(Settings, Amount), 0.0f, 1.0f },
			};

			explicit Grayscale(void* shared) : _shared(static_cast<const GameKernelModule::GrayscaleShared*>(shared)) {}

			bool Setup(render::FeatureBuilder& f) override
			{
				if (_shared->Fail)
					return false;
				if (_shared->Shader == 0)
					return true;
				const Settings settings = f.GetSettings<Settings>();
				if (settings.Amount <= 0.0f)
					return true;
				const render::Texture color = f.Get(Target);
				render::Texture gray = f.CreateTexture("Grayscale");
				render::PassBuilder pass = f.AddPass("Grayscale");
				pass.Read(color);
				gray = pass.WriteColor(gray, render::LoadOp::DontCare);
				_amount = settings.Amount;
				pass.SetExecute<&Grayscale::Execute>((static_cast<uint64_t>(color.Value.Index) << 32) | color.Value.Version);
				return f.Set(Target, f.Copy("CopyBack", gray, color));
			}

			bool Execute(render::PassCommands& commands, uint64_t data)
			{
				const render::Texture input = { { static_cast<uint32_t>(data >> 32), static_cast<uint32_t>(data) } };
				const GrayscaleConstants constants = { { commands.TextureIndex(input), 0, 0, 0 }, { _amount, 0.0f, 0.0f, 0.0f } };
				return commands.BindShader(_shared->Shader) && commands.PushConstants(constants) && commands.DrawFullscreen();
			}

		private:
			const GameKernelModule::GrayscaleShared* _shared;
			float _amount = 1.0f;
		};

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
			_grayscaleHalf = std::strstr(featureTest, "half") != nullptr;
		}
		else if (std::strncmp(featureTest, "sample", 6) == 0 && !std::strstr(featureTest, "managed"))
		{
			_sampleTestFrame = 0;
			_sampleTestOff = std::strstr(featureTest, "off") != nullptr;
		}

		return true;
	}
	void GameKernelModule::Update(float dt)
	{
		if (_lightTestFrame >= 0)
			LightTest();
		if (_featureTestFrame >= 0)
			RenderFeatureTest();
		if (_sampleTestFrame >= 0)
			SampleFeatureTest();
	}

	// XG_RENDER_FEATURE_TEST=sample[,off] (sample,managed is the C# twin in ScriptEntry.cs), with samples/SampleGame open:
	// once the project's scripts registered sample.ColorAdjust and sample.Vignette (C# types), adds an instance of each
	// (Scene and Game views, made by the managed types) on top of the sample's own, with settings, and logs them; 60 frames
	// later sets the vignette intensity out of range (clamped) and tries a write past its settings block, and 60 after that
	// logs both states. off sets both to their identity values instead, so they add no passes. Logs [RenderFeature].
	void GameKernelModule::SampleFeatureTest()
	{
		const int32_t frame = _sampleTestFrame++;
		RenderSceneSystem* scene = _engine ? _engine->GetSubsystem<RenderSceneSystem>() : nullptr;
		if (!scene)
		{
			_sampleTestFrame = -1;
			return;
		}
		if (_sampleTestStart < 0)
		{
			const uint64_t adjustType = scene->FindRenderFeatureType("sample.ColorAdjust");
			const uint64_t vignetteType = scene->FindRenderFeatureType("sample.Vignette");
			if (adjustType == 0 || vignetteType == 0)
			{
				if (frame > 1800)
				{
					xg::Log(xg::MessageType::Error, "[RenderFeature] the SampleGame feature types never registered (open samples/SampleGame)");
					_sampleTestFrame = -1;
				}
				return;
			}
			_sampleTestStart = frame;
			struct { float Exposure, Contrast, Saturation; float Filter[4]; } adjust = { 0.5f, 0.25f, -0.5f, { 1.0f, 0.9f, 0.8f, 1.0f } };
			render::Options options;
			options.Views = render::Scene | render::Game;
			options.Settings = &adjust;
			options.SettingsSize = sizeof(adjust);
			_sampleAdjust = render::AddFeature(scene, GetModuleId(), adjustType, options);
			options.Settings = nullptr;
			options.SettingsSize = 0;
			_sampleVignette = render::AddFeature(scene, GetModuleId(), vignetteType, options);
			render::SetSetting(scene, _sampleVignette, "Intensity", 0.6f);
			const float color[3] = { 0.1f, 0.0f, 0.2f };
			render::SetSetting(scene, _sampleVignette, "Color", color, 3);
			LogSettings(scene, _sampleAdjust, "native sample.ColorAdjust");
			LogSettings(scene, _sampleVignette, "native sample.Vignette");
		}
		else if (frame == _sampleTestStart + 60)
		{
			if (_sampleTestOff)
			{
				const float white[4] = { 1.0f, 1.0f, 1.0f, 1.0f };
				render::SetSetting(scene, _sampleAdjust, "Exposure", 0.0f);
				render::SetSetting(scene, _sampleAdjust, "Contrast", 0.0f);
				render::SetSetting(scene, _sampleAdjust, "Saturation", 0.0f);
				render::SetSetting(scene, _sampleAdjust, "ColorFilter", white, 4);
				render::SetSetting(scene, _sampleVignette, "Intensity", 0.0f);
			}
			else
			{
				render::SetSetting(scene, _sampleVignette, "Intensity", 5.0f);
				const bool rejected = !scene->SetRenderFeatureSettings(_sampleVignette, 30, "abcd", 4);
				xg::Log(rejected ? xg::MessageType::Info : xg::MessageType::Error, "[RenderFeature] a write past the settings block was %s",
					rejected ? "rejected" : "accepted");
			}
			LogSettings(scene, _sampleAdjust, "native sample.ColorAdjust");
			LogSettings(scene, _sampleVignette, "native sample.Vignette");
		}
		else if (frame == _sampleTestStart + 120)
		{
			static const char* const names[] = { "disabled", "enabled", "failed" };
			const int32_t adjust = render::State(scene, _sampleAdjust);
			const int32_t vignette = render::State(scene, _sampleVignette);
			xg::Log(xg::MessageType::Info, "[RenderFeature] native sample features: sample.ColorAdjust %s, sample.Vignette %s", adjust >= 0 && adjust <= 2 ? names[adjust] : "unknown",
				vignette >= 0 && vignette <= 2 ? names[vignette] : "unknown");
			_sampleTestFrame = -1;
		}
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
				{ "kernel.Grayscale", "Grayscale (native)", render::Gap::AfterOpaque, 0, render::Scene | render::Game, "Image" }, &_grayscale);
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
			if (_grayscaleHalf && _grayscaleFeature)
			{
				render::SetSetting(scene, _grayscaleFeature, "Amount", 0.5f);
				LogSettings(scene, _grayscaleFeature, "native grayscale");
			}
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
	xg::SetLogModule(id);
	return new xg::GameKernelModule(id, moduleID, host, group);
}