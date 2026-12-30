// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/ExternalFeatures.h"
#include "features/AmbientOcclusion.h"
#include "features/ColorGrading.h"
#include "features/EyeAdaptation.h"
#include "xgLog.h"
#include "xgEnv.h"
#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <initializer_list>
#include "xgPointers.h"

struct XG_RenderSetupContext
{
    struct PassState
    {
        uint32_t Index = 0;
        bool HasColor = false;
        bool HasExecute = false;
        bool Compute = false;
        std::vector<xg::rg::TextureRef> Reads;
        // Compute passes: the versions written with WriteStorage.
        std::vector<xg::rg::TextureRef> Storage;
        xg::rg::TextureRef Written;
        XG_RenderExecuteFn Execute = nullptr;
        void* User = nullptr;
        uint64_t Data = 0;
        // Without Execute: the built-in pass that runs, with its parameters (XGParams[0]). Objects and Own passes got what they run
        // when they were added.
        enum class Builtin : uint8_t { Copy, Downsample, Blur, Upsample, Objects, Own } Kind = Builtin::Copy;
        float Params[4] = {};
    };

    xg::ExternalFeatures* Features = nullptr;
    xg::ExternalFeature* Feature = nullptr;
    const xg::ExternalFeatureType* Type = nullptr;
    xg::rg::ViewSetup* Setup = nullptr;
    xg::RenderResources* Resources = nullptr;
    xg::ViewData* View = nullptr;
    xg::ViewResources* Targets = nullptr;
    xg::ExternalSlots* Slots = nullptr;
    std::vector<PassState> Passes;
    // The instance's settings blended by the zones at the view's camera (empty: its own block).
    std::vector<uint8_t> ViewSettings;
    char Error[256] = {};
};

struct XG_RenderCommandContext
{
    xg::rg::PassContext* Pass = nullptr;
    const xg::RenderResources* Resources = nullptr;
    const std::vector<xg::rg::TextureRef>* Reads = nullptr;
    // Per read: a float texture (its bindless index gets RenderResources::LinearInputBit).
    const std::vector<bool>* LinearReads = nullptr;
    // The pass writes the HDR scene colour format.
    bool Hdr = false;
    bool Bound = false;
    bool Compute = false;
    const std::vector<xg::rg::TextureRef>* Storage = nullptr;
    const std::vector<bool>* LinearStorage = nullptr;
    char Error[256] = {};
};

namespace xg {

    namespace
    {
        constexpr const char* ColorEntry = "xg.View.Color";
        constexpr const char* DepthEntry = "xg.View.Depth";
        constexpr const char* NewPrefix = "new:";
        constexpr size_t NewPrefixLength = 4;
        constexpr uint32_t MaxSlots = 16;
        constexpr uint32_t MaxPassesPerSetup = 64;
        constexpr uint32_t MaxDrawVertices = 3u * 65536u;
        constexpr uint32_t MaxDispatchGroups = 65535u;
        constexpr uint32_t PushConstantBytes = 128;
        constexpr uint32_t AllGaps = (1u << XG_RenderGapCount) - 1u;
        constexpr uint32_t MaxSettings = 32;
        constexpr uint32_t MaxSettingsSize = 256;
        constexpr size_t TypeDescWithoutSettings = offsetof(XG_RenderFeatureTypeDesc, Settings);
        constexpr size_t FeatureDescWithoutSettings = offsetof(XG_RenderFeatureDesc, Settings);
        constexpr size_t TypeInfoWithoutSettings = offsetof(XG_RenderFeatureTypeInfo, SettingCount);
        constexpr size_t TypeDescWithoutIcon = offsetof(XG_RenderFeatureTypeDesc, Icon);
        constexpr size_t TypeInfoWithoutIcon = offsetof(XG_RenderFeatureTypeInfo, Icon);

        uint32_t SettingSize(uint32_t type)
        {
            switch (type)
            {
            case XG_RenderSettingFloat:
            case XG_RenderSettingInt:
            case XG_RenderSettingBool: return 4;
            case XG_RenderSettingFloat2: return 8;
            case XG_RenderSettingFloat3: return 12;
            case XG_RenderSettingFloat4:
            case XG_RenderSettingColor:
            case XG_RenderSettingAsset: return 16;
            }
            return 0;
        }

        void ClampSetting(const ExternalSetting& setting, uint8_t* block)
        {
            if (setting.Type == XG_RenderSettingAsset)
                return;
            uint8_t* value = block + setting.Offset;
            const bool ranged = setting.Min < setting.Max;
            switch (setting.Type)
            {
            case XG_RenderSettingBool:
            {
                int32_t flag = 0;
                std::memcpy(&flag, value, sizeof(flag));
                flag = flag != 0 ? 1 : 0;
                std::memcpy(value, &flag, sizeof(flag));
                return;
            }
            case XG_RenderSettingInt:
            {
                if (!ranged)
                    return;
                int32_t number = 0;
                std::memcpy(&number, value, sizeof(number));
                const double clamped = (std::min)((std::max)(static_cast<double>(number), static_cast<double>(setting.Min)), static_cast<double>(setting.Max));
                number = static_cast<int32_t>(clamped);
                std::memcpy(value, &number, sizeof(number));
                return;
            }
            default:
                break;
            }
            const uint32_t count = SettingSize(setting.Type) / 4;
            for (uint32_t i = 0; i < count; ++i)
            {
                float component = 0.0f;
                std::memcpy(&component, value + i * 4, sizeof(component));
                if (component != component)
                    component = ranged ? setting.Min : 0.0f;
                else if (ranged && setting.Type != XG_RenderSettingColor)
                    component = (std::min)((std::max)(component, setting.Min), setting.Max);
                std::memcpy(value + i * 4, &component, sizeof(component));
            }
        }

        template <size_t N>
        bool Misuse(char (&error)[N], const char* format, ...)
        {
            if (error[0] == '\0')
            {
                va_list args;
                va_start(args, format);
                std::vsnprintf(error, N, format, args);
                va_end(args);
            }
            return false;
        }

        bool IsDepth(rhi::Format format)
        {
            return format == RenderResources::DepthFormat;
        }

        bool HasText(const char* text)
        {
            return text && text[0];
        }

        bool StartsWith(const char* text, const char* prefix)
        {
            return std::strncmp(text, prefix, std::strlen(prefix)) == 0;
        }

        const char* AccessName(uint32_t access)
        {
            switch (access)
            {
            case XG_RenderSlotRead: return "read";
            case XG_RenderSlotWrite: return "write";
            case XG_RenderSlotReadWrite: return "read-write";
            }
            return "?";
        }

        // Checks an entry name for a slot and fills the binding; error gets the reason.
        bool ParseBinding(const ExternalSlot& slot, const char* entry, ExternalBinding& binding, char (&error)[256])
        {
            if (!HasText(entry))
                return Misuse(error, "slot \"%s\" has no entry", slot.Name.c_str());
            binding = {};
            if (std::strcmp(entry, ColorEntry) == 0 || std::strcmp(entry, DepthEntry) == 0)
            {
                const bool depth = std::strcmp(entry, DepthEntry) == 0;
                if ((depth && slot.Format != XG_RenderFormatAny && slot.Format != XG_RenderFormatDepth) || (!depth && slot.Format == XG_RenderFormatDepth))
                    return Misuse(error, "slot \"%s\" takes %s textures, %s isn't one", slot.Name.c_str(), depth ? "colour" : "depth", entry);
                binding.Target = depth ? ExternalBinding::Kind::ViewDepth : ExternalBinding::Kind::ViewColor;
                return true;
            }
            binding.Target = ExternalBinding::Kind::Entry;
            if (StartsWith(entry, NewPrefix))
            {
                if (slot.Access != XG_RenderSlotWrite)
                    return Misuse(error, "slot \"%s\" is %s; only write slots bind to new entries (%s)", slot.Name.c_str(), AccessName(slot.Access), entry);
                binding.Creates = true;
                entry += NewPrefixLength;
            }
            if (!HasText(entry) || (StartsWith(entry, "xg.") && std::strcmp(entry, ExposureEntry) != 0 && std::strcmp(entry, AmbientOcclusionEntry) != 0
                && std::strcmp(entry, VelocityEntry) != 0))
                return Misuse(error,
                    "slot \"%s\": \"%s\" isn't an entry a feature can use (xg.View.Color, xg.View.Depth, xg.View.Exposure, xg.View.AmbientOcclusion, xg.View.Velocity, new:<name> or <name>)",
                    slot.Name.c_str(), entry ? entry : "");
            if (std::strcmp(entry, VelocityEntry) == 0 && slot.Access != XG_RenderSlotRead)
                return Misuse(error, "slot \"%s\" is %s; %s can only be read", slot.Name.c_str(), AccessName(slot.Access), VelocityEntry);
            binding.Entry = entry;
            return true;
        }

        void SizeOf(const rg::TextureResource& texture, uint32_t& width, uint32_t& height)
        {
            if (texture.Imported)
            {
                width = texture.Width;
                height = texture.Height;
            }
            else
            {
                width = texture.Info.Width;
                height = texture.Info.Height;
            }
        }

        // A texture version the setup may use: it exists, is the latest version and isn't a surface.
        bool CheckLatest(XG_RenderSetupContext* context, XG_RenderTexture texture, const char* call)
        {
            const auto& textures = context->Setup->Graph.TextureResources();
            if (texture.Index >= textures.size())
                return Misuse(context->Error, "%s: unknown texture %u", call, texture.Index);
            const rg::TextureResource& resource = textures[texture.Index];
            if (resource.Surface)
                return Misuse(context->Error, "%s: \"%s\" is a window surface", call, resource.Name.c_str());
            if (texture.Version != resource.LatestVersion)
                return Misuse(context->Error, "%s: version %u of \"%s\" is stale (version %u is current)", call, texture.Version, resource.Name.c_str(),
                    resource.LatestVersion);
            return true;
        }

        XG_RenderSetupContext::PassState* PassOf(XG_RenderSetupContext* context, uint32_t pass, const char* call)
        {
            if (pass >= context->Passes.size())
            {
                Misuse(context->Error, "%s: unknown pass %u", call, pass);
                return nullptr;
            }
            return &context->Passes[pass];
        }

        bool Uses(const XG_RenderSetupContext::PassState& pass, uint32_t texture)
        {
            if (pass.HasColor && pass.Written.Index == texture)
                return true;
            for (const rg::TextureRef& read : pass.Reads)
                if (read.Index == texture)
                    return true;
            for (const rg::TextureRef& written : pass.Storage)
                if (written.Index == texture)
                    return true;
            return false;
        }

        // The texture reference a binding names in this view, or null when the entry hasn't been published.
        rg::TextureRef* EntryOf(ViewResources& targets, ExternalSlots& slots, const ExternalBinding& binding)
        {
            switch (binding.Target)
            {
            case ExternalBinding::Kind::ViewColor: return targets.Color ? &targets.Color : nullptr;
            case ExternalBinding::Kind::ViewDepth: return targets.Depth ? &targets.Depth : nullptr;
            case ExternalBinding::Kind::Entry:
                for (auto& entry : slots.Entries)
                    if (entry.first == binding.Entry)
                        return &entry.second;
                return nullptr;
            }
            return nullptr;
        }

        bool FormatMatches(XG_RenderSetupContext* context, const ExternalSlot& slot, XG_RenderTexture texture, const char* call)
        {
            const rg::TextureResource& resource = context->Setup->Graph.TextureResources()[texture.Index];
            const bool depth = IsDepth(resource.Info.Format);
            const bool hdr = resource.Info.Format == RenderResources::SceneColorFormat;
            if ((slot.Format == XG_RenderFormatColor || slot.Format == XG_RenderFormatHDR || slot.Format == XG_RenderFormatLDR) && depth)
                return Misuse(context->Error, "%s: slot \"%s\" takes colour textures, \"%s\" is depth", call, slot.Name.c_str(), resource.Name.c_str());
            if (slot.Format == XG_RenderFormatDepth && !depth)
                return Misuse(context->Error, "%s: slot \"%s\" takes depth textures, \"%s\" is colour", call, slot.Name.c_str(), resource.Name.c_str());
            if (slot.Format == XG_RenderFormatHDR && !hdr)
                return Misuse(context->Error, "%s: slot \"%s\" takes HDR colour, \"%s\" isn't (place the feature before the output transform: AfterOpaque or BeforePost)",
                    call, slot.Name.c_str(), resource.Name.c_str());
            if (slot.Format == XG_RenderFormatLDR && hdr)
                return Misuse(context->Error, "%s: slot \"%s\" takes sRGB colour, \"%s\" is HDR (place the feature after the output transform: AfterPost or Overlay)",
                    call, slot.Name.c_str(), resource.Name.c_str());
            return true;
        }

