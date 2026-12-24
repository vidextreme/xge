// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/RenderGraph.h"
#include <algorithm>
#include <cmath>
#include <cstdarg>
#include <cstdio>

namespace xg::rg {

    namespace
    {
        constexpr uint64_t FnvOffset = 14695981039346656037ull;
        constexpr uint64_t FnvPrime = 1099511628211ull;

        void HashBytes(uint64_t& hash, const void* data, size_t size)
        {
            const uint8_t* bytes = static_cast<const uint8_t*>(data);
            for (size_t i = 0; i < size; ++i)
            {
                hash ^= bytes[i];
                hash *= FnvPrime;
            }
        }

        template <typename T>
        void HashValue(uint64_t& hash, const T& value)
        {
            HashBytes(hash, &value, sizeof(value));
        }

        void HashString(uint64_t& hash, const std::string& text)
        {
            HashBytes(hash, text.data(), text.size());
            HashValue(hash, static_cast<uint32_t>(text.size()));
        }

        bool IsAttachment(TextureAccess access)
        {
            return access == TextureAccess::ColorWrite || access == TextureAccess::DepthWrite || access == TextureAccess::DepthRead;
        }

        bool IsWrite(TextureAccess access)
        {
            return access == TextureAccess::ColorWrite || access == TextureAccess::DepthWrite || access == TextureAccess::CopyDst
                || access == TextureAccess::StorageWrite;
        }

        bool IsWrite(BufferAccess access)
        {
            return access == BufferAccess::CopyDst || access == BufferAccess::StorageWrite;
        }

        bool IsWritableState(rhi::TextureState state)
        {
            return state == rhi::TextureState::ColorTarget || state == rhi::TextureState::DepthTarget || state == rhi::TextureState::CopyDst
                || state == rhi::TextureState::Storage;
        }

        bool IsWritableState(rhi::BufferState state)
        {
            return state == rhi::BufferState::CopyDst || state == rhi::BufferState::Storage;
        }

        rhi::TextureUsage UsageOf(TextureAccess access)
        {
            switch (access)
            {
            case TextureAccess::ShaderRead: return rhi::TextureUsage::Sampled;
            case TextureAccess::ColorWrite: return rhi::TextureUsage::ColorTarget;
            case TextureAccess::DepthWrite:
            case TextureAccess::DepthRead: return rhi::TextureUsage::DepthTarget;
            case TextureAccess::CopySrc: return rhi::TextureUsage::CopySrc;
            case TextureAccess::CopyDst: return rhi::TextureUsage::CopyDst;
            case TextureAccess::StorageWrite: return rhi::TextureUsage::Storage;
            }
            return rhi::TextureUsage::None;
        }

        const char* NameOf(TextureAccess access)
        {
            switch (access)
            {
            case TextureAccess::ShaderRead: return "read";
            case TextureAccess::ColorWrite: return "color";
            case TextureAccess::DepthWrite: return "depth";
            case TextureAccess::DepthRead: return "depth-read";
            case TextureAccess::CopySrc: return "copy-src";
            case TextureAccess::CopyDst: return "copy-dst";
            case TextureAccess::StorageWrite: return "storage";
            }
            return "?";
        }

        const char* NameOf(BufferAccess access)
        {
            switch (access)
            {
            case BufferAccess::Vertex: return "vertex";
            case BufferAccess::Index: return "index";
            case BufferAccess::Uniform: return "uniform";
            case BufferAccess::Indirect: return "indirect";
            case BufferAccess::CopySrc: return "copy-src";
            case BufferAccess::CopyDst: return "copy-dst";
            case BufferAccess::HostRead: return "host-read";
            case BufferAccess::ShaderRead: return "read";
            case BufferAccess::StorageWrite: return "storage";
            }
            return "?";
        }

        const char* NameOf(rhi::LoadOp load)
        {
            return load == rhi::LoadOp::Load ? "load" : load == rhi::LoadOp::Clear ? "clear" : "dont-care";
        }

        const char* NameOf(PassType type)
        {
            return type == PassType::Raster ? "raster" : type == PassType::Compute ? "compute" : "copy";
        }

        void Append(std::string& text, const char* format, ...)
        {
            char line[512];
            va_list args;
            va_start(args, format);
            std::vsnprintf(line, sizeof(line), format, args);
            va_end(args);
            text += line;
        }
    }

    rhi::TextureState StateOf(TextureAccess access)
    {
        switch (access)
        {
        case TextureAccess::ShaderRead: return rhi::TextureState::ShaderRead;
        case TextureAccess::ColorWrite: return rhi::TextureState::ColorTarget;
        case TextureAccess::DepthWrite:
        case TextureAccess::DepthRead: return rhi::TextureState::DepthTarget;
        case TextureAccess::CopySrc: return rhi::TextureState::CopySrc;
        case TextureAccess::CopyDst: return rhi::TextureState::CopyDst;
        case TextureAccess::StorageWrite: return rhi::TextureState::Storage;
        }
        return rhi::TextureState::Undefined;
    }

