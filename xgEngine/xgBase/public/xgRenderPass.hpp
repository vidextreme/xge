// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Header-only C++ wrapper over the render feature C ABI (xgRenderPass.h), for native modules. Nothing here crosses a
// DLL boundary except the C structs and function pointers underneath.
//
//     class Grayscale : public xg::render::Feature
//     {
//     public:
//         enum : uint32_t { Target };
//         static constexpr xg::render::Slot Slots[] = {
//             { "Target", xg::render::SlotAccess::ReadWrite, xg::render::FormatClass::Color, "xg.View.Color" },
//         };
//         bool Setup(xg::render::FeatureBuilder& f) override
//         {
//             xg::render::Texture color = f.Get(Target);
//             xg::render::Texture gray = f.CreateTexture("Grayscale");
//             xg::render::PassBuilder pass = f.AddPass("Grayscale");
//             pass.Read(color);
//             gray = pass.WriteColor(gray, xg::render::LoadOp::DontCare);
//             _input = color;
//             pass.SetExecute<&Grayscale::Execute>();
//             return f.Set(Target, f.Copy("CopyBack", gray, color));
//         }
//         bool Execute(xg::render::PassCommands& cmd, uint64_t data) { ... }
//     };
//
// Settings: a nested trivially copyable struct Settings (its member initializers are the defaults) and a
// static constexpr Setting SettingFields[] describing its members; setup reads them with f.GetSettings<Settings>().
//
//     struct Settings { float Amount = 1.0f; };
//     static constexpr xg::render::Setting SettingFields[] = {
//         { "Amount", xg::render::SettingType::Float, offsetof(Settings, Amount), 0.0f, 1.0f },
//     };
//
//     uint64_t type = xg::render::RegisterFeatureType<Grayscale>(scene, moduleId, { "game.Grayscale", "Grayscale" });
//     uint64_t feature = xg::render::AddFeature(scene, moduleId, type);
#pragma once
#include "xgRenderPass.h"
#include "xgRenderScene.h"
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <type_traits>

namespace xg::render {

    enum class Gap : uint32_t
    {
        AfterOpaque = XG_RenderGapAfterOpaque,
        BeforePost = XG_RenderGapBeforePost,
        AfterPost = XG_RenderGapAfterPost,
        Overlay = XG_RenderGapOverlay,
        // Runs before all others, before the scene is lit.
        BeforeLighting = XG_RenderGapBeforeLighting,
        // Options::Position: the type's default gap.
        Default = XG_RenderGapDefault,
    };

    constexpr uint32_t GapBit(Gap gap)
    {
        return 1u << static_cast<uint32_t>(gap);
    }

    enum ViewKind : uint32_t
    {
        Scene = XG_RenderViewScene,
        Game = XG_RenderViewGame,
        Preview = XG_RenderViewPreview,
        Thumbnail = XG_RenderViewThumbnail,
        AllViews = XG_RenderViewAll,
    };

    enum class SlotAccess : uint32_t
    {
        Read = XG_RenderSlotRead,
        Write = XG_RenderSlotWrite,
        ReadWrite = XG_RenderSlotReadWrite,
    };

    enum class FormatClass : uint32_t
    {
        Any = XG_RenderFormatAny,
        Color = XG_RenderFormatColor,
        Depth = XG_RenderFormatDepth,
        HDR = XG_RenderFormatHDR,
        LDR = XG_RenderFormatLDR,
    };

    enum class LoadOp : uint32_t
    {
        Load = XG_RenderLoad,
        Clear = XG_RenderClear,
        DontCare = XG_RenderDontCare,
    };

    enum class SettingType : uint32_t
    {
        Float = XG_RenderSettingFloat,
        // int32_t.
        Int = XG_RenderSettingInt,
        // int32_t, 0 or 1 (bool members are one byte, so settings use int32_t).
        Bool = XG_RenderSettingBool,
        Float2 = XG_RenderSettingFloat2,
        Float3 = XG_RenderSettingFloat3,
        Float4 = XG_RenderSettingFloat4,
        // 4 floats, linear RGBA.
        Color = XG_RenderSettingColor,
        // An asset GUID (xg::ResourceGUID); its kind (XG_RenderAssetKind) goes in Setting::Flags.
        Asset = XG_RenderSettingAsset,
    };

