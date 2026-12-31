// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "WindowSDL.h"
#include "xgEvent.h"
#include "xgEventHelpers.h"
#include "xgLog.h"

#include <SDL3/SDL.h>
#include "platform/xgSDLToEvent.h"

#include <cstring>
#include <unordered_map>

namespace xg {
    namespace
    {
        std::unordered_map<SDL_WindowID, WindowSDL*>& Registry()
        {
            static std::unordered_map<SDL_WindowID, WindowSDL*> windows;
            return windows;
        }

        // What differs per window system: where SDL keeps a window's handle and connection, and whether hidden windows can
        // be drawn into. Where they can't, presenting to one waits until it's shown.
        struct NativeProperties
        {
            const char* WindowSystem;
            const char* Handle;
            bool HandleIsNumber;
            const char* Connection;
            bool DrawsWhileHidden;
        };

        constexpr NativeProperties WindowSystems[] = {
            { "windows", SDL_PROP_WINDOW_WIN32_HWND_POINTER, false, nullptr, true },
            { "x11", SDL_PROP_WINDOW_X11_WINDOW_NUMBER, true, SDL_PROP_WINDOW_X11_DISPLAY_POINTER, true },
            { "wayland", SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER, false, SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER, false },
            { "cocoa", SDL_PROP_WINDOW_COCOA_WINDOW_POINTER, false, nullptr, true },
        };

        const NativeProperties* CurrentWindowSystem()
        {
            const char* driver = SDL_GetCurrentVideoDriver();
            for (const NativeProperties& properties : WindowSystems)
                if (driver && std::strcmp(properties.WindowSystem, driver) == 0)
                    return &properties;
            return nullptr;
        }

#if defined(__linux__)
        // Xlib's XErrorEvent, so that xgPlatform builds without the X11 headers.
        struct X11Error
        {
            int Type;
            void* Display;
            unsigned long Resource;
            unsigned long Serial;
            unsigned char Code;
            unsigned char Request;
            unsigned char Minor;
        };

        int LogX11Error(void*, X11Error* error)
        {
            Log(MessageType::Warning, "X11 error %d in request %d.%d (resource 0x%lx)", error->Code, error->Request, error->Minor, error->Resource);
            return 0;
        }

        // Xlib's default handler ends the process, which another program can cause: it is enough that it closes while it
        // asks for the clipboard. SDL's own temporary handlers restore this one.
        void KeepRunningOnX11Errors()
        {
            const char* driver = SDL_GetCurrentVideoDriver();
            if (!driver || std::strcmp(driver, "x11") != 0)
                return;
            static SDL_SharedObject* _x11 = SDL_LoadObject("libX11.so.6");
            using Handler = int (*)(void*, X11Error*);
            using SetErrorHandler = Handler (*)(Handler);
            if (const auto set = _x11 ? reinterpret_cast<SetErrorHandler>(SDL_LoadFunction(_x11, "XSetErrorHandler")) : nullptr)
                set(LogX11Error);
        }
#endif
    }

    static SDL_HitTestResult SDLCALL WindowHitTest(SDL_Window*, const SDL_Point* point, void* data)
    {
        return static_cast<SDL_HitTestResult>(static_cast<const WindowSDL*>(data)->HitTestPoint(point->x, point->y));
    }

    // ------------------------------------------------------------
    // Constructor
    // ------------------------------------------------------------
    WindowSDL::WindowSDL(const char* title,
        int w,
        int h,
        uint32_t flags)
        : _width(w)
        , _height(h)
    {
        SDL_SetHint(SDL_HINT_MOUSE_FOCUS_CLICKTHROUGH, "1");
        SDL_Init(SDL_INIT_VIDEO | SDL_INIT_GAMEPAD);
#if defined(__linux__)
        KeepRunningOnX11Errors();
#endif

        _sdlWindow = SDL_CreateWindow(title, _width, _height,
            SDL_WINDOW_RESIZABLE | ((flags & WindowCreateFlagsHidden) ? SDL_WINDOW_HIDDEN : 0));
        Register();
    }

    WindowSDL::WindowSDL(const WindowDesc& desc)
        : _secondary(true)
        , _width(desc.Width)
        , _height(desc.Height)
    {
        SDL_WindowFlags flags = 0;
        if (desc.Flags & WindowCreateFlagsHidden)
            flags |= SDL_WINDOW_HIDDEN;
        if (desc.Flags & WindowCreateFlagsBorderless)
            flags |= SDL_WINDOW_BORDERLESS;
        if (desc.Flags & WindowCreateFlagsNoTaskbar)
            flags |= SDL_WINDOW_UTILITY;
        if (desc.Flags & WindowCreateFlagsTopMost)
            flags |= SDL_WINDOW_ALWAYS_ON_TOP;

        _sdlWindow = SDL_CreateWindow(desc.Title ? desc.Title : "", (std::max)(desc.Width, 1), (std::max)(desc.Height, 1), flags);
        if (_sdlWindow)
            SDL_SetWindowPosition(_sdlWindow, desc.X, desc.Y);
        _focused = false;
        Register();
    }

