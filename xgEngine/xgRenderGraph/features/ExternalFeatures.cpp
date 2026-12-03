// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/ExternalFeatures.h"
#include "xgLog.h"
#include "xgEnv.h"
#include <algorithm>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <memory>

struct XG_RenderSetupContext
{
    struct PassState
    {
        uint32_t Index = 0;
        bool HasColor = false;
        bool HasExecute = false;
        std::vector<xg::rg::TextureRef> Reads;
        xg::rg::TextureRef Written;
        XG_RenderExecuteFn Execute = nullptr;
        void* User = nullptr;
        uint64_t Data = 0;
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
    char Error[256] = {};
};

struct XG_RenderCommandContext
{
    xg::rg::PassContext* Pass = nullptr;
    const xg::RenderResources* Resources = nullptr;
    const std::vector<xg::rg::TextureRef>* Reads = nullptr;
    bool Bound = false;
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
        constexpr uint32_t PushConstantBytes = 128;
        constexpr uint32_t AllGaps = (1u << XG_RenderGapCount) - 1u;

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
                if ((depth && slot.Format == XG_RenderFormatColor) || (!depth && slot.Format == XG_RenderFormatDepth))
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
            if (!HasText(entry) || StartsWith(entry, "xg."))
                return Misuse(error, "slot \"%s\": \"%s\" isn't an entry a feature can use (xg.View.Color, xg.View.Depth, new:<name> or <name>)",
                    slot.Name.c_str(), entry ? entry : "");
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
            if (slot.Format == XG_RenderFormatColor && depth)
                return Misuse(context->Error, "%s: slot \"%s\" takes colour textures, \"%s\" is depth", call, slot.Name.c_str(), resource.Name.c_str());
            if (slot.Format == XG_RenderFormatDepth && !depth)
                return Misuse(context->Error, "%s: slot \"%s\" takes depth textures, \"%s\" is colour", call, slot.Name.c_str(), resource.Name.c_str());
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
            else if (!ref)
            {
                if (!binding.Creates)
                    return Misuse(context->Error, "Set: slot \"%s\" writes \"%s\", which nothing published before it", desc->Name.c_str(), binding.Entry.c_str());
                context->Slots->Entries.emplace_back(binding.Entry, rg::TextureRef{});
                ref = &context->Slots->Entries.back().second;
            }
            *ref = { texture.Index, texture.Version };
            return 1;
        }

        XG_RenderTexture SetupCreateTexture(XG_RenderSetupContext* context, const XG_RenderTextureDesc* desc)
        {
            if (!desc || desc->Size < sizeof(XG_RenderTextureDesc))
            {
                Misuse(context->Error, "CreateTexture: desc->Size must be at least %u", static_cast<uint32_t>(sizeof(XG_RenderTextureDesc)));
                return { UINT32_MAX, 0 };
            }
            if (desc->Format != 0)
            {
                Misuse(context->Error, "CreateTexture: only format 0 (the view colour format) is supported");
                return { UINT32_MAX, 0 };
            }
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
            {
                Misuse(context->Error, "CreateTexture: %ux%u is too large", width, height);
                return { UINT32_MAX, 0 };
            }
            rg::TextureInfo info;
            info.Name = desc->Name && desc->Name[0] ? desc->Name : "Feature Texture";
            info.Size = rg::SizeMode::Absolute;
            info.Width = width;
            info.Height = height;
            info.Format = RenderResources::ViewColorFormat;
            info.TargetFormat = RenderResources::ViewTargetFormat;
            const rg::TextureRef ref = context->Setup->Graph.CreateTexture(info);
            return { ref.Index, ref.Version };
        }

