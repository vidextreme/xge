// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "LightSystemImpl.h"
#include "xgTransforms.h"
#include <cmath>

namespace xg
{
    namespace
    {
        constexpr uint64_t LightLayoutHash = 0x6c74'0003'0060ull;
        constexpr float DefaultRange = 10.0f;
        constexpr float DefaultSpotAngle = 45.0f;
        constexpr float DegreesToRadians = 3.14159265358979f / 180.0f;
    }

    LightSystemImpl::LightSystemImpl(ComponentDataRegistry* registry, TransformSystem* transforms, uint32_t ownerModuleId)
        : _registry(registry)
        , _transforms(transforms)
    {
        const DataTypeDesc desc = { LightDataKey, sizeof(LightData), alignof(LightData), LightLayoutHash, DataTypeFlags::None };
        _type = _registry->RegisterType(ownerModuleId, &desc);
    }

    LightSystemImpl::~LightSystemImpl() = default;

    void LightSystemImpl::Shutdown()
    {
        Detach();
    }

    void LightSystemImpl::Detach()
    {
        _registry = nullptr;
        _transforms = nullptr;
        _lights.clear();
    }

    void LightSystemImpl::Update(Renderer* renderer)
    {
        _lights.clear();
        _sun = -1;
        if (_registry && _type != 0)
        {
            const ActorID* owners = nullptr;
            uint32_t count = 0;
            const auto* elements = static_cast<const LightData*>(_registry->GetDenseActive(_type, &owners, &count));
            for (uint32_t i = 0; i < count && elements; ++i)
            {
                const LightData& data = elements[i];
                if ((static_cast<uint32_t>(data.Flags) & static_cast<uint32_t>(LightFlags::Disabled)) != 0
                    || static_cast<uint32_t>(data.Type) > static_cast<uint32_t>(LightType::Ambient))
                    continue;
                float world[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
                if (_transforms && _transforms->Has(owners[i]))
                    _transforms->GetWorldMatrix(owners[i], world);

                SceneLight light = {};
                light.Type = data.Type;
                light.Range = data.Range > 0.0f ? data.Range : DefaultRange;
                light.Color[0] = data.Color.r * data.Intensity;
                light.Color[1] = data.Color.g * data.Intensity;
                light.Color[2] = data.Color.b * data.Intensity;
                light.Color[3] = 1.0f;
                light.Position[0] = world[12];
                light.Position[1] = world[13];
                light.Position[2] = world[14];
                light.Position[3] = data.Type == LightType::Directional ? std::tan(std::fmin(std::fmax(data.SourceAngle, 0.0f), 90.0f) * 0.5f * DegreesToRadians)
                    : std::fmax(data.SourceRadius, 0.0f);
                const float length = std::sqrt(world[8] * world[8] + world[9] * world[9] + world[10] * world[10]);
                const float scale = length > 1e-6f ? 1.0f / length : 0.0f;
                light.Direction[0] = world[8] * scale;
                light.Direction[1] = world[9] * scale;
                light.Direction[2] = length > 1e-6f ? world[10] * scale : 1.0f;
                const float outer = std::fmin(std::fmax(data.SpotAngle > 0.0f ? data.SpotAngle : DefaultSpotAngle, 1.0f), 179.0f);
                const float inner = std::fmin(std::fmax(data.InnerSpotAngle, 0.0f), outer);
                light.SpotCosOuter = std::cos(outer * 0.5f * DegreesToRadians);
                light.SpotCosInner = std::cos(inner * 0.5f * DegreesToRadians);
                const bool casts = (static_cast<uint32_t>(data.Flags) & static_cast<uint32_t>(LightFlags::CastShadows)) != 0;
                light.Direction[3] = casts && (data.Type == LightType::Point || data.Type == LightType::Spot) ? 1.0f : 0.0f;
                if (casts && data.Type == LightType::Point && data.ShadowProjection == ShadowProjection::DualParaboloid)
                    light.Direction[3] = 2.0f;
                _lights.push_back(light);
                if (casts && data.Type == LightType::Directional && _sun < 0)
                {
                    _sun = static_cast<int32_t>(_lights.size()) - 1;
                    _sunData = data;
                }
            }
        }
        if (!renderer || (_lights.empty() && !_submitted))
            return;
        renderer->SetSceneLights(_lights.data(), static_cast<uint32_t>(_lights.size()));
        _submitted = !_lights.empty();
    }

    int32_t LightSystemImpl::GetSun(LightData* data) const
    {
        if (_sun >= 0 && data)
            *data = _sunData;
        return _sun;
    }
}