        const ExternalSlot* SlotAt(XG_RenderSetupContext* context, uint32_t slot, const char* call)
        {
            if (slot >= context->Type->Slots.size())
            {
                Misuse(context->Error, "%s: the type has no slot %u", call, slot);
                return nullptr;
            }
            return &context->Type->Slots[slot];
        }

        int32_t SetupGetView(XG_RenderSetupContext* context, XG_RenderViewInfo* view)
        {
            if (!view || view->Size < sizeof(XG_RenderViewInfo))
                return Misuse(context->Error, "GetView: view->Size must be at least %u", static_cast<uint32_t>(sizeof(XG_RenderViewInfo)));
            const RenderViewState& state = *context->View->View;
            view->Kind = rg::ViewKindBit(context->View->Kind);
            view->Width = state.Width;
            view->Height = state.Height;
            view->ViewId = state.Id;
            view->Frame = context->Features->Frame();
            std::memcpy(view->ViewProjection, context->View->ViewProjection, sizeof(view->ViewProjection));
            return 1;
        }

        XG_RenderTexture SetupGet(XG_RenderSetupContext* context, uint32_t slot)
        {
            constexpr XG_RenderTexture none = { UINT32_MAX, 0 };
            if (!SlotAt(context, slot, "Get"))
                return none;
            const rg::TextureRef* ref = EntryOf(*context->Targets, *context->Slots, context->Feature->Bindings[slot]);
            if (!ref || !*ref)
                return none;
            return { ref->Index, ref->Version };
        }

        int32_t SetupSet(XG_RenderSetupContext* context, uint32_t slot, XG_RenderTexture texture)
        {
            const ExternalSlot* desc = SlotAt(context, slot, "Set");
            if (!desc)
                return 0;
            if ((desc->Access & XG_RenderSlotWrite) == 0)
                return Misuse(context->Error, "Set: slot \"%s\" is read-only", desc->Name.c_str());
            if (!CheckLatest(context, texture, "Set") || !FormatMatches(context, *desc, texture, "Set"))
                return 0;
            const ExternalBinding& binding = context->Feature->Bindings[slot];
            rg::TextureRef* ref = EntryOf(*context->Targets, *context->Slots, binding);
            if (binding.Target != ExternalBinding::Kind::Entry)
            {
                if (!ref || ref->Index != texture.Index)
                    return Misuse(context->Error, "Set: slot \"%s\" (%s) takes newer versions of the view's own texture only", desc->Name.c_str(),
                        binding.Target == ExternalBinding::Kind::ViewColor ? ColorEntry : DepthEntry);
            }
            else if (binding.Entry == AmbientOcclusionEntry)
            {
                const rg::TextureResource& resource = context->Setup->Graph.TextureResources()[texture.Index];
                uint32_t width = 0, height = 0;
                SizeOf(resource, width, height);
                if (IsDepth(resource.Info.Format) || width != context->View->View->Width || height != context->View->View->Height)
                    return Misuse(context->Error, "Set: slot \"%s\" (%s) takes a colour texture of the view's size", desc->Name.c_str(), AmbientOcclusionEntry);
            }
            if (binding.Target == ExternalBinding::Kind::Entry && !ref)
            {
                if (!binding.Creates)
                    return Misuse(context->Error, "Set: slot \"%s\" writes \"%s\", which nothing published before it", desc->Name.c_str(), binding.Entry.c_str());
                context->Slots->Entries.emplace_back(binding.Entry, rg::TextureRef{});
                ref = &context->Slots->Entries.back().second;
            }
            *ref = { texture.Index, texture.Version };
            return 1;
        }

        bool ResolveTexture(XG_RenderSetupContext* context, const XG_RenderTextureDesc* desc, const char* call, rg::TextureInfo& info)
        {
            if (!desc || desc->Size < sizeof(XG_RenderTextureDesc))
                return Misuse(context->Error, "%s: desc->Size must be at least %u", call, static_cast<uint32_t>(sizeof(XG_RenderTextureDesc))) != 0;
            if (desc->Format != 0 && desc->Format != XG_RenderFormatHDR)
                return Misuse(context->Error, "%s: only format 0 (the view colour format) and XG_RenderFormatHDR are supported", call) != 0;
            const RenderViewState& view = *context->View->View;
            uint32_t width = desc->Width;
            uint32_t height = desc->Height;
            if (width == 0 || height == 0)
            {
                const float scale = desc->Scale > 0.0f ? desc->Scale : 1.0f;
                width = (std::max)(1u, static_cast<uint32_t>(static_cast<float>(view.Width) * scale + 0.5f));
                height = (std::max)(1u, static_cast<uint32_t>(static_cast<float>(view.Height) * scale + 0.5f));
            }
            if (width > 16384 || height > 16384)
                return Misuse(context->Error, "%s: %ux%u is too large", call, width, height) != 0;
            info.Name = desc->Name && desc->Name[0] ? desc->Name : "Feature Texture";
            info.Size = rg::SizeMode::Absolute;
            info.Width = width;
            info.Height = height;
            const bool hdr = desc->Format == XG_RenderFormatHDR || (context->Targets->Color
                && context->Setup->Graph.TextureResources()[context->Targets->Color.Index].Info.Format == RenderResources::SceneColorFormat);
            info.Format = hdr ? RenderResources::SceneColorFormat : RenderResources::ViewColorFormat;
            info.TargetFormat = hdr ? rhi::Format::Unknown : RenderResources::ViewTargetFormat;
            return true;
        }

        XG_RenderTexture SetupCreateTexture(XG_RenderSetupContext* context, const XG_RenderTextureDesc* desc)
        {
            rg::TextureInfo info;
            if (!ResolveTexture(context, desc, "CreateTexture", info))
                return { UINT32_MAX, 0 };
            const rg::TextureRef ref = context->Setup->Graph.CreateTexture(info);
            return { ref.Index, ref.Version };
        }

        uint64_t HistoryKey(uint64_t feature, uint64_t view, const char* name)
        {
            uint64_t hash = 1469598103934665603ull;
            auto mix = [&hash](const void* data, size_t size) {
                const uint8_t* bytes = static_cast<const uint8_t*>(data);
                for (size_t i = 0; i < size; ++i)
                    hash = (hash ^ bytes[i]) * 1099511628211ull;
            };
            mix(&feature, sizeof(feature));
            mix(&view, sizeof(view));
            mix(name, std::strlen(name));
            return hash;
        }

        int32_t SetupGetHistory(XG_RenderSetupContext* context, const XG_RenderTextureDesc* desc, XG_RenderTexture* current, XG_RenderTexture* previous)
        {
            if (!current || !previous)
                return Misuse(context->Error, "GetHistory: current and previous are required");
            *current = { UINT32_MAX, 0 };
            *previous = { UINT32_MAX, 0 };
            if (!context->Resources->History)
                return Misuse(context->Error, "GetHistory: history textures are unavailable");
            if (desc && desc->Size >= sizeof(XG_RenderTextureDesc) && (!desc->Name || !desc->Name[0]))
                return Misuse(context->Error, "GetHistory: desc->Name is required (it keys the history)");
            rg::TextureInfo info;
            if (!ResolveTexture(context, desc, "GetHistory", info))
                return 0;
            rhi::TextureDesc texture;
            texture.Width = info.Width;
            texture.Height = info.Height;
            texture.Format = info.Format;
            texture.TargetFormat = info.TargetFormat;
            texture.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::ColorTarget;
            char name[192];
            std::snprintf(name, sizeof(name), "%s.%s", context->Feature->Key.c_str(), desc->Name);
            texture.DebugName = name;
            rg::HistoryStore::Pair pair;
            if (!context->Resources->History->Acquire(HistoryKey(context->Feature->Id, context->View->View->Id, desc->Name), texture, pair))
                return Misuse(context->Error, "GetHistory: \"%s\" (%ux%u) couldn't be created", desc->Name, info.Width, info.Height);
            rg::RenderGraph& graph = context->Setup->Graph;
            const rg::TextureRef now = graph.ImportTexture(name, pair.Current, info.Width, info.Height, info.Format, pair.CurrentState,
                rhi::TextureState::ShaderRead, info.TargetFormat);
            *current = { now.Index, now.Version };
            if (pair.PreviousValid)
            {
                char label[208];
                std::snprintf(label, sizeof(label), "%s (Previous)", name);
                const rg::TextureRef before = graph.ImportTexture(label, pair.Previous, info.Width, info.Height, info.Format, rhi::TextureState::ShaderRead,
                    rhi::TextureState::ShaderRead, info.TargetFormat);
                *previous = { before.Index, before.Version };
            }
            return 1;
        }

        uint32_t AddPassOfType(XG_RenderSetupContext* context, const char* name, rg::PassType type, const char* call)
        {
            if (context->Passes.size() >= MaxPassesPerSetup)
            {
                Misuse(context->Error, "%s: more than %u passes in one setup", call, MaxPassesPerSetup);
                return UINT32_MAX;
            }
            char full[192];
            std::snprintf(full, sizeof(full), "%s.%s", context->Feature->Key.c_str(), name && name[0] ? name : "Pass");
            rg::PassBuilder pass = context->Setup->Graph.AddPass(full, type);
            pass.SetGroup(context->View->Group);
            pass.SetOwner(context->Feature->Owner);
            const xg::ExternalFeatureType* featureType = context->Type;
            const std::string& label = !context->Feature->Name.empty() ? context->Feature->Name
                : featureType && !featureType->DisplayName.empty() ? featureType->DisplayName : context->Feature->Key;
            pass.SetFeature(label.c_str(), context->Feature->Id);
            XG_RenderSetupContext::PassState state;
            state.Index = pass.Index();
            state.Compute = type == rg::PassType::Compute;
            context->Passes.push_back(state);
            return static_cast<uint32_t>(context->Passes.size() - 1);
        }

        uint32_t SetupAddPass(XG_RenderSetupContext* context, const char* name)
        {
            return AddPassOfType(context, name, rg::PassType::Raster, "AddPass");
        }

        uint32_t SetupAddComputePass(XG_RenderSetupContext* context, const char* name)
        {
            return AddPassOfType(context, name, rg::PassType::Compute, "AddComputePass");
        }

        XG_RenderTexture SetupWriteStorage(XG_RenderSetupContext* context, uint32_t pass, XG_RenderTexture texture, uint32_t load)
        {
            constexpr XG_RenderTexture none = { UINT32_MAX, 0 };
            XG_RenderSetupContext::PassState* state = PassOf(context, pass, "WriteStorage");
            if (!state || !CheckLatest(context, texture, "WriteStorage"))
                return none;
            const rg::TextureResource& resource = context->Setup->Graph.TextureResources()[texture.Index];
            if (!state->Compute)
                return Misuse(context->Error, "WriteStorage: pass %u is a raster pass (AddComputePass makes compute passes)", pass), none;
            if (IsDepth(resource.Info.Format))
                return Misuse(context->Error, "WriteStorage: \"%s\" is a depth texture", resource.Name.c_str()), none;
            if (resource.Imported)
                return Misuse(context->Error, "WriteStorage: \"%s\" isn't a transient texture (write one and Copy it)", resource.Name.c_str()), none;
            if (Uses(*state, texture.Index))
                return Misuse(context->Error, "WriteStorage: the pass already uses \"%s\"", resource.Name.c_str()), none;
            if (load > XG_RenderDontCare)
                return Misuse(context->Error, "WriteStorage: invalid load %u", load), none;
            if (load == XG_RenderLoad && texture.Version == 0)
                return Misuse(context->Error, "WriteStorage: loads \"%s\" before anything wrote it", resource.Name.c_str()), none;
            const rg::TextureRef written = context->Setup->Graph.EditPass(state->Index).WriteStorage({ texture.Index, texture.Version },
                load == XG_RenderLoad ? rhi::LoadOp::Load : rhi::LoadOp::DontCare);
            state->Storage.push_back(written);
            return { written.Index, written.Version };
        }

