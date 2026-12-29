// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "VulkanDevice.h"
#include "VulkanSurface.h"
#include "SoftwareDriverThreads.h"
#include "xgLog.h"
#include <chrono>
#include <cstdio>
#include <cstring>

namespace xg::rhi {

    namespace
    {
        const char* _validationLayer = "VK_LAYER_KHRONOS_validation";

        VKAPI_ATTR VkBool32 VKAPI_CALL OnDebugMessage(VkDebugUtilsMessageSeverityFlagBitsEXT severity,
            VkDebugUtilsMessageTypeFlagsEXT, const VkDebugUtilsMessengerCallbackDataEXT* data, void*)
        {
            const MessageType type = (severity & VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT) ? MessageType::Error : MessageType::Warning;
            xg::Log(type, "RendererVulkan (validation): %s", data && data->pMessage ? data->pMessage : "");
            return VK_FALSE;
        }

        bool HasLayer(const char* name)
        {
            uint32_t count = 0;
            vkEnumerateInstanceLayerProperties(&count, nullptr);
            std::vector<VkLayerProperties> layers(count);
            vkEnumerateInstanceLayerProperties(&count, layers.data());
            for (const VkLayerProperties& layer : layers)
                if (std::strcmp(layer.layerName, name) == 0)
                    return true;
            return false;
        }

        bool HasInstanceExtension(const char* name)
        {
            uint32_t count = 0;
            vkEnumerateInstanceExtensionProperties(nullptr, &count, nullptr);
            std::vector<VkExtensionProperties> extensions(count);
            vkEnumerateInstanceExtensionProperties(nullptr, &count, extensions.data());
            for (const VkExtensionProperties& extension : extensions)
                if (std::strcmp(extension.extensionName, name) == 0)
                    return true;
            return false;
        }

        bool HasDeviceExtension(VkPhysicalDevice device, const char* name)
        {
            uint32_t count = 0;
            vkEnumerateDeviceExtensionProperties(device, nullptr, &count, nullptr);
            std::vector<VkExtensionProperties> extensions(count);
            vkEnumerateDeviceExtensionProperties(device, nullptr, &count, extensions.data());
            for (const VkExtensionProperties& extension : extensions)
                if (std::strcmp(extension.extensionName, name) == 0)
                    return true;
            return false;
        }

        constexpr const char* LoaderName = XG_PLATFORM_WINDOWS ? "vulkan-1.dll" : "libvulkan";

        // False when there's nothing to draw to, as while minimised.
        bool DrawableSize(const Window& window, uint32_t& width, uint32_t& height)
        {
            int pixelWidth = 0;
            int pixelHeight = 0;
            window.GetDrawableSize(&pixelWidth, &pixelHeight);
            if (pixelWidth <= 0 || pixelHeight <= 0)
                return false;
            width = static_cast<uint32_t>(pixelWidth);
            height = static_cast<uint32_t>(pixelHeight);
            return true;
        }

        double MillisecondsSince(std::chrono::steady_clock::time_point start)
        {
            return std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        }

        uint64_t AlignUp(uint64_t value, uint64_t alignment)
        {
            return (value + alignment - 1) / alignment * alignment;
        }

        VkFormat ToVk(Format format)
        {
            switch (format)
            {
            case Format::RGBA8Unorm: return VK_FORMAT_R8G8B8A8_UNORM;
            case Format::RGBA8Srgb: return VK_FORMAT_R8G8B8A8_SRGB;
            case Format::BGRA8Unorm: return VK_FORMAT_B8G8R8A8_UNORM;
            case Format::BGRA8Srgb: return VK_FORMAT_B8G8R8A8_SRGB;
            case Format::BC1Unorm: return VK_FORMAT_BC1_RGBA_UNORM_BLOCK;
            case Format::BC1Srgb: return VK_FORMAT_BC1_RGBA_SRGB_BLOCK;
            case Format::BC3Unorm: return VK_FORMAT_BC3_UNORM_BLOCK;
            case Format::BC3Srgb: return VK_FORMAT_BC3_SRGB_BLOCK;
            case Format::BC4Unorm: return VK_FORMAT_BC4_UNORM_BLOCK;
            case Format::BC5Unorm: return VK_FORMAT_BC5_UNORM_BLOCK;
            case Format::D32Float: return VK_FORMAT_D32_SFLOAT;
            case Format::R32G32Float: return VK_FORMAT_R32G32_SFLOAT;
            case Format::R32G32B32Float: return VK_FORMAT_R32G32B32_SFLOAT;
            case Format::R32G32B32A32Float: return VK_FORMAT_R32G32B32A32_SFLOAT;
            case Format::RGBA16Float: return VK_FORMAT_R16G16B16A16_SFLOAT;
            case Format::RG8Unorm: return VK_FORMAT_R8G8_UNORM;
            case Format::RG16Float: return VK_FORMAT_R16G16_SFLOAT;
            default: return VK_FORMAT_UNDEFINED;
            }
        }

        Format FromVk(VkFormat format)
        {
            switch (format)
            {
            case VK_FORMAT_R8G8B8A8_UNORM: return Format::RGBA8Unorm;
            case VK_FORMAT_R8G8B8A8_SRGB: return Format::RGBA8Srgb;
            case VK_FORMAT_B8G8R8A8_UNORM: return Format::BGRA8Unorm;
            case VK_FORMAT_B8G8R8A8_SRGB: return Format::BGRA8Srgb;
            default: return Format::Unknown;
            }
        }

        struct Access
        {
            VkPipelineStageFlags2 Stage;
            VkAccessFlags2 Mask;
            VkImageLayout Layout;
        };

        constexpr VkShaderStageFlags AllStages = VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT | VK_SHADER_STAGE_COMPUTE_BIT;

        Access TextureAccess(TextureState state)
        {
            switch (state)
            {
            case TextureState::ShaderRead:
                return { VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT | VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT, VK_ACCESS_2_SHADER_SAMPLED_READ_BIT,
                    VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL };
            case TextureState::Storage:
                return { VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT, VK_ACCESS_2_SHADER_STORAGE_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT, VK_IMAGE_LAYOUT_GENERAL };
            case TextureState::ColorTarget:
                return { VK_PIPELINE_STAGE_2_COLOR_ATTACHMENT_OUTPUT_BIT, VK_ACCESS_2_COLOR_ATTACHMENT_READ_BIT | VK_ACCESS_2_COLOR_ATTACHMENT_WRITE_BIT,
                    VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL };
            case TextureState::DepthTarget:
                return { VK_PIPELINE_STAGE_2_EARLY_FRAGMENT_TESTS_BIT | VK_PIPELINE_STAGE_2_LATE_FRAGMENT_TESTS_BIT,
                    VK_ACCESS_2_DEPTH_STENCIL_ATTACHMENT_READ_BIT | VK_ACCESS_2_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT, VK_IMAGE_LAYOUT_DEPTH_ATTACHMENT_OPTIMAL };
            case TextureState::CopySrc:
                return { VK_PIPELINE_STAGE_2_COPY_BIT, VK_ACCESS_2_TRANSFER_READ_BIT, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL };
            case TextureState::CopyDst:
                return { VK_PIPELINE_STAGE_2_COPY_BIT, VK_ACCESS_2_TRANSFER_WRITE_BIT, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL };
            default:
                return { VK_PIPELINE_STAGE_2_NONE, 0, VK_IMAGE_LAYOUT_UNDEFINED };
            }
        }

