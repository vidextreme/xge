// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "NoCodeFeatures.h"
#include <cstddef>
#include <cstdio>
#include "MaterialResources.h"
#include "xgLog.h"
#include "xgRenderPass.hpp"
#include "xgRenderer.h"

namespace xg
{
    namespace
    {
        constexpr uint64_t UnusedFrames = 300;

        bool IsNoAsset(const ResourceGUID& guid)
        {
            return guid.Hi == 0 && guid.Lo == 0;
        }

        bool SameGuid(const ResourceGUID& a, const ResourceGUID& b)
        {
            return a.Hi == b.Hi && a.Lo == b.Lo;
        }

        class FullscreenPass final : public render::Feature
        {
        public:
            enum : uint32_t { Target };
            static constexpr render::Slot Slots[] = {
                { "Target", render::SlotAccess::ReadWrite, render::FormatClass::Color, "xg.View.Color" },
            };

            struct Settings
            {
                ResourceGUID Shader = {};
                float Params[4][4] = {};
            };

            static constexpr render::Setting SettingFields[] = {
                { "Shader", render::SettingType::Asset, offsetof(Settings, Shader), 0.0f, 0.0f, nullptr, XG_RenderAssetPassShader },
                { "Param0", render::SettingType::Float4, offsetof(Settings, Params) + 0 * 16, 0.0f, 0.0f, "XGParams[0]", XG_RenderSettingInMood },
                { "Param1", render::SettingType::Float4, offsetof(Settings, Params) + 1 * 16, 0.0f, 0.0f, "XGParams[1]", XG_RenderSettingInMood },
                { "Param2", render::SettingType::Float4, offsetof(Settings, Params) + 2 * 16, 0.0f, 0.0f, "XGParams[2]", XG_RenderSettingInMood },
                { "Param3", render::SettingType::Float4, offsetof(Settings, Params) + 3 * 16, 0.0f, 0.0f, "XGParams[3]", XG_RenderSettingInMood },
            };

            explicit FullscreenPass(void* owner) : _owner(static_cast<NoCodeFeatures*>(owner)) {}

            bool Setup(render::FeatureBuilder& f) override
            {
                const Settings settings = f.GetSettings<Settings>();
                const uint64_t shader = _owner->ShaderId(settings.Shader);
                if (shader == 0)
                    return true;
                const XG_RenderViewInfo view = f.View();
                if (view.Frame != _frame)
                {
                    _frame = view.Frame;
                    _passes.clear();
                }
                const render::Texture color = f.Get(Target);
                render::Texture result = f.CreateTexture("Fullscreen Pass");
                render::PassBuilder pass = f.AddPass("Pass");
                if (!pass.Read(color))
                    return false;
                result = pass.WriteColor(result, render::LoadOp::DontCare);
                PassData data;
                data.Shader = shader;
                data.Input = color;
                std::memcpy(data.Params, settings.Params, sizeof(data.Params));
                _passes.push_back(data);
                if (!pass.SetExecute<&FullscreenPass::Execute>(_passes.size() - 1))
                    return false;
                return f.Set(Target, f.Copy("Copy Back", result, color));
            }

            bool Execute(render::PassCommands& cmd, uint64_t index)
            {
                if (index >= _passes.size())
                    return false;
                const PassData& data = _passes[index];
                Constants constants = {};
                constants.Inputs[0] = cmd.TextureIndex(data.Input);
                constants.Inputs[1] = UINT32_MAX;
                constants.Inputs[2] = UINT32_MAX;
                constants.Inputs[3] = UINT32_MAX;
                std::memcpy(constants.Params, data.Params, sizeof(data.Params));
                return cmd.BindShader(data.Shader) && cmd.PushConstants(constants) && cmd.DrawFullscreen();
            }

        private:
            struct PassData
            {
                uint64_t Shader = 0;
                render::Texture Input;
                float Params[4][4] = {};
            };

            struct Constants
            {
                uint32_t Inputs[4];
                float Params[7][4];
            };

            NoCodeFeatures* _owner;
            std::vector<PassData> _passes;
            uint64_t _frame = UINT64_MAX;
        };

        class DrawObjects final : public render::Feature
        {
        public:
            enum : uint32_t { Color, Depth };
            static constexpr render::Slot Slots[] = {
                { "Color", render::SlotAccess::ReadWrite, render::FormatClass::HDR, "xg.View.Color" },
                { "Depth", render::SlotAccess::ReadWrite, render::FormatClass::Depth, "xg.View.Depth" },
            };

            struct Settings
            {
                ResourceGUID Material = {};
                int32_t Tags = static_cast<int32_t>(ShaderPassTags::Forward);
                int32_t Reserved = 0;
            };

            static constexpr render::Setting SettingFields[] = {
                { "Material", render::SettingType::Asset, offsetof(Settings, Material), 0.0f, 0.0f, "Override Material", XG_RenderAssetMaterial },
                { "Tags", render::SettingType::Int, offsetof(Settings, Tags), 0.0f, 63.0f, "Pass Tags" },
            };

