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

        // The frame's lights once the transforms are up to date, in three parts: Prepare finds the pool on the main thread and
        // returns the number of components, Collect builds the lights on any thread, Send hands them to the renderer.
        uint32_t Prepare();
        void Collect() { Collect(false); }
        void Send(Renderer* renderer);
        // The index in this frame's lights of the sun, the first directional light with LightFlags::CastShadows, and its data;
        // -1 without one.
        int32_t GetSun(LightData* data) const;

    private:
        void Collect(bool mainThread);

        ComponentDataRegistry* _registry = nullptr;
        TransformSystem* _transforms = nullptr;
        DataTypeID _type = 0;
        std::vector<SceneLight> _lights;
        const LightData* _elements = nullptr;
        const ActorID* _owners = nullptr;
        uint32_t _count = 0;
        // Collect met a transform that only the main thread may update; Send collects again.
        bool _outdated = false;
        int32_t _sun = -1;
        LightData _sunData = {};
        bool _submitted = false;
    };
}