        Access BufferAccess(BufferState state)
        {
            switch (state)
            {
            case BufferState::Vertex: return { VK_PIPELINE_STAGE_2_VERTEX_ATTRIBUTE_INPUT_BIT, VK_ACCESS_2_VERTEX_ATTRIBUTE_READ_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::Index: return { VK_PIPELINE_STAGE_2_INDEX_INPUT_BIT, VK_ACCESS_2_INDEX_READ_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::Uniform:
                return { VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT | VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT, VK_ACCESS_2_UNIFORM_READ_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::CopySrc: return { VK_PIPELINE_STAGE_2_COPY_BIT, VK_ACCESS_2_TRANSFER_READ_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::CopyDst: return { VK_PIPELINE_STAGE_2_COPY_BIT, VK_ACCESS_2_TRANSFER_WRITE_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::HostRead: return { VK_PIPELINE_STAGE_2_HOST_BIT, VK_ACCESS_2_HOST_READ_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::Indirect: return { VK_PIPELINE_STAGE_2_DRAW_INDIRECT_BIT, VK_ACCESS_2_INDIRECT_COMMAND_READ_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::ShaderRead:
                return { VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT | VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT | VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT,
                    VK_ACCESS_2_SHADER_STORAGE_READ_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::VertexShaderRead:
                return { VK_PIPELINE_STAGE_2_VERTEX_ATTRIBUTE_INPUT_BIT | VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT | VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT,
                    VK_ACCESS_2_VERTEX_ATTRIBUTE_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_READ_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            case BufferState::Storage:
                return { VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT, VK_ACCESS_2_SHADER_STORAGE_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT, VK_IMAGE_LAYOUT_UNDEFINED };
            default: return { VK_PIPELINE_STAGE_2_NONE, 0, VK_IMAGE_LAYOUT_UNDEFINED };
            }
        }

        void ImageBarrier(VkCommandBuffer commands, VkImage image, VkImageAspectFlags aspect, uint32_t mipCount,
            const Access& before, const Access& after, bool discard)
        {
            VkImageMemoryBarrier2 barrier = { VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER_2 };
            barrier.srcStageMask = before.Stage;
            barrier.srcAccessMask = before.Mask;
            barrier.dstStageMask = after.Stage;
            barrier.dstAccessMask = after.Mask;
            barrier.oldLayout = discard ? VK_IMAGE_LAYOUT_UNDEFINED : before.Layout;
            barrier.newLayout = after.Layout;
            barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
            barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
            barrier.image = image;
            barrier.subresourceRange = { aspect, 0, mipCount, 0, 1 };
            VkDependencyInfo dependency = { VK_STRUCTURE_TYPE_DEPENDENCY_INFO };
            dependency.imageMemoryBarrierCount = 1;
            dependency.pImageMemoryBarriers = &barrier;
            vkCmdPipelineBarrier2(commands, &dependency);
        }
    }

    // ---- Command list ----

    void VulkanCommandList::Begin(VkCommandBuffer commands)
    {
        _commands = commands;
        _globalsBound = false;
        _computeGlobalsBound = false;
        _compute = false;
        _surface = {};
        _constants.fill(0);
        _pass.fill(0);
        _constantsSet = VK_NULL_HANDLE;
        _passSet = VK_NULL_HANDLE;
        _constantsOffset = 0;
        _passOffset = 0;
    }

    uint32_t VulkanCommandList::WriteTimestamp()
    {
        VulkanDevice::FrameContext& frame = _device._frames[_device._frame];
        if (!_device._timestampPool)
            return UINT32_MAX;
        uint32_t slot = frame.Timestamps.load(std::memory_order_relaxed);
        do
        {
            if (slot >= MaxTimestamps)
                return UINT32_MAX;
        } while (!frame.Timestamps.compare_exchange_weak(slot, slot + 1, std::memory_order_relaxed));
        vkCmdWriteTimestamp2(_commands, VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT, _device._timestampPool, _device._frame * MaxTimestamps + slot);
        return slot;
    }

    void VulkanCommandList::BeginEvent(const char* name)
    {
        if (!_device._debugUtils || !vkCmdBeginDebugUtilsLabelEXT)
            return;
        VkDebugUtilsLabelEXT label = { VK_STRUCTURE_TYPE_DEBUG_UTILS_LABEL_EXT };
        label.pLabelName = name;
        vkCmdBeginDebugUtilsLabelEXT(_commands, &label);
    }

    void VulkanCommandList::EndEvent()
    {
        if (_device._debugUtils && vkCmdEndDebugUtilsLabelEXT)
            vkCmdEndDebugUtilsLabelEXT(_commands);
    }

    void VulkanCommandList::TextureBarrier(TextureHandle texture, TextureState before, TextureState after, bool discard)
    {
        const VulkanDevice::Texture* target = _device._textures.Get(texture.Id);
        if (!target)
            return;
        ImageBarrier(_commands, target->Handle, target->Aspect, target->MipCount, TextureAccess(before), TextureAccess(after), discard);
    }

    void VulkanCommandList::AliasTexture(TextureHandle texture, TextureState, TextureState after)
    {
        const VulkanDevice::Texture* target = _device._textures.Get(texture.Id);
        if (!target)
            return;
        ImageBarrier(_commands, target->Handle, target->Aspect, target->MipCount,
            { VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT, VK_ACCESS_2_MEMORY_WRITE_BIT, VK_IMAGE_LAYOUT_UNDEFINED }, TextureAccess(after), true);
    }

    void VulkanCommandList::BufferBarrier(BufferHandle buffer, BufferState before, BufferState after)
    {
        const VulkanDevice::Buffer* target = _device._buffers.Get(buffer.Id);
        if (!target)
            return;
        const Access from = BufferAccess(before);
        const Access to = BufferAccess(after);
        VkBufferMemoryBarrier2 barrier = { VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER_2 };
        barrier.srcStageMask = from.Stage;
        barrier.srcAccessMask = from.Mask;
        barrier.dstStageMask = to.Stage;
        barrier.dstAccessMask = to.Mask;
        barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.buffer = target->Handle;
        barrier.size = VK_WHOLE_SIZE;
        VkDependencyInfo dependency = { VK_STRUCTURE_TYPE_DEPENDENCY_INFO };
        dependency.bufferMemoryBarrierCount = 1;
        dependency.pBufferMemoryBarriers = &barrier;
        vkCmdPipelineBarrier2(_commands, &dependency);
    }

    void VulkanCommandList::BeginRenderPass(const RenderPassDesc& desc)
    {
        VkRenderingAttachmentInfo color = { VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO };
        color.imageLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
        color.loadOp = desc.Color.Load == LoadOp::Load ? VK_ATTACHMENT_LOAD_OP_LOAD
            : desc.Color.Load == LoadOp::Clear ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_DONT_CARE;
        color.storeOp = desc.Color.Store == StoreOp::Store ? VK_ATTACHMENT_STORE_OP_STORE : VK_ATTACHMENT_STORE_OP_DONT_CARE;
        std::memcpy(color.clearValue.color.float32, desc.Color.Clear, sizeof(desc.Color.Clear));

        _surface = desc.Color.Surface;
        if (VulkanDevice::Surface* surface = _surface ? _device._surfaces.Get(_surface.Id) : nullptr)
        {
            ImageBarrier(_commands, surface->Images[surface->ImageIndex], VK_IMAGE_ASPECT_COLOR_BIT, 1,
                { VK_PIPELINE_STAGE_2_COLOR_ATTACHMENT_OUTPUT_BIT, 0, VK_IMAGE_LAYOUT_UNDEFINED }, TextureAccess(TextureState::ColorTarget), true);
            color.imageView = surface->Views[surface->ImageIndex];
        }
        else if (const VulkanDevice::Texture* texture = _device._textures.Get(desc.Color.Texture.Id))
        {
            color.imageView = texture->TargetView;
        }

        VkRenderingAttachmentInfo depth = { VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO };
        const VulkanDevice::Texture* depthTexture = _device._textures.Get(desc.Depth.Texture.Id);
        if (depthTexture)
        {
            depth.imageView = depthTexture->TargetView;
            depth.imageLayout = VK_IMAGE_LAYOUT_DEPTH_ATTACHMENT_OPTIMAL;
            depth.loadOp = desc.Depth.Load == LoadOp::Load ? VK_ATTACHMENT_LOAD_OP_LOAD
                : desc.Depth.Load == LoadOp::Clear ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_DONT_CARE;
            depth.storeOp = desc.Depth.Store == StoreOp::Store ? VK_ATTACHMENT_STORE_OP_STORE : VK_ATTACHMENT_STORE_OP_DONT_CARE;
            depth.clearValue.depthStencil = { desc.Depth.Clear, 0 };
        }

        VkRenderingInfo rendering = { VK_STRUCTURE_TYPE_RENDERING_INFO };
        rendering.renderArea = { { 0, 0 }, { desc.Width, desc.Height } };
        rendering.layerCount = 1;
        VkRenderingAttachmentInfo colors[MaxColorTargets] = { color };
        uint32_t colorCount = color.imageView != VK_NULL_HANDLE ? 1u : 0u;
        for (uint32_t i = 0; colorCount > 0 && i < desc.ExtraCount && i < MaxColorTargets - 1; ++i)
        {
            const VulkanDevice::Texture* texture = _device._textures.Get(desc.Extra[i].Texture.Id);
            if (!texture)
                break;
            const ColorAttachment& extra = desc.Extra[i];
            VkRenderingAttachmentInfo& attachment = colors[colorCount++];
            attachment = { VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO };
            attachment.imageView = texture->TargetView;
            attachment.imageLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
            attachment.loadOp = extra.Load == LoadOp::Load ? VK_ATTACHMENT_LOAD_OP_LOAD
                : extra.Load == LoadOp::Clear ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_DONT_CARE;
            attachment.storeOp = extra.Store == StoreOp::Store ? VK_ATTACHMENT_STORE_OP_STORE : VK_ATTACHMENT_STORE_OP_DONT_CARE;
            std::memcpy(attachment.clearValue.color.float32, extra.Clear, sizeof(extra.Clear));
        }
        rendering.colorAttachmentCount = colorCount;
        rendering.pColorAttachments = colors;
        rendering.pDepthAttachment = depthTexture ? &depth : nullptr;
        vkCmdBeginRendering(_commands, &rendering);
    }

    void VulkanCommandList::EndRenderPass()
    {
        vkCmdEndRendering(_commands);
        if (VulkanDevice::Surface* surface = _surface ? _device._surfaces.Get(_surface.Id) : nullptr)
            ImageBarrier(_commands, surface->Images[surface->ImageIndex], VK_IMAGE_ASPECT_COLOR_BIT, 1, TextureAccess(TextureState::ColorTarget),
                { VK_PIPELINE_STAGE_2_NONE, 0, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR }, false);
        _surface = {};
    }

    void VulkanCommandList::SetViewport(float x, float y, float width, float height)
    {
        const VkViewport viewport = { x, y + height, width, -height, 0.0f, 1.0f };
        vkCmdSetViewport(_commands, 0, 1, &viewport);
    }

    void VulkanCommandList::SetScissor(int32_t x, int32_t y, uint32_t width, uint32_t height)
    {
        const VkRect2D scissor = { { x, y }, { width, height } };
        vkCmdSetScissor(_commands, 0, 1, &scissor);
    }

    void VulkanCommandList::ClearDepth(int32_t x, int32_t y, uint32_t width, uint32_t height, float depth)
    {
        VkClearAttachment clear = {};
        clear.aspectMask = VK_IMAGE_ASPECT_DEPTH_BIT;
        clear.clearValue.depthStencil.depth = depth;
        const VkClearRect rect = { { { x, y }, { width, height } }, 0, 1 };
        vkCmdClearAttachments(_commands, 1, &clear, 1, &rect);
    }

    void VulkanCommandList::BindPipeline(PipelineHandle pipeline)
    {
        VulkanDevice::Pipeline bound;
        {
            std::lock_guard<std::mutex> lock(_device._pipelineMutex);
            const VulkanDevice::Pipeline* found = _device._pipelines.Get(pipeline.Id);
            if (!found)
                return;
            bound = *found;
        }
        const VulkanDevice::Pipeline* target = &bound;
        _compute = target->Compute;
        if (_compute)
        {
            vkCmdBindPipeline(_commands, VK_PIPELINE_BIND_POINT_COMPUTE, target->Handle);
            if (!_computeGlobalsBound)
            {
                vkCmdBindDescriptorSets(_commands, VK_PIPELINE_BIND_POINT_COMPUTE, _device._pipelineLayout, 0, 1, &_device._bindlessSet, 0, nullptr);
                _computeGlobalsBound = true;
                const VkDescriptorSet current = _device.CurrentArenaSet();
                if (current != VK_NULL_HANDLE && _constantsSet == current && _passSet == current)
                {
                    const uint32_t offsets[2] = { static_cast<uint32_t>(_constantsOffset), static_cast<uint32_t>(_passOffset) };
                    vkCmdBindDescriptorSets(_commands, VK_PIPELINE_BIND_POINT_COMPUTE, _device._pipelineLayout, 1, 1, &current, 2, offsets);
                }
                else
                    WriteConstants(true, true);
            }
            return;
        }
        vkCmdBindPipeline(_commands, VK_PIPELINE_BIND_POINT_GRAPHICS, target->Handle);
        if (!_globalsBound)
        {
            vkCmdBindDescriptorSets(_commands, VK_PIPELINE_BIND_POINT_GRAPHICS, _device._pipelineLayout, 0, 1, &_device._bindlessSet, 0, nullptr);
            _globalsBound = true;
        }
    }

    void VulkanCommandList::PushConstants(const void* data, uint32_t size, uint32_t offset)
    {
        vkCmdPushConstants(_commands, _device._pipelineLayout, AllStages, offset, size, data);
    }

    bool VulkanCommandList::SetConstants(const void* data, uint32_t size)
    {
        if (size > MaxConstantsBytes)
            return false;
        _constants.fill(0);
        std::memcpy(_constants.data(), data, size);
        return WriteConstants(true, false);
    }

    bool VulkanCommandList::SetPassConstants(const void* data, uint32_t size)
    {
        if (size > MaxPassConstantsBytes)
            return false;
        _pass.fill(0);
        std::memcpy(_pass.data(), data, size);
        return WriteConstants(false, true);
    }

    bool VulkanCommandList::WriteConstants(bool constants, bool pass)
    {
        for (int attempt = 0; attempt < 2; ++attempt)
        {
            const VkDescriptorSet current = _device.CurrentArenaSet();
            const bool writeConstants = constants || _constantsSet != current || current == VK_NULL_HANDLE;
            const bool writePass = pass || _passSet != current || current == VK_NULL_HANDLE;
            const uint64_t total = (writeConstants ? MaxConstantsBytes : 0) + (writePass ? MaxPassConstantsBytes : 0);
            TransientSlice slice;
            VkDescriptorSet set = VK_NULL_HANDLE;
            if (!_device.AllocateTransient(total, _device._uniformAlignment, slice, set))
                return false;
            if (set != current && !(writeConstants && writePass))
                continue;
            uint8_t* cpu = static_cast<uint8_t*>(slice.Cpu);
            uint64_t offset = slice.Offset;
            if (writeConstants)
            {
                std::memcpy(cpu, _constants.data(), MaxConstantsBytes);
                _constantsSet = set;
                _constantsOffset = offset;
                cpu += MaxConstantsBytes;
                offset += MaxConstantsBytes;
            }
            if (writePass)
            {
                std::memcpy(cpu, _pass.data(), MaxPassConstantsBytes);
                _passSet = set;
                _passOffset = offset;
            }
            const uint32_t offsets[2] = { static_cast<uint32_t>(_constantsOffset), static_cast<uint32_t>(_passOffset) };
            vkCmdBindDescriptorSets(_commands, VK_PIPELINE_BIND_POINT_GRAPHICS, _device._pipelineLayout, 1, 1, &set, 2, offsets);
            if (_computeGlobalsBound)
                vkCmdBindDescriptorSets(_commands, VK_PIPELINE_BIND_POINT_COMPUTE, _device._pipelineLayout, 1, 1, &set, 2, offsets);
            return true;
        }
        return false;
    }

    void VulkanCommandList::BindVertexBuffer(BufferHandle buffer, uint64_t offset)
    {
        if (const VulkanDevice::Buffer* target = _device._buffers.Get(buffer.Id))
            vkCmdBindVertexBuffers(_commands, 0, 1, &target->Handle, &offset);
    }

    void VulkanCommandList::BindIndexBuffer(BufferHandle buffer, uint64_t offset, IndexFormat format)
    {
        if (const VulkanDevice::Buffer* target = _device._buffers.Get(buffer.Id))
            vkCmdBindIndexBuffer(_commands, target->Handle, offset, format == IndexFormat::UInt32 ? VK_INDEX_TYPE_UINT32 : VK_INDEX_TYPE_UINT16);
    }

    void VulkanCommandList::Dispatch(uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ)
    {
        if (_compute && groupsX > 0 && groupsY > 0 && groupsZ > 0)
            vkCmdDispatch(_commands, groupsX, groupsY, groupsZ);
    }

    void VulkanCommandList::Draw(uint32_t vertexCount, uint32_t firstVertex)
    {
        vkCmdDraw(_commands, vertexCount, 1, firstVertex, 0);
    }

    void VulkanCommandList::DrawIndexed(uint32_t indexCount, uint32_t firstIndex, int32_t vertexOffset, uint32_t instanceCount)
    {
        vkCmdDrawIndexed(_commands, indexCount, instanceCount, firstIndex, vertexOffset, 0);
    }

    void VulkanCommandList::DrawIndexedIndirect(BufferHandle arguments, uint64_t offset)
    {
        if (const VulkanDevice::Buffer* target = _device._buffers.Get(arguments.Id))
            vkCmdDrawIndexedIndirect(_commands, target->Handle, offset, 1, sizeof(DrawIndexedArguments));
    }

    void VulkanCommandList::CopyBuffer(BufferHandle source, uint64_t sourceOffset, BufferHandle destination, uint64_t destinationOffset, uint64_t size)
    {
        const VulkanDevice::Buffer* from = _device._buffers.Get(source.Id);
        const VulkanDevice::Buffer* to = _device._buffers.Get(destination.Id);
        if (!from || !to)
            return;
        const VkBufferCopy region = { sourceOffset, destinationOffset, size };
        vkCmdCopyBuffer(_commands, from->Handle, to->Handle, 1, &region);
    }

    void VulkanCommandList::CopyBufferToTexture(BufferHandle source, uint64_t sourceOffset, TextureHandle destination, uint32_t mip,
        int32_t x, int32_t y, uint32_t width, uint32_t height)
    {
        const VulkanDevice::Buffer* from = _device._buffers.Get(source.Id);
        const VulkanDevice::Texture* to = _device._textures.Get(destination.Id);
        if (!from || !to)
            return;
        VkBufferImageCopy region = {};
        region.bufferOffset = sourceOffset;
        region.imageSubresource = { to->Aspect, mip, 0, 1 };
        region.imageOffset = { x, y, 0 };
        region.imageExtent = { width, height, 1 };
        vkCmdCopyBufferToImage(_commands, from->Handle, to->Handle, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
    }

    void VulkanCommandList::CopyTextureToBuffer(TextureHandle source, BufferHandle destination, uint64_t destinationOffset, uint32_t width, uint32_t height)
    {
        const VulkanDevice::Texture* from = _device._textures.Get(source.Id);
        const VulkanDevice::Buffer* to = _device._buffers.Get(destination.Id);
        if (!from || !to)
            return;
        VkBufferImageCopy region = {};
        region.bufferOffset = destinationOffset;
        region.imageSubresource = { from->Aspect, 0, 0, 1 };
        region.imageExtent = { width, height, 1 };
        vkCmdCopyImageToBuffer(_commands, from->Handle, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, to->Handle, 1, &region);
    }

    void VulkanCommandList::CopyTextureRegionToBuffer(TextureHandle source, int32_t x, int32_t y, uint32_t width, uint32_t height,
        BufferHandle destination, uint64_t offset, uint32_t rowPitch)
    {
        const VulkanDevice::Texture* from = _device._textures.Get(source.Id);
        const VulkanDevice::Buffer* to = _device._buffers.Get(destination.Id);
        const uint32_t texel = from ? TexelBytes(from->ImageFormat) : 0;
        if (!from || !to || texel == 0 || width == 0 || height == 0 || x < 0 || y < 0 || rowPitch % texel != 0)
            return;
        VkBufferImageCopy region = {};
        region.bufferOffset = offset;
        region.bufferRowLength = rowPitch / texel;
        region.imageSubresource = { from->Aspect & VK_IMAGE_ASPECT_DEPTH_BIT ? VkImageAspectFlags(VK_IMAGE_ASPECT_DEPTH_BIT) : from->Aspect, 0, 0, 1 };
        region.imageOffset = { x, y, 0 };
        region.imageExtent = { width, height, 1 };
        vkCmdCopyImageToBuffer(_commands, from->Handle, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, to->Handle, 1, &region);
    }

    // ---- Device ----

    VulkanDevice::~VulkanDevice()
    {
        if (_device)
        {
            vkDeviceWaitIdle(_device);
            if (_upload)
                vkEndCommandBuffer(_upload->_commands);
            _upload = nullptr;
            ReleaseRetired(true);

            _surfaces.ForEachAlive([&](Surface& surface) { DestroySurfaceObjects(surface); });
            _pipelines.ForEachAlive([&](Pipeline& pipeline) {
                if (pipeline.Handle)
                    vkDestroyPipeline(_device, pipeline.Handle, nullptr);
            });
            _textures.ForEachAlive([&](Texture& texture) { FreeTexture(texture); });
            _heaps.ForEachAlive([&](Heap& heap) {
                if (heap.Allocation)
                    vmaFreeMemory(_allocator, heap.Allocation);
            });
            _buffers.ForEachAlive([&](Buffer& buffer) { FreeBuffer(buffer); });

            if (_constantsPool) vkDestroyDescriptorPool(_device, _constantsPool, nullptr);
            if (_bindlessPool) vkDestroyDescriptorPool(_device, _bindlessPool, nullptr);
            if (_pipelineLayout) vkDestroyPipelineLayout(_device, _pipelineLayout, nullptr);
            if (_constantsLayout) vkDestroyDescriptorSetLayout(_device, _constantsLayout, nullptr);
            if (_bindlessLayout) vkDestroyDescriptorSetLayout(_device, _bindlessLayout, nullptr);
            for (VkSampler sampler : _samplers)
                if (sampler) vkDestroySampler(_device, sampler, nullptr);
            for (FrameContext& frame : _frames)
                for (VkCommandPool pool : frame.Pools)
                    vkDestroyCommandPool(_device, pool, nullptr);
            if (_timestampPool) vkDestroyQueryPool(_device, _timestampPool, nullptr);
            if (_pipelineCache) vkDestroyPipelineCache(_device, _pipelineCache, nullptr);
            if (_timeline) vkDestroySemaphore(_device, _timeline, nullptr);
            if (_allocator) vmaDestroyAllocator(_allocator);
            vkDestroyDevice(_device, nullptr);
            _device = VK_NULL_HANDLE;
        }
        if (_instance)
        {
            _surfaces.ForEachAlive([&](Surface& surface) {
                if (surface.Handle)
                    vkDestroySurfaceKHR(_instance, surface.Handle, nullptr);
            });
            if (_debugMessenger)
                vkDestroyDebugUtilsMessengerEXT(_instance, _debugMessenger, nullptr);
            vkDestroyInstance(_instance, nullptr);
            _instance = VK_NULL_HANDLE;
        }
    }

    bool VulkanDevice::Check(VkResult result, const char* what) const
    {
        if (result == VK_SUCCESS)
            return true;
        xg::Log(xg::MessageType::Error, "RendererVulkan: %s failed (VkResult=%d)", what, static_cast<int>(result));
        return false;
    }

    void VulkanDevice::SetObjectName(VkObjectType type, uint64_t handle, const char* name)
    {
        if (!_debugUtils || !vkSetDebugUtilsObjectNameEXT || handle == 0 || !name)
            return;
        VkDebugUtilsObjectNameInfoEXT info = { VK_STRUCTURE_TYPE_DEBUG_UTILS_OBJECT_NAME_INFO_EXT };
        info.objectType = type;
        info.objectHandle = handle;
        info.pObjectName = name;
        vkSetDebugUtilsObjectNameEXT(_device, &info);
    }

    bool VulkanDevice::Initialize(const AdapterChoice& choice)
    {
        _caps.Shaders = ShaderFormat::SPIRV;
        if (!CreateInstance() || !PickPhysicalDevice(choice) || !CreateLogicalDevice() || !CreateAllocator() || !CreateFrames() || !CreateBindingModel())
            return false;
        CreateTimestamps();
        VkPipelineCacheCreateInfo cacheInfo = { VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO };
        _caps.PipelineCache = vkCreatePipelineCache(_device, &cacheInfo, nullptr, &_pipelineCache) == VK_SUCCESS;
        BeginFrame();
        return true;
    }

    bool VulkanDevice::CreateInstance()
    {
        LimitSoftwareDriverThreads();
        if (volkInitialize() != VK_SUCCESS)
        {
            xg::Log(xg::MessageType::Error, "RendererVulkan: Vulkan loader (%s) not found", LoaderName);
            return false;
        }
        if (volkGetInstanceVersion() < VK_API_VERSION_1_3)
        {
            xg::Log(xg::MessageType::Error, "RendererVulkan: Vulkan 1.3 is required");
            return false;
        }

        _surfaceSource = FindSurfaceSource(_window);
        if (!_surfaceSource)
        {
            xg::Log(xg::MessageType::Error, "RendererVulkan: can't draw into windows of the window system \"%s\"", _window.GetWindowSystem());
            return false;
        }
        if (!HasInstanceExtension(_surfaceSource->Extension))
        {
            xg::Log(xg::MessageType::Error, "RendererVulkan: no Vulkan driver can draw into this window (%s is missing); is one installed?", _surfaceSource->Extension);
            return false;
        }

        std::vector<const char*> extensions = { VK_KHR_SURFACE_EXTENSION_NAME, _surfaceSource->Extension };
        std::vector<const char*> layers;
        bool debugUtils = false;
#ifdef _DEBUG
        if (HasLayer(_validationLayer))
            layers.push_back(_validationLayer);
        if (HasInstanceExtension(VK_EXT_DEBUG_UTILS_EXTENSION_NAME))
        {
            extensions.push_back(VK_EXT_DEBUG_UTILS_EXTENSION_NAME);
            debugUtils = true;
        }
#endif

        VkApplicationInfo app = { VK_STRUCTURE_TYPE_APPLICATION_INFO };
        app.pApplicationName = "xgEngine";
        app.pEngineName = "xgEngine";
        app.apiVersion = VK_API_VERSION_1_3;
        VkInstanceCreateInfo info = { VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO };
        info.pApplicationInfo = &app;
        info.enabledExtensionCount = static_cast<uint32_t>(extensions.size());
        info.ppEnabledExtensionNames = extensions.data();
        info.enabledLayerCount = static_cast<uint32_t>(layers.size());
        info.ppEnabledLayerNames = layers.data();
        if (!Check(vkCreateInstance(&info, nullptr, &_instance), "vkCreateInstance"))
            return false;
        volkLoadInstanceOnly(_instance);

        if (debugUtils)
        {
            VkDebugUtilsMessengerCreateInfoEXT messenger = { VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CREATE_INFO_EXT };
            messenger.messageSeverity = VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT | VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT;
            messenger.messageType = VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT | VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT
                | VK_DEBUG_UTILS_MESSAGE_TYPE_PERFORMANCE_BIT_EXT;
            messenger.pfnUserCallback = OnDebugMessage;
            vkCreateDebugUtilsMessengerEXT(_instance, &messenger, nullptr, &_debugMessenger);
            _debugUtils = true;
        }
        if (!layers.empty())
            xg::Log(xg::MessageType::Info, "RendererVulkan: validation layer enabled");
        return true;
    }

    // Whether a GPU can present is asked for a surface, so this makes one that only serves that question.
    bool VulkanDevice::PickPhysicalDevice(const AdapterChoice& choice)
    {
        VkSurfaceKHR probe = VK_NULL_HANDLE;
        if (!Check(_surfaceSource->Create(_instance, _window, probe), "Creating the window's surface"))
            return false;
        const bool picked = PickPhysicalDevice(choice, probe);
        vkDestroySurfaceKHR(_instance, probe, nullptr);
        return picked;
    }

    bool VulkanDevice::PickPhysicalDevice(const AdapterChoice& choice, VkSurfaceKHR surface)
    {
        uint32_t count = 0;
        vkEnumeratePhysicalDevices(_instance, &count, nullptr);
        std::vector<VkPhysicalDevice> devices(count);
        vkEnumeratePhysicalDevices(_instance, &count, devices.data());

        int bestScore = -1;
        const char* missing = nullptr;
        bool softwareLeftOut = false;
        for (VkPhysicalDevice device : devices)
        {
            VkPhysicalDeviceProperties properties = {};
            vkGetPhysicalDeviceProperties(device, &properties);
            if (properties.apiVersion < VK_API_VERSION_1_3 || !HasDeviceExtension(device, VK_KHR_SWAPCHAIN_EXTENSION_NAME))
                continue;
            const bool software = properties.deviceType == VK_PHYSICAL_DEVICE_TYPE_CPU;
            if (!(software ? choice.Software : choice.GraphicsCards))
            {
                softwareLeftOut |= software;
                continue;
            }

            VkPhysicalDeviceVulkan12Features features12 = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES };
            VkPhysicalDeviceVulkan13Features features13 = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES };
            features13.pNext = &features12;
            VkPhysicalDeviceFeatures2 features = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2 };
            features.pNext = &features13;
            vkGetPhysicalDeviceFeatures2(device, &features);
            const char* lacks = !features.features.shaderClipDistance ? "clip distances"
                : !features13.dynamicRendering ? "dynamic rendering"
                : !features13.synchronization2 ? "synchronization2"
                : !features12.timelineSemaphore ? "timeline semaphores"
                : !features12.runtimeDescriptorArray ? "runtime descriptor arrays"
                : !features12.descriptorBindingPartiallyBound ? "partially bound descriptors"
                : !features12.descriptorBindingSampledImageUpdateAfterBind ? "update-after-bind sampled images"
                : !features12.descriptorBindingStorageImageUpdateAfterBind ? "update-after-bind storage images"
                : !features12.descriptorBindingStorageBufferUpdateAfterBind ? "update-after-bind storage buffers"
                : !features12.descriptorBindingUpdateUnusedWhilePending ? "update-unused-while-pending descriptors" : nullptr;
            if (lacks)
            {
                missing = lacks;
                continue;
            }

            uint32_t familyCount = 0;
            vkGetPhysicalDeviceQueueFamilyProperties(device, &familyCount, nullptr);
            std::vector<VkQueueFamilyProperties> families(familyCount);
            vkGetPhysicalDeviceQueueFamilyProperties(device, &familyCount, families.data());
            uint32_t family = UINT32_MAX;
            for (uint32_t i = 0; i < familyCount; ++i)
            {
                VkBool32 presents = VK_FALSE;
                if (families[i].queueFlags & VK_QUEUE_GRAPHICS_BIT)
                    vkGetPhysicalDeviceSurfaceSupportKHR(device, i, surface, &presents);
                if (presents)
                {
                    family = i;
                    break;
                }
            }
            if (family == UINT32_MAX)
                continue;

            const int score = properties.deviceType == VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU ? 3
                : properties.deviceType == VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU ? 2 : software ? 0 : 1;
            if (score > bestScore)
            {
                bestScore = score;
                _physicalDevice = device;
                _queueFamily = family;
            }
        }

        if (!_physicalDevice)
        {
            if (missing)
                xg::Log(xg::MessageType::Error, "RendererVulkan: no usable GPU; the best candidate lacks %s", missing);
            else if (softwareLeftOut)
                xg::Log(xg::MessageType::Error, "RendererVulkan: no graphics card with Vulkan 1.3, and drawing without one is off (SoftwareRendering)");
            else
                xg::Log(xg::MessageType::Error, "RendererVulkan: no GPU with Vulkan 1.3 that can present to the window");
            return false;
        }

        VkPhysicalDeviceVulkan12Properties properties12 = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_PROPERTIES };
        VkPhysicalDeviceProperties2 properties = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2 };
        properties.pNext = &properties12;
        vkGetPhysicalDeviceProperties2(_physicalDevice, &properties);
        std::snprintf(_caps.AdapterName, sizeof(_caps.AdapterName), "%s", properties.properties.deviceName);
        _caps.Software = properties.properties.deviceType == VK_PHYSICAL_DEVICE_TYPE_CPU;
        _vendorId = properties.properties.vendorID;
        _deviceId = properties.properties.deviceID;
        std::memcpy(_cacheUUID, properties.properties.pipelineCacheUUID, VK_UUID_SIZE);
        std::snprintf(_caps.PipelineCacheName, sizeof(_caps.PipelineCacheName), "vk-%04x-%04x", _vendorId, _deviceId);
        _uniformAlignment = (std::max)(properties.properties.limits.minUniformBufferOffsetAlignment, static_cast<VkDeviceSize>(16));
        _bindlessCount = (std::min)({ MaxBindlessTextures, properties12.maxDescriptorSetUpdateAfterBindSampledImages,
            properties12.maxPerStageDescriptorUpdateAfterBindSampledImages });
        _caps.Bindless = true;
        _caps.MaxBindlessTextures = _bindlessCount;
        _caps.IndirectDraw = true;
        _caps.PlacedTextures = true;
        return true;
    }

    bool VulkanDevice::CreateLogicalDevice()
    {
        const float priority = 1.0f;
        VkDeviceQueueCreateInfo queueInfo = { VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO };
        queueInfo.queueFamilyIndex = _queueFamily;
        queueInfo.queueCount = 1;
        queueInfo.pQueuePriorities = &priority;

        VkPhysicalDeviceVulkan12Features supported12 = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES };
        VkPhysicalDeviceFeatures2 supported = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2 };
        supported.pNext = &supported12;
        vkGetPhysicalDeviceFeatures2(_physicalDevice, &supported);
        _caps.TextureCompressionBC = supported.features.textureCompressionBC == VK_TRUE;
        _caps.IndirectCount = supported12.drawIndirectCount == VK_TRUE;

        VkPhysicalDeviceVulkan12Features features12 = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES };
        features12.timelineSemaphore = VK_TRUE;
        features12.runtimeDescriptorArray = VK_TRUE;
        features12.descriptorBindingPartiallyBound = VK_TRUE;
        features12.descriptorBindingSampledImageUpdateAfterBind = VK_TRUE;
        features12.descriptorBindingStorageImageUpdateAfterBind = VK_TRUE;
        features12.descriptorBindingStorageBufferUpdateAfterBind = VK_TRUE;
        features12.descriptorBindingUpdateUnusedWhilePending = VK_TRUE;
        features12.shaderStorageBufferArrayNonUniformIndexing = supported12.shaderStorageBufferArrayNonUniformIndexing;
        features12.shaderStorageImageArrayNonUniformIndexing = supported12.shaderStorageImageArrayNonUniformIndexing;
        features12.shaderSampledImageArrayNonUniformIndexing = supported12.shaderSampledImageArrayNonUniformIndexing;
        features12.drawIndirectCount = supported12.drawIndirectCount;
        features12.hostQueryReset = supported12.hostQueryReset;
        _hostQueryReset = supported12.hostQueryReset == VK_TRUE;
        VkPhysicalDeviceVulkan13Features features13 = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES };
        features13.pNext = &features12;
        features13.dynamicRendering = VK_TRUE;
        features13.synchronization2 = VK_TRUE;
        VkPhysicalDeviceFeatures2 features = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2 };
        features.pNext = &features13;
        features.features.textureCompressionBC = _caps.TextureCompressionBC ? VK_TRUE : VK_FALSE;
        features.features.fullDrawIndexUint32 = supported.features.fullDrawIndexUint32;
        _caps.FullIndexRange = supported.features.fullDrawIndexUint32 == VK_TRUE;
        features.features.shaderClipDistance = VK_TRUE;
        features.features.depthClamp = supported.features.depthClamp;
        _depthClamp = supported.features.depthClamp == VK_TRUE;
        features.features.fillModeNonSolid = supported.features.fillModeNonSolid;
        _wireframe = supported.features.fillModeNonSolid == VK_TRUE;
        features.features.samplerAnisotropy = supported.features.samplerAnisotropy;
        if (supported.features.samplerAnisotropy)
        {
            VkPhysicalDeviceProperties properties = {};
            vkGetPhysicalDeviceProperties(_physicalDevice, &properties);
            _maxAnisotropy = (std::min)(static_cast<float>(MaxAnisotropy), properties.limits.maxSamplerAnisotropy);
        }
        features.features.shaderStorageImageReadWithoutFormat = supported.features.shaderStorageImageReadWithoutFormat;
        features.features.shaderStorageImageWriteWithoutFormat = supported.features.shaderStorageImageWriteWithoutFormat;

