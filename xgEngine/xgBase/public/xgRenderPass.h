// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Render features from modules (native, NativeAOT or managed) as a C ABI. xgRenderPass.hpp wraps it for C++.
//
// A module registers feature types: an id, a default gap in the base pipeline, the gaps it may go in, the view kinds it
// runs for, its slots and a setup callback. Instances of a type are what run: each has its own position (gap and order),
// views and slot bindings, and its own user pointer. Instances come from code (AddRenderFeature, "Added by Code") or,
// later, from pipeline assets, which make them through the type's Create callback. Any module can add an instance of any
// registered type.
//
// Setup runs for every view the renderer draws whose kind the instance accepts, at the instance's gap. It reaches the
// view's textures only through its slots: Get(slot) returns the latest version of the entry the slot is bound to
// ("xg.View.Color", "xg.View.Depth" or an entry an earlier feature published), and Set(slot, texture) publishes a new
// version for the features after it (write slots only). Two entries are read by the base pipeline: "xg.View.Exposure" by
// the output transform and "xg.View.AmbientOcclusion" (red: how much ambient light arrives, the view's size) by lighting.
// "xg.View.Velocity" can only be read, after the opaque surfaces: how far each pixel moved since the last frame, in uv
// (now - then). It creates transient textures and adds raster passes (one
// colour write, a //@pass fullscreen shader) and compute passes (storage writes of transient textures, a //@pass compute
// shader, Dispatch). A pass's
// execute callback runs when the graph executes it (never for a culled pass) and records through the command table.
// Both tables are only valid during the call. Every desc starts with Size (fields are only appended); every call
// returns 0 on failure.
//
// An instance whose callback returns non-zero or misuses a table is disabled and logged once, and whatever its setup
// declared is rolled back. The renderer owns nothing of a module: when a module unloads, the engine drops its types (with
// every instance of them) and its instances without calling it.
//
// A type may declare settings: named values (floats, ints, bools, vectors, colours) at offsets in a block of up to
// 256 bytes, with defaults. Each instance has its own copy, which the renderer owns: assets and code change it with
// SetRenderFeatureSettings, and setup reads the current values with GetSettings (copying what its execute needs into the
// pass data). The engine's own types (ids starting with "xg.", owner XG_RenderBuiltinOwner) run on this ABI too: the
// no-code xg.FullscreenPass and xg.DrawObjects, which pipeline assets configure through their settings. The renderer
// registers xg.AmbientOcclusion itself.
//
// Colour textures (the view colour and RGBA8 transients) hold sRGB-encoded colour and are written through an sRGB
// target: pass shaders (pass.common.hlsli) read with XGSampleInput, which decodes, and return linear colour.
#pragma once
#include <cstdint>

