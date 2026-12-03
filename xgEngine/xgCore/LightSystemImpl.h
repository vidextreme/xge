// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <vector>
#include "xgLights.h"
#include "xgRenderer.h"

namespace xg
{
    class TransformSystem;

    class LightSystemImpl : public LightSystem
    {
        XG_DECLARE_SUBSYSTEM(LightSystemImpl, LightSystem)
    public:
        LightSystemImpl(ComponentDataRegistry* registry, TransformSystem* transforms, uint32_t ownerModuleId);
        ~LightSystemImpl() override;

        void Shutdown() override;
        // Stops reading the pool (the engine calls it before subsystems shut down in any order).
        void Detach();

        DataTypeID GetDataType() const override { return _type; }
        int32_t GetLightCount() const override { return static_cast<int32_t>(_lights.size()); }

        // Builds the frame's lights from the pool once the transforms update and hands them to the renderer.
        void Update(Renderer* renderer);
        // The index in this frame's lights of the shadow-casting sun: sun's directional light when it casts shadows,
        // else the first directional light with LightFlags::CastShadows; -1 without one.
        int32_t FindShadowLight(ActorID sun) const;

    private:
        ComponentDataRegistry* _registry = nullptr;
        TransformSystem* _transforms = nullptr;
        DataTypeID _type = 0;
        std::vector<SceneLight> _lights;
        std::vector<ActorID> _owners;
        std::vector<bool> _castsShadows;
        bool _submitted = false;
    };
}