        const char* extensions[] = { VK_KHR_SWAPCHAIN_EXTENSION_NAME };
        VkDeviceCreateInfo info = { VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO };
        info.pNext = &features;
        info.queueCreateInfoCount = 1;
        info.pQueueCreateInfos = &queueInfo;
        info.enabledExtensionCount = 1;
        info.ppEnabledExtensionNames = extensions;
        if (!Check(vkCreateDevice(_physicalDevice, &info, nullptr, &_device), "vkCreateDevice"))
            return false;
        volkLoadDevice(_device);
        vkGetDeviceQueue(_device, _queueFamily, 0, &_queue);
        return true;
    }

    bool VulkanDevice::CreateAllocator()
    {
        VmaVulkanFunctions functions = {};
        functions.vkGetInstanceProcAddr = vkGetInstanceProcAddr;
        functions.vkGetDeviceProcAddr = vkGetDeviceProcAddr;
        VmaAllocatorCreateInfo info = {};
        info.vulkanApiVersion = VK_API_VERSION_1_3;
        info.physicalDevice = _physicalDevice;
        info.device = _device;
        info.instance = _instance;
        info.pVulkanFunctions = &functions;
        return Check(vmaCreateAllocator(&info, &_allocator), "vmaCreateAllocator");
    }

    bool VulkanDevice::CreateFrames()
    {
        VkSemaphoreTypeCreateInfo typeInfo = { VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO };
        typeInfo.semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE;
        VkSemaphoreCreateInfo semaphoreInfo = { VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO };
        semaphoreInfo.pNext = &typeInfo;
        if (!Check(vkCreateSemaphore(_device, &semaphoreInfo, nullptr, &_timeline), "vkCreateSemaphore (timeline)"))
            return false;
        SetObjectName(VK_OBJECT_TYPE_SEMAPHORE, reinterpret_cast<uint64_t>(_timeline), "Frame Timeline");
        _nextValue = 1;
        return true;
    }