extern "C" {

    // Where a feature's passes go in the base pipeline: before the scene is lit, after the opaque scene, before and after the
    // post stack (which is empty until phase 5b, so the three run back to back, before the editor grid), and over everything
    // the view draws (after the grid and debug lines). BeforeLighting runs first although its number is the last
    // (XG_RenderGapRunOrder); the view colour isn't finished there.
    enum XG_RenderGap : uint32_t
    {
        XG_RenderGapAfterOpaque = 0,
        XG_RenderGapBeforePost = 1,
        XG_RenderGapAfterPost = 2,
        XG_RenderGapOverlay = 3,
        XG_RenderGapBeforeLighting = 4,
        XG_RenderGapCount = 5,
        // XG_RenderFeatureDesc::Gap: the type's default gap.
        XG_RenderGapDefault = 0xFFFFFFFFu,
    };

    // The gaps of a type that names none: those where the view colour holds the lit scene.
    enum : uint32_t { XG_RenderGapsLit = 0xFu };

    // Lower runs first.
    constexpr uint32_t XG_RenderGapRunOrder(uint32_t gap)
    {
        return gap == XG_RenderGapBeforeLighting ? 0u : gap + 1u;
    }

    enum XG_RenderViewKindBits : uint32_t
    {
        XG_RenderViewScene = 1u << 0,
        XG_RenderViewGame = 1u << 1,
        XG_RenderViewPreview = 1u << 2,
        XG_RenderViewThumbnail = 1u << 3,
        XG_RenderViewAll = 0xFu,
    };

    enum XG_RenderLoadOp : uint32_t
    {
        XG_RenderLoad = 0,
        XG_RenderClear = 1,
        XG_RenderDontCare = 2,
    };

    // What a feature does with a slot's entry. Read: it reads the latest version. Write: it publishes a new version
    // (bound to "new:<name>" it creates the entry). ReadWrite: both, on the same entry.
    enum XG_RenderSlotAccess : uint32_t
    {
        XG_RenderSlotRead = 1,
        XG_RenderSlotWrite = 2,
        XG_RenderSlotReadWrite = 3,
    };

    // The kind of texture a slot takes, checked when the feature gets or publishes it. HDR is the float view colour of
    // the gaps before the output transform (AfterOpaque, BeforePost), LDR the sRGB colour after it (AfterPost, Overlay):
    // a feature with an HDR slot fails when it's placed after the output transform.
    enum XG_RenderFormatClass : uint32_t
    {
        XG_RenderFormatAny = 0,
        XG_RenderFormatColor = 1,
        XG_RenderFormatDepth = 2,
        XG_RenderFormatHDR = 3,
        XG_RenderFormatLDR = 4,
    };

    enum XG_RenderSlotFlags : uint32_t
    {
        // A read slot whose entry isn't available gives an invalid texture instead of failing the feature.
        XG_RenderSlotOptional = 1u << 0,
    };

    // The value kind of a setting and its size in the block: Float, Int and Bool (0 or 1) are 4 bytes, Float2..4 are 8, 12
    // and 16, Color is 4 floats (linear RGBA), Asset is an asset GUID (16 bytes, Hi then Lo as in xg::ResourceGUID; zero =
    // none), never clamped or blended by mood zones, whose kind is in the setting's Flags (XG_RenderAssetKind). Every setting
    // is 4-byte aligned.
    enum XG_RenderSettingType : uint32_t
    {
        XG_RenderSettingFloat = 1,
        XG_RenderSettingInt = 2,
        XG_RenderSettingBool = 3,
        XG_RenderSettingFloat2 = 4,
        XG_RenderSettingFloat3 = 5,
        XG_RenderSettingFloat4 = 6,
        XG_RenderSettingColor = 7,
        XG_RenderSettingAsset = 8,
    };

    // XG_RenderSettingDesc::Flags of an Asset setting: what editors offer for it.
    enum XG_RenderAssetKind : uint32_t
    {
        XG_RenderAssetAny = 0,
        // A //@pass fullscreen shader.
        XG_RenderAssetPassShader = 1,
        XG_RenderAssetMaterial = 2,
        // A //@pass compute shader.
        XG_RenderAssetComputeShader = 3,
        XG_RenderAssetKindMask = 0xFFu,
    };

    // XG_RenderSettingDesc::Flags of any setting, above the asset kind.
    enum XG_RenderSettingFlags : uint32_t
    {
        // Moods may override it. Without it the setting belongs to the pipeline and moods' overrides of it are ignored.
        XG_RenderSettingInMood = 1u << 8,
        // Its values have nothing in between (a choice): a mood's value takes over at half weight.
        XG_RenderSettingSwitch = 1u << 9,
    };

    // A version of a graph texture; valid only during the frame's setup and execute. Index UINT32_MAX = none.
    struct XG_RenderTexture
    {
        uint32_t Index;
        uint32_t Version;
    };

    struct XG_RenderViewInfo
    {
        uint32_t Size;
        // One of XG_RenderViewKindBits.
        uint32_t Kind;
        uint32_t Width;
        uint32_t Height;
        uint64_t ViewId;
        // The renderer's frame counter (the same for every view of a frame).
        uint64_t Frame;
        // Row-major for row vectors (v * M), left-handed, depth 0..1.
        float ViewProjection[16];
    };

    // A transient texture. Width/Height 0: Scale times the view's size. Format 0 is the view colour format where the
    // feature runs: HDR (float) before the output transform, sRGB after it; XG_RenderFormatHDR is the float format
    // anywhere (a DrawObjects target after the output transform).
    struct XG_RenderTextureDesc
    {
        uint32_t Size;
        uint32_t Format;
        uint32_t Width;
        uint32_t Height;
        float Scale;
        uint32_t Reserved;
        const char* Name;
    };

    // The view's scene draws drawn again by XG_RenderSetupApi::DrawObjects.
    struct XG_RenderDrawObjectsDesc
    {
        uint32_t Size;
        // Draws whose surface shader has any of these xg::ShaderPassTags bits (0 = Forward); draws without a shader count
        // as ShaderPassTags::Default. They draw with their shader's forward stage, even when it isn't tagged Forward.
        uint32_t Tags;
        // A renderer material drawn in place of each draw's own (MaterialResourceInfo::MaterialId); 0 = their own.
        uint64_t Material;
        // The HDR view colour (before the output transform) and the view's depth, both loaded and written. With
        // XG_RenderDrawObjectsClear, Color is any float texture (XG_RenderFormatHDR) and Depth may be Index UINT32_MAX.
        XG_RenderTexture Color;
        XG_RenderTexture Depth;
        // XG_RenderDrawObjectsFlags.
        uint32_t Flags;
        uint32_t Reserved;
    };

    enum XG_RenderDrawObjectsFlags : uint32_t
    {
        // Only draws the editor selected (xg::SceneDrawFlags::EditorSelected).
        XG_RenderDrawObjectsSelected = 1u << 0,
        // Clears the colour to transparent black and the depth instead of loading them, so fresh textures work; with
        // no depth given it makes one of the colour's size (returned through the depth result).
        XG_RenderDrawObjectsClear = 1u << 1,
    };

    struct XG_RenderSetupContext;
    struct XG_RenderCommandContext;
    struct XG_RenderCommandApi;

    // user is the instance's user pointer; data is the value given to SetExecute (an index into the module's own
    // per-frame storage, for instance).
    typedef int32_t (*XG_RenderExecuteFn)(void* user, uint64_t data, const XG_RenderCommandApi* api, XG_RenderCommandContext* context);

    struct XG_RenderSetupApi
    {
        uint32_t Size;
        uint32_t Reserved;
        int32_t (*GetView)(XG_RenderSetupContext* context, XG_RenderViewInfo* view);
        // The latest version of the entry a slot (an index into the type's slots) is bound to; Index UINT32_MAX for an
        // optional slot whose entry isn't available, or a write slot bound to a new entry.
        XG_RenderTexture (*Get)(XG_RenderSetupContext* context, uint32_t slot);
        // Publishes a new version to a write or read-write slot's entry, for the features after this one.
        int32_t (*Set)(XG_RenderSetupContext* context, uint32_t slot, XG_RenderTexture texture);
        XG_RenderTexture (*CreateTexture)(XG_RenderSetupContext* context, const XG_RenderTextureDesc* desc);
        // A raster pass; returns its index for this setup call, or UINT32_MAX.
        uint32_t (*AddPass)(XG_RenderSetupContext* context, const char* name);
        int32_t (*Read)(XG_RenderSetupContext* context, uint32_t pass, XG_RenderTexture texture);
        // Colour attachment write (one per pass): returns the written version. clear (4 floats, linear) with XG_RenderClear.
        XG_RenderTexture (*WriteColor)(XG_RenderSetupContext* context, uint32_t pass, XG_RenderTexture texture, uint32_t load, const float* clear);
        int32_t (*SetExecute)(XG_RenderSetupContext* context, uint32_t pass, XG_RenderExecuteFn execute, void* user, uint64_t data);
        // A built-in pass that copies source into destination (same size); returns the written version.
        XG_RenderTexture (*Copy)(XG_RenderSetupContext* context, const char* name, XG_RenderTexture source, XG_RenderTexture destination);
        // The instance's settings block (null when the type has none; size gets its byte count). Valid during setup only.
        const void* (*GetSettings)(XG_RenderSetupContext* context, uint32_t* size);
        // Built-in filters (appended; check Size). Each adds its own passes and returns a new transient texture in the
        // source's format class (HDR or sRGB colour), or Index UINT32_MAX on failure.
        // Half of source's size (rounded up, at least 1x1) through a 13-tap filter, so thin bright details don't flicker.
        XG_RenderTexture (*Downsample)(XG_RenderSetupContext* context, const char* name, XG_RenderTexture source);
        // A Gaussian blur of source at its size, as a horizontal then a vertical pass; radius in source texels (0..64, about
        // three sigma).
        XG_RenderTexture (*Blur)(XG_RenderSetupContext* context, const char* name, XG_RenderTexture source, float radius);
        // base plus weight times source scaled to base's size through a 3x3 tent filter, at base's size: one step back up
        // a mip chain, or the composite of a glow onto the view colour.
        XG_RenderTexture (*Upsample)(XG_RenderSetupContext* context, const char* name, XG_RenderTexture source, XG_RenderTexture base, float weight);
        // Compute passes (appended; check Size). A compute pass reads textures with Read and writes transient colour
        // textures with WriteStorage (never WriteColor); its execute binds a //@pass compute shader and calls Dispatch.
        // Returns its index for this setup call, or UINT32_MAX.
        uint32_t (*AddComputePass)(XG_RenderSetupContext* context, const char* name);
        // A storage write of a transient texture (the HDR view colour before the output transform counts): XG_RenderLoad
        // keeps its contents for the shader to read back (XGLoadOutput), anything else overwrites them. Returns the
        // written version.
        XG_RenderTexture (*WriteStorage)(XG_RenderSetupContext* context, uint32_t pass, XG_RenderTexture texture, uint32_t load);
        // Scene draws (appended; check Size). A built-in raster pass that draws the view's scene draws again, filtered by
        // pass tag, optionally with another material, on top of desc->Color and desc->Depth. Returns the written colour
        // and puts the written depth in depth (publish both with Set).
        XG_RenderTexture (*DrawObjects)(XG_RenderSetupContext* context, const char* name, const XG_RenderDrawObjectsDesc* desc, XG_RenderTexture* depth);
        // History (appended; check Size). A pair of textures the renderer keeps for this instance, view and desc->Name
        // (required) across frames, sized and formatted like CreateTexture. current is this frame's: write it (WriteColor
        // or Copy; its passes are never culled), and next frame it comes back as previous, which is read-only. previous
        // is Index UINT32_MAX on the first frame, after the size or format changed and after a frame the history wasn't
        // asked for, so temporal effects restart instead of reading stale contents. Returns 1, or 0 on misuse.
        int32_t (*GetHistory)(XG_RenderSetupContext* context, const XG_RenderTextureDesc* desc, XG_RenderTexture* current, XG_RenderTexture* previous);
    };

    struct XG_RenderCommandApi
    {
        uint32_t Size;
        uint32_t Reserved;
        // A shader built with //@pass fullscreen in raster passes, //@pass compute in compute passes (its renderer shader
        // id, ShaderResourceInfo::ShaderId).
        int32_t (*BindShader)(XG_RenderCommandContext* context, uint64_t shaderId);
        // Up to 128 bytes (XGPassConstants in pass.common.hlsli).
        int32_t (*PushConstants)(XG_RenderCommandContext* context, const void* data, uint32_t size);
        int32_t (*Draw)(XG_RenderCommandContext* context, uint32_t vertexCount);
        // The bindless index of a texture the pass reads; UINT32_MAX for one it doesn't.
        uint32_t (*TextureIndex)(XG_RenderCommandContext* context, XG_RenderTexture texture);
        // The pass's render area; for compute passes, the size of the first texture it writes.
        int32_t (*GetTargetSize)(XG_RenderCommandContext* context, uint32_t* width, uint32_t* height);
        // Compute passes (appended; check Size). Runs the bound compute shader over groupsX x groupsY x groupsZ thread
        // groups (each 1 to 65535).
        int32_t (*Dispatch)(XG_RenderCommandContext* context, uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ);
        // The storage index of a texture the pass writes with WriteStorage (with XGLinearInput for float textures, as
        // compute.common.hlsli expects); UINT32_MAX for one it doesn't.
        uint32_t (*StorageIndex)(XG_RenderCommandContext* context, XG_RenderTexture texture);
    };

    // user is the instance's user pointer.
    typedef int32_t (*XG_RenderSetupFn)(void* user, const XG_RenderSetupApi* api, XG_RenderSetupContext* context);
    // Makes an instance's user pointer (typeUser is XG_RenderFeatureTypeDesc::User); null on failure.
    typedef void* (*XG_RenderCreateFn)(void* typeUser);
    // Frees an instance Create made. Never called once the type's module has unloaded.
    typedef void (*XG_RenderDestroyFn)(void* typeUser, void* instance);

    struct XG_RenderSlotDesc
    {
        uint32_t Size;
        // XG_RenderSlotAccess.
        uint32_t Access;
        // XG_RenderFormatClass.
        uint32_t Format;
        // XG_RenderSlotFlags.
        uint32_t Flags;
        // Unique within the type ("Target").
        const char* Name;
        // The entry the slot binds to by default: "xg.View.Color", "xg.View.Depth", an entry another feature publishes
        // ("game.WaterMask") or, for write slots, "new:<name>".
        const char* Default;
    };

    // A setting of a feature type. Min < Max clamps Float, Int and the vector components when values are set; Min >= Max
    // leaves them unclamped.
    struct XG_RenderSettingDesc
    {
        uint32_t Size;
        // XG_RenderSettingType.
        uint32_t Type;
        // Byte offset in the settings block (a multiple of 4).
        uint32_t Offset;
        // XG_RenderSettingFlags, and the XG_RenderAssetKind of an Asset setting.
        uint32_t Flags;
        // Unique within the type ("Intensity").
        const char* Name;
        // Optional label for editors (the name when null).
        const char* DisplayName;
        float Min;
        float Max;
    };

    struct XG_RenderFeatureTypeDesc
    {
        uint32_t Size;
        // XG_RenderGap.
        uint32_t DefaultGap;
        // One bit per XG_RenderGap the instances may go in (0 = XG_RenderGapsLit); must include DefaultGap.
        uint32_t AllowedGaps;
        // XG_RenderViewKindBits the type runs for (0 = every kind).
        uint32_t ViewKinds;
        // Stable id ("game.Grayscale"), unique among registered types; the renderer copies the strings.
        const char* Id;
        const char* DisplayName;
        const XG_RenderSlotDesc* Slots;
        uint32_t SlotCount;
        uint32_t Flags;
        XG_RenderSetupFn Setup;
        // Optional: without Create, instances can only be added from code with their own user pointer.
        XG_RenderCreateFn Create;
        XG_RenderDestroyFn Destroy;
        void* User;
        // Optional settings: SettingCount descs over a block of SettingsSize bytes (at most 256, a multiple of 4), with
        // SettingDefaults (SettingsSize bytes; null = zeros) as every new instance's values.
        const XG_RenderSettingDesc* Settings;
        uint32_t SettingCount;
        uint32_t SettingsSize;
        const void* SettingDefaults;
        // Optional editor icon: a built-in icon name or a project image path, and a "#RRGGBB" tint; copied.
        const char* Icon;
        const char* IconColor;
    };

    // An instance of a registered type.
    struct XG_RenderFeatureDesc
    {
        uint32_t Size;
        // XG_RenderGap, or XG_RenderGapDefault for the type's default gap.
        uint32_t Gap;
        // XG_RenderViewKindBits, narrowed to the type's (0 = the type's).
        uint32_t ViewKinds;
        // Lower runs first within the gap; equal orders keep the order they were added in.
        int32_t Order;
        // Tells two instances of one type apart (optional); copied.
        const char* Name;
        // Entry names per slot, in slot order (BindingCount <= the type's SlotCount; a missing or null entry keeps the
        // slot's default).
        const char* const* Bindings;
        uint32_t BindingCount;
        uint32_t Flags;
        // The user pointer setup and execute get; null makes one with the type's Create (and frees it with Destroy).
        void* User;
        // The instance's first settings: SettingsSize bytes, which must be the type's block size (null = the defaults).
        const void* Settings;
        uint32_t SettingsSize;
        uint32_t Reserved;
    };

    enum XG_RenderFeatureTypeFlags : uint32_t
    {
        // XG_RenderFeatureTypeInfo::Flags: the type has a Create callback, so assets can make instances of it.
        XG_RenderFeatureTypeCreatable = 1u << 0,
        // One of the engine's own types (owner XG_RenderBuiltinOwner).
        XG_RenderFeatureTypeBuiltin = 1u << 1,
        // Not a feature: a section of values the engine reads itself ("xg.Environment", "xg.OutputTransform"), listed for
        // its settings. It can't be added.
        XG_RenderFeatureTypeSection = 1u << 2,
    };

    // The owner of the engine's built-in types; no module has this id.
    enum : uint32_t { XG_RenderBuiltinOwner = 0xFFFFFFFFu };

    // A registered type, for listings (Add Feature pickers). The strings stay valid until the type is unregistered.
    struct XG_RenderFeatureTypeInfo
    {
        uint32_t Size;
        // The module that registered it.
        uint32_t Owner;
        uint64_t Type;
        uint32_t DefaultGap;
        uint32_t AllowedGaps;
        uint32_t ViewKinds;
        uint32_t SlotCount;
        uint32_t InstanceCount;
        // XG_RenderFeatureTypeFlags.
        uint32_t Flags;
        const char* Id;
        const char* DisplayName;
        uint32_t SettingCount;
        uint32_t SettingsSize;
        // Empty strings when the type declared none.
        const char* Icon;
        const char* IconColor;
    };

    // GetRenderFeatureState results.
    enum XG_RenderFeatureState : int32_t
    {
        XG_RenderFeatureUnknown = -1,
        XG_RenderFeatureDisabled = 0,
        XG_RenderFeatureEnabled = 1,
        // Disabled after a callback failed or misused a table; SetEnabled(true) retries it.
        XG_RenderFeatureFailed = 2,
    };

    // The renderer's quality tier: base features with a higher minimum tier are skipped.
    enum XG_RenderQualityTier : uint32_t
    {
        XG_RenderQualityLow = 0,
        XG_RenderQualityMedium = 1,
        XG_RenderQualityHigh = 2,
    };

    enum XG_RenderPipelineEntryKind : uint32_t
    {
        // One of the base pipeline's own features (fixed; editors show it locked).
        XG_RenderPipelineCore = 0,
        // A gap where instances of feature types run (Gap holds the XG_RenderGap).
        XG_RenderPipelineGap = 1,
    };

    enum XG_RenderPipelineScope : uint32_t
    {
        XG_RenderPipelineBeforeViews = 0,
        XG_RenderPipelineView = 1,
        XG_RenderPipelineAfterViews = 2,
    };

    // A feature of the base pipeline, in the order it runs (GetRenderPipelineLayout). Name stays valid while the
    // renderer exists.
    struct XG_RenderPipelineEntry
    {
        uint32_t Size;
        // XG_RenderPipelineEntryKind.
        uint32_t Kind;
        // XG_RenderGap for gaps, otherwise XG_RenderGapDefault.
        uint32_t Gap;
        // XG_RenderPipelineScope.
        uint32_t Scope;
        // XG_RenderViewKindBits it runs for.
        uint32_t ViewKinds;
        // XG_RenderQualityTier it needs.
        uint32_t MinimumTier;
        // 1 when it is on.
        uint32_t Enabled;
        uint32_t Reserved;
        const char* Name;
    };

    // An added instance of any module, for listings (GetRenderFeatures), in the order the instances run within a gap.
    // Name and Key stay valid until the instance is removed.
    struct XG_RenderFeatureInfo
    {
        uint32_t Size;
        // The module that added it.
        uint32_t Owner;
        uint64_t Feature;
        uint64_t Type;
        // XG_RenderGap.
        uint32_t Gap;
        // XG_RenderViewKindBits.
        uint32_t ViewKinds;
        int32_t Order;
        // XG_RenderFeatureState.
        int32_t State;
        // The instance's name (empty for none).
        const char* Name;
        // "<type id>" or "<type id>/<name>".
        const char* Key;
    };
}