    rhi::BufferState StateOf(BufferAccess access)
    {
        switch (access)
        {
        case BufferAccess::Vertex: return rhi::BufferState::Vertex;
        case BufferAccess::Index: return rhi::BufferState::Index;
        case BufferAccess::Uniform: return rhi::BufferState::Uniform;
        case BufferAccess::Indirect: return rhi::BufferState::Indirect;
        case BufferAccess::CopySrc: return rhi::BufferState::CopySrc;
        case BufferAccess::CopyDst: return rhi::BufferState::CopyDst;
        case BufferAccess::HostRead: return rhi::BufferState::HostRead;
        case BufferAccess::ShaderRead: return rhi::BufferState::ShaderRead;
        case BufferAccess::StorageWrite: return rhi::BufferState::Storage;
        }
        return rhi::BufferState::Undefined;
    }

    const char* NameOf(rhi::TextureState state)
    {
        switch (state)
        {
        case rhi::TextureState::Undefined: return "Undefined";
        case rhi::TextureState::ShaderRead: return "ShaderRead";
        case rhi::TextureState::ColorTarget: return "ColorTarget";
        case rhi::TextureState::DepthTarget: return "DepthTarget";
        case rhi::TextureState::CopySrc: return "CopySrc";
        case rhi::TextureState::CopyDst: return "CopyDst";
        case rhi::TextureState::Storage: return "Storage";
        }
        return "?";
    }

    const char* NameOf(rhi::BufferState state)
    {
        switch (state)
        {
        case rhi::BufferState::Undefined: return "Undefined";
        case rhi::BufferState::Vertex: return "Vertex";
        case rhi::BufferState::Index: return "Index";
        case rhi::BufferState::Uniform: return "Uniform";
        case rhi::BufferState::CopySrc: return "CopySrc";
        case rhi::BufferState::CopyDst: return "CopyDst";
        case rhi::BufferState::HostRead: return "HostRead";
        case rhi::BufferState::Indirect: return "Indirect";
        case rhi::BufferState::VertexShaderRead: return "VertexShaderRead";
        case rhi::BufferState::ShaderRead: return "ShaderRead";
        case rhi::BufferState::Storage: return "Storage";
        }
        return "?";
    }

    // ---- Builder ----

    TextureRef PassBuilder::CreateTexture(const TextureInfo& info)
    {
        return _graph.CreateTexture(info);
    }

    void PassBuilder::Read(TextureRef texture, TextureAccess access)
    {
        if (!texture || texture.Index >= _graph._textures.size())
        {
            _graph.Error("pass \"%s\" reads an invalid texture", _graph._passes[_pass].Name.c_str());
            return;
        }
        TextureUse use;
        use.Resource = texture.Index;
        use.Version = texture.Version;
        use.Access = access;
        _graph._passes[_pass].Textures.push_back(use);
    }

    TextureRef PassBuilder::WriteColor(TextureRef texture, rhi::LoadOp load, const float* clear, rhi::StoreOp store)
    {
        Pass& pass = _graph._passes[_pass];
        if (!texture || texture.Index >= _graph._textures.size())
        {
            _graph.Error("pass \"%s\" writes an invalid texture", pass.Name.c_str());
            return {};
        }
        TextureResource& resource = _graph._textures[texture.Index];
        if (texture.Version != resource.LatestVersion)
            _graph.Error("pass \"%s\" writes version %u of \"%s\", but version %u is current", pass.Name.c_str(), texture.Version, resource.Name.c_str(), resource.LatestVersion);
        uint8_t slot = 0;
        for (const TextureUse& use : pass.Textures)
            if (use.Access == TextureAccess::ColorWrite)
                ++slot;
        TextureUse use;
        use.Resource = texture.Index;
        use.Version = ++resource.LatestVersion;
        use.Access = TextureAccess::ColorWrite;
        use.Load = load;
        use.Store = store;
        use.Slot = slot;
        if (clear)
            for (int i = 0; i < 4; ++i)
                use.Clear[i] = clear[i];
        pass.Textures.push_back(use);
        return { texture.Index, use.Version };
    }