    bool VulkanDevice::CreateTimestamps()
    {
        VkPhysicalDeviceProperties properties = {};
        vkGetPhysicalDeviceProperties(_physicalDevice, &properties);
        uint32_t familyCount = 0;
        vkGetPhysicalDeviceQueueFamilyProperties(_physicalDevice, &familyCount, nullptr);
        std::vector<VkQueueFamilyProperties> families(familyCount);
        vkGetPhysicalDeviceQueueFamilyProperties(_physicalDevice, &familyCount, families.data());
        const uint32_t validBits = _queueFamily < familyCount ? families[_queueFamily].timestampValidBits : 0;
        if (!_hostQueryReset || validBits == 0 || properties.limits.timestampPeriod <= 0.0f)
            return false;
        VkQueryPoolCreateInfo info = { VK_STRUCTURE_TYPE_QUERY_POOL_CREATE_INFO };
        info.queryType = VK_QUERY_TYPE_TIMESTAMP;
        info.queryCount = MaxTimestamps * FramesInFlight;
        if (!Check(vkCreateQueryPool(_device, &info, nullptr, &_timestampPool), "vkCreateQueryPool (timestamps)"))
            return false;
        SetObjectName(VK_OBJECT_TYPE_QUERY_POOL, reinterpret_cast<uint64_t>(_timestampPool), "Timestamps");
        vkResetQueryPool(_device, _timestampPool, 0, info.queryCount);
        _timestampMask = validBits >= 64 ? ~0ull : (1ull << validBits) - 1;
        _ticksPerMs = 1.0e6 / static_cast<double>(properties.limits.timestampPeriod);
        _caps.Timestamps = true;
        return true;
    }

    uint32_t VulkanDevice::ReadTimestamps(uint64_t& frame, const uint64_t*& ticks, double& ticksPerMs)
    {
        frame = _timestampResultFrame;
        ticks = _timestampResults.data();
        ticksPerMs = _ticksPerMs;
        return static_cast<uint32_t>(_timestampResults.size());
    }

    bool VulkanDevice::CreateBindingModel()
    {
        for (uint32_t i = 0; i < SamplerCount; ++i)
        {
            VkSamplerCreateInfo samplerInfo = { VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO };
            samplerInfo.magFilter = VK_FILTER_LINEAR;
            samplerInfo.minFilter = VK_FILTER_LINEAR;
            samplerInfo.mipmapMode = VK_SAMPLER_MIPMAP_MODE_LINEAR;
            const VkSamplerAddressMode mode = i == SamplerLinearClamp ? VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE : VK_SAMPLER_ADDRESS_MODE_REPEAT;
            samplerInfo.addressModeU = mode;
            samplerInfo.addressModeV = mode;
            samplerInfo.addressModeW = mode;
            samplerInfo.maxLod = VK_LOD_CLAMP_NONE;
            samplerInfo.anisotropyEnable = i == SamplerAnisotropicWrap && _maxAnisotropy > 1.0f ? VK_TRUE : VK_FALSE;
            samplerInfo.maxAnisotropy = samplerInfo.anisotropyEnable ? _maxAnisotropy : 1.0f;
            if (!Check(vkCreateSampler(_device, &samplerInfo, nullptr, &_samplers[i]), "vkCreateSampler"))
                return false;
        }

        VkDescriptorSetLayoutBinding bindless[4] = {};
        bindless[0].binding = 0;
        bindless[0].descriptorType = VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE;
        bindless[0].descriptorCount = _bindlessCount;
        bindless[0].stageFlags = AllStages;
        bindless[1].binding = 1;
        bindless[1].descriptorType = VK_DESCRIPTOR_TYPE_SAMPLER;
        bindless[1].descriptorCount = SamplerCount;
        bindless[1].stageFlags = AllStages;
        bindless[1].pImmutableSamplers = _samplers;
        bindless[2].binding = 2;
        bindless[2].descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_IMAGE;
        bindless[2].descriptorCount = MaxStorageTextures;
        bindless[2].stageFlags = AllStages;
        bindless[3].binding = 3;
        bindless[3].descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;
        bindless[3].descriptorCount = MaxBindlessBuffers;
        bindless[3].stageFlags = AllStages;
        const VkDescriptorBindingFlags bindingFlags[4] = {
            VK_DESCRIPTOR_BINDING_PARTIALLY_BOUND_BIT | VK_DESCRIPTOR_BINDING_UPDATE_AFTER_BIND_BIT | VK_DESCRIPTOR_BINDING_UPDATE_UNUSED_WHILE_PENDING_BIT,
            0,
            VK_DESCRIPTOR_BINDING_PARTIALLY_BOUND_BIT | VK_DESCRIPTOR_BINDING_UPDATE_AFTER_BIND_BIT | VK_DESCRIPTOR_BINDING_UPDATE_UNUSED_WHILE_PENDING_BIT,
            VK_DESCRIPTOR_BINDING_PARTIALLY_BOUND_BIT | VK_DESCRIPTOR_BINDING_UPDATE_AFTER_BIND_BIT | VK_DESCRIPTOR_BINDING_UPDATE_UNUSED_WHILE_PENDING_BIT,
        };
        VkDescriptorSetLayoutBindingFlagsCreateInfo flagsInfo = { VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_BINDING_FLAGS_CREATE_INFO };
        flagsInfo.bindingCount = 4;
        flagsInfo.pBindingFlags = bindingFlags;
        VkDescriptorSetLayoutCreateInfo bindlessInfo = { VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO };
        bindlessInfo.pNext = &flagsInfo;
        bindlessInfo.flags = VK_DESCRIPTOR_SET_LAYOUT_CREATE_UPDATE_AFTER_BIND_POOL_BIT;
        bindlessInfo.bindingCount = 4;
        bindlessInfo.pBindings = bindless;
        if (!Check(vkCreateDescriptorSetLayout(_device, &bindlessInfo, nullptr, &_bindlessLayout), "vkCreateDescriptorSetLayout (bindless)"))
            return false;

        VkDescriptorSetLayoutBinding constants[2] = {};
        for (uint32_t i = 0; i < 2; ++i)
        {
            constants[i].binding = i;
            constants[i].descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC;
            constants[i].descriptorCount = 1;
            constants[i].stageFlags = AllStages;
        }
        VkDescriptorSetLayoutCreateInfo constantsInfo = { VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO };
        constantsInfo.bindingCount = 2;
        constantsInfo.pBindings = constants;
        if (!Check(vkCreateDescriptorSetLayout(_device, &constantsInfo, nullptr, &_constantsLayout), "vkCreateDescriptorSetLayout (constants)"))
            return false;

        const VkDescriptorSetLayout layouts[2] = { _bindlessLayout, _constantsLayout };
        const VkPushConstantRange push = { AllStages, 0, PushConstantBytes };
        VkPipelineLayoutCreateInfo layoutInfo = { VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO };
        layoutInfo.setLayoutCount = 2;
        layoutInfo.pSetLayouts = layouts;
        layoutInfo.pushConstantRangeCount = 1;
        layoutInfo.pPushConstantRanges = &push;
        if (!Check(vkCreatePipelineLayout(_device, &layoutInfo, nullptr, &_pipelineLayout), "vkCreatePipelineLayout"))
            return false;

        const VkDescriptorPoolSize bindlessSizes[4] = { { VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE, _bindlessCount }, { VK_DESCRIPTOR_TYPE_SAMPLER, SamplerCount },
            { VK_DESCRIPTOR_TYPE_STORAGE_IMAGE, MaxStorageTextures }, { VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, MaxBindlessBuffers } };
        VkDescriptorPoolCreateInfo bindlessPool = { VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO };
        bindlessPool.flags = VK_DESCRIPTOR_POOL_CREATE_UPDATE_AFTER_BIND_BIT;
        bindlessPool.maxSets = 1;
        bindlessPool.poolSizeCount = 4;
        bindlessPool.pPoolSizes = bindlessSizes;
        if (!Check(vkCreateDescriptorPool(_device, &bindlessPool, nullptr, &_bindlessPool), "vkCreateDescriptorPool (bindless)"))
            return false;
        VkDescriptorSetAllocateInfo allocInfo = { VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO };
        allocInfo.descriptorPool = _bindlessPool;
        allocInfo.descriptorSetCount = 1;
        allocInfo.pSetLayouts = &_bindlessLayout;
        if (!Check(vkAllocateDescriptorSets(_device, &allocInfo, &_bindlessSet), "vkAllocateDescriptorSets (bindless)"))
            return false;
        SetObjectName(VK_OBJECT_TYPE_DESCRIPTOR_SET, reinterpret_cast<uint64_t>(_bindlessSet), "Bindless Textures");

        const VkDescriptorPoolSize constantsSize = { VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, ConstantsSets * 2 };
        VkDescriptorPoolCreateInfo constantsPool = { VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO };
        constantsPool.flags = VK_DESCRIPTOR_POOL_CREATE_FREE_DESCRIPTOR_SET_BIT;
        constantsPool.maxSets = ConstantsSets;
        constantsPool.poolSizeCount = 1;
        constantsPool.pPoolSizes = &constantsSize;
        if (!Check(vkCreateDescriptorPool(_device, &constantsPool, nullptr, &_constantsPool), "vkCreateDescriptorPool (constants)"))
            return false;

        _freeBindless.reserve(_bindlessCount);
        for (uint32_t i = _bindlessCount; i > 0; --i)
            _freeBindless.push_back(i - 1);
        _freeStorage.reserve(MaxStorageTextures);
        for (uint32_t i = MaxStorageTextures; i > 0; --i)
            _freeStorage.push_back(i - 1);
        _freeBuffers.reserve(MaxBindlessBuffers);
        for (uint32_t i = MaxBindlessBuffers; i > 0; --i)
            _freeBuffers.push_back(i - 1);
        return true;
    }

