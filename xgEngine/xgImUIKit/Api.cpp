// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "xgImUI.h"
#include "ImUIInternal.h"
#include "ImUIHost.h"
#include "backends/UIPlatformBackend.h"
#include "xgUIDraw.h"
#include "xgEnv.h"

#include <algorithm>
#include <cctype>
#include <cfloat>
#include <cmath>
#include <cstdlib>
#include <cstddef>
#include <cstdio>
#include <optional>
#include <cstring>
#include <string>
#include <utility>
#include <vector>

namespace xg::imui
{
    // The place of a folded panel in its auto-hide strip: the heights its vertical tabs need (labelled, icons, icons closer
    // together; 0 = it has none), and its tab and its open vertical tabs with where they slide from and to.
    struct StripTabs
    {
        float Labelled = 0.0f;
        float Icons = 0.0f;
        float Compact = 0.0f;
        int Frames = 0;
        bool Expanded = false;
        bool Named = true;
        // Set while the panel draws into (Active) and has drawn into (Used) the strip.
        bool Active = false;
        bool Used = false;
        float Gap = 0.0f;
        float Top = 0.0f;
        float Size = 0.0f;
        float SizeFrom = 0.0f;
        float SizeTo = 0.0f;
        float Body = 0.0f;
        float BodyFrom = 0.0f;
        float BodyTo = 0.0f;
        ImVec2 BodyMin;
    };

    struct PanelEntry
    {
        std::string Title;
        std::string WindowName;
        std::string MenuPath;
        DockSlot Slot = DockSlot::Floating;
        Icon PanelIcon = Icon::None;
        PanelFlags Flags = PanelFlags::None;
        PanelGUIFn OnGUI = nullptr;
        PanelEventFn OnOpen = nullptr;
        PanelEventFn OnClose = nullptr;
        void* User = nullptr;
        bool Open = true;
        bool FocusRequest = false;
        bool DockRequest = false;
        // Frames left to keep this panel the selected tab of its dock node: windows appearing in a rebuilt layout
        // take the selection for the first frames.
        int SelectTabFrames = 0;
        Rect InitialRect;
        bool Removed = false;
        // A docked panel alone in its dock node has no tab bar; its tab is drawn over the top edge while hovered.
        bool TabRevealed = false;
        // XG_ImUISetPanelTabButton and XG_ImUISetPanelTint.
        Icon TabButton = Icon::None;
        bool TabButtonOn = false;
        bool TabButtonRoom = false;
        bool TabButtonPressed = false;
        std::string TabButtonTip;
        ImU32 Tint = 0;
        ImGuiID RevealButtonId = 0;
        ImGuiID RevealTabId = 0;
        ImGuiID RevealCloseId = 0;
        ImGuiID RevealFullscreenId = 0;
        ImGuiID RevealAutoHideId = 0;
        StripTabs Strip;
        float ResizeGrab = 0.0f;
        // The floating window this panel draws the expand button for (itself, or its dock node's host), from the
        // last frame: the expanded state is kept up to date through it before the next Begin.
        ImGuiID ExpandKey = 0;
        ImGuiID ExpandTarget = 0;
        Vec2 MinSize;
        Vec2 MaxSize;
        bool HasSizeLimits = false;
        Vec2 SizeRequest;
        // Palettes only: alpha of the frame (fill, border, background, resize grips); the content keeps its own.
        float FrameAlpha = 1.0f;
        // Palettes attached to another panel (XG_ImUISetPanelAttach).
        bool Attached = false;
        bool AttachPick = false;
        bool WasMoving = false;
        bool PaletteFocused = false;
        PanelEntry* AttachTarget = nullptr;
        PanelCorner AttachCorner = PanelCorner::TopLeft;
        Vec2 AttachOffset;
    };

    struct MenuItemEntry
    {
        std::string TopLevel;
        std::string SubPath;
        std::string Shortcut;
        MenuFn Callback = nullptr;
        void* User = nullptr;
        bool Removed = false;
    };

    struct TextureEntry
    {
        ImTextureData* Data = nullptr;
    };

    struct Context
    {
        static constexpr int MaxCanvasDepth = 8;

        PanelEntry* Panel = nullptr;
        ImVec2 ContentOrigin;
        ImVec2 CanvasOrigins[MaxCanvasDepth];
        int CanvasDepth = 0;

        // Open tree rows: the arrow is drawn when the row ends, above the row's own fills.
        struct TreeRowFrame
        {
            ImVec2 ArrowLeft;
            ImU32 ArrowColor = 0;
            bool HasArrow = false;
            bool Expanded = false;
        };
        TreeRowFrame TreeRows[MaxCanvasDepth];
        int TreeRowDepth = 0;

        DrawLayer Layer = DrawLayer::Panel;
        int ToolbarCount = 0;
        bool RowRightClicked = false;
        uint32_t MixedMask = 0;
        bool CardRightClicked = false;
        imui::Icon CardActionIcon = imui::Icon::None;
        std::string CardActionTooltip;
        bool CardActionEnabled = true;
        bool CardActionClicked = false;
        bool CardDragEnabled = false;
        bool KeepPopupOnEscape = false;
        float PopupMaxHeight = 0.0f;
        bool CardDragStarted = false;
        bool CardMenuSet = false;
        std::string CardMenuTooltip;
        bool CardMenuClicked = false;
        struct CardBadge
        {
            std::string Text;
            Color32 Color;
            std::string Tooltip;
        };
        std::vector<CardBadge> CardBadges;

        // Layout groups: rows and columns. Stretch items (FlexibleSpace, fill-size widgets) share the space left
        // after the fixed items, measured on the previous frame and kept in the window's state storage.
        static constexpr int MaxLayoutDepth = 16;
        struct LayoutFrame
        {
            ImGuiWindow* Window = nullptr;
            bool Horizontal = false;
            bool Group = false;
            float Spacing = 0.0f;
            float PendingSpace = 0.0f;
            int Items = 0;
            ImGuiID FixedId = 0;
            ImGuiID CountId = 0;
            ImVec2 Start;
            float Share = 0.0f;
            float StretchUsed = 0.0f;
            int Stretches = 0;
        };
        LayoutFrame Layouts[MaxLayoutDepth];
        int LayoutDepth = 0;
        int LayoutOverflow = 0;
        int LayoutCounter = 0;

        static constexpr int MaxListDepth = 4;
        struct ListFrame
        {
            int Count = 0;
            int Last = 0;
            float RowHeight = 0.0f;
            bool ScrollToBottom = false;
            bool NoStripes = false;
        };
        ListFrame Lists[MaxListDepth];
        int ListDepth = 0;

        static constexpr int MaxScrollDepth = 4;
        ImVec2 ScrollOrigins[MaxScrollDepth];
        bool ScrollFollow[MaxScrollDepth] = {};
        int ScrollDepth = 0;

        static constexpr int MaxRegionDepth = 4;
        struct RegionFrame
        {
            ImVec2 ContentOrigin;
            int CanvasDepth = 0;
            ImVec2 CanvasOrigins[MaxCanvasDepth];
        };
        RegionFrame Regions[MaxRegionDepth];
        int RegionDepth = 0;

        static constexpr int MaxCardDepth = 4;
        struct CardFrame
        {
            ImVec2 Origin;
            bool BodyOpen = false;
        };
        CardFrame Cards[MaxCardDepth];
        int CardDepth = 0;
        int CardOverflow = 0;

        ImGuiWindow* PanelWindow = nullptr;

        ImVec2 Origin() const { return CanvasDepth > 0 ? CanvasOrigins[CanvasDepth - 1] : ContentOrigin; }
        ImVec2 ToScreen(const Vec2& v) const { const ImVec2 o = Origin(); return ImVec2(o.x + v.x, o.y + v.y); }
        ImDrawList* DrawList() const
        {
            return Layer == DrawLayer::Foreground ? ImGui::GetForegroundDrawList(ImGui::GetWindowViewport()) : ImGui::GetWindowDrawList();
        }
    };
}

namespace
{
    using namespace xg;
    using namespace xg::imui;

    std::vector<PanelEntry*> _panels;
    std::vector<MenuItemEntry*> _menuItems;
    std::vector<TextureEntry*> _textures;
    bool _drawing = false;
    ImGuiID _dockIds[5] = {};

    ImU32 ToImU32(Color32 c) { return IM_COL32(c.r, c.g, c.b, c.a); }
    Color32 ToColor32(ImU32 c)
    {
        return Color32(static_cast<uint8_t>(c >> IM_COL32_R_SHIFT), static_cast<uint8_t>(c >> IM_COL32_G_SHIFT),
            static_cast<uint8_t>(c >> IM_COL32_B_SHIFT), static_cast<uint8_t>(c >> IM_COL32_A_SHIFT));
    }
    ImVec2 ToImVec2(const Vec2& v) { return ImVec2(v.x, v.y); }
    Vec2 LoadVec2(const Vec2* v) { return v ? interop::Load(v) : Vec2(); }
    Rect LoadRect(const Rect* r) { return r ? interop::Load(r) : Rect(); }

    void FlushRemoved()
    {
        for (auto it = _panels.begin(); it != _panels.end();)
        {
            if ((*it)->Removed)
            {
                delete *it;
                it = _panels.erase(it);
            }
            else
                ++it;
        }
        for (auto it = _menuItems.begin(); it != _menuItems.end();)
        {
            if ((*it)->Removed)
            {
                delete *it;
                it = _menuItems.erase(it);
            }
            else
                ++it;
        }
    }

    bool InFrame()
    {
        return ImGui::GetCurrentContext() != nullptr && ImGui::GetCurrentContext()->WithinFrameScope;
    }

    bool IsRegistered(PanelHandle panel)
    {
        return std::find(_panels.begin(), _panels.end(), panel) != _panels.end();
    }

    // Rows report Hovered while the mouse is anywhere over them, including over items placed on top of the row.
    Result RowHoverResult(const ImVec2& rowMin, const ImVec2& rowMax)
    {
        const bool hovered = ImGui::IsWindowHovered(ImGuiHoveredFlags_AllowWhenBlockedByActiveItem)
            && ImGui::IsMouseHoveringRect(rowMin, rowMax, true);
        return hovered ? Result::Hovered : Result::None;
    }

    Result ItemResult(bool changed)
    {
        Result result = changed ? Result::Changed : Result::None;
        if (ImGui::IsItemHovered())
            result = result | Result::Hovered;
        if (ImGui::IsItemActive())
            result = result | Result::Active;
        if (ImGui::IsItemClicked(ImGuiMouseButton_Left))
            result = result | Result::Clicked;
        if (ImGui::IsItemHovered() && ImGui::IsMouseReleased(ImGuiMouseButton_Right))
            result = result | Result::RightClicked;
        if (ImGui::IsItemHovered() && ImGui::IsMouseDoubleClicked(ImGuiMouseButton_Left))
            result = result | Result::DoubleClicked;
        return result;
    }

    // Layout cursor saved around an item placed at an explicit position (hit areas, placed icon buttons), so the
    // placed item changes neither where the next item goes (also after SameLine) nor the window's boundaries.
    struct CursorState
    {
        ImVec2 Pos;
        ImVec2 PrevLinePos;
        ImVec2 PrevLineSize;
        float PrevLineTextBaseOffset = 0.0f;
        bool IsSameLine = false;
        bool IsSetPos = false;

        static CursorState Save()
        {
            const ImGuiWindowTempData& dc = ImGui::GetCurrentWindow()->DC;
            return CursorState{ dc.CursorPos, dc.CursorPosPrevLine, dc.PrevLineSize, dc.PrevLineTextBaseOffset, dc.IsSameLine, dc.IsSetPos };
        }

        void Restore() const
        {
            ImGuiWindowTempData& dc = ImGui::GetCurrentWindow()->DC;
            dc.CursorPos = Pos;
            dc.CursorPosPrevLine = PrevLinePos;
            dc.PrevLineSize = PrevLineSize;
            dc.PrevLineTextBaseOffset = PrevLineTextBaseOffset;
            dc.IsSameLine = IsSameLine;
            dc.IsSetPos = IsSetPos;
        }
    };

    CursorState _regionCursors[Context::MaxRegionDepth];

    Context::LayoutFrame* CurrentLayout(Context* ctx)
    {
        if (!ctx || ctx->LayoutDepth <= 0)
            return nullptr;
        Context::LayoutFrame& frame = ctx->Layouts[ctx->LayoutDepth - 1];
        return frame.Window == ImGui::GetCurrentWindow() ? &frame : nullptr;
    }

    // Called before every layout item: places it after the previous item in a row.
    void LayoutItem(Context* ctx, bool textItem = false)
    {
        Context::LayoutFrame* frame = CurrentLayout(ctx);
        if (!frame)
            return;
        if (frame->Horizontal)
        {
            if (frame->Items > 0 && !ImGui::GetCurrentWindow()->DC.IsSameLine)
                ImGui::SameLine(0.0f, frame->Spacing + frame->PendingSpace);
            if (textItem)
                ImGui::AlignTextToFramePadding();
        }
        frame->PendingSpace = 0.0f;
        ++frame->Items;
    }

    // Size of a fill (size <= 0) item along one axis: a stretch share in a layout on that axis, else the available size.
    float LayoutFill(Context* ctx, bool horizontalAxis)
    {
        const ImVec2 avail = ImGui::GetContentRegionAvail();
        Context::LayoutFrame* frame = CurrentLayout(ctx);
        if (!frame || frame->Horizontal != horizontalAxis)
            return (std::max)(horizontalAxis ? avail.x : avail.y, 1.0f);
        const float share = (std::max)(frame->Share, 1.0f);
        frame->StretchUsed += share;
        ++frame->Stretches;
        return share;
    }

    void BeginLayout(Context* ctx, bool horizontal, float spacing, bool group)
    {
        if (ctx->LayoutDepth >= Context::MaxLayoutDepth)
        {
            ++ctx->LayoutOverflow;
            return;
        }
        if (group)
            LayoutItem(ctx);
        char key[40];
        std::snprintf(key, sizeof(key), "##xg_layout_fixed%d", ctx->LayoutCounter);
        const ImGuiID fixedId = ImGui::GetID(key);
        std::snprintf(key, sizeof(key), "##xg_layout_count%d", ctx->LayoutCounter);
        const ImGuiID countId = ImGui::GetID(key);
        ++ctx->LayoutCounter;

        ImGuiStorage* storage = ImGui::GetStateStorage();
        const float fixed = storage->GetFloat(fixedId, -1.0f);
        const int count = storage->GetInt(countId, 0);
        const ImVec2 avail = ImGui::GetContentRegionAvail();
        const float extent = horizontal ? avail.x : avail.y;

        Context::LayoutFrame& frame = ctx->Layouts[ctx->LayoutDepth++];
        frame = Context::LayoutFrame();
        frame.Window = ImGui::GetCurrentWindow();
        frame.Horizontal = horizontal;
        frame.Group = group;
        frame.Spacing = spacing >= 0.0f ? spacing : ImGui::GetStyle().ItemSpacing.x;
        frame.FixedId = fixedId;
        frame.CountId = countId;
        frame.Start = ImGui::GetCursorScreenPos();
        frame.Share = (fixed >= 0.0f && count > 0) ? (std::max)((extent - fixed) / static_cast<float>(count), 0.0f) : 0.0f;
        if (group)
            ImGui::BeginGroup();
    }

    void EndLayout(Context* ctx)
    {
        if (ctx->LayoutOverflow > 0)
        {
            --ctx->LayoutOverflow;
            return;
        }
        if (ctx->LayoutDepth <= 0)
            return;
        const Context::LayoutFrame frame = ctx->Layouts[--ctx->LayoutDepth];
        float size = 0.0f;
        if (frame.Group)
        {
            ImGui::EndGroup();
            const ImVec2 rect = ImGui::GetItemRectSize();
            size = frame.Horizontal ? rect.x : rect.y;
        }
        else
        {
            const ImVec2 max = frame.Window->DC.CursorMaxPos;
            size = frame.Horizontal ? max.x - frame.Start.x : max.y - frame.Start.y;
        }
        ImGuiStorage* storage = frame.Window->DC.StateStorage;
        storage->SetFloat(frame.FixedId, (std::max)(size - frame.StretchUsed, 0.0f));
        storage->SetInt(frame.CountId, frame.Stretches);
    }

    void SetOpen(PanelEntry* entry, bool open)
    {
        if (!entry || entry->Removed || entry->Open == open)
            return;
        entry->Open = open;
        if (open && entry->OnOpen)
            entry->OnOpen(entry->User);
        if (!open && entry->OnClose)
            entry->OnClose(entry->User);
    }

    void RunGUI(PanelGUIFn callback, void* user, PanelEntry* panel, ImGuiWindow* ownerWindow, bool row)
    {
        Context ctx;
        ctx.Panel = panel;
        ctx.PanelWindow = ownerWindow;
        ctx.ContentOrigin = ImGui::GetCursorScreenPos();

        ImGuiErrorRecoveryState state;
        ImGui::ErrorRecoveryStoreState(&state);
        ImDrawList* bodyList = ImGui::GetWindowDrawList();
        const int clipDepth = bodyList->_ClipRectStack.Size;
        BeginLayout(&ctx, row, -1.0f, false);
        callback(&ctx, user);
        ImGui::ErrorRecoveryTryToRecoverState(&state);
        ctx.LayoutOverflow = 0;
        ctx.LayoutDepth = (std::min)(ctx.LayoutDepth, 1);
        if (ImGui::GetCurrentWindow() == ctx.Layouts[0].Window)
            EndLayout(&ctx);
        while (bodyList->_ClipRectStack.Size > clipDepth)
            bodyList->PopClipRect();
        ImDrawList* foreground = ImGui::GetForegroundDrawList(ImGui::GetWindowViewport());
        while (foreground->_ClipRectStack.Size > 1)
            foreground->PopClipRect();
    }

    struct ShellBarEntry
    {
        PanelGUIFn Callback = nullptr;
        void* User = nullptr;
    };
    ShellBarEntry _shellBars[2];

    void DrawShellBar(ShellBar bar)
    {
        const ShellBarEntry& entry = _shellBars[static_cast<int>(bar)];
        if (entry.Callback)
            RunGUI(entry.Callback, entry.User, nullptr, ImGui::GetCurrentWindow(), true);
    }

    void DrawPanelBody(PanelEntry* entry)
    {
        ImGuiWindowFlags bodyFlags = ImGuiWindowFlags_None;
        if (HasFlag(entry->Flags, PanelFlags::NoScrollbar))
            bodyFlags |= ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse;
        const ImVec2 padding = HasFlag(entry->Flags, PanelFlags::NoPadding) ? ImVec2(0.0f, 0.0f) : ImVec2(8.0f, 6.0f);
        ImGuiWindow* panelWindow = ImGui::GetCurrentWindow();
        imui::detail::BeginBody("##imui_body", padding, bodyFlags);

        if (entry->OnGUI)
            RunGUI(entry->OnGUI, entry->User, entry, panelWindow, false);
        ImGui::EndChild();
    }

    void DrawFillViewportPanel(PanelEntry* entry)
    {
        const ImGuiViewport* viewport = ImGui::GetMainViewport();
        const bool cover = HasFlag(entry->Flags, PanelFlags::Cover);
        ImGui::SetNextWindowPos(cover ? viewport->Pos : viewport->WorkPos);
        ImGui::SetNextWindowSize(cover ? viewport->Size : viewport->WorkSize);
        ImGui::SetNextWindowViewport(viewport->ID);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
        ImGui::PushStyleVar(ImGuiStyleVar_WindowRounding, 0.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize, 0.0f);
        const ImGuiWindowFlags flags = ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_NoResize | ImGuiWindowFlags_NoMove
            | ImGuiWindowFlags_NoCollapse | ImGuiWindowFlags_NoDocking | ImGuiWindowFlags_NoSavedSettings
            | ImGuiWindowFlags_NoBringToFrontOnFocus | ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse;
        const bool visible = ImGui::Begin(entry->WindowName.c_str(), nullptr, flags);
        ImGui::PopStyleVar(3);
        if (cover && ImGui::IsWindowAppearing())
            ImGui::BringWindowToDisplayFront(ImGui::GetCurrentWindow());
        if (visible)
            DrawPanelBody(entry);
        ImGui::End();
    }

    // The dock node a slot's panels go to: the one the default layout made, else (a saved layout was loaded) the node a
    // panel of the same slot is docked in (Scene for Center), else the main dockspace's central node for Center.
    ImGuiID SlotDockId(DockSlot slot)
    {
        const int index = static_cast<int>(slot);
        if (slot == DockSlot::Floating)
            return 0;
        if (_dockIds[index] != 0 && ImGui::DockBuilderGetNode(_dockIds[index]))
            return _dockIds[index];
        for (PanelEntry* other : _panels)
        {
            if (other->Removed || other->Slot != slot)
                continue;
            ImGuiID dock = 0;
            if (ImGuiWindow* window = ImGui::FindWindowByName(other->WindowName.c_str()))
                dock = window->DockId;
            else if (ImGuiWindowSettings* settings = ImGui::FindWindowSettingsByID(ImHashStr(other->WindowName.c_str())))
                dock = settings->DockId;
            if (dock != 0 && ImGui::DockBuilderGetNode(dock))
                return dock;
        }
        if (slot == DockSlot::Center && imui::detail::_mainDockspace != 0)
            if (ImGuiDockNode* central = ImGui::DockBuilderGetCentralNode(imui::detail::_mainDockspace))
                return central->ID;
        return _dockIds[index];
    }

    bool _lonePanelGrip = true;

    bool PanelWindowShown(const ImGuiWindow* window)
    {
        if (!window || window->LastFrameActive < ImGui::GetFrameCount() - 1 || window->Collapsed || window->Hidden)
            return false;
        return !(window->DockIsActive && window->DockNode && window->DockNode->VisibleWindow != window);
    }

    bool PanelLive(const PanelEntry* panel)
    {
        return panel && std::find(_panels.begin(), _panels.end(), panel) != _panels.end() && !panel->Removed;
    }

    PanelEntry* FindPanelAt(const PanelEntry* self, const ImVec2& point)
    {
        PanelEntry* best = nullptr;
        int bestOrder = -1;
        for (PanelEntry* other : _panels)
        {
            if (other == self || other->Removed || !other->Open || HasFlag(other->Flags, PanelFlags::Palette) || HasFlag(other->Flags, PanelFlags::FillViewport))
                continue;
            ImGuiWindow* window = ImGui::FindWindowByName(other->WindowName.c_str());
            if (!PanelWindowShown(window))
                continue;
            if (point.x < window->Pos.x || point.y < window->Pos.y || point.x >= window->Pos.x + window->Size.x || point.y >= window->Pos.y + window->Size.y)
                continue;
            const int order = ImGui::FindWindowDisplayIndex(window->RootWindowDockTree ? window->RootWindowDockTree : window);
            if (order >= bestOrder)
            {
                best = other;
                bestOrder = order;
            }
        }
        return best;
    }

    bool IsOpenedFolded(const PanelEntry* entry);

    // Where a panel's anchored palettes go: everything below its tab bar.
    ImRect PaletteArea(const PanelEntry* panel, const ImGuiWindow* window)
    {
        ImRect rect(window->Pos.x, window->InnerRect.Min.y, window->Pos.x + window->Size.x, window->Pos.y + window->Size.y);
        if (IsOpenedFolded(panel))
            rect.Min.y += ImGui::GetFrameHeight();
        return rect;
    }

    // The panel's own window, or the window it is docked in.
    ImGuiWindow* HostOf(ImGuiWindow* window) { return window->RootWindowDockTree ? window->RootWindowDockTree : window; }

    // The window an anchored palette is drawn on, or null while it floats, is dragged or isn't shown.
    ImGuiWindow* AnchorHost(const PanelEntry* entry)
    {
        if (entry->Removed || !entry->Open || !entry->Attached || entry->AttachPick || entry->WasMoving
            || !HasFlag(entry->Flags, PanelFlags::Palette) || !PanelLive(entry->AttachTarget))
            return nullptr;
        ImGuiWindow* target = ImGui::FindWindowByName(entry->AttachTarget->WindowName.c_str());
        if (GImGui->MovingWindow && GImGui->MovingWindow->RootWindow == ImGui::FindWindowByName(entry->WindowName.c_str()))
            return nullptr;
        return PanelWindowShown(target) ? HostOf(target) : nullptr;
    }

    void ClipDrawing(ImGuiWindow* window, const ImRect& rect)
    {
        for (ImDrawCmd& command : window->DrawList->CmdBuffer)
        {
            ImRect clip(command.ClipRect);
            clip.ClipWithFull(rect);
            command.ClipRect = clip.ToVec4();
        }
        for (ImGuiWindow* child : window->DC.ChildWindows)
            ClipDrawing(child, rect);
    }

    // Anchored palettes are part of their panel: right above the window it is in, below everything that covers it, and cut
    // off at its edges. A click on one brings a floating panel to the front with it.
    void DrawPalettesInPanels()
    {
        ImGuiContext& g = *GImGui;
        for (PanelEntry* entry : _panels)
        {
            ImGuiWindow* self = ImGui::FindWindowByName(entry->WindowName.c_str());
            ImGuiWindow* host = self ? AnchorHost(entry) : nullptr;
            const bool focused = host && g.NavWindow && g.NavWindow->RootWindow == self;
            const bool clicked = focused && !entry->PaletteFocused;
            entry->PaletteFocused = focused;
            if (!host || host == self || self->LastFrameActive != ImGui::GetFrameCount())
                continue;
            if (clicked && !(host->Flags & ImGuiWindowFlags_NoBringToFrontOnFocus))
                ImGui::BringWindowToDisplayFront(host);
            const auto onHost = [&](const ImGuiWindow* window) {
                if (window->RootWindowDockTree == host || window->RootWindow == self)
                    return true;
                return std::any_of(_panels.begin(), _panels.end(), [&](const PanelEntry* other) {
                    return AnchorHost(other) == host && ImGui::FindWindowByName(other->WindowName.c_str()) == window->RootWindow;
                });
            };
            const int bottom = ImGui::FindWindowDisplayIndex(host);
            int above = bottom + 1;
            while (above < g.Windows.Size && onHost(g.Windows[above]))
                ++above;
            const int order = ImGui::FindWindowDisplayIndex(self);
            if (above == g.Windows.Size && order < bottom)
                ImGui::BringWindowToDisplayFront(self);
            else if (above < g.Windows.Size && (order < bottom || order > above))
                ImGui::BringWindowToDisplayBehind(self, g.Windows[above]);
            const ImRect rect = PaletteArea(entry->AttachTarget, ImGui::FindWindowByName(entry->AttachTarget->WindowName.c_str()));
            ClipDrawing(self, rect);
            self->OuterRectClipped.ClipWithFull(rect);
        }
    }

    bool CornerRight(PanelCorner corner) { return corner == PanelCorner::TopRight || corner == PanelCorner::BottomRight; }
    bool CornerBottom(PanelCorner corner) { return corner == PanelCorner::BottomLeft || corner == PanelCorner::BottomRight; }

    ImVec2 CornerPoint(const ImGuiWindow* window, PanelCorner corner)
    {
        return ImVec2(window->Pos.x + (CornerRight(corner) ? window->Size.x : 0.0f), window->Pos.y + (CornerBottom(corner) ? window->Size.y : 0.0f));
    }

    void MeasureAttach(PanelEntry* entry, const ImGuiWindow* self, const ImGuiWindow* target)
    {
        const bool right = self->Pos.x + self->Size.x * 0.5f > target->Pos.x + target->Size.x * 0.5f;
        const bool bottom = self->Pos.y + self->Size.y * 0.5f > target->Pos.y + target->Size.y * 0.5f;
        entry->AttachCorner = bottom ? (right ? PanelCorner::BottomRight : PanelCorner::BottomLeft) : (right ? PanelCorner::TopRight : PanelCorner::TopLeft);
        const ImVec2 own = CornerPoint(self, entry->AttachCorner);
        const ImVec2 anchor = CornerPoint(target, entry->AttachCorner);
        entry->AttachOffset = Vec2(own.x - anchor.x, own.y - anchor.y);
    }

    float ClampInside(float value, float lo, float hi) { return hi < lo ? lo : (std::clamp)(value, lo, hi); }

    // Resolves an attached palette for this frame: picks or re-picks its target, returns false while the target isn't
    // shown (the palette is hidden then) and sets position to where it goes (unless it is being dragged).
    bool UpdateAttach(PanelEntry* entry, std::optional<ImVec2>& position)
    {
        ImGuiWindow* self = ImGui::FindWindowByName(entry->WindowName.c_str());
        const ImGuiWindow* moving = GImGui->MovingWindow;
        const bool dragging = self && moving && moving->RootWindow == self;
        const bool dropped = entry->WasMoving && !dragging;
        entry->WasMoving = dragging;
        if (self && (entry->AttachPick || dropped))
        {
            const ImVec2 centre(self->Pos.x + self->Size.x * 0.5f, self->Pos.y + self->Size.y * 0.5f);
            if (PanelEntry* picked = FindPanelAt(entry, centre))
                entry->AttachTarget = picked;
            else if (entry->AttachPick)
                entry->Attached = false;
            entry->AttachPick = false;
            if (entry->Attached && PanelLive(entry->AttachTarget))
                if (const ImGuiWindow* window = ImGui::FindWindowByName(entry->AttachTarget->WindowName.c_str()))
                    MeasureAttach(entry, self, window);
        }
        if (!entry->Attached || entry->AttachPick)
            return true;
        if (!PanelLive(entry->AttachTarget))
        {
            entry->Attached = false;
            entry->AttachTarget = nullptr;
            return true;
        }
        const ImGuiWindow* target = ImGui::FindWindowByName(entry->AttachTarget->WindowName.c_str());
        if (!entry->AttachTarget->Open || !PanelWindowShown(target))
            return false;
        if (self && !dragging)
        {
            const ImVec2 anchor = CornerPoint(target, entry->AttachCorner);
            ImVec2 pos(anchor.x + entry->AttachOffset.x - (CornerRight(entry->AttachCorner) ? self->Size.x : 0.0f),
                anchor.y + entry->AttachOffset.y - (CornerBottom(entry->AttachCorner) ? self->Size.y : 0.0f));
            const ImRect area = PaletteArea(entry->AttachTarget, target);
            pos.x = ClampInside(pos.x, area.Min.x, area.Max.x - self->Size.x);
            pos.y = ClampInside(pos.y, area.Min.y, area.Max.y - self->Size.y);
            position = pos;
        }
        return true;
    }

    ImU32 ScaleAlpha(ImU32 c, float f)
    {
        const float a = static_cast<float>((c >> IM_COL32_A_SHIFT) & 0xFF) * f;
        return (c & ~IM_COL32_A_MASK) | (static_cast<ImU32>(a + 0.5f) << IM_COL32_A_SHIFT);
    }

    bool IsLoneDocked(const ImGuiWindow* window)
    {
        const ImGuiDockNode* node = window ? window->DockNode : nullptr;
        if (!_lonePanelGrip)
            return false;
        return node && node->IsLeafNode() && node->Windows.Size == 1 && ImGui::DockNodeGetRootNode(const_cast<ImGuiDockNode*>(node))->IsDockSpace();
    }

    // The dock node of a docked panel that fills its window (the main dock area or a floating window), at most one per
    // dock tree. The other nodes of the tree are taken out while ImGui lays it out and put back right after, so the
    // tree, its sizes and the saved layout never change. Runtime only.
    struct FullscreenState
    {
        ImGuiID Node = 0;
        ImVec2 RestoreSize;
    };

    struct HiddenNode
    {
        ImGuiDockNode* Node = nullptr;
        ImVector<ImGuiWindow*> Windows;
        bool Central = false;
    };

    struct HiddenTree
    {
        ImGuiDockNode* Root = nullptr;
        ImGuiDockNode* CentralNode = nullptr;
        std::vector<HiddenNode> Nodes;
    };

    std::vector<FullscreenState> _fullscreen;
    std::vector<HiddenTree> _hiddenTrees;

    ImGuiDockNode* FullscreenIn(ImGuiDockNode* root)
    {
        for (const FullscreenState& state : _fullscreen)
            if (ImGuiDockNode* node = ImGui::DockBuilderGetNode(state.Node); node && ImGui::DockNodeGetRootNode(node) == root)
                return node;
        return nullptr;
    }

    bool IsFullscreen(const ImGuiDockNode* node)
    {
        return node && std::any_of(_fullscreen.begin(), _fullscreen.end(), [node](const FullscreenState& s) { return s.Node == node->ID; });
    }

    int CountVisibleLeaves(const ImGuiDockNode* node)
    {
        if (!node || !node->IsVisible)
            return 0;
        return node->IsLeafNode() ? 1 : CountVisibleLeaves(node->ChildNodes[0]) + CountVisibleLeaves(node->ChildNodes[1]);
    }

    // Only a panel that shares its window with other dock nodes has something to fill.
    bool CanFullscreen(ImGuiDockNode* node)
    {
        return node && node->IsLeafNode() && !node->IsRootNode()
            && (IsFullscreen(node) || CountVisibleLeaves(ImGui::DockNodeGetRootNode(node)) > 1);
    }

    void DropFullscreen(ImGuiDockNode* root)
    {
        if (const ImGuiDockNode* node = FullscreenIn(root))
            std::erase_if(_fullscreen, [node](const FullscreenState& s) { return s.Node == node->ID; });
    }

    void ToggleFullscreen(ImGuiWindow* window)
    {
        ImGuiDockNode* node = window ? window->DockNode : nullptr;
        if (!CanFullscreen(node))
            return;
        const bool on = !IsFullscreen(node);
        DropFullscreen(ImGui::DockNodeGetRootNode(node));
        if (on)
            _fullscreen.push_back({ node->ID, node->Size });
        ImGui::ClearActiveID();
        ImGui::FocusWindow(window);
    }

    // False once every panel of the node closes in the layout update that comes next. ImGui deletes the node then.
    bool KeepsWindow(const ImGuiDockNode* node, bool beforeNewFrame)
    {
        if (node->WantCloseAll)
            return false;
        return std::any_of(node->Windows.begin(), node->Windows.end(), [&](const ImGuiWindow* window) {
            return (beforeNewFrame ? window->Active : window->WasActive) && !window->DockTabWantClose && node->WantCloseTabId != window->TabId;
        });
    }

    void HideLeaves(ImGuiDockNode* node, const ImGuiDockNode* keep, HiddenTree& tree)
    {
        if (!node || node == keep)
            return;
        if (!node->IsLeafNode())
        {
            HideLeaves(node->ChildNodes[0], keep, tree);
            HideLeaves(node->ChildNodes[1], keep, tree);
            return;
        }
        HiddenNode& hidden = tree.Nodes.emplace_back();
        hidden.Node = node;
        hidden.Windows.swap(node->Windows);
        hidden.Central = node->IsCentralNode();
        if (hidden.Central)
            node->SetLocalFlags(node->LocalFlags & ~ImGuiDockNodeFlags_CentralNode);
    }

    // Leaves fullscreen when a panel hidden by it gets the focus (opened, or asked for by a command).
    void ShowFocusedPanel()
    {
        const ImGuiWindow* focused = GImGui->NavWindow ? GImGui->NavWindow->RootWindow : nullptr;
        if (!focused || !focused->DockNode || IsFullscreen(focused->DockNode))
            return;
        DropFullscreen(ImGui::DockNodeGetRootNode(focused->DockNode));
    }

    // Auto hide: a docked group folded to a strip of tabs at the edge of the main window. Its panels leave their dock node
    // but keep its id, as closed panels do, so the node keeps its place and size in the tree and in the saved layout. The
    // opened panel is drawn over the dock area. The folded nodes are saved in the layout text ([AutoHide]).
    enum class StripSide { Left, Right, Bottom, Top, Count };

    struct FoldedGroup
    {
        ImGuiID Node = 0;
        ImGuiID Parent = 0;
        float Extent = 0.0f;
        StripSide Side = StripSide::Left;
        PanelEntry* Last = nullptr;
    };

    struct PanelStrip
    {
        ImRect Rect;
        std::vector<PanelEntry*> Items;
        PanelEntry* Hover = nullptr;
        PanelEntry* Main = nullptr;
        bool Hovered = false;
        bool Few = false;
        int Level = 0;
        float HoverTime = 0.0f;
        float LeaveTime = 0.0f;
        float Progress = 1.0f;
        float PadFrom = 0.0f;
        float PadTo = 0.0f;
        float Pad = 0.0f;
        float Scroll = 0.0f;
        // Where the first tab starts, so the tab under the mouse stays put while others open and close around it.
        float Anchor = 0.0f;
        // The panel tab just clicked.
        PanelEntry* Pressed = nullptr;
        // Its chevron was just switched off: hovering doesn't open its vertical tabs until the mouse was elsewhere.
        PanelEntry* Muted = nullptr;
        ImVec2 SettledMouse = ImVec2(-FLT_MAX, -FLT_MAX);
    };

    constexpr float StripWidth = 28.0f;
    constexpr float StripRowHeight = 24.0f;
    constexpr float StripIconSize = 13.0f;
    constexpr float StripTabGap = 3.0f;
    constexpr float StripGroupGap = 7.0f;
    constexpr float StripChevron = 9.0f;
    constexpr float StripHoverDelay = 0.09f;
    constexpr float StripLeaveDelay = 0.35f;
    constexpr float StripSlideTime = 0.14f;
    constexpr float OpenSlideTime = 0.12f;
    constexpr float OpenSlideDistance = 24.0f;
    constexpr int StripProbeInterval = 30;
    constexpr int StripProbeFrames = 600;
    const char* const _stripNames[] = { "##panelstrip_left", "##panelstrip_right", "##panelstrip_bottom", "##panelstrip_top" };

    std::vector<FoldedGroup> _folded;
    // The window ids of the panels whose vertical tabs always show in the strip (the chevron).
    std::vector<ImGuiID> _shownTabs;
    std::vector<ImGuiID> _foldRequests;
    std::vector<ImGuiID> _keepRequests;
    PanelStrip _strips[static_cast<int>(StripSide::Count)];
    // Between the strips: where an opened panel goes.
    ImRect _stripArea;
    bool _stripsShown = false;
    bool _animations = true;
    // The main window's dock area with the strips' room.
    ImRect _dockArea;
    PanelEntry* _opened = nullptr;
    bool _openedFullscreen = false;
    bool _openedFocus = false;
    float _openedTime = 0.0f;

    // Items dragged between panels (XG_ImUISetItemDrag): resting on a tab opens it, and an opened auto-hide panel folds once
    // the mouse leaves it.
    constexpr float DragOpenDelay = 0.4f;
    constexpr float DragFoldDelay = 0.15f;
    bool _itemDrag = false;
    ImGuiID _dragTab = 0;
    int _dragTabFrame = -10;
    float _dragTabTime = 0.0f;
    float _dragOutsideTime = 0.0f;

    // Called every frame for the tab under a dragged item. Says Opens once, after the mouse rested on it.
    imui::DragHover RestDrag(ImGuiID id)
    {
        const int frame = ImGui::GetFrameCount();
        const bool resting = _dragTab == id && _dragTabFrame >= frame - 1;
        const float before = resting ? _dragTabTime : 0.0f;
        _dragTabTime = resting ? before + ImGui::GetIO().DeltaTime : 0.0f;
        _dragTab = id;
        _dragTabFrame = frame;
        return before < DragOpenDelay && _dragTabTime >= DragOpenDelay ? imui::DragHover::Opens : imui::DragHover::Resting;
    }

    // The same for a tab in the current window.
    imui::DragHover DragOverTab(ImGuiID id, const ImRect& rect)
    {
        if (!_itemDrag || !ImGui::IsMouseHoveringRect(rect.Min, rect.Max) || !ImGui::IsWindowHovered(ImGuiHoveredFlags_AllowWhenBlockedByActiveItem))
            return imui::DragHover::None;
        return RestDrag(id);
    }

    bool IsOpenedFolded(const PanelEntry* entry) { return entry && entry == _opened; }
    bool IsVerticalStrip(StripSide side) { return side == StripSide::Left || side == StripSide::Right; }
    PanelStrip& StripOf(StripSide side) { return _strips[static_cast<int>(side)]; }

    bool TabsShown(const PanelEntry* entry)
    {
        return std::find(_shownTabs.begin(), _shownTabs.end(), ImHashStr(entry->WindowName.c_str())) != _shownTabs.end();
    }

    void ToggleTabsShown(const PanelEntry* entry)
    {
        const ImGuiID id = ImHashStr(entry->WindowName.c_str());
        if (std::erase(_shownTabs, id) == 0)
            _shownTabs.push_back(id);
        ImGui::MarkIniSettingsDirty();
    }

    std::string PanelLabel(const PanelEntry* entry) { return entry->Title.substr(0, entry->Title.find("###")); }

    FoldedGroup* FindFolded(ImGuiID node)
    {
        if (node == 0)
            return nullptr;
        for (FoldedGroup& group : _folded)
            if (group.Node == node)
                return &group;
        return nullptr;
    }

    ImGuiID PanelDockId(const PanelEntry* entry)
    {
        if (HasFlag(entry->Flags, PanelFlags::Palette) || HasFlag(entry->Flags, PanelFlags::FillViewport))
            return 0;
        if (const ImGuiWindow* window = ImGui::FindWindowByName(entry->WindowName.c_str()))
            return window->DockId;
        if (const ImGuiWindowSettings* settings = ImGui::FindWindowSettingsByID(ImHashStr(entry->WindowName.c_str())))
            return settings->DockId;
        return SlotDockId(entry->Slot);
    }

    int PanelDockOrder(const PanelEntry* entry)
    {
        if (const ImGuiWindow* window = ImGui::FindWindowByName(entry->WindowName.c_str()))
            return window->DockOrder;
        if (const ImGuiWindowSettings* settings = ImGui::FindWindowSettingsByID(ImHashStr(entry->WindowName.c_str())))
            return settings->DockOrder;
        return INT_MAX;
    }

    FoldedGroup* FoldedGroupOf(const PanelEntry* entry)
    {
        return _folded.empty() || !entry ? nullptr : FindFolded(PanelDockId(entry));
    }

    bool ContainsCentral(const ImGuiDockNode* node)
    {
        return node && (node->IsCentralNode() || ContainsCentral(node->ChildNodes[0]) || ContainsCentral(node->ChildNodes[1]));
    }

    // The edge of the main dock area a node folds to: the side it is on, seen from the centre. None for the centre itself
    // and in floating windows.
    std::optional<StripSide> FoldSide(ImGuiDockNode* node)
    {
        if (!node || !node->IsLeafNode() || node->IsCentralNode() || !imui::detail::HostEditorShell())
            return std::nullopt;
        const ImGuiDockNode* root = ImGui::DockNodeGetRootNode(node);
        if (root->ID != imui::detail::_mainDockspace)
            return std::nullopt;
        for (const ImGuiDockNode* child = node; child->ParentNode; child = child->ParentNode)
        {
            const ImGuiDockNode* parent = child->ParentNode;
            const bool first = parent->ChildNodes[0] == child;
            if (!ContainsCentral(parent->ChildNodes[first ? 1 : 0]))
                continue;
            if (parent->SplitAxis == ImGuiAxis_X)
                return first ? StripSide::Left : StripSide::Right;
            return first ? StripSide::Top : StripSide::Bottom;
        }
        return std::nullopt;
    }

    void RequestFold(const ImGuiDockNode* node)
    {
        if (node)
            _foldRequests.push_back(node->ID);
    }

    void CloseFolded()
    {
        _opened = nullptr;
        _openedFullscreen = false;
        _openedFocus = false;
    }

    // now: the panel's window is being drawn (hidden), so it takes the focus before its content opens a popup.
    void OpenFolded(PanelEntry* entry, bool now)
    {
        if (_opened == entry)
            return;
        _openedFullscreen = _openedFullscreen && _opened && FoldedGroupOf(_opened) == FoldedGroupOf(entry);
        _opened = entry;
        _openedFocus = !now;
        _openedTime = 0.0f;
        if (FoldedGroup* group = FoldedGroupOf(entry))
            group->Last = entry;
        if (now)
            if (ImGuiWindow* window = ImGui::FindWindowByName(entry->WindowName.c_str()))
                ImGui::FocusWindow(window);
    }

    void KeepOpen(const FoldedGroup& group)
    {
        _keepRequests.push_back(group.Node);
    }

    ImRect OpenedRect(const FoldedGroup& group)
    {
        ImRect rect = _stripArea;
        if (_opened && _openedFullscreen && FoldedGroupOf(_opened) == &group)
            return rect;
        const float room = (IsVerticalStrip(group.Side) ? rect.GetWidth() : rect.GetHeight()) - 40.0f;
        const float extent = ImTrunc((std::max)((std::min)((std::max)(group.Extent, 100.0f), room), 1.0f));
        switch (group.Side)
        {
        case StripSide::Left: rect.Max.x = rect.Min.x + extent; break;
        case StripSide::Right: rect.Min.x = rect.Max.x - extent; break;
        case StripSide::Bottom: rect.Min.y = rect.Max.y - extent; break;
        default: rect.Max.y = rect.Min.y + extent; break;
        }
        return rect;
    }

    PanelEntry* EntryOfWindow(const ImGuiWindow* window)
    {
        for (PanelEntry* entry : _panels)
            if (!entry->Removed && ImGui::FindWindowByName(entry->WindowName.c_str()) == window)
                return entry;
        return nullptr;
    }

    void UndockFolded(FoldedGroup& group, ImGuiDockNode* node)
    {
        if (node->Windows.Size == 0)
            return;
        if (PanelEntry* shown = node->VisibleWindow ? EntryOfWindow(node->VisibleWindow) : nullptr)
            group.Last = shown;
        const ImVector<ImGuiWindow*> windows = node->Windows;
        for (ImGuiWindow* window : windows)
        {
            window->DockOrder = static_cast<short>(node->TabBar ? ImGui::TabBarGetTabOrder(node->TabBar, ImGui::TabBarFindTabByID(node->TabBar, window->TabId)) : 0);
            ImGui::DockContextProcessUndockWindow(GImGui, window, false);
        }
    }

    void ApplyFoldRequests()
    {
        for (const ImGuiID id : _foldRequests)
        {
            ImGuiDockNode* node = ImGui::DockBuilderGetNode(id);
            const std::optional<StripSide> side = FoldSide(node);
            if (!side || FindFolded(id))
                continue;
            if (IsFullscreen(node))
                DropFullscreen(ImGui::DockNodeGetRootNode(node));
            FoldedGroup group;
            group.Node = id;
            group.Side = *side;
            group.Extent = IsVerticalStrip(*side) ? node->Size.x : node->Size.y;
            _folded.push_back(group);
            for (PanelEntry* entry : _panels)
                if (PanelDockId(entry) == id)
                    entry->Strip = {};
            ImGui::MarkIniSettingsDirty();
        }
        _foldRequests.clear();
        for (const ImGuiID id : _keepRequests)
        {
            FoldedGroup* group = FindFolded(id);
            if (!group)
                continue;
            PanelEntry* selected = _opened && FoldedGroupOf(_opened) == group ? _opened : group->Last;
            if (PanelLive(selected))
            {
                selected->FocusRequest = true;
                selected->SelectTabFrames = 3;
            }
            if (_opened && FoldedGroupOf(_opened) == group)
                CloseFolded();
            _folded.erase(_folded.begin() + (group - _folded.data()));
            ImGui::MarkIniSettingsDirty();
        }
        _keepRequests.clear();
    }

    void RefreshFolded()
    {
        std::erase_if(_folded, [](FoldedGroup& group) {
            ImGuiDockNode* node = ImGui::DockBuilderGetNode(group.Node);
            if (!node && group.Parent != 0)
            {
                node = ImGui::DockBuilderGetNode(group.Parent);
                if (node)
                    group.Node = node->ID;
            }
            const std::optional<StripSide> side = FoldSide(node);
            if (!side)
                return true;
            group.Side = *side;
            group.Parent = node->ParentNode ? node->ParentNode->ID : 0;
            if (!PanelLive(group.Last))
                group.Last = nullptr;
            UndockFolded(group, node);
            return false;
        });
        if (_opened && (!PanelLive(_opened) || !_opened->Open || !FoldedGroupOf(_opened)))
            CloseFolded();
    }

    void* ReadFoldedOpen(ImGuiContext*, ImGuiSettingsHandler*, const char*) { return &_folded; }

    void ReadFoldedLine(ImGuiContext*, ImGuiSettingsHandler*, void*, const char* line)
    {
        if (std::strncmp(line, "Tabs=0x", 7) == 0)
        {
            _shownTabs.push_back(static_cast<ImGuiID>(std::strtoul(line + 7, nullptr, 16)));
            return;
        }
        FoldedGroup group;
        const char* extent = std::strstr(line, "Extent=");
        if (std::strncmp(line, "Node=0x", 7) != 0 || !extent)
            return;
        group.Node = static_cast<ImGuiID>(std::strtoul(line + 7, nullptr, 16));
        group.Extent = std::strtof(extent + 7, nullptr);
        if (group.Node != 0)
            _folded.push_back(group);
    }

    void ClearFolded(ImGuiContext*, ImGuiSettingsHandler*)
    {
        _folded.clear();
        _shownTabs.clear();
        _foldRequests.clear();
        _keepRequests.clear();
        for (PanelStrip& strip : _strips)
            strip = {};
        for (PanelEntry* entry : _panels)
            entry->Strip = {};
        CloseFolded();
    }

    void WriteFolded(ImGuiContext*, ImGuiSettingsHandler* handler, ImGuiTextBuffer* buffer)
    {
        if (_folded.empty() && _shownTabs.empty())
            return;
        buffer->appendf("[%s][Panels]\n", handler->TypeName);
        for (const FoldedGroup& group : _folded)
            buffer->appendf("Node=0x%08X,Extent=%.0f\n", group.Node, group.Extent);
        for (const ImGuiID id : _shownTabs)
            buffer->appendf("Tabs=0x%08X\n", id);
        buffer->append("\n");
    }

    void DrawRotatedText(ImDrawList* dl, const ImVec2& topLeft, ImU32 color, const char* text, int turns)
    {
        if (turns == 0)
        {
            dl->AddText(topLeft, color, text);
            return;
        }

        const ImVec2 size = ImGui::CalcTextSize(text);
        ImVec2 pivot = topLeft;
        if (turns == 1)
            pivot.x += size.y;
        else if (turns == 2)
            pivot = ImVec2(pivot.x + size.x, pivot.y + size.y);
        else
            pivot.y += size.x;

        pivot = ImVec2(IM_ROUND(pivot.x), IM_ROUND(pivot.y));

        const int first = dl->VtxBuffer.Size;
        const ImVec4 unclipped(-FLT_MAX, -FLT_MAX, FLT_MAX, FLT_MAX);
        ImGui::GetFont()->RenderText(dl, ImGui::GetFontSize(), pivot, color, unclipped, text, nullptr, 0.0f, ImDrawTextFlags_None);
        ImDrawVert* vertices = dl->VtxBuffer.Data;
        const int end = dl->VtxBuffer.Size;
        for (int i = first; i < end; ++i)
        {
            ImVec2& p = vertices[i].pos;
            const float dx = p.x - pivot.x;
            const float dy = p.y - pivot.y;
            if (turns == 1)
                p = ImVec2(pivot.x - dy, pivot.y + dx);
            else if (turns == 2)
                p = ImVec2(pivot.x - dx, pivot.y - dy);
            else
                p = ImVec2(pivot.x + dy, pivot.y - dx);
        }
        for (int quad = first; quad + 3 < end; quad += 4)
        {
            ImVec2 min = vertices[quad].pos;
            for (int k = 1; k < 4; ++k)
                min = ImMin(min, vertices[quad + k].pos);
            const ImVec2 snap(IM_ROUND(min.x) - min.x, IM_ROUND(min.y) - min.y);
            for (int k = 0; k < 4; ++k)
            {
                vertices[quad + k].pos.x += snap.x;
                vertices[quad + k].pos.y += snap.y;
            }
        }
    }

    void DrawPanelIcon(ImDrawList* dl, const PanelEntry* entry, const ImVec2& center, ImU32 color)
    {
        const imui::Icon icon = entry->PanelIcon > imui::Icon::None && entry->PanelIcon < imui::Icon::Count ? entry->PanelIcon : imui::Icon::Cards;
        imui::detail::DrawIcon(dl, static_cast<imui::detail::Icon>(icon), ImVec2(ImFloor(center.x), ImFloor(center.y)), StripIconSize, color);
    }

    bool HasStripTabs(const PanelEntry* entry) { return entry->Strip.Icons > 0.0f; }

    float StripTabsHeight(const PanelEntry* entry, int level)
    {
        if (!HasStripTabs(entry))
            return 0.0f;
        return level == 0 ? entry->Strip.Labelled : level == 1 ? entry->Strip.Icons : entry->Strip.Compact;
    }

    // Decides which panels show their vertical tabs, which tabs show their name and where everything goes, then slides
    // there. expand opens the vertical tabs of one more panel and keeps its tab at the height top. Crowded strips give up,
    // in this order: the names of vertical tabs, the names of the other panels, all names, the gaps between vertical tabs.
    void ArrangeStrip(PanelStrip& strip, float length, PanelEntry* expand, float top)
    {
        const int count = static_cast<int>(strip.Items.size());
        const auto gap = [&](int i) { return i > 0 && PanelDockId(strip.Items[i]) != PanelDockId(strip.Items[i - 1]) ? StripGroupGap : 0.0f; };
        const auto iconOnly = [&](int i, int level) {
            return gap(i) + StripTabGap + 26.0f + (HasStripTabs(strip.Items[i]) && (level < 2 || TabsShown(strip.Items[i])) ? StripChevron : 0.0f);
        };
        const auto named = [&](int i) {
            return gap(i) + StripTabGap + 7.0f + StripIconSize + 6.0f + ImGui::CalcTextSize(PanelLabel(strip.Items[i]).c_str()).x + 8.0f
                + (HasStripTabs(strip.Items[i]) ? StripChevron : 0.0f);
        };
        std::vector<float> full(count), icon(count);
        for (int i = 0; i < count; ++i)
        {
            full[i] = ImTrunc(named(i));
            icon[i] = iconOnly(i, 0);
        }
        const auto total = [&](const std::vector<float>& sizes) {
            float sum = 0.0f;
            for (float size : sizes)
                sum += size;
            return sum;
        };
        const auto shownBeside = [&](int i, int level) {
            float sum = 0.0f;
            for (int k = 0; k < count; ++k)
                if (k != i && TabsShown(strip.Items[k]))
                    sum += StripTabsHeight(strip.Items[k], level);
            return sum;
        };
        const auto fits = [&](int level) {
            const float rest = total(icon);
            if (total(full) + shownBeside(-1, level) > length)
                return false;
            for (int i = 0; i < count; ++i)
                if (rest - icon[i] + full[i] + StripTabsHeight(strip.Items[i], level) + shownBeside(i, level) > length)
                    return false;
            return true;
        };
        int level = 0;
        for (int i = 0; i < count; ++i)
            if (total(full) + StripTabsHeight(strip.Items[i], 0) + shownBeside(i, 0) > length)
                level = 1;
        const bool names = fits(level);
        if (!names)
        {
            level = 1;
            full = icon;
            if (!fits(1))
            {
                level = 2;
                for (int i = 0; i < count; ++i)
                    full[i] = icon[i] = iconOnly(i, 2);
            }
        }
        strip.Level = level;

        if (expand)
            expand->Strip.Expanded = true;
        const auto isOpen = [&](const PanelEntry* entry) { return HasStripTabs(entry) && (entry->Strip.Expanded || entry == _opened || TabsShown(entry)); };
        std::vector<char> open(count);
        for (int i = 0; i < count; ++i)
            open[i] = isOpen(strip.Items[i]);
        if (strip.Main && !isOpen(strip.Main))
            strip.Main = nullptr;
        bool few = strip.Few;
        PanelEntry* main = expand ? expand : strip.Main;
        const auto size = [&](int i) { return few && strip.Items[i] != main ? icon[i] : full[i]; };
        const auto need = [&] {
            float sum = 0.0f;
            for (int i = 0; i < count; ++i)
                sum += size(i) + (open[i] ? StripTabsHeight(strip.Items[i], level) : 0.0f);
            return sum;
        };
        if (need() > length)
        {
            if (!main)
                main = _opened;
            for (int i = 0; i < count; ++i)
                if (strip.Items[i] != main)
                {
                    open[i] = open[i] && TabsShown(strip.Items[i]);
                    strip.Items[i]->Strip.Expanded = false;
                }
            few = few || need() > length;
            for (int i = count - 1; i >= 0 && need() > length; --i)
                if (strip.Items[i] != main)
                    open[i] = false;
        }
        if (expand)
        {
            strip.Main = expand;
            strip.Few = few;
        }

        if (expand)
        {
            float at = 0.0f;
            for (int i = 0; i < count && strip.Items[i] != expand; ++i)
                at += size(i) + (open[i] ? StripTabsHeight(strip.Items[i], level) : 0.0f);
            strip.Anchor = (std::max)(top - at, 0.0f);
        }
        const float pad = ImTrunc((std::clamp)(strip.Anchor, 0.0f, (std::max)(length - need(), 0.0f)));

        bool changed = pad != strip.PadTo;
        for (int i = 0; i < count; ++i)
        {
            const StripTabs& tabs = strip.Items[i]->Strip;
            changed = changed || tabs.SizeTo != size(i) || tabs.BodyTo != (open[i] ? StripTabsHeight(strip.Items[i], level) : 0.0f);
        }
        if (changed)
        {
            const bool first = std::all_of(strip.Items.begin(), strip.Items.end(), [](const PanelEntry* entry) { return entry->Strip.SizeTo == 0.0f; });
            strip.Progress = first ? 1.0f : 0.0f;
            strip.PadFrom = strip.Pad;
            strip.PadTo = pad;
            for (int i = 0; i < count; ++i)
            {
                StripTabs& tabs = strip.Items[i]->Strip;
                tabs.SizeFrom = tabs.SizeTo == 0.0f ? size(i) : tabs.Size;
                tabs.BodyFrom = tabs.Body;
                tabs.SizeTo = size(i);
                tabs.BodyTo = open[i] ? StripTabsHeight(strip.Items[i], level) : 0.0f;
                tabs.Named = names && !(few && strip.Items[i] != main);
                tabs.Gap = gap(i);
            }
        }
        strip.Progress = _animations ? (std::min)(strip.Progress + ImGui::GetIO().DeltaTime / StripSlideTime, 1.0f) : 1.0f;
        const float left = 1.0f - strip.Progress;
        const float t = 1.0f - left * left * left;
        strip.Pad = ImLerp(strip.PadFrom, strip.PadTo, t);
        for (PanelEntry* entry : strip.Items)
        {
            StripTabs& tabs = entry->Strip;
            tabs.Size = ImLerp(tabs.SizeFrom, tabs.SizeTo, t);
            tabs.Body = ImLerp(tabs.BodyFrom, tabs.BodyTo, t);
        }
        const float over = (std::max)(need() - length, 0.0f);
        if (strip.Hovered && over > 0.0f)
            strip.Scroll -= ImGui::GetIO().MouseWheel * 40.0f;
        strip.Scroll = (std::clamp)(strip.Scroll, 0.0f, over);
    }

    void StripTabClicked(PanelEntry* entry)
    {
        if (_opened == entry)
            CloseFolded();
        else
            OpenFolded(entry, false);
    }

    bool StripTabButton(PanelEntry* entry, const ImRect& rect, bool named, bool& hovered)
    {
        ImGui::PushID(entry);
        const ImGuiID id = ImGui::GetID("##tab");
        bool held = false, pressed = false;
        hovered = false;
        if (ImGui::ItemAdd(rect, id, nullptr, ImGuiItemFlags_NoNav))
            pressed = ImGui::ButtonBehavior(rect, id, &hovered, &held, ImGuiButtonFlags_PressedOnClick);
        ImGui::PopID();
        if (hovered && !named && entry != _opened && !_itemDrag)
            ImGui::SetTooltip("%s", PanelLabel(entry).c_str());
        if (entry != _opened)
        {
            const imui::DragHover drag = DragOverTab(id, rect);
            hovered = hovered || drag != imui::DragHover::None;
            pressed = pressed || drag == imui::DragHover::Opens;
        }
        return pressed;
    }

    // At the end of a panel tab: its vertical tabs always show, or only while the mouse is over the strip.
    bool ChevronButton(PanelEntry* entry, const ImRect& rect, bool shown, bool& hovered)
    {
        ImGui::PushID(entry);
        const ImGuiID id = ImGui::GetID("##chevron");
        bool held = false, pressed = false;
        if (ImGui::ItemAdd(rect, id, nullptr, ImGuiItemFlags_NoNav))
            pressed = ImGui::ButtonBehavior(rect, id, &hovered, &held, ImGuiButtonFlags_PressedOnClick);
        ImGui::PopID();
        if (hovered && GImGui->HoveredIdTimer > 0.3f)
            ImGui::SetTooltip(shown ? "Auto-hide these tabs" : "Always show these tabs");
        return pressed;
    }

    void DrawVerticalStrip(PanelStrip& strip, StripSide side)
    {
        ImDrawList* dl = ImGui::GetWindowDrawList();
        const bool left = side == StripSide::Left;
        const float lineHeight = ImGui::GetTextLineHeight();
        PanelEntry* hover = nullptr;
        float y = strip.Rect.Min.y + 2.0f + strip.Pad - strip.Scroll;
        for (PanelEntry* entry : strip.Items)
        {
            StripTabs& tabs = entry->Strip;
            const float start = y;
            if (tabs.Gap > 0.0f)
            {
                const float line = ImFloor(y + tabs.Gap * 0.5f - 1.0f) + 0.5f;
                dl->AddLine(ImVec2(strip.Rect.Min.x + 5.0f, line), ImVec2(strip.Rect.Max.x - 5.0f, line), imui::detail::ButtonHover);
            }
            const ImRect tab(ImVec2(strip.Rect.Min.x + 1.0f, ImFloor(y + tabs.Gap)), ImVec2(strip.Rect.Max.x - 1.0f, ImFloor(y + tabs.Size - StripTabGap)));
            const bool opened = entry == _opened;
            const bool own = HasStripTabs(entry);
            const bool shown = own && TabsShown(entry);
            const bool chevron = own && (strip.Level < 2 || shown);
            bool chevronHovered = false;
            if (chevron && ChevronButton(entry, ImRect(ImVec2(tab.Min.x, tab.Max.y - StripChevron - 5.0f), tab.Max), shown, chevronHovered))
            {
                ToggleTabsShown(entry);
                strip.Pressed = shown ? nullptr : entry;
                strip.Muted = shown ? entry : nullptr;
                if (shown)
                    tabs.Expanded = false;
            }
            bool hovered = false;
            if (StripTabButton(entry, tab, tabs.Named, hovered))
            {
                StripTabClicked(entry);
                strip.Pressed = entry;
            }
            if (hovered || chevronHovered)
                hover = entry;
            tabs.Top = start - strip.Rect.Min.y - 2.0f + strip.Scroll;
            const ImU32 fill = hovered ? ImGui::GetColorU32(ImGuiCol_TabHovered)
                : opened ? ImGui::GetColorU32(ImGuiCol_TabSelected) : imui::detail::HeaderBg;
            dl->AddRectFilled(tab.Min, tab.Max, fill, 3.0f);
            if (opened && !own)
                dl->AddRectFilled(ImVec2(left ? tab.Max.x - 3.0f : tab.Min.x, tab.Min.y + 3.0f), ImVec2(left ? tab.Max.x : tab.Min.x + 3.0f, tab.Max.y - 3.0f),
                    imui::detail::Accent, 2.0f);
            const float cx = tab.GetCenter().x;
            const ImU32 text = opened || hovered ? ImGui::GetColorU32(ImGuiCol_Text) : imui::detail::WithAlpha(imui::detail::TextColor, 0.8f);
            dl->PushClipRect(tab.Min, tab.Max, true);
            DrawPanelIcon(dl, entry, ImVec2(cx, tab.Min.y + 7.0f + StripIconSize * 0.5f), imui::detail::IconColor);
            if (tabs.Named)
                DrawRotatedText(dl, ImVec2(ImFloor(cx - lineHeight * 0.5f), tab.Min.y + 7.0f + StripIconSize + 6.0f), text, PanelLabel(entry).c_str(), left ? 1 : 3);
            if (chevron)
            {
                const float cy = tab.Max.y - 7.0f;
                const float dir = tabs.BodyTo > 0.0f ? -1.5f : 1.5f;
                const ImVec2 points[] = { ImVec2(cx - 3.0f, cy - dir), ImVec2(cx, cy + dir), ImVec2(cx + 3.0f, cy - dir) };
                dl->AddPolyline(points, 3, chevronHovered ? ImGui::GetColorU32(ImGuiCol_Text) : shown ? imui::detail::Accent : imui::detail::TextDim,
                    ImDrawFlags_None, shown || chevronHovered ? 1.8f : 1.2f);
            }
            dl->PopClipRect();
            tabs.BodyMin = ImVec2(strip.Rect.Min.x, ImFloor(y + tabs.Size - 1.0f));
            y += tabs.Size + tabs.Body;
        }
        strip.HoverTime = hover && hover == strip.Hover ? strip.HoverTime + ImGui::GetIO().DeltaTime : 0.0f;
        strip.Hover = hover;
        if (hover != strip.Muted)
            strip.Muted = nullptr;
    }

    void DrawHorizontalStrip(PanelStrip& strip, StripSide side)
    {
        ImDrawList* dl = ImGui::GetWindowDrawList();
        const auto width = [](const PanelEntry* entry) { return 10.0f + StripIconSize + 5.0f + ImGui::CalcTextSize(PanelLabel(entry).c_str()).x + 12.0f; };
        float total = 0.0f;
        for (const PanelEntry* entry : strip.Items)
            total += width(entry) + 2.0f;
        const bool named = total <= strip.Rect.GetWidth() - 8.0f;
        float x = strip.Rect.Min.x + 4.0f;
        ImGuiID group = 0;
        for (PanelEntry* entry : strip.Items)
        {
            const ImGuiID own = PanelDockId(entry);
            if (group != 0 && own != group)
            {
                dl->AddLine(ImVec2(x + 2.5f, strip.Rect.Min.y + 5.0f), ImVec2(x + 2.5f, strip.Rect.Max.y - 5.0f), imui::detail::ButtonHover);
                x += 7.0f;
            }
            group = own;
            const ImRect tab(ImVec2(x, strip.Rect.Min.y + 1.0f), ImVec2(ImFloor(x + (named ? width(entry) : StripIconSize + 16.0f)), strip.Rect.Max.y - 1.0f));
            bool hovered = false;
            if (StripTabButton(entry, tab, named, hovered))
                StripTabClicked(entry);
            const bool opened = entry == _opened;
            dl->AddRectFilled(tab.Min, tab.Max, hovered ? ImGui::GetColorU32(ImGuiCol_TabHovered)
                : opened ? ImGui::GetColorU32(ImGuiCol_TabSelected) : imui::detail::HeaderBg, 3.0f);
            if (opened)
            {
                const float edge = side == StripSide::Bottom ? tab.Min.y : tab.Max.y - 2.0f;
                dl->AddRectFilled(ImVec2(tab.Min.x + 4.0f, edge), ImVec2(tab.Max.x - 4.0f, edge + 2.0f), imui::detail::Accent, 1.0f);
            }
            const float inset = named ? 10.0f : 8.0f;
            DrawPanelIcon(dl, entry, ImVec2(tab.Min.x + inset + StripIconSize * 0.5f, tab.GetCenter().y), imui::detail::IconColor);
            if (named)
                dl->AddText(ImVec2(tab.Min.x + inset + StripIconSize + 5.0f, ImFloor(tab.GetCenter().y - ImGui::GetTextLineHeight() * 0.5f)),
                    opened || hovered ? ImGui::GetColorU32(ImGuiCol_Text) : imui::detail::WithAlpha(imui::detail::TextColor, 0.8f), PanelLabel(entry).c_str());
            x = tab.Max.x + 2.0f;
        }
    }

    // Whether a window belongs to the opened panel: itself, or a popup or overlay it opened.
    bool InOpenedPanel(const ImGuiWindow* window)
    {
        const ImGuiWindow* opened = ImGui::FindWindowByName(_opened->WindowName.c_str());
        for (int guard = 0; window && guard < 16; ++guard)
        {
            const ImGuiWindow* root = window->RootWindow;
            if (root == opened)
                return true;
            for (const PanelEntry* entry : _panels)
                if (AnchorHost(entry) == opened && ImGui::FindWindowByName(entry->WindowName.c_str()) == root)
                    return true;
            window = root->ParentWindowInBeginStack;
        }
        return false;
    }

    bool IsStripWindow(const ImGuiWindow* window)
    {
        return window && std::any_of(std::begin(_stripNames), std::end(_stripNames), [window](const char* name) { return ImGui::FindWindowByName(name) == window; });
    }

    void CloseFoldedOnClickOutside()
    {
        const ImGuiContext& g = *GImGui;
        if (!_opened || g.OpenPopupStack.Size > 0)
            return;
        if (!ImGui::IsMouseClicked(ImGuiMouseButton_Left) && !ImGui::IsMouseClicked(ImGuiMouseButton_Right) && !ImGui::IsMouseClicked(ImGuiMouseButton_Middle))
            return;
        if (!IsStripWindow(g.HoveredWindow) && !InOpenedPanel(g.HoveredWindow))
            CloseFolded();
    }

    void FoldOnDragOut()
    {
        const ImGuiContext& g = *GImGui;
        const FoldedGroup* group = _itemDrag && g.OpenPopupStack.Size == 0 ? FoldedGroupOf(_opened) : nullptr;
        if (!group || InOpenedPanel(g.HoveredWindow)
            || (g.HoveredWindow && g.HoveredWindow == ImGui::FindWindowByName(_stripNames[static_cast<int>(group->Side)])))
        {
            _dragOutsideTime = 0.0f;
            return;
        }
        _dragOutsideTime += g.IO.DeltaTime;
        if (_dragOutsideTime >= DragFoldDelay)
            CloseFolded();
    }

    void UpdateVerticalStrip(PanelStrip& strip)
    {
        const ImGuiIO& io = ImGui::GetIO();
        const float length = strip.Rect.GetHeight() - 4.0f;
        if (strip.Hovered)
            strip.LeaveTime = 0.0f;
        else if ((strip.LeaveTime += io.DeltaTime) >= StripLeaveDelay)
        {
            for (PanelEntry* entry : strip.Items)
                entry->Strip.Expanded = false;
            strip.Anchor = 0.0f;
            strip.Main = nullptr;
            strip.Few = false;
            strip.SettledMouse = ImVec2(-FLT_MAX, -FLT_MAX);
        }
        PanelEntry* expand = nullptr;
        const bool moved = io.MousePos.x != strip.SettledMouse.x || io.MousePos.y != strip.SettledMouse.y;
        if (PanelLive(strip.Hover) && strip.HoverTime >= StripHoverDelay && moved && strip.Hover != strip.Muted && HasStripTabs(strip.Hover) && strip.Hover->Strip.BodyTo <= 0.0f)
        {
            expand = strip.Hover;
            strip.SettledMouse = io.MousePos;
        }
        if (PanelLive(strip.Pressed) && (strip.Pressed == _opened || TabsShown(strip.Pressed)) && HasStripTabs(strip.Pressed))
            expand = strip.Pressed;
        strip.Pressed = nullptr;
        ArrangeStrip(strip, length, expand, expand ? expand->Strip.Top : 0.0f);
    }

    void DrawPanelStrip(StripSide side)
    {
        PanelStrip& strip = StripOf(side);
        if (strip.Items.empty())
        {
            strip = {};
            return;
        }
        if (!PanelLive(strip.Main))
            strip.Main = nullptr;
        const char* name = _stripNames[static_cast<int>(side)];
        const bool created = ImGui::FindWindowByName(name) == nullptr;
        ImGui::SetNextWindowPos(strip.Rect.Min);
        ImGui::SetNextWindowSize(strip.Rect.GetSize());
        ImGui::SetNextWindowViewport(ImGui::GetMainViewport()->ID);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
        ImGui::PushStyleVar(ImGuiStyleVar_WindowMinSize, ImVec2(1.0f, 1.0f));
        ImGui::PushStyleVar(ImGuiStyleVar_WindowRounding, 0.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize, 0.0f);
        ImGui::PushStyleColor(ImGuiCol_WindowBg, imui::detail::TopBarBg);
        ImGui::Begin(name, nullptr, ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_NoResize | ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoCollapse
            | ImGuiWindowFlags_NoDocking | ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse
            | ImGuiWindowFlags_NoBringToFrontOnFocus | ImGuiWindowFlags_NoFocusOnAppearing | ImGuiWindowFlags_NoNav);
        ImGui::PopStyleColor();
        ImGui::PopStyleVar(4);
        if (created)
            if (ImGuiWindow* shell = ImGui::FindWindowByName("MainDockspace"))
                ImGui::BringWindowToDisplayBehind(shell, ImGui::GetCurrentWindow());
        strip.Hovered = ImGui::IsWindowHovered(ImGuiHoveredFlags_AllowWhenBlockedByActiveItem);
        if (IsVerticalStrip(side))
        {
            UpdateVerticalStrip(strip);
            DrawVerticalStrip(strip, side);
        }
        else
        {
            DrawHorizontalStrip(strip, side);
        }
        ImGui::End();
    }

    // What XG_ImUIBeginStripTabs needs to know about the strip a panel is folded into.
    struct FoldedGroupView
    {
        ImGuiWindow* Window = nullptr;
        int Level = 0;
        bool Right = false;
    };

    FoldedGroupView FoldedView(const PanelEntry* entry)
    {
        FoldedGroupView view;
        if (const FoldedGroup* group = FoldedGroupOf(entry))
        {
            view.Window = ImGui::FindWindowByName(_stripNames[static_cast<int>(group->Side)]);
            view.Level = StripOf(group->Side).Level;
            view.Right = group->Side == StripSide::Right;
        }
        return view;
    }

    bool TabRevealForced()
    {
        static const bool _forced = xg::EnvEquals("XG_UI_TEST_TAB_REVEAL", "1");
        return _forced;
    }

    constexpr float LoneEdge = 2.0f;
    constexpr float LoneGripHeight = 8.0f;
    constexpr float LoneGripLineHalf = 24.0f;

    // The vertical split whose splitter is the node's top edge, when both sides are shown and it can be resized.
    ImGuiDockNode* SplitAbove(ImGuiDockNode* node)
    {
        for (ImGuiDockNode* child = node; child && child->ParentNode; child = child->ParentNode)
        {
            ImGuiDockNode* parent = child->ParentNode;
            if (parent->SplitAxis != ImGuiAxis_Y || parent->ChildNodes[1] != child)
                continue;
            if (!parent->ChildNodes[0]->IsVisible || !child->IsVisible)
                return nullptr;
            const ImGuiDockNodeFlags flags = parent->ChildNodes[0]->MergedFlags | child->MergedFlags;
            return (flags & (static_cast<ImGuiDockNodeFlags>(ImGuiDockNodeFlags_NoResize) | ImGuiDockNodeFlags_NoResizeY)) ? nullptr : parent;
        }
        return nullptr;
    }

    void CollectTouching(ImGuiDockNode* node, int side, ImVector<ImGuiDockNode*>& out)
    {
        if (node->IsLeafNode())
        {
            out.push_back(node);
            return;
        }
        if (node->ChildNodes[0]->IsVisible && (node->SplitAxis != ImGuiAxis_Y || side == 0 || !node->ChildNodes[1]->IsVisible))
            CollectTouching(node->ChildNodes[0], side, out);
        if (node->ChildNodes[1]->IsVisible && (node->SplitAxis != ImGuiAxis_Y || side == 1 || !node->ChildNodes[0]->IsVisible))
            CollectTouching(node->ChildNodes[1], side, out);
    }

    // Moves split's splitter to y like ImGui's own splitter: within the minimum sizes of the nodes touching it, keeping
    // the sizes of the nodes that don't touch it. Applied by the dockspace's layout on the next frame.
    void MoveSplitter(ImGuiDockNode* split, float y)
    {
        ImGuiDockNode* top = split->ChildNodes[0];
        ImGuiDockNode* bottom = split->ChildNodes[1];
        const float minSize = ImGui::GetStyle().WindowMinSize.y;
        ImVector<ImGuiDockNode*> touching[2];
        CollectTouching(top, 1, touching[0]);
        CollectTouching(bottom, 0, touching[1]);
        float lo = top->Pos.y + minSize;
        float hi = bottom->Pos.y + bottom->Size.y - minSize;
        for (ImGuiDockNode* node : touching[0])
            lo = (std::max)(lo, node->Pos.y + minSize);
        for (ImGuiDockNode* node : touching[1])
            hi = (std::min)(hi, node->Pos.y + node->Size.y - minSize);
        if (hi < lo)
            return;
        const float total = top->Size.y + bottom->Size.y;
        const float topSize = ImTrunc(ImClamp(y, lo, hi) - top->Pos.y);
        if (topSize == top->Size.y)
            return;
        top->SizeRef.y = topSize;
        bottom->SizeRef.y = total - topSize;
        for (int side = 0; side < 2; side++)
            for (ImGuiDockNode* node : touching[side])
                for (; node->ParentNode != split; node = node->ParentNode)
                    if (node->ParentNode->SplitAxis == ImGuiAxis_Y)
                        node->ParentNode->ChildNodes[side]->WantLockSizeOnce = true;
        ImGui::MarkIniSettingsDirty();
    }

    struct LoneFrame
    {
        bool GripHovered = false;
        bool Resizable = false;
        float GripTop = 0.0f;
        float GripBottom = 0.0f;
    };

    bool GripButton(ImGuiWindow* window, const char* id, float x0, float x1, float y)
    {
        if (x1 - x0 < 1.0f)
            return false;
        ImGui::SetCursorScreenPos(ImVec2(x0, y));
        ImGui::InvisibleButton(id, ImVec2(x1 - x0, LoneGripHeight));
        if (ImGui::IsItemActivated())
            ImGui::FocusWindow(window);
        if (ImGui::IsItemActive() && ImGui::IsMouseDragging(ImGuiMouseButton_Left))
            ImGui::StartMouseMovingWindowOrNode(window, window->DockNode, true);
        return ImGui::IsItemHovered() || ImGui::IsItemActive();
    }

    // The frame of a panel alone in its dock node, like a tool palette: an outline, a raised edge and a grip bar on top
    // that moves (undocks) the panel and reveals its tab. With a resizable panel above, the grip lines resize the split.
    LoneFrame DrawLoneFrame(PanelEntry* entry, ImGuiWindow* window)
    {
        ImDrawList* dl = window->DrawList;
        const ImVec2 lo = window->Pos;
        const ImVec2 hi(window->Pos.x + window->Size.x, window->Pos.y + window->Size.y);
        dl->AddRectFilled(lo, hi, imui::detail::PanelHeaderBg);
        dl->AddRect(lo, hi, imui::detail::Outline);
        dl->AddRect(ImVec2(lo.x + 1.0f, lo.y + 1.0f), ImVec2(hi.x - 1.0f, hi.y - 1.0f), imui::detail::ButtonHover);

        const ImRect grip(ImVec2(lo.x + LoneEdge, lo.y + LoneEdge), ImVec2(hi.x - LoneEdge, lo.y + LoneEdge + LoneGripHeight));
        const ImVec2 bodyMin(grip.Min.x, grip.Max.y + 1.0f);
        dl->AddRectFilled(bodyMin, ImVec2(hi.x - LoneEdge, hi.y - LoneEdge), imui::detail::HeaderBg, LoneEdge, ImDrawFlags_RoundCornersBottom);

        const float cx = ImFloor(grip.GetCenter().x);
        const ImRect lines(ImVec2((std::max)(cx - LoneGripLineHalf - 8.0f, grip.Min.x), grip.Min.y),
            ImVec2((std::min)(cx + LoneGripLineHalf + 8.0f, grip.Max.x), grip.Max.y));
        ImGuiDockNode* split = window->DockNode ? SplitAbove(window->DockNode) : nullptr;

        LoneFrame frame;
        frame.Resizable = split != nullptr;
        frame.GripTop = grip.Min.y;
        frame.GripBottom = grip.Max.y;
        bool linesHot = false;
        if (split)
        {
            const bool left = GripButton(window, "##gripleft", grip.Min.x, lines.Min.x, grip.Min.y);
            const bool right = GripButton(window, "##gripright", lines.Max.x, grip.Max.x, grip.Min.y);
            frame.GripHovered = left || right;

            const float splitterY = split->ChildNodes[1]->Pos.y;
            ImGui::SetCursorScreenPos(lines.Min);
            ImGui::InvisibleButton("##gripresize", lines.GetSize());
            if (ImGui::IsItemActivated())
                entry->ResizeGrab = ImGui::GetIO().MousePos.y - splitterY;
            linesHot = ImGui::IsItemHovered() || ImGui::IsItemActive();
            if (linesHot)
            {
                ImGui::SetMouseCursor(ImGuiMouseCursor_ResizeNS);
                const ImGuiDockNode* top = split->ChildNodes[0];
                ImGui::GetForegroundDrawList(window->Viewport)->AddRectFilled(ImVec2(split->Pos.x, top->Pos.y + top->Size.y),
                    ImVec2(split->Pos.x + split->Size.x, splitterY), imui::detail::Accent);
            }
            if (ImGui::IsItemActive())
                MoveSplitter(split, ImGui::GetIO().MousePos.y - entry->ResizeGrab);
        }
        else
        {
            frame.GripHovered = GripButton(window, "##panelgrip", grip.Min.x, grip.Max.x, grip.Min.y);
        }

        dl->AddRectFilled(grip.Min, grip.Max, frame.GripHovered ? imui::detail::ButtonHover : imui::detail::PanelHeaderHov);
        if (linesHot)
            dl->AddRectFilled(lines.Min, lines.Max, imui::detail::ButtonHover);
        dl->AddLine(ImVec2(grip.Min.x, grip.Max.y + 0.5f), ImVec2(grip.Max.x, grip.Max.y + 0.5f), imui::detail::SegmentBg);
        const ImU32 lineColor = linesHot ? imui::detail::Accent : imui::detail::TextDim;
        if (split)
        {
            dl->AddLine(ImVec2(cx - LoneGripLineHalf, grip.Min.y + 2.5f), ImVec2(cx + LoneGripLineHalf, grip.Min.y + 2.5f), lineColor);
            dl->AddLine(ImVec2(cx - LoneGripLineHalf, grip.Min.y + 5.5f), ImVec2(cx + LoneGripLineHalf, grip.Min.y + 5.5f), lineColor);
        }
        else
        {
            dl->AddCircleFilled(ImVec2(cx, grip.Min.y + LoneGripHeight * 0.5f), 2.0f, lineColor, 12);
        }

        ImGui::SetCursorScreenPos(bodyMin);
        return frame;
    }

    float TabButtonSlot() { return GImGui->FontSize + GImGui->Style.FramePadding.x; }

    // A button at the right end of a tab bar; index counts from the right.
    bool TabBarButton(ImGuiID id, const ImRect& bar, int index, imui::detail::Icon icon, bool on, const char* tooltip)
    {
        const ImGuiStyle& style = GImGui->Style;
        const float size = GImGui->FontSize;
        const float x = bar.Max.x - style.FramePadding.x * 0.5f - size - static_cast<float>(index) * TabButtonSlot();
        const float y = ImFloor(bar.GetCenter().y - size * 0.5f);
        const ImRect bb(ImVec2(x, y), ImVec2(x + size, y + size));
        bool pressed = false, hovered = false, held = false;
        if (ImGui::ItemAdd(bb, id, nullptr, ImGuiItemFlags_NoNav))
            pressed = ImGui::ButtonBehavior(bb, id, &hovered, &held);
        ImDrawList* dl = ImGui::GetWindowDrawList();
        const bool lit = hovered || held;
        if (lit && on)
            dl->AddRectFilled(bb.Min, bb.Max, imui::detail::AccentHover, 2.0f);
        else if (lit)
            dl->AddRectFilled(bb.Min, bb.Max, ImGui::GetColorU32(held ? ImGuiCol_ButtonActive : ImGuiCol_ButtonHovered), 2.0f);
        const ImU32 color = lit ? (on ? imui::detail::TextOnAccent : ImGui::GetColorU32(ImGuiCol_Text))
            : imui::detail::WithAlpha(on ? imui::detail::AccentHover : imui::detail::IconColor, on ? 0.6f : 0.35f);
        imui::detail::DrawIcon(dl, icon, ImVec2(ImFloor(bb.GetCenter().x), ImFloor(bb.GetCenter().y)), 10.0f, color);
        if (hovered)
            ImGui::SetTooltip("%s", tooltip);
        return pressed;
    }

    constexpr float PanelTabButtonSize = 16.0f;
    constexpr float PanelTintWash = 0.02f;

    ImU32 MixColor(ImU32 color, ImU32 with, float share)
    {
        const ImVec4 a = ImGui::ColorConvertU32ToFloat4(color), b = ImGui::ColorConvertU32ToFloat4(with);
        return ImGui::ColorConvertFloat4ToU32(ImVec4(b.x + (a.x - b.x) * share, b.y + (a.y - b.y) * share, b.z + (a.z - b.z) * share, b.w));
    }

    ImU32 TintText(const PanelEntry* entry) { return MixColor(entry->Tint, IM_COL32_WHITE, 0.68f); }

    ImU32 IconTint(const PanelEntry* entry) { return entry->Tint != 0 ? TintText(entry) : imui::detail::IconColor; }

    // Spaces after the name in the tab, so that the button has its place in the tab's width.
    void MakeTabButtonRoom(PanelEntry* entry)
    {
        const bool wanted = entry->TabButton != Icon::None;
        if (entry->TabButtonRoom == wanted)
            return;
        const size_t id = entry->WindowName.find("###");
        if (id == std::string::npos)
            return;
        entry->TabButtonRoom = wanted;
        size_t end = id;
        while (end > 0 && entry->WindowName[end - 1] == ' ')
            --end;
        const int spaces = wanted ? static_cast<int>(ImCeil((PanelTabButtonSize + 2.0f) / (std::max)(ImGui::CalcTextSize(" ").x, 1.0f))) : 0;
        entry->WindowName = entry->WindowName.substr(0, end) + std::string(spaces, ' ') + entry->WindowName.substr(id);
    }

    // The button after the name in a tab (or title bar). right is where the tab's own close button begins.
    void PanelTabButton(PanelEntry* entry, ImGuiID id, ImDrawList* dl, const ImRect& tab, float right)
    {
        if (entry->TabButton <= imui::Icon::None || entry->TabButton >= imui::Icon::Count)
            return;
        const size_t label = entry->WindowName.find("###");
        size_t end = label == std::string::npos ? entry->WindowName.size() : label;
        while (end > 0 && entry->WindowName[end - 1] == ' ')
            --end;
        const float name = ImGui::CalcTextSize(entry->WindowName.c_str(), entry->WindowName.c_str() + end).x;
        const float x = ImFloor((std::min)(tab.Min.x + GImGui->Style.FramePadding.x + name + 3.0f, right - PanelTabButtonSize));
        const float y = ImFloor(tab.GetCenter().y - PanelTabButtonSize * 0.5f);
        const ImRect bb(ImVec2(x, y), ImVec2(x + PanelTabButtonSize, y + PanelTabButtonSize));
        if (x < tab.Min.x)
            return;
        bool pressed = false, hovered = false, held = false;
        if (ImGui::ItemAdd(bb, id, nullptr, ImGuiItemFlags_NoNav))
            pressed = ImGui::ButtonBehavior(bb, id, &hovered, &held);
        const ImU32 color = IconTint(entry);
        imui::detail::DrawIcon(dl, static_cast<imui::detail::Icon>(entry->TabButton), ImVec2(ImFloor(bb.GetCenter().x), ImFloor(bb.GetCenter().y)), 11.0f,
            imui::detail::WithAlpha(color, entry->TabButtonOn ? 1.0f : hovered || held ? 0.6f : 0.3f));
        if (hovered && !entry->TabButtonTip.empty())
            ImGui::SetTooltip("%s", entry->TabButtonTip.c_str());
        if (pressed)
        {
            entry->TabButtonPressed = true;
            entry->FocusRequest = true;
        }
    }

    void TintTabLine(const PanelEntry* entry, ImDrawList* dl, const ImRect& tab)
    {
        if (entry->Tint == 0)
            return;
        const float inset = GImGui->Style.TabRounding * 0.5f;
        dl->AddRectFilled(ImVec2(tab.Min.x + inset, tab.Min.y), ImVec2(tab.Max.x - inset, tab.Min.y + 1.0f), entry->Tint);
    }

    int TabBarButtonCount(ImGuiDockNode* leaf);

    // The button and the tint of a docked panel's tab, after the panel's End. Tabs shown as icons have no button.
    void DecorateTab(PanelEntry* entry, ImGuiWindow* window, bool iconTab)
    {
        ImGuiDockNode* node = window->DockNode;
        if (entry->TabButton == Icon::None && entry->Tint == 0)
            return;
        if (!window->DockIsActive || !node || !node->IsVisible || !node->HostWindow || !node->TabBar || node->IsHiddenTabBar() || node->IsNoTabBar())
            return;
        const ImRect tab = window->DC.DockTabItemRect;
        if (tab.GetWidth() <= 0.0f || !ImGui::DockNodeBeginAmendTabBar(node))
            return;
        const ImRect bar = node->TabBar->BarRect;
        ImDrawList* dl = node->HostWindow->DrawList;
        ImGui::PushClipRect(bar.Min, ImVec2(bar.Max.x - static_cast<float>(TabBarButtonCount(node)) * TabButtonSlot(), bar.Max.y), false);
        TintTabLine(entry, dl, tab);
        if (!iconTab)
            PanelTabButton(entry, ImGui::GetIDWithSeed("##panelbutton", nullptr, window->TabId), dl, tab,
                tab.Max.x - GImGui->Style.FramePadding.x - (window->HasCloseButton ? GImGui->FontSize + 1.0f : 0.0f));
        ImGui::PopClipRect();
        ImGui::DockNodeEndAmendTabBar();
    }

    // The same on the title bar of an undocked panel; called inside the panel's window.
    void DecorateTitleBar(PanelEntry* entry, ImGuiWindow* window)
    {
        if (entry->TabButton == Icon::None && entry->Tint == 0)
            return;
        ImGuiContext& g = *GImGui;
        const ImRect title = window->TitleBarRect();
        const ImGuiLastItemData lastItem = g.LastItemData;
        ImGui::PushClipRect(title.Min, title.Max, false);
        TintTabLine(entry, window->DrawList, title);
        PanelTabButton(entry, window->GetID("##panelbutton"), window->DrawList, title, title.Max.x - 3.0f * (g.FontSize + g.Style.FramePadding.x));
        ImGui::PopClipRect();
        g.LastItemData = lastItem;
    }

    // A wash over the content and a line around it, above everything the panel drew. It takes no input.
    void DrawTint(const PanelEntry* entry, const ImRect& area)
    {
        if (entry->Tint == 0)
            return;
        ImGui::SetCursorScreenPos(area.Min);
        const ImGuiWindowFlags flags = ImGuiWindowFlags_NoInputs | ImGuiWindowFlags_NoBackground | ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoSavedSettings
            | ImGuiWindowFlags_NoFocusOnAppearing;
        if (ImGui::BeginChild("##paneltint", area.GetSize(), ImGuiChildFlags_None, flags))
        {
            ImDrawList* dl = ImGui::GetWindowDrawList();
            dl->PushClipRect(area.Min, area.Max, false);
            dl->AddRectFilled(area.Min, area.Max, imui::detail::WithAlpha(entry->Tint, PanelTintWash));
            dl->AddRect(area.Min, area.Max, entry->Tint);
            dl->PopClipRect();
        }
        ImGui::EndChild();
    }

    // The tab's and title bar's colours; ImGui keeps them per window when it begins. Returns how many to pop.
    int PushTabTint(const PanelEntry* entry)
    {
        if (entry->Tint == 0)
            return 0;
        const ImU32 back = MixColor(entry->Tint, ImGui::GetColorU32(ImGuiCol_TabSelected), 0.16f);
        const ImU32 hover = MixColor(entry->Tint, ImGui::GetColorU32(ImGuiCol_TabHovered), 0.16f);
        const ImU32 behind = MixColor(entry->Tint, ImGui::GetColorU32(ImGuiCol_Tab), 0.10f);
        ImGui::PushStyleColor(ImGuiCol_Text, TintText(entry));
        ImGui::PushStyleColor(ImGuiCol_TabHovered, hover);
        for (ImGuiCol col : { ImGuiCol_TabSelected, ImGuiCol_TabDimmedSelected, ImGuiCol_TitleBg, ImGuiCol_TitleBgActive })
            ImGui::PushStyleColor(col, back);
        for (ImGuiCol col : { ImGuiCol_Tab, ImGuiCol_TabDimmed })
            ImGui::PushStyleColor(col, behind);
        return 8;
    }

    bool FullscreenButton(ImGuiID id, const ImRect& bar, int index, bool on)
    {
        return TabBarButton(id, bar, index, on ? imui::detail::Icon::FullscreenExit : imui::detail::Icon::Fullscreen, on,
            on ? "Exit Fullscreen" : "Fullscreen");
    }

    bool AutoHideButton(ImGuiID id, const ImRect& bar, int index, bool folded)
    {
        return TabBarButton(id, bar, index, folded ? imui::detail::Icon::Unpin : imui::detail::Icon::Pin, folded, folded ? "Keep Open" : "Auto Hide");
    }

    // The tab of a panel alone in its dock node: hidden, shown when the mouse is over the grip bar (over the grip, or under
    // it when the grip lines resize) and kept while the mouse is over the grip and the strip. It focuses, closes
    // (also with a middle click) and undocks the panel like the real tab.
    void DrawRevealTab(PanelEntry* entry, ImGuiWindow* window, const LoneFrame& frame, bool& open)
    {
        constexpr float IconSize = 13.0f;
        const float barHeight = ImGui::GetFrameHeight();
        const float barTop = frame.Resizable ? frame.GripBottom + 1.0f : frame.GripTop;
        const ImRect bar(ImVec2(window->Pos.x + LoneEdge, barTop), ImVec2(window->Pos.x + window->Size.x - LoneEdge, barTop + barHeight));
        const ImVec2 mouse = ImGui::GetIO().MousePos;
        const ImGuiID active = ImGui::GetActiveID();
        const bool ownActive = active != 0
            && (active == entry->RevealTabId || active == entry->RevealCloseId || active == entry->RevealFullscreenId
                || active == entry->RevealAutoHideId || active == entry->RevealButtonId);
        const bool hovered = ImGui::IsWindowHovered(ImGuiHoveredFlags_ChildWindows) && mouse.x >= bar.Min.x && mouse.x < bar.Max.x
            && mouse.y >= frame.GripTop;
        if (ownActive)
            entry->TabRevealed = true;
        else if (!hovered || active != 0 || mouse.y >= bar.Max.y)
            entry->TabRevealed = false;
        else if (frame.GripHovered)
            entry->TabRevealed = true;
        if (!entry->TabRevealed && !TabRevealForced())
            return;

        ImGui::SetCursorScreenPos(bar.Min);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
        ImGui::PushStyleColor(ImGuiCol_ChildBg, ImGui::GetColorU32(ImGuiCol_TitleBg));
        const ImGuiWindowFlags flags = ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse | ImGuiWindowFlags_NoNav
            | ImGuiWindowFlags_NoSavedSettings;
        if (ImGui::BeginChild("##revealtab", bar.GetSize(), ImGuiChildFlags_None, flags))
        {
            const ImGuiStyle& style = ImGui::GetStyle();
            ImDrawList* dl = ImGui::GetWindowDrawList();
            const ImVec2 size = ImGui::TabItemCalcSize(window);
            const bool canFullscreen = CanFullscreen(window->DockNode);
            const bool canFold = FoldSide(window->DockNode).has_value();
            const float tabsRight = bar.Max.x - static_cast<float>((canFullscreen ? 1 : 0) + (canFold ? 1 : 0)) * TabButtonSlot();
            const ImRect tab(bar.Min, ImVec2((std::max)((std::min)(bar.Min.x + size.x, tabsRight), bar.Min.x + 1.0f), bar.Max.y));
            const int tint = PushTabTint(entry);
            dl->AddRectFilled(tab.Min, tab.Max, ImGui::GetColorU32(ImGuiCol_TabSelected), style.TabRounding, ImDrawFlags_RoundCornersTop);
            TintTabLine(entry, dl, tab);
            dl->AddLine(ImVec2(bar.Min.x, bar.Max.y - 0.5f), ImVec2(bar.Max.x, bar.Max.y - 0.5f), imui::detail::GapBg);

            float textRight = tab.Max.x - style.FramePadding.x;
            if (window->HasCloseButton)
            {
                const ImVec2 closePos(tab.Max.x - style.FramePadding.x - ImGui::GetFontSize(), tab.Min.y + (barHeight - ImGui::GetFontSize()) * 0.5f);
                textRight = closePos.x - style.ItemInnerSpacing.x;
                entry->RevealCloseId = ImGui::GetID("##close");
                if (ImGui::CloseButton(entry->RevealCloseId, closePos))
                    open = false;
            }
            const ImRect textClip(tab.Min, ImVec2(textRight, tab.Max.y));
            ImGui::RenderTextClipped(ImVec2(tab.Min.x + style.FramePadding.x, tab.Min.y), textClip.Max, window->Name, nullptr, nullptr,
                ImVec2(0.0f, 0.5f), &textClip);
            if (entry->PanelIcon > imui::Icon::None && entry->PanelIcon < imui::Icon::Count)
                imui::detail::DrawIcon(dl, static_cast<imui::detail::Icon>(entry->PanelIcon),
                    ImVec2(ImFloor(tab.Min.x + style.FramePadding.x + IconSize * 0.5f + 1.0f), ImFloor(tab.GetCenter().y)), IconSize,
                    IconTint(entry));

            ImGui::PopStyleColor(tint);
            entry->RevealButtonId = ImGui::GetID("##panelbutton");
            PanelTabButton(entry, entry->RevealButtonId, dl, tab, textRight);

            ImGui::SetCursorScreenPos(tab.Min);
            ImGui::InvisibleButton("##tab", ImVec2((std::max)(textRight - tab.Min.x, 1.0f), tab.GetHeight()));
            entry->RevealTabId = ImGui::GetItemID();
            if (ImGui::IsItemActivated())
                ImGui::FocusWindow(window);
            if (ImGui::IsItemActive() && ImGui::IsMouseDragging(ImGuiMouseButton_Left))
                ImGui::StartMouseMovingWindowOrNode(window, window->DockNode, true);
            const bool doubleClicked = ImGui::IsItemHovered() && ImGui::IsMouseDoubleClicked(ImGuiMouseButton_Left);
            if (window->HasCloseButton && ImGui::IsWindowHovered() && tab.Contains(mouse) && ImGui::IsMouseClicked(ImGuiMouseButton_Middle))
                open = false;
            entry->RevealFullscreenId = ImGui::GetID("##fullscreen");
            if ((canFullscreen && FullscreenButton(entry->RevealFullscreenId, bar, 0, false)) || doubleClicked)
                ToggleFullscreen(window);
            entry->RevealAutoHideId = ImGui::GetID("##autohide");
            if (canFold && AutoHideButton(entry->RevealAutoHideId, bar, canFullscreen ? 1 : 0, false))
                RequestFold(window->DockNode);
        }
        ImGui::EndChild();
        ImGui::PopStyleColor();
        ImGui::PopStyleVar();
    }

    // A floating window (or floating dock node) expanded to fill the dock area, or its monitor's work area when it has
    // its own OS window. Keyed by the window id, or by the root dock node id for a group. Runtime only.
    struct ExpandState
    {
        ImVec2 RestorePos;
        ImVec2 RestoreSize;
        ImVec2 AppliedPos;
        ImVec2 AppliedSize;
        int Frame = 0;
        bool OwnWindow = false;
    };

    std::vector<std::pair<ImGuiID, ExpandState>> _expanded;

    ExpandState* FindExpand(ImGuiID key)
    {
        for (auto& [id, state] : _expanded)
            if (id == key)
                return &state;
        return nullptr;
    }

    void DropExpand(ImGuiID key)
    {
        _expanded.erase(std::remove_if(_expanded.begin(), _expanded.end(), [key](const auto& item) { return item.first == key; }),
            _expanded.end());
    }

    void ExpandArea(ImGuiWindow* target, bool ownWindow, ImVec2& pos, ImVec2& size)
    {
        if (ownWindow && target->Viewport)
            if (const ImGuiPlatformMonitor* monitor = ImGui::GetViewportPlatformMonitor(target->Viewport))
            {
                pos = monitor->WorkPos;
                size = monitor->WorkSize;
                return;
            }
        if (imui::detail::_mainDockspace != 0)
            if (const ImGuiDockNode* dock = ImGui::DockBuilderGetNode(imui::detail::_mainDockspace))
            {
                pos = dock->Pos;
                size = dock->Size;
                return;
            }
        const ImGuiViewport* main = ImGui::GetMainViewport();
        pos = main->WorkPos;
        size = main->WorkSize;
    }

    void ApplyExpand(ImGuiWindow* target, ExpandState& state)
    {
        ImVec2 pos, size;
        ExpandArea(target, state.OwnWindow, pos, size);
        ImGui::SetWindowPos(target, pos, ImGuiCond_Always);
        ImGui::SetWindowSize(target, size, ImGuiCond_Always);
        state.AppliedPos = pos;
        state.AppliedSize = size;
    }

    void ToggleExpand(ImGuiID key, ImGuiWindow* target)
    {
        if (ExpandState* state = FindExpand(key))
        {
            ImGui::SetWindowPos(target, state->RestorePos, ImGuiCond_Always);
            ImGui::SetWindowSize(target, state->RestoreSize, ImGuiCond_Always);
            DropExpand(key);
            return;
        }
        ExpandState state;
        state.RestorePos = target->Pos;
        state.RestoreSize = target->SizeFull;
        state.Frame = ImGui::GetFrameCount();
        state.OwnWindow = target->ViewportOwned;
        ApplyExpand(target, state);
        _expanded.emplace_back(key, state);
    }

    bool SameRect(const ImVec2& a, const ImVec2& b)
    {
        return ImFabs(a.x - b.x) < 0.5f && ImFabs(a.y - b.y) < 0.5f;
    }

    // Keeps an expanded window on its area. Dragging it restores the old size under the mouse, resizing it by an edge
    // ends the expanded state with the new rect.
    void UpdateExpand(ImGuiID key, ImGuiWindow* target)
    {
        ExpandState* state = FindExpand(key);
        if (!state)
            return;
        ImGuiContext& g = *GImGui;
        state->Frame = ImGui::GetFrameCount();
        const bool moving = g.MovingWindow && g.MovingWindow->RootWindowDockTree == target->RootWindowDockTree;
        if (moving)
        {
            const ImVec2 mouse = g.IO.MousePos;
            const float fx = state->AppliedSize.x > 0.0f ? (mouse.x - state->AppliedPos.x) / state->AppliedSize.x : 0.5f;
            const ImVec2 pos(mouse.x - ImClamp(fx, 0.0f, 1.0f) * state->RestoreSize.x, mouse.y - (g.ActiveIdClickOffset.y));
            ImGui::SetWindowSize(target, state->RestoreSize, ImGuiCond_Always);
            ImGui::SetWindowPos(target, pos, ImGuiCond_Always);
            g.ActiveIdClickOffset = ImVec2(mouse.x - pos.x, mouse.y - pos.y);
            DropExpand(key);
            return;
        }
        if (!SameRect(target->Pos, state->AppliedPos) || !SameRect(target->SizeFull, state->AppliedSize))
        {
            ImVec2 pos, size;
            ExpandArea(target, state->OwnWindow, pos, size);
            const bool areaChanged = !SameRect(pos, state->AppliedPos) || !SameRect(size, state->AppliedSize);
            if (!areaChanged || g.MovingWindow || g.ActiveId != 0)
            {
                DropExpand(key);
                return;
            }
        }
        ApplyExpand(target, *state);
    }

    void PruneExpand()
    {
        const int frame = ImGui::GetFrameCount();
        _expanded.erase(std::remove_if(_expanded.begin(), _expanded.end(), [frame](const auto& item) { return item.second.Frame < frame - 1; }),
            _expanded.end());
    }

    void DrawExpandIcon(ImDrawList* dl, const ImRect& bb, bool expanded, ImU32 color)
    {
        imui::detail::DrawIcon(dl, expanded ? imui::detail::Icon::WinRestore : imui::detail::Icon::WinMaximize,
            ImVec2(ImFloor(bb.GetCenter().x), ImFloor(bb.GetCenter().y)), 10.0f, color);
    }

    // The expand button of an undocked window, left of its close button on the title bar. Double-clicking the title
    // bar does the same.
    void TitleBarExpandButton(ImGuiWindow* window)
    {
        ImGuiContext& g = *GImGui;
        const ImGuiStyle& style = g.Style;
        const ImRect title = window->TitleBarRect();
        const float size = g.FontSize;
        float x = title.Max.x - style.FramePadding.x - size;
        if (window->HasCloseButton)
            x -= size + style.ItemInnerSpacing.x;
        const ImRect bb(ImVec2(x, title.Min.y + style.FramePadding.y), ImVec2(x + size, title.Min.y + style.FramePadding.y + size));
        const bool expanded = FindExpand(window->ID) != nullptr;

        const ImGuiLastItemData lastItem = g.LastItemData;
        ImGui::PushClipRect(title.Min, title.Max, false);
        const ImGuiID id = window->GetID("#EXPAND");
        bool hovered = false, held = false, pressed = false;
        if (ImGui::ItemAdd(bb, id, nullptr, ImGuiItemFlags_NoNav))
            pressed = ImGui::ButtonBehavior(bb, id, &hovered, &held);
        const bool titleFocused = ImGui::IsWindowFocused(ImGuiFocusedFlags_RootAndChildWindows);
        ImDrawList* dl = window->DrawList;
        dl->AddRectFilled(ImVec2(bb.Min.x - style.ItemInnerSpacing.x, title.Min.y), ImVec2(bb.Max.x, title.Max.y - 1.0f),
            ImGui::GetColorU32(titleFocused ? ImGuiCol_TitleBgActive : ImGuiCol_TitleBg));
        if (hovered || held)
            dl->AddRectFilled(bb.Min, bb.Max, ImGui::GetColorU32(held ? ImGuiCol_ButtonActive : ImGuiCol_ButtonHovered), 2.0f);
        DrawExpandIcon(dl, bb, expanded, hovered ? ImGui::GetColorU32(ImGuiCol_Text) : imui::detail::IconColor);
        ImGui::PopClipRect();
        if (hovered)
            ImGui::SetTooltip(expanded ? "Restore" : "Expand");

        const ImVec2 mouse = g.IO.MousePos;
        const bool titleDoubleClick = ImGui::IsMouseDoubleClicked(ImGuiMouseButton_Left) && g.HoveredWindow == window
            && title.Contains(mouse) && mouse.x < bb.Min.x && g.HoveredId == 0 && g.ActiveId == 0;
        g.LastItemData = lastItem;
        if (pressed || titleDoubleClick)
            ToggleExpand(window->ID, window);
    }

    // The leaf touching the top-right corner of a dock tree.
    ImGuiDockNode* TopRightLeaf(ImGuiDockNode* node)
    {
        while (node && !node->IsLeafNode())
        {
            ImGuiDockNode* preferred = node->SplitAxis == ImGuiAxis_X ? node->ChildNodes[1] : node->ChildNodes[0];
            ImGuiDockNode* other = node->SplitAxis == ImGuiAxis_X ? node->ChildNodes[0] : node->ChildNodes[1];
            node = preferred && preferred->IsVisible ? preferred : other;
        }
        return node;
    }

    // True on the frame a docked panel's tab is double-clicked, outside its close button.
    bool TabDoubleClicked(const ImGuiWindow* window)
    {
        const ImGuiContext& g = *GImGui;
        const ImGuiDockNode* node = window->DockNode;
        if (!node || !node->TabBar || node->VisibleWindow != window || !ImGui::IsMouseDoubleClicked(ImGuiMouseButton_Left)
            || g.HoveredWindow != node->HostWindow)
            return false;
        ImRect tab = window->DC.DockTabItemRect;
        if (window->HasCloseButton)
            tab.Max.x -= g.FontSize + g.Style.FramePadding.x;
        return (window->DC.DockTabItemStatusFlags & ImGuiItemStatusFlags_HoveredRect) != 0 && tab.Contains(g.IO.MousePos);
    }

    // The name a tab shows without its label: the leading room for the icon and the stable id.
    std::string IconTabName(const PanelEntry* entry)
    {
        const size_t text = entry->WindowName.find_first_not_of(' ');
        const size_t id = entry->WindowName.find("###");
        if (text == std::string::npos || id == std::string::npos)
            return entry->WindowName;
        return entry->WindowName.substr(0, (std::min)(text, id)) + entry->WindowName.substr(id);
    }

    int TabBarButtonCount(ImGuiDockNode* leaf)
    {
        ImGuiDockNode* root = ImGui::DockNodeGetRootNode(leaf);
        return (!root->IsDockSpace() && leaf == TopRightLeaf(root) ? 1 : 0) + (CanFullscreen(leaf) ? 1 : 0)
            + (FoldSide(leaf) && !IsFullscreen(leaf) ? 1 : 0);
    }

    // A tab bar too narrow for its tabs shows the unselected ones as icons.
    bool ShowsIconTab(const PanelEntry* entry, const ImGuiWindow* window)
    {
        ImGuiDockNode* node = window ? window->DockNode : nullptr;
        if (!node || !node->TabBar || node->VisibleWindow == window || node->Windows.Size < 2
            || entry->PanelIcon <= imui::Icon::None || entry->PanelIcon >= imui::Icon::Count)
            return false;
        float total = 0.0f;
        for (const PanelEntry* other : _panels)
            if (const ImGuiWindow* tab = other->Removed || !other->Open ? nullptr : ImGui::FindWindowByName(other->WindowName.c_str()); tab && tab->DockNode == node)
                total += ImGui::TabItemCalcSize(other->WindowName.c_str(), true).x + GImGui->Style.ItemInnerSpacing.x;
        return total > node->TabBar->BarRect.GetWidth() - static_cast<float>(TabBarButtonCount(node)) * TabButtonSlot();
    }

    // A docked panel behind another tab opens after a dragged item rested on its tab. It takes the focus, or its dock node goes
    // back to the tab of the focused panel.
    void OpenTabOnDrag(PanelEntry* entry, const ImGuiWindow* window)
    {
        const ImGuiWindow* hovered = GImGui->HoveredWindow;
        ImGuiDockNode* node = window->DockNode;
        if (!_itemDrag || !window->DockIsActive || !node || !node->IsVisible || !node->HostWindow || !node->TabBar || node->VisibleWindow == window
            || node->IsHiddenTabBar() || node->IsNoTabBar() || !hovered || hovered->RootWindow != node->HostWindow->RootWindow)
            return;
        const ImRect tab = window->DC.DockTabItemRect;
        const ImVec2 mouse = ImGui::GetIO().MousePos;
        if (!tab.Contains(mouse) || !node->TabBar->BarRect.Contains(mouse))
            return;
        if (RestDrag(window->TabId) == imui::DragHover::Opens)
            entry->FocusRequest = true;
        ImDrawList* dl = node->HostWindow->DrawList;
        dl->PushClipRect(node->TabBar->BarRect.Min, node->TabBar->BarRect.Max, false);
        dl->AddRectFilled(tab.Min, tab.Max, imui::detail::WithAlpha(imui::detail::TextColor, 0.16f), GImGui->Style.TabRounding, ImDrawFlags_RoundCornersTop);
        dl->PopClipRect();
    }

    void IconTabTooltip(const PanelEntry* entry, const ImGuiWindow* window)
    {
        const ImGuiContext& g = *GImGui;
        if (window->DockIsActive && g.HoveredId != 0 && g.HoveredId == window->TabId && g.HoveredIdTimer > 0.3f && !g.MovingWindow)
            ImGui::SetTooltip("%s", PanelLabel(entry).c_str());
    }

    // The tab bar of the opened panel: the tabs of its group, Keep Open and Fullscreen.
    void DrawOpenedHeader(PanelEntry* entry, const FoldedGroup& group, ImGuiWindow* window, bool& open)
    {
        const ImGuiStyle& style = GImGui->Style;
        ImDrawList* dl = window->DrawList;
        const float height = ImGui::GetFrameHeight();
        const ImRect bar(window->Pos, ImVec2(window->Pos.x + window->Size.x, window->Pos.y + height));
        dl->AddRectFilled(bar.Min, bar.Max, ImGui::GetColorU32(ImGuiCol_TitleBg));
        std::vector<PanelEntry*> tabs;
        for (PanelEntry* other : StripOf(group.Side).Items)
            if (PanelDockId(other) == group.Node || other == entry)
                tabs.push_back(other);
        const float right = bar.Max.x - 2.0f * TabButtonSlot() - style.FramePadding.x;
        float total = 0.0f;
        for (const PanelEntry* other : tabs)
            total += ImGui::TabItemCalcSize(other->WindowName.c_str(), true).x + style.ItemInnerSpacing.x;
        const bool icons = total > right - bar.Min.x;
        const float iconWidth = StripIconSize + 2.0f * style.FramePadding.x + 2.0f;
        float iconRoom = right - bar.Min.x - ImGui::TabItemCalcSize(entry->WindowName.c_str(), true).x - style.ItemInnerSpacing.x;
        float x = bar.Min.x;
        for (PanelEntry* other : tabs)
        {
            const bool selected = other == entry;
            const bool named = selected || !icons;
            if (!named && (iconRoom -= iconWidth + style.ItemInnerSpacing.x) < 0.0f)
                continue;
            const float width = named ? ImGui::TabItemCalcSize(other->WindowName.c_str(), true).x : iconWidth;
            const ImRect tab(ImVec2(x, bar.Min.y), ImVec2((std::max)((std::min)(x + width, right), x + 1.0f), bar.Max.y));
            float textRight = tab.Max.x - style.FramePadding.x;
            ImGui::PushID(other);
            const int tint = PushTabTint(other);
            if (selected)
            {
                dl->AddRectFilled(tab.Min, tab.Max, ImGui::GetColorU32(ImGuiCol_TabSelected), style.TabRounding, ImDrawFlags_RoundCornersTop);
                const ImVec2 closePos(textRight - GImGui->FontSize, tab.Min.y + (height - GImGui->FontSize) * 0.5f);
                textRight = closePos.x - style.ItemInnerSpacing.x;
                if (ImGui::CloseButton(ImGui::GetID("##close"), closePos))
                    open = false;
            }
            else
            {
                bool hovered = false;
                if (StripTabButton(other, tab, named, hovered))
                    OpenFolded(other, false);
                if (hovered)
                    dl->AddRectFilled(tab.Min, tab.Max, ImGui::GetColorU32(ImGuiCol_TabHovered), style.TabRounding, ImDrawFlags_RoundCornersTop);
            }
            const ImRect clip(tab.Min, ImVec2(textRight, tab.Max.y));
            if (named)
                ImGui::RenderTextClipped(ImVec2(tab.Min.x + style.FramePadding.x, tab.Min.y), clip.Max, other->WindowName.c_str(), nullptr, nullptr,
                    ImVec2(0.0f, 0.5f), &clip);
            ImGui::PopStyleColor(tint);
            TintTabLine(other, dl, tab);
            if (named)
                PanelTabButton(other, ImGui::GetID("##panelbutton"), dl, tab, textRight);
            ImGui::PopID();
            DrawPanelIcon(dl, other, ImVec2(tab.Min.x + style.FramePadding.x + StripIconSize * 0.5f + 1.0f, tab.GetCenter().y),
                selected ? IconTint(other) : imui::detail::WithAlpha(IconTint(other), 0.55f));
            x = tab.Max.x + style.ItemInnerSpacing.x;
        }
        if (FullscreenButton(ImGui::GetID("##fullscreen"), bar, 0, _openedFullscreen))
            _openedFullscreen = !_openedFullscreen;
        if (AutoHideButton(ImGui::GetID("##autohide"), bar, 1, true))
            KeepOpen(group);
    }

    // A panel of a folded group: drawn over the dock area while it is opened. While its vertical tabs show in the strip, and
    // now and then after it was folded, it is drawn into a hidden window of the same size, which is how the strip gets them.
    void DrawFoldedPanel(PanelEntry* entry, FoldedGroup& group)
    {
        const ImGuiID dock = group.Node;
        const bool vertical = IsVerticalStrip(group.Side);
        StripTabs& tabs = entry->Strip;
        if (entry->FocusRequest)
        {
            if (_opened == entry)
                _openedFocus = true;
            OpenFolded(entry, false);
        }
        entry->FocusRequest = false;
        entry->DockRequest = false;
        entry->SelectTabFrames = 0;
        entry->TabRevealed = false;
        entry->ExpandKey = 0;
        entry->ExpandTarget = 0;
        tabs.Used = false;
        const bool opened = _opened == entry;
        if (!_stripsShown)
            return;
        ++tabs.Frames;
        const bool probe = vertical && (tabs.Expanded || tabs.Body > 0.0f || StripOf(group.Side).Hover == entry
            || (tabs.Frames < StripProbeFrames && !HasStripTabs(entry) && tabs.Frames % StripProbeInterval < 2));
        if (!opened && !probe)
            return;

        const ImRect rect = OpenedRect(group);
        ImVec2 pos = rect.Min;
        if (opened)
        {
            const float left = _animations ? 1.0f - (std::min)(_openedTime / OpenSlideTime, 1.0f) : 0.0f;
            const float offset = ImTrunc(OpenSlideDistance * left * left * left);
            _openedTime += ImGui::GetIO().DeltaTime;
            switch (group.Side)
            {
            case StripSide::Left: pos.x -= offset; break;
            case StripSide::Right: pos.x += offset; break;
            case StripSide::Bottom: pos.y += offset; break;
            default: pos.y -= offset; break;
            }
        }
        ImGui::SetNextWindowDockID(0, ImGuiCond_Always);
        ImGui::SetNextWindowPos(pos);
        ImGui::SetNextWindowSize(rect.GetSize());
        ImGui::SetNextWindowViewport(ImGui::GetMainViewport()->ID);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
        ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize, 0.0f);
        ImGui::PushStyleColor(ImGuiCol_WindowBg, imui::detail::GapBg);
        ImGui::Begin(entry->WindowName.c_str(), nullptr, ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_NoResize | ImGuiWindowFlags_NoMove
            | ImGuiWindowFlags_NoCollapse | ImGuiWindowFlags_NoDocking | ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse
            | ImGuiWindowFlags_NoBringToFrontOnFocus | ImGuiWindowFlags_NoFocusOnAppearing);
        ImGui::PopStyleColor();
        ImGui::PopStyleVar(2);
        ImGuiWindow* window = ImGui::GetCurrentWindow();
        window->DockId = dock;
        bool open = true;
        if (opened)
        {
            const ImGuiWindow* shell = ImGui::FindWindowByName("MainDockspace");
            ImGuiWindow* strip = ImGui::FindWindowByName(_stripNames[static_cast<int>(group.Side)]);
            const int order = ImGui::FindWindowDisplayIndex(window);
            if (shell && strip && (order < ImGui::FindWindowDisplayIndex(const_cast<ImGuiWindow*>(shell)) || order > ImGui::FindWindowDisplayIndex(strip)))
                ImGui::BringWindowToDisplayBehind(window, strip);
            if (_openedFocus)
                ImGui::FocusWindow(window);
            _openedFocus = false;
            DrawOpenedHeader(entry, group, window, open);
        }
        else
        {
            window->HiddenFramesCannotSkipItems = 1;
            window->Hidden = true;
        }
        const ImVec2 bodyMin(window->Pos.x, window->Pos.y + ImGui::GetFrameHeight());
        const ImVec2 windowMax(window->Pos.x + window->Size.x, window->Pos.y + window->Size.y);
        window->DrawList->AddRectFilled(bodyMin, windowMax, imui::detail::HeaderBg, imui::detail::AreaRounding, ImDrawFlags_RoundCornersBottom);
        ImGui::SetCursorScreenPos(bodyMin);
        tabs.Active = vertical;
        DrawPanelBody(entry);
        tabs.Active = false;
        if (opened)
            DrawTint(entry, ImRect(bodyMin, windowMax));
        if (opened)
            window->DrawList->AddRect(window->Pos, windowMax, imui::detail::FloatBorder);
        ImGui::End();
        if (!open)
        {
            CloseFolded();
            SetOpen(entry, false);
        }
    }

    // The trailing buttons of a dock node's tab bar: fullscreen and auto hide for this node, and on the top-right node of a floating
    // window the expand button of the whole window. Submitted by the node's visible window, after its End.
    void TabBarButtons(ImGuiWindow* window)
    {
        ImGuiDockNode* leaf = window->DockNode;
        ImGuiDockNode* root = ImGui::DockNodeGetRootNode(leaf);
        ImGuiWindow* host = root->HostWindow;
        if (!host || leaf->VisibleWindow != window || leaf->IsNoTabBar())
            return;
        const bool canExpand = !root->IsDockSpace() && leaf == TopRightLeaf(root);
        const bool canFullscreen = CanFullscreen(leaf);
        const bool canFold = FoldSide(leaf) && !IsFullscreen(leaf);
        if (!canExpand && !canFullscreen && !canFold)
            return;
        bool expand = false;
        bool fullscreen = canFullscreen && TabDoubleClicked(window);
        if (ImGui::DockNodeBeginAmendTabBar(leaf))
        {
            const int count = TabBarButtonCount(leaf);
            ImGui::TabItemSpacing("##buttonslot", ImGuiTabItemFlags_Trailing, static_cast<float>(count) * TabButtonSlot());
            const ImRect bar = leaf->TabBar->BarRect;
            if (canExpand)
            {
                const bool expanded = FindExpand(root->ID) != nullptr;
                expand = TabBarButton(ImGui::GetID("##expand"), bar, 0,
                    expanded ? imui::detail::Icon::WinRestore : imui::detail::Icon::WinMaximize, false, expanded ? "Restore Window" : "Expand Window");
            }
            if (canFullscreen && FullscreenButton(ImGui::GetID("##fullscreen"), bar, canExpand ? 1 : 0, IsFullscreen(leaf)))
                fullscreen = true;
            if (canFold && AutoHideButton(ImGui::GetID("##autohide"), bar, count - 1, false))
                RequestFold(leaf);
            ImGui::DockNodeEndAmendTabBar();
        }
        if (expand)
        {
            ToggleExpand(root->ID, host);
            ImGui::ClearActiveID();
            ImGui::FocusWindow(window);
        }
        if (fullscreen)
            ToggleFullscreen(window);
    }

    void ExpandTest(PanelEntry* entry, ImGuiWindow* window);

    void DrawPanel(PanelEntry* entry)
    {
        if (HasFlag(entry->Flags, PanelFlags::FillViewport))
        {
            entry->FocusRequest = false;
            DrawFillViewportPanel(entry);
            return;
        }

        const bool palette = HasFlag(entry->Flags, PanelFlags::Palette);
        if (!palette && imui::detail::HostEditorShell())
            MakeTabButtonRoom(entry);
        std::optional<ImVec2> attachPosition;
        if (palette && entry->Attached && !UpdateAttach(entry, attachPosition))
            return;
        if (entry->DockRequest && !palette && !_folded.empty())
            if (FoldedGroup* group = FindFolded(SlotDockId(entry->Slot)))
                if (ImGuiWindow* window = ImGui::FindWindowByName(entry->WindowName.c_str()); window && window->DockId != group->Node)
                {
                    ImGui::DockContextProcessUndockWindow(GImGui, window);
                    window->DockId = group->Node;
                    entry->FocusRequest = true;
                }
        if (FoldedGroup* group = FoldedGroupOf(entry))
        {
            DrawFoldedPanel(entry, *group);
            return;
        }
        if (!palette && entry->Slot != DockSlot::Floating && (entry->DockRequest || !ImGui::FindWindowByName(entry->WindowName.c_str())))
            if (const ImGuiID dock = SlotDockId(entry->Slot); dock != 0)
                ImGui::SetNextWindowDockID(dock, entry->DockRequest ? ImGuiCond_Always : ImGuiCond_FirstUseEver);
        entry->DockRequest = false;
        const bool quiet = !palette && !entry->FocusRequest && PanelDockId(entry) != 0;
        if (entry->FocusRequest && !imui::detail::_layoutJustReset)
        {
            ImGui::SetNextWindowFocus();
            entry->FocusRequest = false;
            CloseFolded();
            for (PanelEntry* other : _panels)
                if (other->Slot == entry->Slot)
                    other->SelectTabFrames = 0;
        }

        const bool shellStyle = imui::detail::HostEditorShell();
        const ImGuiWindow* existing = ImGui::FindWindowByName(entry->WindowName.c_str());
        const bool lone = shellStyle && !palette && IsLoneDocked(existing) && !IsFullscreen(existing->DockNode);
        if (!lone)
            entry->TabRevealed = false;
        if (shellStyle && !palette)
        {
            ImGuiWindowClass windowClass;
            windowClass.DockNodeFlagsOverrideSet = ImGuiDockNodeFlags_NoWindowMenuButton | ImGuiDockNodeFlags_NoCloseButton
                | (lone ? static_cast<ImGuiDockNodeFlags>(ImGuiDockNodeFlags_NoTabBar) : ImGuiDockNodeFlags_None);
            ImGui::SetNextWindowClass(&windowClass);
        }
        const float frameAlpha = palette ? (std::clamp)(entry->FrameAlpha, 0.0f, 1.0f) : 1.0f;
        int framePushes = 0;
        if (shellStyle || frameAlpha < 1.0f)
        {
            const ImU32 bg = shellStyle ? imui::detail::GapBg : ImGui::GetColorU32(ImGuiCol_WindowBg);
            ImGui::PushStyleColor(ImGuiCol_WindowBg, ScaleAlpha(bg, frameAlpha));
            ++framePushes;
        }
        if (frameAlpha < 1.0f)
        {
            for (ImGuiCol col : { ImGuiCol_ResizeGrip, ImGuiCol_ResizeGripHovered, ImGuiCol_ResizeGripActive })
                ImGui::PushStyleColor(col, ScaleAlpha(ImGui::GetColorU32(col), frameAlpha));
            framePushes += 3;
        }
        const Rect& initial = entry->InitialRect;
        if (initial.Width() > 0.0f && initial.Height() > 0.0f)
        {
            const ImVec2 origin = ImGui::GetMainViewport()->Pos;
            ImGui::SetNextWindowPos(ImVec2(origin.x + initial.min.x, origin.y + initial.min.y), ImGuiCond_FirstUseEver);
            ImGui::SetNextWindowSize(ImVec2(initial.Width(), initial.Height()), ImGuiCond_FirstUseEver);
        }
        else
        {
            ImGui::SetNextWindowSize(ImVec2(420.0f, 320.0f), ImGuiCond_FirstUseEver);
        }
        if (entry->SizeRequest.x > 0.0f && entry->SizeRequest.y > 0.0f)
        {
            ImGui::SetNextWindowSize(ImVec2(entry->SizeRequest.x, entry->SizeRequest.y), ImGuiCond_Always);
            entry->SizeRequest = Vec2();
        }
        if (attachPosition)
        {
            ImGui::SetNextWindowPos(*attachPosition, ImGuiCond_Always);
            if (const ImGuiWindow* target = ImGui::FindWindowByName(entry->AttachTarget->WindowName.c_str()); target && target->Viewport)
                ImGui::SetNextWindowViewport(target->Viewport->ID);
        }
        if (entry->HasSizeLimits)
            ImGui::SetNextWindowSizeConstraints(ImVec2(entry->MinSize.x, entry->MinSize.y),
                ImVec2(entry->MaxSize.x > 0.0f ? entry->MaxSize.x : FLT_MAX, entry->MaxSize.y > 0.0f ? entry->MaxSize.y : FLT_MAX));
        const float edge = palette || lone ? LoneEdge : 0.0f;
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(edge, edge));
        ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize, palette || lone ? 0.0f : ImGui::GetStyle().WindowBorderSize);

        const bool expandable = shellStyle && !palette;
        if (expandable && entry->ExpandKey != 0)
            if (ImGuiWindow* target = ImGui::FindWindowByID(entry->ExpandTarget))
                UpdateExpand(entry->ExpandKey, target);

        bool open = true;
        ImGuiWindowFlags windowFlags = ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse | ImGuiWindowFlags_NoCollapse;
        if (palette)
            windowFlags |= ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_NoDocking;
        if (quiet)
            windowFlags |= ImGuiWindowFlags_NoFocusOnAppearing;
        const bool iconTab = shellStyle && !palette && ShowsIconTab(entry, existing);
        const int tint = shellStyle && !palette ? PushTabTint(entry) : 0;
        const bool visible = ImGui::Begin(iconTab ? IconTabName(entry).c_str() : entry->WindowName.c_str(), palette || iconTab ? nullptr : &open, windowFlags);
        ImGui::PopStyleColor(tint);
        ImGui::PopStyleVar(2);
        ImGui::PopStyleColor(framePushes);
        if (!palette && entry->PanelIcon > imui::Icon::None && entry->PanelIcon < imui::Icon::Count)
            imui::detail::DrawPanelTabIcon(static_cast<imui::detail::Icon>(entry->PanelIcon), IconTint(entry));
        if (iconTab)
            IconTabTooltip(entry, ImGui::GetCurrentWindow());
        OpenTabOnDrag(entry, ImGui::GetCurrentWindow());
        if (entry->SelectTabFrames > 0)
        {
            const ImGuiWindow* window = ImGui::GetCurrentWindow();
            if (window->DockNode && window->DockNode->TabBar)
            {
                window->DockNode->TabBar->NextSelectedTabId = window->TabId;
                --entry->SelectTabFrames;
            }
        }

        if (visible)
        {
            if (palette)
            {
                const ImGuiWindow* window = ImGui::GetCurrentWindow();
                ImDrawList* dl = ImGui::GetWindowDrawList();
                const ImVec2 lo = window->Pos;
                const ImVec2 hi(window->Pos.x + window->Size.x, window->Pos.y + window->Size.y);
                if (frameAlpha > 0.0f)
                {
                    dl->AddRectFilled(lo, hi, ScaleAlpha(imui::detail::PanelHeaderBg, frameAlpha));
                    dl->AddRect(lo, hi, ScaleAlpha(imui::detail::Outline, frameAlpha));
                    dl->AddRect(ImVec2(lo.x + 1.0f, lo.y + 1.0f), ImVec2(hi.x - 1.0f, hi.y - 1.0f), ScaleAlpha(imui::detail::FloatBorder, frameAlpha));
                }
            }
            ImGuiWindow* window = ImGui::GetCurrentWindow();
            const bool noTabBar = shellStyle && !palette && window->DockNode && window->DockNode->IsNoTabBar();
            LoneFrame frame;
            if (noTabBar)
            {
                frame = DrawLoneFrame(entry, window);
            }
            else if (shellStyle && !palette)
            {
                ImGui::GetWindowDrawList()->AddRectFilled(window->InnerRect.Min, window->InnerRect.Max, imui::detail::HeaderBg,
                    imui::detail::AreaRounding, ImDrawFlags_RoundCornersBottom);
            }
            DrawPanelBody(entry);
            if (shellStyle && !palette)
                DrawTint(entry, noTabBar ? window->Rect() : window->InnerRect);
            if (noTabBar)
                DrawRevealTab(entry, window, frame, open);
        }
        ImGuiWindow* window = ImGui::GetCurrentWindow();
        if (expandable && !window->DockIsActive && !window->Collapsed)
        {
            DecorateTitleBar(entry, window);
            TitleBarExpandButton(window);
        }
        ImGui::End();

        entry->ExpandKey = 0;
        entry->ExpandTarget = 0;
        if (expandable && !window->DockIsActive && !window->Collapsed)
        {
            entry->ExpandKey = window->ID;
            entry->ExpandTarget = window->ID;
        }
        else if (expandable && window->DockNode)
        {
            ImGuiDockNode* root = ImGui::DockNodeGetRootNode(window->DockNode);
            if (root && !root->IsDockSpace() && root->HostWindow && TopRightLeaf(root) == window->DockNode
                && window->DockNode->VisibleWindow == window)
            {
                entry->ExpandKey = root->ID;
                entry->ExpandTarget = root->HostWindow->ID;
            }
            TabBarButtons(window);
            DecorateTab(entry, window, iconTab);
        }
        if (expandable)
            ExpandTest(entry, window);

        if (!open)
            SetOpen(entry, false);
    }

    // XG_UI_TEST_FLOAT_EXPAND=<title>[:undocknode][:group=<title>[:right]][:restore]: at frame 30 undocks the panel's
    // dock node as the lone-panel grip does, at 60 docks the group panel into the panel's floating window (as a tab, or
    // split to the right), at 90 presses its expand button, at 150 restores.
    void ExpandTest(PanelEntry* entry, ImGuiWindow* window)
    {
        static std::string _spec = [] {
            char value[256] = {};
            return xg::GetEnv("XG_UI_TEST_FLOAT_EXPAND", value, sizeof(value)) ? std::string(value) : std::string();
        }();
        if (_spec.empty())
            return;
        const size_t colon = _spec.find(':');
        if (entry->Title != _spec.substr(0, colon))
            return;
        const std::string options = colon == std::string::npos ? std::string() : _spec.substr(colon);
        const int frame = ImGui::GetFrameCount();
        ImGuiDockNode* root = window->DockIsActive && window->DockNode ? ImGui::DockNodeGetRootNode(window->DockNode) : nullptr;
        const ImGuiID key = root ? root->ID : window->ID;
        ImGuiWindow* target = root ? root->HostWindow : window;
        if (frame == 30 && options.find(":undocknode") != std::string::npos && window->DockNode)
            ImGui::DockContextQueueUndockNode(GImGui, window->DockNode);
        if (frame == 60)
        {
            const size_t group = options.find(":group=");
            if (group != std::string::npos)
            {
                const std::string rest = options.substr(group + 7);
                const std::string title = rest.substr(0, rest.find(':'));
                for (PanelEntry* other : _panels)
                    if (other->Title == title)
                        if (ImGuiWindow* payload = ImGui::FindWindowByName(other->WindowName.c_str()))
                            ImGui::DockContextQueueDock(GImGui, window, nullptr, payload,
                                options.find(":right") != std::string::npos ? ImGuiDir_Right : ImGuiDir_None, 0.5f, false);
            }
        }
        const bool press = frame == 90 || (frame == 150 && options.find(":restore") != std::string::npos);
        if (press && target)
        {
            ToggleExpand(key, target);
            std::printf("[Debug] Panel expand %s: %s (%.0f,%.0f %.0fx%.0f)\n", entry->Title.c_str(), FindExpand(key) ? "on" : "off",
                target->Pos.x, target->Pos.y, target->SizeFull.x, target->SizeFull.y);
            std::fflush(stdout);
        }
    }

    void SplitMenuPath(const char* path, std::string& top, std::string& rest)
    {
        const std::string full = path ? path : "";
        const size_t slash = full.find('/');
        if (slash == std::string::npos)
        {
            top = "Window";
            rest = full;
        }
        else
        {
            top = full.substr(0, slash);
            rest = full.substr(slash + 1);
        }
    }

    void DrawMenuPath(const std::string& path, const char* shortcut, bool* selected, bool& activated)
    {
        const size_t slash = path.find('/');
        if (slash == std::string::npos)
        {
            if (ImGui::MenuItem(path.c_str(), shortcut, selected))
                activated = true;
            return;
        }
        if (ImGui::BeginMenu(path.substr(0, slash).c_str()))
        {
            DrawMenuPath(path.substr(slash + 1), shortcut, selected, activated);
            ImGui::EndMenu();
        }
    }
}

namespace xg::imui::detail
{
    void DrawRegisteredPanels()
    {
        _drawing = true;
        if (_stripsShown)
        {
            CloseFoldedOnClickOutside();
            FoldOnDragOut();
            for (int side = 0; side < static_cast<int>(StripSide::Count); ++side)
                DrawPanelStrip(static_cast<StripSide>(side));
        }
        for (size_t i = 0; i < _panels.size(); ++i)
        {
            PanelEntry* entry = _panels[i];
            if (!entry->Removed && entry->Open)
                DrawPanel(entry);
        }
        DrawPalettesInPanels();
        PruneExpand();
        ShowFocusedPanel();
        _drawing = false;
        FlushRemoved();
    }

    void DrawFloatingBorders()
    {
        const auto isDrawn = [](const ImGuiWindow* window) { return window->Active && !window->Hidden; };
        const auto drawBorder = [&isDrawn](ImGuiWindow* root) {
            ImGuiWindow* top = root;
            for (bool found = true; found;)
            {
                found = false;
                for (int i = top->DC.ChildWindows.Size - 1; i >= 0 && !found; --i)
                    if (ImGuiWindow* child = top->DC.ChildWindows[i]; isDrawn(child) && !(child->Flags & ImGuiWindowFlags_Popup))
                    {
                        top = child;
                        found = true;
                    }
            }
            const ImVec2 corner(root->Pos.x + root->Size.x, root->Pos.y + root->Size.y);
            top->DrawList->PushClipRect(root->Pos, corner);
            top->DrawList->AddRect(root->Pos, corner, imui::detail::FloatBorder, root->WindowRounding);
            top->DrawList->PopClipRect();
        };

        for (ImGuiWindow* window : GImGui->Windows)
        {
            const bool group = (window->Flags & ImGuiWindowFlags_DockNodeHost) && !(window->Flags & ImGuiWindowFlags_ChildWindow);
            if (isDrawn(window) && (group || (window->Flags & ImGuiWindowFlags_Modal)))
                drawBorder(window);
        }
        for (const PanelEntry* entry : _panels)
        {
            if (HasFlag(entry->Flags, PanelFlags::Palette) || HasFlag(entry->Flags, PanelFlags::FillViewport))
                continue;
            ImGuiWindow* window = ImGui::FindWindowByName(entry->WindowName.c_str());
            if (window && isDrawn(window) && window->RootWindowDockTree == window && !(window->Flags & ImGuiWindowFlags_NoTitleBar))
                drawBorder(window);
        }
    }

    void PrepareFullscreen()
    {
        const bool redocking = GImGui->DockContext.Requests.Size > 0 || GImGui->DockContext.WantFullRebuild;
        std::erase_if(_fullscreen, [redocking](const FullscreenState& state) {
            ImGuiDockNode* node = ImGui::DockBuilderGetNode(state.Node);
            if (!node || !node->IsLeafNode() || node->IsRootNode() || !KeepsWindow(node, true))
                return true;
            if (!redocking)
                return false;
            node->Size = state.RestoreSize;
            for (ImGuiWindow* window : node->Windows)
                window->Size = window->SizeFull = state.RestoreSize;
            return true;
        });
    }

    void HideBehindFullscreen(bool mainDockspace)
    {
        for (const FullscreenState& state : _fullscreen)
        {
            ImGuiDockNode* node = ImGui::DockBuilderGetNode(state.Node);
            ImGuiDockNode* root = node ? ImGui::DockNodeGetRootNode(node) : nullptr;
            if (!root || root == node || root->IsDockSpace() != mainDockspace || !KeepsWindow(node, !mainDockspace))
                continue;
            HiddenTree& tree = _hiddenTrees.emplace_back();
            tree.Root = root;
            tree.CentralNode = root->CentralNode;
            HideLeaves(root, node, tree);
        }
    }

    void RestoreBehindFullscreen()
    {
        for (HiddenTree& tree : _hiddenTrees)
        {
            for (HiddenNode& hidden : tree.Nodes)
            {
                hidden.Node->Windows.swap(hidden.Windows);
                hidden.Node->VisibleWindow = nullptr;
                if (hidden.Central)
                    hidden.Node->SetLocalFlags(hidden.Node->LocalFlags | ImGuiDockNodeFlags_CentralNode);
            }
            tree.Root->CentralNode = tree.CentralNode;
        }
        _hiddenTrees.clear();
    }

    void LeaveFullscreen()
    {
        _fullscreen.clear();
    }

    void ReservePanelStrips(ImVec2& pos, ImVec2& size)
    {
        for (PanelStrip& strip : _strips)
            strip.Items.clear();
        _stripsShown = false;
        _dockArea = ImRect(pos, ImVec2(pos.x + size.x, pos.y + size.y));
        ApplyFoldRequests();
        RefreshFolded();
        if (_folded.empty())
            return;
        if (ImGuiDockNode* root = ImGui::DockBuilderGetNode(_mainDockspace); root && FullscreenIn(root))
        {
            const bool wanted = std::any_of(_panels.begin(), _panels.end(), [](const PanelEntry* entry) {
                return !entry->Removed && entry->Open && entry->FocusRequest && FoldedGroupOf(entry);
            });
            if (!wanted)
            {
                CloseFolded();
                return;
            }
            DropFullscreen(root);
        }
        _stripsShown = true;
        for (const FoldedGroup& group : _folded)
        {
            std::vector<PanelEntry*> items;
            for (PanelEntry* entry : _panels)
                if (!entry->Removed && entry->Open && PanelDockId(entry) == group.Node)
                    items.push_back(entry);
            std::stable_sort(items.begin(), items.end(), [](const PanelEntry* a, const PanelEntry* b) { return PanelDockOrder(a) < PanelDockOrder(b); });
            std::vector<PanelEntry*>& target = StripOf(group.Side).Items;
            target.insert(target.end(), items.begin(), items.end());
        }
        const auto extent = [](StripSide side, float value) { return StripOf(side).Items.empty() ? 0.0f : value; };
        const ImRect all(pos, ImVec2(pos.x + size.x, pos.y + size.y));
        const float left = extent(StripSide::Left, StripWidth), right = extent(StripSide::Right, StripWidth);
        const float top = extent(StripSide::Top, StripRowHeight), bottom = extent(StripSide::Bottom, StripRowHeight);
        const auto gap = [](float value) { return value > 0.0f ? value + 2.0f : 0.0f; };
        StripOf(StripSide::Left).Rect = ImRect(all.Min, ImVec2(all.Min.x + left, all.Max.y));
        StripOf(StripSide::Right).Rect = ImRect(ImVec2(all.Max.x - right, all.Min.y), all.Max);
        StripOf(StripSide::Top).Rect = ImRect(ImVec2(all.Min.x + gap(left), all.Min.y), ImVec2(all.Max.x - gap(right), all.Min.y + top));
        StripOf(StripSide::Bottom).Rect = ImRect(ImVec2(all.Min.x + gap(left), all.Max.y - bottom), ImVec2(all.Max.x - gap(right), all.Max.y));
        _stripArea = ImRect(ImVec2(all.Min.x + left, all.Min.y + top), ImVec2(all.Max.x - right, all.Max.y - bottom));
        pos = ImVec2(all.Min.x + gap(left), all.Min.y + gap(top));
        size = ImVec2((std::max)(all.Max.x - gap(right) - pos.x, 1.0f), (std::max)(all.Max.y - gap(bottom) - pos.y, 1.0f));
    }

    void LeaveAutoHide()
    {
        ClearFolded(nullptr, nullptr);
    }

    void RegisterPanelSettings()
    {
        ImGuiSettingsHandler handler;
        handler.TypeName = "AutoHide";
        handler.TypeHash = ImHashStr("AutoHide");
        handler.ClearAllFn = ClearFolded;
        handler.ReadInitFn = ClearFolded;
        handler.ReadOpenFn = ReadFoldedOpen;
        handler.ReadLineFn = ReadFoldedLine;
        handler.WriteAllFn = WriteFolded;
        ImGui::AddSettingsHandler(&handler);
    }

    void DockRegisteredPanels(ImGuiID center, ImGuiID left, ImGuiID right, ImGuiID bottom)
    {
        _dockIds[static_cast<int>(DockSlot::Center)] = center;
        _dockIds[static_cast<int>(DockSlot::Left)] = left;
        _dockIds[static_cast<int>(DockSlot::Right)] = right;
        _dockIds[static_cast<int>(DockSlot::Bottom)] = bottom;
        bool slotHasTab[static_cast<int>(DockSlot::Bottom) + 1] = {};
        for (PanelEntry* entry : _panels)
        {
            if (entry->Removed || entry->Slot == DockSlot::Floating)
                continue;
            const int slot = static_cast<int>(entry->Slot);
            ImGui::DockBuilderDockWindow(entry->WindowName.c_str(), _dockIds[slot]);
            if (entry->Open && !slotHasTab[slot])
            {
                slotHasTab[slot] = true;
                entry->SelectTabFrames = 3;
                entry->FocusRequest = entry->FocusRequest || entry->Slot == DockSlot::Center;
            }
        }
    }

    void SetDefaultDockSpace(ImGuiID id)
    {
        for (ImGuiID& dock : _dockIds)
            dock = id;
        _dockIds[static_cast<int>(DockSlot::Floating)] = 0;
    }

    void DrawRegisteredPanelsMenu()
    {
        bool separated = false;
        for (PanelEntry* entry : _panels)
        {
            if (entry->Removed)
                continue;
            if (!separated)
            {
                ImGui::Separator();
                separated = true;
            }
            const std::string path = entry->MenuPath.empty() ? entry->Title.substr(0, entry->Title.find("###")) : entry->MenuPath;
            bool open = entry->Open;
            bool activated = false;
            DrawMenuPath(path, nullptr, &open, activated);
            if (activated)
            {
                SetOpen(entry, true);
                entry->FocusRequest = true;
            }
        }
    }

    bool HasRegisteredMenuItems(const char* topLevel)
    {
        return std::any_of(_menuItems.begin(), _menuItems.end(), [&](const MenuItemEntry* item) { return !item->Removed && item->TopLevel == topLevel; });
    }

    bool HasShellToolbar()
    {
        return _shellBars[static_cast<int>(ShellBar::Toolbar)].Callback != nullptr;
    }

    void DrawShellToolbar()
    {
        DrawShellBar(ShellBar::Toolbar);
    }

    void DrawShellStatusBar()
    {
        DrawShellBar(ShellBar::StatusBar);
    }

    void DrawRegisteredMenuItems(const char* topLevel, bool separate)
    {
        bool separated = !separate;
        for (size_t i = 0; i < _menuItems.size(); ++i)
        {
            MenuItemEntry* item = _menuItems[i];
            if (item->Removed || item->TopLevel != topLevel)
                continue;
            if (!separated)
            {
                ImGui::Separator();
                separated = true;
            }
            bool activated = false;
            DrawMenuPath(item->SubPath, item->Shortcut.empty() ? nullptr : item->Shortcut.c_str(), nullptr, activated);
            if (activated && item->Callback)
                item->Callback(item->User);
        }
    }

    void DrawExtraTopLevelMenus(const char* const* builtIn, int builtInCount)
    {
        std::vector<std::string> extra;
        for (MenuItemEntry* item : _menuItems)
        {
            if (item->Removed)
                continue;
            const bool isBuiltIn = std::any_of(builtIn, builtIn + builtInCount, [&](const char* name) { return item->TopLevel == name; });
            if (!isBuiltIn && std::find(extra.begin(), extra.end(), item->TopLevel) == extra.end())
                extra.push_back(item->TopLevel);
        }
        for (const std::string& top : extra)
        {
            if (ImGui::BeginMenu(top.c_str()))
            {
                DrawRegisteredMenuItems(top.c_str(), false);
                ImGui::EndMenu();
            }
        }
    }

    void ReleaseUserTextures()
    {
        UIRenderTarget* target = HostRenderTarget();
        for (TextureEntry* texture : _textures)
        {
            if (texture->Data)
            {
                const uint64_t id = static_cast<uint64_t>(texture->Data->GetTexID());
                if (id != 0 && target)
                    target->DestroyUITexture(id);
                ImGui::UnregisterUserTexture(texture->Data);
                IM_DELETE(texture->Data);
                texture->Data = nullptr;
            }
        }
    }
}

namespace xg
{
    // ------------------------------------------------------------
    // Panels and menus
    // ------------------------------------------------------------
    XG_MODULE_EXPORT imui::PanelHandle XG_ImUIRegisterPanel(const imui::PanelDesc* desc)
    {
        if (!desc || desc->Size < offsetof(imui::PanelDesc, InitialRect) || !desc->Title || !desc->Title[0])
            return nullptr;

        auto* entry = new imui::PanelEntry();
        entry->Title = desc->Title;
        entry->WindowName = imui::detail::PanelWindowName(desc->Title, desc->PanelIcon != imui::Icon::None
            && !HasFlag(desc->Flags, imui::PanelFlags::FillViewport) && !HasFlag(desc->Flags, imui::PanelFlags::Palette));
        entry->MenuPath = desc->MenuPath ? desc->MenuPath : "";
        entry->Slot = (desc->Slot >= imui::DockSlot::Floating && desc->Slot <= imui::DockSlot::Bottom) ? desc->Slot : imui::DockSlot::Floating;
        entry->PanelIcon = desc->PanelIcon;
        entry->Flags = desc->Flags;
        entry->OnGUI = desc->OnGUI;
        entry->OnOpen = desc->OnOpen;
        entry->OnClose = desc->OnClose;
        entry->User = desc->User;
        if (desc->Size >= offsetof(imui::PanelDesc, InitialRect) + sizeof(Rect))
            entry->InitialRect = interop::Load(&desc->InitialRect);
        entry->Open = !HasFlag(desc->Flags, imui::PanelFlags::StartClosed);
        _panels.push_back(entry);

        if (entry->Open && entry->OnOpen)
            entry->OnOpen(entry->User);
        return entry;
    }

    XG_MODULE_EXPORT void XG_ImUIUnregisterPanel(imui::PanelHandle panel)
    {
        if (!IsRegistered(panel) || panel->Removed)
            return;
        panel->Removed = true;
        if (!_drawing)
            FlushRemoved();
    }

    XG_MODULE_EXPORT void XG_ImUIOpenPanel(imui::PanelHandle panel)
    {
        if (IsRegistered(panel))
            SetOpen(panel, true);
    }

    XG_MODULE_EXPORT void XG_ImUIClosePanel(imui::PanelHandle panel)
    {
        if (IsRegistered(panel))
            SetOpen(panel, false);
    }

    XG_MODULE_EXPORT bool XG_ImUIIsPanelOpen(imui::PanelHandle panel)
    {
        return IsRegistered(panel) && !panel->Removed && panel->Open;
    }

    XG_MODULE_EXPORT void XG_ImUIFocusPanel(imui::PanelHandle panel)
    {
        if (!IsRegistered(panel))
            return;
        SetOpen(panel, true);
        panel->FocusRequest = true;
    }

    XG_MODULE_EXPORT bool XG_ImUIIsPanelFullscreen(imui::PanelHandle panel)
    {
        if (!IsRegistered(panel) || !panel->Open || !ImGui::GetCurrentContext())
            return false;
        if (FoldedGroupOf(panel))
            return _opened == panel && _openedFullscreen;
        const ImGuiWindow* window = ImGui::FindWindowByName(panel->WindowName.c_str());
        return window && IsFullscreen(window->DockNode);
    }

    XG_MODULE_EXPORT bool XG_ImUISetPanelFullscreen(imui::PanelHandle panel, bool fullscreen)
    {
        if (!IsRegistered(panel) || !panel->Open || !ImGui::GetCurrentContext() || !imui::detail::HostEditorShell())
            return false;
        if (FoldedGroupOf(panel))
        {
            if (_opened == panel)
                _openedFullscreen = fullscreen;
        }
        else if (XG_ImUIIsPanelFullscreen(panel) != fullscreen)
            ToggleFullscreen(ImGui::FindWindowByName(panel->WindowName.c_str()));
        return XG_ImUIIsPanelFullscreen(panel);
    }

    XG_MODULE_EXPORT bool XG_ImUIGetPanelPlace(imui::PanelHandle panel, imui::PanelPlace* place)
    {
        if (!place || place->Size < sizeof(imui::PanelPlace) || !IsRegistered(panel) || !ImGui::GetCurrentContext())
            return false;
        const ImGuiViewport* viewport = ImGui::GetMainViewport();
        const auto local = [viewport](const ImVec2& min, const ImVec2& max) {
            return Rect(Vec2(min.x - viewport->Pos.x, min.y - viewport->Pos.y), Vec2(max.x - viewport->Pos.x, max.y - viewport->Pos.y));
        };
        place->Docked = 0;
        place->Content = Rect();
        place->Fullscreen = Rect();
        place->Viewport = Vec2(viewport->Size.x, viewport->Size.y);
        place->Shown = nullptr;
        const ImGuiWindow* window = ImGui::FindWindowByName(panel->WindowName.c_str());
        if (!window)
            return false;
        ImGuiDockNode* node = window->DockNode;
        if (!panel->Open || !node)
            return true;
        const ImGuiWindow* shown = node->VisibleWindow;
        if (shown)
            for (PanelEntry* entry : _panels)
                if (!entry->Removed && ImHashStr(entry->WindowName.c_str()) == shown->ID)
                    place->Shown = entry;
        if (ImGui::DockNodeGetRootNode(node)->ID != imui::detail::_mainDockspace)
            return true;
        const float tabs = node->TabBar ? node->TabBar->BarRect.GetHeight() : ImGui::GetFrameHeight();
        place->Docked = 1;
        place->Content = local(ImVec2(node->Pos.x, node->Pos.y + tabs), ImVec2(node->Pos.x + node->Size.x, node->Pos.y + node->Size.y));
        place->Fullscreen = local(ImVec2(_dockArea.Min.x, _dockArea.Min.y + tabs), _dockArea.Max);
        if (shown)
            place->Content = local(shown->InnerRect.Min, shown->InnerRect.Max);
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUIDrawOverlayTexture(uint64_t textureId, const Rect* rect, const Vec2* uv0, const Vec2* uv1, Color32 outline)
    {
        if (textureId == 0 || !rect || !uv0 || !uv1 || !ImGui::GetCurrentContext())
            return;
        ImGuiViewport* viewport = ImGui::GetMainViewport();
        const Rect r = LoadRect(rect);
        const ImVec2 lo(viewport->Pos.x + r.min.x, viewport->Pos.y + r.min.y), hi(viewport->Pos.x + r.max.x, viewport->Pos.y + r.max.y);
        ImDrawList* draw = ImGui::GetForegroundDrawList(viewport);
        draw->AddImage(ImTextureRef(static_cast<ImTextureID>(textureId)), lo, hi, ToImVec2(LoadVec2(uv0)), ToImVec2(LoadVec2(uv1)));
        if (const ImU32 color = ToImU32(outline); (color & IM_COL32_A_MASK) != 0)
            draw->AddRect(lo, hi, color);
    }

    XG_MODULE_EXPORT void XG_ImUIDockPanel(imui::PanelHandle panel)
    {
        if (!IsRegistered(panel))
            return;
        SetOpen(panel, true);
        panel->DockRequest = true;
    }

    XG_MODULE_EXPORT void XG_ImUIRequestRepaint(imui::PanelHandle)
    {
    }

    XG_MODULE_EXPORT void XG_ImUISetPanelSizeLimits(imui::PanelHandle panel, const Vec2* minSize, const Vec2* maxSize)
    {
        if (!IsRegistered(panel))
            return;
        panel->MinSize = minSize ? interop::Load(minSize) : Vec2();
        panel->MaxSize = maxSize ? interop::Load(maxSize) : Vec2();
        panel->HasSizeLimits = panel->MinSize.x > 0.0f || panel->MinSize.y > 0.0f || panel->MaxSize.x > 0.0f || panel->MaxSize.y > 0.0f;
    }

    XG_MODULE_EXPORT void XG_ImUISetPanelFrameAlpha(imui::PanelHandle panel, float alpha)
    {
        if (panel)
            panel->FrameAlpha = alpha;
    }

    XG_MODULE_EXPORT void XG_ImUISetPanelTabButton(imui::PanelHandle panel, imui::Icon icon, bool on, const char* tooltip)
    {
        if (!IsRegistered(panel))
            return;
        panel->TabButton = icon > imui::Icon::None && icon < imui::Icon::Count ? icon : imui::Icon::None;
        panel->TabButtonOn = on;
        panel->TabButtonTip = tooltip ? tooltip : "";
    }

    XG_MODULE_EXPORT bool XG_ImUITakePanelTabButton(imui::PanelHandle panel)
    {
        if (!IsRegistered(panel) || !panel->TabButtonPressed)
            return false;
        panel->TabButtonPressed = false;
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUISetPanelTint(imui::PanelHandle panel, Color32 color)
    {
        if (IsRegistered(panel))
            panel->Tint = color.a == 0 ? 0 : ToImU32(color);
    }

    XG_MODULE_EXPORT void XG_ImUISetPanelAttach(imui::PanelHandle panel, const imui::PanelAttach* attach)
    {
        if (!panel)
            return;
        panel->WasMoving = false;
        if (!attach)
        {
            panel->Attached = false;
            panel->AttachPick = false;
            panel->AttachTarget = nullptr;
            return;
        }
        const imui::PanelAttach value = interop::Load(attach);
        if (value.Size < sizeof(imui::PanelAttach))
            return;
        panel->Attached = true;
        panel->AttachPick = value.Target == nullptr;
        panel->AttachTarget = value.Target;
        panel->AttachCorner = value.Corner;
        panel->AttachOffset = value.Offset;
    }

    XG_MODULE_EXPORT bool XG_ImUIGetPanelAttach(imui::PanelHandle panel, imui::PanelAttach* attach)
    {
        if (!panel || !panel->Attached || panel->AttachPick || !PanelLive(panel->AttachTarget))
            return false;
        if (attach)
        {
            const imui::PanelAttach current = interop::Load(attach);
            if (current.Size < sizeof(imui::PanelAttach))
                return false;
            imui::PanelAttach value;
            value.Corner = panel->AttachCorner;
            value.Target = panel->AttachTarget;
            value.Offset = panel->AttachOffset;
            interop::Store(attach, value);
        }
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUISetPanelSize(imui::PanelHandle panel, const Vec2* size)
    {
        if (IsRegistered(panel) && size)
            panel->SizeRequest = interop::Load(size);
    }

    XG_MODULE_EXPORT imui::MenuItemHandle XG_ImUIRegisterMenuItem(const char* path, const char* shortcut, imui::MenuFn callback, void* user)
    {
        if (!path || !path[0] || !callback)
            return nullptr;
        auto* item = new imui::MenuItemEntry();
        SplitMenuPath(path, item->TopLevel, item->SubPath);
        item->Shortcut = shortcut ? shortcut : "";
        item->Callback = callback;
        item->User = user;
        _menuItems.push_back(item);
        return item;
    }

    XG_MODULE_EXPORT void XG_ImUIUnregisterMenuItem(imui::MenuItemHandle item)
    {
        auto it = std::find(_menuItems.begin(), _menuItems.end(), item);
        if (it == _menuItems.end() || item->Removed)
            return;
        item->Removed = true;
        if (!InFrame())
            FlushRemoved();
    }

    XG_MODULE_EXPORT void XG_ImUISetShellBar(imui::ShellBar bar, imui::PanelGUIFn callback, void* user)
    {
        if (bar != imui::ShellBar::Toolbar && bar != imui::ShellBar::StatusBar)
            return;
        _shellBars[static_cast<int>(bar)] = { callback, callback ? user : nullptr };
    }

    XG_MODULE_EXPORT void XG_ImUISetDockOutline(Color32 color)
    {
        imui::detail::_dockOutline = ToImU32(color);
    }

    XG_MODULE_EXPORT void XG_ImUISetLonePanelGrip(bool enabled)
    {
        _lonePanelGrip = enabled;
    }

    XG_MODULE_EXPORT void XG_ImUISetIconTints(bool enabled)
    {
        imui::detail::_iconTints = enabled;
    }

    XG_MODULE_EXPORT void XG_ImUISetAnimations(bool enabled)
    {
        _animations = enabled;
    }

    XG_MODULE_EXPORT bool XG_ImUIAreAnimationsEnabled()
    {
        return _animations;
    }

    XG_MODULE_EXPORT void XG_ImUISetItemDrag(bool dragging)
    {
        _itemDrag = dragging;
    }

    XG_MODULE_EXPORT bool XG_ImUIIsItemDragOverTab()
    {
        return _itemDrag && GImGui && _dragTabFrame >= ImGui::GetFrameCount() - 1;
    }

    XG_MODULE_EXPORT void XG_ImUIResetLayout()
    {
        imui::detail::_resetLayout = true;
    }

    // The window and docking layout as ImGui's ini text, for hosts that keep it in their own file. Writes up to capacity
    // bytes (with a terminating zero) and returns the full length; clears the dirty flag once the whole text fits.
    XG_MODULE_EXPORT int32_t XG_ImUIGetLayoutText(char* buffer, int32_t capacity)
    {
        if (!ImGui::GetCurrentContext())
            return 0;
        size_t size = 0;
        const char* text = ImGui::SaveIniSettingsToMemory(&size);
        if (buffer && capacity > 0)
        {
            const size_t count = (std::min)(size, static_cast<size_t>(capacity - 1));
            std::memcpy(buffer, text, count);
            buffer[count] = '\0';
            if (count == size)
                ImGui::GetIO().WantSaveIniSettings = false;
        }
        return static_cast<int32_t>(size);
    }

    // Loads a layout saved with XG_ImUIGetLayoutText and keeps it instead of the default dock layout on start.
    XG_MODULE_EXPORT void XG_ImUISetLayoutText(const char* text)
    {
        if (!ImGui::GetCurrentContext() || !text || !*text)
            return;
        imui::detail::LeaveFullscreen();
        ImGui::LoadIniSettingsFromMemory(text);
        imui::detail::_resetLayout = false;
    }

    // True when the layout changed since it was last read (windows moved, docked, resized).
    XG_MODULE_EXPORT bool XG_ImUIIsLayoutDirty()
    {
        return ImGui::GetCurrentContext() && ImGui::GetIO().WantSaveIniSettings;
    }

    // ------------------------------------------------------------
    // Identity
    // ------------------------------------------------------------
    XG_MODULE_EXPORT void XG_ImUIPushID(imui::Context* ctx, const char* id)
    {
        if (ctx)
            ImGui::PushID(id ? id : "");
    }

    XG_MODULE_EXPORT void XG_ImUIPushIDPtr(imui::Context* ctx, const void* id)
    {
        if (ctx)
            ImGui::PushID(id);
    }

    XG_MODULE_EXPORT void XG_ImUIPushIDInt(imui::Context* ctx, int id)
    {
        if (ctx)
            ImGui::PushID(id);
    }

    XG_MODULE_EXPORT void XG_ImUIPopID(imui::Context* ctx)
    {
        if (ctx)
            ImGui::PopID();
    }

    // ------------------------------------------------------------
    // Widgets
    // ------------------------------------------------------------
    XG_MODULE_EXPORT imui::Result XG_ImUILabel(imui::Context* ctx, const char* text)
    {
        if (!ctx)
            return imui::Result::None;
        LayoutItem(ctx, true);
        ImGui::TextUnformatted(text ? text : "");
        return ItemResult(false);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIButton(imui::Context* ctx, const char* label)
    {
        if (!ctx)
            return imui::Result::None;
        LayoutItem(ctx);
        ImGui::Button(label ? label : "");
        const imui::Result result = ItemResult(false);
        const ImVec2 min = ImGui::GetItemRectMin();
        const ImVec2 max = ImGui::GetItemRectMax();
        ImGui::GetWindowDrawList()->AddLine(ImVec2(min.x + 2.0f, max.y - 0.5f), ImVec2(max.x - 2.0f, max.y - 0.5f), imui::detail::SegmentBg, 1.0f);
        return result;
    }

    namespace
    {
        void InspectorLabel(const char* text, float rowHeight = 0.0f)
        {
            const float startY = ImGui::GetCursorScreenPos().y;
            const float labelOffset = ImFloor((std::max)(rowHeight - ImGui::GetFrameHeight(), 0.0f) * 0.5f);
            const ImRect& content = ImGui::GetCurrentWindow()->ContentRegionRect;
            const float column = content.Min.x + (std::max)(imui::detail::PropertyLabelWidth, content.GetWidth() * 0.4f);
            const float startX = ImGui::GetCursorScreenPos().x;
            if (ImGui::FindRenderedTextEnd(text) == text)
            {
                ImGui::SetNextItemWidth(-FLT_MIN);
                return;
            }
            if (labelOffset > 0.0f)
                ImGui::SetCursorScreenPos(ImVec2(startX, startY + labelOffset));
            ImGui::AlignTextToFramePadding();
            ImGui::PushStyleColor(ImGuiCol_Text, imui::detail::ToVec4(imui::detail::TextDim));
            ImGui::TextUnformatted(text, ImGui::FindRenderedTextEnd(text));
            ImGui::PopStyleColor();
            ImGui::SameLine(0.0f, 0.0f);
            ImGui::SetCursorScreenPos(ImVec2((std::max)(column, startX + 24.0f), labelOffset > 0.0f ? startY : ImGui::GetCursorScreenPos().y));
            ImGui::SetNextItemWidth(-FLT_MIN);
        }

        struct NotchTag
        {
            std::string Text;
            ImU32 Color = 0;
        };

        std::string Trim(const std::string& text)
        {
            const size_t first = text.find_first_not_of(" \t");
            if (first == std::string::npos)
                return std::string();
            const size_t last = text.find_last_not_of(" \t");
            return text.substr(first, last - first + 1);
        }

        ImU32 ParseHexColor(const std::string& text)
        {
            std::string hex = Trim(text);
            if (!hex.empty() && hex[0] == '#')
                hex = hex.substr(1);
            if (hex.size() != 6)
                return 0;
            char* end = nullptr;
            const unsigned long value = std::strtoul(hex.c_str(), &end, 16);
            if (!end || *end != '\0')
                return 0;
            return IM_COL32((value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF, 255);
        }

        std::vector<NotchTag> ParseNotchTags(const char* text, int count)
        {
            std::vector<NotchTag> tags;
            if (!text || !*text)
                return tags;
            const std::string all(text);
            size_t start = 0;
            while (start <= all.size() && static_cast<int>(tags.size()) < count)
            {
                size_t comma = all.find(',', start);
                if (comma == std::string::npos)
                    comma = all.size();
                const std::string item = Trim(all.substr(start, comma - start));
                NotchTag tag;
                const size_t eq = item.find('=');
                tag.Text = Trim(eq == std::string::npos ? item : item.substr(0, eq));
                if (eq != std::string::npos)
                    tag.Color = ParseHexColor(item.substr(eq + 1));
                tags.push_back(tag);
                start = comma + 1;
            }
            return tags;
        }

        ImU32 NotchColor(const NotchTag& tag)
        {
            if (tag.Color != 0)
                return tag.Color;
            std::string lower;
            for (char c : tag.Text)
                lower += static_cast<char>(c >= 'A' && c <= 'Z' ? c - 'A' + 'a' : c);
            if (lower.size() > 1 && !((lower[1] >= 'a' && lower[1] <= 'z') || (lower[1] >= '0' && lower[1] <= '9')))
                lower.resize(1);
            if (lower == "x" || lower == "r")
                return imui::detail::AxisX;
            if (lower == "y" || lower == "g")
                return imui::detail::AxisY;
            if (lower == "z" || lower == "b")
                return imui::detail::AxisZ;
            if (lower == "w" || lower == "a")
                return imui::detail::AxisW;
            uint32_t hash = 2166136261u;
            for (char c : lower)
                hash = (hash ^ static_cast<uint8_t>(c)) * 16777619u;
            float r = 0.0f, g = 0.0f, b = 0.0f;
            ImGui::ColorConvertHSVtoRGB(static_cast<float>(hash % 360u) / 360.0f, 0.42f, 0.86f, r, g, b);
            return ImGui::GetColorU32(ImVec4(r, g, b, 1.0f));
        }

        // The value as text that fits width: two decimals (three when fine), then fewer, then none.
        std::string FormatNumber(float value, bool integer, bool fine, float width)
        {
            char text[64];
            if (integer)
            {
                std::snprintf(text, sizeof(text), "%d", static_cast<int>(std::lround(value)));
                return text;
            }
            for (int decimals = fine ? 3 : 2; decimals >= 0; --decimals)
            {
                std::snprintf(text, sizeof(text), "%.*f", decimals, value);
                if (decimals == 0 || ImGui::CalcTextSize(text).x <= width)
                    break;
            }
            return text;
        }

        std::string FormatLimit(float value, bool integer)
        {
            char text[64];
            if (integer)
                std::snprintf(text, sizeof(text), "%d", static_cast<int>(std::lround(value)));
            else
                std::snprintf(text, sizeof(text), "%g", value);
            return text;
        }

        // The shaded notch cell at the left of a field frame (a..b) with its centred tag text.
        void DrawNotchCell(ImDrawList* dl, ImVec2 a, ImVec2 b, float tagWidth, const char* text, ImU32 color, bool hovered, bool active)
        {
            using namespace imui::detail;
            const ImU32 bg = active ? NotchTagActive : (hovered ? NotchTagHover : NotchTagBg);
            dl->AddRectFilled(ImVec2(a.x + 1.0f, a.y + 1.0f), ImVec2(a.x + tagWidth, b.y - 1.0f), bg, 2.0f, ImDrawFlags_RoundCornersLeft);
            dl->AddLine(ImVec2(a.x + tagWidth + 0.5f, a.y + 1.0f), ImVec2(a.x + tagWidth + 0.5f, b.y - 1.0f), NotchDivider, 1.0f);
            ImFont* font = FontSlot(2);
            const float size = font->LegacySize;
            const ImVec2 textSize = font->CalcTextSizeA(size, FLT_MAX, 0.0f, text);
            dl->AddText(font, size, ImVec2(ImFloor(a.x + (tagWidth - textSize.x) * 0.5f + 0.5f), ImFloor(a.y + (b.y - a.y - textSize.y) * 0.5f)), color, text);
        }

        float NotchWidth(const char* text)
        {
            ImFont* font = imui::detail::FontSlot(2);
            return (std::max)(16.0f, ImFloor(font->CalcTextSizeA(font->LegacySize, FLT_MAX, 0.0f, text).x) + 8.0f);
        }

        // The tag, value and range decorations of one number element whose frame is rect.
        void DrawNumberDecor(const ImRect& rect, float value, const imui::NumberFieldStyle& style, const NotchTag* tag, float tagWidth,
            bool hovered, bool active, bool editing, bool mixed = false)
        {
            using namespace imui::detail;
            ImDrawList* dl = ImGui::GetWindowDrawList();
            const bool ranged = HasFlag(style.Flags, imui::NumberFieldFlags::Range) && style.Max > style.Min;
            const bool integer = HasFlag(style.Flags, imui::NumberFieldFlags::Integer);
            const bool hot = hovered || active;
            DrawFieldFrame(rect, hovered, active || editing);
            const ImVec2 a(ImFloor(rect.Min.x), ImFloor(rect.Min.y));
            const ImVec2 b(ImFloor(rect.Max.x), ImFloor(rect.Max.y));
            if (tag && tagWidth > 0.0f)
                DrawNotchCell(dl, a, b, tagWidth, tag->Text.c_str(), NotchColor(*tag), hovered, active || editing);
            if (!editing)
            {
                const std::string text = mixed ? std::string("\xE2\x80\x94") : FormatNumber(value, integer, HasFlag(style.Flags, imui::NumberFieldFlags::Fine), b.x - 6.0f - (a.x + tagWidth + 4.0f));
                const ImVec2 textSize = ImGui::CalcTextSize(text.c_str());
                const float x = ImFloor(b.x - 6.0f - textSize.x);
                const float y = ImFloor(a.y + (b.y - a.y - textSize.y) * 0.5f) - (ranged && hot ? 1.0f : 0.0f);
                dl->PushClipRect(ImVec2(a.x + tagWidth + 2.0f, a.y), b, true);
                dl->AddText(ImVec2(x, y), active ? IM_COL32_WHITE : TextColor, text.c_str());
                dl->PopClipRect();
            }
            if (!ranged || mixed)
                return;
            const float t = ImClamp((value - style.Min) / (style.Max - style.Min), 0.0f, 1.0f);
            const float x0 = a.x + (tagWidth > 0.0f ? tagWidth + 1.0f : 1.0f);
            const float x1 = b.x - 1.0f;
            const float thickness = hot ? 3.0f : 2.0f;
            const float y1 = b.y - 1.0f;
            const float y0 = y1 - thickness;
            const float fx = ImFloor(x0 + (x1 - x0) * t);
            dl->AddRectFilled(ImVec2(x0, y0), ImVec2(x1, y1), hot ? RangeTrackHover : RangeTrack, hot ? 1.5f : 0.0f);
            if (fx > x0)
                dl->AddRectFilled(ImVec2(x0, y0), ImVec2(fx, y1), active ? RangeFillActive : (hovered ? RangeFillHover : RangeFill), hot ? 1.5f : 0.0f);
            if (!hot)
                return;
            const float radius = active ? 4.5f : 4.0f;
            const ImVec2 center(ImClamp(fx, x0 + radius, x1 - radius), (y0 + y1) * 0.5f);
            dl->AddCircleFilled(center, radius, active ? RangeHandleActive : RangeHandleHover, 16);
            dl->AddCircle(center, radius, NotchDivider, 16, 1.0f);
            ImDrawList* fg = ImGui::GetForegroundDrawList(ImGui::GetWindowViewport());
            ImFont* labelFont = FontSlot(1);
            const float size = labelFont->LegacySize;
            const std::string minText = FormatLimit(style.Min, integer);
            const std::string maxText = FormatLimit(style.Max, integer);
            const ImVec2 minSize = labelFont->CalcTextSizeA(size, FLT_MAX, 0.0f, minText.c_str());
            const ImVec2 maxSize = labelFont->CalcTextSizeA(size, FLT_MAX, 0.0f, maxText.c_str());
            const float ty = b.y + 1.0f;
            const ImVec2 minPos(ImFloor(x0), ImFloor(ty));
            const ImVec2 maxPos(ImFloor(x1 - maxSize.x), ImFloor(ty));
            fg->AddRectFilled(ImVec2(minPos.x - 2.0f, minPos.y), ImVec2(minPos.x + minSize.x + 2.0f, minPos.y + minSize.y), PanelBg, 2.0f);
            fg->AddRectFilled(ImVec2(maxPos.x - 2.0f, maxPos.y), ImVec2(maxPos.x + maxSize.x + 2.0f, maxPos.y + maxSize.y), PanelBg, 2.0f);
            fg->AddText(labelFont, size, minPos, TextDim, minText.c_str());
            fg->AddText(labelFont, size, maxPos, TextDim, maxText.c_str());
        }

        bool NumberFields(float* values, int count, float speed, const imui::NumberFieldStyle& style, float width = 0.0f);

        std::vector<ImVec4> _recentColors;
        int _colorPickerTest = -1;
        bool _colorPickerTestDone = false;

        // XG_UI_TEST_COLOR_PICKER: 0 = off, 1 = open the first picker in RGB, 2 = in HSV.
        int ColorPickerTestMode()
        {
            if (_colorPickerTest < 0)
            {
                char value[16] = {};
                _colorPickerTest = xg::GetEnv("XG_UI_TEST_COLOR_PICKER", value, sizeof(value)) ? (std::strcmp(value, "hsv") == 0 ? 2 : 1) : 0;
            }
            return _colorPickerTest;
        }

        bool SameColor(const ImVec4& a, const ImVec4& b)
        {
            return std::fabs(a.x - b.x) < 1e-4f && std::fabs(a.y - b.y) < 1e-4f && std::fabs(a.z - b.z) < 1e-4f && std::fabs(a.w - b.w) < 1e-4f;
        }

        void PushRecentColor(const ImVec4& color)
        {
            _recentColors.erase(std::remove_if(_recentColors.begin(), _recentColors.end(), [&](const ImVec4& c) { return SameColor(c, color); }),
                _recentColors.end());
            _recentColors.insert(_recentColors.begin(), color);
            if (_recentColors.size() > 10)
                _recentColors.resize(10);
        }

        // RRGGBB or RRGGBBAA, with or without a leading '#'.
        bool ParseHexInput(const char* text, ImVec4& color)
        {
            std::string hex = Trim(text ? text : "");
            if (!hex.empty() && hex[0] == '#')
                hex = hex.substr(1);
            if (hex.size() != 6 && hex.size() != 8)
                return false;
            for (char c : hex)
            {
                if (!std::isxdigit(static_cast<unsigned char>(c)))
                    return false;
            }
            const unsigned long value = std::strtoul(hex.c_str(), nullptr, 16);
            const int shift = hex.size() == 8 ? 8 : 0;
            color.x = static_cast<float>((value >> (16 + shift)) & 0xFF) / 255.0f;
            color.y = static_cast<float>((value >> (8 + shift)) & 0xFF) / 255.0f;
            color.z = static_cast<float>((value >> shift) & 0xFF) / 255.0f;
            if (shift)
                color.w = static_cast<float>(value & 0xFF) / 255.0f;
            return true;
        }

        // A 10 px strip in a 14 px hit area across width; while dragged, t follows the mouse (0..1).
        bool PickerStrip(const char* id, float width, float& t, ImRect& strip, bool& active)
        {
            const ImVec2 p = ImGui::GetCursorScreenPos();
            ImGui::InvisibleButton(id, ImVec2(width, 14.0f));
            strip = ImRect(ImVec2(p.x, p.y + 2.0f), ImVec2(p.x + width, p.y + 12.0f));
            active = ImGui::IsItemActive();
            if (!active)
                return false;
            t = ImClamp((ImGui::GetIO().MousePos.x - strip.Min.x) / width, 0.0f, 1.0f);
            return true;
        }

        void DrawStripHandle(ImDrawList* dl, const ImRect& strip, float t, bool active)
        {
            const float radius = 6.0f;
            const ImVec2 center(ImClamp(strip.Min.x + strip.GetWidth() * t, strip.Min.x + 2.0f, strip.Max.x - 2.0f), strip.GetCenter().y);
            dl->AddCircleFilled(center, radius, active ? imui::detail::RangeHandleActive : imui::detail::RangeHandleHover, 20);
            dl->AddCircle(center, radius, imui::detail::Outline, 20, 1.0f);
        }

        // A segment of cells like the Navigator's: SegmentBg backing, the selected cell in Accent.
        bool PickerSegment(const char* const* labels, int count, int& selected, float width)
        {
            using namespace imui::detail;
            ImDrawList* dl = ImGui::GetWindowDrawList();
            const ImVec2 p = ImGui::GetCursorScreenPos();
            const float height = ImGui::GetFrameHeight();
            dl->AddRectFilled(ImVec2(p.x, p.y - 1.0f), ImVec2(p.x + width, p.y + height + 1.0f), SegmentBg, 3.0f);
            const float cell = ImFloor((width - 2.0f - 2.0f * static_cast<float>(count - 1)) / static_cast<float>(count));
            bool changed = false;
            ImGui::SetCursorScreenPos(ImVec2(p.x + 1.0f, p.y));
            for (int i = 0; i < count; ++i)
            {
                if (i > 0)
                    ImGui::SameLine(0.0f, 2.0f);
                ImGui::PushID(i);
                if (ImGui::InvisibleButton("##seg", ImVec2(cell, height)) && selected != i)
                {
                    selected = i;
                    changed = true;
                }
                const ImRect r(ImGui::GetItemRectMin(), ImGui::GetItemRectMax());
                const bool on = selected == i;
                if (on || ImGui::IsItemHovered())
                    dl->AddRectFilled(r.Min, r.Max, on ? Accent : DropdownHover, 2.0f);
                const ImVec2 textSize = ImGui::CalcTextSize(labels[i]);
                dl->AddText(ImVec2(ImFloor(r.GetCenter().x - textSize.x * 0.5f), ImFloor(r.GetCenter().y - textSize.y * 0.5f)),
                    on ? TextOnAccent : TextColor, labels[i]);
                ImGui::PopID();
            }
            return changed;
        }

        // The colour picker popup of a swatch at anchor: SV square, hue and alpha strips, old | new boxes, hex field,
        // RGB/HSV switch, number row, recent colours and Revert. State (old colour, HSV, mode) lives in the window storage.
        bool ColorPickerPopup(float* values, int count, const ImRect& anchor)
        {
            using namespace imui::detail;
            const ImGuiID key = ImGui::GetID("##picker");
            ImGuiStorage* storage = ImGui::GetStateStorage();
            const bool alpha = count > 3;
            const bool wasOpen = storage->GetBool(key + 1, false);
            ImVec4 color(values[0], values[1], values[2], alpha ? values[3] : 1.0f);
            const float width = 290.0f;
            const ImGuiViewport* viewport = ImGui::GetWindowViewport();
            const float popupWidth = width + 20.0f;
            const float expectedHeight = alpha ? 330.0f : 306.0f;
            ImVec2 position(anchor.Min.x, anchor.Max.y + 2.0f);
            position.x = ImMax(viewport->WorkPos.x + 4.0f, ImMin(position.x, viewport->WorkPos.x + viewport->WorkSize.x - popupWidth - 4.0f));
            if (position.y + expectedHeight > viewport->WorkPos.y + viewport->WorkSize.y && anchor.Min.y - expectedHeight - 2.0f >= viewport->WorkPos.y)
                position.y = anchor.Min.y - expectedHeight - 2.0f;
            ImGui::SetNextWindowPos(position, ImGuiCond_Appearing);
            ImGui::SetNextWindowSizeConstraints(ImVec2(width + 20.0f, 0.0f), ImVec2(width + 20.0f, FLT_MAX));
            ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(10.0f, 10.0f));
            ImGui::PushStyleVar(ImGuiStyleVar_ItemSpacing, ImVec2(6.0f, 8.0f));
            ImGui::PushStyleVar(ImGuiStyleVar_PopupRounding, 2.0f);
            ImGui::PushStyleVar(ImGuiStyleVar_PopupBorderSize, 1.0f);
            ImGui::PushStyleColor(ImGuiCol_PopupBg, HeaderBg);
            ImGui::PushStyleColor(ImGuiCol_Border, DropdownBorder);
            const bool open = ImGui::BeginPopup("##picker", ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_AlwaysAutoResize);
            ImGui::PopStyleColor(2);
            ImGui::PopStyleVar(2);
            if (!open)
            {
                ImGui::PopStyleVar(2);
                if (wasOpen)
                {
                    storage->SetBool(key + 1, false);
                    const ImVec4 old(storage->GetFloat(key + 2), storage->GetFloat(key + 3), storage->GetFloat(key + 4), storage->GetFloat(key + 5));
                    if (!SameColor(old, color))
                        PushRecentColor(color);
                }
                return false;
            }
            float h = 0.0f, s = 0.0f, v = 0.0f;
            if (!wasOpen)
            {
                storage->SetBool(key + 1, true);
                storage->SetFloat(key + 2, color.x);
                storage->SetFloat(key + 3, color.y);
                storage->SetFloat(key + 4, color.z);
                storage->SetFloat(key + 5, color.w);
                ImGui::ColorConvertRGBtoHSV(color.x, color.y, color.z, h, s, v);
            }
            else
            {
                h = storage->GetFloat(key + 6);
                s = storage->GetFloat(key + 7);
                v = storage->GetFloat(key + 8);
            }
            const ImVec4 old(storage->GetFloat(key + 2), storage->GetFloat(key + 3), storage->GetFloat(key + 4), storage->GetFloat(key + 5));
            auto syncHSV = [&]()
            {
                float r = 0.0f, g = 0.0f, b = 0.0f;
                ImGui::ColorConvertHSVtoRGB(h, s, v, r, g, b);
                if (std::fabs(r - color.x) < 1e-4f && std::fabs(g - color.y) < 1e-4f && std::fabs(b - color.z) < 1e-4f)
                    return;
                float nh = 0.0f, ns = 0.0f, nv = 0.0f;
                ImGui::ColorConvertRGBtoHSV(color.x, color.y, color.z, nh, ns, nv);
                if (nv > 0.0f && ns > 0.0f)
                    h = nh;
                if (nv > 0.0f)
                    s = ns;
                v = nv;
            };
            auto applyHSV = [&]() { ImGui::ColorConvertHSVtoRGB(h, s, v, color.x, color.y, color.z); };
            syncHSV();
            int mode = storage->GetInt(key + 9, 0);
            bool changed = false;
            ImDrawList* dl = ImGui::GetWindowDrawList();

            const ImVec2 sv = ImGui::GetCursorScreenPos();
            const ImVec2 svSize(width, 130.0f);
            ImGui::InvisibleButton("##sv", svSize);
            if (ImGui::IsItemActive())
            {
                const ImVec2 mouse = ImGui::GetIO().MousePos;
                s = ImClamp((mouse.x - sv.x) / svSize.x, 0.0f, 1.0f);
                v = 1.0f - ImClamp((mouse.y - sv.y) / svSize.y, 0.0f, 1.0f);
                applyHSV();
                changed = true;
            }
            float hr = 0.0f, hg = 0.0f, hb = 0.0f;
            ImGui::ColorConvertHSVtoRGB(h, 1.0f, 1.0f, hr, hg, hb);
            const ImU32 hue = ImGui::ColorConvertFloat4ToU32(ImVec4(hr, hg, hb, 1.0f));
            const ImVec2 svMax(sv.x + svSize.x, sv.y + svSize.y);
            dl->AddRectFilledMultiColor(sv, svMax, IM_COL32_WHITE, hue, hue, IM_COL32_WHITE);
            dl->AddRectFilledMultiColor(sv, svMax, IM_COL32(0, 0, 0, 0), IM_COL32(0, 0, 0, 0), IM_COL32_BLACK, IM_COL32_BLACK);
            dl->AddRect(ImVec2(sv.x + 0.5f, sv.y + 0.5f), ImVec2(svMax.x - 0.5f, svMax.y - 0.5f), FieldEdgeSide, 0.0f, 0, 1.0f);
            const ImVec2 handle(ImFloor(sv.x + s * svSize.x) + 0.5f, ImFloor(sv.y + (1.0f - v) * svSize.y) + 0.5f);
            dl->PushClipRect(sv, svMax, true);
            dl->AddCircle(handle, 7.5f, IM_COL32(0, 0, 0, 128), 24, 1.0f);
            dl->AddCircle(handle, 6.0f, IM_COL32_WHITE, 24, 2.0f);
            dl->PopClipRect();

            ImRect strip;
            bool stripActive = false;
            float t = h;
            if (PickerStrip("##hue", width, t, strip, stripActive))
            {
                h = (std::min)(t, 0.9999f);
                applyHSV();
                changed = true;
            }
            for (int i = 0; i < 6; ++i)
            {
                float r0 = 0.0f, g0 = 0.0f, b0 = 0.0f, r1 = 0.0f, g1 = 0.0f, b1 = 0.0f;
                ImGui::ColorConvertHSVtoRGB(static_cast<float>(i) / 6.0f, 1.0f, 1.0f, r0, g0, b0);
                ImGui::ColorConvertHSVtoRGB(static_cast<float>(i + 1) / 6.0f, 1.0f, 1.0f, r1, g1, b1);
                const ImU32 c0 = ImGui::ColorConvertFloat4ToU32(ImVec4(r0, g0, b0, 1.0f));
                const ImU32 c1 = ImGui::ColorConvertFloat4ToU32(ImVec4(r1, g1, b1, 1.0f));
                const float x0 = ImFloor(strip.Min.x + strip.GetWidth() * static_cast<float>(i) / 6.0f);
                const float x1 = i == 5 ? strip.Max.x : ImFloor(strip.Min.x + strip.GetWidth() * static_cast<float>(i + 1) / 6.0f);
                dl->AddRectFilledMultiColor(ImVec2(x0, strip.Min.y), ImVec2(x1, strip.Max.y), c0, c1, c1, c0);
            }
            dl->AddRect(strip.Min, strip.Max, FieldEdgeSide, 0.0f, 0, 1.0f);
            DrawStripHandle(dl, strip, h, stripActive);

            if (alpha)
            {
                t = color.w;
                if (PickerStrip("##alpha", width, t, strip, stripActive))
                {
                    color.w = t;
                    changed = true;
                }
                DrawChecker(dl, strip, 5.0f);
                dl->AddRectFilledMultiColor(strip.Min, strip.Max,
                    ImGui::ColorConvertFloat4ToU32(ImVec4(color.x, color.y, color.z, 0.0f)), ImGui::ColorConvertFloat4ToU32(ImVec4(color.x, color.y, color.z, 1.0f)),
                    ImGui::ColorConvertFloat4ToU32(ImVec4(color.x, color.y, color.z, 1.0f)), ImGui::ColorConvertFloat4ToU32(ImVec4(color.x, color.y, color.z, 0.0f)));
                dl->AddRect(strip.Min, strip.Max, FieldEdgeSide, 0.0f, 0, 1.0f);
                DrawStripHandle(dl, strip, color.w, stripActive);
            }

            const float frame = ImGui::GetFrameHeight();
            const ImVec2 boxes = ImGui::GetCursorScreenPos();
            if (ImGui::InvisibleButton("##old", ImVec2(frame, frame)))
            {
                color = old;
                syncHSV();
                changed = true;
            }
            if (ImGui::IsItemHovered())
                ImGui::SetTooltip("Original colour (click to revert)");
            ImGui::SameLine(0.0f, 0.0f);
            ImGui::InvisibleButton("##new", ImVec2(frame, frame));
            DrawColorBox(dl, ImRect(boxes, ImVec2(boxes.x + frame, boxes.y + frame)), old, 2.0f);
            DrawColorBox(dl, ImRect(ImVec2(boxes.x + frame, boxes.y), ImVec2(boxes.x + frame * 2.0f, boxes.y + frame)), color, 2.0f);

            const float segmentWidth = 104.0f;
            const float hexWidth = width - frame * 2.0f - segmentWidth - 16.0f;
            ImGui::SameLine(0.0f, 8.0f);
            char hex[16];
            const auto byte = [](float c) { return static_cast<int>(std::lround(ImClamp(c, 0.0f, 1.0f) * 255.0f)); };
            if (alpha)
                std::snprintf(hex, sizeof(hex), "%02X%02X%02X%02X", byte(color.x), byte(color.y), byte(color.z), byte(color.w));
            else
                std::snprintf(hex, sizeof(hex), "%02X%02X%02X", byte(color.x), byte(color.y), byte(color.z));
            const float tagWidth = NotchWidth("hex");
            ImGui::PushStyleVar(ImGuiStyleVar_FramePadding, ImVec2(tagWidth + 6.0f, ImGui::GetStyle().FramePadding.y));
            ImGui::PushFont(FontSlot(3), FontSlot(3)->LegacySize);
            ImGui::SetNextItemWidth(hexWidth);
            if (ImGui::InputText("##hex", hex, sizeof(hex), ImGuiInputTextFlags_CharsUppercase | ImGuiInputTextFlags_AutoSelectAll))
            {
                ImVec4 parsed = color;
                if (ParseHexInput(hex, parsed))
                {
                    if (!alpha)
                        parsed.w = 1.0f;
                    color = parsed;
                    syncHSV();
                    changed = true;
                }
            }
            ImGui::PopFont();
            ImGui::PopStyleVar();
            {
                const ImRect r(ImGui::GetItemRectMin(), ImGui::GetItemRectMax());
                const bool hovered = ImGui::IsItemHovered();
                const bool active = ImGui::IsItemActive();
                DrawFieldFrame(r, hovered, active);
                DrawNotchCell(dl, ImVec2(ImFloor(r.Min.x), ImFloor(r.Min.y)), ImVec2(ImFloor(r.Max.x), ImFloor(r.Max.y)), tagWidth, "hex", TextDim, hovered, active);
            }
            ImGui::SameLine(0.0f, 8.0f);
            static const char* const modes[] = { "RGB", "HSV" };
            PickerSegment(modes, 2, mode, segmentWidth);

            imui::NumberFieldStyle unit{};
            unit.Size = sizeof(unit);
            unit.Flags = imui::NumberFieldFlags::Range;
            unit.Min = 0.0f;
            unit.Max = 1.0f;
            if (mode == 0)
            {
                float rgba[4] = { color.x, color.y, color.z, color.w };
                unit.NotchTags = alpha ? "r,g,b,a" : "r,g,b";
                ImGui::PushID("rgb");
                if (NumberFields(rgba, count, 0.0f, unit, width))
                {
                    color = ImVec4(rgba[0], rgba[1], rgba[2], alpha ? rgba[3] : 1.0f);
                    syncHSV();
                    changed = true;
                }
                ImGui::PopID();
            }
            else
            {
                const float element = ImFloor((width - 4.0f * static_cast<float>(count - 1)) / static_cast<float>(count));
                imui::NumberFieldStyle degrees = unit;
                degrees.Max = 360.0f;
                degrees.NotchTags = "h";
                float hue360 = h * 360.0f;
                ImGui::PushID("h");
                if (NumberFields(&hue360, 1, 0.0f, degrees, element))
                {
                    h = ImClamp(hue360 / 360.0f, 0.0f, 0.9999f);
                    applyHSV();
                    changed = true;
                }
                ImGui::PopID();
                ImGui::SameLine(0.0f, 4.0f);
                float rest[3] = { s, v, color.w };
                unit.NotchTags = alpha ? "s,v,a" : "s,v";
                ImGui::PushID("sva");
                if (NumberFields(rest, count - 1, 0.0f, unit, width - element - 4.0f))
                {
                    s = rest[0];
                    v = rest[1];
                    if (alpha)
                        color.w = rest[2];
                    applyHSV();
                    changed = true;
                }
                ImGui::PopID();
            }

            const ImVec2 line = ImGui::GetCursorScreenPos();
            dl->AddLine(ImVec2(line.x - 4.0f, line.y - 4.5f), ImVec2(line.x + width + 4.0f, line.y - 4.5f), DropdownBorder, 1.0f);
            for (size_t i = 0; i < _recentColors.size(); ++i)
            {
                ImGui::SetCursorScreenPos(ImVec2(line.x + static_cast<float>(i) * 22.0f, line.y + 2.0f));
                ImGui::PushID(static_cast<int>(i));
                if (ImGui::InvisibleButton("##recent", ImVec2(18.0f, 18.0f)))
                {
                    color = ImVec4(_recentColors[i].x, _recentColors[i].y, _recentColors[i].z, alpha ? _recentColors[i].w : 1.0f);
                    syncHSV();
                    changed = true;
                }
                const ImRect r(ImGui::GetItemRectMin(), ImGui::GetItemRectMax());
                DrawColorBox(dl, r, _recentColors[i], 2.0f);
                if (ImGui::IsItemHovered())
                    dl->AddRect(r.Min, r.Max, IM_COL32(255, 255, 255, 140), 2.0f, 0, 1.0f);
                ImGui::PopID();
            }
            if (_recentColors.empty())
            {
                ImGui::SetCursorScreenPos(ImVec2(line.x, line.y + (frame - ImGui::GetTextLineHeight()) * 0.5f));
                ImGui::TextColored(ToVec4(TextDim), "No recent colours");
            }
            ImGui::SetCursorScreenPos(ImVec2(line.x + width - segmentWidth, line.y));
            if (ImGui::Button("Revert", ImVec2(segmentWidth, frame)))
            {
                color = old;
                syncHSV();
                changed = true;
            }

            if (ImGui::IsKeyPressed(ImGuiKey_Escape))
                ImGui::CloseCurrentPopup();
            storage->SetFloat(key + 6, h);
            storage->SetFloat(key + 7, s);
            storage->SetFloat(key + 8, v);
            storage->SetInt(key + 9, mode);
            ImGui::EndPopup();
            ImGui::PopStyleVar(2);
            if (changed)
            {
                values[0] = color.x;
                values[1] = color.y;
                values[2] = color.z;
                if (alpha)
                    values[3] = color.w;
            }
            return changed;
        }

        // A colour swatch the size of a frame (the standard diagonal colour box); a click opens the colour picker.
        bool ColorSwatch(float* values, int count)
        {
            const float height = ImGui::GetFrameHeight();
            const ImVec4 color(values[0], values[1], values[2], count > 3 ? values[3] : 1.0f);
            const bool pressed = ImGui::InvisibleButton("##swatch", ImVec2(height, height));
            const ImRect rect(ImGui::GetItemRectMin(), ImGui::GetItemRectMax());
            const bool hovered = ImGui::IsItemHovered();
            const bool open = ImGui::IsPopupOpen("##picker");
            imui::detail::DrawColorBox(ImGui::GetWindowDrawList(), rect, color, 2.0f);
            imui::detail::DrawFieldFrame(rect, hovered, open);
            const int test = ColorPickerTestMode();
            if (pressed || (test != 0 && !_colorPickerTestDone && ImGui::GetFrameCount() > 90))
            {
                if (!pressed)
                {
                    _colorPickerTestDone = true;
                    ImGui::GetStateStorage()->SetInt(ImGui::GetID("##picker") + 9, test == 2 ? 1 : 0);
                }
                ImGui::OpenPopup("##picker");
            }
            return ColorPickerPopup(values, count, rect);
        }

        // count number elements side by side filling the row: each a drag field (scrub, double-click or Ctrl+click to
        // type) whose value, tag and range the kit draws itself (right-aligned value, never recentred while dragging).
        bool NumberFields(float* values, int count, float speed, const imui::NumberFieldStyle& style, float width)
        {
            ImGuiWindow* window = ImGui::GetCurrentWindow();
            const bool ranged = HasFlag(style.Flags, imui::NumberFieldFlags::Range) && style.Max > style.Min;
            const bool integer = HasFlag(style.Flags, imui::NumberFieldFlags::Integer);
            const bool color = HasFlag(style.Flags, imui::NumberFieldFlags::Color) && count >= 3;
            const std::vector<NotchTag> tags = ParseNotchTags(style.NotchTags, count);
            const float spacing = 4.0f;
            float avail = width > 0.0f ? width : ImGui::GetContentRegionAvail().x;
            bool changed = false;
            if (color)
            {
                changed |= ColorSwatch(values, count);
                ImGui::SameLine(0.0f, spacing);
                avail -= ImGui::GetFrameHeight() + spacing;
            }
            const float element = (std::max)(1.0f, ImFloor((avail - spacing * static_cast<float>(count - 1)) / static_cast<float>(count)));
            const float dragSpeed = speed > 0.0f ? speed : (ranged ? (style.Max - style.Min) / 200.0f : (integer ? 0.2f : 0.1f));
            ImFont* tagFont = imui::detail::FontSlot(2);
            const ImVec2 padding = ImGui::GetStyle().FramePadding;
            for (int i = 0; i < count; ++i)
            {
                ImGui::PushID(i);
                if (i > 0)
                    ImGui::SameLine(0.0f, spacing);
                const float w = i == count - 1 ? (std::max)(1.0f, avail - (element + spacing) * static_cast<float>(count - 1)) : element;
                const NotchTag* tag = i < static_cast<int>(tags.size()) && !tags[i].Text.empty() ? &tags[i] : nullptr;
                float tagWidth = tag ? (std::max)(16.0f, ImFloor(tagFont->CalcTextSizeA(tagFont->LegacySize, FLT_MAX, 0.0f, tag->Text.c_str()).x) + 8.0f) : 0.0f;
                if (tag && element < tagWidth + ImGui::CalcTextSize("0.0").x + 12.0f)
                {
                    tag = nullptr;
                    tagWidth = 0.0f;
                }
                const bool readOnly = (style.ReadOnlyMask & (1u << i)) != 0;
                ImGui::BeginDisabled(readOnly);
                const ImGuiID id = window->GetID("##n");
                const bool editing = ImGui::TempInputIsActive(id);
                ImGui::PushStyleVar(ImGuiStyleVar_FramePadding, ImVec2(tagWidth + 5.0f, padding.y));
                if (!editing)
                    ImGui::PushStyleColor(ImGuiCol_Text, IM_COL32(0, 0, 0, 0));
                const ImGuiSliderFlags flags = ranged ? ImGuiSliderFlags_AlwaysClamp : ImGuiSliderFlags_None;
                float value = values[i];
                bool edited = false;
                ImGui::SetNextItemWidth(w);
                if (integer)
                {
                    int whole = static_cast<int>(std::lround(value));
                    edited = ImGui::DragInt("##n", &whole, dragSpeed, ranged ? static_cast<int>(style.Min) : 0, ranged ? static_cast<int>(style.Max) : 0, "%d", flags);
                    if (edited)
                        value = static_cast<float>(whole);
                }
                else
                {
                    edited = ImGui::DragFloat("##n", &value, dragSpeed, ranged ? style.Min : 0.0f, ranged ? style.Max : 0.0f, "%.3f", flags);
                }
                if (!editing)
                    ImGui::PopStyleColor();
                ImGui::PopStyleVar();
                if (edited)
                {
                    values[i] = value;
                    changed = true;
                }
                const bool hovered = ImGui::IsItemHovered();
                const bool active = ImGui::IsItemActive();
                if (hovered && !editing)
                    ImGui::SetMouseCursor(ImGuiMouseCursor_ResizeEW);
                DrawNumberDecor(ImRect(ImGui::GetItemRectMin(), ImGui::GetItemRectMax()), values[i], style, tag, tagWidth, hovered, active && !editing, editing,
                    !edited && (imui::detail::_mixedMask & (1u << i)) != 0);
                ImGui::EndDisabled();
                ImGui::PopID();
            }
            return changed;
        }

        // A label column plus the body's field(s), over a subtle row bar: white on hover, accent with a left edge while
        // one of the row's fields is focused. The bar is drawn on a channel behind the row's items.
        template <typename Body>
        imui::Result PropertyRow(imui::Context* ctx, const char* label, Body body, float rowHeight = 0.0f)
        {
            const char* text = label ? label : "";
            LayoutItem(ctx);
            ImGui::PushID(text);
            ImGuiWindow* window = ImGui::GetCurrentWindow();
            ImDrawList* dl = window->DrawList;
            const ImVec2 start = ImGui::GetCursorScreenPos();
            const bool split = dl->_Splitter._Count <= 1;
            if (split)
            {
                dl->ChannelsSplit(2);
                dl->ChannelsSetCurrent(1);
            }
            const bool wasActive = imui::detail::_fieldActive;
            imui::detail::_fieldActive = false;
            imui::detail::_mixedMask = std::exchange(ctx->MixedMask, 0u);
            InspectorLabel(text, rowHeight);
            const bool changed = body();
            imui::detail::_mixedMask = 0;
            imui::Result result = ItemResult(changed);
            const bool focused = imui::detail::_fieldActive;
            imui::detail::_fieldActive = wasActive;
            const ImRect row(ImVec2(ImFloor(start.x) - 4.0f, ImFloor(start.y) - 2.0f),
                ImVec2(ImFloor(window->WorkRect.Max.x) + 4.0f, ImFloor(start.y + (std::max)(ImGui::GetFrameHeight(), rowHeight)) + 2.0f));
            const bool hovered = ImGui::IsWindowHovered(ImGuiHoveredFlags_AllowWhenBlockedByActiveItem) && ImGui::IsMouseHoveringRect(row.Min, row.Max, false);
            if (hovered && ImGui::IsMouseReleased(ImGuiMouseButton_Right))
            {
                result = result | imui::Result::RightClicked;
                ctx->RowRightClicked = true;
            }
            if (split)
            {
                dl->ChannelsSetCurrent(0);
                if (focused)
                {
                    dl->AddRectFilled(row.Min, row.Max, imui::detail::RowFocus, 2.0f);
                    dl->AddRectFilled(row.Min, ImVec2(row.Min.x + 2.0f, row.Max.y), imui::detail::Accent);
                }
                else if (hovered)
                {
                    dl->AddRectFilled(row.Min, row.Max, imui::detail::RowHover, 2.0f);
                }
                dl->ChannelsMerge();
            }
            ImGui::PopID();
            return result;
        }
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIFieldFloat(imui::Context* ctx, const char* label, float* value, float speed)
    {
        if (!ctx || !value)
            return imui::Result::None;
        return PropertyRow(ctx, label, [&] { return NumberFields(value, 1, speed > 0.0f ? speed : 0.1f, imui::NumberFieldStyle{}); });
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIToggleButton(imui::Context* ctx, const char* label, bool* on)
    {
        if (!ctx || !on)
            return imui::Result::None;
        LayoutItem(ctx);
        const bool pressed = imui::detail::FlatButton(label ? label : "", *on);
        if (pressed)
            *on = !*on;
        return ItemResult(pressed);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIFieldInt(imui::Context* ctx, const char* label, int* value, float speed)
    {
        if (!ctx || !value)
            return imui::Result::None;
        return PropertyRow(ctx, label, [&]
        {
            imui::NumberFieldStyle style;
            style.Flags = imui::NumberFieldFlags::Integer;
            float number = static_cast<float>(*value);
            const bool changed = NumberFields(&number, 1, speed > 0.0f ? speed : 0.2f, style);
            if (changed)
                *value = static_cast<int>(std::lround(number));
            return changed;
        });
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIFieldVector(imui::Context* ctx, const char* label, float* values, int count, float speed)
    {
        if (!ctx || !values || count < 1 || count > 4)
            return imui::Result::None;
        return PropertyRow(ctx, label, [&] { return NumberFields(values, count, speed > 0.0f ? speed : 0.1f, imui::NumberFieldStyle{}); });
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIFieldNumbers(imui::Context* ctx, const char* label, float* values, int count, float speed,
        const imui::NumberFieldStyle* style)
    {
        if (!ctx || !values || count < 1 || count > 4)
            return imui::Result::None;
        const imui::NumberFieldStyle loaded = style ? interop::Load(style) : imui::NumberFieldStyle{};
        return PropertyRow(ctx, label, [&] { return NumberFields(values, count, speed, loaded); });
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIFieldText(imui::Context* ctx, const char* label, char* buffer, int capacity)
    {
        if (!ctx || !buffer || capacity <= 0)
            return imui::Result::None;
        return PropertyRow(ctx, label, [&]
        {
            const bool changed = imui::detail::_mixedMask != 0 && buffer[0] == '\0'
                ? ImGui::InputTextWithHint("##value", "\xE2\x80\x94", buffer, static_cast<size_t>(capacity))
                : ImGui::InputText("##value", buffer, static_cast<size_t>(capacity));
            imui::detail::DrawFieldFrame(ImRect(ImGui::GetItemRectMin(), ImGui::GetItemRectMax()), ImGui::IsItemHovered(), ImGui::IsItemActive());
            return changed;
        });
    }

    XG_MODULE_EXPORT imui::Result XG_ImUISliderFloat(imui::Context* ctx, const char* label, float* value, float min, float max)
    {
        if (!ctx || !value)
            return imui::Result::None;
        return PropertyRow(ctx, label, [&]
        {
            imui::NumberFieldStyle style;
            style.Flags = imui::NumberFieldFlags::Range;
            style.Min = min;
            style.Max = max;
            return NumberFields(value, 1, 0.0f, style);
        });
    }

    XG_MODULE_EXPORT imui::Result XG_ImUISliderInt(imui::Context* ctx, const char* label, int* value, int min, int max)
    {
        if (!ctx || !value)
            return imui::Result::None;
        return PropertyRow(ctx, label, [&]
        {
            imui::NumberFieldStyle style;
            style.Flags = imui::NumberFieldFlags::Range | imui::NumberFieldFlags::Integer;
            style.Min = static_cast<float>(min);
            style.Max = static_cast<float>(max);
            float number = static_cast<float>(*value);
            const bool changed = NumberFields(&number, 1, 0.0f, style);
            if (changed)
                *value = static_cast<int>(std::lround(number));
            return changed;
        });
    }

    XG_MODULE_EXPORT imui::Result XG_ImUICheckbox(imui::Context* ctx, const char* label, bool* value)
    {
        if (!ctx || !value)
            return imui::Result::None;
        return PropertyRow(ctx, label, [&]
        {
            const ImVec2 padding = ImGui::GetStyle().FramePadding;
            ImGui::SetCursorPosY(ImGui::GetCursorPosY() + 2.0f);
            ImGui::PushStyleVar(ImGuiStyleVar_FramePadding, ImVec2(padding.x, padding.y - 2.0f));
            ImGui::PushItemFlag(ImGuiItemFlags_MixedValue, imui::detail::_mixedMask != 0);
            const bool changed = ImGui::Checkbox("##value", value);
            ImGui::PopItemFlag();
            ImGui::PopStyleVar();
            imui::detail::DrawFieldFrame(ImRect(ImGui::GetItemRectMin(), ImGui::GetItemRectMax()), ImGui::IsItemHovered(), false);
            return changed;
        });
    }

    namespace
    {
        using ComboDetail = void (*)(imui::Context*, void*, int, const Rect*);

        // The highlighted option of the open combo that explains its options.
        ImGuiID _comboId = 0;
        int _comboItem = -1;

        // The mouse on its way from the highlighted option to that option's card, often across other options. They don't take
        // the highlight while it gets nearer to the card.
        struct ComboAim
        {
            static constexpr double Patience = 0.25;

            ImRect Card;
            ImVec2 From;
            float Nearest = FLT_MAX;
            double Since = 0.0;
            bool Waiting = false;

            void Start(const ImVec2& mouse)
            {
                From = mouse;
                Nearest = FLT_MAX;
                Since = ImGui::GetTime();
                Waiting = false;
            }

            bool Heads(const ImVec2& mouse)
            {
                if (Card.GetWidth() <= 0.0f)
                    return false;
                const float edge = Card.Max.x <= From.x ? Card.Max.x : Card.Min.x;
                if (!ImTriangleContainsPoint(From, ImVec2(edge, Card.Min.y), ImVec2(edge, Card.Max.y), mouse))
                    return false;
                const float distance = std::fabs(mouse.x - edge);
                if (distance < Nearest)
                {
                    Nearest = distance;
                    Since = ImGui::GetTime();
                }
                return ImGui::GetTime() - Since < Patience;
            }
        };
        ComboAim _comboAim;

        void HoverComboItem(int item)
        {
            const ImGuiIO& io = ImGui::GetIO();
            if (item == _comboItem)
                _comboAim.Start(io.MousePos);
            else if (_comboAim.Waiting || io.MouseDelta.x != 0.0f || io.MouseDelta.y != 0.0f)
            {
                _comboAim.Waiting = _comboAim.Heads(io.MousePos);
                if (!_comboAim.Waiting)
                    _comboItem = item;
            }
        }

        int ComboHighlight(int count)
        {
            const int step = (ImGui::IsKeyPressed(ImGuiKey_DownArrow) ? 1 : 0) - (ImGui::IsKeyPressed(ImGuiKey_UpArrow) ? 1 : 0);
            if (step != 0 && count > 0)
                _comboItem = _comboItem < 0 ? (step > 0 ? 0 : count - 1) : (_comboItem + step + count) % count;
            if (step != 0)
                _comboAim.Waiting = false;
            return step;
        }

        void DrawComboDetail(imui::Context* ctx, ComboDetail detail, void* user)
        {
            ImGuiWindow* list = ImGui::GetCurrentWindow();
            const ImVec2 origin = ctx->Origin();
            const Rect rect(Vec2(list->Pos.x - origin.x, list->Pos.y - origin.y),
                Vec2(list->Pos.x + list->Size.x - origin.x, list->Pos.y + list->Size.y - origin.y));
            _comboAim.Card = ImRect();
            detail(ctx, user, _comboItem, &rect);
            const ImGuiContext& g = *ImGui::GetCurrentContext();
            if (g.NavWindow && g.NavWindow != list && g.ActiveId == 0 && !ImGui::IsAnyMouseDown()
                && ImGui::IsWindowWithinBeginStackOf(g.NavWindow, list))
                ImGui::FocusWindow(list);
        }

        imui::Result Combo(imui::Context* ctx, const char* label, int* index, const char* const* items, int count, ComboDetail detail, void* user)
        {
            return PropertyRow(ctx, label, [&]
            {
                const char* preview = imui::detail::_mixedMask != 0 ? "\xE2\x80\x94" : *index >= 0 && *index < count && items[*index] ? items[*index] : "";
                bool changed = false;
                const ImGuiID id = ImGui::GetID("##value");
                ImGui::PushStyleColor(ImGuiCol_Button, imui::detail::NotchTagBg);
                ImGui::PushStyleColor(ImGuiCol_ButtonHovered, imui::detail::NotchTagHover);
                const bool open = ImGui::BeginCombo("##value", preview);
                ImGui::PopStyleColor(2);
                imui::detail::DrawFieldFrame(ImRect(ImGui::GetItemRectMin(), ImGui::GetItemRectMax()), ImGui::IsItemHovered(), open);
                if (open)
                {
                    int step = 0;
                    if (detail)
                    {
                        if (_comboId != id || ImGui::IsWindowAppearing())
                            _comboItem = *index;
                        _comboId = id;
                        step = ComboHighlight(count);
                    }
                    for (int i = 0; i < count; ++i)
                    {
                        const bool selected = i == *index;
                        const bool highlighted = detail && i == _comboItem;
                        ImGui::PushID(i);
                        bool picked = ImGui::Selectable(items[i] ? items[i] : "", selected, highlighted ? ImGuiSelectableFlags_Highlight : 0);
                        if (highlighted && (ImGui::IsKeyPressed(ImGuiKey_Enter, false) || ImGui::IsKeyPressed(ImGuiKey_KeypadEnter, false)))
                        {
                            picked = true;
                            ImGui::CloseCurrentPopup();
                        }
                        if (picked)
                        {
                            changed = *index != i;
                            *index = i;
                        }
                        if (detail && step == 0 && ImGui::IsItemHovered())
                            HoverComboItem(i);
                        if (highlighted && step != 0)
                            ImGui::SetScrollHereY();
                        if (selected)
                            ImGui::SetItemDefaultFocus();
                        ImGui::PopID();
                    }
                    if (detail && _comboItem >= 0 && _comboItem < count)
                        DrawComboDetail(ctx, detail, user);
                    ImGui::EndCombo();
                }
                return changed;
            });
        }
    }

    XG_MODULE_EXPORT imui::Result XG_ImUICombo(imui::Context* ctx, const char* label, int* index, const char* const* items, int count)
    {
        if (!ctx || !index || (!items && count > 0))
            return imui::Result::None;
        return Combo(ctx, label, index, items, count, nullptr, nullptr);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIComboDetail(imui::Context* ctx, const char* label, int* index, const char* const* items, int count,
        void (*detail)(imui::Context* ctx, void* user, int item, const Rect* list), void* user)
    {
        if (!ctx || !index || (!items && count > 0))
            return imui::Result::None;
        return Combo(ctx, label, index, items, count, detail, user);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIFoldout(imui::Context* ctx, const char* label, bool* open)
    {
        if (!ctx || !open)
            return imui::Result::None;
        LayoutItem(ctx);
        ImGui::SetNextItemOpen(*open, ImGuiCond_Always);
        const bool nowOpen = ImGui::CollapsingHeader(label ? label : "", ImGuiTreeNodeFlags_SpanAvailWidth);
        const bool changed = nowOpen != *open;
        *open = nowOpen;
        return ItemResult(changed);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIFieldPicker(imui::Context* ctx, const char* label, const char* text, imui::Icon icon, Color32 iconColor,
        imui::TextureHandle thumbnail, const char* chip, bool open)
    {
        return XG_ImUIFieldPickerEx(ctx, label, text, icon, iconColor, thumbnail, chip, open, 0.0f);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIFieldPickerEx(imui::Context* ctx, const char* label, const char* text, imui::Icon icon, Color32 iconColor,
        imui::TextureHandle thumbnail, const char* chip, bool open, float thumbnailSize)
    {
        if (!ctx)
            return imui::Result::None;
        const bool large = thumbnailSize > 14.0f;
        const float rowHeight = large ? (std::max)(ImGui::GetFrameHeight(), thumbnailSize + 4.0f) : 0.0f;
        return PropertyRow(ctx, label, [&]
        {
            using namespace imui::detail;
            const float frame = ImGui::GetFrameHeight();
            const float height = large ? rowHeight : frame;
            const float width = ImMax(ImGui::GetContentRegionAvail().x, frame * 3.0f);
            ImGui::InvisibleButton("##picker_field", ImVec2(width, height));
            const ImRect r(ImFloor(ImGui::GetItemRectMin()), ImFloor(ImGui::GetItemRectMax()));
            const bool hovered = ImGui::IsItemHovered();
            ImDrawList* dl = ImGui::GetWindowDrawList();
            dl->AddRectFilled(r.Min, r.Max, open ? FieldBgActive : (hovered ? FieldBgHover : FieldBg), 2.0f);
            const float cell = frame - 2.0f;
            const ImVec2 arrowMin(r.Max.x - cell - 1.0f, r.Min.y + 1.0f);
            dl->AddRectFilled(arrowMin, ImVec2(r.Max.x - 1.0f, r.Max.y - 1.0f), (hovered || open) ? NotchTagHover : NotchTagBg, 2.0f, ImDrawFlags_RoundCornersRight);
            dl->AddLine(ImVec2(arrowMin.x - 0.5f, r.Min.y + 1.0f), ImVec2(arrowMin.x - 0.5f, r.Max.y - 1.0f), NotchDivider, 1.0f);
            const float arrowScale = 0.6f;
            const float arrowSize = ImGui::GetFontSize() * arrowScale;
            ImGui::RenderArrow(dl, ImVec2(ImFloor(arrowMin.x + (cell - arrowSize) * 0.5f), ImFloor(arrowMin.y + (height - 2.0f - arrowSize) * 0.5f + 1.0f)),
                hovered || open ? TextColor : TextDim, ImGuiDir_Down, arrowScale);
            const float cy = (r.Min.y + r.Max.y) * 0.5f;
            float x = r.Min.x + 5.0f;
            if (large)
            {
                const ImRect box(r.Min.x + 2.0f, r.Min.y + 2.0f, r.Min.x + 2.0f + thumbnailSize, r.Min.y + 2.0f + thumbnailSize);
                dl->AddRectFilled(box.Min, box.Max, IM_COL32(0, 0, 0, 60), 2.0f);
                if (thumbnail && thumbnail->Data)
                {
                    const float tw = static_cast<float>((std::max)(thumbnail->Data->Width, 1));
                    const float th = static_cast<float>((std::max)(thumbnail->Data->Height, 1));
                    const float scale = thumbnailSize / (std::max)(tw, th);
                    const ImVec2 half(tw * scale * 0.5f, th * scale * 0.5f);
                    const ImVec2 center = box.GetCenter();
                    dl->AddImageRounded(thumbnail->Data->GetTexRef(), ImVec2(center.x - half.x, center.y - half.y), ImVec2(center.x + half.x, center.y + half.y),
                        ImVec2(0.0f, 0.0f), ImVec2(1.0f, 1.0f), IM_COL32_WHITE, 2.0f);
                }
                else if (icon > imui::Icon::None && icon < imui::Icon::Count)
                {
                    DrawIcon(dl, static_cast<Icon>(icon), box.GetCenter(), ImFloor(thumbnailSize * 0.7f), ToImU32(iconColor));
                }
                x = box.Max.x + 8.0f;
            }
            else if (thumbnail && thumbnail->Data)
            {
                dl->AddImageRounded(thumbnail->Data->GetTexRef(), ImVec2(x, cy - 7.0f), ImVec2(x + 14.0f, cy + 7.0f), ImVec2(0.0f, 0.0f), ImVec2(1.0f, 1.0f),
                    IM_COL32_WHITE, 2.0f);
                x += 19.0f;
            }
            else if (icon > imui::Icon::None && icon < imui::Icon::Count)
            {
                DrawIcon(dl, static_cast<Icon>(icon), ImVec2(x + 7.0f, cy), 12.0f, ToImU32(iconColor));
                x += 19.0f;
            }
            float textRight = arrowMin.x - 6.0f;
            if (chip && *chip)
            {
                ImFont* font = FontSlot(1);
                const float size = font->LegacySize;
                const ImVec2 chipText = font->CalcTextSizeA(size, FLT_MAX, 0.0f, chip);
                const ImVec2 chipMax(ImFloor(arrowMin.x - 5.0f), ImFloor(cy + 7.0f));
                const ImVec2 chipMin(ImFloor(chipMax.x - chipText.x - 12.0f), ImFloor(cy - 7.0f));
                if (chipMin.x > x + 40.0f)
                {
                    dl->AddRectFilled(chipMin, chipMax, NotchTagHover, 7.0f);
                    dl->AddText(font, size, ImVec2(chipMin.x + 6.0f, ImFloor(cy - chipText.y * 0.5f)), TextDim, chip);
                    textRight = chipMin.x - 6.0f;
                }
            }
            const char* shown = text ? text : "";
            const ImVec2 textSize = ImGui::CalcTextSize(shown);
            dl->PushClipRect(ImVec2(x, r.Min.y), ImVec2(ImMax(x, textRight), r.Max.y), true);
            dl->AddText(ImVec2(x, ImFloor(cy - textSize.y * 0.5f)), TextColor, shown);
            dl->PopClipRect();
            DrawFieldFrame(r, hovered, open);
            if (hovered)
                ImGui::SetMouseCursor(ImGuiMouseCursor_Hand);
            return false;
        }, rowHeight);
    }

    XG_MODULE_EXPORT bool XG_ImUIIsRectVisible(imui::Context* ctx, const Rect* rect)
    {
        if (!ctx || !rect)
            return false;
        const Rect r = interop::Load(rect);
        return ImGui::IsRectVisible(ctx->ToScreen(r.min), ctx->ToScreen(r.max));
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIPropertyLabel(imui::Context* ctx, const char* label, const char* value)
    {
        if (!ctx)
            return imui::Result::None;
        return PropertyRow(ctx, label, [&] { ImGui::TextUnformatted(value ? value : ""); return false; });
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIIconToggle(imui::Context* ctx, const char* id, imui::Icon icon, bool* on, Color32 color, const char* text)
    {
        if (!ctx || !on)
            return imui::Result::None;
        const ImU32 col = ToImU32(color);
        const imui::detail::Icon drawIcon = (icon > imui::Icon::None && icon < imui::Icon::Count) ? static_cast<imui::detail::Icon>(icon) : imui::detail::Icon::None;
        LayoutItem(ctx);
        ImGui::BeginGroup();
        ImGui::PushID(id ? id : "##icontoggle");
        const bool pressed = imui::detail::IconButton("##toggle", drawIcon, false, imui::detail::SegButtonSize, *on ? col : imui::detail::WithAlpha(col, 0.3f));
        if (pressed)
            *on = !*on;
        const imui::Result result = ItemResult(pressed);
        if (text && *text)
        {
            ImGui::SameLine(0.0f, 2.0f);
            ImGui::AlignTextToFramePadding();
            ImGui::TextColored(imui::detail::ToVec4(*on ? imui::detail::TextColor : imui::detail::TextDim), "%s", text);
        }
        ImGui::PopID();
        ImGui::EndGroup();
        return result;
    }

    XG_MODULE_EXPORT imui::Result XG_ImUISearchField(imui::Context* ctx, const char* id, char* buffer, int capacity, float width)
    {
        if (!ctx || !buffer || capacity <= 0)
            return imui::Result::None;
        LayoutItem(ctx);
        const bool changed = imui::detail::SearchField(id ? id : "##search", buffer, static_cast<size_t>(capacity),
            width > 0.0f ? width : LayoutFill(ctx, true));
        return ItemResult(changed);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUITextField(imui::Context* ctx, const char* id, const char* hint, char* buffer, int capacity, float width)
    {
        if (!ctx || !buffer || capacity <= 0)
            return imui::Result::None;
        LayoutItem(ctx);
        const float fieldWidth = width > 0.0f ? width : LayoutFill(ctx, true);
        ImGui::PushStyleVar(ImGuiStyleVar_FramePadding, ImVec2(6.0f, 4.0f));
        ImGui::SetNextItemWidth(fieldWidth);
        const bool changed = ImGui::InputTextWithHint(id ? id : "##textfield", hint ? hint : "", buffer, static_cast<size_t>(capacity));
        const imui::Result result = ItemResult(changed);
        ImGui::PopStyleVar();
        imui::detail::DrawFieldFrame(ImRect(ImGui::GetItemRectMin(), ImGui::GetItemRectMax()), ImGui::IsItemHovered(), ImGui::IsItemActive());
        return result;
    }

    namespace
    {
        struct TextFieldCallbackData
        {
            const char* Source;
            imui::TextFieldFlags Flags;
        };

        int TextFieldCallback(ImGuiInputTextCallbackData* data)
        {
            const TextFieldCallbackData* user = static_cast<const TextFieldCallbackData*>(data->UserData);
            if (data->EventFlag == ImGuiInputTextFlags_CallbackAlways && HasFlag(user->Flags, imui::TextFieldFlags::SetText))
            {
                if (std::strcmp(data->Buf, user->Source) != 0)
                {
                    data->DeleteChars(0, data->BufTextLen);
                    data->InsertChars(0, user->Source);
                }
                data->CursorPos = data->SelectionStart = data->SelectionEnd = data->BufTextLen;
            }
            return 0;
        }

        ImGuiKey ToImGuiKey(imui::Key key)
        {
            switch (key)
            {
            case imui::Key::Tab: return ImGuiKey_Tab;
            case imui::Key::Left: return ImGuiKey_LeftArrow;
            case imui::Key::Right: return ImGuiKey_RightArrow;
            case imui::Key::Up: return ImGuiKey_UpArrow;
            case imui::Key::Down: return ImGuiKey_DownArrow;
            case imui::Key::PageUp: return ImGuiKey_PageUp;
            case imui::Key::PageDown: return ImGuiKey_PageDown;
            case imui::Key::Home: return ImGuiKey_Home;
            case imui::Key::End: return ImGuiKey_End;
            case imui::Key::Delete: return ImGuiKey_Delete;
            case imui::Key::Backspace: return ImGuiKey_Backspace;
            case imui::Key::Enter: return ImGuiKey_Enter;
            case imui::Key::Escape: return ImGuiKey_Escape;
            case imui::Key::A: return ImGuiKey_A;
            case imui::Key::C: return ImGuiKey_C;
            case imui::Key::B: return ImGuiKey_B;
            case imui::Key::Space: return ImGuiKey_Space;
            case imui::Key::Insert: return ImGuiKey_Insert;
            case imui::Key::Minus: return ImGuiKey_Minus;
            case imui::Key::Equals: return ImGuiKey_Equal;
            case imui::Key::LeftBracket: return ImGuiKey_LeftBracket;
            case imui::Key::RightBracket: return ImGuiKey_RightBracket;
            case imui::Key::Semicolon: return ImGuiKey_Semicolon;
            case imui::Key::Apostrophe: return ImGuiKey_Apostrophe;
            case imui::Key::Comma: return ImGuiKey_Comma;
            case imui::Key::Period: return ImGuiKey_Period;
            case imui::Key::Slash: return ImGuiKey_Slash;
            case imui::Key::Backslash: return ImGuiKey_Backslash;
            case imui::Key::Grave: return ImGuiKey_GraveAccent;
            default: break;
            }
            const int value = static_cast<int>(key);
            if (value >= static_cast<int>(imui::Key::D) && value <= static_cast<int>(imui::Key::Z))
                return static_cast<ImGuiKey>(ImGuiKey_D + (value - static_cast<int>(imui::Key::D)));
            if (value >= static_cast<int>(imui::Key::Num0) && value <= static_cast<int>(imui::Key::Num9))
                return static_cast<ImGuiKey>(ImGuiKey_0 + (value - static_cast<int>(imui::Key::Num0)));
            if (value >= static_cast<int>(imui::Key::F1) && value <= static_cast<int>(imui::Key::F12))
                return static_cast<ImGuiKey>(ImGuiKey_F1 + (value - static_cast<int>(imui::Key::F1)));
            if (value >= static_cast<int>(imui::Key::Keypad0) && value <= static_cast<int>(imui::Key::Keypad9))
                return static_cast<ImGuiKey>(ImGuiKey_Keypad0 + (value - static_cast<int>(imui::Key::Keypad0)));
            return ImGuiKey_None;
        }
    }

    XG_MODULE_EXPORT imui::Result XG_ImUITextFieldEx(imui::Context* ctx, const char* id, const char* hint, char* buffer, int capacity, float width, imui::TextFieldFlags flags)
    {
        if (!ctx || !buffer || capacity <= 0)
            return imui::Result::None;
        LayoutItem(ctx);
        const float fieldWidth = width > 0.0f ? width : LayoutFill(ctx, true);
        const std::string source(buffer);
        TextFieldCallbackData user{ source.c_str(), flags };
        ImGuiInputTextFlags inputFlags = ImGuiInputTextFlags_CallbackAlways;
        if (HasFlag(flags, imui::TextFieldFlags::CaptureNavKeys))
            inputFlags |= ImGuiInputTextFlags_CallbackCompletion | ImGuiInputTextFlags_CallbackHistory;
        const bool searchIcon = HasFlag(flags, imui::TextFieldFlags::SearchIcon);
        ImGui::PushStyleVar(ImGuiStyleVar_FramePadding, ImVec2(searchIcon ? 22.0f : 6.0f, 4.0f));
        ImGui::SetNextItemWidth(fieldWidth);
        const bool changed = ImGui::InputTextWithHint(id ? id : "##textfield", hint ? hint : "", buffer, static_cast<size_t>(capacity),
            inputFlags, TextFieldCallback, &user);
        const imui::Result result = ItemResult(changed || (HasFlag(flags, imui::TextFieldFlags::SetText) && source != buffer));
        ImGui::PopStyleVar();
        const ImRect field(ImGui::GetItemRectMin(), ImGui::GetItemRectMax());
        imui::detail::DrawFieldFrame(field, ImGui::IsItemHovered(), ImGui::IsItemActive());
        if (searchIcon)
            imui::detail::DrawIcon(ImGui::GetWindowDrawList(), imui::detail::Icon::Search, ImVec2(field.Min.x + 12.0f, field.GetCenter().y), 11.0f, imui::detail::TextDim);
        return result;
    }

    XG_MODULE_EXPORT imui::Result XG_ImUITextBox(imui::Context* ctx, const char* id, const char* hint, char* buffer, int capacity, const Vec2* size, imui::TextFieldFlags flags)
    {
        if (!ctx || !buffer || capacity <= 0)
            return imui::Result::None;
        const Vec2 requested = LoadVec2(size);
        LayoutItem(ctx);
        const ImVec2 padding(6.0f, 4.0f);
        ImVec2 boxSize(requested.x > 0.0f ? requested.x : LayoutFill(ctx, true), requested.y);
        if (requested.y == 0.0f)
        {
            boxSize.y = LayoutFill(ctx, false);
        }
        else if (requested.y < 0.0f)
        {
            const float line = ImGui::GetFontSize();
            const float wrap = (std::max)(boxSize.x - padding.x * 2.0f - ImGui::GetStyle().ScrollbarSize, 1.0f);
            const size_t length = std::strlen(buffer);
            float height = (std::max)(ImGui::CalcTextSize(buffer, buffer + length, false, wrap).y, line);
            if (length > 0 && buffer[length - 1] == '\n')
                height += line;
            boxSize.y = (std::min)(height + padding.y * 2.0f, (std::max)(-requested.y, line + padding.y * 2.0f));
        }
        const std::string source(buffer);
        TextFieldCallbackData user{ source.c_str(), flags };
        const bool submit = HasFlag(flags, imui::TextFieldFlags::SubmitOnEnter);
        ImGuiInputTextFlags inputFlags = static_cast<ImGuiInputTextFlags>(ImGuiInputTextFlags_Multiline) | ImGuiInputTextFlags_WordWrap | ImGuiInputTextFlags_CallbackAlways;
        if (submit)
            inputFlags |= ImGuiInputTextFlags_EnterReturnsTrue | ImGuiInputTextFlags_CtrlEnterForNewLine;
        const char* boxId = id ? id : "##textbox";
        if (ImGui::GetActiveID() == ImGui::GetID(boxId) && ImGui::IsKeyPressed(ImGuiKey_Escape, false))
            ImGui::ClearActiveID();
        ImGui::PushStyleVar(ImGuiStyleVar_FramePadding, padding);
        const bool returned = ImGui::InputTextEx(boxId, hint ? hint : "", buffer, capacity, boxSize, inputFlags, TextFieldCallback, &user);
        imui::Result result = ItemResult(source != buffer);
        if (submit && returned)
            result = result | imui::Result::Submitted;
        ImGui::PopStyleVar();
        imui::detail::DrawFieldFrame(ImRect(ImGui::GetItemRectMin(), ImGui::GetItemRectMax()), ImGui::IsItemHovered(), ImGui::IsItemActive());
        return result;
    }

    XG_MODULE_EXPORT bool XG_ImUIIsKeyPressed(imui::Context* ctx, imui::Key key, bool repeat)
    {
        const ImGuiKey imKey = ToImGuiKey(key);
        return ctx && imKey != ImGuiKey_None && ImGui::IsKeyPressed(imKey, repeat);
    }

    XG_MODULE_EXPORT bool XG_ImUIIsKeyDown(imui::Context* ctx, imui::Key key)
    {
        const ImGuiKey imKey = ToImGuiKey(key);
        return ctx && imKey != ImGuiKey_None && ImGui::IsKeyDown(imKey);
    }

    XG_MODULE_EXPORT imui::KeyModifiers XG_ImUIGetKeyModifiers(imui::Context* ctx)
    {
        if (!ctx)
            return imui::KeyModifiers::None;
        const ImGuiIO& io = ImGui::GetIO();
        imui::KeyModifiers result = imui::KeyModifiers::None;
        if (io.KeyCtrl)
            result = result | imui::KeyModifiers::Ctrl;
        if (io.KeyShift)
            result = result | imui::KeyModifiers::Shift;
        if (io.KeyAlt)
            result = result | imui::KeyModifiers::Alt;
        return result;
    }

    XG_MODULE_EXPORT void XG_ImUIGetInputState(imui::Context* ctx, imui::InputState* out)
    {
        if (!out)
            return;
        *out = imui::InputState{};
        if (!ctx)
            return;
        const ImGuiContext& g = *GImGui;
        out->WantTextInput = ImGui::GetIO().WantTextInput ? 1 : 0;
        out->PopupOpen = g.OpenPopupStack.Size > 0 ? 1 : 0;
        const ImGuiWindow* root = g.NavWindow ? g.NavWindow->RootWindow : nullptr;
        if (!root)
            return;
        for (PanelEntry* entry : _panels)
        {
            if (entry->Removed || !entry->Open)
                continue;
            if (ImGui::FindWindowByName(entry->WindowName.c_str()) == root)
            {
                out->FocusedPanel = entry;
                return;
            }
        }
    }

    XG_MODULE_EXPORT bool XG_ImUIIsItemActive(imui::Context* ctx)
    {
        return ctx && ImGui::IsItemActive();
    }

    XG_MODULE_EXPORT bool XG_ImUIIsAnyItemActive(imui::Context* ctx)
    {
        return ctx && ImGui::IsAnyItemActive();
    }

    XG_MODULE_EXPORT void XG_ImUISetKeyboardFocusHere(imui::Context* ctx)
    {
        if (ctx)
            ImGui::SetKeyboardFocusHere(0);
    }

    XG_MODULE_EXPORT void XG_ImUISetClipboardText(imui::Context*, const char* text)
    {
        if (text && ImGui::GetCurrentContext())
            ImGui::SetClipboardText(text);
    }

    XG_MODULE_EXPORT uint32_t XG_ImUIGetClipboardVersion()
    {
        return imui::detail::platform::ClipboardVersion();
    }

    XG_MODULE_EXPORT const char* XG_ImUIGetClipboardText(imui::Context*)
    {
        const char* text = ImGui::GetCurrentContext() ? ImGui::GetClipboardText() : nullptr;
        return text ? text : "";
    }

    XG_MODULE_EXPORT bool XG_ImUIGetItemRect(imui::Context* ctx, Rect* out)
    {
        if (!ctx || !out)
            return false;
        const ImVec2 origin = ctx->Origin();
        const ImVec2 min = ImGui::GetItemRectMin();
        const ImVec2 max = ImGui::GetItemRectMax();
        interop::Store(out, Rect(Vec2(min.x - origin.x, min.y - origin.y), Vec2(max.x - origin.x, max.y - origin.y)));
        return true;
    }

    XG_MODULE_EXPORT bool XG_ImUIGetCursorPosition(imui::Context* ctx, Vec2* out)
    {
        if (!ctx || !out)
            return false;
        const ImVec2 origin = ctx->Origin();
        const ImVec2 cursor = ImGui::GetCursorScreenPos();
        interop::Store(out, Vec2(cursor.x - origin.x, cursor.y - origin.y));
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUISetCursorX(imui::Context* ctx, float x)
    {
        if (!ctx)
            return;
        const ImVec2 origin = ctx->Origin();
        ImGui::SetCursorScreenPos(ImVec2(origin.x + x, ImGui::GetCursorScreenPos().y));
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIIconFrameButton(imui::Context* ctx, const char* id, imui::Icon icon, Color32 color)
    {
        if (!ctx)
            return imui::Result::None;
        LayoutItem(ctx);
        const float side = ImGui::GetFrameHeight();
        ImGui::Button(id ? id : "##iconbutton", ImVec2(side, side));
        const imui::Result result = ItemResult(false);
        const ImVec2 min = ImGui::GetItemRectMin();
        const ImVec2 max = ImGui::GetItemRectMax();
        ImDrawList* dl = ImGui::GetWindowDrawList();
        dl->AddLine(ImVec2(min.x + 2.0f, max.y - 0.5f), ImVec2(max.x - 2.0f, max.y - 0.5f), imui::detail::SegmentBg, 1.0f);
        if (icon > imui::Icon::None && icon < imui::Icon::Count)
        {
            const ImU32 col = ImGui::GetColorU32(ImGui::ColorConvertU32ToFloat4(ToImU32(color)));
            const ImVec2 center(ImFloor((min.x + max.x) * 0.5f), ImFloor((min.y + max.y) * 0.5f));
            imui::detail::DrawIcon(dl, static_cast<imui::detail::Icon>(icon), center, ImFloor(side * 0.62f), col);
        }
        return result;
    }

    XG_MODULE_EXPORT void XG_ImUISetMouseCursor(imui::Context* ctx, imui::MouseCursor cursor)
    {
        if (!ctx)
            return;
        switch (cursor)
        {
        case imui::MouseCursor::Hand:
            ImGui::SetMouseCursor(ImGuiMouseCursor_Hand);
            break;
        case imui::MouseCursor::NotAllowed:
            ImGui::SetMouseCursor(ImGuiMouseCursor_NotAllowed);
            break;
        case imui::MouseCursor::ResizeHorizontal:
            ImGui::SetMouseCursor(ImGuiMouseCursor_ResizeEW);
            break;
        default:
            ImGui::SetMouseCursor(ImGuiMouseCursor_Arrow);
            break;
        }
    }

    XG_MODULE_EXPORT bool XG_ImUIGetMousePosition(imui::Context* ctx, Vec2* out)
    {
        if (!ctx || !out)
            return false;
        const ImVec2 origin = ctx->Origin();
        const ImVec2 mouse = ImGui::GetMousePos();
        interop::Store(out, Vec2(mouse.x - origin.x, mouse.y - origin.y));
        return true;
    }

    XG_MODULE_EXPORT bool XG_ImUIGetWindowOrigin(imui::Context* ctx, Vec2* out)
    {
        if (!ctx || !out)
            return false;
        const ImVec2 origin = ctx->Origin();
        const ImVec2 window = ImGui::GetWindowViewport()->Pos;
        interop::Store(out, Vec2(origin.x - window.x, origin.y - window.y));
        return true;
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIIconButton(imui::Context* ctx, const char* id, imui::Icon icon, const Vec2* position, float size, Color32 color)
    {
        if (!ctx)
            return imui::Result::None;
        const float side = size > 0.0f ? size : ImGui::GetFrameHeight();
        if (!position)
            LayoutItem(ctx);
        const CursorState restore = CursorState::Save();
        if (position)
            ImGui::SetCursorScreenPos(ctx->ToScreen(interop::Load(position)));
        ImGui::InvisibleButton(id ? id : "##iconbutton", ImVec2(side, side));
        const imui::Result result = ItemResult(false);
        const ImVec2 min = ImGui::GetItemRectMin();
        const ImVec2 max = ImGui::GetItemRectMax();
        ImDrawList* dl = ImGui::GetWindowDrawList();
        if (ImGui::IsItemActive())
            dl->AddRectFilled(min, max, imui::detail::WithAlpha(IM_COL32_WHITE, 0.16f), 4.0f);
        else if (ImGui::IsItemHovered())
            dl->AddRectFilled(min, max, imui::detail::WithAlpha(IM_COL32_WHITE, 0.09f), 4.0f);
        if (icon > imui::Icon::None && icon < imui::Icon::Count)
            imui::detail::DrawIcon(dl, static_cast<imui::detail::Icon>(icon), ImVec2((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f),
                side * 0.62f, ToImU32(color));
        if (position)
            restore.Restore();
        return HasFlag(result, imui::Result::Clicked) ? result | imui::Result::Changed : result;
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIHitArea(imui::Context* ctx, const char* id, const Rect* rect)
    {
        if (!ctx || !rect)
            return imui::Result::None;
        const Rect r = interop::Load(rect);
        if (r.Width() <= 0.0f || r.Height() <= 0.0f)
            return imui::Result::None;
        const CursorState restore = CursorState::Save();
        ImGui::SetCursorScreenPos(ctx->ToScreen(r.min));
        ImGui::SetNextItemAllowOverlap();
        ImGui::InvisibleButton(id ? id : "##hitarea", ImVec2(r.Width(), r.Height()),
            ImGuiButtonFlags_MouseButtonLeft | ImGuiButtonFlags_MouseButtonRight);
        const imui::Result result = ItemResult(false);
        restore.Restore();
        return result;
    }

    XG_MODULE_EXPORT imui::DragHover XG_ImUIDragOverTab(imui::Context* ctx, const char* id, const Rect* rect)
    {
        if (!ctx || !id || !rect || !_itemDrag)
            return imui::DragHover::None;
        const Rect r = interop::Load(rect);
        return DragOverTab(ImGui::GetID(id), ImRect(ctx->ToScreen(r.min), ctx->ToScreen(r.max)));
    }

    XG_MODULE_EXPORT bool XG_ImUIIsMouseOver(imui::Context* ctx, const Rect* rect)
    {
        if (!ctx || !rect)
            return false;
        const Rect r = interop::Load(rect);
        return ImGui::IsMouseHoveringRect(ctx->ToScreen(r.min), ctx->ToScreen(r.max))
            && ImGui::IsWindowHovered(ImGuiHoveredFlags_RootAndChildWindows | ImGuiHoveredFlags_AllowWhenBlockedByActiveItem);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIWindowDragArea(imui::Context* ctx, const char* id, const Rect* rect)
    {
        if (!ctx || !rect)
            return imui::Result::None;
        const Rect r = interop::Load(rect);
        if (r.Width() <= 0.0f || r.Height() <= 0.0f)
            return imui::Result::None;
        const CursorState restore = CursorState::Save();
        ImGui::SetCursorScreenPos(ctx->ToScreen(r.min));
        ImGui::SetNextItemAllowOverlap();
        ImGui::InvisibleButton(id ? id : "##dragarea", ImVec2(r.Width(), r.Height()), ImGuiButtonFlags_MouseButtonLeft);
        const imui::Result result = ItemResult(false);
        if (ImGui::IsItemActivated())
            ImGui::StartMouseMovingWindow(ImGui::GetCurrentWindow());
        restore.Restore();
        return result;
    }

    XG_MODULE_EXPORT void XG_ImUIItemTooltip(imui::Context* ctx, const char* text)
    {
        if (ctx && text && *text && !_itemDrag)
            ImGui::SetItemTooltip("%s", text);
    }

    namespace
    {
        // The item whose hover info shows, or that was clicked and stays quiet until the mouse leaves it.
        struct ItemDetailState
        {
            ImGuiID Id = 0;
            ImGuiID Quiet = 0;
            ImRect Info;
            double Seen = 0.0;
            int Frame = -1;
        };
        ItemDetailState _itemDetail;
        constexpr double ItemDetailGrace = 0.25;
        constexpr float BesideGap = 6.0f;

        ImVec2 PlaceBeside(const ImRect& anchor, const ImVec2& size)
        {
            const ImGuiViewport* viewport = ImGui::GetWindowViewport();
            const ImGuiPlatformMonitor* monitor = (ImGui::GetIO().ConfigFlags & ImGuiConfigFlags_ViewportsEnable) != 0
                ? ImGui::GetViewportPlatformMonitor(const_cast<ImGuiViewport*>(viewport)) : nullptr;
            ImRect area(viewport->WorkPos, ImVec2(viewport->WorkPos.x + viewport->WorkSize.x, viewport->WorkPos.y + viewport->WorkSize.y));
            if (monitor && monitor->WorkSize.x > 0.0f)
                area = ImRect(monitor->WorkPos, ImVec2(monitor->WorkPos.x + monitor->WorkSize.x, monitor->WorkPos.y + monitor->WorkSize.y));
            area.Expand(-4.0f);
            const float right = anchor.Max.x + BesideGap;
            const float left = anchor.Min.x - BesideGap - size.x;
            const float x = right + size.x <= area.Max.x || left < area.Min.x ? right : left;
            return ImVec2(ImFloor((std::max)((std::min)(x, area.Max.x - size.x), area.Min.x)),
                ImFloor((std::max)((std::min)(anchor.Min.y, area.Max.y - size.y), area.Min.y)));
        }
    }

    XG_MODULE_EXPORT void XG_ImUIPlaceBeside(imui::Context* ctx, const Rect* anchor, const Vec2* size, Vec2* outPosition)
    {
        if (!ctx || !anchor || !size || !outPosition)
            return;
        const Rect r = interop::Load(anchor);
        const Vec2 s = LoadVec2(size);
        const ImVec2 origin = ctx->Origin();
        const ImVec2 at = PlaceBeside(ImRect(ctx->ToScreen(r.min), ctx->ToScreen(r.max)), ImVec2(s.x, s.y));
        _comboAim.Card = ImRect(at, ImVec2(at.x + s.x, at.y + s.y));
        interop::Store(outPosition, Vec2(at.x - origin.x, at.y - origin.y));
    }

    XG_MODULE_EXPORT bool XG_ImUIItemDetail(imui::Context* ctx, const char* id, const Vec2* size, Vec2* outPosition)
    {
        if (!ctx || !id || !size || !outPosition)
            return false;
        const ImGuiID key = ImGui::GetID(id);
        const ImRect item(ImGui::GetItemRectMin(), ImGui::GetItemRectMax());
        const bool over = ImGui::IsItemHovered();
        const double now = ImGui::GetTime();
        const int frame = ImGui::GetFrameCount();
        const bool shown = _itemDetail.Id == key && _itemDetail.Frame >= frame - 1;
        if (_itemDetail.Quiet == key && !over)
            _itemDetail.Quiet = 0;
        if (over && ImGui::IsAnyMouseDown())
        {
            _itemDetail.Quiet = key;
            if (shown)
                _itemDetail.Id = 0;
            return false;
        }
        const bool onInfo = shown && ImGui::IsMouseHoveringRect(_itemDetail.Info.Min, _itemDetail.Info.Max, false);
        if (shown)
        {
            if (over || onInfo)
                _itemDetail.Seen = now;
            else if (now - _itemDetail.Seen > ItemDetailGrace || ImGui::IsAnyMouseDown())
            {
                _itemDetail.Id = 0;
                return false;
            }
        }
        else
        {
            if (_itemDetail.Quiet == key || !ImGui::IsItemHovered(ImGuiHoveredFlags_ForTooltip))
                return false;
            _itemDetail.Id = key;
            _itemDetail.Seen = now;
        }
        const Vec2 s = LoadVec2(size);
        const ImVec2 at = PlaceBeside(item, ImVec2(s.x, s.y));
        _itemDetail.Info = ImRect(at, ImVec2(at.x + s.x, at.y + s.y));
        _itemDetail.Frame = frame;
        const ImVec2 origin = ctx->Origin();
        interop::Store(outPosition, Vec2(at.x - origin.x, at.y - origin.y));
        return true;
    }

    // ------------------------------------------------------------
    // Modals
    // ------------------------------------------------------------
    XG_MODULE_EXPORT void XG_ImUIOpenPopup(imui::Context* ctx, const char* id)
    {
        if (ctx && id)
            ImGui::OpenPopup((std::string("###") + id).c_str());
    }

    static bool BeginModalWindow(imui::Context* ctx, const char* id, const char* title, const Vec2* size, bool card)
    {
        if (!ctx || !id)
            return false;
        std::string name = title ? title : "";
        name += "###";
        name += id;
        const Vec2 requested = LoadVec2(size);
        const ImGuiViewport* viewport = ImGui::GetMainViewport();
        ImGui::SetNextWindowPos(viewport->GetCenter(), ImGuiCond_Appearing, ImVec2(0.5f, 0.5f));
        if (requested.x > 0.0f && requested.y <= 0.0f)
            ImGui::SetNextWindowSizeConstraints(ImVec2(requested.x, 0.0f), ImVec2(requested.x, FLT_MAX));
        else
            ImGui::SetNextWindowSize(ImVec2((std::max)(requested.x, 0.0f), (std::max)(requested.y, 0.0f)), ImGuiCond_Appearing);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, card ? ImVec2(0.0f, 0.0f) : ImVec2(14.0f, 12.0f));
        ImGui::PushStyleVar(ImGuiStyleVar_ItemSpacing, ImVec2(8.0f, 6.0f));
        ImGui::PushStyleVar(ImGuiStyleVar_PopupRounding, card ? 0.0f : ImGui::GetStyle().PopupRounding);
        ImGui::PushStyleColor(ImGuiCol_PopupBg, imui::detail::DropdownBg);
        ImGui::PushStyleColor(ImGuiCol_ModalWindowDimBg, IM_COL32(0, 0, 0, 120));
        const bool open = ImGui::BeginPopupModal(name.c_str(), nullptr,
            ImGuiWindowFlags_NoResize | ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_NoCollapse
            | (card ? ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse : ImGuiWindowFlags_None)
            | (requested.y <= 0.0f ? ImGuiWindowFlags_AlwaysAutoResize : ImGuiWindowFlags_None));
        ImGui::PopStyleColor(2);
        ImGui::PopStyleVar(3);
        if (!open)
            return false;
        if (ImGui::IsKeyPressed(ImGuiKey_Escape) && ImGui::IsWindowFocused(ImGuiFocusedFlags_RootAndChildWindows))
            ImGui::CloseCurrentPopup();
        if (card)
            ImGui::PushStyleVar(ImGuiStyleVar_ItemSpacing, ImVec2(0.0f, 0.0f));
        BeginLayout(ctx, false, -1.0f, false);
        return true;
    }

    XG_MODULE_EXPORT bool XG_ImUIBeginModal(imui::Context* ctx, const char* id, const char* title, const Vec2* size)
    {
        return BeginModalWindow(ctx, id, title, size, false);
    }

    XG_MODULE_EXPORT bool XG_ImUIBeginCardModal(imui::Context* ctx, const char* id, const Vec2* size)
    {
        return BeginModalWindow(ctx, id, nullptr, size, true);
    }

    XG_MODULE_EXPORT void XG_ImUIEndModal(imui::Context* ctx)
    {
        if (!ctx)
            return;
        const imui::Context::LayoutFrame* frame = CurrentLayout(ctx);
        if (frame && !frame->Group)
            EndLayout(ctx);
        constexpr ImGuiWindowFlags cardFlags = ImGuiWindowFlags_Modal | ImGuiWindowFlags_NoTitleBar;
        if ((ImGui::GetCurrentWindow()->Flags & cardFlags) == cardFlags)
            ImGui::PopStyleVar();
        ImGui::EndPopup();
    }

    XG_MODULE_EXPORT void XG_ImUICloseModal(imui::Context* ctx)
    {
        if (ctx)
            ImGui::CloseCurrentPopup();
    }

    namespace
    {
        // Places the next popup at position, shifted up and left so it stays inside the main window (or the monitor, for
        // popups of other OS windows and popups taller or wider than the window). The size comes from the popup's window,
        // so the shift starts on its second frame; the first is hidden while it measures itself. A popup that shrinks while
        // it is open (a filtered menu) keeps its top edge.
        void PlacePopup(imui::Context* ctx, ImVec2 position, const Vec2& requested)
        {
            const float margin = 4.0f;
            ImGuiContext& g = *ImGui::GetCurrentContext();
            const bool viewports = (g.IO.ConfigFlags & ImGuiConfigFlags_ViewportsEnable) != 0;
            const ImGuiViewport* main = ImGui::GetMainViewport();
            ImGuiViewport* current = ImGui::GetWindowViewport();
            const ImGuiPlatformMonitor* monitor = viewports ? ImGui::GetViewportPlatformMonitor(current) : nullptr;
            const ImRect window(main->Pos, ImVec2(main->Pos.x + main->Size.x, main->Pos.y + main->Size.y));
            const bool hasMonitor = monitor && monitor->WorkSize.x > 0.0f;
            const ImRect screen = hasMonitor
                ? ImRect(monitor->WorkPos, ImVec2(monitor->WorkPos.x + monitor->WorkSize.x, monitor->WorkPos.y + monitor->WorkSize.y))
                : window;
            ImRect area = current == main ? window : screen;
            if (hasMonitor)
                area.ClipWithFull(screen);

            const float room = hasMonitor ? screen.GetHeight() : main->WorkSize.y;
            const float maxHeight = (std::max)(room - margin * 2.0f, 64.0f);
            ctx->PopupMaxHeight = maxHeight;
            if (requested.x > 0.0f)
                ImGui::SetNextWindowSizeConstraints(ImVec2(requested.x, requested.y > 0.0f ? requested.y : 0.0f),
                    ImVec2(requested.x, requested.y > 0.0f ? requested.y : maxHeight));
            const int index = g.BeginPopupStack.Size;
            ImGuiWindow* popup = index < g.OpenPopupStack.Size ? g.OpenPopupStack[index].Window : nullptr;
            if (popup)
            {
                const ImGuiID anchorX = ImHashStr("##popupanchorx", 0, popup->ID);
                const ImGuiID anchorY = ImHashStr("##popupanchory", 0, popup->ID);
                const bool sameAnchor = popup->WasActive && !popup->Hidden && popup->StateStorage.GetFloat(anchorX, FLT_MAX) == position.x
                    && popup->StateStorage.GetFloat(anchorY, FLT_MAX) == position.y;
                popup->StateStorage.SetFloat(anchorX, position.x);
                popup->StateStorage.SetFloat(anchorY, position.y);
                const ImVec2 size = ImGui::CalcWindowNextAutoFitSize(popup);
                if (size.x > area.GetWidth() - margin * 2.0f || size.y > area.GetHeight() - margin * 2.0f)
                    area = screen;
                position.x = (std::max)((std::min)(position.x, area.Max.x - margin - size.x), area.Min.x + margin);
                position.y = (std::max)((std::min)(position.y, area.Max.y - margin - size.y), area.Min.y + margin);
                if (sameAnchor)
                    position.y = (std::min)(position.y, popup->Pos.y);
            }
            ImGui::SetNextWindowPos(ImVec2(ImFloor(position.x), ImFloor(position.y)), ImGuiCond_Always);
        }
    }

    XG_MODULE_EXPORT float XG_ImUIGetPopupMaxHeight(imui::Context* ctx)
    {
        return ctx ? ctx->PopupMaxHeight : 0.0f;
    }

    XG_MODULE_EXPORT void XG_ImUIKeepPopupOnEscape(imui::Context* ctx, bool keep)
    {
        if (ctx)
            ctx->KeepPopupOnEscape = keep;
    }

    XG_MODULE_EXPORT bool XG_ImUIBeginPopup(imui::Context* ctx, const char* id, const Vec2* position, const Vec2* size)
    {
        return XG_ImUIBeginPopupPadded(ctx, id, position, size, 0.0f);
    }

    XG_MODULE_EXPORT bool XG_ImUIBeginPopupPadded(imui::Context* ctx, const char* id, const Vec2* position, const Vec2* size, float padding)
    {
        if (!ctx || !id)
            return false;
        const bool keepOnEscape = std::exchange(ctx->KeepPopupOnEscape, false);
        const std::string name = std::string("###") + id;
        if (!ImGui::IsPopupOpen(name.c_str()))
            return false;
        const Vec2 requested = LoadVec2(size);
        PlacePopup(ctx, ctx->ToScreen(LoadVec2(position)), requested);
        const float pad = (std::max)(padding, 0.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(pad, pad));
        ImGui::PushStyleVar(ImGuiStyleVar_PopupRounding, 4.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_PopupBorderSize, 1.0f);
        ImGui::PushStyleColor(ImGuiCol_PopupBg, imui::detail::HeaderBg);
        ImGui::PushStyleColor(ImGuiCol_Border, imui::detail::DropdownBorder);
        const bool open = ImGui::BeginPopup(name.c_str(),
            ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_AlwaysAutoResize);
        ImGui::PopStyleColor(2);
        ImGui::PopStyleVar(3);
        if (!open)
            return false;
        // ImGui keeps a popup open on a right press elsewhere while one of its text fields is active.
        const ImGuiContext& g = *ImGui::GetCurrentContext();
        if (ImGui::IsMouseClicked(ImGuiMouseButton_Right) && g.OpenPopupStack.Size == g.BeginPopupStack.Size
            && !ImGui::IsWindowHovered(ImGuiHoveredFlags_RootAndChildWindows | ImGuiHoveredFlags_AllowWhenBlockedByActiveItem | ImGuiHoveredFlags_AllowWhenBlockedByPopup))
            ImGui::CloseCurrentPopup();
        if (!keepOnEscape && ImGui::IsKeyPressed(ImGuiKey_Escape) && ImGui::IsWindowFocused(ImGuiFocusedFlags_RootAndChildWindows))
            ImGui::CloseCurrentPopup();
        BeginLayout(ctx, false, -1.0f, false);
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUIEndPopup(imui::Context* ctx)
    {
        XG_ImUIEndModal(ctx);
    }

    XG_MODULE_EXPORT bool XG_ImUIBeginOverlay(imui::Context* ctx, const char* id, const Vec2* position, const Vec2* size)
    {
        if (!ctx || !id)
            return false;
        const std::string name = std::string("###overlay_") + id;
        const Vec2 requested = LoadVec2(size);
        ImGui::SetNextWindowPos(ctx->ToScreen(LoadVec2(position)), ImGuiCond_Always);
        if (requested.x > 0.0f)
            ImGui::SetNextWindowSizeConstraints(ImVec2(requested.x, requested.y > 0.0f ? requested.y : 0.0f),
                ImVec2(requested.x, requested.y > 0.0f ? requested.y : FLT_MAX));
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
        ImGui::PushStyleVar(ImGuiStyleVar_WindowRounding, 4.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize, 1.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowMinSize, ImVec2(1.0f, 1.0f));
        ImGui::PushStyleColor(ImGuiCol_WindowBg, imui::detail::HeaderBg);
        ImGui::PushStyleColor(ImGuiCol_Border, imui::detail::DropdownBorder);
        ImGui::Begin(name.c_str(), nullptr,
            ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoResize | ImGuiWindowFlags_NoSavedSettings
            | ImGuiWindowFlags_NoFocusOnAppearing | ImGuiWindowFlags_NoNav | ImGuiWindowFlags_NoDocking | ImGuiWindowFlags_NoCollapse
            | ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse | ImGuiWindowFlags_AlwaysAutoResize
            | (_itemDrag ? ImGuiWindowFlags_NoMouseInputs : ImGuiWindowFlags_None));
        ImGui::PopStyleColor(2);
        ImGui::PopStyleVar(4);
        ImGui::BringWindowToDisplayFront(ImGui::GetCurrentWindow());
        BeginLayout(ctx, false, -1.0f, false);
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUIEndOverlay(imui::Context* ctx)
    {
        if (!ctx)
            return;
        const imui::Context::LayoutFrame* frame = CurrentLayout(ctx);
        if (frame && !frame->Group)
            EndLayout(ctx);
        ImGui::End();
    }

    XG_MODULE_EXPORT imui::Result XG_ImUITextArea(imui::Context* ctx, const char* id, const char* text, const Vec2* size)
    {
        if (!ctx)
            return imui::Result::None;
        const char* value = text ? text : "";
        const Vec2 requested = LoadVec2(size);
        LayoutItem(ctx);
        const ImVec2 areaSize(requested.x > 0.0f ? requested.x : LayoutFill(ctx, true), requested.y > 0.0f ? requested.y : LayoutFill(ctx, false));
        ImGui::PushStyleColor(ImGuiCol_FrameBg, imui::detail::AreaBg);
        ImGui::InputTextMultiline(id ? id : "##textarea", const_cast<char*>(value), std::strlen(value) + 1, areaSize, ImGuiInputTextFlags_ReadOnly);
        ImGui::PopStyleColor();
        imui::detail::DrawFieldFrame(ImRect(ImGui::GetItemRectMin(), ImGui::GetItemRectMax()), false, false);
        return ItemResult(false);
    }

    // ------------------------------------------------------------
    // Fonts
    // ------------------------------------------------------------
    XG_MODULE_EXPORT void XG_ImUIPushFontSized(imui::Context* ctx, imui::FontStyle style, float size)
    {
        if (!ctx)
            return;
        static constexpr int FontIndex[] = { 0, 2, 3 };
        const int slot = (style >= imui::FontStyle::Default && style <= imui::FontStyle::Mono) ? FontIndex[static_cast<int>(style)] : 0;
        ImFontAtlas* atlas = ImGui::GetIO().Fonts;
        ImFont* font = slot < atlas->Fonts.Size ? atlas->Fonts[slot] : ImGui::GetFont();
        ImGui::PushFont(font, size > 0.0f ? size : (font ? font->LegacySize : 0.0f));
    }

    XG_MODULE_EXPORT void XG_ImUIPushFont(imui::Context* ctx, imui::FontStyle style)
    {
        XG_ImUIPushFontSized(ctx, style, 0.0f);
    }

    XG_MODULE_EXPORT void XG_ImUIPopFont(imui::Context* ctx)
    {
        if (ctx)
            ImGui::PopFont();
    }

    XG_MODULE_EXPORT void XG_ImUIBeginDisabled(imui::Context* ctx, bool disabled)
    {
        if (!ctx)
            return;
        ImGui::PushStyleVar(ImGuiStyleVar_DisabledAlpha, 0.7f);
        ImGui::BeginDisabled(disabled);
    }

    XG_MODULE_EXPORT void XG_ImUIEndDisabled(imui::Context* ctx)
    {
        if (!ctx)
            return;
        ImGui::EndDisabled();
        ImGui::PopStyleVar();
    }

    XG_MODULE_EXPORT bool XG_ImUITakeRowRightClick(imui::Context* ctx)
    {
        if (!ctx)
            return false;
        return std::exchange(ctx->RowRightClicked, false);
    }

    XG_MODULE_EXPORT bool XG_ImUITakeCardRightClick(imui::Context* ctx)
    {
        if (!ctx)
            return false;
        return std::exchange(ctx->CardRightClicked, false);
    }

    XG_MODULE_EXPORT void XG_ImUISetCardAction(imui::Context* ctx, imui::Icon icon, const char* tooltip, bool enabled)
    {
        if (!ctx)
            return;
        ctx->CardActionIcon = icon;
        ctx->CardActionTooltip = tooltip ? tooltip : "";
        ctx->CardActionEnabled = enabled;
    }

    XG_MODULE_EXPORT bool XG_ImUITakeCardAction(imui::Context* ctx)
    {
        if (!ctx)
            return false;
        return std::exchange(ctx->CardActionClicked, false);
    }

    XG_MODULE_EXPORT void XG_ImUISetCardDrag(imui::Context* ctx, bool enabled)
    {
        if (!ctx)
            return;
        ctx->CardDragEnabled = enabled;
    }

    XG_MODULE_EXPORT bool XG_ImUITakeCardDrag(imui::Context* ctx)
    {
        if (!ctx)
            return false;
        return std::exchange(ctx->CardDragStarted, false);
    }

    XG_MODULE_EXPORT void XG_ImUISetCardMenu(imui::Context* ctx, const char* tooltip)
    {
        if (!ctx)
            return;
        ctx->CardMenuSet = true;
        ctx->CardMenuTooltip = tooltip ? tooltip : "";
    }

    XG_MODULE_EXPORT bool XG_ImUITakeCardMenu(imui::Context* ctx)
    {
        if (!ctx)
            return false;
        return std::exchange(ctx->CardMenuClicked, false);
    }

    XG_MODULE_EXPORT void XG_ImUIAddCardBadge(imui::Context* ctx, const char* text, Color32 color, const char* tooltip)
    {
        if (!ctx || !text || !text[0])
            return;
        ctx->CardBadges.push_back({ text, color, tooltip ? tooltip : "" });
    }

    XG_MODULE_EXPORT void XG_ImUISetMixedValue(imui::Context* ctx, uint32_t mask)
    {
        if (ctx)
            ctx->MixedMask = mask;
    }

    XG_MODULE_EXPORT bool XG_ImUIIsMouseDown(imui::Context* ctx, int button)
    {
        if (!ctx || button < 0 || button >= ImGuiMouseButton_COUNT)
            return false;
        return ImGui::IsMouseDown(button);
    }

    // ------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------
    XG_MODULE_EXPORT void XG_ImUIBeginToolbar(imui::Context* ctx)
    {
        if (!ctx)
            return;
        LayoutItem(ctx);
        ImGui::PushID(ctx->ToolbarCount++);
        imui::detail::BeginHeader();
        BeginLayout(ctx, true, -1.0f, true);
    }

    XG_MODULE_EXPORT void XG_ImUIEndToolbar(imui::Context* ctx)
    {
        if (!ctx)
            return;
        EndLayout(ctx);
        imui::detail::EndHeader();
        ImGui::PopID();
    }

    XG_MODULE_EXPORT void XG_ImUIBeginHorizontal(imui::Context* ctx, float spacing)
    {
        if (ctx)
            BeginLayout(ctx, true, spacing, true);
    }

    XG_MODULE_EXPORT void XG_ImUIEndHorizontal(imui::Context* ctx)
    {
        if (ctx)
            EndLayout(ctx);
    }

    XG_MODULE_EXPORT void XG_ImUIBeginVertical(imui::Context* ctx)
    {
        if (ctx)
            BeginLayout(ctx, false, -1.0f, true);
    }

    XG_MODULE_EXPORT void XG_ImUIEndVertical(imui::Context* ctx)
    {
        if (ctx)
            EndLayout(ctx);
    }

    XG_MODULE_EXPORT void XG_ImUIFlexibleSpace(imui::Context* ctx)
    {
        imui::Context::LayoutFrame* frame = CurrentLayout(ctx);
        if (!frame)
            return;
        const bool horizontal = frame->Horizontal;
        LayoutItem(ctx);
        const float share = LayoutFill(ctx, horizontal);
        ImGui::Dummy(horizontal ? ImVec2(share, 0.0f) : ImVec2(0.0f, share));
    }

    XG_MODULE_EXPORT void XG_ImUISpace(imui::Context* ctx, float pixels)
    {
        if (!ctx || pixels <= 0.0f)
            return;
        imui::Context::LayoutFrame* frame = CurrentLayout(ctx);
        if (frame && frame->Horizontal && frame->Items > 0)
        {
            frame->PendingSpace += pixels;
            return;
        }
        LayoutItem(ctx);
        ImGui::Dummy(frame && frame->Horizontal ? ImVec2(pixels, 0.0f) : ImVec2(0.0f, pixels));
    }

    XG_MODULE_EXPORT void XG_ImUISameLine(imui::Context* ctx, float spacing)
    {
        if (ctx)
            ImGui::SameLine(0.0f, spacing < 0.0f ? -1.0f : spacing);
    }

    XG_MODULE_EXPORT void XG_ImUIAlignRight(imui::Context* ctx, float width)
    {
        if (ctx)
            imui::detail::AlignRight(width);
    }

    XG_MODULE_EXPORT interop::Vec2Abi XG_ImUIAvailableSize(imui::Context* ctx)
    {
        if (!ctx)
            return interop::ToAbi(Vec2());
        const ImVec2 avail = ImGui::GetContentRegionAvail();
        return interop::ToAbi(Vec2(avail.x, avail.y));
    }

    XG_MODULE_EXPORT imui::Result XG_ImUISplitter(imui::Context* ctx, const char* id, float* size, float minSize, float maxSize)
    {
        if (!ctx || !size)
            return imui::Result::None;
        constexpr float Thickness = 4.0f;
        LayoutItem(ctx);
        const ImVec2 p = ImGui::GetCursorScreenPos();
        const float width = (std::max)(ImGui::GetContentRegionAvail().x, 1.0f);
        ImGui::InvisibleButton(id ? id : "##splitter", ImVec2(width, Thickness));
        bool changed = false;
        if (ImGui::IsItemActive())
        {
            const float next = (std::clamp)(*size - ImGui::GetIO().MouseDelta.y, minSize, (std::max)(minSize, maxSize));
            changed = next != *size;
            *size = next;
        }
        const imui::Result result = ItemResult(changed);
        const bool hot = ImGui::IsItemHovered() || ImGui::IsItemActive();
        if (hot)
            ImGui::SetMouseCursor(ImGuiMouseCursor_ResizeNS);
        const float y = p.y + Thickness * 0.5f;
        ImGui::GetWindowDrawList()->AddLine(ImVec2(p.x, y), ImVec2(p.x + width, y), hot ? imui::detail::Accent : imui::detail::Outline, hot ? 2.0f : 1.0f);
        return result;
    }

    XG_MODULE_EXPORT imui::Result XG_ImUISplitterVertical(imui::Context* ctx, const char* id, float* size, float minSize, float maxSize)
    {
        if (!ctx || !size)
            return imui::Result::None;
        constexpr float Thickness = 4.0f;
        LayoutItem(ctx);
        const ImVec2 p = ImGui::GetCursorScreenPos();
        const float height = (std::max)(ImGui::GetContentRegionAvail().y, 1.0f);
        ImGui::InvisibleButton(id ? id : "##vsplitter", ImVec2(Thickness, height));
        bool changed = false;
        if (ImGui::IsItemActive())
        {
            const float next = (std::clamp)(*size + ImGui::GetIO().MouseDelta.x, minSize, (std::max)(minSize, maxSize));
            changed = next != *size;
            *size = next;
        }
        const imui::Result result = ItemResult(changed);
        const bool hot = ImGui::IsItemHovered() || ImGui::IsItemActive();
        if (hot)
            ImGui::SetMouseCursor(ImGuiMouseCursor_ResizeEW);
        const float x = p.x + Thickness * 0.5f;
        ImGui::GetWindowDrawList()->AddLine(ImVec2(x, p.y), ImVec2(x, p.y + height), hot ? imui::detail::Accent : imui::detail::Outline, hot ? 2.0f : 1.0f);
        return result;
    }

    // ------------------------------------------------------------
    // Virtualized lists
    // ------------------------------------------------------------
    XG_MODULE_EXPORT bool XG_ImUIBeginList(imui::Context* ctx, const char* id, const Vec2* size, imui::ListState* state)
    {
        if (!ctx || !state || state->Size < sizeof(imui::ListState) || ctx->ListDepth >= imui::Context::MaxListDepth)
            return false;

        const Vec2 requested = LoadVec2(size);
        LayoutItem(ctx);
        const ImVec2 listSize(requested.x > 0.0f ? requested.x : LayoutFill(ctx, true), requested.y > 0.0f ? requested.y : LayoutFill(ctx, false));
        ImGui::PushStyleColor(ImGuiCol_ChildBg, imui::detail::AreaBg);
        ImGui::BeginChild(id ? id : "##list", listSize, ImGuiChildFlags_None, ImGuiWindowFlags_None);
        ImGui::PopStyleColor();
        ImGui::PushStyleVar(ImGuiStyleVar_ItemSpacing, ImVec2(0.0f, 0.0f));

        const int count = (std::max)(state->Count, 0);
        const float rowHeight = (std::max)(state->RowHeight, 1.0f);
        const float viewHeight = ImGui::GetWindowHeight();
        if (HasFlag(state->Flags, imui::ListFlags::ScrollToFirst) && count > 0)
        {
            const int target = (std::clamp)(state->First, 0, count - 1);
            const float maxScroll = (std::max)(count * rowHeight - viewHeight, 0.0f);
            ImGui::SetScrollY((std::clamp)(target * rowHeight - (viewHeight - rowHeight) * 0.5f, 0.0f, maxScroll));
        }
        const float scrollY = ImGui::GetScrollY();
        const int first = (std::clamp)(static_cast<int>(scrollY / rowHeight), 0, count);
        const int last = (std::clamp)(static_cast<int>((scrollY + viewHeight) / rowHeight) + 1, first, count);
        const bool atBottom = ImGui::GetScrollMaxY() <= 0.0f || scrollY >= ImGui::GetScrollMaxY() - 1.0f;

        state->First = first;
        state->Last = last;
        const bool scrollToBottom = HasFlag(state->Flags, imui::ListFlags::ScrollToBottom);
        const bool noStripes = HasFlag(state->Flags, imui::ListFlags::NoStripes);
        state->Flags = (atBottom ? imui::ListFlags::AtBottom : imui::ListFlags::None) | (noStripes ? imui::ListFlags::NoStripes : imui::ListFlags::None);

        imui::Context::ListFrame& frame = ctx->Lists[ctx->ListDepth++];
        frame.Count = count;
        frame.Last = last;
        frame.RowHeight = rowHeight;
        frame.ScrollToBottom = scrollToBottom;
        frame.NoStripes = noStripes;

        if (first > 0)
            ImGui::Dummy(ImVec2(1.0f, first * rowHeight));
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUIEndList(imui::Context* ctx)
    {
        if (!ctx || ctx->ListDepth <= 0)
            return;
        const imui::Context::ListFrame frame = ctx->Lists[--ctx->ListDepth];
        if (frame.Count > frame.Last)
            ImGui::Dummy(ImVec2(1.0f, (frame.Count - frame.Last) * frame.RowHeight));
        if (frame.ScrollToBottom)
            ImGui::SetScrollHereY(1.0f);
        ImGui::PopStyleVar();
        ImGui::EndChild();
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIBeginListRow(imui::Context* ctx, int index, bool selected)
    {
        if (!ctx || ctx->ListDepth <= 0 || ctx->CanvasDepth >= imui::Context::MaxCanvasDepth)
            return imui::Result::None;
        const float rowHeight = ctx->Lists[ctx->ListDepth - 1].RowHeight;
        const ImVec2 rowMin = ImGui::GetCursorScreenPos();
        const float width = (std::max)(ImGui::GetContentRegionAvail().x, 1.0f);
        const ImVec2 rowMax(rowMin.x + width, rowMin.y + rowHeight);
        if (index % 2 && !selected && !ctx->Lists[ctx->ListDepth - 1].NoStripes)
            ImGui::GetWindowDrawList()->AddRectFilled(rowMin, rowMax, imui::detail::RowAltBg);
        ImGui::PushID(index);
        const bool pressed = ImGui::Selectable("##row", selected, ImGuiSelectableFlags_AllowDoubleClick | ImGuiSelectableFlags_AllowOverlap, ImVec2(width, rowHeight));
        const imui::Result result = ItemResult(pressed) | RowHoverResult(rowMin, rowMax);
        ImGui::PopID();

        ctx->CanvasOrigins[ctx->CanvasDepth++] = rowMin;
        ImGui::GetWindowDrawList()->PushClipRect(rowMin, rowMax, true);
        return result;
    }

    XG_MODULE_EXPORT void XG_ImUIEndListRow(imui::Context* ctx)
    {
        XG_ImUIEndCanvas(ctx);
    }

    XG_MODULE_EXPORT imui::Result XG_ImUIBeginTreeRow(imui::Context* ctx, int index, int depth, imui::TreeRowFlags flags)
    {
        if (!ctx || ctx->ListDepth <= 0 || ctx->CanvasDepth >= imui::Context::MaxCanvasDepth)
            return imui::Result::None;
        if (ctx->TreeRowDepth >= imui::Context::MaxCanvasDepth)
            return imui::Result::None;
        constexpr float Indent = 14.0f;
        constexpr float ArrowWidth = 16.0f;
        const float rowHeight = ctx->Lists[ctx->ListDepth - 1].RowHeight;
        const ImVec2 rowMin = ImGui::GetCursorScreenPos();
        const float width = (std::max)(ImGui::GetContentRegionAvail().x, 1.0f);
        const ImVec2 rowMax(rowMin.x + width, rowMin.y + rowHeight);
        const bool selected = HasFlag(flags, imui::TreeRowFlags::Selected);
        ImDrawList* dl = ImGui::GetWindowDrawList();
        if (index % 2 && !selected)
            dl->AddRectFilled(rowMin, rowMax, imui::detail::RowAltBg);

        ImGui::PushID(index);
        ImGui::Selectable("##row", selected, ImGuiSelectableFlags_AllowDoubleClick | ImGuiSelectableFlags_AllowOverlap, ImVec2(width, rowHeight));
        imui::Result result = ItemResult(false) | RowHoverResult(rowMin, rowMax);

        const float arrowX = rowMin.x + 4.0f + (std::max)(depth, 0) * Indent;
        imui::Context::TreeRowFrame& frame = ctx->TreeRows[ctx->TreeRowDepth++];
        frame = {};
        if (HasFlag(flags, imui::TreeRowFlags::HasChildren))
        {
            ImGui::SetCursorScreenPos(ImVec2(arrowX, rowMin.y));
            if (ImGui::InvisibleButton("##arrow", ImVec2(ArrowWidth, rowHeight)))
                result = result | imui::Result::Changed;
            frame.ArrowLeft = ImVec2(arrowX + 4.0f, rowMin.y + rowHeight * 0.5f);
            frame.ArrowColor = ImGui::IsItemHovered() ? imui::detail::TextColor : imui::detail::TextDim;
            frame.HasArrow = true;
            frame.Expanded = HasFlag(flags, imui::TreeRowFlags::Expanded);
        }
        ImGui::PopID();

        ctx->CanvasOrigins[ctx->CanvasDepth++] = ImVec2(arrowX + ArrowWidth, rowMin.y);
        dl->PushClipRect(rowMin, rowMax, true);
        return result;
    }

    XG_MODULE_EXPORT void XG_ImUIEndTreeRow(imui::Context* ctx)
    {
        if (ctx && ctx->TreeRowDepth > 0)
        {
            const imui::Context::TreeRowFrame& frame = ctx->TreeRows[--ctx->TreeRowDepth];
            if (frame.HasArrow)
            {
                const float x = frame.ArrowLeft.x;
                const float cy = frame.ArrowLeft.y;
                ImDrawList* dl = ImGui::GetWindowDrawList();
                if (frame.Expanded)
                    dl->AddTriangleFilled(ImVec2(x, cy - 3.0f), ImVec2(x + 8.0f, cy - 3.0f), ImVec2(x + 4.0f, cy + 3.0f), frame.ArrowColor);
                else
                    dl->AddTriangleFilled(ImVec2(x + 1.0f, cy - 4.0f), ImVec2(x + 7.0f, cy), ImVec2(x + 1.0f, cy + 4.0f), frame.ArrowColor);
            }
        }
        XG_ImUIEndCanvas(ctx);
    }

    // ------------------------------------------------------------
    // Scroll areas and panel placement
    // ------------------------------------------------------------
    XG_MODULE_EXPORT bool XG_ImUIBeginScrollArea(imui::Context* ctx, const char* id, const Vec2* size, imui::ScrollAreaFlags flags)
    {
        if (!ctx || ctx->ScrollDepth >= imui::Context::MaxScrollDepth)
            return false;

        const Vec2 requested = LoadVec2(size);
        LayoutItem(ctx);
        const ImVec2 areaSize(requested.x > 0.0f ? requested.x : LayoutFill(ctx, true), requested.y > 0.0f ? requested.y : LayoutFill(ctx, false));
        const bool horizontal = HasFlag(flags, imui::ScrollAreaFlags::Horizontal);
        ImGuiWindowFlags windowFlags = horizontal ? ImGuiWindowFlags_HorizontalScrollbar : ImGuiWindowFlags_None;
        if (HasFlag(flags, imui::ScrollAreaFlags::NoScrollbars))
            windowFlags |= ImGuiWindowFlags_NoScrollbar;
        const bool padded = HasFlag(flags, imui::ScrollAreaFlags::Padded);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, padded ? ImVec2(6.0f, 6.0f) : ImVec2(0.0f, 0.0f));
        ImGui::PushStyleColor(ImGuiCol_ChildBg, IM_COL32(0, 0, 0, 0));
        ImGui::BeginChild(id ? id : "##scroll", areaSize, padded ? ImGuiChildFlags_AlwaysUseWindowPadding : ImGuiChildFlags_None, windowFlags);
        ImGui::PopStyleColor();
        ImGui::PopStyleVar();

        if (horizontal && ImGui::IsWindowHovered() && ImGui::GetScrollMaxX() > 0.0f && ImGui::GetScrollMaxY() <= 0.0f)
        {
            const float wheel = ImGui::GetIO().MouseWheel;
            if (wheel != 0.0f)
                ImGui::SetScrollX(ImGui::GetScrollX() - wheel * ImGui::GetFontSize() * 4.0f);
        }

        ctx->ScrollFollow[ctx->ScrollDepth] = HasFlag(flags, imui::ScrollAreaFlags::FollowBottom) && ImGui::GetScrollY() >= ImGui::GetScrollMaxY() - 1.0f;
        ctx->ScrollOrigins[ctx->ScrollDepth++] = ctx->ContentOrigin;
        ctx->ContentOrigin = ImGui::GetCursorScreenPos();
        BeginLayout(ctx, horizontal, -1.0f, false);
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUIEndScrollArea(imui::Context* ctx)
    {
        if (!ctx || ctx->ScrollDepth <= 0)
            return;
        EndLayout(ctx);
        if (ctx->ScrollFollow[ctx->ScrollDepth - 1])
            ImGui::SetScrollHereY(1.0f);
        ImGui::EndChild();
        ctx->ContentOrigin = ctx->ScrollOrigins[--ctx->ScrollDepth];
    }

    XG_MODULE_EXPORT bool XG_ImUIGetScroll(imui::Context* ctx, Vec2* scroll, Vec2* maxScroll)
    {
        if (!ctx || ctx->ScrollDepth <= 0)
            return false;
        if (scroll)
            interop::Store(scroll, Vec2(ImGui::GetScrollX(), ImGui::GetScrollY()));
        if (maxScroll)
            interop::Store(maxScroll, Vec2(ImGui::GetScrollMaxX(), ImGui::GetScrollMaxY()));
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUISetScroll(imui::Context* ctx, const Vec2* scroll)
    {
        if (!ctx || !scroll || ctx->ScrollDepth <= 0)
            return;
        const Vec2 value = interop::Load(scroll);
        ImGui::SetScrollX((std::max)(value.x, 0.0f));
        ImGui::SetScrollY((std::max)(value.y, 0.0f));
    }

    XG_MODULE_EXPORT void XG_ImUIScrollToRect(imui::Context* ctx, const Rect* rect)
    {
        if (!ctx || !rect)
            return;
        const Rect r = interop::Load(rect);
        ImGui::ScrollToRect(ImGui::GetCurrentWindow(), ImRect(ctx->ToScreen(r.min), ctx->ToScreen(r.max)),
            ImGuiScrollFlags_KeepVisibleEdgeX | ImGuiScrollFlags_KeepVisibleEdgeY);
    }

    XG_MODULE_EXPORT bool XG_ImUIBeginRegion(imui::Context* ctx, const char* id, const Rect* rect, Vec2* contentSize)
    {
        if (!ctx || !rect || ctx->RegionDepth >= imui::Context::MaxRegionDepth)
            return false;
        const Rect r = interop::Load(rect);
        if (r.Width() <= 0.0f || r.Height() <= 0.0f)
            return false;

        const int depth = ctx->RegionDepth++;
        _regionCursors[depth] = CursorState::Save();
        imui::Context::RegionFrame& frame = ctx->Regions[depth];
        frame.ContentOrigin = ctx->ContentOrigin;
        frame.CanvasDepth = ctx->CanvasDepth;
        std::copy(std::begin(ctx->CanvasOrigins), std::end(ctx->CanvasOrigins), std::begin(frame.CanvasOrigins));

        ImGui::SetCursorScreenPos(ctx->ToScreen(r.min));
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
        ImGui::PushStyleColor(ImGuiCol_ChildBg, IM_COL32(0, 0, 0, 0));
        ImGui::BeginChild(id ? id : "##region", ImVec2(r.Width(), r.Height()), ImGuiChildFlags_None,
            ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse);
        ImGui::PopStyleColor();
        ImGui::PopStyleVar();

        if (contentSize)
        {
            const ImVec2 content = ImGui::GetCurrentWindow()->ContentSize;
            interop::Store(contentSize, Vec2(content.x, content.y));
        }
        ctx->CanvasDepth = 0;
        ctx->ContentOrigin = ImGui::GetCursorScreenPos();
        BeginLayout(ctx, false, -1.0f, false);
        return true;
    }

    XG_MODULE_EXPORT void XG_ImUIEndRegion(imui::Context* ctx)
    {
        if (!ctx || ctx->RegionDepth <= 0)
            return;
        EndLayout(ctx);
        ImGui::EndChild();
        const int depth = --ctx->RegionDepth;
        const imui::Context::RegionFrame& frame = ctx->Regions[depth];
        ctx->ContentOrigin = frame.ContentOrigin;
        ctx->CanvasDepth = frame.CanvasDepth;
        std::copy(std::begin(frame.CanvasOrigins), std::end(frame.CanvasOrigins), std::begin(ctx->CanvasOrigins));
        _regionCursors[depth].Restore();
    }

    XG_MODULE_EXPORT bool XG_ImUIBeginCard(imui::Context* ctx, const char* id, const char* title, imui::Icon icon, imui::TextureHandle texture, Color32 iconColor, bool* open)
    {
        if (!ctx)
            return false;
        if (ctx->CardDepth >= imui::Context::MaxCardDepth)
        {
            ++ctx->CardOverflow;
            return false;
        }

        constexpr float HeaderHeight = 22.0f;
        LayoutItem(ctx);
        const float width = (std::max)(ImGui::GetContentRegionAvail().x, 1.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
        ImGui::PushStyleVar(ImGuiStyleVar_ChildRounding, 4.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_ChildBorderSize, 1.0f);
        ImGui::PushStyleColor(ImGuiCol_ChildBg, imui::detail::CardBg);
        ImGui::PushStyleColor(ImGuiCol_Border, imui::detail::CardBorder);
        ImGui::BeginChild(id ? id : "##card", ImVec2(width, 0.0f), ImGuiChildFlags_AutoResizeY | ImGuiChildFlags_Borders,
            ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse);
        ImGui::PopStyleColor(2);
        ImGui::PopStyleVar(3);

        const imui::Icon actionIcon = std::exchange(ctx->CardActionIcon, imui::Icon::None);
        const bool hasAction = actionIcon > imui::Icon::None && actionIcon < imui::Icon::Count;
        const bool dragEnabled = std::exchange(ctx->CardDragEnabled, false);
        const bool hasMenu = std::exchange(ctx->CardMenuSet, false);
        std::vector<imui::Context::CardBadge> badges = std::move(ctx->CardBadges);
        ctx->CardBadges.clear();
        constexpr float ActionWidth = 24.0f;
        constexpr float MenuWidth = 22.0f;
        ctx->CardActionClicked = false;
        ctx->CardDragStarted = false;
        ctx->CardMenuClicked = false;

        const ImVec2 p = ImGui::GetCursorScreenPos();
        const float headerWidth = (std::max)(ImGui::GetContentRegionAvail().x, 1.0f);
        const float menuWidth = hasMenu ? MenuWidth : 0.0f;
        const float actionWidth = hasAction ? ActionWidth : 0.0f;
        const float toggleWidth = (std::max)(headerWidth - menuWidth - actionWidth, 1.0f);
        const bool released = ImGui::InvisibleButton("##card_header", ImVec2(toggleWidth, HeaderHeight));
        const ImGuiID headerId = ImGui::GetItemID();
        const bool headerHovered = ImGui::IsItemHovered();
        const bool hovered = (open || dragEnabled) && headerHovered;
        bool rightClicked = headerHovered && ImGui::IsMouseReleased(ImGuiMouseButton_Right);
        if (dragEnabled)
        {
            ImGuiStorage* storage = ImGui::GetStateStorage();
            if (ImGui::IsItemActivated())
                storage->SetBool(headerId, false);
            const bool dragged = storage->GetBool(headerId, false);
            if (ImGui::IsItemActive() && !dragged && ImGui::IsMouseDragging(ImGuiMouseButton_Left))
            {
                storage->SetBool(headerId, true);
                ctx->CardDragStarted = true;
            }
            if (headerHovered)
                ImGui::SetMouseCursor(ImGuiMouseCursor_Hand);
            if (open && released && !storage->GetBool(headerId, false))
                *open = !*open;
        }
        else if (open && ImGui::IsItemClicked(ImGuiMouseButton_Left))
            *open = !*open;
        bool actionHovered = false;
        if (hasAction)
        {
            ImGui::SameLine(0.0f, 0.0f);
            ImGui::InvisibleButton("##card_action", ImVec2(actionWidth, HeaderHeight));
            actionHovered = ImGui::IsItemHovered();
            rightClicked = rightClicked || (actionHovered && ImGui::IsMouseReleased(ImGuiMouseButton_Right));
            if (ctx->CardActionEnabled && ImGui::IsItemClicked(ImGuiMouseButton_Left))
                ctx->CardActionClicked = true;
            if (actionHovered && !ctx->CardActionTooltip.empty())
                ImGui::SetTooltip("%s", ctx->CardActionTooltip.c_str());
        }
        bool menuHovered = false;
        if (hasMenu)
        {
            ImGui::SameLine(0.0f, 0.0f);
            ImGui::InvisibleButton("##card_menu", ImVec2(menuWidth, HeaderHeight));
            menuHovered = ImGui::IsItemHovered();
            if (ImGui::IsItemClicked(ImGuiMouseButton_Left))
                ctx->CardMenuClicked = true;
            if (menuHovered && !ctx->CardMenuTooltip.empty())
                ImGui::SetTooltip("%s", ctx->CardMenuTooltip.c_str());
        }
        ctx->CardRightClicked = rightClicked;
        const bool bodyOpen = !open || *open;

        ImDrawList* dl = ImGui::GetWindowDrawList();
        const ImVec2 q(p.x + headerWidth, p.y + HeaderHeight);
        dl->AddRectFilled(p, q, hovered ? imui::detail::CardHeaderHov : imui::detail::CardHeaderBg, 4.0f,
            bodyOpen ? ImDrawFlags_RoundCornersTop : ImDrawFlags_RoundCornersAll);
        if (hasMenu)
        {
            const ImVec2 mc(q.x - MenuWidth * 0.5f - 2.0f, p.y + HeaderHeight * 0.5f);
            if (menuHovered)
                dl->AddRectFilled(ImVec2(mc.x - 9.0f, mc.y - 9.0f), ImVec2(mc.x + 9.0f, mc.y + 9.0f), imui::detail::ButtonHover, 3.0f);
            imui::detail::DrawIcon(dl, imui::detail::Icon::Kebab, mc, 14.0f, menuHovered ? imui::detail::TextColor : imui::detail::TextDim);
        }
        if (hasAction)
        {
            const ImVec2 ac(q.x - menuWidth - ActionWidth * 0.5f - 2.0f, p.y + HeaderHeight * 0.5f);
            const bool live = ctx->CardActionEnabled;
            if (actionHovered && live)
                dl->AddRectFilled(ImVec2(ac.x - 10.0f, ac.y - 9.0f), ImVec2(ac.x + 10.0f, ac.y + 9.0f), imui::detail::ButtonHover, 3.0f);
            const ImU32 actionColor = !live ? IM_COL32(140, 140, 140, 90) : actionHovered ? imui::detail::TextColor : imui::detail::TextDim;
            imui::detail::DrawIcon(dl, static_cast<imui::detail::Icon>(actionIcon), ac, 14.0f, actionColor);
        }
        if (bodyOpen)
            dl->AddLine(ImVec2(p.x, q.y - 0.5f), ImVec2(q.x, q.y - 0.5f), imui::detail::SegmentBg);
        const float cy = p.y + HeaderHeight * 0.5f;
        float x = p.x + 8.0f;
        if (dragEnabled)
        {
            const ImU32 dot = hovered ? imui::detail::TextColor : imui::detail::TextDim;
            for (int row = -1; row <= 1; ++row)
                for (int col = 0; col < 2; ++col)
                    dl->AddRectFilled(ImVec2(p.x + 5.0f + col * 3.0f, cy + row * 3.0f - 0.5f), ImVec2(p.x + 6.5f + col * 3.0f, cy + row * 3.0f + 1.0f), dot);
            x += 5.0f;
        }
        if (open)
        {
            const ImU32 arrow = imui::detail::TextDim;
            if (*open)
                dl->AddTriangleFilled(ImVec2(x - 1.0f, cy - 2.5f), ImVec2(x + 7.0f, cy - 2.5f), ImVec2(x + 3.0f, cy + 2.5f), arrow);
            else
                dl->AddTriangleFilled(ImVec2(x + 1.0f, cy - 4.0f), ImVec2(x + 6.0f, cy), ImVec2(x + 1.0f, cy + 4.0f), arrow);
            x += 14.0f;
        }
        constexpr float IconSize = 14.0f;
        if (texture && texture->Data)
        {
            dl->AddImage(texture->Data->GetTexRef(), ImVec2(x, cy - IconSize * 0.5f), ImVec2(x + IconSize, cy + IconSize * 0.5f));
            x += IconSize + 6.0f;
        }
        else if (icon > imui::Icon::None && icon < imui::Icon::Count)
        {
            imui::detail::DrawIcon(dl, static_cast<imui::detail::Icon>(icon), ImVec2(x + IconSize * 0.5f, cy), IconSize, ToImU32(iconColor));
            x += IconSize + 6.0f;
        }
        if (title && title[0])
        {
            XG_ImUIPushFont(ctx, imui::FontStyle::Bold);
            dl->AddText(ImVec2(x, IM_ROUND(cy - ImGui::GetFontSize() * 0.5f)), imui::detail::TextColor, title);
            x += ImGui::CalcTextSize(title).x + 8.0f;
            XG_ImUIPopFont(ctx);
        }
        if (!badges.empty())
        {
            float right = q.x - menuWidth - actionWidth - 6.0f;
            const float badgeHeight = 16.0f;
            for (auto it = badges.rbegin(); it != badges.rend(); ++it)
            {
                const ImVec2 size = ImGui::CalcTextSize(it->Text.c_str());
                const float w = size.x + 12.0f;
                if (right - w < x)
                    break;
                const ImVec2 bmin(right - w, IM_ROUND(cy - badgeHeight * 0.5f));
                const ImVec2 bmax(right, bmin.y + badgeHeight);
                const Color32 c = it->Color;
                dl->AddRectFilled(bmin, bmax, IM_COL32(c.r, c.g, c.b, 40), badgeHeight * 0.5f);
                dl->AddRect(bmin, bmax, IM_COL32(c.r, c.g, c.b, 150), badgeHeight * 0.5f);
                dl->AddText(ImVec2(bmin.x + 6.0f, IM_ROUND(cy - size.y * 0.5f)), IM_COL32(c.r, c.g, c.b, 255), it->Text.c_str());
                if (headerHovered && !it->Tooltip.empty() && ImGui::IsMouseHoveringRect(bmin, bmax))
                    ImGui::SetTooltip("%s", it->Tooltip.c_str());
                right -= w + 4.0f;
            }
        }

        imui::Context::CardFrame& frame = ctx->Cards[ctx->CardDepth++];
        frame.Origin = ctx->ContentOrigin;
        frame.BodyOpen = bodyOpen;
        if (bodyOpen)
        {
            ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(6.0f, 4.0f));
            ImGui::BeginChild("##card_body", ImVec2(headerWidth, 0.0f), ImGuiChildFlags_AutoResizeY | ImGuiChildFlags_AlwaysUseWindowPadding,
                ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_NoScrollWithMouse);
            ImGui::PopStyleVar();
            ctx->ContentOrigin = ImGui::GetCursorScreenPos();
            BeginLayout(ctx, false, -1.0f, false);
        }
        return bodyOpen;
    }

    XG_MODULE_EXPORT void XG_ImUIEndCard(imui::Context* ctx)
    {
        if (!ctx)
            return;
        if (ctx->CardOverflow > 0)
        {
            --ctx->CardOverflow;
            return;
        }
        if (ctx->CardDepth <= 0)
            return;
        const imui::Context::CardFrame frame = ctx->Cards[--ctx->CardDepth];
        if (frame.BodyOpen)
        {
            EndLayout(ctx);
            ImGui::EndChild();
        }
        ImGui::EndChild();
        ctx->ContentOrigin = frame.Origin;
    }

    XG_MODULE_EXPORT bool XG_ImUIGetPanelPlacement(imui::Context* ctx, imui::PanelPlacement* out)
    {
        if (!ctx || !out || !ctx->PanelWindow)
            return false;
        const imui::PanelPlacement current = interop::Load(out);
        if (current.Size < sizeof(imui::PanelPlacement))
            return false;

        const auto toRect = [](const ImVec2& pos, const ImVec2& size) { return Rect::FromXYWH(pos.x, pos.y, size.x, size.y); };
        ImGuiWindow* window = ctx->PanelWindow;
        imui::PanelPlacement placement;
        placement.Window = toRect(window->Pos, window->Size);
        placement.DockNode = placement.Window;
        placement.DockSpace = placement.Window;
        if (window->DockIsActive && window->DockNode)
        {
            ImGuiDockNode* root = ImGui::DockNodeGetRootNode(window->DockNode);
            placement.DockNode = toRect(window->DockNode->Pos, window->DockNode->Size);
            placement.DockSpace = toRect(root->Pos, root->Size);
            placement.Flags = placement.Flags | imui::PanelPlacementFlags::Docked;
        }
        else if (const FoldedGroup* group = FoldedGroupOf(ctx->Panel); group && window->RootWindow == window)
        {
            const bool fullscreen = _openedFullscreen;
            _openedFullscreen = false;
            const ImRect rect = OpenedRect(*group);
            _openedFullscreen = fullscreen;
            placement.DockNode = toRect(rect.Min, rect.GetSize());
            placement.DockSpace = toRect(_stripArea.Min, _stripArea.GetSize());
            placement.Flags = placement.Flags | imui::PanelPlacementFlags::Docked;
        }
        if (window->Viewport == ImGui::GetMainViewport())
            placement.Flags = placement.Flags | imui::PanelPlacementFlags::MainViewport;
        interop::Store(out, placement);
        return true;
    }

    // ------------------------------------------------------------
    // Vertical tabs in an auto-hide strip
    // ------------------------------------------------------------
    XG_MODULE_EXPORT imui::StripTabsPlace XG_ImUIBeginStripTabs(imui::Context* ctx, const imui::StripTabsDesc* desc, imui::StripTabsInfo* info)
    {
        using Place = imui::StripTabsPlace;
        if (!ctx || !desc || !info || !ctx->Panel || !ctx->Panel->Strip.Active || ctx->Panel->Strip.Used
            || desc->Size < sizeof(imui::StripTabsDesc) || info->Size < sizeof(imui::StripTabsInfo)
            || ctx->CanvasDepth >= imui::Context::MaxCanvasDepth || ImGui::GetCurrentWindow()->RootWindow != ctx->PanelWindow)
            return Place::Panel;
        constexpr float EdgeTolerance = 8.0f;
        constexpr float TabsWidth = 32.0f;
        const imui::Context::LayoutFrame* frame = CurrentLayout(ctx);
        const ImGuiWindowTempData& dc = ImGui::GetCurrentWindow()->DC;
        const float x = frame && frame->Horizontal && frame->Items > 0 && !dc.IsSameLine ? dc.CursorPosPrevLine.x + frame->Spacing : dc.CursorPos.x;
        const ImRect panel = ctx->PanelWindow->Rect();
        if (x > panel.Min.x + EdgeTolerance && x + TabsWidth < panel.Max.x)
            return Place::Panel;
        const FoldedGroupView view = FoldedView(ctx->Panel);
        if (!view.Window)
            return Place::Panel;

        imui::StripTabs& tabs = ctx->Panel->Strip;
        tabs.Used = true;
        const imui::StripTabsDesc heights = interop::Load(desc);
        tabs.Labelled = ImCeil(heights.Labelled);
        tabs.Icons = ImCeil(heights.Icons);
        tabs.Compact = ImCeil(heights.Compact);
        if (tabs.Body < 1.0f)
            return Place::Hidden;

        const ImVec2 min = tabs.BodyMin;
        const float height = view.Level == 0 ? tabs.Labelled : view.Level == 1 ? tabs.Icons : tabs.Compact;
        imui::StripTabsInfo result;
        result.Level = view.Level;
        result.Right = view.Right ? 1 : 0;
        result.Bounds = Rect::FromXYWH(min.x - ctx->ContentOrigin.x, min.y - ctx->ContentOrigin.y, StripWidth, height);
        interop::Store(info, result);
        ImGui::Begin(view.Window->Name, nullptr, view.Window->Flags);
        ImGui::PushID(ctx->Panel);
        ImGui::PushClipRect(min, ImVec2(min.x + StripWidth, min.y + ImFloor(tabs.Body)), true);
        ctx->CanvasOrigins[ctx->CanvasDepth++] = min;
        return Place::Strip;
    }

    XG_MODULE_EXPORT void XG_ImUIStripTabClicked(imui::Context* ctx, bool selected)
    {
        if (!ctx || !ctx->Panel || !ctx->Panel->Strip.Used)
            return;
        if (_opened != ctx->Panel)
            OpenFolded(ctx->Panel, true);
        else if (selected)
            CloseFolded();
    }

    XG_MODULE_EXPORT void XG_ImUIEndStripTabs(imui::Context* ctx)
    {
        if (!ctx || ctx->CanvasDepth <= 0)
            return;
        --ctx->CanvasDepth;
        ImGui::PopClipRect();
        ImGui::PopID();
        ImGui::End();
    }

    // ------------------------------------------------------------
    // Immediate drawing
    // ------------------------------------------------------------
    XG_MODULE_EXPORT imui::Result XG_ImUIBeginCanvas(imui::Context* ctx, const char* id, const Vec2* size, Rect* outRect)
    {
        if (!ctx || ctx->CanvasDepth >= imui::Context::MaxCanvasDepth)
            return imui::Result::None;

        const Vec2 requested = LoadVec2(size);
        LayoutItem(ctx);
        const ImVec2 canvasSize(requested.x > 0.0f ? requested.x : LayoutFill(ctx, true), requested.y > 0.0f ? requested.y : LayoutFill(ctx, false));
        ImGui::SetNextItemAllowOverlap();
        ImGui::InvisibleButton(id ? id : "##canvas", canvasSize,
            ImGuiButtonFlags_MouseButtonLeft | ImGuiButtonFlags_MouseButtonRight | ImGuiButtonFlags_MouseButtonMiddle);
        const imui::Result result = ItemResult(false);

        const ImVec2 min = ImGui::GetItemRectMin();
        const ImVec2 max = ImGui::GetItemRectMax();
        if (outRect)
        {
            const Rect bounds(Vec2(min.x - ctx->ContentOrigin.x, min.y - ctx->ContentOrigin.y), Vec2(max.x - ctx->ContentOrigin.x, max.y - ctx->ContentOrigin.y));
            interop::Store(outRect, bounds);
        }

        ctx->CanvasOrigins[ctx->CanvasDepth++] = min;
        ImGui::GetWindowDrawList()->PushClipRect(min, max, true);
        return result;
    }

    XG_MODULE_EXPORT void XG_ImUIEndCanvas(imui::Context* ctx)
    {
        if (!ctx || ctx->CanvasDepth <= 0)
            return;
        ImGui::GetWindowDrawList()->PopClipRect();
        --ctx->CanvasDepth;
    }

    XG_MODULE_EXPORT void XG_ImUICanvasInput(imui::Context* ctx, imui::CanvasInputState* state)
    {
        if (!ctx || !state || state->Size < sizeof(imui::CanvasInputState) || ctx->CanvasDepth <= 0)
            return;
        using Flags = imui::CanvasInputFlags;
        const ImGuiIO& io = ImGui::GetIO();
        const bool hovered = ImGui::IsItemHovered(ImGuiHoveredFlags_AllowWhenBlockedByActiveItem);
        const bool active = ImGui::IsItemActive();
        if (hovered)
        {
            ImGui::SetItemKeyOwner(ImGuiKey_MouseWheelY);
            ImGui::SetItemKeyOwner(ImGuiKey_MouseWheelX);
        }
        constexpr Flags down[] = { Flags::LeftDown, Flags::RightDown, Flags::MiddleDown };
        constexpr Flags pressed[] = { Flags::LeftPressed, Flags::RightPressed, Flags::MiddlePressed };
        constexpr Flags released[] = { Flags::LeftReleased, Flags::RightReleased, Flags::MiddleReleased };
        Flags flags = hovered ? Flags::Hovered : Flags::None;
        for (int button = 0; button < 3; ++button)
        {
            if (active && ImGui::IsMouseDown(button))
                flags = flags | down[button];
            if (hovered && ImGui::IsMouseClicked(button))
                flags = flags | pressed[button];
            if (ImGui::IsMouseReleased(button))
                flags = flags | released[button];
        }
        if (hovered && ImGui::IsMouseDoubleClicked(ImGuiMouseButton_Left))
            flags = flags | Flags::LeftDoubleClicked;
        const ImVec2 origin = ctx->Origin();
        state->Flags = flags;
        state->MousePosition = Vec2(io.MousePos.x - origin.x, io.MousePos.y - origin.y);
        state->MouseDelta = Vec2(io.MouseDelta.x, io.MouseDelta.y);
        state->Wheel = hovered ? io.MouseWheel : 0.0f;
        state->WheelX = hovered ? io.MouseWheelH : 0.0f;
    }

    XG_MODULE_EXPORT void XG_ImUISetDrawLayer(imui::Context* ctx, imui::DrawLayer layer)
    {
        if (ctx)
            ctx->Layer = layer == imui::DrawLayer::Foreground ? imui::DrawLayer::Foreground : imui::DrawLayer::Panel;
    }

    XG_MODULE_EXPORT void XG_ImUIPushClipRect(imui::Context* ctx, const Rect* rect, bool intersectWithCurrent)
    {
        if (!ctx)
            return;
        const Rect r = LoadRect(rect);
        ctx->DrawList()->PushClipRect(ctx->ToScreen(r.min), ctx->ToScreen(r.max), intersectWithCurrent);
    }

    XG_MODULE_EXPORT void XG_ImUIPopClipRect(imui::Context* ctx)
    {
        if (ctx)
            ctx->DrawList()->PopClipRect();
    }

    XG_MODULE_EXPORT void XG_ImUIDrawLine(imui::Context* ctx, const Vec2* from, const Vec2* to, Color32 color, float thickness)
    {
        if (ctx)
            ctx->DrawList()->AddLine(ctx->ToScreen(LoadVec2(from)), ctx->ToScreen(LoadVec2(to)), ToImU32(color), thickness > 0.0f ? thickness : 1.0f);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawRect(imui::Context* ctx, const Rect* rect, Color32 color, float rounding, float thickness)
    {
        if (!ctx)
            return;
        const Rect r = LoadRect(rect);
        ctx->DrawList()->AddRect(ctx->ToScreen(r.min), ctx->ToScreen(r.max), ToImU32(color), rounding, 0, thickness > 0.0f ? thickness : 1.0f);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawRectFilled(imui::Context* ctx, const Rect* rect, Color32 color, float rounding)
    {
        if (!ctx)
            return;
        const Rect r = LoadRect(rect);
        ctx->DrawList()->AddRectFilled(ctx->ToScreen(r.min), ctx->ToScreen(r.max), ToImU32(color), rounding);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawColorBox(imui::Context* ctx, const Rect* rect, Color32 color)
    {
        if (!ctx)
            return;
        const Rect r = LoadRect(rect);
        imui::detail::DrawColorBox(ctx->DrawList(), ImRect(ctx->ToScreen(r.min), ctx->ToScreen(r.max)), ImGui::ColorConvertU32ToFloat4(ToImU32(color)), 2.0f);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawCircle(imui::Context* ctx, const Vec2* center, float radius, Color32 color, float thickness)
    {
        if (ctx)
            ctx->DrawList()->AddCircle(ctx->ToScreen(LoadVec2(center)), radius, ToImU32(color), 0, thickness > 0.0f ? thickness : 1.0f);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawCircleFilled(imui::Context* ctx, const Vec2* center, float radius, Color32 color)
    {
        if (ctx)
            ctx->DrawList()->AddCircleFilled(ctx->ToScreen(LoadVec2(center)), radius, ToImU32(color));
    }

    XG_MODULE_EXPORT void XG_ImUIDrawTriangleFilled(imui::Context* ctx, const Vec2* a, const Vec2* b, const Vec2* c, Color32 color)
    {
        if (ctx)
            ctx->DrawList()->AddTriangleFilled(ctx->ToScreen(LoadVec2(a)), ctx->ToScreen(LoadVec2(b)), ctx->ToScreen(LoadVec2(c)), ToImU32(color));
    }

    XG_MODULE_EXPORT void XG_ImUIDrawPolyline(imui::Context* ctx, const Vec2* points, int count, Color32 color, bool closed, float thickness)
    {
        if (!ctx || !points || count < 2)
            return;
        ImVector<ImVec2> screen;
        screen.resize(count);
        for (int i = 0; i < count; ++i)
            screen[i] = ctx->ToScreen(interop::Load(points + i));
        ctx->DrawList()->AddPolyline(screen.Data, count, ToImU32(color), closed ? ImDrawFlags_Closed : ImDrawFlags_None, thickness > 0.0f ? thickness : 1.0f);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawText(imui::Context* ctx, const Vec2* position, Color32 color, const char* text)
    {
        if (ctx && text)
            ctx->DrawList()->AddText(ctx->ToScreen(LoadVec2(position)), ToImU32(color), text);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawTextRotated(imui::Context* ctx, const Vec2* position, Color32 color, const char* text, int quarterTurns)
    {
        if (!ctx || !text || !text[0])
            return;
        DrawRotatedText(ctx->DrawList(), ctx->ToScreen(LoadVec2(position)), ToImU32(color), text, ((quarterTurns % 4) + 4) % 4);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawIcon(imui::Context* ctx, imui::Icon icon, const Vec2* center, float size, Color32 color)
    {
        if (!ctx || icon <= imui::Icon::None || icon >= imui::Icon::Count)
            return;
        imui::detail::DrawIcon(ctx->DrawList(), static_cast<imui::detail::Icon>(icon), ctx->ToScreen(LoadVec2(center)), size, ToImU32(color));
    }

    XG_MODULE_EXPORT void XG_ImUIDrawImage(imui::Context* ctx, imui::TextureHandle texture, const Rect* rect, const Vec2* uv0, const Vec2* uv1, Color32 tint)
    {
        if (!ctx || !texture || !texture->Data)
            return;
        const Rect r = LoadRect(rect);
        ctx->DrawList()->AddImage(texture->Data->GetTexRef(), ctx->ToScreen(r.min), ctx->ToScreen(r.max),
            ToImVec2(LoadVec2(uv0)), ToImVec2(LoadVec2(uv1)), ToImU32(tint));
    }

    XG_MODULE_EXPORT void XG_ImUIDrawImageRounded(imui::Context* ctx, imui::TextureHandle texture, const Rect* rect, const Vec2* uv0, const Vec2* uv1, Color32 tint, float rounding)
    {
        if (!ctx || !texture || !texture->Data)
            return;
        const Rect r = LoadRect(rect);
        ctx->DrawList()->AddImageRounded(texture->Data->GetTexRef(), ctx->ToScreen(r.min), ctx->ToScreen(r.max),
            ToImVec2(LoadVec2(uv0)), ToImVec2(LoadVec2(uv1)), ToImU32(tint), rounding);
    }

    XG_MODULE_EXPORT void XG_ImUIDrawExternalTexture(imui::Context* ctx, uint64_t textureId, const Rect* rect, const Vec2* uv0, const Vec2* uv1, Color32 tint)
    {
        if (!ctx || textureId == 0)
            return;
        const Rect r = LoadRect(rect);
        ctx->DrawList()->AddImage(ImTextureRef(static_cast<ImTextureID>(textureId)), ctx->ToScreen(r.min), ctx->ToScreen(r.max),
            ToImVec2(LoadVec2(uv0)), ToImVec2(LoadVec2(uv1)), ToImU32(tint));
    }

    XG_MODULE_EXPORT void XG_ImUIStyleToColor(imui::StyleColor token, Color32* outColor)
    {
        if (!outColor)
            return;
        using namespace imui::detail;
        static const ImU32 colors[static_cast<int>(imui::StyleColor::Count)] =
        {
            TextColor, TextDim, TextSelected, Accent, AccentHover, Selection, ActiveObject,
            PanelBg, PanelHeaderBg, AreaBg, HeaderBg, ToolbarBg, ViewportBg, Outline,
            IconColor, IconObject, IconData, IconComponent, IconMaterial, IconWarning,
            AxisX, AxisY, AxisZ, Grid,
            TextOnAccent, PanelHeaderHov,
            TopBarBg, SegmentBg, ButtonBg, ButtonHover, DropdownBorder,
        };
        const int index = static_cast<int>(token);
        interop::Store(outColor, ToColor32(index >= 0 && index < static_cast<int>(imui::StyleColor::Count) ? colors[index] : TextColor));
    }

    XG_MODULE_EXPORT interop::Vec2Abi XG_ImUIMeasureText(const char* text)
    {
        if (!text || !ImGui::GetCurrentContext())
            return interop::Vec2Abi{ 0.0f, 0.0f };
        const ImVec2 size = ImGui::CalcTextSize(text);
        return interop::Vec2Abi{ size.x, size.y };
    }

    // ------------------------------------------------------------
    // Scene views
    // ------------------------------------------------------------
    XG_MODULE_EXPORT imui::Result XG_ImUISceneView(imui::Context* ctx, const char* id, const Vec2* size, imui::SceneViewState* state)
    {
        if (!ctx || !state || state->Size < sizeof(imui::SceneViewState))
            return imui::Result::None;

        Rect rect;
        const imui::Result result = XG_ImUIBeginCanvas(ctx, id ? id : "##sceneview", size, &rect);
        if (ctx->CanvasDepth <= 0)
            return result;

        ImGuiIO& io = ImGui::GetIO();
        const bool hovered = HasFlag(result, imui::Result::Hovered);
        bool active = HasFlag(result, imui::Result::Active);
        // A right press beside an open popup closes it and moves the camera at once, instead of only closing it.
        if (!hovered && !active && ImGui::GetCurrentContext()->OpenPopupStack.Size > 0 && ImGui::IsMouseClicked(ImGuiMouseButton_Right)
            && !ImGui::IsMouseDown(ImGuiMouseButton_Left) && !ImGui::IsMouseDown(ImGuiMouseButton_Middle)
            && ImGui::IsItemHovered(ImGuiHoveredFlags_AllowWhenBlockedByPopup | ImGuiHoveredFlags_AllowWhenBlockedByActiveItem | ImGuiHoveredFlags_AllowWhenOverlapped))
        {
            ImGuiWindow* window = ImGui::GetCurrentWindow();
            ImGui::ClosePopupsOverWindow(window, false);
            ImGui::SetActiveID(ImGui::GetItemID(), window);
            ImGui::GetCurrentContext()->ActiveIdMouseButton = ImGuiMouseButton_Right;
            ImGui::FocusWindow(window);
            active = true;
        }
        if (hovered)
            ImGui::SetItemKeyOwner(ImGuiKey_MouseWheelY);

        const ImVec2 origin = ctx->Origin();
        const Vec2 delta(io.MouseDelta.x, io.MouseDelta.y);
        state->PixelSize = Vec2(rect.Width() * io.DisplayFramebufferScale.x, rect.Height() * io.DisplayFramebufferScale.y);
        state->MousePosition = Vec2(io.MousePos.x - origin.x, io.MousePos.y - origin.y);
        state->DragLeft = active && ImGui::IsMouseDown(ImGuiMouseButton_Left) ? delta : Vec2();
        state->DragRight = active && ImGui::IsMouseDown(ImGuiMouseButton_Right) ? delta : Vec2();
        state->DragMiddle = active && ImGui::IsMouseDown(ImGuiMouseButton_Middle) ? delta : Vec2();
        state->Wheel = hovered ? io.MouseWheel : 0.0f;
        state->Flags = (hovered ? imui::SceneViewFlags::Hovered : imui::SceneViewFlags::None)
            | (active ? imui::SceneViewFlags::Active : imui::SceneViewFlags::None)
            | (active && ImGui::IsMouseDown(ImGuiMouseButton_Left) ? imui::SceneViewFlags::LeftDown : imui::SceneViewFlags::None)
            | (active && ImGui::IsMouseDown(ImGuiMouseButton_Right) ? imui::SceneViewFlags::RightDown : imui::SceneViewFlags::None)
            | (active && ImGui::IsMouseDown(ImGuiMouseButton_Middle) ? imui::SceneViewFlags::MiddleDown : imui::SceneViewFlags::None);

        const Rect local(Vec2(0.0f, 0.0f), Vec2(rect.Width(), rect.Height()));
        const Vec2 uv0(0.0f, 0.0f);
        const Vec2 uv1(1.0f, 1.0f);
        if (state->TextureId != 0)
        {
            XG_ImUIDrawExternalTexture(ctx, state->TextureId, &local, &uv0, &uv1, Color32(255, 255, 255, 255));
        }
        else
        {
            XG_ImUIDrawRectFilled(ctx, &local, ToColor32(imui::detail::ViewportBg), imui::detail::AreaRounding);
            const char* text = state->Placeholder ? state->Placeholder : "No view";
            const ImVec2 textSize = ImGui::CalcTextSize(text);
            const Vec2 textPos((rect.Width() - textSize.x) * 0.5f, (rect.Height() - textSize.y) * 0.5f);
            XG_ImUIDrawText(ctx, &textPos, ToColor32(imui::detail::TextDim), text);
        }
        if (hovered || active)
            XG_ImUIDrawRect(ctx, &local, ToColor32(active ? imui::detail::Accent : imui::detail::WithAlpha(imui::detail::Accent, 0.5f)), 0.0f, 1.0f);

        XG_ImUIEndCanvas(ctx);
        return result;
    }

    // ------------------------------------------------------------
    // Textures
    // ------------------------------------------------------------
    XG_MODULE_EXPORT imui::TextureHandle XG_ImUICreateTexture(const uint8_t* rgba, int width, int height)
    {
        if (!rgba || width <= 0 || height <= 0 || !ImGui::GetCurrentContext())
            return nullptr;
        auto* entry = new imui::TextureEntry();
        entry->Data = IM_NEW(ImTextureData)();
        entry->Data->Create(ImTextureFormat_RGBA32, width, height);
        for (int y = 0; y < height; ++y)
            std::memcpy(entry->Data->GetPixelsAt(0, y), rgba + static_cast<size_t>(y) * width * 4, static_cast<size_t>(width) * 4);
        ImGui::RegisterUserTexture(entry->Data);
        _textures.push_back(entry);
        return entry;
    }

    XG_MODULE_EXPORT void XG_ImUIDestroyTexture(imui::TextureHandle texture)
    {
        auto it = std::find(_textures.begin(), _textures.end(), texture);
        if (it == _textures.end())
            return;
        if (texture->Data && ImGui::GetCurrentContext())
        {
            const uint64_t id = static_cast<uint64_t>(texture->Data->GetTexID());
            if (id != 0)
                if (UIRenderTarget* target = imui::detail::HostRenderTarget())
                    target->DestroyUITexture(id);
            ImGui::UnregisterUserTexture(texture->Data);
            IM_DELETE(texture->Data);
        }
        _textures.erase(it);
        delete texture;
    }
}