    void WindowSDL::Register()
    {
        if (_sdlWindow)
            Registry()[SDL_GetWindowID(_sdlWindow)] = this;
    }

    WindowSDL* WindowSDL::Find(SDL_Window* window)
    {
        if (!window)
            return nullptr;
        auto it = Registry().find(SDL_GetWindowID(window));
        return it == Registry().end() ? nullptr : it->second;
    }

    // ------------------------------------------------------------
    // Destructor
    // ------------------------------------------------------------
    WindowSDL::~WindowSDL()
    {
        for (SDL_Cursor*& cursor : _cursors)
        {
            if (cursor)
                SDL_DestroyCursor(cursor);
            cursor = nullptr;
        }

        if (_sdlWindow)
        {
            Registry().erase(SDL_GetWindowID(_sdlWindow));
            SDL_DestroyWindow(_sdlWindow);
            _sdlWindow = nullptr;
        }

        if (!_secondary)
            SDL_Quit();
    }

    // ------------------------------------------------------------
    // PollEvents
    // ------------------------------------------------------------
    void WindowSDL::ApplyEvent(const SDL_Event& sdl)
    {
        switch (sdl.type)
        {
        case SDL_EVENT_WINDOW_RESIZED:
            _width = sdl.window.data1;
            _height = sdl.window.data2;
            break;

        case SDL_EVENT_WINDOW_MINIMIZED:
            _minimized = true;
            break;

        case SDL_EVENT_WINDOW_RESTORED:
            _minimized = false;
            break;

        case SDL_EVENT_WINDOW_FOCUS_GAINED:
            _focused = true;
            break;

        case SDL_EVENT_WINDOW_FOCUS_LOST:
            _focused = false;
            break;

        case SDL_EVENT_WINDOW_CLOSE_REQUESTED:
            _closeRequested = true;
            if (!_secondary)
                RequestClose();
            break;
        }
    }

    void WindowSDL::PollEvents()
    {
        if (_secondary)
            return;

        SDL_Event sdl;
        while (SDL_PollEvent(&sdl))
        {
            SDL_Window* source = SDL_GetWindowFromEvent(&sdl);
            WindowSDL* owner = Find(source);
            if (source && !owner)
                continue;

            if (sdl.type == SDL_EVENT_QUIT)
                RequestClose();
            else if (sdl.type == SDL_EVENT_GAMEPAD_ADDED)
                SDL_OpenGamepad(sdl.gdevice.which);
            else if (sdl.type == SDL_EVENT_GAMEPAD_REMOVED)
            {
                if (SDL_Gamepad* pad = SDL_GetGamepadFromID(sdl.gdevice.which))
                    SDL_CloseGamepad(pad);
            }
            if (owner)
                owner->ApplyEvent(sdl);

            xgEvent e = xg::FromSDL(sdl);
            e.Source = owner;

            if (_queue && e.Type != xgEventType::None && (owner == this || !owner))
                _queue->Push(e);

            if (_dispatcher)
            {
                if (e.Type == xgEventType::None)
                    e.Type = xgEventType::Platform;
                e.Native = &sdl;
                _dispatcher->Dispatch(e);
            }
        }
    }

    // ------------------------------------------------------------
    // Native handle
    // ------------------------------------------------------------
    void* WindowSDL::GetNativeHandle() const noexcept
    {
        const NativeProperties* properties = CurrentWindowSystem();
        if (!properties)
            return nullptr;
        const SDL_PropertiesID window = SDL_GetWindowProperties(_sdlWindow);
        if (properties->HandleIsNumber)
            return reinterpret_cast<void*>(static_cast<uintptr_t>(SDL_GetNumberProperty(window, properties->Handle, 0)));
        return SDL_GetPointerProperty(window, properties->Handle, nullptr);
    }

    // ------------------------------------------------------------
    // Platform window pointer (SDL_Window*)
    // ------------------------------------------------------------
    void* WindowSDL::GetPlatformWindow() const noexcept
    {
        return _sdlWindow;
    }

    void WindowSDL::SetEventQueue(EventQueue* q)
    {
        _queue = q;
    }

    void WindowSDL::SetEventDispatcher(EventDispatcher* d)
    {
        _dispatcher = d;
    }

    void WindowSDL::SetTitle(const char* title)
    {
        SDL_SetWindowTitle(_sdlWindow, title ? title : "");
    }