    VkDescriptorSet VulkanDevice::CreateConstantsSet(VkBuffer buffer)
    {
        VkDescriptorSetAllocateInfo allocInfo = { VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO };
        allocInfo.descriptorPool = _constantsPool;
        allocInfo.descriptorSetCount = 1;
        allocInfo.pSetLayouts = &_constantsLayout;
        VkDescriptorSet set = VK_NULL_HANDLE;
        if (vkAllocateDescriptorSets(_device, &allocInfo, &set) != VK_SUCCESS)
        {
            ReleaseRetired(false);
            if (!Check(vkAllocateDescriptorSets(_device, &allocInfo, &set), "vkAllocateDescriptorSets (constants)"))
                return VK_NULL_HANDLE;
        }
        const VkDescriptorBufferInfo bufferInfo[2] = { { buffer, 0, MaxConstantsBytes }, { buffer, 0, MaxPassConstantsBytes } };
        VkWriteDescriptorSet writes[2] = {};
        for (uint32_t i = 0; i < 2; ++i)
        {
            writes[i].sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
            writes[i].dstSet = set;
            writes[i].dstBinding = i;
            writes[i].descriptorCount = 1;
            writes[i].descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC;
            writes[i].pBufferInfo = &bufferInfo[i];
        }
        vkUpdateDescriptorSets(_device, 2, writes, 0, nullptr);
        return set;
    }

    uint64_t VulkanDevice::SubmitCommands(const VkCommandBuffer* commands, uint32_t count, VkSemaphore wait, VkSemaphore signal)
    {
        const uint64_t value = _nextValue;
        std::vector<VkCommandBufferSubmitInfo> commandInfos(count, VkCommandBufferSubmitInfo{ VK_STRUCTURE_TYPE_COMMAND_BUFFER_SUBMIT_INFO });
        for (uint32_t i = 0; i < count; ++i)
            commandInfos[i].commandBuffer = commands[i];
        VkSemaphoreSubmitInfo waitInfo = { VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO };
        waitInfo.semaphore = wait;
        waitInfo.stageMask = VK_PIPELINE_STAGE_2_COLOR_ATTACHMENT_OUTPUT_BIT;
        VkSemaphoreSubmitInfo signalInfos[2] = {};
        signalInfos[0] = { VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO };
        signalInfos[0].semaphore = _timeline;
        signalInfos[0].value = value;
        signalInfos[0].stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        signalInfos[1] = { VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO };
        signalInfos[1].semaphore = signal;
        signalInfos[1].stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        VkSubmitInfo2 submit = { VK_STRUCTURE_TYPE_SUBMIT_INFO_2 };
        submit.waitSemaphoreInfoCount = wait ? 1u : 0u;
        submit.pWaitSemaphoreInfos = &waitInfo;
        submit.commandBufferInfoCount = count;
        submit.pCommandBufferInfos = commandInfos.data();
        submit.signalSemaphoreInfoCount = signal ? 2u : 1u;
        submit.pSignalSemaphoreInfos = signalInfos;
        if (!Check(vkQueueSubmit2(_queue, 1, &submit, VK_NULL_HANDLE), "vkQueueSubmit2"))
            return 0;
        ++_nextValue;
        return value;
    }

    uint64_t VulkanDevice::Signal()
    {
        if (!FlushUploads())
            return 0;
        return SubmitCommands(nullptr, 0, VK_NULL_HANDLE, VK_NULL_HANDLE);
    }

    bool VulkanDevice::WaitForValue(uint64_t value)
    {
        if (value == 0)
            return true;
        VkSemaphoreWaitInfo info = { VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO };
        info.semaphoreCount = 1;
        info.pSemaphores = &_timeline;
        info.pValues = &value;
        return Check(vkWaitSemaphores(_device, &info, UINT64_MAX), "vkWaitSemaphores");
    }

    bool VulkanDevice::Flush()
    {
        if (!_device)
            return false;
        const uint64_t value = Signal();
        if (value == 0 || !WaitForValue(value))
            return false;
        ReleaseRetired(false);
        return true;
    }

    void VulkanDevice::BeginFrame()
    {
        FrameContext& frame = _frames[_frame];
        const auto start = std::chrono::steady_clock::now();
        WaitForValue(frame.Value);
        _lastWaitMs = MillisecondsSince(start);
        if (frame.Timestamps > 0 && _timestampPool)
        {
            const uint32_t first = _frame * MaxTimestamps;
            std::vector<uint64_t> results(frame.Timestamps);
            if (vkGetQueryPoolResults(_device, _timestampPool, first, frame.Timestamps, results.size() * sizeof(uint64_t), results.data(), sizeof(uint64_t),
                    VK_QUERY_RESULT_64_BIT) == VK_SUCCESS)
            {
                for (uint64_t& value : results)
                    value &= _timestampMask;
                _timestampResults = std::move(results);
                _timestampResultFrame = frame.TimestampFrame;
            }
            vkResetQueryPool(_device, _timestampPool, first, frame.Timestamps);
            frame.Timestamps = 0;
        }
        for (uint32_t i = 0; i < frame.Used; ++i)
            vkResetCommandPool(_device, frame.Pools[i], 0);
        frame.Used = 0;
        frame.ArenaOffset = 0;
        ReleaseRetired(false);
    }

    void VulkanDevice::EndFrame()
    {
        for (const auto& [arena, set] : _frames[_frame].OldArenas)
        {
            DestroyBuffer(arena);
            RetireConstantsSet(set);
        }
        _frames[_frame].OldArenas.clear();
        _frames[_frame].TimestampFrame = _frameIndex;
        _frames[_frame].Value = Signal();
        ++_frameIndex;
        _frame = (_frame + 1) % FramesInFlight;
        BeginFrame();
    }

    VulkanCommandList* VulkanDevice::AcquireList()
    {
        FrameContext& frame = _frames[_frame];
        if (frame.Used == frame.Commands.size())
        {
            VkCommandPoolCreateInfo poolInfo = { VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO };
            poolInfo.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
            poolInfo.queueFamilyIndex = _queueFamily;
            VkCommandPool pool = VK_NULL_HANDLE;
            if (!Check(vkCreateCommandPool(_device, &poolInfo, nullptr, &pool), "vkCreateCommandPool"))
                return nullptr;
            char name[64];
            std::snprintf(name, sizeof(name), "Frame %u Commands %zu", _frame, frame.Commands.size());
            SetObjectName(VK_OBJECT_TYPE_COMMAND_POOL, reinterpret_cast<uint64_t>(pool), name);
            frame.Pools.push_back(pool);
            VkCommandBufferAllocateInfo allocInfo = { VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO };
            allocInfo.commandPool = pool;
            allocInfo.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
            allocInfo.commandBufferCount = 1;
            VkCommandBuffer commands = VK_NULL_HANDLE;
            if (!Check(vkAllocateCommandBuffers(_device, &allocInfo, &commands), "vkAllocateCommandBuffers"))
                return nullptr;
            frame.Commands.push_back(commands);
            frame.Lists.push_back(xgMakeUnique<VulkanCommandList>(*this));
        }
        const uint32_t index = frame.Used++;
        VkCommandBufferBeginInfo begin = { VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO };
        begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        if (!Check(vkBeginCommandBuffer(frame.Commands[index], &begin), "vkBeginCommandBuffer"))
            return nullptr;
        VulkanCommandList* list = frame.Lists[index].get();
        list->Begin(frame.Commands[index]);
        return list;
    }

    CommandList* VulkanDevice::BeginCommands()
    {
        return AcquireList();
    }

    CommandList* VulkanDevice::UploadCommands()
    {
        if (!_upload)
        {
            _upload = AcquireList();
            if (_upload && _debugUtils && vkCmdInsertDebugUtilsLabelEXT)
            {
                VkDebugUtilsLabelEXT label = { VK_STRUCTURE_TYPE_DEBUG_UTILS_LABEL_EXT };
                label.pLabelName = "Uploads";
                vkCmdInsertDebugUtilsLabelEXT(_upload->_commands, &label);
            }
        }
        return _upload;
    }

    bool VulkanDevice::FlushUploads()
    {
        if (!_upload)
            return true;
        const VkCommandBuffer commands = _upload->_commands;
        _upload = nullptr;
        return Check(vkEndCommandBuffer(commands), "vkEndCommandBuffer (upload)") && SubmitCommands(&commands, 1, VK_NULL_HANDLE, VK_NULL_HANDLE) != 0;
    }

    bool VulkanDevice::Submit(CommandList* const* lists, uint32_t count, SurfaceHandle present)
    {
        if (!lists || count == 0)
            return false;
        std::vector<VkCommandBuffer> buffers(count, VK_NULL_HANDLE);
        for (uint32_t i = 0; i < count; ++i)
        {
            VulkanCommandList* list = static_cast<VulkanCommandList*>(lists[i]);
            if (!list || !Check(vkEndCommandBuffer(list->_commands), "vkEndCommandBuffer"))
                return false;
            buffers[i] = list->_commands;
        }
        if (!FlushUploads())
            return false;
        Surface* surface = present ? _surfaces.Get(present.Id) : nullptr;
        if (!surface || surface->AcquiredSlot == UINT32_MAX)
            return SubmitCommands(buffers.data(), count, VK_NULL_HANDLE, VK_NULL_HANDLE) != 0;

        AcquireSlot& slot = surface->Acquire[surface->AcquiredSlot];
        surface->AcquiredSlot = UINT32_MAX;
        VkSemaphore finished = surface->RenderFinished[surface->ImageIndex];
        slot.Value = SubmitCommands(buffers.data(), count, slot.Semaphore, finished);
        if (slot.Value == 0)
            return false;

        VkPresentInfoKHR info = { VK_STRUCTURE_TYPE_PRESENT_INFO_KHR };
        info.waitSemaphoreCount = 1;
        info.pWaitSemaphores = &finished;
        info.swapchainCount = 1;
        info.pSwapchains = &surface->Swapchain;
        info.pImageIndices = &surface->ImageIndex;
        const VkResult result = vkQueuePresentKHR(_queue, &info);
        if (result == VK_ERROR_OUT_OF_DATE_KHR || result == VK_SUBOPTIMAL_KHR)
            surface->Stale = true;
        else if (!Check(result, "vkQueuePresentKHR"))
            return false;
        return true;
    }

    bool VulkanDevice::AllocateTransient(uint64_t size, uint64_t alignment, TransientSlice& slice)
    {
        VkDescriptorSet set = VK_NULL_HANDLE;
        return AllocateTransient(size, alignment, slice, set);
    }

    VkDescriptorSet VulkanDevice::CurrentArenaSet()
    {
        std::lock_guard<std::mutex> lock(_transientMutex);
        return _frames[_frame].ArenaSet;
    }

    bool VulkanDevice::AllocateTransient(uint64_t size, uint64_t alignment, TransientSlice& slice, VkDescriptorSet& set)
    {
        std::lock_guard<std::mutex> lock(_transientMutex);
        set = VK_NULL_HANDLE;
        if (size > StagingArenaLimit)
        {
            const BufferHandle buffer = CreateBuffer({ size, BufferUsage::CopySrc, MemoryKind::Upload, "Staging Buffer" });
            Buffer* staging = _buffers.Get(buffer.Id);
            if (!staging)
                return false;
            slice.Cpu = static_cast<uint8_t*>(staging->Mapped);
            slice.Buffer = buffer;
            slice.Offset = 0;
            _frames[_frame].OldArenas.emplace_back(buffer, VK_NULL_HANDLE);
            return true;
        }

        FrameContext& frame = _frames[_frame];
        uint64_t offset = AlignUp(frame.ArenaOffset, alignment);
        Buffer* arena = _buffers.Get(frame.Arena.Id);
        if (!arena || offset + size > arena->Size)
        {
            const uint64_t grown = (std::max)((std::max)(arena ? arena->Size * 2 : 0, AlignUp(size, 65536)), static_cast<uint64_t>(1) << 20);
            const BufferHandle buffer = CreateBuffer({ grown, BufferUsage::Vertex | BufferUsage::Index | BufferUsage::Uniform | BufferUsage::Storage | BufferUsage::CopySrc,
                MemoryKind::Upload, "Frame Upload Arena" });
            Buffer* created = _buffers.Get(buffer.Id);
            const VkDescriptorSet createdSet = created ? CreateConstantsSet(created->Handle) : VK_NULL_HANDLE;
            if (!createdSet)
            {
                frame.OldArenas.emplace_back(buffer, VK_NULL_HANDLE);
                xg::Log(xg::MessageType::Error, "RendererVulkan: frame upload arena of %llu bytes failed", static_cast<unsigned long long>(grown));
                return false;
            }
            if (frame.Arena)
                frame.OldArenas.emplace_back(frame.Arena, frame.ArenaSet);
            frame.Arena = buffer;
            frame.ArenaSet = createdSet;
            arena = _buffers.Get(buffer.Id);
            offset = 0;
        }
        slice.Cpu = static_cast<uint8_t*>(arena->Mapped) + offset;
        slice.Buffer = frame.Arena;
        slice.Offset = offset;
        set = frame.ArenaSet;
        frame.ArenaOffset = offset + size;
        return true;
    }