            explicit DrawObjects(void* owner) : _owner(static_cast<NoCodeFeatures*>(owner)) {}

            bool Setup(render::FeatureBuilder& f) override
            {
                const Settings settings = f.GetSettings<Settings>();
                uint64_t material = 0;
                if (!IsNoAsset(settings.Material))
                {
                    material = _owner->MaterialId(settings.Material);
                    if (material == 0)
                        return true;
                }
                if (settings.Tags == 0)
                    return true;
                render::Texture depth = f.Get(Depth);
                const render::Texture color = f.DrawObjects("Draw", f.Get(Color), depth, static_cast<uint32_t>(settings.Tags), material);
                return color.IsValid() && f.Set(Color, color) && f.Set(Depth, depth);
            }

        private:
            NoCodeFeatures* _owner;
        };
    }

    NoCodeFeatures::~NoCodeFeatures()
    {
        ReleaseAll();
    }

    void NoCodeFeatures::Register(RenderSceneSystem& scene)
    {
        render::TypeInfo fullscreen = { FullscreenPassTypeId, "Fullscreen Pass", render::Gap::AfterPost };
        fullscreen.Icon = "Image";
        render::RegisterFeatureType<FullscreenPass>(&scene, XG_RenderBuiltinOwner, fullscreen, this);
        render::TypeInfo objects = { DrawObjectsTypeId, "Draw Objects", render::Gap::AfterOpaque };
        objects.AllowedGaps = render::GapBit(render::Gap::AfterOpaque) | render::GapBit(render::Gap::BeforePost);
        objects.Icon = "Mesh";
        render::RegisterFeatureType<DrawObjects>(&scene, XG_RenderBuiltinOwner, objects, this);
    }

    void NoCodeFeatures::SetResources(ResourceSystem* resources, ResourceTypeID shaderType, ResourceTypeID materialType, uint32_t moduleId)
    {
        ReleaseAll();
        _resources = resources;
        _shaderType = shaderType;
        _materialType = materialType;
        _moduleId = moduleId;
    }

    void NoCodeFeatures::Collect()
    {
        ++_frame;
        for (size_t i = 0; i < _uses.size();)
        {
            if (_frame - _uses[i].LastFrame < UnusedFrames)
            {
                ++i;
                continue;
            }
            if (_resources && _uses[i].Handle != 0)
                _resources->Release(_moduleId, _uses[i].Handle);
            _uses.erase(_uses.begin() + static_cast<std::ptrdiff_t>(i));
        }
    }

    NoCodeFeatures::Use* NoCodeFeatures::Acquire(ResourceTypeID type, const ResourceGUID& guid)
    {
        if (!_resources || type == 0 || IsNoAsset(guid))
            return nullptr;
        Use* use = nullptr;
        for (Use& existing : _uses)
            if (existing.Type == type && SameGuid(existing.Guid, guid))
                use = &existing;
        if (!use)
        {
            _uses.push_back({});
            use = &_uses.back();
            use->Guid = guid;
            use->Type = type;
        }
        use->LastFrame = _frame;
        if (use->Handle != 0 && _resources->IsStale(use->Handle))
        {
            _resources->Release(_moduleId, use->Handle);
            use->Handle = 0;
            use->Reported = false;
        }
        if (use->Handle == 0)
        {
            const ResourceID id = { guid, {} };
            use->Handle = _resources->Acquire(_moduleId, type, &id);
        }
        if (use->Handle != 0 && _resources->GetState(use->Handle) == ResourceState::Failed && !use->Reported)
        {
            use->Reported = true;
            xg::Log(xg::MessageType::Warning, "[Render] a no-code render feature names %s %016llx%016llx, which failed to load", type == _shaderType ? "shader" : "material",
                static_cast<unsigned long long>(guid.Hi), static_cast<unsigned long long>(guid.Lo));
        }
        return use;
    }

    uint64_t NoCodeFeatures::ShaderId(const ResourceGUID& shader)
    {
        const Use* use = Acquire(_shaderType, shader);
        if (!use || use->Handle == 0 || _resources->GetState(use->Handle) != ResourceState::Ready)
            return 0;
        const auto* info = static_cast<const ShaderResourceInfo*>(_resources->GetData(use->Handle));
        return info ? info->ShaderId : 0;
    }

    uint64_t NoCodeFeatures::MaterialId(const ResourceGUID& material)
    {
        const Use* use = Acquire(_materialType, material);
        if (!use || use->Handle == 0 || _resources->GetState(use->Handle) != ResourceState::Ready)
            return 0;
        return ResolveMaterial(use->Handle);
    }

    void NoCodeFeatures::ReleaseAll()
    {
        if (_resources)
            for (const Use& use : _uses)
                if (use.Handle != 0)
                    _resources->Release(_moduleId, use.Handle);
        _uses.clear();
    }
}