    // A setting of a feature type: a member of its Settings struct. Min < Max clamps the value.
    struct Setting
    {
        const char* Name;
        SettingType Type;
        size_t Offset;
        float Min = 0.0f;
        float Max = 0.0f;
        const char* DisplayName = nullptr;
        // XG_RenderAssetKind for Asset settings.
        uint32_t Flags = 0;
    };

    // A version of a graph texture, valid only during the frame's setup and execute.
    struct Texture
    {
        XG_RenderTexture Value = { UINT32_MAX, 0 };

        bool IsValid() const { return Value.Index != UINT32_MAX; }
    };

    // A slot of a feature type: declared as static constexpr Slot Slots[] in the feature class, used by index.
    struct Slot
    {
        const char* Name;
        SlotAccess Access;
        FormatClass Format;
        const char* Default;
        bool Optional = false;
    };

    // Records a pass's commands; valid only during its execute callback.
    class PassCommands
    {
    public:
        PassCommands(const XG_RenderCommandApi* api, XG_RenderCommandContext* context) : _api(api), _context(context) {}

        // A shader built with //@pass fullscreen, or //@pass compute in a compute pass (ShaderResourceInfo::ShaderId).
        bool BindShader(uint64_t shaderId) { return _api->BindShader(_context, shaderId) != 0; }

        // Up to 128 bytes (XGPassConstants in pass.common.hlsli).
        template <class T>
        bool PushConstants(const T& constants)
        {
            static_assert(std::is_trivially_copyable_v<T> && sizeof(T) % 4 == 0 && sizeof(T) <= 128, "push constants are up to 128 bytes, a multiple of 4");
            return _api->PushConstants(_context, &constants, static_cast<uint32_t>(sizeof(T))) != 0;
        }

        bool Draw(uint32_t vertexCount) { return _api->Draw(_context, vertexCount) != 0; }
        bool DrawFullscreen() { return Draw(3); }

        // The bindless index of a texture the pass reads (UINT32_MAX for one it doesn't).
        uint32_t TextureIndex(Texture texture) { return _api->TextureIndex(_context, texture.Value); }

        void TargetSize(uint32_t& width, uint32_t& height) { _api->GetTargetSize(_context, &width, &height); }

        // Compute passes: runs the bound compute shader (false against an older renderer).
        bool Dispatch(uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ = 1)
        {
            return HasCompute() && _api->Dispatch(_context, groupsX, groupsY, groupsZ) != 0;
        }

        // Enough groups of groupSize x groupSize threads to cover the pass's target size.
        bool DispatchOverTarget(uint32_t groupSize = 8)
        {
            uint32_t width = 0;
            uint32_t height = 0;
            TargetSize(width, height);
            return Dispatch((width + groupSize - 1) / groupSize, (height + groupSize - 1) / groupSize, 1);
        }

        // The storage index of a texture the pass writes (UINT32_MAX for one it doesn't).
        uint32_t StorageIndex(Texture texture) { return HasCompute() ? _api->StorageIndex(_context, texture.Value) : UINT32_MAX; }

    private:
        bool HasCompute() const { return _api->Size >= offsetof(XG_RenderCommandApi, StorageIndex) + sizeof(_api->StorageIndex) && _api->StorageIndex; }

        const XG_RenderCommandApi* _api;
        XG_RenderCommandContext* _context;
    };

    class Feature;

    namespace detail
    {
        template <class>
        struct MemberClass;
        template <class C, class R, class... A>
        struct MemberClass<R (C::*)(A...)> { using Type = C; };

