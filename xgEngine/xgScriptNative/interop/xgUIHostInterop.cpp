// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgEngine.h"
#include "xgUIHostSession.h"
#include "xgImage.h"
#include "xgDialogs.h"
#include "xgPlatformServices.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t UIHostEditorShell = 1u << 0;
        constexpr uint32_t UIHostMultiViewport = 1u << 1;
        constexpr uint32_t UIHostNoLayoutFile = 1u << 2;
        constexpr uint32_t UIHostCustomFrame = 1u << 3;

        xg::xgUniquePtr<UIHostSession> _uiHostSession;
        ScriptEngine* _uiHostEngine = nullptr;

        Window* MainWindowOf(ScriptEngine* engine)
        {
            return engine ? static_cast<Engine*>(engine)->MainWindow.get() : nullptr;
        }
    }
}

// Starts the xgImUIKit host on the engine's main window for a module that runs without the editor kernel.
// flags: bit 0 = editor shell, bit 1 = multi-viewport, bit 2 = don't load or save imgui.ini, bit 3 = editor theme and window frame. Returns false when a host is already running.
XG_MODULE_EXPORT bool XG_UIHostStart(xg::ScriptEngine* engine, uint32_t callerModuleId, uint32_t flags)
{
    if (!engine || xg::_uiHostSession)
        return false;
    xg::SetLogger(engine->GetLogger());
    xg::UIHostOptions options;
    options.EditorShell = (flags & xg::UIHostEditorShell) != 0;
    options.MultiViewport = (flags & xg::UIHostMultiViewport) != 0;
    options.CustomFrame = (flags & xg::UIHostCustomFrame) != 0;
    if (flags & xg::UIHostNoLayoutFile)
        options.LayoutFile = "";
    auto session = xg::xgMakeUnique<xg::UIHostSession>();
    if (!session->Start(*static_cast<xg::Engine*>(engine), options))
        return false;
    xg::_uiHostSession = std::move(session);
    xg::_uiHostEngine = engine;
    xg::Log(xg::MessageType::Info, "UI host started by module %u", callerModuleId);
    return true;
}

XG_MODULE_EXPORT void XG_UIHostFrame(xg::ScriptEngine* engine, float dt)
{
    if (xg::_uiHostSession && engine == xg::_uiHostEngine)
        xg::_uiHostSession->Frame(dt);
}

XG_MODULE_EXPORT void XG_UIHostStop(xg::ScriptEngine* engine)
{
    if (!xg::_uiHostSession || engine != xg::_uiHostEngine)
        return;
    xg::_uiHostSession->Stop();
    xg::_uiHostSession.reset();
    xg::_uiHostEngine = nullptr;
}

// Closes the main window, even while close requests are held; Engine::Run then leaves its loop and shuts down normally.
XG_MODULE_EXPORT void XG_RequestQuit(xg::ScriptEngine* engine)
{
    if (xg::Window* window = xg::MainWindowOf(engine))
        window->Close();
}

// While held, the user's close requests wait for XG_TakeCloseRequest instead of closing the main window.
XG_MODULE_EXPORT void XG_HoldCloseRequests(xg::ScriptEngine* engine, bool hold)
{
    if (xg::Window* window = xg::MainWindowOf(engine))
        window->HoldCloseRequests(hold);
}

XG_MODULE_EXPORT bool XG_TakeCloseRequest(xg::ScriptEngine* engine)
{
    xg::Window* window = xg::MainWindowOf(engine);
    return window && window->TakeCloseRequest();
}

// Restores the main window when it is minimized and gives it the focus.
XG_MODULE_EXPORT void XG_BringMainWindowToFront(xg::ScriptEngine* engine)
{
    xg::Window* window = xg::MainWindowOf(engine);
    if (!window)
        return;
    if (window->IsMinimized())
        window->Restore();
    window->Focus();
}

XG_MODULE_EXPORT void XG_SetMainWindowTitle(xg::ScriptEngine* engine, const char* title)
{
    xg::Window* window = xg::MainWindowOf(engine);
    if (window && title)
        window->SetTitle(title);
}

// The title stays valid until it changes.
XG_MODULE_EXPORT const char* XG_GetMainWindowTitle(xg::ScriptEngine* engine)
{
    xg::Window* window = xg::MainWindowOf(engine);
    return window ? window->GetTitle() : nullptr;
}