    TextureRef PassBuilder::WriteDepth(TextureRef texture, rhi::LoadOp load, float clear, rhi::StoreOp store)
    {
        Pass& pass = _graph._passes[_pass];
        if (!texture || texture.Index >= _graph._textures.size())
        {
            _graph.Error("pass \"%s\" writes an invalid depth texture", pass.Name.c_str());
            return {};
        }
        TextureResource& resource = _graph._textures[texture.Index];
        if (texture.Version != resource.LatestVersion)
            _graph.Error("pass \"%s\" writes version %u of \"%s\", but version %u is current", pass.Name.c_str(), texture.Version, resource.Name.c_str(), resource.LatestVersion);
        TextureUse use;
        use.Resource = texture.Index;
        use.Version = ++resource.LatestVersion;
        use.Access = TextureAccess::DepthWrite;
        use.Load = load;
        use.Store = store;
        use.Clear[0] = clear;
        pass.Textures.push_back(use);
        return { texture.Index, use.Version };
    }

    void PassBuilder::ReadDepth(TextureRef texture)
    {
        Read(texture, TextureAccess::DepthRead);
    }

    TextureRef PassBuilder::CopyTo(TextureRef texture)
    {
        Pass& pass = _graph._passes[_pass];
        if (!texture || texture.Index >= _graph._textures.size())
        {
            _graph.Error("pass \"%s\" copies to an invalid texture", pass.Name.c_str());
            return {};
        }
        TextureResource& resource = _graph._textures[texture.Index];
        if (texture.Version != resource.LatestVersion)
            _graph.Error("pass \"%s\" writes version %u of \"%s\", but version %u is current", pass.Name.c_str(), texture.Version, resource.Name.c_str(), resource.LatestVersion);
        TextureUse use;
        use.Resource = texture.Index;
        use.Version = ++resource.LatestVersion;
        use.Access = TextureAccess::CopyDst;
        pass.Textures.push_back(use);
        return { texture.Index, use.Version };
    }

    TextureRef PassBuilder::WriteStorage(TextureRef texture, rhi::LoadOp load)
    {
        Pass& pass = _graph._passes[_pass];
        if (!texture || texture.Index >= _graph._textures.size())
        {
            _graph.Error("pass \"%s\" writes an invalid storage texture", pass.Name.c_str());
            return {};
        }
        TextureResource& resource = _graph._textures[texture.Index];
        if (texture.Version != resource.LatestVersion)
            _graph.Error("pass \"%s\" writes version %u of \"%s\", but version %u is current", pass.Name.c_str(), texture.Version, resource.Name.c_str(), resource.LatestVersion);
        TextureUse use;
        use.Resource = texture.Index;
        use.Version = ++resource.LatestVersion;
        use.Access = TextureAccess::StorageWrite;
        use.Load = load == rhi::LoadOp::Load ? rhi::LoadOp::Load : rhi::LoadOp::DontCare;
        pass.Textures.push_back(use);
        return { texture.Index, use.Version };
    }

    void PassBuilder::Read(BufferRef buffer, BufferAccess access)
    {
        if (!buffer || buffer.Index >= _graph._buffers.size())
        {
            _graph.Error("pass \"%s\" reads an invalid buffer", _graph._passes[_pass].Name.c_str());
            return;
        }
        _graph._passes[_pass].Buffers.push_back({ buffer.Index, buffer.Version, access });
    }

    BufferRef PassBuilder::Write(BufferRef buffer, BufferAccess access)
    {
        Pass& pass = _graph._passes[_pass];
        if (!buffer || buffer.Index >= _graph._buffers.size())
        {
            _graph.Error("pass \"%s\" writes an invalid buffer", pass.Name.c_str());
            return {};
        }
        BufferResource& resource = _graph._buffers[buffer.Index];
        if (buffer.Version != resource.LatestVersion)
            _graph.Error("pass \"%s\" writes version %u of \"%s\", but version %u is current", pass.Name.c_str(), buffer.Version, resource.Name.c_str(), resource.LatestVersion);
        const uint32_t version = ++resource.LatestVersion;
        pass.Buffers.push_back({ buffer.Index, version, access });
        return { buffer.Index, version };
    }

    void PassBuilder::SideEffect()
    {
        _graph._passes[_pass].SideEffect = true;
    }

    void PassBuilder::SetGroup(const char* group)
    {
        _graph._passes[_pass].Group = group ? group : "";
    }

    void PassBuilder::SetOwner(uint32_t owner)
    {
        _graph._passes[_pass].Owner = owner;
    }

    void PassBuilder::SetFeature(const char* feature, uint64_t featureId)
    {
        _graph._passes[_pass].Feature = feature ? feature : "";
        _graph._passes[_pass].FeatureId = featureId;
    }

    void PassBuilder::SetExecute(PassExecute execute)
    {
        _graph._passes[_pass].Execute = std::move(execute);
    }

    void PassBuilder::SetMainThread()
    {
        _graph._passes[_pass].MainThread = true;
    }

    // ---- Graph ----

    TextureRef RenderGraph::CreateTexture(const TextureInfo& info)
    {
        TextureResource resource;
        resource.Info = info;
        resource.Info.Name = nullptr;
        resource.Name = info.Name ? info.Name : "Transient";
        _textures.push_back(resource);
        return { static_cast<uint32_t>(_textures.size() - 1), 0 };
    }

