// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "RendererCore.h"
#include "VulkanDevice.h"
#include "xgLog.h"

XG_MODULE_EXPORT void XG_RendererSetLogger(xg::Logger* logger)
{
    xg::SetLogger(logger);
    xg::SetLogModule("root");
}

XG_MODULE_EXPORT void XG_RendererSetJobSystem(xg::JobSystem* jobs)
{
    xg::SetRendererJobSystem(jobs);
}

XG_MODULE_EXPORT void XG_RendererSetCacheFolder(const char* folder)
{
    xg::SetRendererCacheFolder(folder);
}

XG_MODULE_EXPORT void XG_RendererSetSoftware(bool allowed)
{
    xg::SetRendererSoftware(allowed);
}

XG_MODULE_EXPORT xg::Renderer* XG_CreateRenderer(xg::Window& window)
{
    auto* renderer = new xg::RendererCore(xg::xgMakeUnique<xg::rhi::VulkanDevice>(window), "RendererVulkan");
    if (!renderer->Initialize(window))
    {
        delete renderer;
        return nullptr;
    }
    return renderer;
}

XG_MODULE_EXPORT void XG_DestroyRenderer(xg::Renderer* renderer)
{
    delete renderer;
}