        int32_t SetupRead(XG_RenderSetupContext* context, uint32_t pass, XG_RenderTexture texture)
        {
            XG_RenderSetupContext::PassState* state = PassOf(context, pass, "Read");
            if (!state || !CheckLatest(context, texture, "Read"))
                return 0;
            const rg::TextureResource& resource = context->Setup->Graph.TextureResources()[texture.Index];
            if (IsDepth(resource.Info.Format))
                return Misuse(context->Error, "Read: depth textures can't be read by feature passes yet");
            if (texture.Version == 0 && !resource.Imported)
                return Misuse(context->Error, "Read: \"%s\" hasn't been written yet", resource.Name.c_str());
            if (Uses(*state, texture.Index))
                return Misuse(context->Error, "Read: the pass already uses \"%s\"", resource.Name.c_str());
            state->Reads.push_back({ texture.Index, texture.Version });
            context->Setup->Graph.EditPass(state->Index).Read(state->Reads.back());
            return 1;
        }

        XG_RenderTexture SetupWriteColor(XG_RenderSetupContext* context, uint32_t pass, XG_RenderTexture texture, uint32_t load, const float* clear)
        {
            constexpr XG_RenderTexture none = { UINT32_MAX, 0 };
            XG_RenderSetupContext::PassState* state = PassOf(context, pass, "WriteColor");
            if (!state || !CheckLatest(context, texture, "WriteColor"))
                return none;
            const rg::TextureResource& resource = context->Setup->Graph.TextureResources()[texture.Index];
            if (state->Compute)
                return Misuse(context->Error, "WriteColor: pass %u is a compute pass (it writes with WriteStorage)", pass), none;
            if (state->HasColor)
                return Misuse(context->Error, "WriteColor: the pass already writes a colour texture"), none;
            if (IsDepth(resource.Info.Format))
                return Misuse(context->Error, "WriteColor: \"%s\" is a depth texture", resource.Name.c_str()), none;
            if (Uses(*state, texture.Index))
                return Misuse(context->Error, "WriteColor: the pass also reads \"%s\"", resource.Name.c_str()), none;
            if (load > XG_RenderDontCare || (load == XG_RenderClear && !clear))
                return Misuse(context->Error, "WriteColor: invalid load %u (Clear needs clear values)", load), none;
            if (load == XG_RenderLoad && texture.Version == 0 && !resource.Imported)
                return Misuse(context->Error, "WriteColor: loads \"%s\" before anything wrote it", resource.Name.c_str()), none;
            const rhi::LoadOp op = load == XG_RenderLoad ? rhi::LoadOp::Load : load == XG_RenderClear ? rhi::LoadOp::Clear : rhi::LoadOp::DontCare;
            const rg::TextureRef written = context->Setup->Graph.EditPass(state->Index).WriteColor({ texture.Index, texture.Version }, op, clear);
            state->Written = written;
            state->HasColor = true;
            return { written.Index, written.Version };
        }

        int32_t SetupSetExecute(XG_RenderSetupContext* context, uint32_t pass, XG_RenderExecuteFn execute, void* user, uint64_t data)
        {
            XG_RenderSetupContext::PassState* state = PassOf(context, pass, "SetExecute");
            if (!state)
                return 0;
            if (!execute)
                return Misuse(context->Error, "SetExecute: no callback");
            state->Execute = execute;
            state->User = user;
            state->Data = data;
            state->HasExecute = true;
            return 1;
        }

        XG_RenderTexture SetupCopy(XG_RenderSetupContext* context, const char* name, XG_RenderTexture source, XG_RenderTexture destination)
        {
            constexpr XG_RenderTexture none = { UINT32_MAX, 0 };
            if (!context->Resources->CopyPipeline)
                return Misuse(context->Error, "Copy: the copy pipeline is unavailable"), none;
            if (!CheckLatest(context, source, "Copy") || !CheckLatest(context, destination, "Copy"))
                return none;
            const auto& textures = context->Setup->Graph.TextureResources();
            const rg::TextureResource& from = textures[source.Index];
            const rg::TextureResource& to = textures[destination.Index];
            if (source.Index == destination.Index)
                return Misuse(context->Error, "Copy: source and destination are the same texture"), none;
            if (IsDepth(from.Info.Format) || IsDepth(to.Info.Format))
                return Misuse(context->Error, "Copy: depth textures can't be copied yet"), none;
            if (source.Version == 0 && !from.Imported)
                return Misuse(context->Error, "Copy: \"%s\" hasn't been written yet", from.Name.c_str()), none;
            uint32_t fromWidth = 0, fromHeight = 0, toWidth = 0, toHeight = 0;
            SizeOf(from, fromWidth, fromHeight);
            SizeOf(to, toWidth, toHeight);
            if (fromWidth != toWidth || fromHeight != toHeight)
                return Misuse(context->Error, "Copy: \"%s\" is %ux%u, \"%s\" %ux%u", from.Name.c_str(), fromWidth, fromHeight, to.Name.c_str(), toWidth, toHeight), none;
            const uint32_t index = SetupAddPass(context, name && name[0] ? name : "Copy");
            if (index == UINT32_MAX)
                return none;
            XG_RenderSetupContext::PassState& state = context->Passes[index];
            state.Reads.push_back({ source.Index, source.Version });
            rg::PassBuilder pass = context->Setup->Graph.EditPass(state.Index);
            pass.Read(state.Reads.back());
            state.Written = pass.WriteColor({ destination.Index, destination.Version }, rhi::LoadOp::DontCare);
            state.HasColor = true;
            state.HasExecute = true;
            state.Execute = nullptr;
            return { state.Written.Index, state.Written.Version };
        }

        // A source a built-in filter may read: the latest version, a colour texture, already written.
        const rg::TextureResource* FilterSource(XG_RenderSetupContext* context, XG_RenderTexture texture, const char* call)
        {
            if (!CheckLatest(context, texture, call))
                return nullptr;
            const rg::TextureResource& resource = context->Setup->Graph.TextureResources()[texture.Index];
            if (IsDepth(resource.Info.Format))
                return Misuse(context->Error, "%s: \"%s\" is a depth texture", call, resource.Name.c_str()), nullptr;
            if (texture.Version == 0 && !resource.Imported)
                return Misuse(context->Error, "%s: \"%s\" hasn't been written yet", call, resource.Name.c_str()), nullptr;
            return &resource;
        }

        // A transient texture in the format class of like (HDR or sRGB colour).
        rg::TextureRef CreateLike(XG_RenderSetupContext* context, const char* name, const rg::TextureResource& like, uint32_t width, uint32_t height)
        {
            rg::TextureInfo info;
            info.Name = name;
            info.Size = rg::SizeMode::Absolute;
            info.Width = width;
            info.Height = height;
            const bool hdr = like.Info.Format == RenderResources::SceneColorFormat;
            info.Format = hdr ? RenderResources::SceneColorFormat : RenderResources::ViewColorFormat;
            info.TargetFormat = hdr ? rhi::Format::Unknown : RenderResources::ViewTargetFormat;
            return context->Setup->Graph.CreateTexture(info);
        }

        bool FilterPipelinesReady(XG_RenderSetupContext* context, const rhi::PipelineHandle (&pipelines)[2], const char* call)
        {
            if (pipelines[0] && pipelines[1])
                return true;
            Misuse(context->Error, "%s: the filter pipeline is unavailable", call);
            return false;
        }

        rg::TextureRef AddFilterPass(XG_RenderSetupContext* context, const char* name, XG_RenderSetupContext::PassState::Builtin kind,
            std::initializer_list<XG_RenderTexture> reads, rg::TextureRef target, const float (&params)[4])
        {
            const uint32_t index = SetupAddPass(context, name);
            if (index == UINT32_MAX)
                return {};
            XG_RenderSetupContext::PassState& state = context->Passes[index];
            rg::PassBuilder pass = context->Setup->Graph.EditPass(state.Index);
            for (const XG_RenderTexture& read : reads)
            {
                state.Reads.push_back({ read.Index, read.Version });
                pass.Read(state.Reads.back());
            }
            state.Written = pass.WriteColor(target, rhi::LoadOp::DontCare);
            state.HasColor = true;
            state.HasExecute = true;
            state.Execute = nullptr;
            state.Kind = kind;
            std::memcpy(state.Params, params, sizeof(params));
            return state.Written;
        }

        const char* FilterName(const char* name, const char* fallback)
        {
            return name && name[0] ? name : fallback;
        }

        XG_RenderTexture SetupDownsample(XG_RenderSetupContext* context, const char* name, XG_RenderTexture source)
        {
            constexpr XG_RenderTexture none = { UINT32_MAX, 0 };
            if (!FilterPipelinesReady(context, context->Resources->DownsamplePipeline, "Downsample"))
                return none;
            const rg::TextureResource* from = FilterSource(context, source, "Downsample");
            if (!from)
                return none;
            uint32_t width = 0, height = 0;
            SizeOf(*from, width, height);
            const float params[4] = { 1.0f / static_cast<float>((std::max)(width, 1u)), 1.0f / static_cast<float>((std::max)(height, 1u)), 0.0f, 0.0f };
            const char* label = FilterName(name, "Downsample");
            const rg::TextureRef target = CreateLike(context, label, *from, (std::max)(1u, (width + 1) / 2), (std::max)(1u, (height + 1) / 2));
            const rg::TextureRef written = AddFilterPass(context, label, XG_RenderSetupContext::PassState::Builtin::Downsample, { source }, target, params);
            return written ? XG_RenderTexture{ written.Index, written.Version } : none;
        }

        XG_RenderTexture SetupBlur(XG_RenderSetupContext* context, const char* name, XG_RenderTexture source, float radius)
        {
            constexpr XG_RenderTexture none = { UINT32_MAX, 0 };
            if (!FilterPipelinesReady(context, context->Resources->BlurPipeline, "Blur"))
                return none;
            if (!(radius >= 0.0f && radius <= 64.0f))
                return Misuse(context->Error, "Blur: radius %g is outside 0..64", static_cast<double>(radius)), none;
            const rg::TextureResource* from = FilterSource(context, source, "Blur");
            if (!from)
                return none;
            uint32_t width = 0, height = 0;
            SizeOf(*from, width, height);
            const char* label = FilterName(name, "Blur");
            char horizontal[160];
            std::snprintf(horizontal, sizeof(horizontal), "%s H", label);
            char vertical[160];
            std::snprintf(vertical, sizeof(vertical), "%s V", label);
            const rg::TextureResource like = *from;
            const float paramsX[4] = { 1.0f / static_cast<float>((std::max)(width, 1u)), 0.0f, radius, 0.0f };
            const rg::TextureRef middle = AddFilterPass(context, horizontal, XG_RenderSetupContext::PassState::Builtin::Blur, { source },
                CreateLike(context, horizontal, like, width, height), paramsX);
            if (!middle)
                return none;
            const float paramsY[4] = { 0.0f, 1.0f / static_cast<float>((std::max)(height, 1u)), radius, 0.0f };
            const rg::TextureRef written = AddFilterPass(context, vertical, XG_RenderSetupContext::PassState::Builtin::Blur, { { middle.Index, middle.Version } },
                CreateLike(context, label, like, width, height), paramsY);
            return written ? XG_RenderTexture{ written.Index, written.Version } : none;
        }

        XG_RenderTexture SetupUpsample(XG_RenderSetupContext* context, const char* name, XG_RenderTexture source, XG_RenderTexture base, float weight)
        {
            constexpr XG_RenderTexture none = { UINT32_MAX, 0 };
            if (!FilterPipelinesReady(context, context->Resources->UpsamplePipeline, "Upsample"))
                return none;
            const rg::TextureResource* from = FilterSource(context, source, "Upsample");
            const rg::TextureResource* onto = from ? FilterSource(context, base, "Upsample") : nullptr;
            if (!from || !onto)
                return none;
            if (source.Index == base.Index)
                return Misuse(context->Error, "Upsample: source and base are the same texture"), none;
            uint32_t width = 0, height = 0, baseWidth = 0, baseHeight = 0;
            SizeOf(*from, width, height);
            SizeOf(*onto, baseWidth, baseHeight);
            const float params[4] = { 1.0f / static_cast<float>((std::max)(width, 1u)), 1.0f / static_cast<float>((std::max)(height, 1u)), weight, 0.0f };
            const char* label = FilterName(name, "Upsample");
            const rg::TextureRef target = CreateLike(context, label, *onto, baseWidth, baseHeight);
            const rg::TextureRef written = AddFilterPass(context, label, XG_RenderSetupContext::PassState::Builtin::Upsample, { source, base }, target, params);
            return written ? XG_RenderTexture{ written.Index, written.Version } : none;
        }