        template <auto Method>
        int32_t Execute(void* user, uint64_t data, const XG_RenderCommandApi* api, XG_RenderCommandContext* context);
    }

    class PassBuilder
    {
    public:
        PassBuilder(const XG_RenderSetupApi* api, XG_RenderSetupContext* context, uint32_t pass, Feature* feature)
            : _api(api), _context(context), _pass(pass), _feature(feature) {}

        bool IsValid() const { return _pass != UINT32_MAX; }

        bool Read(Texture texture) { return _api->Read(_context, _pass, texture.Value) != 0; }

        // The colour attachment (one per pass); returns the written version. clear: 4 floats, linear, for LoadOp::Clear.
        Texture WriteColor(Texture texture, LoadOp load, const float* clear = nullptr)
        {
            return { _api->WriteColor(_context, _pass, texture.Value, static_cast<uint32_t>(load), clear) };
        }

        // Compute passes: a storage write of a transient texture; LoadOp::Load keeps its contents. Returns the written
        // version.
        Texture WriteStorage(Texture texture, LoadOp load)
        {
            if (_api->Size < offsetof(XG_RenderSetupApi, WriteStorage) + sizeof(_api->WriteStorage) || !_api->WriteStorage)
                return {};
            return { _api->WriteStorage(_context, _pass, texture.Value, static_cast<uint32_t>(load)) };
        }

        // Runs Method (bool Feature::Method(PassCommands&, uint64_t data)) on this feature when the graph executes the
        // pass; returning false disables the feature.
        template <auto Method>
        bool SetExecute(uint64_t data = 0)
        {
            return _api->SetExecute(_context, _pass, &detail::Execute<Method>, _feature, data) != 0;
        }

        bool SetExecute(XG_RenderExecuteFn execute, void* user, uint64_t data) { return _api->SetExecute(_context, _pass, execute, user, data) != 0; }

    private:
        const XG_RenderSetupApi* _api;
        XG_RenderSetupContext* _context;
        uint32_t _pass;
        Feature* _feature;
    };

    // Declares a feature's passes for one view; valid only during Feature::Setup.
    class FeatureBuilder
    {
    public:
        FeatureBuilder(const XG_RenderSetupApi* api, XG_RenderSetupContext* context, Feature* feature) : _api(api), _context(context), _feature(feature) {}

        XG_RenderViewInfo View() const
        {
            XG_RenderViewInfo view = {};
            view.Size = sizeof(view);
            _api->GetView(_context, &view);
            return view;
        }

        // The latest version of the entry a slot is bound to.
        Texture Get(uint32_t slot) { return { _api->Get(_context, slot) }; }
        // Publishes a newer version through a write slot, for the features after this one.
        bool Set(uint32_t slot, Texture texture) { return _api->Set(_context, slot, texture.Value) != 0; }

        // A transient colour texture in the view colour format: scale times the view's size.
        Texture CreateTexture(const char* name, float scale = 1.0f) { return CreateTexture(name, 0, 0, scale); }

        Texture CreateTexture(const char* name, uint32_t width, uint32_t height, float scale = 1.0f)
        {
            XG_RenderTextureDesc desc = {};
            desc.Size = sizeof(desc);
            desc.Width = width;
            desc.Height = height;
            desc.Scale = scale;
            desc.Name = name;
            return { _api->CreateTexture(_context, &desc) };
        }

        PassBuilder AddPass(const char* name) { return PassBuilder(_api, _context, _api->AddPass(_context, name), _feature); }

        // A compute pass (an invalid builder against an older renderer).
        PassBuilder AddComputePass(const char* name)
        {
            const bool supported = _api->Size >= offsetof(XG_RenderSetupApi, AddComputePass) + sizeof(_api->AddComputePass) && _api->AddComputePass;
            return PassBuilder(_api, _context, supported ? _api->AddComputePass(_context, name) : UINT32_MAX, _feature);
        }

        // A built-in pass that copies source into destination (same size); returns the written version.
        Texture Copy(const char* name, Texture source, Texture destination) { return { _api->Copy(_context, name, source.Value, destination.Value) }; }

