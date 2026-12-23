// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "VulkanSurface.h"

#include <cstdint>
#include <cstring>

#if !XG_PLATFORM_WINDOWS
// The names Vulkan's window system headers use, so building needs no X11 or Wayland headers.
struct _XDisplay;
typedef struct _XDisplay Display;
typedef unsigned long Window;
typedef unsigned long VisualID;
#include "vulkan/vulkan_wayland.h"
#include "vulkan/vulkan_xlib.h"
#endif

namespace xg::rhi {
    namespace
    {
#if XG_PLATFORM_WINDOWS
        VkResult CreateWin32(VkInstance instance, const xg::Window& window, VkSurfaceKHR& surface)
        {
            VkWin32SurfaceCreateInfoKHR info = { VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR };
            info.hinstance = GetModuleHandleW(nullptr);
            info.hwnd = static_cast<HWND>(window.GetNativeHandle());
            return info.hwnd ? vkCreateWin32SurfaceKHR(instance, &info, nullptr, &surface) : VK_ERROR_INITIALIZATION_FAILED;
        }

        constexpr SurfaceSource Sources[] = {
            { "windows", VK_KHR_WIN32_SURFACE_EXTENSION_NAME, CreateWin32 },
        };
#else
        VkResult CreateX11(VkInstance instance, const xg::Window& window, VkSurfaceKHR& surface)
        {
            const auto create = reinterpret_cast<PFN_vkCreateXlibSurfaceKHR>(vkGetInstanceProcAddr(instance, "vkCreateXlibSurfaceKHR"));
            VkXlibSurfaceCreateInfoKHR info = { VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR };
            info.dpy = static_cast<Display*>(window.GetWindowSystemConnection());
            info.window = static_cast<::Window>(reinterpret_cast<uintptr_t>(window.GetNativeHandle()));
            return create && info.dpy && info.window ? create(instance, &info, nullptr, &surface) : VK_ERROR_INITIALIZATION_FAILED;
        }

        VkResult CreateWayland(VkInstance instance, const xg::Window& window, VkSurfaceKHR& surface)
        {
            const auto create = reinterpret_cast<PFN_vkCreateWaylandSurfaceKHR>(vkGetInstanceProcAddr(instance, "vkCreateWaylandSurfaceKHR"));
            VkWaylandSurfaceCreateInfoKHR info = { VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR };
            info.display = static_cast<wl_display*>(window.GetWindowSystemConnection());
            info.surface = static_cast<wl_surface*>(window.GetNativeHandle());
            return create && info.display && info.surface ? create(instance, &info, nullptr, &surface) : VK_ERROR_INITIALIZATION_FAILED;
        }

        constexpr SurfaceSource Sources[] = {
            { "x11", VK_KHR_XLIB_SURFACE_EXTENSION_NAME, CreateX11 },
            { "wayland", VK_KHR_WAYLAND_SURFACE_EXTENSION_NAME, CreateWayland },
        };
#endif
    }

    const SurfaceSource* FindSurfaceSource(const xg::Window& window)
    {
        const char* system = window.GetWindowSystem();
        for (const SurfaceSource& source : Sources)
            if (std::strcmp(source.WindowSystem, system) == 0)
                return &source;
        return nullptr;
    }

} // namespace xg::rhi