        XG_RenderTexture SetupDrawObjects(XG_RenderSetupContext* context, const char* name, const XG_RenderDrawObjectsDesc* desc, XG_RenderTexture* depth)
        {
            constexpr XG_RenderTexture none = { UINT32_MAX, 0 };
            if (depth)
                *depth = none;
            if (!desc || desc->Size < sizeof(XG_RenderDrawObjectsDesc))
                return Misuse(context->Error, "DrawObjects: desc->Size must be at least %u", static_cast<uint32_t>(sizeof(XG_RenderDrawObjectsDesc))), none;
            if (!depth)
                return Misuse(context->Error, "DrawObjects: no depth result"), none;
            if (!context->Resources->LitPipeline)
                return Misuse(context->Error, "DrawObjects: the scene pipelines are unavailable"), none;
            if ((desc->Flags & ~static_cast<uint32_t>(XG_RenderDrawObjectsSelected | XG_RenderDrawObjectsClear)) != 0)
                return Misuse(context->Error, "DrawObjects: unknown flags 0x%x", desc->Flags), none;
            const bool clear = (desc->Flags & XG_RenderDrawObjectsClear) != 0;
            const bool makeDepth = clear && desc->Depth.Index == UINT32_MAX;
            if (!CheckLatest(context, desc->Color, "DrawObjects") || (!makeDepth && !CheckLatest(context, desc->Depth, "DrawObjects")))
                return none;
            XG_RenderTexture depthIn = desc->Depth;
            if (makeDepth)
            {
                const rg::TextureResource& source = context->Setup->Graph.TextureResources()[desc->Color.Index];
                rg::TextureInfo info;
                info.Name = "Draw Objects Depth";
                info.Size = rg::SizeMode::Absolute;
                info.Width = source.Info.Width;
                info.Height = source.Info.Height;
                info.Format = RenderResources::DepthFormat;
                const rg::TextureRef made = context->Setup->Graph.CreateTexture(info);
                depthIn = { made.Index, made.Version };
            }
            const auto& textures = context->Setup->Graph.TextureResources();
            const rg::TextureResource& color = textures[desc->Color.Index];
            const rg::TextureResource& target = textures[depthIn.Index];
            if (color.Info.Format != RenderResources::SceneColorFormat)
                return Misuse(context->Error, clear ? "DrawObjects: \"%s\" isn't a float texture (CreateTexture with XG_RenderFormatHDR)"
                    : "DrawObjects: \"%s\" isn't the HDR view colour (place the feature before the output transform: AfterOpaque or BeforePost)",
                    color.Name.c_str()), none;
            if (!IsDepth(target.Info.Format))
                return Misuse(context->Error, "DrawObjects: \"%s\" isn't a depth texture", target.Name.c_str()), none;
            if (!clear && ((desc->Color.Version == 0 && !color.Imported) || (depthIn.Version == 0 && !target.Imported)))
                return Misuse(context->Error, "DrawObjects: loads a texture before anything wrote it"), none;
            if (desc->Material != 0)
            {
                const RenderMaterial* material = context->Resources->FindMaterial(desc->Material);
                if (!material)
                    return Misuse(context->Error, "DrawObjects: unknown material %llu", static_cast<unsigned long long>(desc->Material)), none;
                const RenderShader* shader = material->Shader != 0 ? context->Resources->FindShader(material->Shader) : nullptr;
                if (material->Shader != 0 && (!shader || !shader->Forward) && !context->Resources->ShaderPending(material->Shader))
                    return Misuse(context->Error, "DrawObjects: material %llu has no forward shader", static_cast<unsigned long long>(desc->Material)), none;
            }
            const uint32_t index = AddPassOfType(context, FilterName(name, "Draw Objects"), rg::PassType::Raster, "DrawObjects");
            if (index == UINT32_MAX)
                return none;
            XG_RenderSetupContext::PassState& state = context->Passes[index];
            rg::TextureRef writtenColor = { desc->Color.Index, desc->Color.Version };
            rg::TextureRef writtenDepth = { depthIn.Index, depthIn.Version };
            rg::PassBuilder builder = context->Setup->Graph.EditPass(state.Index);
            DeclareObjectDraws(*context->Setup, builder, *context->Resources, writtenColor, writtenDepth, desc->Tags, desc->Material, desc->Flags);
            state.Written = writtenColor;
            state.HasColor = true;
            state.HasExecute = true;
            state.Kind = XG_RenderSetupContext::PassState::Builtin::Objects;
            *depth = { writtenDepth.Index, writtenDepth.Version };
            return { writtenColor.Index, writtenColor.Version };
        }

        const void* SetupGetSettings(XG_RenderSetupContext* context, uint32_t* size)
        {
            const std::vector<uint8_t>& settings = context->ViewSettings.empty() ? context->Feature->Settings : context->ViewSettings;
            if (size)
                *size = static_cast<uint32_t>(settings.size());
            return settings.empty() ? nullptr : settings.data();
        }

        const XG_RenderSetupApi _setupApi = {
            sizeof(XG_RenderSetupApi), 0,
            &SetupGetView, &SetupGet, &SetupSet, &SetupCreateTexture, &SetupAddPass, &SetupRead, &SetupWriteColor, &SetupSetExecute, &SetupCopy,
            &SetupGetSettings, &SetupDownsample, &SetupBlur, &SetupUpsample, &SetupAddComputePass, &SetupWriteStorage, &SetupDrawObjects, &SetupGetHistory,
        };

        int32_t CommandBindShader(XG_RenderCommandContext* context, uint64_t shaderId)
        {
            const RenderShader* shader = context->Resources->FindPassShader(shaderId);
            if (context->Compute)
            {
                if (!shader || !shader->Compute)
                    return Misuse(context->Error, "BindShader: %llu is not a compute pass shader (//@pass compute)", static_cast<unsigned long long>(shaderId));
                context->Pass->Commands().BindPipeline(shader->Compute);
                context->Bound = true;
                return 1;
            }
            if (!shader || !shader->Fullscreen)
                return Misuse(context->Error, "BindShader: %llu is not a fullscreen pass shader (//@pass fullscreen)", static_cast<unsigned long long>(shaderId));
            context->Pass->Commands().BindPipeline(shader->PassPipeline(context->Hdr));
            context->Bound = true;
            return 1;
        }

        int32_t CommandPushConstants(XG_RenderCommandContext* context, const void* data, uint32_t size)
        {
            if (!data || size == 0 || size > PushConstantBytes || size % 4 != 0)
                return Misuse(context->Error, "PushConstants: %u bytes (1 to %u, a multiple of 4)", size, PushConstantBytes);
            context->Pass->Commands().PushConstants(data, size);
            return 1;
        }

        int32_t CommandDraw(XG_RenderCommandContext* context, uint32_t vertexCount)
        {
            if (context->Compute)
                return Misuse(context->Error, "Draw: a compute pass dispatches");
            if (!context->Bound)
                return Misuse(context->Error, "Draw: no shader bound");
            if (vertexCount == 0 || vertexCount > MaxDrawVertices)
                return Misuse(context->Error, "Draw: %u vertices", vertexCount);
            context->Pass->Commands().Draw(vertexCount);
            return 1;
        }

        uint32_t CommandTextureIndex(XG_RenderCommandContext* context, XG_RenderTexture texture)
        {
            const std::vector<rg::TextureRef>& reads = *context->Reads;
            for (size_t i = 0; i < reads.size(); ++i)
                if (reads[i].Index == texture.Index && reads[i].Version == texture.Version)
                    return context->Pass->BindlessIndex(reads[i]) | ((*context->LinearReads)[i] ? RenderResources::LinearInputBit : 0u);
            return UINT32_MAX;
        }

        int32_t CommandGetTargetSize(XG_RenderCommandContext* context, uint32_t* width, uint32_t* height)
        {
            if (width)
                *width = context->Pass->Width();
            if (height)
                *height = context->Pass->Height();
            return 1;
        }

        int32_t CommandDispatch(XG_RenderCommandContext* context, uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ)
        {
            if (!context->Compute)
                return Misuse(context->Error, "Dispatch: a raster pass draws");
            if (!context->Bound)
                return Misuse(context->Error, "Dispatch: no shader bound");
            if (groupsX == 0 || groupsY == 0 || groupsZ == 0 || groupsX > MaxDispatchGroups || groupsY > MaxDispatchGroups || groupsZ > MaxDispatchGroups)
                return Misuse(context->Error, "Dispatch: %u x %u x %u groups (1 to %u each)", groupsX, groupsY, groupsZ, MaxDispatchGroups);
            context->Pass->Commands().Dispatch(groupsX, groupsY, groupsZ);
            return 1;
        }

        uint32_t CommandStorageIndex(XG_RenderCommandContext* context, XG_RenderTexture texture)
        {
            if (!context->Storage)
                return UINT32_MAX;
            const std::vector<rg::TextureRef>& storage = *context->Storage;
            for (size_t i = 0; i < storage.size(); ++i)
                if (storage[i].Index == texture.Index && storage[i].Version == texture.Version)
                    return context->Pass->StorageIndex(storage[i]) | ((*context->LinearStorage)[i] ? RenderResources::LinearInputBit : 0u);
            return UINT32_MAX;
        }

        const XG_RenderCommandApi _commandApi = {
            sizeof(XG_RenderCommandApi), 0,
            &CommandBindShader, &CommandPushConstants, &CommandDraw, &CommandTextureIndex, &CommandGetTargetSize, &CommandDispatch, &CommandStorageIndex,
        };

        void* CreateBuiltin(void* user)
        {
            return user;
        }

        int32_t SetupAmbientOcclusion(void*, const XG_RenderSetupApi* api, XG_RenderSetupContext* context)
        {
            uint32_t size = 0;
            const void* block = api->GetSettings(context, &size);
            AmbientOcclusionSettings settings;
            if (block && size == sizeof(settings))
                std::memcpy(&settings, block, sizeof(settings));
            if (settings.BounceLight > 0.0f)
                context->Setup->View.Get<ViewBounceLight>() = { settings.BounceLight, settings.BounceRadius, settings.Samples };
            const rg::TextureRef result = AddAmbientOcclusion(*context->Setup, *context->Resources, settings, [context](const char* name) {
                XG_RenderSetupContext::PassState& pass = context->Passes[SetupAddPass(context, name)];
                pass.HasColor = true;
                pass.HasExecute = true;
                pass.Kind = XG_RenderSetupContext::PassState::Builtin::Own;
                return context->Setup->Graph.EditPass(pass.Index);
            });
            if (!result)
                return 0;
            context->Setup->View.Get<ViewAmbientOcclusion>() = { result.Index, settings.DirectLight };
            return api->Set(context, 0, { result.Index, result.Version }) != 0 ? 0 : 1;
        }

        int32_t SetupEyeAdaptation(void*, const XG_RenderSetupApi* api, XG_RenderSetupContext* context)
        {
            uint32_t size = 0;
            const void* block = api->GetSettings(context, &size);
            EyeAdaptationSettings settings;
            if (block && size == sizeof(settings))
                std::memcpy(&settings, block, sizeof(settings));
            const rg::TextureRef exposure = AddEyeAdaptation(*context->Setup, *context->Resources, settings, [context](const char* name) {
                const std::string full = context->Feature->Key + "." + name;
                rg::PassBuilder pass = context->Setup->Graph.AddPass(full.c_str(), rg::PassType::Compute);
                pass.SetGroup(context->View->Group);
                pass.SetFeature(context->Feature->Key.c_str(), context->Feature->Id);
                return pass;
            });
            if (!exposure)
                return 0;
            return api->Set(context, 0, { exposure.Index, exposure.Version }) != 0 ? 0 : 1;
        }

        // Features that publish the exposure run before the others in their gap, which may read it.
        bool PublishesExposure(const ExternalFeature& feature)
        {
            return std::any_of(feature.Bindings.begin(), feature.Bindings.end(), [](const ExternalBinding& binding) {
                return binding.Target == ExternalBinding::Kind::Entry && binding.Creates && binding.Entry == ExposureEntry;
            });
        }

        int32_t SetupColorGrading(void*, const XG_RenderSetupApi* api, XG_RenderSetupContext* context)
        {
            uint32_t size = 0;
            const void* block = api->GetSettings(context, &size);
            ColorGradingSettings settings;
            if (block && size == sizeof(settings))
                std::memcpy(&settings, block, sizeof(settings));
            context->Setup->View.Get<ViewColorGrading>().Settings = settings;
            return 0;
        }