        // Half of source's size through the engine's 13-tap downsample filter; an invalid texture when the renderer lacks it.
        Texture Downsample(const char* name, Texture source)
        {
            if (!HasFilters())
                return {};
            return { _api->Downsample(_context, name, source.Value) };
        }

        // A separable Gaussian blur of source at its size; radius in source texels (0..64).
        Texture Blur(const char* name, Texture source, float radius)
        {
            if (!HasFilters())
                return {};
            return { _api->Blur(_context, name, source.Value, radius) };
        }

        // base plus weight times source scaled up to base's size (tent filter).
        Texture Upsample(const char* name, Texture source, Texture base, float weight = 1.0f)
        {
            if (!HasFilters())
                return {};
            return { _api->Upsample(_context, name, source.Value, base.Value, weight) };
        }

        // A built-in pass that draws the view's scene draws again on top of color (the HDR view colour) and depth (the
        // view's depth): those whose shader has any of tags (0 = Forward), with material (a renderer material) in place
        // of their own when it isn't 0. Returns the written colour and updates depth to the written version; an invalid
        // texture against an older renderer.
        Texture DrawObjects(const char* name, Texture color, Texture& depth, uint32_t tags = 0, uint64_t material = 0, uint32_t flags = 0)
        {
            if (_api->Size < offsetof(XG_RenderSetupApi, DrawObjects) + sizeof(_api->DrawObjects) || !_api->DrawObjects)
                return {};
            XG_RenderDrawObjectsDesc desc = {};
            desc.Size = sizeof(desc);
            desc.Tags = tags;
            desc.Material = material;
            desc.Color = color.Value;
            desc.Depth = depth.Value;
            desc.Flags = flags;
            Texture written = { _api->DrawObjects(_context, name, &desc, &depth.Value) };
            return written;
        }

        // This frame's history texture of name (write it) and last frame's (read it; invalid on the first frame, after
        // a size change or a skipped frame). Both invalid against an older renderer.
        bool History(const char* name, Texture& current, Texture& previous, float scale = 1.0f, uint32_t format = 0)
        {
            current = {};
            previous = {};
            if (_api->Size < offsetof(XG_RenderSetupApi, GetHistory) + sizeof(_api->GetHistory) || !_api->GetHistory)
                return false;
            XG_RenderTextureDesc desc = {};
            desc.Size = sizeof(desc);
            desc.Format = format;
            desc.Scale = scale;
            desc.Name = name;
            return _api->GetHistory(_context, &desc, &current.Value, &previous.Value) != 0;
        }

        // The instance's current settings block, null when it has none.
        const void* SettingsData(uint32_t& size) const
        {
            size = 0;
            if (_api->Size < offsetof(XG_RenderSetupApi, GetSettings) + sizeof(_api->GetSettings) || !_api->GetSettings)
                return nullptr;
            return _api->GetSettings(_context, &size);
        }

        // The instance's current settings as S (the type's Settings struct); S's defaults when the block doesn't match.
        template <class S>
        S GetSettings() const
        {
            static_assert(std::is_trivially_copyable_v<S>, "settings are trivially copyable");
            S settings{};
            uint32_t size = 0;
            const void* data = SettingsData(size);
            if (data && size == sizeof(S))
                std::memcpy(&settings, data, sizeof(S));
            return settings;
        }

    private:
        bool HasFilters() const { return _api->Size >= offsetof(XG_RenderSetupApi, Upsample) + sizeof(_api->Upsample) && _api->Upsample; }

        const XG_RenderSetupApi* _api;
        XG_RenderSetupContext* _context;
        Feature* _feature;
    };

    // An instance of a feature type. Setup runs for every view the instance accepts, at its gap; returning false (or
    // misusing the builder) disables it and logs once.
    class Feature
    {
    public:
        virtual ~Feature() = default;
        virtual bool Setup(FeatureBuilder& f) = 0;
    };

