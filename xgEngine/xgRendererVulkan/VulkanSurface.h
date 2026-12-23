// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "framework.h"

namespace xg::rhi {

    // How Vulkan draws into the windows of one window system. A new window system is a new entry in VulkanSurface.cpp.
    struct SurfaceSource
    {
        // As xg::Window::GetWindowSystem reports it.
        const char* WindowSystem;
        // The instance extension Create needs.
        const char* Extension;
        VkResult (*Create)(VkInstance instance, const Window& window, VkSurfaceKHR& surface);
    };

    // The source for the window's window system; nullptr when there is none.
    const SurfaceSource* FindSurfaceSource(const Window& window);

} // namespace xg::rhi