    void VulkanDevice::ReleaseRetired(bool all)
    {
        uint64_t completed = 0;
        if (!all)
            vkGetSemaphoreCounterValue(_device, _timeline, &completed);
        size_t kept = 0;
        for (size_t i = 0; i < _retired.size(); ++i)
        {
            if (!all && _retired[i].Value > completed)
                _retired[kept++] = _retired[i];
            else
                DestroyRetired(_retired[i]);
        }
        _retired.resize(kept);
    }

    void VulkanDevice::DestroyRetired(Retired& object)
    {
        FreeBuffer(object.RetiredBuffer);
        FreeTexture(object.RetiredTexture);
        if (object.RetiredPipeline)
            vkDestroyPipeline(_device, object.RetiredPipeline, nullptr);
        if (object.ConstantsSet)
            vkFreeDescriptorSets(_device, _constantsPool, 1, &object.ConstantsSet);
        if (object.RetiredHeap)
            vmaFreeMemory(_allocator, object.RetiredHeap);
        object = {};
    }

    void VulkanDevice::FreeBuffer(Buffer& buffer)
    {
        if (buffer.Handle)
            vmaDestroyBuffer(_allocator, buffer.Handle, buffer.Allocation);
        if (buffer.Bindless != InvalidBindless)
        {
            std::lock_guard<std::mutex> lock(_bufferSlotMutex);
            _freeBuffers.push_back(buffer.Bindless);
        }
        buffer = {};
    }

    void VulkanDevice::FreeTexture(Texture& texture)
    {
        if (texture.TargetView && texture.TargetView != texture.View)
            vkDestroyImageView(_device, texture.TargetView, nullptr);
        if (texture.View)
            vkDestroyImageView(_device, texture.View, nullptr);
        if (texture.Handle)
            vmaDestroyImage(_allocator, texture.Handle, texture.Allocation);
        if (texture.Bindless != InvalidBindless)
            _freeBindless.push_back(texture.Bindless);
        if (texture.Storage != InvalidBindless)
            _freeStorage.push_back(texture.Storage);
        texture = {};
    }

    void VulkanDevice::RetireConstantsSet(VkDescriptorSet set)
    {
        if (!set)
            return;
        Retired object;
        object.Value = _nextValue;
        object.ConstantsSet = set;
        _retired.push_back(object);
    }

    BufferHandle VulkanDevice::CreateBuffer(const BufferDesc& desc)
    {
        if (!_allocator || desc.Size == 0)
            return {};
        if (Any(desc.Usage, BufferUsage::StorageWrite) && desc.Memory != MemoryKind::Device)
        {
            xg::Log(xg::MessageType::Error, "RendererVulkan: buffer \"%s\" can't be written by shaders outside device memory", desc.DebugName ? desc.DebugName : "");
            return {};
        }
        VkBufferCreateInfo info = { VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO };
        info.size = desc.Size;
        info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        if (Any(desc.Usage, BufferUsage::Vertex)) info.usage |= VK_BUFFER_USAGE_VERTEX_BUFFER_BIT;
        if (Any(desc.Usage, BufferUsage::Index)) info.usage |= VK_BUFFER_USAGE_INDEX_BUFFER_BIT;
        if (Any(desc.Usage, BufferUsage::Uniform)) info.usage |= VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT;
        if (Any(desc.Usage, BufferUsage::Storage | BufferUsage::StorageWrite)) info.usage |= VK_BUFFER_USAGE_STORAGE_BUFFER_BIT;
        if (Any(desc.Usage, BufferUsage::Indirect)) info.usage |= VK_BUFFER_USAGE_INDIRECT_BUFFER_BIT;
        if (Any(desc.Usage, BufferUsage::CopySrc)) info.usage |= VK_BUFFER_USAGE_TRANSFER_SRC_BIT;
        if (Any(desc.Usage, BufferUsage::CopyDst)) info.usage |= VK_BUFFER_USAGE_TRANSFER_DST_BIT;
        if (info.usage == 0)
            info.usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT;

        VmaAllocationCreateInfo alloc = {};
        alloc.usage = desc.Memory == MemoryKind::Device ? VMA_MEMORY_USAGE_AUTO_PREFER_DEVICE : VMA_MEMORY_USAGE_AUTO;
        if (desc.Memory == MemoryKind::Upload)
            alloc.flags = VMA_ALLOCATION_CREATE_HOST_ACCESS_SEQUENTIAL_WRITE_BIT | VMA_ALLOCATION_CREATE_MAPPED_BIT;
        else if (desc.Memory == MemoryKind::Readback)
            alloc.flags = VMA_ALLOCATION_CREATE_HOST_ACCESS_RANDOM_BIT | VMA_ALLOCATION_CREATE_MAPPED_BIT;

        Buffer buffer;
        VmaAllocationInfo allocInfo = {};
        if (!Check(vmaCreateBuffer(_allocator, &info, &alloc, &buffer.Handle, &buffer.Allocation, &allocInfo), "vmaCreateBuffer"))
            return {};
        buffer.Mapped = allocInfo.pMappedData;
        buffer.Size = desc.Size;
        SetObjectName(VK_OBJECT_TYPE_BUFFER, reinterpret_cast<uint64_t>(buffer.Handle), desc.DebugName);
        if (Any(desc.Usage, BufferUsage::Storage | BufferUsage::StorageWrite) && desc.Memory != MemoryKind::Readback)
        {
            {
                std::lock_guard<std::mutex> lock(_bufferSlotMutex);
                if (!_freeBuffers.empty())
                {
                    buffer.Bindless = _freeBuffers.back();
                    _freeBuffers.pop_back();
                }
            }
            if (buffer.Bindless == InvalidBindless)
                xg::Log(xg::MessageType::Error, "RendererVulkan: out of bindless buffer slots (%u)", MaxBindlessBuffers);
            else
            {
                VkDescriptorBufferInfo range = { buffer.Handle, 0, VK_WHOLE_SIZE };
                VkWriteDescriptorSet write = { VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET };
                write.dstSet = _bindlessSet;
                write.dstBinding = 3;
                write.dstArrayElement = buffer.Bindless;
                write.descriptorCount = 1;
                write.descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;
                write.pBufferInfo = &range;
                vkUpdateDescriptorSets(_device, 1, &write, 0, nullptr);
            }
        }
        return { _buffers.Add(buffer) };
    }

    uint32_t VulkanDevice::BufferIndex(BufferHandle buffer) const
    {
        const Buffer* target = _buffers.Get(buffer.Id);
        return target ? target->Bindless : InvalidBindless;
    }

    void VulkanDevice::DestroyBuffer(BufferHandle buffer)
    {
        Retired object;
        if (!_buffers.Remove(buffer.Id, object.RetiredBuffer))
            return;
        object.Value = _nextValue;
        _retired.push_back(object);
    }

    void* VulkanDevice::MappedPointer(BufferHandle buffer)
    {
        Buffer* target = _buffers.Get(buffer.Id);
        if (!target || !target->Mapped)
            return nullptr;
        vmaInvalidateAllocation(_allocator, target->Allocation, 0, VK_WHOLE_SIZE);
        return target->Mapped;
    }

    bool VulkanDevice::DescribeImage(const TextureDesc& desc, VkImageCreateInfo& info) const
    {
        const VkFormat format = ToVk(desc.Format);
        const VkFormat targetFormat = desc.TargetFormat == Format::Unknown ? format : ToVk(desc.TargetFormat);
        if (!_allocator || format == VK_FORMAT_UNDEFINED || desc.Width == 0 || desc.Height == 0)
            return false;
        info = { VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO };
        info.flags = targetFormat != format ? VK_IMAGE_CREATE_MUTABLE_FORMAT_BIT : 0;
        info.imageType = VK_IMAGE_TYPE_2D;
        info.format = format;
        info.extent = { desc.Width, desc.Height, 1 };
        info.mipLevels = (std::max)(desc.MipCount, 1u);
        info.arrayLayers = 1;
        info.samples = VK_SAMPLE_COUNT_1_BIT;
        info.tiling = VK_IMAGE_TILING_OPTIMAL;
        info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        info.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        if (Any(desc.Usage, TextureUsage::Sampled)) info.usage |= VK_IMAGE_USAGE_SAMPLED_BIT;
        if (Any(desc.Usage, TextureUsage::ColorTarget)) info.usage |= VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
        if (Any(desc.Usage, TextureUsage::DepthTarget)) info.usage |= VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT;
        if (Any(desc.Usage, TextureUsage::CopySrc)) info.usage |= VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
        if (Any(desc.Usage, TextureUsage::CopyDst)) info.usage |= VK_IMAGE_USAGE_TRANSFER_DST_BIT;
        if (Any(desc.Usage, TextureUsage::Storage)) info.usage |= VK_IMAGE_USAGE_STORAGE_BIT;
        return true;
    }

    TextureHandle VulkanDevice::CreateTexture(const TextureDesc& desc)
    {
        VkImageCreateInfo info;
        if (!DescribeImage(desc, info))
            return {};
        VmaAllocationCreateInfo alloc = {};
        alloc.usage = VMA_MEMORY_USAGE_AUTO_PREFER_DEVICE;
        if (Any(desc.Usage, TextureUsage::ColorTarget) || Any(desc.Usage, TextureUsage::DepthTarget))
            alloc.flags = VMA_ALLOCATION_CREATE_DEDICATED_MEMORY_BIT;
        Texture texture;
        if (!Check(vmaCreateImage(_allocator, &info, &alloc, &texture.Handle, &texture.Allocation, nullptr), "vmaCreateImage"))
            return {};
        return FinishTexture(texture, desc);
    }

    TextureHandle VulkanDevice::CreatePlacedTexture(const TextureDesc& desc, HeapHandle heap, uint64_t offset)
    {
        const Heap* memory = _heaps.Get(heap.Id);
        VkImageCreateInfo info;
        if (!memory || !DescribeImage(desc, info))
            return {};
        Texture texture;
        if (!Check(vkCreateImage(_device, &info, nullptr, &texture.Handle), "vkCreateImage (placed)"))
            return {};
        if (!Check(vmaBindImageMemory2(_allocator, memory->Allocation, offset, texture.Handle, nullptr), "vmaBindImageMemory2"))
        {
            FreeTexture(texture);
            return {};
        }
        return FinishTexture(texture, desc);
    }

    bool VulkanDevice::GetTextureMemory(const TextureDesc& desc, MemoryRequirements& requirements)
    {
        VkImageCreateInfo info;
        if (!_caps.PlacedTextures || !DescribeImage(desc, info))
            return false;
        VkDeviceImageMemoryRequirements query = { VK_STRUCTURE_TYPE_DEVICE_IMAGE_MEMORY_REQUIREMENTS };
        query.pCreateInfo = &info;
        VkMemoryRequirements2 memory = { VK_STRUCTURE_TYPE_MEMORY_REQUIREMENTS_2 };
        vkGetDeviceImageMemoryRequirements(_device, &query, &memory);
        requirements.Size = memory.memoryRequirements.size;
        requirements.Alignment = memory.memoryRequirements.alignment;
        requirements.TypeBits = memory.memoryRequirements.memoryTypeBits;
        return requirements.Size != 0;
    }

    HeapHandle VulkanDevice::CreateHeap(uint64_t size, uint32_t typeBits, const char* debugName)
    {
        if (!_caps.PlacedTextures || size == 0 || typeBits == 0)
            return {};
        VkMemoryRequirements requirements = {};
        requirements.size = size;
        requirements.alignment = 64 * 1024;
        requirements.memoryTypeBits = typeBits;
        VmaAllocationCreateInfo create = {};
        create.flags = VMA_ALLOCATION_CREATE_DEDICATED_MEMORY_BIT;
        create.requiredFlags = VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT;
        Heap heap;
        if (!Check(vmaAllocateMemory(_allocator, &requirements, &create, &heap.Allocation, nullptr), "vmaAllocateMemory (heap)"))
            return {};
        heap.Size = size;
        if (debugName)
            vmaSetAllocationName(_allocator, heap.Allocation, debugName);
        return { _heaps.Add(heap) };
    }

    void VulkanDevice::DestroyHeap(HeapHandle heap)
    {
        Retired object;
        Heap removed;
        if (!_heaps.Remove(heap.Id, removed))
            return;
        object.RetiredHeap = removed.Allocation;
        object.Value = _nextValue;
        _retired.push_back(object);
    }