    RenderGraph::Checkpoint RenderGraph::Save() const
    {
        Checkpoint checkpoint;
        checkpoint.Passes = _passes.size();
        checkpoint.Textures = _textures.size();
        checkpoint.Buffers = _buffers.size();
        checkpoint.Errors = _errors.size();
        checkpoint.TextureVersions.reserve(_textures.size());
        for (const TextureResource& texture : _textures)
            checkpoint.TextureVersions.push_back(texture.LatestVersion);
        checkpoint.BufferVersions.reserve(_buffers.size());
        for (const BufferResource& buffer : _buffers)
            checkpoint.BufferVersions.push_back(buffer.LatestVersion);
        return checkpoint;
    }

    void RenderGraph::Restore(const Checkpoint& checkpoint)
    {
        if (_passes.size() > checkpoint.Passes)
            _passes.resize(checkpoint.Passes);
        if (_textures.size() > checkpoint.Textures)
            _textures.resize(checkpoint.Textures);
        if (_buffers.size() > checkpoint.Buffers)
            _buffers.resize(checkpoint.Buffers);
        if (_errors.size() > checkpoint.Errors)
            _errors.resize(checkpoint.Errors);
        for (size_t i = 0; i < _textures.size() && i < checkpoint.TextureVersions.size(); ++i)
            _textures[i].LatestVersion = checkpoint.TextureVersions[i];
        for (size_t i = 0; i < _buffers.size() && i < checkpoint.BufferVersions.size(); ++i)
            _buffers[i].LatestVersion = checkpoint.BufferVersions[i];
    }

    void RenderGraph::Reset(uint32_t renderWidth, uint32_t renderHeight)
    {
        _passes.clear();
        _textures.clear();
        _buffers.clear();
        _errors.clear();
        _feature.clear();
        _featureId = 0;
        _renderWidth = renderWidth;
        _renderHeight = renderHeight;
    }

    void RenderGraph::Error(const char* format, ...)
    {
        char text[512];
        va_list args;
        va_start(args, format);
        std::vsnprintf(text, sizeof(text), format, args);
        va_end(args);
        _errors.emplace_back(text);
    }

    TextureRef RenderGraph::ImportTexture(const char* name, rhi::TextureHandle texture, uint32_t width, uint32_t height, rhi::Format format,
        rhi::TextureState initial, rhi::TextureState final, rhi::Format targetFormat)
    {
        TextureResource resource;
        resource.Name = name ? name : "Imported";
        resource.Imported = true;
        resource.Texture = texture;
        resource.Initial = initial;
        resource.Final = final;
        resource.Width = width;
        resource.Height = height;
        resource.Info.Size = SizeMode::Absolute;
        resource.Info.Width = width;
        resource.Info.Height = height;
        resource.Info.Format = format;
        resource.Info.TargetFormat = targetFormat;
        _textures.push_back(resource);
        return { static_cast<uint32_t>(_textures.size() - 1), 0 };
    }

    TextureRef RenderGraph::ImportSurface(const char* name, rhi::SurfaceHandle surface, uint32_t width, uint32_t height, rhi::Format format)
    {
        const TextureRef ref = ImportTexture(name, {}, width, height, format, rhi::TextureState::Undefined, rhi::TextureState::Undefined);
        _textures[ref.Index].Surface = surface;
        return ref;
    }

    BufferRef RenderGraph::ImportBuffer(const char* name, rhi::BufferHandle buffer, uint64_t size, rhi::BufferState initial, rhi::BufferState final)
    {
        BufferResource resource;
        resource.Name = name ? name : "Buffer";
        resource.Buffer = buffer;
        resource.Size = size;
        resource.Initial = initial;
        resource.Final = final;
        _buffers.push_back(resource);
        return { static_cast<uint32_t>(_buffers.size() - 1), 0 };
    }

    PassBuilder RenderGraph::AddPass(const char* name, PassType type)
    {
        Pass pass;
        pass.Name = name ? name : "Pass";
        pass.Type = type;
        pass.Feature = _feature;
        pass.FeatureId = _featureId;
        _passes.push_back(std::move(pass));
        return PassBuilder(*this, static_cast<uint32_t>(_passes.size() - 1));
    }

    void RenderGraph::SetFeature(const char* feature, uint64_t featureId)
    {
        _feature = feature ? feature : "";
        _featureId = featureId;
    }