    const char* WindowSDL::GetTitle() const noexcept
    {
        return SDL_GetWindowTitle(_sdlWindow);
    }

    void WindowSDL::RequestClose()
    {
        if (_holdClose)
            _closeHeld = true;
        else
            _shouldClose = true;
    }

    void WindowSDL::HoldCloseRequests(bool hold)
    {
        _holdClose = hold;
        if (!hold && _closeHeld)
        {
            _closeHeld = false;
            _shouldClose = true;
        }
    }

    bool WindowSDL::TakeCloseRequest()
    {
        const bool held = _closeHeld;
        _closeHeld = false;
        return held;
    }

    void WindowSDL::Minimize()
    {
        SDL_MinimizeWindow(_sdlWindow);
    }

    void WindowSDL::Maximize()
    {
        SDL_MaximizeWindow(_sdlWindow);
    }

    void WindowSDL::Restore()
    {
        SDL_RestoreWindow(_sdlWindow);
    }

    bool WindowSDL::IsMaximized() const noexcept
    {
        return (SDL_GetWindowFlags(_sdlWindow) & SDL_WINDOW_MAXIMIZED) != 0;
    }

    void WindowSDL::SetFullscreen(bool fullscreen)
    {
        SDL_SetWindowFullscreenMode(_sdlWindow, nullptr);
        SDL_SetWindowFullscreen(_sdlWindow, fullscreen);
    }

    bool WindowSDL::IsFullscreen() const noexcept
    {
        return (SDL_GetWindowFlags(_sdlWindow) & SDL_WINDOW_FULLSCREEN) != 0;
    }

    void WindowSDL::GetDrawableSize(int* width, int* height) const noexcept
    {
        *width = 0;
        *height = 0;
        const NativeProperties* properties = CurrentWindowSystem();
        const SDL_WindowFlags undrawable = SDL_WINDOW_MINIMIZED | (properties && !properties->DrawsWhileHidden ? SDL_WINDOW_HIDDEN : 0);
        if (!(SDL_GetWindowFlags(_sdlWindow) & undrawable))
            SDL_GetWindowSizeInPixels(_sdlWindow, width, height);
    }

    const char* WindowSDL::GetWindowSystem() const noexcept
    {
        const char* driver = SDL_GetCurrentVideoDriver();
        return driver ? driver : "";
    }

    void* WindowSDL::GetWindowSystemConnection() const noexcept
    {
        const NativeProperties* properties = CurrentWindowSystem();
        return properties && properties->Connection ? SDL_GetPointerProperty(SDL_GetWindowProperties(_sdlWindow), properties->Connection, nullptr) : nullptr;
    }

    void WindowSDL::SetCustomFrame(bool enabled)
    {
        if (_customFrame == enabled)
            return;
        _customFrame = enabled;
        _dragCount = 0;

        SDL_SetWindowBordered(_sdlWindow, !enabled);
        SDL_SetWindowHitTest(_sdlWindow, enabled ? &WindowHitTest : nullptr, enabled ? this : nullptr);
    }

    void WindowSDL::SetDragRegions(const WindowRect* rects, int count)
    {
        if (count < 0 || !rects)
            count = 0;
        if (count > MaxDragRegions)
            count = MaxDragRegions;
        for (int i = 0; i < count; ++i)
            _dragRects[i] = rects[i];
        _dragCount = count;
    }

    void WindowSDL::SetCursorShape(CursorShape shape)
    {
        if (shape == _cursorShape)
            return;
        _cursorShape = shape;

        if (shape == CursorShape::Hidden)
        {
            SDL_HideCursor();
            return;
        }

        static constexpr SDL_SystemCursor systemCursors[CursorCount] =
        {
            SDL_SYSTEM_CURSOR_DEFAULT,
            SDL_SYSTEM_CURSOR_TEXT,
            SDL_SYSTEM_CURSOR_MOVE,
            SDL_SYSTEM_CURSOR_NS_RESIZE,
            SDL_SYSTEM_CURSOR_EW_RESIZE,
            SDL_SYSTEM_CURSOR_NESW_RESIZE,
            SDL_SYSTEM_CURSOR_NWSE_RESIZE,
            SDL_SYSTEM_CURSOR_POINTER,
            SDL_SYSTEM_CURSOR_WAIT,
            SDL_SYSTEM_CURSOR_PROGRESS,
            SDL_SYSTEM_CURSOR_NOT_ALLOWED,
        };

        const int index = static_cast<int>(shape);
        if (index < 0 || index >= CursorCount)
            return;
        if (!_cursors[index])
            _cursors[index] = SDL_CreateSystemCursor(systemCursors[index]);
        if (_cursors[index])
            SDL_SetCursor(_cursors[index]);
        if (_cursorMode == CursorMode::Normal)
            SDL_ShowCursor();
    }

