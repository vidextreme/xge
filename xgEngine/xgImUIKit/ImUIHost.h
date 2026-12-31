// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "imgui.h"

namespace xg { class UIRenderTarget; }

namespace xg::imui::detail
{
    // Panel registry (Api.cpp), driven by the host frame and the shell.
    void DrawRegisteredPanels();
    void DockRegisteredPanels(ImGuiID center, ImGuiID left, ImGuiID right, ImGuiID bottom);
    // Fullscreen docked panels. PrepareFullscreen runs before NewFrame and drops the ones that ended. Hide takes the nodes
    // behind them out of their dock trees for one layout update (NewFrame for floating windows, DockSpace for the main
    // one) and Restore puts them back right after it.
    void PrepareFullscreen();
    void HideBehindFullscreen(bool mainDockspace);
    void RestoreBehindFullscreen();
    void LeaveFullscreen();
    void DrawRegisteredPanelsMenu();
    bool HasRegisteredMenuItems(const char* topLevel);
    void DrawRegisteredMenuItems(const char* topLevel, bool separate);
    void DrawExtraTopLevelMenus(const char* const* builtIn, int builtInCount);
    void ReleaseUserTextures();
    void SetDefaultDockSpace(ImGuiID id);
    bool HasShellToolbar();
    void DrawShellToolbar();
    void DrawShellStatusBar();

    // Host state (Host.cpp).
    UIRenderTarget* HostRenderTarget();
    bool HostEditorShell();
}