    void RenderGraph::ResolveSizes()
    {
        for (TextureResource& texture : _textures)
        {
            texture.Usage = rhi::TextureUsage::None;
            if (texture.Imported)
                continue;
            if (texture.Info.Size == SizeMode::Absolute)
            {
                texture.Width = texture.Info.Width;
                texture.Height = texture.Info.Height;
            }
            else
            {
                texture.Width = static_cast<uint32_t>(std::lround(static_cast<double>(_renderWidth) * texture.Info.Scale));
                texture.Height = static_cast<uint32_t>(std::lround(static_cast<double>(_renderHeight) * texture.Info.Scale));
            }
            if (texture.Width == 0 || texture.Height == 0)
                Error("texture \"%s\" has no size (render size %ux%u)", texture.Name.c_str(), _renderWidth, _renderHeight);
        }
    }

    bool RenderGraph::Validate()
    {
        std::vector<uint32_t> textureVersion(_textures.size(), 0);
        std::vector<uint32_t> bufferVersion(_buffers.size(), 0);
        for (const Pass& pass : _passes)
        {
            uint32_t colors = 0;
            uint32_t depths = 0;
            uint32_t width = 0;
            uint32_t height = 0;
            for (size_t i = 0; i < pass.Textures.size(); ++i)
            {
                const TextureUse& use = pass.Textures[i];
                TextureResource& texture = _textures[use.Resource];
                for (size_t j = 0; j < i; ++j)
                    if (pass.Textures[j].Resource == use.Resource)
                        Error("pass \"%s\" uses \"%s\" twice (%s and %s)", pass.Name.c_str(), texture.Name.c_str(), NameOf(pass.Textures[j].Access), NameOf(use.Access));

                const uint32_t current = textureVersion[use.Resource];
                if (IsWrite(use.Access))
                {
                    if (use.Version != current + 1)
                        Error("pass \"%s\" writes \"%s\" out of order (version %u after %u)", pass.Name.c_str(), texture.Name.c_str(), use.Version, current);
                    const bool loads = use.Access == TextureAccess::CopyDst || use.Load == rhi::LoadOp::Load;
                    if (loads && current == 0 && !texture.Imported)
                        Error("pass \"%s\" loads \"%s\" before any pass writes it", pass.Name.c_str(), texture.Name.c_str());
                    textureVersion[use.Resource] = use.Version;
                }
                else
                {
                    if (use.Version > current)
                        Error("pass \"%s\" reads version %u of \"%s\" before a pass produces it (cycle or forward reference)", pass.Name.c_str(), use.Version, texture.Name.c_str());
                    else if (use.Version < current)
                        Error("pass \"%s\" reads stale version %u of \"%s\" (version %u is current)", pass.Name.c_str(), use.Version, texture.Name.c_str(), current);
                    else if (current == 0 && !texture.Imported)
                        Error("pass \"%s\" reads \"%s\" before any pass writes it", pass.Name.c_str(), texture.Name.c_str());
                }

                if (texture.Surface && use.Access != TextureAccess::ColorWrite)
                    Error("pass \"%s\" uses surface \"%s\" as something other than a colour attachment", pass.Name.c_str(), texture.Name.c_str());
                if (use.Access == TextureAccess::StorageWrite)
                {
                    if (pass.Type != PassType::Compute)
                        Error("%s pass \"%s\" writes \"%s\" as storage (compute passes only)", NameOf(pass.Type), pass.Name.c_str(), texture.Name.c_str());
                    if (texture.Imported)
                        Error("pass \"%s\" writes imported \"%s\" as storage (transient textures only)", pass.Name.c_str(), texture.Name.c_str());
                    const rhi::Format format = texture.Info.Format;
                    if (format == rhi::Format::RGBA8Srgb || format == rhi::Format::BGRA8Srgb || format == rhi::Format::D32Float
                        || (format >= rhi::Format::BC1Unorm && format <= rhi::Format::BC5Unorm))
                        Error("pass \"%s\" writes \"%s\" as storage, but its format can't be a storage image", pass.Name.c_str(), texture.Name.c_str());
                }
                if (IsAttachment(use.Access))
                {
                    if (pass.Type != PassType::Raster)
                        Error("%s pass \"%s\" attaches \"%s\"", NameOf(pass.Type), pass.Name.c_str(), texture.Name.c_str());
                    if (use.Access == TextureAccess::ColorWrite)
                        ++colors;
                    else
                        ++depths;
                    if (width == 0)
                    {
                        width = texture.Width;
                        height = texture.Height;
                    }
                    else if (texture.Width != width || texture.Height != height)
                        Error("pass \"%s\" attaches \"%s\" at %ux%u, but its other attachments are %ux%u", pass.Name.c_str(), texture.Name.c_str(), texture.Width, texture.Height, width, height);
                }
                texture.Usage = texture.Usage | UsageOf(use.Access);
            }
            if (pass.Type == PassType::Raster && colors + depths == 0)
                Error("raster pass \"%s\" has no attachments", pass.Name.c_str());
            if (colors > 8)
                Error("pass \"%s\" has %u colour attachments (at most 8)", pass.Name.c_str(), colors);
            if (depths > 1)
                Error("pass \"%s\" has %u depth attachments (at most 1)", pass.Name.c_str(), depths);

            for (size_t i = 0; i < pass.Buffers.size(); ++i)
            {
                const BufferUse& use = pass.Buffers[i];
                const BufferResource& buffer = _buffers[use.Resource];
                for (size_t j = 0; j < i; ++j)
                    if (pass.Buffers[j].Resource == use.Resource && (IsWrite(use.Access) || pass.Buffers[j].Access != use.Access))
                        Error("pass \"%s\" uses \"%s\" twice (%s and %s)", pass.Name.c_str(), buffer.Name.c_str(), NameOf(pass.Buffers[j].Access), NameOf(use.Access));
                if (use.Access == BufferAccess::StorageWrite && pass.Type != PassType::Compute)
                    Error("%s pass \"%s\" writes \"%s\" as storage (compute passes only)", NameOf(pass.Type), pass.Name.c_str(), buffer.Name.c_str());
                const uint32_t current = bufferVersion[use.Resource];
                if (IsWrite(use.Access))
                {
                    if (use.Version != current + 1)
                        Error("pass \"%s\" writes \"%s\" out of order (version %u after %u)", pass.Name.c_str(), buffer.Name.c_str(), use.Version, current);
                    bufferVersion[use.Resource] = use.Version;
                }
                else if (use.Version != current)
                    Error("pass \"%s\" reads version %u of \"%s\", but version %u is current", pass.Name.c_str(), use.Version, buffer.Name.c_str(), current);
            }
        }
        return _errors.empty();
    }