        uint32_t SetupAddPass(XG_RenderSetupContext* context, const char* name)
        {
            if (context->Passes.size() >= MaxPassesPerSetup)
            {
                Misuse(context->Error, "AddPass: more than %u passes in one setup", MaxPassesPerSetup);
                return UINT32_MAX;
            }
            char full[192];
            std::snprintf(full, sizeof(full), "%s.%s", context->Feature->Key.c_str(), name && name[0] ? name : "Pass");
            rg::PassBuilder pass = context->Setup->Graph.AddPass(full);
            pass.SetGroup(context->View->Group);
            pass.SetOwner(context->Feature->Owner);
            XG_RenderSetupContext::PassState state;
            state.Index = pass.Index();
            context->Passes.push_back(state);
            return static_cast<uint32_t>(context->Passes.size() - 1);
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

        const XG_RenderSetupApi _setupApi = {
            sizeof(XG_RenderSetupApi), 0,
            &SetupGetView, &SetupGet, &SetupSet, &SetupCreateTexture, &SetupAddPass, &SetupRead, &SetupWriteColor, &SetupSetExecute, &SetupCopy,
        };

        int32_t CommandBindShader(XG_RenderCommandContext* context, uint64_t shaderId)
        {
            const RenderShader* shader = context->Resources->FindShader(shaderId);
            if (!shader || !shader->Fullscreen)
                return Misuse(context->Error, "BindShader: %llu is not a fullscreen pass shader (//@pass fullscreen)", static_cast<unsigned long long>(shaderId));
            context->Pass->Commands().BindPipeline(shader->Forward);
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
            if (!context->Bound)
                return Misuse(context->Error, "Draw: no shader bound");
            if (vertexCount == 0 || vertexCount > MaxDrawVertices)
                return Misuse(context->Error, "Draw: %u vertices", vertexCount);
            context->Pass->Commands().Draw(vertexCount);
            return 1;
        }

        uint32_t CommandTextureIndex(XG_RenderCommandContext* context, XG_RenderTexture texture)
        {
            for (const rg::TextureRef& read : *context->Reads)
                if (read.Index == texture.Index && read.Version == texture.Version)
                    return context->Pass->BindlessIndex(read);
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

        const XG_RenderCommandApi _commandApi = {
            sizeof(XG_RenderCommandApi), 0,
            &CommandBindShader, &CommandPushConstants, &CommandDraw, &CommandTextureIndex, &CommandGetTargetSize,
        };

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
        }
        return "Gap.?";
    }

    ExternalFeatures::ExternalFeatures()
    {
        char value[16];
        _allDisabled = xg::GetEnv("XG_RENDER_FEATURES", value, sizeof(value)) && value[0] == '0';
        if (_allDisabled)
            xg::Log(xg::MessageType::Info, "[Render] XG_RENDER_FEATURES=0: render features of modules are off");
    }