    TextureHandle VulkanDevice::FinishTexture(Texture& texture, const TextureDesc& desc)
    {
        const VkFormat format = ToVk(desc.Format);
        const VkFormat targetFormat = desc.TargetFormat == Format::Unknown ? format : ToVk(desc.TargetFormat);
        const bool depth = desc.Format == Format::D32Float;
        texture.Aspect = depth ? VK_IMAGE_ASPECT_DEPTH_BIT : VK_IMAGE_ASPECT_COLOR_BIT;
        texture.Width = desc.Width;
        texture.Height = desc.Height;
        texture.MipCount = (std::max)(desc.MipCount, 1u);
        texture.ImageFormat = desc.Format;

        VkImageViewCreateInfo viewInfo = { VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO };
        viewInfo.image = texture.Handle;
        viewInfo.viewType = VK_IMAGE_VIEW_TYPE_2D;
        viewInfo.format = format;
        viewInfo.subresourceRange = { texture.Aspect, 0, texture.MipCount, 0, 1 };
        if (!Check(vkCreateImageView(_device, &viewInfo, nullptr, &texture.View), "vkCreateImageView"))
        {
            FreeTexture(texture);
            return {};
        }
        texture.TargetView = texture.View;
        if (targetFormat != format)
        {
            viewInfo.format = targetFormat;
            viewInfo.subresourceRange.levelCount = 1;
            if (!Check(vkCreateImageView(_device, &viewInfo, nullptr, &texture.TargetView), "vkCreateImageView (target)"))
            {
                texture.TargetView = VK_NULL_HANDLE;
                FreeTexture(texture);
                return {};
            }
        }
        SetObjectName(VK_OBJECT_TYPE_IMAGE, reinterpret_cast<uint64_t>(texture.Handle), desc.DebugName);

        if (Any(desc.Usage, TextureUsage::Sampled))
        {
            if (_freeBindless.empty())
            {
                ReleaseRetired(false);
                if (_freeBindless.empty())
                {
                    xg::Log(xg::MessageType::Error, "RendererVulkan: out of bindless texture slots (%u)", _bindlessCount);
                    FreeTexture(texture);
                    return {};
                }
            }
            texture.Bindless = _freeBindless.back();
            _freeBindless.pop_back();
            VkDescriptorImageInfo image = {};
            image.imageView = texture.View;
            image.imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
            VkWriteDescriptorSet write = { VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET };
            write.dstSet = _bindlessSet;
            write.dstBinding = 0;
            write.dstArrayElement = texture.Bindless;
            write.descriptorCount = 1;
            write.descriptorType = VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE;
            write.pImageInfo = &image;
            vkUpdateDescriptorSets(_device, 1, &write, 0, nullptr);
        }
        if (Any(desc.Usage, TextureUsage::Storage))
        {
            if (_freeStorage.empty())
                ReleaseRetired(false);
            if (_freeStorage.empty() || depth || format == VK_FORMAT_R8G8B8A8_SRGB || format == VK_FORMAT_B8G8R8A8_SRGB)
            {
                xg::Log(xg::MessageType::Error, "RendererVulkan: no storage view for \"%s\" (%s)", desc.DebugName ? desc.DebugName : "texture",
                    _freeStorage.empty() ? "out of storage slots" : "the format can't be a storage image");
                FreeTexture(texture);
                return {};
            }
            texture.Storage = _freeStorage.back();
            _freeStorage.pop_back();
            VkDescriptorImageInfo image = {};
            image.imageView = texture.View;
            image.imageLayout = VK_IMAGE_LAYOUT_GENERAL;
            VkWriteDescriptorSet write = { VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET };
            write.dstSet = _bindlessSet;
            write.dstBinding = 2;
            write.dstArrayElement = texture.Storage;
            write.descriptorCount = 1;
            write.descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_IMAGE;
            write.pImageInfo = &image;
            vkUpdateDescriptorSets(_device, 1, &write, 0, nullptr);
        }
        return { _textures.Add(texture) };
    }

    void VulkanDevice::DestroyTexture(TextureHandle texture)
    {
        Retired object;
        if (!_textures.Remove(texture.Id, object.RetiredTexture))
            return;
        object.Value = _nextValue;
        _retired.push_back(object);
    }

    uint32_t VulkanDevice::BindlessIndex(TextureHandle texture) const
    {
        const Texture* target = _textures.Get(texture.Id);
        return target ? target->Bindless : InvalidBindless;
    }

    uint32_t VulkanDevice::StorageIndex(TextureHandle texture) const
    {
        const Texture* target = _textures.Get(texture.Id);
        return target ? target->Storage : InvalidBindless;
    }

    PipelineHandle VulkanDevice::CreateComputePipeline(const ComputePipelineDesc& desc)
    {
        if (!_pipelineLayout || !desc.CS.Code || desc.CS.Size % 4 != 0)
            return {};
        VkShaderModuleCreateInfo moduleInfo = { VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO };
        moduleInfo.codeSize = static_cast<size_t>(desc.CS.Size);
        moduleInfo.pCode = static_cast<const uint32_t*>(desc.CS.Code);
        VkShaderModule module = VK_NULL_HANDLE;
        if (!Check(vkCreateShaderModule(_device, &moduleInfo, nullptr, &module), "vkCreateShaderModule (compute)"))
            return {};
        VkComputePipelineCreateInfo info = { VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO };
        info.stage = { VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO };
        info.stage.stage = VK_SHADER_STAGE_COMPUTE_BIT;
        info.stage.module = module;
        info.stage.pName = "CSMain";
        info.layout = _pipelineLayout;
        VkPipelineCreationFeedback feedback = {};
        VkPipelineCreationFeedback stageFeedback = {};
        VkPipelineCreationFeedbackCreateInfo feedbackInfo = { VK_STRUCTURE_TYPE_PIPELINE_CREATION_FEEDBACK_CREATE_INFO };
        feedbackInfo.pPipelineCreationFeedback = &feedback;
        feedbackInfo.pipelineStageCreationFeedbackCount = 1;
        feedbackInfo.pPipelineStageCreationFeedbacks = &stageFeedback;
        info.pNext = &feedbackInfo;
        Pipeline pipeline;
        pipeline.Compute = true;
        const bool created = Check(vkCreateComputePipelines(_device, _pipelineCache, 1, &info, nullptr, &pipeline.Handle), desc.DebugName ? desc.DebugName : "vkCreateComputePipelines");
        vkDestroyShaderModule(_device, module, nullptr);
        if (!created)
            return {};
        CountPipeline(feedback);
        SetObjectName(VK_OBJECT_TYPE_PIPELINE, reinterpret_cast<uint64_t>(pipeline.Handle), desc.DebugName);
        std::lock_guard<std::mutex> lock(_pipelineMutex);
        return { _pipelines.Add(pipeline) };
    }

    PipelineHandle VulkanDevice::CreateGraphicsPipeline(const GraphicsPipelineDesc& desc)
    {
        if (!_pipelineLayout || !desc.VS.Code || desc.VS.Size % 4 != 0 || (desc.PS.Code && desc.PS.Size % 4 != 0) || (desc.Wireframe && !_wireframe))
            return {};
        VkShaderModule modules[2] = {};
        const ShaderBytecode* code[2] = { &desc.VS, &desc.PS };
        const uint32_t stageCount = desc.PS.Code ? 2u : 1u;
        for (uint32_t i = 0; i < stageCount; ++i)
        {
            VkShaderModuleCreateInfo info = { VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO };
            info.codeSize = static_cast<size_t>(code[i]->Size);
            info.pCode = static_cast<const uint32_t*>(code[i]->Code);
            if (!Check(vkCreateShaderModule(_device, &info, nullptr, &modules[i]), "vkCreateShaderModule"))
            {
                if (modules[0]) vkDestroyShaderModule(_device, modules[0], nullptr);
                return {};
            }
        }

        VkPipelineShaderStageCreateInfo stages[2] = {};
        stages[0] = { VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO };
        stages[0].stage = VK_SHADER_STAGE_VERTEX_BIT;
        stages[0].module = modules[0];
        stages[0].pName = "VSMain";
        stages[1] = { VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO };
        stages[1].stage = VK_SHADER_STAGE_FRAGMENT_BIT;
        stages[1].module = modules[1];
        stages[1].pName = "PSMain";

        VkVertexInputBindingDescription binding = { 0, desc.VertexStride, VK_VERTEX_INPUT_RATE_VERTEX };
        std::vector<VkVertexInputAttributeDescription> attributes(desc.AttributeCount);
        for (uint32_t i = 0; i < desc.AttributeCount; ++i)
            attributes[i] = { desc.Attributes[i].Location, 0, ToVk(desc.Attributes[i].Format), desc.Attributes[i].Offset };
        VkPipelineVertexInputStateCreateInfo vertexInput = { VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO };
        vertexInput.vertexBindingDescriptionCount = desc.VertexStride ? 1u : 0u;
        vertexInput.pVertexBindingDescriptions = &binding;
        vertexInput.vertexAttributeDescriptionCount = desc.AttributeCount;
        vertexInput.pVertexAttributeDescriptions = attributes.data();

        VkPipelineInputAssemblyStateCreateInfo inputAssembly = { VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO };
        inputAssembly.topology = desc.Topology == Topology::LineList ? VK_PRIMITIVE_TOPOLOGY_LINE_LIST : VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
        VkPipelineViewportStateCreateInfo viewport = { VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO };
        viewport.viewportCount = 1;
        viewport.scissorCount = 1;
        VkPipelineRasterizationStateCreateInfo raster = { VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO };
        raster.polygonMode = desc.Wireframe ? VK_POLYGON_MODE_LINE : VK_POLYGON_MODE_FILL;
        raster.cullMode = VK_CULL_MODE_NONE;
        raster.frontFace = VK_FRONT_FACE_CLOCKWISE;
        raster.lineWidth = 1.0f;
        raster.depthClampEnable = desc.DepthClamp && _depthClamp ? VK_TRUE : VK_FALSE;
        raster.depthBiasEnable = desc.DepthBias != 0 || desc.DepthBiasSlope != 0.0f ? VK_TRUE : VK_FALSE;
        raster.depthBiasConstantFactor = static_cast<float>(desc.DepthBias);
        raster.depthBiasSlopeFactor = desc.DepthBiasSlope;
        VkPipelineMultisampleStateCreateInfo multisample = { VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO };
        multisample.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;
        VkPipelineDepthStencilStateCreateInfo depth = { VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO };
        depth.depthTestEnable = desc.DepthTest ? VK_TRUE : VK_FALSE;
        depth.depthWriteEnable = desc.DepthWrite ? VK_TRUE : VK_FALSE;
        depth.depthCompareOp = VK_COMPARE_OP_LESS_OR_EQUAL;

        VkPipelineColorBlendAttachmentState blend = {};
        blend.colorWriteMask = VK_COLOR_COMPONENT_R_BIT | VK_COLOR_COMPONENT_G_BIT | VK_COLOR_COMPONENT_B_BIT | VK_COLOR_COMPONENT_A_BIT;
        if (desc.Blend != BlendMode::Opaque)
        {
            blend.blendEnable = VK_TRUE;
            blend.srcColorBlendFactor = VK_BLEND_FACTOR_SRC_ALPHA;
            blend.dstColorBlendFactor = VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA;
            blend.colorBlendOp = VK_BLEND_OP_ADD;
            blend.srcAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
            blend.dstAlphaBlendFactor = desc.Blend == BlendMode::Alpha ? VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA : VK_BLEND_FACTOR_ZERO;
            blend.alphaBlendOp = VK_BLEND_OP_ADD;
            if (desc.Blend == BlendMode::Additive)
            {
                blend.srcColorBlendFactor = VK_BLEND_FACTOR_ONE;
                blend.dstColorBlendFactor = VK_BLEND_FACTOR_ONE;
                blend.dstAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
            }
        }
        VkFormat colorFormats[MaxColorTargets] = { ToVk(desc.ColorFormat) };
        uint32_t colorCount = colorFormats[0] != VK_FORMAT_UNDEFINED ? 1u : 0u;
        for (uint32_t i = 0; colorCount > 0 && i < MaxColorTargets - 1 && desc.ExtraColorFormats[i] != Format::Unknown; ++i)
            colorFormats[colorCount++] = ToVk(desc.ExtraColorFormats[i]);
        VkPipelineColorBlendAttachmentState blends[MaxColorTargets] = { blend, blend, blend, blend };
        VkPipelineColorBlendStateCreateInfo colorBlend = { VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO };
        colorBlend.attachmentCount = colorCount;
        colorBlend.pAttachments = blends;
        const VkDynamicState dynamicStates[] = { VK_DYNAMIC_STATE_VIEWPORT, VK_DYNAMIC_STATE_SCISSOR };
        VkPipelineDynamicStateCreateInfo dynamic = { VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO };
        dynamic.dynamicStateCount = 2;
        dynamic.pDynamicStates = dynamicStates;

        VkPipelineRenderingCreateInfo rendering = { VK_STRUCTURE_TYPE_PIPELINE_RENDERING_CREATE_INFO };
        rendering.colorAttachmentCount = colorCount;
        rendering.pColorAttachmentFormats = colorFormats;
        rendering.depthAttachmentFormat = ToVk(desc.DepthFormat);

        VkPipelineCreationFeedback feedback = {};
        VkPipelineCreationFeedback stageFeedback[2] = {};
        VkPipelineCreationFeedbackCreateInfo feedbackInfo = { VK_STRUCTURE_TYPE_PIPELINE_CREATION_FEEDBACK_CREATE_INFO };
        feedbackInfo.pPipelineCreationFeedback = &feedback;
        feedbackInfo.pipelineStageCreationFeedbackCount = stageCount;
        feedbackInfo.pPipelineStageCreationFeedbacks = stageFeedback;
        rendering.pNext = &feedbackInfo;

        VkGraphicsPipelineCreateInfo info = { VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO };
        info.pNext = &rendering;
        info.stageCount = stageCount;
        info.pStages = stages;
        info.pVertexInputState = &vertexInput;
        info.pInputAssemblyState = &inputAssembly;
        info.pViewportState = &viewport;
        info.pRasterizationState = &raster;
        info.pMultisampleState = &multisample;
        info.pDepthStencilState = &depth;
        info.pColorBlendState = &colorBlend;
        info.pDynamicState = &dynamic;
        info.layout = _pipelineLayout;
        Pipeline pipeline;
        const bool ok = Check(vkCreateGraphicsPipelines(_device, _pipelineCache, 1, &info, nullptr, &pipeline.Handle),
            desc.DebugName ? desc.DebugName : "vkCreateGraphicsPipelines");
        vkDestroyShaderModule(_device, modules[0], nullptr);
        if (modules[1])
            vkDestroyShaderModule(_device, modules[1], nullptr);
        if (!ok)
            return {};
        CountPipeline(feedback);
        SetObjectName(VK_OBJECT_TYPE_PIPELINE, reinterpret_cast<uint64_t>(pipeline.Handle), desc.DebugName);
        std::lock_guard<std::mutex> lock(_pipelineMutex);
        return { _pipelines.Add(pipeline) };
    }

