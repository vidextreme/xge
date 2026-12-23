// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgRenderer.h"
#include "xgModules.h"
#include "xgLog.h"
#include "xgEnv.h"
#include <filesystem>
#include <string>

// Generate EnsureRendererLoaded() using the macro system
XG_DEFINE_MODULE_LOADER(xg, Renderer);

namespace xg
{
    namespace
    {
        // The per-user folder the drivers' pipeline caches are kept in: <home>/ExtremeFocusGames/XGE/Cache/Pipelines.
        std::string PipelineCacheFolder()
        {
            std::filesystem::path home;
#if XG_PLATFORM_WINDOWS
            wchar_t* profile = nullptr;
            size_t length = 0;
            if (_wdupenv_s(&profile, &length, L"USERPROFILE") == 0 && profile)
            {
                home = profile;
                free(profile);
            }
#else
            char value[1024];
            if (xg::GetEnv("HOME", value, sizeof(value)))
                home = value;
#endif
            if (home.empty())
                return {};
            const std::u8string folder = (home / "ExtremeFocusGames" / "XGE" / "Cache" / "Pipelines").u8string();
            return std::string(folder.begin(), folder.end());
        }
    }

    void DestroyRendererRaw(Renderer* renderer)
    {
        if (!renderer)
            return;

        EnsureRendererLoaded();

        XG_MODULE_PROCEDURE(xg, Renderer, XG_DestroyRenderer);
        if (!XG_MODULE_CALL(XG_DestroyRenderer))
            return;
        XG_MODULE_CALL(XG_DestroyRenderer)(renderer);
    }
    void DestroyRenderer(RendererUnique& renderer)
    {
        renderer.reset();
    }
    RendererUnique CreateRenderer(Window& window, JobSystem* jobs, bool software)
    {
        EnsureRendererLoaded();

        XG_MODULE_PROCEDURE_NAMED(xg, Renderer, XG_RendererSetLogger, setLogger);
        if (XG_MODULE_CALL_NAMED(setLogger))
            XG_MODULE_CALL_NAMED(setLogger)(xg::GetLogger());
        XG_MODULE_PROCEDURE_NAMED(xg, Renderer, XG_RendererSetJobSystem, setJobSystem);
        if (XG_MODULE_CALL_NAMED(setJobSystem))
            XG_MODULE_CALL_NAMED(setJobSystem)(jobs);
        XG_MODULE_PROCEDURE_NAMED(xg, Renderer, XG_RendererSetCacheFolder, setCacheFolder);
        if (XG_MODULE_CALL_NAMED(setCacheFolder))
            XG_MODULE_CALL_NAMED(setCacheFolder)(PipelineCacheFolder().c_str());
        XG_MODULE_PROCEDURE_NAMED(xg, Renderer, XG_RendererSetSoftware, setSoftware);
        if (XG_MODULE_CALL_NAMED(setSoftware))
            XG_MODULE_CALL_NAMED(setSoftware)(software);

        XG_MODULE_PROCEDURE(xg, Renderer, XG_CreateRenderer);
        if (!XG_MODULE_CALL(XG_CreateRenderer))
        {
            xg::Log(xg::MessageType::Error, "Renderer DLL has no XG_CreateRenderer export: %s", xg::RendererDLL ? xg::RendererDLL : "(null)");
            return RendererUnique(XG_EMPTY_UNIQUE_HANDLE());
        }
        xgUniqueHandle handle = xgUniqueHandle({ XG_MODULE_CALL(XG_CreateRenderer)(window), (void(*)(void*)) &DestroyRendererRaw});

        return RendererUnique(handle);
    }
}

#pragma message("Compiling xgRendererAPI.cpp with XG_API = " XG_STRINGIFY(XG_API))