    uint64_t ExternalFeatures::RegisterType(uint32_t owner, const XG_RenderFeatureTypeDesc* desc)
    {
        char error[256] = {};
        const char* id = desc && desc->Size >= sizeof(XG_RenderFeatureTypeDesc) && HasText(desc->Id) ? desc->Id : nullptr;
        if (!desc || desc->Size < sizeof(XG_RenderFeatureTypeDesc))
            Misuse(error, "desc->Size must be at least %u", static_cast<uint32_t>(sizeof(XG_RenderFeatureTypeDesc)));
        else if (!id)
            Misuse(error, "no id");
        else if (!desc->Setup)
            Misuse(error, "no setup callback");
        else if (desc->DefaultGap >= XG_RenderGapCount)
            Misuse(error, "default gap %u doesn't exist", desc->DefaultGap);
        else if ((desc->AllowedGaps & ~AllGaps) != 0 || (desc->AllowedGaps != 0 && (desc->AllowedGaps & (1u << desc->DefaultGap)) == 0))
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
                if (!HasText(in.Name) || in.Access < XG_RenderSlotRead || in.Access > XG_RenderSlotReadWrite || in.Format > XG_RenderFormatDepth)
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
        if (error[0] != '\0')
        {
            xg::Log(xg::MessageType::Error, "[Render] module %u registered an invalid render feature type \"%s\": %s", owner, id ? id : "no id", error);
            return 0;
        }

        type.Handle = TypeHandleBit | _nextType++;
        type.Owner = owner;
        type.Id = id;
        type.DisplayName = HasText(desc->DisplayName) ? desc->DisplayName : id;
        type.DefaultGap = desc->DefaultGap;
        type.AllowedGaps = desc->AllowedGaps != 0 ? desc->AllowedGaps : AllGaps;
        type.ViewKinds = desc->ViewKinds != 0 ? desc->ViewKinds & rg::AllViewKinds : rg::AllViewKinds;
        type.Flags = desc->Create ? XG_RenderFeatureTypeCreatable : 0u;
        type.Setup = desc->Setup;
        type.Create = desc->Create;
        type.Destroy = desc->Destroy;
        type.User = desc->User;
        _types.push_back(std::move(type));
        const ExternalFeatureType& added = _types.back();
        xg::Log(xg::MessageType::Info, "[Render] module %u registered render feature type \"%s\" (%zu slot(s), default %s)", owner, added.Id.c_str(),
            added.Slots.size(), ExternalGapName(added.DefaultGap));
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
            if (info.Size < sizeof(XG_RenderFeatureTypeInfo))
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
        }
        return count;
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
        char error[256] = {};
        const ExternalFeatureType* type = FindTypeOf(typeHandle);
        ExternalFeature feature;
        if (!type)
            Misuse(error, "unknown type %llu", static_cast<unsigned long long>(typeHandle));
        else if (desc && desc->Size < sizeof(XG_RenderFeatureDesc))
            Misuse(error, "desc->Size must be at least %u", static_cast<uint32_t>(sizeof(XG_RenderFeatureDesc)));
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
                    return a.Gap < b.Gap;
                if (a.Order != b.Order)
                    return a.Order < b.Order;
                return a.Sequence < b.Sequence;
            });
        const uint64_t id = feature.Id;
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

    void ExternalFeatures::Fail(uint64_t id, const char* stage, const char* reason)
    {
        ExternalFeature* feature = Find(id);
        if (!feature || feature->Failed)
            return;
        feature->Failed = true;
        xg::Log(xg::MessageType::Error, "[Render] render feature \"%s\" of module %u failed in %s: %s; it is disabled", feature->Key.c_str(), feature->Owner, stage,
            reason && reason[0] ? reason : "the callback returned an error");
    }

    void ExternalFeatures::Run(uint32_t gap, rg::ViewSetup& setup, RenderResources& resources)
    {
        if (_allDisabled || _features.empty())
            return;
        ViewData* view = setup.View.Find<ViewData>();
        ViewResources* targets = setup.View.Find<ViewResources>();
        if (!view || !view->View || !targets || !targets->Color)
            return;
        ExternalSlots& slots = setup.View.Get<ExternalSlots>();
        const uint32_t kind = rg::ViewKindBit(setup.Kind);

        std::vector<uint64_t> ids;
        for (const ExternalFeature& feature : _features)
            if (feature.Gap == gap && feature.Enabled && !feature.Failed && (feature.ViewKinds & kind) != 0)
                ids.push_back(feature.Id);

        for (uint64_t id : ids)
        {
            ExternalFeature* feature = Find(id);
            if (!feature || !feature->Enabled || feature->Failed)
                continue;
            const ExternalFeatureType* type = FindTypeOf(feature->Type);
            if (!type)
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

            auto context = std::make_unique<XG_RenderSetupContext>();
            context->Features = this;
            context->Feature = feature;
            context->Type = type;
            context->Setup = &setup;
            context->Resources = &resources;
            context->View = view;
            context->Targets = targets;
            context->Slots = &slots;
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
                    if (!pass.HasColor)
                        Misuse(context->Error, "pass %u writes no colour texture", pass.Index);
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

            for (const XG_RenderSetupContext::PassState& state : context->Passes)
            {
                rg::PassBuilder builder = setup.Graph.EditPass(state.Index);
                if (state.Execute)
                {
                    ExternalFeatures* features = this;
                    const XG_RenderExecuteFn execute = state.Execute;
                    void* passUser = state.User;
                    const uint64_t data = state.Data;
                    const std::vector<rg::TextureRef> reads = state.Reads;
                    const RenderResources* shared = &resources;
                    builder.SetExecute([features, id, execute, passUser, data, reads, shared](rg::PassContext& pass) {
                        ExternalFeature* owner = features->Find(id);
                        if (!owner || !owner->Enabled || owner->Failed)
                            return;
                        XG_RenderCommandContext command;
                        command.Pass = &pass;
                        command.Resources = shared;
                        command.Reads = &reads;
                        const int32_t status = execute(passUser, data, &_commandApi, &command);
                        if (status != 0 || command.Error[0] != '\0')
                            features->Fail(id, "execute", command.Error[0] != '\0' ? command.Error : "the execute callback returned an error");
                    });
                }
                else
                {
                    const rhi::PipelineHandle pipeline = resources.CopyPipeline;
                    const rg::TextureRef source = state.Reads.front();
                    builder.SetExecute([pipeline, source](rg::PassContext& pass) {
                        rhi::CommandList& commands = pass.Commands();
                        const uint32_t index = pass.BindlessIndex(source);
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
        pipeline.Add(std::make_unique<GapFeature>(resources, features, gap));
    }

}