    void VulkanDevice::CountPipeline(const VkPipelineCreationFeedback& feedback)
    {
        if ((feedback.flags & VK_PIPELINE_CREATION_FEEDBACK_VALID_BIT) != 0 && (feedback.flags & VK_PIPELINE_CREATION_FEEDBACK_APPLICATION_PIPELINE_CACHE_HIT_BIT) != 0)
            ++_cacheHits;
        else
            ++_cacheMisses;
    }

    void VulkanDevice::LoadPipelineCache(const void* data, size_t size)
    {
        if (!_caps.PipelineCache || !data || size < 32)
            return;
        const uint8_t* bytes = static_cast<const uint8_t*>(data);
        uint32_t header[4];
        std::memcpy(header, bytes, sizeof(header));
        if (header[0] < 32 || header[0] > size || header[1] != VK_PIPELINE_CACHE_HEADER_VERSION_ONE || header[2] != _vendorId || header[3] != _deviceId
            || std::memcmp(bytes + 16, _cacheUUID, VK_UUID_SIZE) != 0)
        {
            xg::Log(xg::MessageType::Info, "RendererVulkan: the saved pipeline cache is from another driver or GPU; starting an empty one");
            return;
        }
        VkPipelineCacheCreateInfo info = { VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO };
        info.initialDataSize = size;
        info.pInitialData = data;
        VkPipelineCache cache = VK_NULL_HANDLE;
        if (!Check(vkCreatePipelineCache(_device, &info, nullptr, &cache), "vkCreatePipelineCache"))
            return;
        vkDestroyPipelineCache(_device, _pipelineCache, nullptr);
        _pipelineCache = cache;
    }

    bool VulkanDevice::SavePipelineCache(std::vector<uint8_t>& data)
    {
        if (!_pipelineCache)
            return false;
        size_t size = 0;
        if (!Check(vkGetPipelineCacheData(_device, _pipelineCache, &size, nullptr), "vkGetPipelineCacheData") || size == 0)
            return false;
        data.resize(size);
        if (!Check(vkGetPipelineCacheData(_device, _pipelineCache, &size, data.data()), "vkGetPipelineCacheData"))
            return false;
        data.resize(size);
        return true;
    }

    void VulkanDevice::PipelineCacheCounts(uint32_t& hits, uint32_t& misses) const
    {
        hits = _cacheHits;
        misses = _cacheMisses;
    }

    void VulkanDevice::DestroyPipeline(PipelineHandle pipeline)
    {
        Pipeline removed;
        {
            std::lock_guard<std::mutex> lock(_pipelineMutex);
            if (!_pipelines.Remove(pipeline.Id, removed))
                return;
        }
        Retired object;
        object.Value = _nextValue;
        object.RetiredPipeline = removed.Handle;
        _retired.push_back(object);
    }

    SurfaceHandle VulkanDevice::CreateSurface(const Window& window, bool lowLatency)
    {
        Surface surface;
        surface.Target = &window;
        surface.LowLatency = lowLatency;
        if (!_device || !Check(_surfaceSource->Create(_instance, window, surface.Handle), "Creating the window's surface"))
            return {};
        VkBool32 supported = VK_FALSE;
        vkGetPhysicalDeviceSurfaceSupportKHR(_physicalDevice, _queueFamily, surface.Handle, &supported);
        uint32_t count = 0;
        vkGetPhysicalDeviceSurfaceFormatsKHR(_physicalDevice, surface.Handle, &count, nullptr);
        std::vector<VkSurfaceFormatKHR> formats(count);
        vkGetPhysicalDeviceSurfaceFormatsKHR(_physicalDevice, surface.Handle, &count, formats.data());
        if (!supported || formats.empty())
        {
            xg::Log(xg::MessageType::Error, "RendererVulkan: the graphics queue cannot present to this window");
            DestroySurfaceObjects(surface);
            return {};
        }
        surface.Format = formats[0].format;
        for (VkFormat preferred : { VK_FORMAT_B8G8R8A8_UNORM, VK_FORMAT_R8G8B8A8_UNORM })
        {
            bool found = false;
            for (const VkSurfaceFormatKHR& format : formats)
                found = found || (format.format == preferred && format.colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR);
            if (found)
            {
                surface.Format = preferred;
                break;
            }
        }

        vkGetPhysicalDeviceSurfacePresentModesKHR(_physicalDevice, surface.Handle, &count, nullptr);
        std::vector<VkPresentModeKHR> modes(count);
        vkGetPhysicalDeviceSurfacePresentModesKHR(_physicalDevice, surface.Handle, &count, modes.data());
        surface.PresentMode = VK_PRESENT_MODE_FIFO_KHR;
        if (lowLatency)
        {
            for (VkPresentModeKHR preferred : { VK_PRESENT_MODE_MAILBOX_KHR, VK_PRESENT_MODE_IMMEDIATE_KHR })
            {
                bool found = false;
                for (VkPresentModeKHR mode : modes)
                    found = found || mode == preferred;
                if (found)
                {
                    surface.PresentMode = preferred;
                    break;
                }
            }
        }

        VkSemaphoreCreateInfo semaphoreInfo = { VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO };
        for (AcquireSlot& slot : surface.Acquire)
            if (!Check(vkCreateSemaphore(_device, &semaphoreInfo, nullptr, &slot.Semaphore), "vkCreateSemaphore"))
            {
                DestroySurfaceObjects(surface);
                return {};
            }
        surface.Width = 1;
        surface.Height = 1;
        DrawableSize(window, surface.Width, surface.Height);
        if (!CreateSwapchain(surface))
        {
            DestroySurfaceObjects(surface);
            return {};
        }
        return { _surfaces.Add(surface) };
    }

    bool VulkanDevice::CreateSwapchain(Surface& surface)
    {
        VkSurfaceCapabilitiesKHR caps = {};
        if (!Check(vkGetPhysicalDeviceSurfaceCapabilitiesKHR(_physicalDevice, surface.Handle, &caps), "vkGetPhysicalDeviceSurfaceCapabilitiesKHR"))
            return false;
        VkExtent2D extent = caps.currentExtent;
        if (extent.width == UINT32_MAX)
        {
            extent.width = (std::min)((std::max)(surface.Width, caps.minImageExtent.width), caps.maxImageExtent.width);
            extent.height = (std::min)((std::max)(surface.Height, caps.minImageExtent.height), caps.maxImageExtent.height);
        }
        if (extent.width == 0 || extent.height == 0)
            return true;

        uint32_t imageCount = (std::max)(caps.minImageCount + 1, 2u);
        if (caps.maxImageCount > 0)
            imageCount = (std::min)(imageCount, caps.maxImageCount);
        VkCompositeAlphaFlagBitsKHR alpha = VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR;
        if (!(caps.supportedCompositeAlpha & alpha))
        {
            for (VkCompositeAlphaFlagBitsKHR candidate : { VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR, VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR, VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR })
            {
                if (caps.supportedCompositeAlpha & candidate)
                {
                    alpha = candidate;
                    break;
                }
            }
        }

        VkSwapchainKHR old = surface.Swapchain;
        VkSwapchainCreateInfoKHR info = { VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR };
        info.surface = surface.Handle;
        info.minImageCount = imageCount;
        info.imageFormat = surface.Format;
        info.imageColorSpace = VK_COLOR_SPACE_SRGB_NONLINEAR_KHR;
        info.imageExtent = extent;
        info.imageArrayLayers = 1;
        info.imageUsage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
        info.imageSharingMode = VK_SHARING_MODE_EXCLUSIVE;
        info.preTransform = caps.currentTransform;
        info.compositeAlpha = alpha;
        info.presentMode = surface.PresentMode;
        info.clipped = VK_TRUE;
        info.oldSwapchain = old;
        const VkResult result = vkCreateSwapchainKHR(_device, &info, nullptr, &surface.Swapchain);
        DestroySwapchainViews(surface);
        if (old)
            vkDestroySwapchainKHR(_device, old, nullptr);
        if (!Check(result, "vkCreateSwapchainKHR"))
        {
            surface.Swapchain = VK_NULL_HANDLE;
            return false;
        }
        surface.Width = extent.width;
        surface.Height = extent.height;
        surface.Stale = false;

        uint32_t count = 0;
        vkGetSwapchainImagesKHR(_device, surface.Swapchain, &count, nullptr);
        surface.Images.resize(count);
        vkGetSwapchainImagesKHR(_device, surface.Swapchain, &count, surface.Images.data());
        VkSemaphoreCreateInfo semaphoreInfo = { VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO };
        for (VkImage image : surface.Images)
        {
            VkImageViewCreateInfo viewInfo = { VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO };
            viewInfo.image = image;
            viewInfo.viewType = VK_IMAGE_VIEW_TYPE_2D;
            viewInfo.format = surface.Format;
            viewInfo.subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
            VkImageView view = VK_NULL_HANDLE;
            VkSemaphore finished = VK_NULL_HANDLE;
            if (!Check(vkCreateImageView(_device, &viewInfo, nullptr, &view), "vkCreateImageView (swapchain)")
                || !Check(vkCreateSemaphore(_device, &semaphoreInfo, nullptr, &finished), "vkCreateSemaphore (swapchain)"))
                return false;
            surface.Views.push_back(view);
            surface.RenderFinished.push_back(finished);
        }
        return true;
    }

    void VulkanDevice::DestroySwapchainViews(Surface& surface)
    {
        for (VkImageView view : surface.Views)
            vkDestroyImageView(_device, view, nullptr);
        for (VkSemaphore semaphore : surface.RenderFinished)
            vkDestroySemaphore(_device, semaphore, nullptr);
        surface.Views.clear();
        surface.RenderFinished.clear();
        surface.Images.clear();
    }

    void VulkanDevice::DestroySurfaceObjects(Surface& surface)
    {
        if (_device)
        {
            DestroySwapchainViews(surface);
            if (surface.Swapchain)
                vkDestroySwapchainKHR(_device, surface.Swapchain, nullptr);
            for (AcquireSlot& slot : surface.Acquire)
            {
                if (slot.Semaphore)
                    vkDestroySemaphore(_device, slot.Semaphore, nullptr);
                slot = {};
            }
        }
        if (surface.Handle && _instance)
            vkDestroySurfaceKHR(_instance, surface.Handle, nullptr);
        surface.Swapchain = VK_NULL_HANDLE;
        surface.Handle = VK_NULL_HANDLE;
    }

    void VulkanDevice::DestroySurface(SurfaceHandle surface)
    {
        if (!_surfaces.Get(surface.Id))
            return;
        Flush();
        vkDeviceWaitIdle(_device);
        Surface removed;
        _surfaces.Remove(surface.Id, removed);
        DestroySurfaceObjects(removed);
    }

    bool VulkanDevice::ResizeIfNeeded(Surface& surface, bool& skip)
    {
        skip = false;
        uint32_t width = 0;
        uint32_t height = 0;
        if (!DrawableSize(*surface.Target, width, height))
        {
            skip = true;
            return true;
        }
        if (surface.Swapchain && !surface.Stale && width == surface.Width && height == surface.Height)
            return true;
        Flush();
        vkDeviceWaitIdle(_device);
        surface.Width = width;
        surface.Height = height;
        if (!CreateSwapchain(surface))
            return false;
        skip = surface.Swapchain == VK_NULL_HANDLE;
        return true;
    }

    bool VulkanDevice::AcquireSurface(SurfaceHandle handle, uint32_t& width, uint32_t& height, Format& format, bool& failed)
    {
        failed = false;
        Surface* surface = _surfaces.Get(handle.Id);
        if (!surface)
            return false;
        bool skip = false;
        if (!ResizeIfNeeded(*surface, skip))
        {
            failed = true;
            return false;
        }
        surface = _surfaces.Get(handle.Id);
        if (skip)
            return false;

        AcquireSlot& slot = surface->Acquire[surface->AcquireIndex];
        if (!WaitForValue(slot.Value))
        {
            failed = true;
            return false;
        }
        const VkResult result = vkAcquireNextImageKHR(_device, surface->Swapchain, UINT64_MAX, slot.Semaphore, VK_NULL_HANDLE, &surface->ImageIndex);
        if (result == VK_ERROR_OUT_OF_DATE_KHR)
        {
            surface->Stale = true;
            return false;
        }
        if (result == VK_SUBOPTIMAL_KHR)
            surface->Stale = true;
        else if (!Check(result, "vkAcquireNextImageKHR"))
        {
            failed = true;
            return false;
        }
        surface->AcquiredSlot = surface->AcquireIndex;
        surface->AcquireIndex = (surface->AcquireIndex + 1) % AcquireSlots;
        width = surface->Width;
        height = surface->Height;
        format = FromVk(surface->Format);
        return true;
    }

}