    void RenderGraph::Cull()
    {
        const size_t passCount = _passes.size();
        std::vector<bool> live(passCount, false);
        std::vector<std::vector<bool>> neededTextures(_textures.size());
        std::vector<std::vector<bool>> neededBuffers(_buffers.size());
        for (size_t i = 0; i < _textures.size(); ++i)
            neededTextures[i].assign(_textures[i].LatestVersion + 1, false);
        for (size_t i = 0; i < _buffers.size(); ++i)
            neededBuffers[i].assign(_buffers[i].LatestVersion + 1, false);

        for (size_t p = passCount; p > 0; --p)
        {
            const size_t index = p - 1;
            const Pass& pass = _passes[index];
            bool isLive = pass.SideEffect;
            for (const TextureUse& use : pass.Textures)
                if (IsWrite(use.Access) && (_textures[use.Resource].Imported || neededTextures[use.Resource][use.Version]))
                    isLive = true;
            for (const BufferUse& use : pass.Buffers)
                if (IsWrite(use.Access))
                    isLive = true;
            if (!isLive)
                continue;
            live[index] = true;
            for (const TextureUse& use : pass.Textures)
            {
                if (!IsWrite(use.Access))
                    neededTextures[use.Resource][use.Version] = true;
                else if (use.Access == TextureAccess::CopyDst || use.Load == rhi::LoadOp::Load)
                    neededTextures[use.Resource][use.Version - 1] = true;
            }
            for (const BufferUse& use : pass.Buffers)
                if (!IsWrite(use.Access))
                    neededBuffers[use.Resource][use.Version] = true;
        }

        _compiled.Order.clear();
        _compiled.Culled.assign(passCount, true);
        for (size_t i = 0; i < passCount; ++i)
        {
            if (!live[i])
                continue;
            _compiled.Culled[i] = false;
            _compiled.Order.push_back(static_cast<uint32_t>(i));
        }
    }

