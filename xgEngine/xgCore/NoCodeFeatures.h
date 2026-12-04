// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include <vector>
#include "xgRenderScene.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* FullscreenPassTypeId = "xg.FullscreenPass";
    inline constexpr const char* DrawObjectsTypeId = "xg.DrawObjects";

    // The engine's no-code render feature types, which pipeline assets configure through settings alone:
    // xg.FullscreenPass (a //@pass fullscreen shader asset over the view colour, with four float4 parameters) and
    // xg.DrawObjects (the view's scene draws again, filtered by pass tag, optionally with an override material). They
    // are registered with each renderer as XG_RenderBuiltinOwner and run on the same C ABI as module features; their
    // asset settings resolve through the shader and material resources, acquired on first use and released once no
    // instance has asked for them for a few seconds.
    class NoCodeFeatures
    {
    public:
        NoCodeFeatures() = default;
        ~NoCodeFeatures();
        NoCodeFeatures(const NoCodeFeatures&) = delete;
        NoCodeFeatures& operator=(const NoCodeFeatures&) = delete;

        // Registers the types with the scene's renderer (after it changed; their instances went with the old one).
        void Register(RenderSceneSystem& scene);
        // Where shader and material GUIDs resolve. Null releases every resource (before those types go away).
        void SetResources(ResourceSystem* resources, ResourceTypeID shaderType, ResourceTypeID materialType, uint32_t moduleId);
        // Releases what nothing asked for lately (once a frame).
        void Collect();

        // The renderer shader of a shader asset; 0 while it loads, when it failed or for the zero GUID.
        uint64_t ShaderId(const ResourceGUID& shader);
        // The renderer material of a material asset; 0 while it (or its shader and textures) loads, when it failed or
        // for the zero GUID.
        uint64_t MaterialId(const ResourceGUID& material);

    private:
        struct Use
        {
            ResourceGUID Guid = {};
            ResourceTypeID Type = 0;
            ResourceHandle Handle = 0;
            uint64_t LastFrame = 0;
            bool Reported = false;
        };

        Use* Acquire(ResourceTypeID type, const ResourceGUID& guid);
        void ReleaseAll();

        ResourceSystem* _resources = nullptr;
        ResourceTypeID _shaderType = 0;
        ResourceTypeID _materialType = 0;
        uint32_t _moduleId = 0;
        std::vector<Use> _uses;
        uint64_t _frame = 0;
    };
}