struct XG_WindowState
{
    int32_t X;
    int32_t Y;
    int32_t Width;
    int32_t Height;
    uint32_t Flags;
};

namespace
{
    constexpr uint32_t _windowMaximized = 1u << 0;
    constexpr uint32_t _windowFullscreen = 1u << 1;
}

// The main window's position and size (the restored size while maximized or fullscreen is whatever the OS reports)
// and its maximized (1) / fullscreen (2) flags.
XG_MODULE_EXPORT bool XG_GetMainWindowState(xg::ScriptEngine* engine, XG_WindowState* out)
{
    xg::Window* window = xg::MainWindowOf(engine);
    if (!window || !out)
        return false;
    window->GetPosition(&out->X, &out->Y);
    out->Width = window->GetWidth();
    out->Height = window->GetHeight();
    out->Flags = (window->IsMaximized() ? _windowMaximized : 0u) | (window->IsFullscreen() ? _windowFullscreen : 0u);
    return true;
}

// Moves and sizes the main window, then applies maximized or fullscreen.
XG_MODULE_EXPORT bool XG_SetMainWindowState(xg::ScriptEngine* engine, const XG_WindowState* state)
{
    xg::Window* window = xg::MainWindowOf(engine);
    if (!window || !state || state->Width <= 0 || state->Height <= 0)
        return false;
    if (window->IsFullscreen())
        window->SetFullscreen(false);
    if (window->IsMaximized())
        window->Restore();
    window->SetSize(state->Width, state->Height);
    window->SetPosition(state->X, state->Y);
    if ((state->Flags & _windowFullscreen) != 0)
        window->SetFullscreen(true);
    else if ((state->Flags & _windowMaximized) != 0)
        window->Maximize();
    return true;
}

// Covers the display with the main window, or puts it back the way it was before.
XG_MODULE_EXPORT void XG_SetMainWindowFullscreen(xg::ScriptEngine* engine, bool fullscreen)
{
    xg::Window* window = xg::MainWindowOf(engine);
    if (window && window->IsFullscreen() != fullscreen)
        window->SetFullscreen(fullscreen);
}

// The displays' bounds and work areas (desktop coordinates). Returns how many were written.
XG_MODULE_EXPORT int32_t XG_GetMonitors(xg::MonitorInfo* monitors, int32_t maxCount)
{
    xg::PlatformServices* services = xg::GetPlatformServices();
    return services ? services->GetMonitors(monitors, maxCount) : 0;
}

// Loads a BMP or PNG as tightly packed RGBA8. Free the result with XG_FreeImageRGBA.
XG_MODULE_EXPORT uint8_t* XG_LoadImageRGBA(const char* path, int* width, int* height)
{
    xg::ImageRGBA image = {};
    if (!xg::LoadImageRGBA(path, &image))
        return nullptr;
    if (width)
        *width = image.Width;
    if (height)
        *height = image.Height;
    return image.Pixels;
}

// Writes tightly packed RGBA8 pixels as a PNG.
XG_MODULE_EXPORT bool XG_SaveImagePNG(const char* path, const uint8_t* rgba, int32_t width, int32_t height)
{
    return xg::SaveImagePNG(path, rgba, width, height);
}

XG_MODULE_EXPORT void XG_FreeImageRGBA(uint8_t* pixels)
{
    xg::ImageRGBA image = { 0, 0, pixels };
    xg::FreeImageRGBA(&image);
}

XG_MODULE_EXPORT void XG_ShowOpenFolderDialog(xg::ScriptEngine* engine, const char* defaultLocation,
    xg::DialogCallback callback, void* user)
{
    xg::ShowOpenFolderDialog(xg::MainWindowOf(engine), defaultLocation, callback, user);
}

XG_MODULE_EXPORT void XG_ShowOpenFileDialog(xg::ScriptEngine* engine, const char* filterName, const char* filterPattern,
    const char* defaultLocation, xg::DialogCallback callback, void* user)
{
    xg::ShowOpenFileDialog(xg::MainWindowOf(engine), filterName, filterPattern, defaultLocation, callback, user);
}

XG_MODULE_EXPORT void XG_ShowSaveFileDialog(xg::ScriptEngine* engine, const char* filterName, const char* filterPattern,
    const char* defaultLocation, xg::DialogCallback callback, void* user)
{
    xg::ShowSaveFileDialog(xg::MainWindowOf(engine), filterName, filterPattern, defaultLocation, callback, user);
}