    void RenderGraph::PlanBarriers()
    {
        std::vector<rhi::TextureState> textureState(_textures.size());
        std::vector<rhi::BufferState> bufferState(_buffers.size());
        for (size_t i = 0; i < _textures.size(); ++i)
            textureState[i] = _textures[i].Imported ? _textures[i].Initial : rhi::TextureState::Undefined;
        for (size_t i = 0; i < _buffers.size(); ++i)
            bufferState[i] = _buffers[i].Initial;

        _compiled.Before.assign(_compiled.Order.size(), {});
        for (size_t o = 0; o < _compiled.Order.size(); ++o)
        {
            const Pass& pass = _passes[_compiled.Order[o]];
            std::vector<Barrier>& barriers = _compiled.Before[o];
            for (const TextureUse& use : pass.Textures)
            {
                if (_textures[use.Resource].Surface)
                    continue;
                const rhi::TextureState target = StateOf(use.Access);
                const rhi::TextureState current = textureState[use.Resource];
                const bool overwrites = (use.Access == TextureAccess::ColorWrite || use.Access == TextureAccess::DepthWrite || use.Access == TextureAccess::StorageWrite)
                    && use.Load != rhi::LoadOp::Load;
                if (current != target)
                    barriers.push_back({ false, use.Resource, static_cast<uint32_t>(current), static_cast<uint32_t>(target), overwrites || current == rhi::TextureState::Undefined });
                else if (IsWritableState(target))
                    barriers.push_back({ false, use.Resource, static_cast<uint32_t>(current), static_cast<uint32_t>(target), false });
                textureState[use.Resource] = target;
            }
            for (const BufferUse& use : pass.Buffers)
            {
                const rhi::BufferState target = StateOf(use.Access);
                const rhi::BufferState current = bufferState[use.Resource];
                if (current != target || IsWritableState(target))
                    barriers.push_back({ true, use.Resource, static_cast<uint32_t>(current), static_cast<uint32_t>(target), false });
                bufferState[use.Resource] = target;
            }
        }

        _compiled.After.clear();
        for (size_t i = 0; i < _textures.size(); ++i)
        {
            const TextureResource& texture = _textures[i];
            if (texture.Imported && !texture.Surface && texture.Final != rhi::TextureState::Undefined && texture.Final != textureState[i])
                _compiled.After.push_back({ false, static_cast<uint32_t>(i), static_cast<uint32_t>(textureState[i]), static_cast<uint32_t>(texture.Final), false });
        }
        for (size_t i = 0; i < _buffers.size(); ++i)
        {
            const BufferResource& buffer = _buffers[i];
            if (buffer.Final != rhi::BufferState::Undefined && buffer.Final != bufferState[i])
                _compiled.After.push_back({ true, static_cast<uint32_t>(i), static_cast<uint32_t>(bufferState[i]), static_cast<uint32_t>(buffer.Final), false });
        }
    }

    uint64_t RenderGraph::StructureHash() const
    {
        uint64_t hash = FnvOffset;
        HashValue(hash, _renderWidth);
        HashValue(hash, _renderHeight);
        for (const TextureResource& texture : _textures)
        {
            HashValue(hash, texture.Imported);
            HashValue(hash, texture.Surface.Id != 0);
            HashValue(hash, texture.Info.Format);
            HashValue(hash, texture.Info.TargetFormat);
            HashValue(hash, texture.Info.MipCount);
            HashValue(hash, texture.Info.Size);
            HashValue(hash, texture.Info.Width);
            HashValue(hash, texture.Info.Height);
            HashValue(hash, texture.Info.Scale);
            HashValue(hash, texture.Initial);
            HashValue(hash, texture.Final);
        }
        for (const BufferResource& buffer : _buffers)
        {
            HashValue(hash, buffer.Size);
            HashValue(hash, buffer.Initial);
            HashValue(hash, buffer.Final);
        }
        for (const Pass& pass : _passes)
        {
            HashString(hash, pass.Name);
            HashValue(hash, pass.Type);
            HashValue(hash, pass.SideEffect);
            HashValue(hash, static_cast<uint32_t>(pass.Textures.size()));
            for (const TextureUse& use : pass.Textures)
            {
                HashValue(hash, use.Resource);
                HashValue(hash, use.Version);
                HashValue(hash, use.Access);
                HashValue(hash, use.Load);
                HashValue(hash, use.Store);
                HashValue(hash, use.Slot);
            }
            HashValue(hash, static_cast<uint32_t>(pass.Buffers.size()));
            for (const BufferUse& use : pass.Buffers)
            {
                HashValue(hash, use.Resource);
                HashValue(hash, use.Version);
                HashValue(hash, use.Access);
            }
        }
        return hash;
    }

    bool RenderGraph::Compile()
    {
        ResolveSizes();
        if (!Validate())
        {
            _compiled.Valid = false;
            _recompiled = true;
            _recompileReason = "invalid graph";
            return false;
        }
        const uint64_t hash = StructureHash();
        _fromCache = false;
        if (_compiled.Valid && _compiled.Hash == hash)
        {
            _recompiled = false;
            _recompileReason = "";
            ++_cacheHits;
        }
        else
        {
            _recompileReason = _compiled.Hash == 0 ? "first build" : _compiled.Valid ? "structure changed" : "previous build failed";
            if (_compiled.Valid)
            {
                if (_cache.size() >= CacheCapacity)
                    _cache.erase(_cache.begin());
                _cache.push_back(std::move(_compiled));
                _compiled = {};
            }
            auto cached = std::find_if(_cache.begin(), _cache.end(), [hash](const CompiledGraph& entry) { return entry.Hash == hash; });
            if (cached != _cache.end())
            {
                _compiled = std::move(*cached);
                _cache.erase(cached);
                _recompiled = false;
                _recompileReason = "";
                _fromCache = true;
                ++_cacheHits;
            }
            else
            {
                Cull();
                PlanBarriers();
                _compiled.Valid = true;
                _compiled.Hash = hash;
                _recompiled = true;
                ++_cacheMisses;
            }
        }

        for (TextureResource& texture : _textures)
        {
            texture.FirstPass = UINT32_MAX;
            texture.LastPass = 0;
        }
        for (BufferResource& buffer : _buffers)
        {
            buffer.FirstPass = UINT32_MAX;
            buffer.LastPass = 0;
        }
        for (size_t o = 0; o < _compiled.Order.size(); ++o)
        {
            const uint32_t position = static_cast<uint32_t>(o);
            const Pass& pass = _passes[_compiled.Order[o]];
            for (const TextureUse& use : pass.Textures)
            {
                TextureResource& texture = _textures[use.Resource];
                texture.FirstPass = (std::min)(texture.FirstPass, position);
                texture.LastPass = (std::max)(texture.LastPass, position);
            }
            for (const BufferUse& use : pass.Buffers)
            {
                BufferResource& buffer = _buffers[use.Resource];
                buffer.FirstPass = (std::min)(buffer.FirstPass, position);
                buffer.LastPass = (std::max)(buffer.LastPass, position);
            }
        }
        return true;
    }