    struct TypeInfo
    {
        const char* Id;
        const char* DisplayName = nullptr;
        Gap Default = Gap::AfterOpaque;
        // GapBit()s of the gaps instances may go in (0 = any but BeforeLighting).
        uint32_t AllowedGaps = 0;
        // ViewKind bits (0 = every kind).
        uint32_t Views = 0;
        // Editor icon: a built-in icon name or a project image path, and an optional "#RRGGBB" tint.
        const char* Icon = nullptr;
        const char* IconColor = nullptr;
    };

    // Where an instance goes and what its slots bind to; the defaults take the type's.
    struct Options
    {
        const char* Name = nullptr;
        Gap Position = Gap::Default;
        uint32_t Views = 0;
        int32_t Order = 0;
        // Entry names per slot, in slot order; null entries keep the slot's default.
        const char* const* Bindings = nullptr;
        uint32_t BindingCount = 0;
        // The instance's first settings (the type's Settings struct; null = its defaults).
        const void* Settings = nullptr;
        uint32_t SettingsSize = 0;
    };

    namespace detail
    {
        template <auto Method>
        int32_t Execute(void* user, uint64_t data, const XG_RenderCommandApi* api, XG_RenderCommandContext* context)
        {
            using Class = typename MemberClass<decltype(Method)>::Type;
            PassCommands commands(api, context);
            try
            {
                return (static_cast<Class*>(static_cast<Feature*>(user))->*Method)(commands, data) ? 0 : 1;
            }
            catch (...)
            {
                return 1;
            }
        }

        inline int32_t Setup(void* user, const XG_RenderSetupApi* api, XG_RenderSetupContext* context)
        {
            Feature* feature = static_cast<Feature*>(user);
            FeatureBuilder builder(api, context, feature);
            try
            {
                return feature->Setup(builder) ? 0 : 1;
            }
            catch (...)
            {
                return 1;
            }
        }

        template <class T>
        void* Create(void* context)
        {
            try
            {
                if constexpr (std::is_constructible_v<T, void*>)
                    return static_cast<Feature*>(new T(context));
                else
                    return static_cast<Feature*>(new T());
            }
            catch (...)
            {
                return nullptr;
            }
        }

        inline void Destroy(void*, void* instance)
        {
            delete static_cast<Feature*>(instance);
        }

        inline XG_RenderFeatureDesc Desc(const Options& options, void* user)
        {
            XG_RenderFeatureDesc desc = {};
            desc.Size = sizeof(desc);
            desc.Gap = static_cast<uint32_t>(options.Position);
            desc.ViewKinds = options.Views;
            desc.Order = options.Order;
            desc.Name = options.Name;
            desc.Bindings = options.Bindings;
            desc.BindingCount = options.BindingCount;
            desc.User = user;
            desc.Settings = options.Settings;
            desc.SettingsSize = options.SettingsSize;
            return desc;
        }

