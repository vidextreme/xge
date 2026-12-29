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
        // Casts shadows: the first directional light with it the sun's (LightData's Shadow fields), a point or spot light its own.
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

    // How the shadows of lights with a size (SourceAngle, SourceRadius) are smoothed. Lights without one, and every light when Off, use
    // 3x3 weighted comparisons. Each name has its method and the taps that look for casters and smooth.
    XG_ENUM()
    enum class SoftShadows : uint32_t
    {
        // Low: Off, medium: OPCF8, high: OPCF16.
        ByQualityTier = 0,
        Off = 1,
        PCSS8 = 2,
        PCSS16 = 3,
        OPCF8 = 4,
        OPCF16 = 5,
    };

    // How the edges in a view's finished picture are smoothed.
    XG_ENUM()
    enum class AntiAliasing : uint32_t
    {
        // Low: FXAA, medium: SMAA, high: TAA.
        ByQualityTier = 0,
        Off = 1,
        // Fast Approximate Anti-Aliasing: one pass that blurs along the edges it finds.
        FXAA = 2,
        // Subpixel Morphological Anti-Aliasing (1x, highest preset): three passes that work out the shape of every edge.
        SMAA = 3,
        // Temporal Anti-Aliasing: the scene is drawn at another part of a pixel every frame and mixed into the frames before.
        // For the game's own view; others, which aren't drawn every frame or show no motion, get SMAA.
        TAA = 4,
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
        XG_FIELD(attr = "ShowIf(nameof(Type), LightType.Point), AddedLater", tooltip = "How the light's shadow maps look at the scene; Cube Map is right for every scene")
        xg::ShadowProjection ShadowProjection;
        // How large the light looks from the scene, for soft shadows (0: every edge is equally sharp).
        XG_FIELD(min = 0, max = 20, notch = "°", attr = "ShowIf(nameof(Type), LightType.Directional), AddedLater", tooltip = "How large the sun looks. Larger gives softer shadows; the real sun is 0.53. Quality: Project Settings > Rendering > Soft Shadows")
        float SourceAngle;
        XG_FIELD(min = 0, max = 100, notch = "m", attr = "ShowIf(nameof(Type), LightType.Point, LightType.Spot), AddedLater", tooltip = "Size of the lamp. Larger gives softer shadows away from what casts them. Quality: Project Settings > Rendering > Soft Shadows")
        float SourceRadius;
        // The sun's shadow around the camera, with Cast Shadows. Zeros (except the splits) use the engine defaults: 50 units, 1, 4 cascades,
        // 0.0005 and 0.02. The cascades share a texture as wide as the project's Shadow Resolution; ShadowCascadeSplits are the ends of all
        // but the last as rising shares of ShadowDistance (first one 0: the balanced ones).
        XG_FIELD(min = 0, max = 1000, notch = "m", attr = "ShowIf(nameof(Type), LightType.Directional), AddedLater(KeepsDefault = true)", tooltip = "How far from the camera the sun's shadows reach. Less is sharper")
        float ShadowDistance;
        XG_FIELD(min = 0, max = 1, attr = "ShowIf(nameof(Type), LightType.Directional), AddedLater(KeepsDefault = true)", tooltip = "How dark the sun's shadows are")
        float ShadowStrength;
        XG_FIELD(attr = "ShadowCascades, ShowIf(nameof(Type), LightType.Directional), AddedLater(KeepsDefault = true)", tooltip = "Shadow maps of the sun around the camera. More are sharper up close.")
        uint32_t ShadowCascades;
        XG_FIELD(type = Vector3, attr = "ShadowCascadeSplits, ShowIf(nameof(Type), LightType.Directional), AddedLater(KeepsDefault = true)")
        float ShadowCascadeSplits[4];
        XG_FIELD(attr = "ShowIf(nameof(Type), LightType.Directional), AddedLater(KeepsDefault = true)", tooltip = "Raises the sun's shadows off the surfaces that cast them. More removes stripes, too much detaches shadows")
        float ShadowBias;
        XG_FIELD(attr = "ShowIf(nameof(Type), LightType.Directional), AddedLater(KeepsDefault = true)", tooltip = "Like Shadow Bias, along the surface's normal")
        float ShadowNormalBias;
        XG_FIELD(hide)
        uint32_t Reserved[2];
    };
    static_assert(sizeof(LightData) == 96, "LightData is mirrored in managed code");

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