    std::string RenderGraph::Dump() const
    {
        std::string text;
        size_t culled = 0;
        for (bool c : _compiled.Culled)
            culled += c ? 1 : 0;
        Append(text, "%zu pass(es), %zu culled, %zu texture(s), %zu buffer(s), render size %ux%u, hash 0x%016llx\n", _passes.size(), culled,
            _textures.size(), _buffers.size(), _renderWidth, _renderHeight, static_cast<unsigned long long>(_compiled.Hash));
        for (const std::string& error : _errors)
            Append(text, "  error: %s\n", error.c_str());

        size_t position = 0;
        for (size_t i = 0; i < _passes.size(); ++i)
        {
            const Pass& pass = _passes[i];
            const bool isCulled = i < _compiled.Culled.size() && _compiled.Culled[i];
            Append(text, "  %s %s (%s)%s%s%s\n", isCulled ? "[culled]" : "->", pass.Name.c_str(), NameOf(pass.Type), pass.Group.empty() ? "" : " in \"",
                pass.Group.c_str(), pass.Group.empty() ? "" : "\"");
            if (pass.Owner != 0)
                Append(text, "       declared by module %u\n", pass.Owner);
            if (!isCulled && position < _compiled.Before.size())
            {
                for (const Barrier& barrier : _compiled.Before[position])
                {
                    if (barrier.IsBuffer)
                        Append(text, "       barrier %s: %s -> %s\n", _buffers[barrier.Resource].Name.c_str(), NameOf(static_cast<rhi::BufferState>(barrier.Before)),
                            NameOf(static_cast<rhi::BufferState>(barrier.After)));
                    else
                        Append(text, "       barrier %s: %s -> %s%s\n", _textures[barrier.Resource].Name.c_str(), NameOf(static_cast<rhi::TextureState>(barrier.Before)),
                            NameOf(static_cast<rhi::TextureState>(barrier.After)), barrier.Discard ? " (discard)" : "");
                }
                ++position;
            }
            for (const TextureUse& use : pass.Textures)
            {
                const bool attachment = use.Access == TextureAccess::ColorWrite || use.Access == TextureAccess::DepthWrite || use.Access == TextureAccess::StorageWrite;
                Append(text, "       %s %s v%u%s%s\n", NameOf(use.Access), _textures[use.Resource].Name.c_str(), use.Version, attachment ? " " : "",
                    attachment ? NameOf(use.Load) : "");
            }
            for (const BufferUse& use : pass.Buffers)
                Append(text, "       %s %s v%u\n", NameOf(use.Access), _buffers[use.Resource].Name.c_str(), use.Version);
        }
        for (const Barrier& barrier : _compiled.After)
        {
            if (barrier.IsBuffer)
                Append(text, "  final %s: %s -> %s\n", _buffers[barrier.Resource].Name.c_str(), NameOf(static_cast<rhi::BufferState>(barrier.Before)),
                    NameOf(static_cast<rhi::BufferState>(barrier.After)));
            else
                Append(text, "  final %s: %s -> %s\n", _textures[barrier.Resource].Name.c_str(), NameOf(static_cast<rhi::TextureState>(barrier.Before)),
                    NameOf(static_cast<rhi::TextureState>(barrier.After)));
        }
        for (const TextureResource& texture : _textures)
        {
            if (texture.FirstPass == UINT32_MAX)
                Append(text, "  texture %s %ux%u%s, unused\n", texture.Name.c_str(), texture.Width, texture.Height, texture.Imported ? " imported" : "");
            else
                Append(text, "  texture %s %ux%u%s, passes %u..%u\n", texture.Name.c_str(), texture.Width, texture.Height, texture.Imported ? " imported" : "",
                    texture.FirstPass, texture.LastPass);
        }
        return text;
    }

}