        // Fills the slot and setting descs of T into desc; false when T declares too many.
        template <class T, class Defaults>
        bool FillTypeDesc(XG_RenderFeatureTypeDesc& desc, XG_RenderSlotDesc (&slots)[16], XG_RenderSettingDesc (&settings)[32], const Defaults& defaults)
        {
            uint32_t slotCount = 0;
            if constexpr (requires { T::Slots; })
            {
                for (const Slot& slot : T::Slots)
                {
                    if (slotCount == 16)
                        return false;
                    XG_RenderSlotDesc& out = slots[slotCount++];
                    out.Size = sizeof(out);
                    out.Access = static_cast<uint32_t>(slot.Access);
                    out.Format = static_cast<uint32_t>(slot.Format);
                    out.Flags = slot.Optional ? XG_RenderSlotOptional : 0u;
                    out.Name = slot.Name;
                    out.Default = slot.Default;
                }
            }
            desc.Slots = slots;
            desc.SlotCount = slotCount;
            if constexpr (requires { T::SettingFields; typename T::Settings; })
            {
                static_assert(std::is_trivially_copyable_v<typename T::Settings> && sizeof(typename T::Settings) % 4 == 0 && sizeof(typename T::Settings) <= 256,
                    "Settings is trivially copyable, up to 256 bytes, a multiple of 4");
                uint32_t settingCount = 0;
                for (const Setting& setting : T::SettingFields)
                {
                    if (settingCount == 32)
                        return false;
                    XG_RenderSettingDesc& out = settings[settingCount++];
                    out.Size = sizeof(out);
                    out.Type = static_cast<uint32_t>(setting.Type);
                    out.Offset = static_cast<uint32_t>(setting.Offset);
                    out.Name = setting.Name;
                    out.DisplayName = setting.DisplayName;
                    out.Min = setting.Min;
                    out.Max = setting.Max;
                    out.Flags = setting.Flags;
                }
                desc.Settings = settings;
                desc.SettingCount = settingCount;
                desc.SettingsSize = static_cast<uint32_t>(sizeof(typename T::Settings));
                desc.SettingDefaults = &defaults;
            }
            return true;
        }
    }

    // The type desc of T without its slots and settings (FillTypeDesc adds them); for registries other than
    // RenderSceneSystem, such as the renderer's own built-in types.
    template <class T>
    XG_RenderFeatureTypeDesc MakeTypeDesc(const TypeInfo& info, void* context = nullptr)
    {
        XG_RenderFeatureTypeDesc desc = {};
        desc.Size = sizeof(desc);
        desc.DefaultGap = static_cast<uint32_t>(info.Default);
        desc.AllowedGaps = info.AllowedGaps;
        desc.ViewKinds = info.Views;
        desc.Id = info.Id;
        desc.DisplayName = info.DisplayName;
        desc.Icon = info.Icon;
        desc.IconColor = info.IconColor;
        desc.Setup = &detail::Setup;
        desc.Create = &detail::Create<T>;
        desc.Destroy = &detail::Destroy;
        desc.User = context;
        return desc;
    }

    // Registers feature type T (a Feature with optional static constexpr Slot Slots[]); instances are made with new T
    // (or new T(context) when T takes a void*). Returns the type handle, 0 on failure.
    template <class T>
    uint64_t RegisterFeatureType(RenderSceneSystem* scene, uint32_t moduleId, const TypeInfo& info, void* context = nullptr)
    {
        static_assert(std::is_base_of_v<Feature, T>, "feature types derive from xg::render::Feature");
        if (!scene)
            return 0;
        XG_RenderFeatureTypeDesc desc = MakeTypeDesc<T>(info, context);
        XG_RenderSlotDesc slots[16] = {};
        XG_RenderSettingDesc settings[32] = {};
        if constexpr (requires { typename T::Settings; })
        {
            const typename T::Settings defaults{};
            if (!detail::FillTypeDesc<T>(desc, slots, settings, defaults))
                return 0;
            return scene->RegisterRenderFeatureType(moduleId, &desc);
        }
        else
        {
            if (!detail::FillTypeDesc<T>(desc, slots, settings, 0))
                return 0;
            return scene->RegisterRenderFeatureType(moduleId, &desc);
        }
    }


    // Adds an instance the renderer makes with the type's Create (and frees when it's removed).
    inline uint64_t AddFeature(RenderSceneSystem* scene, uint32_t moduleId, uint64_t type, const Options& options = {})
    {
        if (!scene)
            return 0;
        const XG_RenderFeatureDesc desc = detail::Desc(options, nullptr);
        return scene->AddRenderFeature(moduleId, type, &desc);
    }

    // Adds an instance the caller owns: it must outlive the instance (RemoveFeature, or the module unloading).
    inline uint64_t AddFeature(RenderSceneSystem* scene, uint32_t moduleId, uint64_t type, Feature& instance, const Options& options = {})
    {
        if (!scene)
            return 0;
        const XG_RenderFeatureDesc desc = detail::Desc(options, &instance);
        return scene->AddRenderFeature(moduleId, type, &desc);
    }