    void WindowSDL::SetCursorMode(CursorMode mode)
    {
        if (mode == _cursorMode)
            return;
        _cursorMode = mode;
        SDL_SetWindowRelativeMouseMode(_sdlWindow, mode == CursorMode::Locked);
        if (mode == CursorMode::Normal && _cursorShape != CursorShape::Hidden)
            SDL_ShowCursor();
        else
            SDL_HideCursor();
    }

    void WindowSDL::SetClipboardText(const char* text)
    {
        SDL_SetClipboardText(text ? text : "");
    }

    const char* WindowSDL::GetClipboardText()
    {
        char* text = SDL_GetClipboardText();
        _clipboard = text ? text : "";
        SDL_free(text);
        return _clipboard.c_str();
    }

    void WindowSDL::StartTextInput()
    {
        SDL_StartTextInput(_sdlWindow);
    }

    void WindowSDL::StopTextInput()
    {
        SDL_StopTextInput(_sdlWindow);
    }

    void WindowSDL::SetTextInputArea(const WindowRect& rect, int cursorX)
    {
        const SDL_Rect area = { rect.X, rect.Y, rect.Width, rect.Height };
        SDL_SetTextInputArea(_sdlWindow, &area, cursorX);
    }

    float WindowSDL::GetDisplayScale() const noexcept
    {
        const float scale = SDL_GetWindowDisplayScale(_sdlWindow);
        return scale > 0.0f ? scale : 1.0f;
    }

    void WindowSDL::SetIconRGBA(const void* rgba, int width, int height)
    {
        if (!rgba || width <= 0 || height <= 0)
            return;
        SDL_Surface* surface = SDL_CreateSurfaceFrom(width, height, SDL_PIXELFORMAT_RGBA32, const_cast<void*>(rgba), width * 4);
        if (!surface)
            return;
        SDL_SetWindowIcon(_sdlWindow, surface);
        SDL_DestroySurface(surface);
    }

    void WindowSDL::SetPosition(int x, int y)
    {
        SDL_SetWindowPosition(_sdlWindow, x, y);
    }

    void WindowSDL::GetPosition(int* x, int* y) const noexcept
    {
        int px = 0, py = 0;
        SDL_GetWindowPosition(_sdlWindow, &px, &py);
        if (x) *x = px;
        if (y) *y = py;
    }

    void WindowSDL::SetSize(int width, int height)
    {
        SDL_SetWindowSize(_sdlWindow, (std::max)(width, 1), (std::max)(height, 1));
    }

    void WindowSDL::Show()
    {
        SDL_ShowWindow(_sdlWindow);
    }

    void WindowSDL::ShowWithoutActivation()
    {
        SDL_SetHint(SDL_HINT_WINDOW_ACTIVATE_WHEN_SHOWN, "0");
        SDL_ShowWindow(_sdlWindow);
        SDL_SetHint(SDL_HINT_WINDOW_ACTIVATE_WHEN_SHOWN, "1");
    }

    void WindowSDL::Focus()
    {
        SDL_RaiseWindow(_sdlWindow);
    }

    void WindowSDL::SetOpacity(float opacity)
    {
        SDL_SetWindowOpacity(_sdlWindow, opacity);
    }

    int WindowSDL::HitTestPoint(int x, int y) const noexcept
    {
        if (IsFullscreen())
            return SDL_HITTEST_NORMAL;
        if (!IsMaximized())
        {
            int width = 0, height = 0;
            SDL_GetWindowSize(_sdlWindow, &width, &height);
            const bool left = x < ResizeBorder;
            const bool right = x >= width - ResizeBorder;
            const bool top = y < ResizeBorder;
            const bool bottom = y >= height - ResizeBorder;

            if (top && left)     return SDL_HITTEST_RESIZE_TOPLEFT;
            if (top && right)    return SDL_HITTEST_RESIZE_TOPRIGHT;
            if (bottom && left)  return SDL_HITTEST_RESIZE_BOTTOMLEFT;
            if (bottom && right) return SDL_HITTEST_RESIZE_BOTTOMRIGHT;
            if (top)             return SDL_HITTEST_RESIZE_TOP;
            if (bottom)          return SDL_HITTEST_RESIZE_BOTTOM;
            if (left)            return SDL_HITTEST_RESIZE_LEFT;
            if (right)           return SDL_HITTEST_RESIZE_RIGHT;
        }

        for (int i = 0; i < _dragCount; ++i)
        {
            const WindowRect& r = _dragRects[i];
            if (x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height)
                return SDL_HITTEST_DRAGGABLE;
        }

        return SDL_HITTEST_NORMAL;
    }

} // namespace xg
