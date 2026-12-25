// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgColor.h"
#include "xgComponentData.h"

namespace xg
{
    XG_ENUM()
    enum class LightType : uint32_t
    {
        // Shines along the actor's +Z from infinitely far away (a sun); position and range are ignored.
        Directional = 0,
        // Shines in every direction from the actor's position, fading out at Range.
        Point = 1,
        // A cone along the actor's +Z from its position, SpotAngle wide (InnerSpotAngle at full strength), fading at Range.
        Spot = 2,
        // Adds Color * Intensity to every surface, whatever its orientation.
        Ambient = 3,
    };

    XG_ENUM(flags)
    enum class LightFlags : uint32_t
    {
        None = 0,
        // The light is ignored.
        Disabled = 1u << 0,
        // Casts shadows: a directional light the sun shadow (the environment's Sun first, else the first one with the flag),
        // a point or spot light its own.
        CastShadows = 1u << 1,
    };

    // How a point light's shadow maps look at the scene.
    XG_ENUM()
    enum class ShadowProjection : uint32_t
    {
        // Six flat views along the world axes: exact, whatever stands around the light.
        CubeMap = 0,
        // Two curved views, up and down: fewer objects to draw, but only vertices are bent, so large triangles (floors and
        // walls of a few) cast wrong shadows or none.
        DualParaboloid = 1,
    };

    // A light placed by its actor's transform. Color is linear; angles are full cone angles in degrees. A zero Range or
    // SpotAngle uses the engine default (10 units, 45). Lives in the "xg.Light" pool, so lights can be added from any
    // module (CoreCLR, NativeAOT, native).
    XG_SERIALIZABLE(managed, key = "xg.Light")
    struct LightData
    {
        LightType Type;
        LightFlags Flags;
        float Intensity;
        XG_FIELD(notch = "m")
        float Range;
        ::xg::Color Color;
        XG_FIELD(min = 1, max = 179, notch = "°")
        float SpotAngle;
        XG_FIELD(min = 0, max = 179, notch = "°")
        float InnerSpotAngle;
        // Point lights that cast shadows only.
        XG_FIELD(attr = "ShowIf(nameof(Type), LightType.Point)", tooltip = "Cube Map is right for every scene. Dual Paraboloid draws fewer shadow maps, but needs finely split meshes: large floors and walls get wrong shadows.")
        xg::ShadowProjection ShadowProjection;
        XG_FIELD(hide)
        uint32_t Reserved;
    };
    static_assert(sizeof(LightData) == 48, "LightData is mirrored in managed code");

    inline constexpr const char* LightDataKey = "xg.Light";

    // Hands every enabled element of the "xg.Light" pool to the renderer once a frame (SetSceneLights), placed with the
    // actor's world transform (the origin looking down +Z without one). Views that draw the scene are lit by them; while
    // the pool is empty, surfaces keep the fixed editor light. Main thread only.
    class LightSystem : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(LightSystem)
    public:
        virtual ~LightSystem() = default;

        virtual DataTypeID GetDataType() const = 0;
        // Lights handed to the renderer last frame (ambient lights included).
        virtual int32_t GetLightCount() const = 0;
    };
}