        // Whether passes read a texture's values as they are (float colour, plain RGBA8), not as sRGB.
        bool HoldsLinear(const rg::TextureResource& texture)
        {
            return texture.Info.Format == RenderResources::SceneColorFormat || (!texture.Imported && texture.Info.TargetFormat == rhi::Format::Unknown);
        }

        class GapFeature final : public rg::RenderFeature
        {
        public:
            GapFeature(RenderResources& resources, ExternalFeatures& features, uint32_t gap)
                : RenderFeature(ExternalGapName(gap), rg::FeatureScope::View), _resources(resources), _features(features), _gap(gap) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                _features.Run(_gap, setup, _resources);
            }

        private:
            RenderResources& _resources;
            ExternalFeatures& _features;
            uint32_t _gap;
        };
    }

    const char* ExternalGapName(uint32_t gap)
    {
        switch (gap)
        {
        case XG_RenderGapAfterOpaque: return "Gap.AfterOpaque";
        case XG_RenderGapBeforePost: return "Gap.BeforePost";
        case XG_RenderGapAfterPost: return "Gap.AfterPost";
        case XG_RenderGapOverlay: return "Gap.Overlay";
        case XG_RenderGapBeforeLighting: return "Gap.BeforeLighting";
        }
        return "Gap.?";
    }

    ExternalFeatures::ExternalFeatures()
    {
        char value[16];
        _allDisabled = xg::GetEnv("XG_RENDER_FEATURES", value, sizeof(value)) && value[0] == '0';
        if (_allDisabled)
            xg::Log(xg::MessageType::Info, "[Render] XG_RENDER_FEATURES=0: render features of modules are off (built-in ones still run)");
        const EnvironmentSection environment = DefaultEnvironmentSection();
        const OutputSection output = {};
        RegisterSection(EnvironmentSectionId, "Environment", "Globe", EnvironmentSectionSettings(), &environment, sizeof(environment));
        RegisterSection(OutputSectionId, "Output Transform", "Lighting", OutputSectionSettings(), &output, sizeof(output));

        const AmbientOcclusionSettings defaults;
        const std::vector<XG_RenderSettingDesc>& settings = AmbientOcclusionSettingDescs();
        const XG_RenderSlotDesc slot = { sizeof(XG_RenderSlotDesc), XG_RenderSlotWrite, XG_RenderFormatAny, 0, "Occlusion", "new:xg.View.AmbientOcclusion" };
        XG_RenderFeatureTypeDesc occlusion = {};
        occlusion.Size = sizeof(occlusion);
        occlusion.DefaultGap = XG_RenderGapBeforeLighting;
        occlusion.AllowedGaps = 1u << XG_RenderGapBeforeLighting;
        occlusion.Id = AmbientOcclusionTypeId;
        occlusion.DisplayName = "Ambient Occlusion";
        occlusion.Slots = &slot;
        occlusion.SlotCount = 1;
        occlusion.Setup = &SetupAmbientOcclusion;
        occlusion.Create = &CreateBuiltin;
        occlusion.User = this;
        occlusion.Settings = settings.data();
        occlusion.SettingCount = static_cast<uint32_t>(settings.size());
        occlusion.SettingsSize = sizeof(defaults);
        occlusion.SettingDefaults = &defaults;
        occlusion.Icon = "Lighting";
        RegisterType(XG_RenderBuiltinOwner, &occlusion);

        const EyeAdaptationSettings eyeDefaults;
        const std::vector<XG_RenderSettingDesc>& eyeSettings = EyeAdaptationSettingDescs();
        const XG_RenderSlotDesc eyeSlot = { sizeof(XG_RenderSlotDesc), XG_RenderSlotWrite, XG_RenderFormatAny, 0, "Exposure", "new:xg.View.Exposure" };
        XG_RenderFeatureTypeDesc eye = {};
        eye.Size = sizeof(eye);
        eye.DefaultGap = XG_RenderGapBeforePost;
        eye.AllowedGaps = 1u << XG_RenderGapBeforePost;
        eye.ViewKinds = rg::ViewKindBit(rg::ViewKind::Scene) | rg::ViewKindBit(rg::ViewKind::Game);
        eye.Id = EyeAdaptationTypeId;
        eye.DisplayName = "Eye Adaptation";
        eye.Slots = &eyeSlot;
        eye.SlotCount = 1;
        eye.Setup = &SetupEyeAdaptation;
        eye.Create = &CreateBuiltin;
        eye.User = this;
        eye.Settings = eyeSettings.data();
        eye.SettingCount = static_cast<uint32_t>(eyeSettings.size());
        eye.SettingsSize = sizeof(eyeDefaults);
        eye.SettingDefaults = &eyeDefaults;
        eye.Icon = "Eye";
        RegisterType(XG_RenderBuiltinOwner, &eye);

        const ColorGradingSettings gradingDefaults;
        const std::vector<XG_RenderSettingDesc>& gradingSettings = ColorGradingSettingDescs();
        XG_RenderFeatureTypeDesc grading = {};
        grading.Size = sizeof(grading);
        grading.DefaultGap = XG_RenderGapBeforePost;
        grading.AllowedGaps = 1u << XG_RenderGapBeforePost;
        grading.Id = ColorGradingTypeId;
        grading.DisplayName = "Color Grading";
        grading.Setup = &SetupColorGrading;
        grading.Create = &CreateBuiltin;
        grading.User = this;
        grading.Settings = gradingSettings.data();
        grading.SettingCount = static_cast<uint32_t>(gradingSettings.size());
        grading.SettingsSize = sizeof(gradingDefaults);
        grading.SettingDefaults = &gradingDefaults;
        grading.Icon = "Effects";
        RegisterType(XG_RenderBuiltinOwner, &grading);
    }

    void ExternalFeatures::RegisterSection(const char* id, const char* name, const char* icon, const std::vector<XG_RenderSettingDesc>& settings, const void* defaults, uint32_t size)
    {
        ExternalFeatureType type;
        type.Handle = TypeHandleBit | _nextType++;
        type.Owner = XG_RenderBuiltinOwner;
        type.Id = id;
        type.DisplayName = name;
        type.Icon = icon;
        type.ViewKinds = rg::AllViewKinds;
        type.Flags = XG_RenderFeatureTypeBuiltin | XG_RenderFeatureTypeSection;
        for (const XG_RenderSettingDesc& desc : settings)
            type.Settings.push_back({ desc.Name, desc.DisplayName, desc.Type, desc.Offset, desc.Min, desc.Max, desc.Flags });
        type.SettingDefaults.assign(static_cast<const uint8_t*>(defaults), static_cast<const uint8_t*>(defaults) + size);
        _types.push_back(std::move(type));
    }

    void ExternalFeatures::ReportUnmarked(const MoodOverrides& mood, const ExternalFeatureType& type)
    {
        for (const MoodOverride& entry : mood.Overrides)
        {
            if (entry.Type != type.Id)
                continue;
            for (const ExternalSetting& setting : type.Settings)
                if (setting.Name == entry.Setting && (setting.Flags & XG_RenderSettingInMood) == 0 && _reportedUnmarked.insert(entry.Type + "." + entry.Setting).second)
                    xg::Log(xg::MessageType::Warning, "[Moods] %s.%s isn't marked for moods, so the overrides of it are ignored", entry.Type.c_str(), entry.Setting.c_str());
        }
    }

    ExternalFeatures::~ExternalFeatures()
    {
        for (const ExternalFeature& feature : _features)
        {
            const ExternalFeatureType* type = FindTypeOf(feature.Type);
            if (type && type->Owner == XG_RenderBuiltinOwner)
                DestroyInstance(feature);
        }
    }

    uint64_t ExternalFeatures::RegisterType(uint32_t owner, const XG_RenderFeatureTypeDesc* desc)
    {
        ++_version;
        char error[256] = {};
        const char* id = desc && desc->Size >= TypeDescWithoutSettings && HasText(desc->Id) ? desc->Id : nullptr;
        const bool hasSettings = desc && desc->Size >= TypeDescWithoutIcon && desc->SettingCount != 0;
        if (!desc || desc->Size < TypeDescWithoutSettings)
            Misuse(error, "desc->Size must be at least %u", static_cast<uint32_t>(TypeDescWithoutSettings));
        else if (!id)
            Misuse(error, "no id");
        else if (owner != XG_RenderBuiltinOwner && StartsWith(id, "xg."))
            Misuse(error, "ids starting with \"xg.\" belong to the engine");
        else if (hasSettings && (!desc->Settings || desc->SettingCount > MaxSettings))
            Misuse(error, "%u settings (at most %u)", desc->SettingCount, MaxSettings);
        else if (hasSettings && (desc->SettingsSize == 0 || desc->SettingsSize > MaxSettingsSize || desc->SettingsSize % 4 != 0))
            Misuse(error, "a settings block of %u bytes (1 to %u, a multiple of 4)", desc->SettingsSize, MaxSettingsSize);
        else if (!desc->Setup)
            Misuse(error, "no setup callback");
        else if (desc->DefaultGap >= XG_RenderGapCount)
            Misuse(error, "default gap %u doesn't exist", desc->DefaultGap);
        else if ((desc->AllowedGaps & ~AllGaps) != 0 || ((desc->AllowedGaps != 0 ? desc->AllowedGaps : XG_RenderGapsLit) & (1u << desc->DefaultGap)) == 0)
            Misuse(error, "allowed gaps 0x%x don't include the default gap", desc->AllowedGaps);
        else if (desc->SlotCount > MaxSlots || (desc->SlotCount != 0 && !desc->Slots))
            Misuse(error, "%u slots (at most %u)", desc->SlotCount, MaxSlots);
        else if (desc->Destroy && !desc->Create)
            Misuse(error, "Destroy without Create");
        else if (FindType(id) != 0)
            Misuse(error, "a type with this id is already registered");

        ExternalFeatureType type;
        if (error[0] == '\0')
        {
            for (uint32_t i = 0; i < desc->SlotCount && error[0] == '\0'; ++i)
            {
                const XG_RenderSlotDesc& in = desc->Slots[i];
                if (in.Size < sizeof(XG_RenderSlotDesc))
                {
                    Misuse(error, "slot %u: Size must be at least %u", i, static_cast<uint32_t>(sizeof(XG_RenderSlotDesc)));
                    break;
                }
                if (!HasText(in.Name) || in.Access < XG_RenderSlotRead || in.Access > XG_RenderSlotReadWrite || in.Format > XG_RenderFormatLDR)
                {
                    Misuse(error, "slot %u (%s) has no name, or an invalid access or format", i, HasText(in.Name) ? in.Name : "no name");
                    break;
                }
                for (const ExternalSlot& other : type.Slots)
                    if (other.Name == in.Name)
                        Misuse(error, "two slots are named \"%s\"", in.Name);
                ExternalSlot slot;
                slot.Name = in.Name;
                slot.Default = HasText(in.Default) ? in.Default : "";
                slot.Access = in.Access;
                slot.Format = in.Format;
                slot.Flags = in.Flags;
                ExternalBinding binding;
                if (error[0] == '\0' && ParseBinding(slot, slot.Default.c_str(), binding, error))
                    type.Slots.push_back(std::move(slot));
            }
        }
        if (error[0] == '\0' && hasSettings)
        {
            std::vector<uint8_t> used(desc->SettingsSize, 0);
            for (uint32_t i = 0; i < desc->SettingCount && error[0] == '\0'; ++i)
            {
                const XG_RenderSettingDesc& in = desc->Settings[i];
                const uint32_t size = in.Size >= sizeof(XG_RenderSettingDesc) ? SettingSize(in.Type) : 0;
                if (in.Size < sizeof(XG_RenderSettingDesc))
                    Misuse(error, "setting %u: Size must be at least %u", i, static_cast<uint32_t>(sizeof(XG_RenderSettingDesc)));
                else if (!HasText(in.Name) || size == 0)
                    Misuse(error, "setting %u (%s) has no name or an unknown type %u", i, HasText(in.Name) ? in.Name : "no name", in.Type);
                else if (in.Type == XG_RenderSettingAsset && (in.Flags & XG_RenderAssetKindMask) > XG_RenderAssetComputeShader)
                    Misuse(error, "setting \"%s\" has an unknown asset kind %u", in.Name, in.Flags & XG_RenderAssetKindMask);
                else if (in.Offset % 4 != 0 || in.Offset + size > desc->SettingsSize)
                    Misuse(error, "setting \"%s\" at offset %u (%u bytes) is outside the %u-byte block or not 4-byte aligned", in.Name, in.Offset, size,
                        desc->SettingsSize);
                for (const ExternalSetting& other : type.Settings)
                    if (error[0] == '\0' && other.Name == in.Name)
                        Misuse(error, "two settings are named \"%s\"", in.Name);
                for (uint32_t b = 0; error[0] == '\0' && b < size; ++b)
                    if (used[in.Offset + b]++ != 0)
                        Misuse(error, "setting \"%s\" overlaps another setting", in.Name);
                if (error[0] != '\0')
                    break;
                ExternalSetting setting;
                setting.Name = in.Name;
                setting.DisplayName = HasText(in.DisplayName) ? in.DisplayName : in.Name;
                setting.Type = in.Type;
                setting.Offset = in.Offset;
                setting.Min = in.Min;
                setting.Max = in.Max;
                setting.Flags = in.Flags;
                type.Settings.push_back(std::move(setting));
            }
            if (error[0] == '\0')
            {
                type.SettingDefaults.assign(desc->SettingsSize, 0);
                if (desc->SettingDefaults)
                    std::memcpy(type.SettingDefaults.data(), desc->SettingDefaults, desc->SettingsSize);
                for (const ExternalSetting& setting : type.Settings)
                    ClampSetting(setting, type.SettingDefaults.data());
            }
        }
        if (error[0] != '\0')
        {
            xg::Log(xg::MessageType::Error, "[Render] module %u registered an invalid render feature type \"%s\": %s", owner, id ? id : "no id", error);
            return 0;
        }

        type.Handle = TypeHandleBit | _nextType++;
        type.Owner = owner;
        type.Id = id;
        type.DisplayName = HasText(desc->DisplayName) ? desc->DisplayName : id;
        if (desc->Size >= sizeof(XG_RenderFeatureTypeDesc))
        {
            type.Icon = HasText(desc->Icon) ? desc->Icon : "";
            type.IconColor = HasText(desc->IconColor) ? desc->IconColor : "";
        }
        type.DefaultGap = desc->DefaultGap;
        type.AllowedGaps = desc->AllowedGaps != 0 ? desc->AllowedGaps : XG_RenderGapsLit;
        type.ViewKinds = desc->ViewKinds != 0 ? desc->ViewKinds & rg::AllViewKinds : rg::AllViewKinds;
        type.Flags = (desc->Create ? XG_RenderFeatureTypeCreatable : 0u) | (owner == XG_RenderBuiltinOwner ? XG_RenderFeatureTypeBuiltin : 0u);
        type.Setup = desc->Setup;
        type.Create = desc->Create;
        type.Destroy = desc->Destroy;
        type.User = desc->User;
        _types.push_back(std::move(type));
        const ExternalFeatureType& added = _types.back();
        for (const MoodOverrides& mood : _moods)
            ReportUnmarked(mood, added);
        if (owner == XG_RenderBuiltinOwner)
            xg::Log(xg::MessageType::Info, "[Render] registered built-in render feature type \"%s\" (%zu slot(s), %zu setting(s), default %s)",
                added.Id.c_str(), added.Slots.size(), added.Settings.size(), ExternalGapName(added.DefaultGap));
        else
            xg::Log(xg::MessageType::Info, "[Render] module %u registered render feature type \"%s\" (%zu slot(s), %zu setting(s), default %s)", owner,
                added.Id.c_str(), added.Slots.size(), added.Settings.size(), ExternalGapName(added.DefaultGap));
        return added.Handle;
    }

    uint64_t ExternalFeatures::FindType(const char* id) const
    {
        if (!HasText(id))
            return 0;
        for (const ExternalFeatureType& type : _types)
            if (type.Id == id)
                return type.Handle;
        return 0;
    }

    const ExternalFeatureType* ExternalFeatures::FindTypeOf(uint64_t type) const
    {
        for (const ExternalFeatureType& entry : _types)
            if (entry.Handle == type)
                return &entry;
        return nullptr;
    }

    uint32_t ExternalFeatures::GetTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const
    {
        const uint32_t count = static_cast<uint32_t>(_types.size());
        for (uint32_t i = 0; infos && i < capacity && i < count; ++i)
        {
            XG_RenderFeatureTypeInfo& info = infos[i];
            if (info.Size < TypeInfoWithoutSettings)
                break;
            const ExternalFeatureType& type = _types[i];
            info.Owner = type.Owner;
            info.Type = type.Handle;
            info.DefaultGap = type.DefaultGap;
            info.AllowedGaps = type.AllowedGaps;
            info.ViewKinds = type.ViewKinds;
            info.SlotCount = static_cast<uint32_t>(type.Slots.size());
            info.InstanceCount = static_cast<uint32_t>(std::count_if(_features.begin(), _features.end(), [&](const ExternalFeature& f) { return f.Type == type.Handle; }));
            info.Flags = type.Flags;
            info.Id = type.Id.c_str();
            info.DisplayName = type.DisplayName.c_str();
            if (info.Size >= TypeInfoWithoutIcon)
            {
                info.SettingCount = static_cast<uint32_t>(type.Settings.size());
                info.SettingsSize = static_cast<uint32_t>(type.SettingDefaults.size());
            }
            if (info.Size >= sizeof(XG_RenderFeatureTypeInfo))
            {
                info.Icon = type.Icon.c_str();
                info.IconColor = type.IconColor.c_str();
            }
        }
        return count;
    }

    bool ExternalFeatures::GetTypeSetting(uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc) const
    {
        const ExternalFeatureType* entry = FindTypeOf(type);
        if (!entry || setting >= entry->Settings.size() || !desc || desc->Size < sizeof(XG_RenderSettingDesc))
            return false;
        const ExternalSetting& source = entry->Settings[setting];
        desc->Type = source.Type;
        desc->Offset = source.Offset;
        desc->Flags = source.Flags;
        desc->Name = source.Name.c_str();
        desc->DisplayName = source.DisplayName.c_str();
        desc->Min = source.Min;
        desc->Max = source.Max;
        return true;
    }

    bool ExternalFeatures::GetTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const
    {
        const ExternalFeatureType* entry = FindTypeOf(type);
        if (!entry || slot >= entry->Slots.size() || !desc || desc->Size < sizeof(XG_RenderSlotDesc))
            return false;
        const ExternalSlot& source = entry->Slots[slot];
        desc->Access = source.Access;
        desc->Format = source.Format;
        desc->Flags = source.Flags;
        desc->Name = source.Name.c_str();
        desc->Default = source.Default.c_str();
        return true;
    }

    uint64_t ExternalFeatures::Add(uint32_t owner, uint64_t typeHandle, const XG_RenderFeatureDesc* desc)
    {
        ++_version;
        char error[256] = {};
        const ExternalFeatureType* type = FindTypeOf(typeHandle);
        ExternalFeature feature;
        if (!type)
            Misuse(error, "unknown type %llu", static_cast<unsigned long long>(typeHandle));
        else if ((type->Flags & XG_RenderFeatureTypeSection) != 0)
            Misuse(error, "it's a section of the engine's own values, not a feature");
        else if (desc && desc->Size < FeatureDescWithoutSettings)
            Misuse(error, "desc->Size must be at least %u", static_cast<uint32_t>(FeatureDescWithoutSettings));
        else
        {
            const uint32_t gap = desc && desc->Gap != XG_RenderGapDefault ? desc->Gap : type->DefaultGap;
            if (gap >= XG_RenderGapCount || (type->AllowedGaps & (1u << gap)) == 0)
                Misuse(error, "%s isn't allowed for this type", ExternalGapName(gap));
            else if (desc && desc->BindingCount > type->Slots.size())
                Misuse(error, "%u bindings for %zu slots", desc->BindingCount, type->Slots.size());
            else if (desc && desc->BindingCount != 0 && !desc->Bindings)
                Misuse(error, "BindingCount without Bindings");
            else if (!(desc && desc->User) && !type->Create)
                Misuse(error, "no user pointer, and the type has no Create callback");
            else if (desc && desc->Size >= sizeof(XG_RenderFeatureDesc) && desc->Settings && desc->SettingsSize != type->SettingDefaults.size())
                Misuse(error, "%u bytes of settings for a %zu-byte block", desc->SettingsSize, type->SettingDefaults.size());
            feature.Gap = gap;
            for (size_t i = 0; i < type->Slots.size() && error[0] == '\0'; ++i)
            {
                const char* entry = desc && i < desc->BindingCount && desc->Bindings[i] ? desc->Bindings[i] : type->Slots[i].Default.c_str();
                ExternalBinding binding;
                if (ParseBinding(type->Slots[i], entry, binding, error))
                    feature.Bindings.push_back(std::move(binding));
            }
        }
        const char* typeId = type ? type->Id.c_str() : "?";
        if (error[0] != '\0')
        {
            xg::Log(xg::MessageType::Error, "[Render] module %u can't add render feature \"%s\": %s", owner, typeId, error);
            return 0;
        }

        feature.Settings = type->SettingDefaults;
        if (desc && desc->Size >= sizeof(XG_RenderFeatureDesc) && desc->Settings && !feature.Settings.empty())
        {
            std::memcpy(feature.Settings.data(), desc->Settings, feature.Settings.size());
            for (const ExternalSetting& setting : type->Settings)
                ClampSetting(setting, feature.Settings.data());
        }
        feature.User = desc ? desc->User : nullptr;
        if (!feature.User)
        {
            feature.User = type->Create(type->User);
            if (!feature.User)
            {
                xg::Log(xg::MessageType::Error, "[Render] module %u can't add render feature \"%s\": Create failed", owner, typeId);
                return 0;
            }
            feature.Created = true;
        }
        feature.Id = _nextId++;
        feature.Owner = owner;
        feature.Type = type->Handle;
        feature.Name = desc && HasText(desc->Name) ? desc->Name : "";
        feature.Key = feature.Name.empty() ? type->Id : type->Id + "/" + feature.Name;
        const uint32_t kinds = desc && desc->ViewKinds != 0 ? desc->ViewKinds : rg::AllViewKinds;
        feature.ViewKinds = kinds & type->ViewKinds;
        feature.Order = desc ? desc->Order : 0;
        feature.Sequence = _nextSequence++;
        const auto position = std::upper_bound(_features.begin(), _features.end(), feature, [](const ExternalFeature& a, const ExternalFeature& b)
            {
                if (a.Gap != b.Gap)
                    return XG_RenderGapRunOrder(a.Gap) < XG_RenderGapRunOrder(b.Gap);
                if (PublishesExposure(a) != PublishesExposure(b))
                    return PublishesExposure(a);
                if (a.Order != b.Order)
                    return a.Order < b.Order;
                return a.Sequence < b.Sequence;
            });
        const uint64_t id = feature.Id;
        if (owner == XG_RenderBuiltinOwner)
            xg::Log(xg::MessageType::Info, "[Render] added render feature \"%s\" at %s", feature.Key.c_str(), ExternalGapName(feature.Gap));
        else
            xg::Log(xg::MessageType::Info, "[Render] module %u added render feature \"%s\" at %s", owner, feature.Key.c_str(), ExternalGapName(feature.Gap));
        _features.insert(position, std::move(feature));
        return id;
    }

    ExternalFeature* ExternalFeatures::Find(uint64_t id)
    {
        for (ExternalFeature& feature : _features)
            if (feature.Id == id)
                return &feature;
        return nullptr;
    }

    void ExternalFeatures::DestroyInstance(const ExternalFeature& feature)
    {
        if (!feature.Created)
            return;
        const ExternalFeatureType* type = FindTypeOf(feature.Type);
        if (type && type->Destroy)
            type->Destroy(type->User, feature.User);
    }

    bool ExternalFeatures::Remove(uint64_t id)
    {
        ++_version;
        for (auto it = _features.begin(); it != _features.end(); ++it)
        {
            if (it->Id == id)
            {
                const ExternalFeature feature = std::move(*it);
                _features.erase(it);
                xg::Log(xg::MessageType::Info, "[Render] module %u removed render feature \"%s\" (%zu left)", feature.Owner, feature.Key.c_str(), _features.size());
                DestroyInstance(feature);
                return true;
            }
        }
        return false;
    }

    bool ExternalFeatures::UnregisterType(uint64_t typeHandle)
    {
        ++_version;
        const ExternalFeatureType* type = FindTypeOf(typeHandle);
        if (!type)
            return false;
        std::vector<ExternalFeature> removed;
        for (auto it = _features.begin(); it != _features.end();)
        {
            if (it->Type == typeHandle)
            {
                removed.push_back(std::move(*it));
                it = _features.erase(it);
            }
            else
                ++it;
        }
        for (const ExternalFeature& feature : removed)
            DestroyInstance(feature);
        type = FindTypeOf(typeHandle);
        if (!type)
            return true;
        xg::Log(xg::MessageType::Info, "[Render] module %u unregistered render feature type \"%s\" (%zu instance(s) removed)", type->Owner, type->Id.c_str(),
            removed.size());
        _types.erase(std::remove_if(_types.begin(), _types.end(), [typeHandle](const ExternalFeatureType& t) { return t.Handle == typeHandle; }), _types.end());
        return true;
    }

    uint32_t ExternalFeatures::UnregisterOwner(uint32_t owner)
    {
        ++_version;
        if (owner == XG_RenderBuiltinOwner)
            return 0;
        std::vector<uint64_t> types;
        for (const ExternalFeatureType& type : _types)
            if (type.Owner == owner)
                types.push_back(type.Handle);
        const auto ownedType = [&types](uint64_t type) { return std::find(types.begin(), types.end(), type) != types.end(); };

        std::vector<ExternalFeature> destroy;
        uint32_t removed = 0;
        for (auto it = _features.begin(); it != _features.end();)
        {
            if (it->Owner == owner || ownedType(it->Type))
            {
                if (!ownedType(it->Type))
                    destroy.push_back(std::move(*it));
                it = _features.erase(it);
                ++removed;
            }
            else
                ++it;
        }
        for (const ExternalFeature& feature : destroy)
            DestroyInstance(feature);
        _types.erase(std::remove_if(_types.begin(), _types.end(), [owner](const ExternalFeatureType& t) { return t.Owner == owner; }), _types.end());
        if (removed != 0 || !types.empty())
            xg::Log(xg::MessageType::Info, "[Render] removed %zu render feature type(s) and %u feature(s) of module %u (%zu types, %zu features left)", types.size(),
                removed, owner, _types.size(), _features.size());
        return removed + static_cast<uint32_t>(types.size());
    }

    void ExternalFeatures::SetEnabled(uint64_t id, bool enabled)
    {
        if (ExternalFeature* feature = Find(id))
        {
            if (feature->Enabled != enabled || (enabled && feature->Failed))
                ++_version;
            feature->Enabled = enabled;
            if (enabled)
                feature->Failed = false;
        }
    }

    int32_t ExternalFeatures::State(uint64_t id) const
    {
        for (const ExternalFeature& feature : _features)
            if (feature.Id == id)
                return feature.Failed ? XG_RenderFeatureFailed : feature.Enabled ? XG_RenderFeatureEnabled : XG_RenderFeatureDisabled;
        return XG_RenderFeatureUnknown;
    }

    uint32_t ExternalFeatures::GetTypeDefaults(uint64_t type, void* data, uint32_t size) const
    {
        const ExternalFeatureType* found = FindTypeOf(type);
        if (!found)
            return 0;
        const uint32_t total = static_cast<uint32_t>(found->SettingDefaults.size());
        if (data && size > 0 && total > 0)
            std::memcpy(data, found->SettingDefaults.data(), (std::min)(size, total));
        return total;
    }

    uint32_t ExternalFeatures::GetFeatures(XG_RenderFeatureInfo* infos, uint32_t capacity) const
    {
        const uint32_t count = static_cast<uint32_t>(_features.size());
        if (!infos)
            return count;
        for (uint32_t i = 0; i < count && i < capacity; ++i)
        {
            if (infos[i].Size < sizeof(XG_RenderFeatureInfo))
                return 0;
            const ExternalFeature& feature = _features[i];
            XG_RenderFeatureInfo& info = infos[i];
            info.Owner = feature.Owner;
            info.Feature = feature.Id;
            info.Type = feature.Type;
            info.Gap = feature.Gap;
            info.ViewKinds = feature.ViewKinds;
            info.Order = feature.Order;
            info.State = feature.Failed ? XG_RenderFeatureFailed : feature.Enabled ? XG_RenderFeatureEnabled : XG_RenderFeatureDisabled;
            info.Name = feature.Name.c_str();
            info.Key = feature.Key.c_str();
        }
        return count;
    }

    uint64_t ExternalFeatures::TypeOf(uint64_t id) const
    {
        for (const ExternalFeature& feature : _features)
            if (feature.Id == id)
                return feature.Type;
        return 0;
    }

    uint32_t ExternalFeatures::GetSettings(uint64_t id, void* data, uint32_t size) const
    {
        for (const ExternalFeature& feature : _features)
        {
            if (feature.Id != id)
                continue;
            const uint32_t total = static_cast<uint32_t>(feature.Settings.size());
            if (data && size != 0 && total != 0)
                std::memcpy(data, feature.Settings.data(), (std::min)(size, total));
            return total;
        }
        return 0;
    }

    uint64_t ExternalFeatures::CreateMood(const RenderMoodDesc* desc)
    {
        ++_version;
        if (!desc || desc->Size < sizeof(RenderMoodDesc) || (desc->OverrideCount != 0 && !desc->Overrides) || desc->OverrideCount > 4096)
        {
            xg::Log(xg::MessageType::Warning, "[RenderFeatures] CreateRenderMood: invalid desc");
            return 0;
        }
        MoodOverrides mood;
        mood.Id = _nextMood++;
        for (uint32_t i = 0; i < desc->OverrideCount; ++i)
        {
            const RenderMoodOverride& in = desc->Overrides[i];
            if (!HasText(in.Type) || !HasText(in.Setting))
                continue;
            MoodOverride entry;
            entry.Type = in.Type;
            entry.Setting = in.Setting;
            std::memcpy(entry.Value, in.Value, sizeof(entry.Value));
            mood.Overrides.push_back(std::move(entry));
        }
        for (const ExternalFeatureType& type : _types)
            ReportUnmarked(mood, type);
        _moods.push_back(std::move(mood));
        return _moods.back().Id;
    }

    void ExternalFeatures::DestroyMood(uint64_t mood)
    {
        ++_version;
        _moods.erase(std::remove_if(_moods.begin(), _moods.end(), [mood](const MoodOverrides& p) { return p.Id == mood; }), _moods.end());
    }

    void ExternalFeatures::SetMoodZones(const SceneMoodZone* zones, uint32_t count)
    {
        std::vector<SceneMoodZone> next(zones, zones + (zones ? count : 0));
        SortMoodZones(next);
        if (next.size() != _moodZones.size() || (!next.empty() && std::memcmp(next.data(), _moodZones.data(), next.size() * sizeof(SceneMoodZone)) != 0))
            ++_version;
        _moodZones = std::move(next);
    }

    bool ExternalFeatures::BlendAt(const ExternalFeature& feature, const float* position, std::vector<uint8_t>& out) const
    {
        out.clear();
        if (_moodZones.empty() || _moods.empty() || feature.Settings.empty() || !position)
            return false;
        const ExternalFeatureType* type = FindTypeOf(feature.Type);
        if (!type || type->Settings.empty())
            return false;
        MoodSettingInfo infos[MaxSettings];
        uint32_t count = 0;
        for (const ExternalSetting& setting : type->Settings)
            if ((setting.Flags & XG_RenderSettingInMood) != 0 && count < MaxSettings)
                infos[count++] = { setting.Name, setting.Type, setting.Offset, setting.Min, setting.Max, (setting.Flags & XG_RenderSettingSwitch) != 0 };
        if (count == 0)
            return false;
        out = feature.Settings;
        if (!BlendMoodSettings(type->Id, infos, count, out.data(), static_cast<uint32_t>(out.size()), position, _moodZones, _moods))
        {
            out.clear();
            return false;
        }
        for (const ExternalSetting& setting : type->Settings)
            ClampSetting(setting, out.data());
        return true;
    }

    ViewEnvironment ExternalFeatures::EnvironmentAt(const ViewEnvironmentInput& input, const float* position) const
    {
        return ResolveViewEnvironment(input, position, _moodZones, _moods);
    }

    uint32_t ExternalFeatures::GetSectionAt(const ExternalFeatureType& section, const ViewEnvironmentInput& input, const float* position, void* data, uint32_t size) const
    {
        const SceneEnvironment values = EnvironmentAt(input, position).Values;
        if (section.Id == OutputSectionId)
        {
            const OutputSection output = { static_cast<int32_t>(values.Tonemap) };
            if (data)
                std::memcpy(data, &output, (std::min)(size, static_cast<uint32_t>(sizeof(output))));
            return sizeof(output);
        }
        EnvironmentSection environment = DefaultEnvironmentSection();
        std::copy_n(values.AmbientColor, 3, environment.Ambient);
        environment.AmbientIntensity = values.AmbientIntensity;
        std::copy_n(values.SkyColor, 4, environment.SkyColor);
        environment.Fog = (static_cast<uint32_t>(values.Flags) & static_cast<uint32_t>(SceneEnvironmentFlags::Fog)) != 0 ? 1 : 0;
        std::copy_n(values.FogColor, 3, environment.FogColor);
        environment.FogStart = values.FogStart;
        environment.FogDensity = values.FogColor[3];
        environment.Exposure = values.Exposure;
        if (data)
            std::memcpy(data, &environment, (std::min)(size, static_cast<uint32_t>(sizeof(environment))));
        return sizeof(environment);
    }

    uint64_t ExternalFeatures::MoodAt(const char* type, const char* setting, const float* position, bool sceneEnvironment) const
    {
        if (!HasText(type) || !HasText(setting) || !position)
            return 0;
        const bool section = std::strcmp(type, EnvironmentSectionId) == 0 || std::strcmp(type, OutputSectionId) == 0;
        return FindMoodAt(type, setting, position, _moodZones, _moods, section && sceneEnvironment ? MoodLayer::Scene : MoodLayer::Project);
    }

    uint32_t ExternalFeatures::GetSettingsAt(uint64_t id, const float* position, void* data, uint32_t size) const
    {
        for (const ExternalFeature& feature : _features)
        {
            if (feature.Id != id)
                continue;
            std::vector<uint8_t> blended;
            const std::vector<uint8_t>& source = BlendAt(feature, position, blended) ? blended : feature.Settings;
            const uint32_t total = static_cast<uint32_t>(source.size());
            if (data && size != 0 && total != 0)
                std::memcpy(data, source.data(), (std::min)(size, total));
            return total;
        }
        return 0;
    }

    bool ExternalFeatures::SetSettings(uint64_t id, uint32_t offset, const void* data, uint32_t size)
    {
        ExternalFeature* feature = Find(id);
        if (!feature || !data || size == 0)
            return false;
        const uint64_t end = static_cast<uint64_t>(offset) + size;
        if (end > feature->Settings.size())
        {
            xg::Log(xg::MessageType::Error, "[Render] settings of render feature \"%s\": bytes %u..%llu are outside its %zu-byte block", feature->Key.c_str(),
                offset, static_cast<unsigned long long>(end), feature->Settings.size());
            return false;
        }
        const std::vector<uint8_t> before = feature->Settings;
        std::memcpy(feature->Settings.data() + offset, data, size);
        if (const ExternalFeatureType* type = FindTypeOf(feature->Type))
            for (const ExternalSetting& setting : type->Settings)
            {
                if (setting.Offset >= end || setting.Offset + SettingSize(setting.Type) <= offset)
                    continue;
                ClampSetting(setting, feature->Settings.data());
                if (setting.Type == XG_RenderSettingAsset && feature->Failed
                    && std::memcmp(before.data() + setting.Offset, feature->Settings.data() + setting.Offset, SettingSize(setting.Type)) != 0)
                    feature->Failed = false;
            }
        if (before != feature->Settings)
            ++_version;
        return true;
    }

    void ExternalFeatures::Fail(uint64_t id, const char* stage, const char* reason)
    {
        ExternalFeature* feature = Find(id);
        if (!feature || feature->Failed)
            return;
        ++_version;
        feature->Failed = true;
        char owner[32];
        if (feature->Owner == XG_RenderBuiltinOwner)
            std::snprintf(owner, sizeof(owner), "the engine");
        else
            std::snprintf(owner, sizeof(owner), "module %u", feature->Owner);
        xg::Log(xg::MessageType::Error, "[Render] render feature \"%s\" of %s failed in %s: %s; it is disabled", feature->Key.c_str(), owner, stage,
            reason && reason[0] ? reason : "the callback returned an error");
    }

    std::vector<uint64_t> ExternalFeatures::InstancesOf(uint32_t gap, uint32_t kind, const RenderViewState& state, bool& missing) const
    {
        std::vector<uint64_t> ids;
        const size_t cut = rg::StageCutIndex(_features.size(), [this](size_t i) { return _features[i].Id; }, state.StageFeature, state.StageMode, missing);
        for (size_t i = 0; i < _features.size(); ++i)
        {
            const ExternalFeature& feature = _features[i];
            if (rg::StageCutRuns(i, cut, _features.size(), state.StageMode) && feature.Gap == gap && feature.Enabled && !feature.Failed && (feature.ViewKinds & kind) != 0)
                ids.push_back(feature.Id);
        }
        return ids;
    }

    void ExternalFeatures::BlendFor(const ExternalFeature& feature, const ViewData& view, std::vector<uint8_t>& out) const
    {
        out.clear();
        if (view.View->World != 0 || (view.Kind != rg::ViewKind::Scene && view.Kind != rg::ViewKind::Game))
            return;
        const RenderViewCamera& camera = view.View->Camera;
        const float eye[3] = { camera.Eye.x, camera.Eye.y, camera.Eye.z };
        BlendAt(feature, HasFlag(view.View->Flags, RenderViewFlags::NoMoodZones) ? NoMoodZonesPosition : eye, out);
    }

    bool ExternalFeatures::Wants(uint32_t gap, const rg::ViewSetup& setup) const
    {
        const ViewData* view = setup.View.Find<ViewData>();
        if (_features.empty() || !view || !view->View || DebugSkipsGap(view->View->DebugMode, gap))
            return false;
        bool missing = false;
        const std::vector<uint64_t> ids = InstancesOf(gap, rg::ViewKindBit(setup.Kind), *view->View, missing);
        return std::any_of(_features.begin(), _features.end(), [&](const ExternalFeature& feature) {
            const ExternalFeatureType* type = FindTypeOf(feature.Type);
            if (!type || (_allDisabled && type->Owner != XG_RenderBuiltinOwner) || std::find(ids.begin(), ids.end(), feature.Id) == ids.end())
                return false;
            if (type->Id != AmbientOcclusionTypeId)
                return true;
            std::vector<uint8_t> blended;
            BlendFor(feature, *view, blended);
            const std::vector<uint8_t>& block = blended.empty() ? feature.Settings : blended;
            AmbientOcclusionSettings settings;
            if (block.size() == sizeof(settings))
                std::memcpy(&settings, block.data(), sizeof(settings));
            return settings.Intensity > 0.0f;
        });
    }

    bool ExternalFeatures::RunsModules(uint32_t gap, const rg::ViewSetup& setup) const
    {
        const ViewData* view = setup.View.Find<ViewData>();
        if (_features.empty() || _allDisabled || !view || !view->View || DebugSkipsGap(view->View->DebugMode, gap))
            return false;
        bool missing = false;
        const std::vector<uint64_t> ids = InstancesOf(gap, rg::ViewKindBit(setup.Kind), *view->View, missing);
        return std::any_of(_features.begin(), _features.end(), [&](const ExternalFeature& feature) {
            const ExternalFeatureType* type = FindTypeOf(feature.Type);
            return type && type->Owner != XG_RenderBuiltinOwner && std::find(ids.begin(), ids.end(), feature.Id) != ids.end();
        });
    }

    bool ExternalFeatures::Reads(const char* entry, const rg::ViewSetup& setup) const
    {
        const ViewData* view = setup.View.Find<ViewData>();
        if (!view || !view->View)
            return false;
        return std::any_of(_features.begin(), _features.end(), [&](const ExternalFeature& feature) {
            return feature.Enabled && !feature.Failed && std::any_of(feature.Bindings.begin(), feature.Bindings.end(), [&](const ExternalBinding& binding) {
                return binding.Target == ExternalBinding::Kind::Entry && binding.Entry == entry;
            });
        });
    }

    void ExternalFeatures::Run(uint32_t gap, rg::ViewSetup& setup, RenderResources& resources)
    {
        if (_features.empty())
            return;
        ViewData* view = setup.View.Find<ViewData>();
        ViewResources* targets = setup.View.Find<ViewResources>();
        if (!view || !view->View || !targets || !targets->Color)
            return;
        ExternalSlots& slots = setup.View.Get<ExternalSlots>();
        const uint32_t kind = rg::ViewKindBit(setup.Kind);

        RenderViewState& state = *view->View;
        if (DebugSkipsGap(state.DebugMode, gap))
            return;
        bool missing = false;
        const std::vector<uint64_t> ids = InstancesOf(gap, kind, state, missing);
        if (missing && !state.StageMissing)
        {
            state.StageMissing = true;
            xg::Log(xg::MessageType::Info, "[Render] view %llu: the stage preview feature %llu isn't running; showing the full frame",
                static_cast<unsigned long long>(state.Id), static_cast<unsigned long long>(state.StageFeature));
        }

        for (uint64_t id : ids)
        {
            ExternalFeature* feature = Find(id);
            if (!feature || !feature->Enabled || feature->Failed)
                continue;
            const ExternalFeatureType* type = FindTypeOf(feature->Type);
            if (!type || (_allDisabled && type->Owner != XG_RenderBuiltinOwner))
                continue;

            char missing[256] = {};
            for (size_t i = 0; i < type->Slots.size(); ++i)
            {
                const ExternalSlot& slot = type->Slots[i];
                if ((slot.Access & XG_RenderSlotRead) == 0 || (slot.Flags & XG_RenderSlotOptional) != 0)
                    continue;
                const rg::TextureRef* entry = EntryOf(*targets, slots, feature->Bindings[i]);
                if (!entry || !*entry)
                {
                    Misuse(missing, "slot \"%s\" reads \"%s\", which isn't available at %s", slot.Name.c_str(),
                        feature->Bindings[i].Target == ExternalBinding::Kind::Entry ? feature->Bindings[i].Entry.c_str() : slot.Default.c_str(), ExternalGapName(gap));
                    break;
                }
            }
            if (missing[0] != '\0')
            {
                Fail(id, "setup", missing);
                continue;
            }

            const rg::RenderGraph::Checkpoint checkpoint = setup.Graph.Save();
            const ViewResources savedTargets = *targets;
            const ExternalSlots savedSlots = slots;

            auto context = xgMakeUnique<XG_RenderSetupContext>();
            context->Features = this;
            context->Feature = feature;
            context->Type = type;
            context->Setup = &setup;
            context->Resources = &resources;
            context->View = view;
            context->Targets = targets;
            context->Slots = &slots;
            BlendFor(*feature, *view, context->ViewSettings);
            const XG_RenderSetupFn setupFn = type->Setup;
            void* user = feature->User;
            const int32_t result = setupFn(user, &_setupApi, context.get());
            feature = Find(id);
            if (!feature || !FindTypeOf(feature->Type))
            {
                setup.Graph.Restore(checkpoint);
                *targets = savedTargets;
                slots = savedSlots;
                continue;
            }

            if (result == 0 && context->Error[0] == '\0')
            {
                for (const XG_RenderSetupContext::PassState& pass : context->Passes)
                {
                    if (pass.Compute ? pass.Storage.empty() : !pass.HasColor)
                        Misuse(context->Error, pass.Compute ? "compute pass %u writes no texture" : "pass %u writes no colour texture", pass.Index);
                    else if (!pass.HasExecute)
                        Misuse(context->Error, "pass %u has no execute callback", pass.Index);
                }
                const auto& textures = setup.Graph.TextureResources();
                for (const rg::TextureRef* slot : { &targets->Color, &targets->Depth })
                    if (*slot && textures[slot->Index].LatestVersion != slot->Version)
                        Misuse(context->Error, "wrote the view's \"%s\" without publishing it with Set on a write slot", textures[slot->Index].Name.c_str());
            }
            if (result != 0 || context->Error[0] != '\0')
            {
                setup.Graph.Restore(checkpoint);
                *targets = savedTargets;
                slots = savedSlots;
                Fail(id, "setup", result != 0 && context->Error[0] == '\0' ? "the setup callback returned an error" : context->Error);
                continue;
            }

            const auto& resourcesOfGraph = setup.Graph.TextureResources();
            for (const XG_RenderSetupContext::PassState& state : context->Passes)
            {
                if (state.Kind == XG_RenderSetupContext::PassState::Builtin::Objects || state.Kind == XG_RenderSetupContext::PassState::Builtin::Own)
                    continue;
                rg::PassBuilder builder = setup.Graph.EditPass(state.Index);
                const bool hdr = state.Written && resourcesOfGraph[state.Written.Index].Info.Format == RenderResources::SceneColorFormat;
                std::vector<bool> linear;
                for (const rg::TextureRef& read : state.Reads)
                    linear.push_back(HoldsLinear(resourcesOfGraph[read.Index]));
                std::vector<bool> linearStorage;
                for (const rg::TextureRef& written : state.Storage)
                    linearStorage.push_back(resourcesOfGraph[written.Index].Info.Format == RenderResources::SceneColorFormat);
                if (state.Execute)
                {
                    ExternalFeatures* features = this;
                    const XG_RenderExecuteFn execute = state.Execute;
                    void* passUser = state.User;
                    const uint64_t data = state.Data;
                    const std::vector<rg::TextureRef> reads = state.Reads;
                    const std::vector<rg::TextureRef> storage = state.Storage;
                    const bool compute = state.Compute;
                    const RenderResources* shared = &resources;
                    builder.SetMainThread();
                    builder.SetExecute([features, id, execute, passUser, data, reads, linear, storage, linearStorage, compute, hdr, shared](rg::PassContext& pass) {
                        ExternalFeature* owner = features->Find(id);
                        if (!owner || !owner->Enabled || owner->Failed)
                            return;
                        XG_RenderCommandContext command;
                        command.Pass = &pass;
                        command.Resources = shared;
                        command.Reads = &reads;
                        command.LinearReads = &linear;
                        command.Hdr = hdr;
                        command.Compute = compute;
                        command.Storage = &storage;
                        command.LinearStorage = &linearStorage;
                        const int32_t status = execute(passUser, data, &_commandApi, &command);
                        if (status != 0 || command.Error[0] != '\0')
                            features->Fail(id, "execute", command.Error[0] != '\0' ? command.Error : "the execute callback returned an error");
                    });
                }
                else if (state.Kind != XG_RenderSetupContext::PassState::Builtin::Copy)
                {
                    const int variant = hdr ? 1 : 0;
                    const rhi::PipelineHandle pipeline = state.Kind == XG_RenderSetupContext::PassState::Builtin::Downsample ? resources.DownsamplePipeline[variant]
                        : state.Kind == XG_RenderSetupContext::PassState::Builtin::Blur ? resources.BlurPipeline[variant] : resources.UpsamplePipeline[variant];
                    struct FilterConstants
                    {
                        uint32_t Inputs[4];
                        float Params[4];
                    };
                    const std::vector<rg::TextureRef> reads = state.Reads;
                    std::array<uint32_t, 4> bits = {};
                    for (size_t i = 0; i < reads.size() && i < bits.size(); ++i)
                        bits[i] = linear[i] ? RenderResources::LinearInputBit : 0u;
                    std::array<float, 4> params = { state.Params[0], state.Params[1], state.Params[2], state.Params[3] };
                    builder.SetExecute([pipeline, reads, bits, params](rg::PassContext& pass) {
                        FilterConstants constants = {};
                        for (size_t i = 0; i < reads.size() && i < 4; ++i)
                            constants.Inputs[i] = pass.BindlessIndex(reads[i]) | bits[i];
                        std::memcpy(constants.Params, params.data(), sizeof(constants.Params));
                        rhi::CommandList& commands = pass.Commands();
                        commands.BindPipeline(pipeline);
                        commands.PushConstants(&constants, sizeof(constants));
                        commands.Draw(3);
                    });
                }
                else
                {
                    const rhi::PipelineHandle pipeline = hdr ? resources.CopyPipelineHdr : resources.CopyPipeline;
                    const rg::TextureRef source = state.Reads.front();
                    const uint32_t bit = linear.front() ? RenderResources::LinearInputBit : 0u;
                    builder.SetExecute([pipeline, source, bit](rg::PassContext& pass) {
                        rhi::CommandList& commands = pass.Commands();
                        const uint32_t index = pass.BindlessIndex(source) | bit;
                        commands.BindPipeline(pipeline);
                        commands.PushConstants(&index, sizeof(index));
                        commands.Draw(3);
                    });
                }
            }
        }
    }

    void AddGapFeature(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& features, uint32_t gap)
    {
        pipeline.Add(xgMakeUnique<GapFeature>(resources, features, gap));
    }

}