    inline void RemoveFeature(RenderSceneSystem* scene, uint64_t feature)
    {
        if (scene)
            scene->RemoveRenderFeature(feature);
    }

    inline void SetEnabled(RenderSceneSystem* scene, uint64_t feature, bool enabled)
    {
        if (scene)
            scene->SetRenderFeatureEnabled(feature, enabled);
    }

    // XG_RenderFeatureState.
    inline int32_t State(RenderSceneSystem* scene, uint64_t feature)
    {
        return scene ? scene->GetRenderFeatureState(feature) : XG_RenderFeatureUnknown;
    }

    // Reads an instance's whole settings block as S; false when the sizes differ.
    template <class S>
    bool GetSettings(RenderSceneSystem* scene, uint64_t feature, S& settings)
    {
        static_assert(std::is_trivially_copyable_v<S>, "settings are trivially copyable");
        return scene && scene->GetRenderFeatureSettings(feature, &settings, static_cast<uint32_t>(sizeof(S))) == sizeof(S);
    }

    // Replaces an instance's whole settings block (clamped by the renderer).
    template <class S>
    bool SetSettings(RenderSceneSystem* scene, uint64_t feature, const S& settings)
    {
        static_assert(std::is_trivially_copyable_v<S>, "settings are trivially copyable");
        return scene && scene->GetRenderFeatureSettings(feature, nullptr, 0) == sizeof(S)
            && scene->SetRenderFeatureSettings(feature, 0, &settings, static_cast<uint32_t>(sizeof(S)));
    }

    // Finds a setting of an instance's type by name; false when there is none.
    inline bool FindSetting(RenderSceneSystem* scene, uint64_t feature, const char* name, XG_RenderSettingDesc& desc)
    {
        const uint64_t type = scene && name ? scene->GetRenderFeatureType(feature) : 0;
        for (uint32_t i = 0; type != 0; ++i)
        {
            desc = {};
            desc.Size = sizeof(desc);
            if (!scene->GetRenderFeatureTypeSetting(type, i, &desc))
                return false;
            if (desc.Name && std::strcmp(desc.Name, name) == 0)
                return true;
        }
        return false;
    }

    // Sets one setting by name from count floats (an Int or Bool setting takes one value, converted).
    inline bool SetSetting(RenderSceneSystem* scene, uint64_t feature, const char* name, const float* values, uint32_t count)
    {
        XG_RenderSettingDesc desc;
        if (!values || count == 0 || !FindSetting(scene, feature, name, desc))
            return false;
        if (desc.Type == XG_RenderSettingInt || desc.Type == XG_RenderSettingBool)
        {
            const int32_t number = desc.Type == XG_RenderSettingBool ? (values[0] != 0.0f ? 1 : 0) : static_cast<int32_t>(values[0]);
            return scene->SetRenderFeatureSettings(feature, desc.Offset, &number, sizeof(number));
        }
        const uint32_t components = desc.Type == XG_RenderSettingFloat ? 1u : desc.Type == XG_RenderSettingFloat2 ? 2u : desc.Type == XG_RenderSettingFloat3 ? 3u : 4u;
        float buffer[4] = {};
        if (count < components && scene->GetRenderFeatureSettings(feature, nullptr, 0) != 0)
        {
            uint8_t block[256];
            const uint32_t size = scene->GetRenderFeatureSettings(feature, block, sizeof(block));
            if (desc.Offset + components * 4 <= size)
                std::memcpy(buffer, block + desc.Offset, components * 4);
        }
        std::memcpy(buffer, values, (count < components ? count : components) * sizeof(float));
        return scene->SetRenderFeatureSettings(feature, desc.Offset, buffer, components * 4);
    }

    inline bool SetSetting(RenderSceneSystem* scene, uint64_t feature, const char* name, float value)
    {
        return SetSetting(scene, feature, name, &value, 1);
    }
}
