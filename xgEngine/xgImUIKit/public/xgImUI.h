// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// xgImUIKit: immediate-mode UI (docking panels, widgets, immediate drawing) for tools and game runtime.
// This is the only native header other projects include; xgImUIGui.hpp adds a header-only C++ layer on top.
// ABI rules: XG_MODULE_EXPORT functions, struct arguments by const pointer (read with interop::Load), descriptor
// structs start with a uint32_t Size and only grow at the end, UTF-8 const char*.
// Coordinates are logical pixels. Draw positions are relative to the current canvas, or to the panel content origin
// when no canvas is open.
#pragma once
#include "xgBase.h"
#include "xgColor.h"
#include "xgInteropUtil.h"
#include "xgRect.h"
#include "xgVec2.h"

#include <cstdint>

namespace xg
{
    class Window;
    class UIRenderTarget;
    class PlatformServices;
    struct xgEvent;
}

namespace xg::imui
{
    inline constexpr uint32_t ApiVersion = 70;

    struct Context;
    struct PanelEntry;
    struct MenuItemEntry;
    struct TextureEntry;
    using PanelHandle = PanelEntry*;
    using MenuItemHandle = MenuItemEntry*;
    using TextureHandle = TextureEntry*;

    // Every widget returns a combination of these bits.
    enum class Result : uint8_t
    {
        None          = 0,
        Changed       = 1 << 0,
        Clicked       = 1 << 1,
        Hovered       = 1 << 2,
        Active        = 1 << 3,
        DoubleClicked = 1 << 4,
        RightClicked  = 1 << 5,
        // A text box's Enter (TextFieldFlags::SubmitOnEnter). ApiVersion 32.
        Submitted     = 1 << 6,
    };
    XG_ENABLE_FLAGS(Result)

    enum class DockSlot : int32_t
    {
        Floating = 0,
        Center,
        Left,
        Right,
        Bottom,
    };

    enum class PanelFlags : uint8_t
    {
        None        = 0,
        NoScrollbar = 1 << 0,
        NoPadding   = 1 << 1,
        StartClosed = 1 << 2,
        // Covers the main window's work area: no title, tab, docking, moving or resizing.
        FillViewport = 1 << 3,
        // A floating tool palette (ApiVersion 33): no title bar, never docked, resizable; the content draws its own header
        // and moves the window with XG_ImUIWindowDragArea.
        Palette      = 1 << 4,
        // With FillViewport (ApiVersion 68): covers the whole main window, with its bars, and shows in front of its panels.
        Cover        = 1 << 5,
    };
    XG_ENABLE_FLAGS(PanelFlags)

    // Kit fonts: Noto Sans, Noto Sans Bold and Noto Sans Mono. Order is part of the ABI: append only.
    enum class FontStyle : int32_t
    {
        Default = 0,
        Bold,
        Mono,
    };

    enum class DrawLayer : int32_t
    {
        Panel = 0,
        Foreground,
    };

    // Built-in icon set. Order is part of the ABI: append only.
    enum class Icon : int32_t
    {
        None = 0,
        Hierarchy, SceneGrid, Game, Inspector, Project, Console, Lighting,
        Plus, Search, Star, Folder, Kebab, Account, Cloud, Branch,
        Play, Pause, Step,
        Hand, Move, Rotate, Scale, Rect, Transform,
        PivotCenter, PivotLocal, Globe, Magnet, Sphere, Wire, TwoD,
        Audio, Effects, EyeOff, Gizmo, Stats,
        Scene, Camera, Light, Mesh, Object, Component, Physics,
        Data, Material, Script,
        Info, Warning, Error,
        WinMinimize, WinMaximize, WinRestore, WinClose,
        Image, Trash,
        Cards,
        Tag, File, Filter, Sort, View,
        Lock, Unlock,
        Clock, Stack,
        PlayWindow,
        Settings, Code, Save,
        // ApiVersion 24.
        Eye, FolderOpen, Link,
        // ApiVersion 25.
        Group, GroupOpen,
        // ApiVersion 27.
        Blocks,
        // ApiVersion 28.
        Actor,
        // ApiVersion 31.
        Cursor,
        // ApiVersion 32.
        Message,
        // ApiVersion 33.
        Dismount, Mount,
        // ApiVersion 37.
        Split,
        // ApiVersion 38.
        CSharpFile, ShaderFile,
        // ApiVersion 39.
        Compact, Expand,
        // ApiVersion 40.
        Pin,
        // ApiVersion 41.
        MarkdownFile,
        // ApiVersion 43.
        Puzzle, PuzzleUpright,
        // ApiVersion 47.
        Prefab,
        // ApiVersion 51.
        Undo, Redo,
        // ApiVersion 53: an audio clip (waveform bars) and an audio event (two beamed notes).
        Wave, Note,
        // ApiVersion 57: Submesh is one part of a mesh.
        Copy, Paste, Duplicate, Keyboard, Submesh,
        // ApiVersion 59: a Choreo Graph, a Step, a bookmark, its compositions, a subpage and a signal.
        Graph, StepAsset, Bookmark, Sequence, Selector, Pick, Parallel, Repeat, Join, Subpage, Signal,
        // ApiVersion 61: a light bulb, a spotlight with its cone and a sun with parallel rays.
        PointLight, SpotLight, DirectionalLight,
        // ApiVersion 63: a UI Document, a UI Theme, a font and the elements of UI Documents.
        UIDocument, UITheme, Font, UICanvas, UIRow, UIColumn, UIGrid, UIStack, UIScroll, UIList,
        UIText, UIButton, UIProgress, UISlider, UIToggle, UIInput,
        // ApiVersion 66: four corners pointing out (Fullscreen) and in (FullscreenExit).
        Fullscreen, FullscreenExit,
        // ApiVersion 67: a pin lying on its side (Pin upright).
        Unpin,
        Count
    };

    // Keys for XG_ImUIIsKeyPressed. Order is part of the ABI: append only.
    enum class Key : int32_t
    {
        None = 0,
        Tab, Left, Right, Up, Down, PageUp, PageDown, Home, End, Delete, Backspace, Enter, Escape,
        // ApiVersion 41.
        A, C,
        // ApiVersion 42.
        B, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
        Num0, Num1, Num2, Num3, Num4, Num5, Num6, Num7, Num8, Num9,
        F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
        Space, Insert, Minus, Equals, LeftBracket, RightBracket, Semicolon, Apostrophe, Comma, Period, Slash, Backslash, Grave,
        Keypad0, Keypad1, Keypad2, Keypad3, Keypad4, Keypad5, Keypad6, Keypad7, Keypad8, Keypad9,
        Count
    };

    // Keyboard routing state for this frame (XG_ImUIGetInputState, ApiVersion 42).
    struct InputState
    {
        PanelHandle FocusedPanel = nullptr; // registered panel whose window has keyboard focus
        uint8_t WantTextInput = 0;          // a text field is being edited
        uint8_t PopupOpen = 0;              // a popup, flyout or modal is open
        uint8_t Reserved[6] = {};
    };

    // OS mouse cursor shapes for XG_ImUISetMouseCursor (ApiVersion 50).
    enum class MouseCursor : int32_t
    {
        Arrow = 0,
        Hand = 1,
        NotAllowed = 2,
        // ApiVersion 62.
        ResizeHorizontal = 3,
    };

    // Modifier keys held down (XG_ImUIGetKeyModifiers, ApiVersion 32).
    enum class KeyModifiers : uint8_t
    {
        None  = 0,
        Ctrl  = 1 << 0,
        Shift = 1 << 1,
        Alt   = 1 << 2,
    };
    XG_ENABLE_FLAGS(KeyModifiers)

    enum class TextFieldFlags : uint8_t
    {
        None           = 0,
        // Replaces the text being edited with the buffer's content and puts the caret at its end (after a programmatic edit).
        SetText        = 1 << 0,
        // Tab, Up and Down stay with the caller (autocomplete) instead of moving focus or navigating.
        CaptureNavKeys = 1 << 1,
        // Text boxes: Enter reports Submitted and Shift+Enter or Ctrl+Enter adds a line. ApiVersion 32.
        SubmitOnEnter  = 1 << 2,
        // Single-line fields: a magnifier icon at the left. ApiVersion 55.
        SearchIcon     = 1 << 3,
    };
    XG_ENABLE_FLAGS(TextFieldFlags)

    // Theme tokens. Order is part of the ABI: append only.
    enum class StyleColor : int32_t
    {
        Text = 0,
        TextDim,
        TextSelected,
        Accent,
        AccentHover,
        Selection,
        ActiveObject,
        PanelBg,
        PanelHeaderBg,
        AreaBg,
        HeaderBg,
        ToolbarBg,
        ViewportBg,
        Outline,
        Icon,
        IconObject,
        IconData,
        IconComponent,
        IconMaterial,
        IconWarning,
        AxisX,
        AxisY,
        AxisZ,
        Grid,
        TextOnAccent,
        PanelHeaderHover,
        TopBarBg,
        SegmentBg,
        Button,
        ButtonHover,
        Border,
        Count
    };

    enum class HostFlags : uint8_t
    {
        None           = 0,
        // The editor shell: title bar, main menu, dock layout from panel slots, shell bars and theme.
        EditorShell    = 1 << 0,
        // Panels dragged outside the main window become OS windows. Needs Platform and a render target with surfaces.
        MultiViewport  = 1 << 1,
        // Editor theme and window frame (title bar, window buttons, resize edges) without the rest of the shell.
        CustomFrame    = 1 << 2,
    };
    XG_ENABLE_FLAGS(HostFlags)

    enum class SceneViewFlags : uint8_t
    {
        None       = 0,
        Hovered    = 1 << 0,
        Active     = 1 << 1,
        LeftDown   = 1 << 2,
        RightDown  = 1 << 3,
        MiddleDown = 1 << 4,
    };
    XG_ENABLE_FLAGS(SceneViewFlags)

    // Bars of the editor shell whose content an application draws (ApiVersion 15).
    enum class ShellBar : int32_t
    {
        Toolbar = 0,
        StatusBar,
    };

    using PanelGUIFn = void (*)(Context* ctx, void* user);
    using PanelEventFn = void (*)(void* user);
    using MenuFn = void (*)(void* user);

    // Host setup, owned by the application module that drives the frame.
    struct HostDesc
    {
        uint32_t Size;
        Window* MainWindow;
        UIRenderTarget* RenderTarget;
        HostFlags Flags;
        const char* FontDirectory;
        PlatformServices* Platform;
        // Window layout file (relative to the working directory). Null = "imgui.ini"; "" = don't load or save a layout.
        const char* LayoutFile;
    };

    struct PanelDesc
    {
        uint32_t Size;
        const char* Title;
        const char* MenuPath;
        DockSlot Slot;
        Icon PanelIcon;
        PanelFlags Flags;
        PanelGUIFn OnGUI;
        PanelEventFn OnOpen;
        PanelEventFn OnClose;
        void* User;
        Rect InitialRect;
    };

    // Scene view input/output. Set TextureId (and optionally Placeholder) before the call; read the rest after.
    // The owner reads PixelSize and the input, resizes/renders its view, and the texture shows from the next call.
    struct SceneViewState
    {
        uint32_t Size = sizeof(SceneViewState);
        uint64_t TextureId = 0;
        const char* Placeholder = nullptr;
        Vec2 PixelSize;
        Vec2 MousePosition;
        Vec2 DragLeft;
        Vec2 DragRight;
        Vec2 DragMiddle;
        float Wheel = 0.0f;
        SceneViewFlags Flags = SceneViewFlags::None;

        bool Hovered() const noexcept { return HasFlag(Flags, SceneViewFlags::Hovered); }
        bool Active() const noexcept { return HasFlag(Flags, SceneViewFlags::Active); }
        int PixelWidth() const noexcept { return static_cast<int>(PixelSize.x); }
        int PixelHeight() const noexcept { return static_cast<int>(PixelSize.y); }
    };

    // XG_ImUICanvasInput (ApiVersion 59). Per mouse button: Pressed and DoubleClicked over the canvas, Released anywhere,
    // Down while the press began on the canvas.
    enum class CanvasInputFlags : uint32_t
    {
        None                = 0,
        Hovered             = 1 << 0,
        LeftDown            = 1 << 1,
        RightDown           = 1 << 2,
        MiddleDown          = 1 << 3,
        LeftPressed         = 1 << 4,
        RightPressed        = 1 << 5,
        MiddlePressed       = 1 << 6,
        LeftReleased        = 1 << 7,
        RightReleased       = 1 << 8,
        MiddleReleased      = 1 << 9,
        LeftDoubleClicked   = 1 << 10,
    };
    XG_ENABLE_FLAGS(CanvasInputFlags)

    struct CanvasInputState
    {
        uint32_t Size = sizeof(CanvasInputState);
        CanvasInputFlags Flags = CanvasInputFlags::None;
        // Canvas space.
        Vec2 MousePosition;
        Vec2 MouseDelta;
        float Wheel = 0.0f;
        float WheelX = 0.0f;
    };

    // XG_ImUIFieldNumbers (ApiVersion 21).
    enum class NumberFieldFlags : uint8_t
    {
        None    = 0,
        // Clamp to [Min, Max] and draw a range line per element.
        Range   = 1 << 0,
        // Whole numbers (values still pass as floats).
        Integer = 1 << 1,
        // 3 or 4 elements are a colour: a swatch (click for a picker) comes before them.
        Color   = 1 << 2,
        // Three decimals instead of two, for values whose small steps matter.
        Fine    = 1 << 3,
    };
    XG_ENABLE_FLAGS(NumberFieldFlags)

    // How XG_ImUIFieldNumbers draws its elements. NotchTags: one tag per element, comma separated, each optionally
    // "name=#rrggbb" ("x,y,z", "deg", "near=#c8a040, far=#a060c8"); null or empty draws no tags. Tags without a colour:
    // x/y/z/w and r/g/b/a use the axis colours, anything else a stable colour derived from its text.
    struct NumberFieldStyle
    {
        uint32_t Size = sizeof(NumberFieldStyle);
        NumberFieldFlags Flags = NumberFieldFlags::None;
        float Min = 0.0f;
        float Max = 0.0f;
        const char* NotchTags = nullptr;
        // Elements that only show their value (bit i = element i), dimmed (ApiVersion 62).
        uint32_t ReadOnlyMask = 0;
    };

    enum class ListFlags : uint8_t
    {
        None           = 0,
        ScrollToBottom = 1 << 0,
        AtBottom       = 1 << 1,
        // Rows draw no alternating background (the caller tints rows itself). ApiVersion 16.
        NoStripes      = 1 << 2,
        // ListState::First is an input: scrolls so that row sits in the middle of the list (applied next frame). ApiVersion 46.
        ScrollToFirst  = 1 << 3,
    };
    XG_ENABLE_FLAGS(ListFlags)

    // Virtualized list input/output. Set Count and RowHeight (and ScrollToBottom) before BeginList; read First, Last
    // and AtBottom after. Submit rows First..Last-1 with BeginListRow/EndListRow; the rest is padded, not laid out.
    struct ListState
    {
        uint32_t Size = sizeof(ListState);
        int32_t Count = 0;
        float RowHeight = 22.0f;
        int32_t First = 0;
        int32_t Last = 0;
        ListFlags Flags = ListFlags::None;

        bool AtBottom() const noexcept { return HasFlag(Flags, ListFlags::AtBottom); }
    };

    enum class TreeRowFlags : uint8_t
    {
        None        = 0,
        HasChildren = 1 << 0,
        Expanded    = 1 << 1,
        Selected    = 1 << 2,
    };
    XG_ENABLE_FLAGS(TreeRowFlags)

    enum class ScrollAreaFlags : uint8_t
    {
        None       = 0,
        // Content is a row that scrolls horizontally (and vertically on overflow); the wheel scrolls X when nothing overflows vertically.
        Horizontal = 1 << 0,
        // 6 px padding around the content.
        Padded     = 1 << 1,
        // Stays scrolled to the bottom while it was at the bottom, so new content stays in view (ApiVersion 32).
        FollowBottom = 1 << 2,
        // Scrolls with the wheel (and SetScroll) but never shows scrollbars (ApiVersion 39).
        NoScrollbars = 1 << 3,
    };
    XG_ENABLE_FLAGS(ScrollAreaFlags)

    enum class PanelPlacementFlags : uint8_t
    {
        None         = 0,
        Docked       = 1 << 0,
        MainViewport = 1 << 1,
    };
    XG_ENABLE_FLAGS(PanelPlacementFlags)

    // A dragged item over a tab (ApiVersion 69): Opens is said once, after the mouse rested on the tab.
    enum class DragHover : int32_t
    {
        None = 0,
        Resting,
        Opens,
    };

    // The vertical tabs of a panel folded by Auto Hide are drawn in its strip (ApiVersion 67). StripTabsDesc is the height they
    // need with names, as icons and as icons closer together. StripTabsInfo says which of the three to draw (Level 0 to 2), on
    // which side the strip is, and where the tabs go in the panel's draw space.
    struct StripTabsDesc
    {
        uint32_t Size = sizeof(StripTabsDesc);
        float Labelled = 0.0f;
        float Icons = 0.0f;
        float Compact = 0.0f;
    };

    struct StripTabsInfo
    {
        uint32_t Size = sizeof(StripTabsInfo);
        int32_t Level = 0;
        int32_t Right = 0;
        Rect Bounds;
    };

    enum class StripTabsPlace : int32_t
    {
        // Not folded: the panel draws its tabs itself.
        Panel = 0,
        // Folded and not showing them now: draw nothing.
        Hidden,
        // Draw them now, (0,0) is the strip's place for them, and call XG_ImUIEndStripTabs.
        Strip,
    };

    enum class PanelCorner : uint32_t
    {
        TopLeft = 0,
        TopRight,
        BottomLeft,
        BottomRight,
    };

    // A palette attached to another panel (ApiVersion 40): its window keeps Offset from Target's Corner (the same corner
    // of both windows), stays inside Target and is hidden while Target isn't shown. Target null in SetPanelAttach = the
    // panel under the palette's centre, picked on the next draw (nothing there = not attached).
    struct PanelAttach
    {
        uint32_t Size = sizeof(PanelAttach);
        PanelCorner Corner = PanelCorner::TopLeft;
        PanelHandle Target = nullptr;
        Vec2 Offset;
    };

    // Where a panel is in the main window (ApiVersion 68), relative to the window's top left corner. Content is the room
    // under the tabs of the dock node it is in and Fullscreen the one it would fill as a fullscreen panel, both only while
    // it is Docked in the main dock area. Shown is the panel whose tab shows in that node, or null.
    struct PanelPlace
    {
        uint32_t Size = sizeof(PanelPlace);
        uint32_t Docked = 0;
        Rect Content;
        Rect Fullscreen;
        Vec2 Viewport;
        PanelHandle Shown = nullptr;
    };

    // Where the current panel is, in screen coordinates. DockNode is the panel's own dock node and DockSpace the root
    // node of its dock tree (both equal to Window when floating), so comparing them tells which side it is docked on.
    struct PanelPlacement
    {
        uint32_t Size = sizeof(PanelPlacement);
        Rect Window;
        Rect DockNode;
        Rect DockSpace;
        PanelPlacementFlags Flags = PanelPlacementFlags::None;

        bool Docked() const noexcept { return HasFlag(Flags, PanelPlacementFlags::Docked); }
    };
}

namespace xg
{
    XG_MODULE_EXPORT uint32_t XG_ImUIGetApiVersion();

    // Host
    XG_MODULE_EXPORT bool XG_ImUIHostInit(const imui::HostDesc* desc);
    XG_MODULE_EXPORT void XG_ImUIHostEvent(const xgEvent* e);
    XG_MODULE_EXPORT void XG_ImUIHostFrame(float deltaTime);
    XG_MODULE_EXPORT void XG_ImUIHostSetAppIcon(const uint8_t* rgba, int width, int height);
    XG_MODULE_EXPORT void XG_ImUIHostShutdown();

    // Panels and menus
    XG_MODULE_EXPORT imui::PanelHandle XG_ImUIRegisterPanel(const imui::PanelDesc* desc);
    XG_MODULE_EXPORT void XG_ImUIUnregisterPanel(imui::PanelHandle panel);
    XG_MODULE_EXPORT void XG_ImUIOpenPanel(imui::PanelHandle panel);
    XG_MODULE_EXPORT void XG_ImUIClosePanel(imui::PanelHandle panel);
    XG_MODULE_EXPORT bool XG_ImUIIsPanelOpen(imui::PanelHandle panel);
    XG_MODULE_EXPORT void XG_ImUIFocusPanel(imui::PanelHandle panel);
    // Opens the panel docked into its slot on the next frame, even when the layout file remembers it floating (ApiVersion 19).
    XG_MODULE_EXPORT void XG_ImUIDockPanel(imui::PanelHandle panel);
    // Fullscreen for a docked panel (ApiVersion 66): its dock node fills the main dock area, or the floating window it is
    // docked in, until it is turned off. Only in the editor shell, and only while the window has other dock nodes. Set
    // focuses the panel; both return whether it is fullscreen now.
    XG_MODULE_EXPORT bool XG_ImUIIsPanelFullscreen(imui::PanelHandle panel);
    XG_MODULE_EXPORT bool XG_ImUISetPanelFullscreen(imui::PanelHandle panel, bool fullscreen);
    // Where a panel is in the main window (ApiVersion 68); see PanelPlace. False when it has no window yet.
    XG_MODULE_EXPORT bool XG_ImUIGetPanelPlace(imui::PanelHandle panel, imui::PanelPlace* place);
    // Draws a renderer texture over everything in the main window this frame (ApiVersion 68). rect is relative to the main
    // window; an outline with a zero alpha isn't drawn. Takes no input. Call it inside a frame.
    XG_MODULE_EXPORT void XG_ImUIDrawOverlayTexture(uint64_t textureId, const Rect* rect, const Vec2* uv0, const Vec2* uv1, Color32 outline);
    XG_MODULE_EXPORT void XG_ImUIRequestRepaint(imui::PanelHandle panel);
    // Floating panels (ApiVersion 39): size limits applied every frame (a max component <= 0 = no limit; all zero clears
    // them), and a size applied once on the next frame.
    XG_MODULE_EXPORT void XG_ImUISetPanelSizeLimits(imui::PanelHandle panel, const Vec2* minSize, const Vec2* maxSize);
    XG_MODULE_EXPORT void XG_ImUISetPanelSize(imui::PanelHandle panel, const Vec2* size);
    // Palettes: alpha of the frame (0..1); buttons and other content stay opaque.
    XG_MODULE_EXPORT void XG_ImUISetPanelFrameAlpha(imui::PanelHandle panel, float alpha);
    // A button on the panel's tab, after its name (ApiVersion 70): faint until hovered, clear while on. Icon::None removes it.
    // Take returns true once after a click, which also shows the panel. Only in the editor shell.
    XG_MODULE_EXPORT void XG_ImUISetPanelTabButton(imui::PanelHandle panel, imui::Icon icon, bool on, const char* tooltip);
    XG_MODULE_EXPORT bool XG_ImUITakePanelTabButton(imui::PanelHandle panel);
    // Marks a panel (ApiVersion 70): its tab in this colour, a 1 px line around its content below the tab bar (around the
    // whole panel when it is docked alone) and a faint wash over the content. A zero alpha removes it.
    XG_MODULE_EXPORT void XG_ImUISetPanelTint(imui::PanelHandle panel, Color32 color);
    // Palettes (ApiVersion 40): attach to a panel (see PanelAttach), or detach with attach = null. Dragging an attached palette and
    // dropping it over another panel attaches it there.
    XG_MODULE_EXPORT void XG_ImUISetPanelAttach(imui::PanelHandle panel, const imui::PanelAttach* attach);
    // Whether the palette is attached to a panel now; fills attach (Size must be set) when it is.
    XG_MODULE_EXPORT bool XG_ImUIGetPanelAttach(imui::PanelHandle panel, imui::PanelAttach* attach);

    XG_MODULE_EXPORT imui::MenuItemHandle XG_ImUIRegisterMenuItem(const char* path, const char* shortcut, imui::MenuFn callback, void* user);
    XG_MODULE_EXPORT void XG_ImUIUnregisterMenuItem(imui::MenuItemHandle item);

    // Editor shell (ApiVersion 15). The callback draws the bar's content, an implicit row, every frame; null clears it.
    // The toolbar takes no space without a callback.
    XG_MODULE_EXPORT void XG_ImUISetShellBar(imui::ShellBar bar, imui::PanelGUIFn callback, void* user);
    // Rebuilds the dock layout from the panel slots on the next frame.
    XG_MODULE_EXPORT void XG_ImUIResetLayout();
    // ApiVersion 29: the layout as ImGui's ini text, for hosts that keep it in their own file.
    XG_MODULE_EXPORT int32_t XG_ImUIGetLayoutText(char* buffer, int32_t capacity);
    XG_MODULE_EXPORT void XG_ImUISetLayoutText(const char* text);
    XG_MODULE_EXPORT bool XG_ImUIIsLayoutDirty();
    // Draws a 2 px outline in color around the editor shell's dock area (ApiVersion 17); a zero alpha removes it.
    XG_MODULE_EXPORT void XG_ImUISetDockOutline(Color32 color);
    // Whether a docked panel alone in its dock area hides its tab behind a grip bar (ApiVersion 34; default true). False
    // keeps the usual tab strip.
    XG_MODULE_EXPORT void XG_ImUISetLonePanelGrip(bool enabled);
    // The one switch for every animation of the editor's UI (ApiVersion 68; default true). Off, anything that would move, fade
    // or pulse shows its end state at once. Every new animation must ask it.
    XG_MODULE_EXPORT void XG_ImUISetAnimations(bool enabled);
    XG_MODULE_EXPORT bool XG_ImUIAreAnimationsEnabled();
    // Whether an item is being dragged that other panels may take (ApiVersion 69); set it every frame. Meanwhile resting on a
    // panel's tab opens the panel, an opened auto-hide panel folds once the mouse leaves it, overlays take no mouse
    // input and tooltips stay away. IsItemDragOverTab: the item is over a tab that opens this way.
    XG_MODULE_EXPORT void XG_ImUISetItemDrag(bool dragging);
    XG_MODULE_EXPORT bool XG_ImUIIsItemDragOverTab();
    // Whether icons drawn in the plain StyleColor::Icon take their own colour (ApiVersion 58; default true).
    XG_MODULE_EXPORT void XG_ImUISetIconTints(bool enabled);

    // Identity
    XG_MODULE_EXPORT void XG_ImUIPushID(imui::Context* ctx, const char* id);
    XG_MODULE_EXPORT void XG_ImUIPushIDPtr(imui::Context* ctx, const void* id);
    XG_MODULE_EXPORT void XG_ImUIPushIDInt(imui::Context* ctx, int id);
    XG_MODULE_EXPORT void XG_ImUIPopID(imui::Context* ctx);

    // Widgets
    XG_MODULE_EXPORT imui::Result XG_ImUILabel(imui::Context* ctx, const char* text);
    XG_MODULE_EXPORT imui::Result XG_ImUIButton(imui::Context* ctx, const char* label);
    XG_MODULE_EXPORT imui::Result XG_ImUIFieldFloat(imui::Context* ctx, const char* label, float* value, float speed);
    XG_MODULE_EXPORT imui::Result XG_ImUIToggleButton(imui::Context* ctx, const char* label, bool* on);
    // Property rows (FieldFloat and the ApiVersion 10 rows below): a dim label column and the value filling the rest.
    // The value column starts at the same x in every row of a panel (40% of its width, at least 92 px), also inside
    // indented layout groups. They are the building blocks of inspector drawers.
    XG_MODULE_EXPORT imui::Result XG_ImUIFieldInt(imui::Context* ctx, const char* label, int* value, float speed);
    XG_MODULE_EXPORT imui::Result XG_ImUIFieldVector(imui::Context* ctx, const char* label, float* values, int count, float speed);
    // 1 to 4 numbers in one property row with notch tags, ranges and colour swatch from style (ApiVersion 21; null style =
    // plain). speed <= 0 picks one from the range or type.
    XG_MODULE_EXPORT imui::Result XG_ImUIFieldNumbers(imui::Context* ctx, const char* label, float* values, int count, float speed,
        const imui::NumberFieldStyle* style);
    XG_MODULE_EXPORT imui::Result XG_ImUIFieldText(imui::Context* ctx, const char* label, char* buffer, int capacity);
    XG_MODULE_EXPORT imui::Result XG_ImUISliderFloat(imui::Context* ctx, const char* label, float* value, float min, float max);
    XG_MODULE_EXPORT imui::Result XG_ImUISliderInt(imui::Context* ctx, const char* label, int* value, int min, int max);
    XG_MODULE_EXPORT imui::Result XG_ImUICheckbox(imui::Context* ctx, const char* label, bool* value);
    // items holds count UTF-8 strings; index is the selected item (-1 shows an empty box).
    XG_MODULE_EXPORT imui::Result XG_ImUICombo(imui::Context* ctx, const char* label, int* index, const char* const* items, int count);
    // A combo that explains its options (ApiVersion 65). While the list is open, detail is called inside it every frame with
    // the highlighted option (the mouse, or the arrow keys; Enter picks) and the list's rect in the current draw space.
    // An overlay begun in detail belongs to the list: it can be pointed at and clicked without closing it.
    XG_MODULE_EXPORT imui::Result XG_ImUIComboDetail(imui::Context* ctx, const char* label, int* index, const char* const* items, int count,
        void (*detail)(imui::Context* ctx, void* user, int item, const Rect* list), void* user);
    // Full-width collapsible header (inspector sections); *open is toggled by a click. Changed when it toggles.
    XG_MODULE_EXPORT imui::Result XG_ImUIFoldout(imui::Context* ctx, const char* label, bool* open);
    // A label in the property label column with value text (read only) next to it.
    XG_MODULE_EXPORT imui::Result XG_ImUIPropertyLabel(imui::Context* ctx, const char* label, const char* value);
    // A picker field row (ApiVersion 23): an inset well with a 14 px thumbnail (or the icon), the text, an optional dim
    // chip and a dropdown cell; open draws it focused (its popup is open). Clicked when the field is clicked.
    XG_MODULE_EXPORT imui::Result XG_ImUIFieldPicker(imui::Context* ctx, const char* label, const char* text, imui::Icon icon, Color32 iconColor,
        imui::TextureHandle thumbnail, const char* chip, bool open);
    // The same row with a larger thumbnail (ApiVersion 30): thumbnailSize px square, the field 4 px taller and the label
    // centred on it. A thumbnailSize up to 14 is the normal row.
    XG_MODULE_EXPORT imui::Result XG_ImUIFieldPickerEx(imui::Context* ctx, const char* label, const char* text, imui::Icon icon, Color32 iconColor,
        imui::TextureHandle thumbnail, const char* chip, bool open, float thumbnailSize);
    // Whether any of a rect (draw space) is inside the current clip rect (ApiVersion 30).
    XG_MODULE_EXPORT bool XG_ImUIIsRectVisible(imui::Context* ctx, const Rect* rect);
    // Icon toggle with optional text after it (e.g. a count). Dimmed while off.
    XG_MODULE_EXPORT imui::Result XG_ImUIIconToggle(imui::Context* ctx, const char* id, imui::Icon icon, bool* on, Color32 color, const char* text);
    // Single-line search box editing a UTF-8 buffer in place. Returns Changed when the text changed.
    XG_MODULE_EXPORT imui::Result XG_ImUISearchField(imui::Context* ctx, const char* id, char* buffer, int capacity, float width);
    // Single-line text box editing a UTF-8 buffer in place; hint shows while empty. width <= 0 fills the line.
    // Returns Changed when the text changed.
    XG_MODULE_EXPORT imui::Result XG_ImUITextField(imui::Context* ctx, const char* id, const char* hint, char* buffer, int capacity, float width);
    // TextField with flags (ApiVersion 12). Active is set while the field has keyboard focus.
    XG_MODULE_EXPORT imui::Result XG_ImUITextFieldEx(imui::Context* ctx, const char* id, const char* hint, char* buffer, int capacity, float width, imui::TextFieldFlags flags);
    // Square flat icon button. position null lays it out inline; otherwise it is placed at that point in the current
    // draw space (row or canvas space, like the Draw* calls) over the row, and the layout cursor is left unchanged.
    // size <= 0 uses the frame height. Returns Clicked (and Changed) when pressed.
    XG_MODULE_EXPORT imui::Result XG_ImUIIconButton(imui::Context* ctx, const char* id, imui::Icon icon, const Vec2* position, float size, Color32 color);
    // Invisible interactive rectangle in the current draw space (Hovered, Clicked, DoubleClicked, RightClicked). RightClicked
    // fires when the right button is released over the item, so a context menu opened then stays open.
    XG_MODULE_EXPORT imui::Result XG_ImUIHitArea(imui::Context* ctx, const char* id, const Rect* rect);
    // For tabs drawn in the current draw space: how long a dragged item is over one (XG_ImUISetItemDrag, ApiVersion 69).
    XG_MODULE_EXPORT imui::DragHover XG_ImUIDragOverTab(imui::Context* ctx, const char* id, const Rect* rect);
    // Whether the mouse is over the visible part of a rect and no other panel covers it, also while an item is held
    // (ApiVersion 69). Drop targets ask it.
    XG_MODULE_EXPORT bool XG_ImUIIsMouseOver(imui::Context* ctx, const Rect* rect);
    // A hit area that moves the window it is in while dragged, like a title bar (ApiVersion 33; PanelFlags::Palette).
    XG_MODULE_EXPORT imui::Result XG_ImUIWindowDragArea(imui::Context* ctx, const char* id, const Rect* rect);
    // Tooltip shown while the previous item is hovered.
    XG_MODULE_EXPORT void XG_ImUIItemTooltip(imui::Context* ctx, const char* text);
    // Whether the previous item's hover info of size shows this frame, and where (ApiVersion 65): after the tooltip delay,
    // then for as long as the mouse is on the item or the info. Draw it with BeginOverlay at outPosition.
    XG_MODULE_EXPORT bool XG_ImUIItemDetail(imui::Context* ctx, const char* id, const Vec2* size, Vec2* outPosition);
    // Where a box of size goes beside anchor (ApiVersion 65): right of it, left without room, inside the screen. All in the
    // current draw space.
    XG_MODULE_EXPORT void XG_ImUIPlaceBeside(imui::Context* ctx, const Rect* anchor, const Vec2* size, Vec2* outPosition);
    // Keyboard (ApiVersion 12): whether key went down this frame (repeat: also auto-repeats while held).
    XG_MODULE_EXPORT bool XG_ImUIIsKeyPressed(imui::Context* ctx, imui::Key key, bool repeat);
    // Whether key is held down now (ApiVersion 42; Scene fly navigation).
    XG_MODULE_EXPORT bool XG_ImUIIsKeyDown(imui::Context* ctx, imui::Key key);
    // The modifier keys held down now (ApiVersion 32; Ctrl or Shift click for multi-selection).
    XG_MODULE_EXPORT imui::KeyModifiers XG_ImUIGetKeyModifiers(imui::Context* ctx);
    // The focused panel and whether text input or a popup owns the keyboard (ApiVersion 42; editor shortcuts).
    XG_MODULE_EXPORT void XG_ImUIGetInputState(imui::Context* ctx, imui::InputState* out);
    // Whether the previous item is active (a text field being edited, a button being held).
    XG_MODULE_EXPORT bool XG_ImUIIsItemActive(imui::Context* ctx);
    // Any item is active (a field being dragged or edited, a button held). ApiVersion 39.
    XG_MODULE_EXPORT bool XG_ImUIIsAnyItemActive(imui::Context* ctx);
    // Gives keyboard focus to the next item (a text field starts editing).
    XG_MODULE_EXPORT void XG_ImUISetKeyboardFocusHere(imui::Context* ctx);
    // Puts UTF-8 text on the system clipboard (ApiVersion 16).
    XG_MODULE_EXPORT void XG_ImUISetClipboardText(imui::Context* ctx, const char* text);
    // The system clipboard's UTF-8 text, empty when it holds none (ApiVersion 54). Valid until the next call.
    // Both clipboard functions also work outside OnGUI (ctx may be null).
    XG_MODULE_EXPORT const char* XG_ImUIGetClipboardText(imui::Context* ctx);
    // Changes whenever the system clipboard does, also from other programs (ApiVersion 55), so its text is read only then.
    XG_MODULE_EXPORT uint32_t XG_ImUIGetClipboardVersion();
    // Rect of the previous item in the current draw space (to place an overlay or popup under a field).
    XG_MODULE_EXPORT bool XG_ImUIGetItemRect(imui::Context* ctx, Rect* out);
    // Mouse cursor in the current draw space (ApiVersion 20), e.g. to open a context menu at the cursor.
    XG_MODULE_EXPORT bool XG_ImUIGetMousePosition(imui::Context* ctx, Vec2* out);
    // Where the current draw space starts in its OS window, in pixels (ApiVersion 64), to compare with window mouse events.
    XG_MODULE_EXPORT bool XG_ImUIGetWindowOrigin(imui::Context* ctx, Vec2* out);
    // Where the next item goes, in the current draw space (ApiVersion 48), e.g. to mark a row that is about to be drawn.
    XG_MODULE_EXPORT bool XG_ImUIGetCursorPosition(imui::Context* ctx, Vec2* out);
    // Moves the next item to x in the current draw space, same line (ApiVersion 49), e.g. to indent one property row's label.
    XG_MODULE_EXPORT void XG_ImUISetCursorX(imui::Context* ctx, float x);
    // The OS mouse cursor shape for this frame (ApiVersion 50), e.g. "not allowed" while a drag would be refused.
    XG_MODULE_EXPORT void XG_ImUISetMouseCursor(imui::Context* ctx, imui::MouseCursor cursor);
    // A square button as tall as Button (the frame height) with the icon centered (ApiVersion 52), for toolbars that
    // mix icon and text buttons. Clicked on release, like Button; dims under Gui disabled scopes.
    XG_MODULE_EXPORT imui::Result XG_ImUIIconFrameButton(imui::Context* ctx, const char* id, imui::Icon icon, Color32 color);

    // Modals: OpenPopup(id) once, then each frame if (BeginModal(id, title, size)) { ...; EndModal(); }.
    // The modal is centered on the main window and dims it; size.y <= 0 fits the content. Escape closes it.
    XG_MODULE_EXPORT void XG_ImUIOpenPopup(imui::Context* ctx, const char* id);
    XG_MODULE_EXPORT bool XG_ImUIBeginModal(imui::Context* ctx, const char* id, const char* title, const Vec2* size);
    // BeginModal without the title bar, padding and item spacing (ApiVersion 56), for a card that draws its whole face. Closed with EndModal.
    XG_MODULE_EXPORT bool XG_ImUIBeginCardModal(imui::Context* ctx, const char* id, const Vec2* size);
    XG_MODULE_EXPORT void XG_ImUIEndModal(imui::Context* ctx);
    // Closes the current popup or modal.
    XG_MODULE_EXPORT void XG_ImUICloseModal(imui::Context* ctx);
    // Non-modal popup (a flyout) opened with OpenPopup(id): placed at position in the current draw space, size.x wide
    // (size.y <= 0 fits the content). A click outside or Escape closes it. Call EndPopup only when BeginPopup returned true.
    XG_MODULE_EXPORT bool XG_ImUIBeginPopup(imui::Context* ctx, const char* id, const Vec2* position, const Vec2* size);
    // BeginPopup with padding pixels around the content on every side (ApiVersion 36), so property rows end before the
    // right edge. Closed with EndPopup.
    XG_MODULE_EXPORT bool XG_ImUIBeginPopupPadded(imui::Context* ctx, const char* id, const Vec2* position, const Vec2* size, float padding);
    XG_MODULE_EXPORT void XG_ImUIEndPopup(imui::Context* ctx);
    // Escape doesn't close the next popup this frame (ApiVersion 55), for a popup whose search field takes it first.
    XG_MODULE_EXPORT void XG_ImUIKeepPopupOnEscape(imui::Context* ctx, bool keep);
    // The tallest the last begun popup can be on its screen (ApiVersion 55); taller content scrolls.
    XG_MODULE_EXPORT float XG_ImUIGetPopupMaxHeight(imui::Context* ctx);
    // Scrolls the scroll areas around rect (current draw space) as little as needed to show it (ApiVersion 55).
    XG_MODULE_EXPORT void XG_ImUIScrollToRect(imui::Context* ctx, const Rect* rect);
    // Overlay (ApiVersion 12): a borderless floating box drawn above everything at position in the current draw space,
    // size.x wide (size.y <= 0 fits the content), that never takes keyboard focus when it appears, so a text field
    // keeps editing (autocomplete lists). Shown on every frame it is submitted; the caller decides when to stop.
    // Its content is a column. Call EndOverlay only when BeginOverlay returned true.
    XG_MODULE_EXPORT bool XG_ImUIBeginOverlay(imui::Context* ctx, const char* id, const Vec2* position, const Vec2* size);
    XG_MODULE_EXPORT void XG_ImUIEndOverlay(imui::Context* ctx);

    // Read-only, selectable multi-line text (Ctrl+A / Ctrl+C copy). size <= 0 fills the available space.
    XG_MODULE_EXPORT imui::Result XG_ImUITextArea(imui::Context* ctx, const char* id, const char* text, const Vec2* size);

    // Multi-line, word-wrapped text box (ApiVersion 32); the hint shows while it is empty. size.x <= 0 fills. size.y > 0 is
    // the height, 0 fills and a negative height grows with the text, from one line up to -size.y pixels. Escape ends the
    // editing and keeps the text. Flags: SetText, SubmitOnEnter.
    XG_MODULE_EXPORT imui::Result XG_ImUITextBox(imui::Context* ctx, const char* id, const char* hint, char* buffer, int capacity, const Vec2* size, imui::TextFieldFlags flags);

    // Fonts: affects widgets and Painter text until the matching PopFont.
    XG_MODULE_EXPORT void XG_ImUIPushFont(imui::Context* ctx, imui::FontStyle style);
    XG_MODULE_EXPORT void XG_ImUIPopFont(imui::Context* ctx);
    // The font at size pixels (unscaled; <= 0 = the font's own size), popped with XG_ImUIPopFont (ApiVersion 35).
    XG_MODULE_EXPORT void XG_ImUIPushFontSized(imui::Context* ctx, imui::FontStyle style, float size);
    // Items between Begin/EndDisabled don't react to input and draw dimmed (still readable) while disabled is true
    // (ApiVersion 24). Property rows still report RightClicked, so a read-only row can offer Copy value.
    XG_MODULE_EXPORT void XG_ImUIBeginDisabled(imui::Context* ctx, bool disabled);
    XG_MODULE_EXPORT void XG_ImUIEndDisabled(imui::Context* ctx);
    // True once after a property row was right-clicked (disabled rows too), then cleared (ApiVersion 24).
    XG_MODULE_EXPORT bool XG_ImUITakeRowRightClick(imui::Context* ctx);
    // True once after the header of the last begun card was right-clicked, then cleared (ApiVersion 26).
    XG_MODULE_EXPORT bool XG_ImUITakeCardRightClick(imui::Context* ctx);
    // An icon button at the right end of the next card's header (ApiVersion 41): set before XG_ImUIBeginCard, read the
    // click with XG_ImUITakeCardAction after it. A disabled action is drawn dim and still shows its tooltip.
    XG_MODULE_EXPORT void XG_ImUISetCardAction(imui::Context* ctx, imui::Icon icon, const char* tooltip, bool enabled);
    XG_MODULE_EXPORT bool XG_ImUITakeCardAction(imui::Context* ctx);
    // Makes the next card's header a drag handle (ApiVersion 44): a grip at its left and a hand cursor; pressing the
    // header and moving past the drag threshold reports once through XG_ImUITakeCardDrag after XG_ImUIBeginCard. A
    // release after a drag doesn't fold the card.
    XG_MODULE_EXPORT void XG_ImUISetCardDrag(imui::Context* ctx, bool enabled);
    XG_MODULE_EXPORT bool XG_ImUITakeCardDrag(imui::Context* ctx);
    // A menu (kebab) button at the right end of the next card's header (ApiVersion 44), right of the action button;
    // XG_ImUITakeCardMenu after XG_ImUIBeginCard reports its click.
    XG_MODULE_EXPORT void XG_ImUISetCardMenu(imui::Context* ctx, const char* tooltip);
    XG_MODULE_EXPORT bool XG_ImUITakeCardMenu(imui::Context* ctx);
    // A coloured chip in the next card's header, right-aligned before its buttons (ApiVersion 49); call it once per
    // chip before XG_ImUIBeginCard. Chips that don't fit beside the title are dropped, the leftmost first.
    XG_MODULE_EXPORT void XG_ImUIAddCardBadge(imui::Context* ctx, const char* text, Color32 color, const char* tooltip);
    // True while the mouse button (0 left, 1 right, 2 middle) is held (ApiVersion 44).
    XG_MODULE_EXPORT bool XG_ImUIIsMouseDown(imui::Context* ctx, int button);
    // Marks the next property field as showing several objects that differ (ApiVersion 45): bit i set = element i is
    // mixed. Number fields show a dash in those elements, a checkbox its mixed mark, a combo and an empty text field a
    // dash. Editing writes the shown value as usual. Applies to one field.
    XG_MODULE_EXPORT void XG_ImUISetMixedValue(imui::Context* ctx, uint32_t mask);

    // Layout. The panel body (and each modal) is a vertical layout; Begin/EndHorizontal make rows and
    // Begin/EndVertical columns, so items are placed without SameLine. A size of 0 on TextField, SearchField,
    // TextArea, Canvas and List fills: inside a row (width) or column (height) the item shares the space left after
    // the fixed items with FlexibleSpace; elsewhere it takes the available size. Shares use the previous frame's
    // measurements, so a new layout settles one frame after it appears.
    // Toolbars are rows with header styling. spacing < 0 uses the style's item spacing.
    XG_MODULE_EXPORT void XG_ImUIBeginToolbar(imui::Context* ctx);
    XG_MODULE_EXPORT void XG_ImUIEndToolbar(imui::Context* ctx);
    XG_MODULE_EXPORT void XG_ImUIBeginHorizontal(imui::Context* ctx, float spacing);
    XG_MODULE_EXPORT void XG_ImUIEndHorizontal(imui::Context* ctx);
    XG_MODULE_EXPORT void XG_ImUIBeginVertical(imui::Context* ctx);
    XG_MODULE_EXPORT void XG_ImUIEndVertical(imui::Context* ctx);
    // Takes the leftover space of the current row or column (several share it equally).
    XG_MODULE_EXPORT void XG_ImUIFlexibleSpace(imui::Context* ctx);
    // Extra gap of pixels before the next item in a row, or a vertical gap in a column.
    XG_MODULE_EXPORT void XG_ImUISpace(imui::Context* ctx, float pixels);
    // Places the next item on the same line. spacing < 0 uses the default spacing.
    XG_MODULE_EXPORT void XG_ImUISameLine(imui::Context* ctx, float spacing);
    // Moves the cursor so the next width pixels of items end at the right edge.
    XG_MODULE_EXPORT void XG_ImUIAlignRight(imui::Context* ctx, float width);
    XG_MODULE_EXPORT interop::Vec2Abi XG_ImUIAvailableSize(imui::Context* ctx);
    // Horizontal bar; dragging it changes *size (the height of the area below it), clamped to [minSize, maxSize].
    XG_MODULE_EXPORT imui::Result XG_ImUISplitter(imui::Context* ctx, const char* id, float* size, float minSize, float maxSize);
    // Vertical bar for side-by-side areas (place it in a row); dragging changes *size (the width of the area on its
    // left), clamped to [minSize, maxSize]. It takes the available height.
    XG_MODULE_EXPORT imui::Result XG_ImUISplitterVertical(imui::Context* ctx, const char* id, float* size, float minSize, float maxSize);

    // Virtualized lists
    XG_MODULE_EXPORT bool XG_ImUIBeginList(imui::Context* ctx, const char* id, const Vec2* size, imui::ListState* state);
    XG_MODULE_EXPORT void XG_ImUIEndList(imui::Context* ctx);
    // One full-width row; Painter draws in row space ((0,0) = row top-left) until EndListRow.
    // Hovered is set while the mouse is over the row, including over icon buttons or hit areas placed on it.
    XG_MODULE_EXPORT imui::Result XG_ImUIBeginListRow(imui::Context* ctx, int index, bool selected);
    XG_MODULE_EXPORT void XG_ImUIEndListRow(imui::Context* ctx);
    // Tree row inside a list: indented by depth, with an expand arrow when HasChildren. Clicked/DoubleClicked are the
    // row; Changed means the arrow was clicked (toggle expansion). Painter draws in row space after the arrow.
    XG_MODULE_EXPORT imui::Result XG_ImUIBeginTreeRow(imui::Context* ctx, int index, int depth, imui::TreeRowFlags flags);
    XG_MODULE_EXPORT void XG_ImUIEndTreeRow(imui::Context* ctx);

    // Scrolling region without a background; scrollbars show only when the content overflows. Its content is a column
    // (a row with ScrollAreaFlags::Horizontal). size <= 0 fills like Canvas. Call EndScrollArea only when Begin returned true.
    XG_MODULE_EXPORT bool XG_ImUIBeginScrollArea(imui::Context* ctx, const char* id, const Vec2* size, imui::ScrollAreaFlags flags);
    XG_MODULE_EXPORT void XG_ImUIEndScrollArea(imui::Context* ctx);
    // Scroll position of the innermost scroll area (ApiVersion 36), called between Begin and EndScrollArea. GetScroll
    // reports the offset and the largest offset (0 on an axis that doesn't overflow); SetScroll applies on the next frame.
    XG_MODULE_EXPORT bool XG_ImUIGetScroll(imui::Context* ctx, Vec2* scroll, Vec2* maxScroll);
    XG_MODULE_EXPORT void XG_ImUISetScroll(imui::Context* ctx, const Vec2* scroll);

    // Region (ApiVersion 13): a transparent child placed at rect in the current draw space (row, canvas or panel space),
    // without scrollbars, whose content is an implicit column with its own draw space. It leaves the layout cursor where
    // it was, so it can host immediate GUI over a canvas. contentSize (optional) receives the content size measured on
    // the previous frame. Call EndRegion only when Begin returned true.
    XG_MODULE_EXPORT bool XG_ImUIBeginRegion(imui::Context* ctx, const char* id, const Rect* rect, Vec2* contentSize);
    XG_MODULE_EXPORT void XG_ImUIEndRegion(imui::Context* ctx);

    // Group card (the Ribbon's group look) around ordinary layout content: a full-width bordered box whose header shows
    // an expand arrow (when open isn't null; a click toggles *open), the texture or icon in iconColor and the bold title.
    // Returns whether the body is open; its content is a column. Always call EndCard. Heights follow the content one
    // frame late.
    XG_MODULE_EXPORT bool XG_ImUIBeginCard(imui::Context* ctx, const char* id, const char* title, imui::Icon icon, imui::TextureHandle texture, Color32 iconColor, bool* open);
    XG_MODULE_EXPORT void XG_ImUIEndCard(imui::Context* ctx);

    // Placement of the panel being drawn (call from its OnGUI). Returns false outside a panel.
    XG_MODULE_EXPORT bool XG_ImUIGetPanelPlacement(imui::Context* ctx, imui::PanelPlacement* out);
    // Call before drawing vertical tabs at a side edge of the panel (ApiVersion 67); see StripTabsPlace. Report every click on
    // a tab with XG_ImUIStripTabClicked (selected = it was the selected one already): it opens the panel or folds it again.
    XG_MODULE_EXPORT imui::StripTabsPlace XG_ImUIBeginStripTabs(imui::Context* ctx, const imui::StripTabsDesc* desc, imui::StripTabsInfo* info);
    XG_MODULE_EXPORT void XG_ImUIStripTabClicked(imui::Context* ctx, bool selected);
    XG_MODULE_EXPORT void XG_ImUIEndStripTabs(imui::Context* ctx);

    // Immediate drawing
    XG_MODULE_EXPORT imui::Result XG_ImUIBeginCanvas(imui::Context* ctx, const char* id, const Vec2* size, Rect* outRect);
    XG_MODULE_EXPORT void XG_ImUIEndCanvas(imui::Context* ctx);
    // The mouse over the canvas just begun, and its wheel, which then scrolls nothing else (ApiVersion 59). Call right
    // after XG_ImUIBeginCanvas, before anything else in it.
    XG_MODULE_EXPORT void XG_ImUICanvasInput(imui::Context* ctx, imui::CanvasInputState* state);
    XG_MODULE_EXPORT void XG_ImUISetDrawLayer(imui::Context* ctx, imui::DrawLayer layer);
    XG_MODULE_EXPORT void XG_ImUIPushClipRect(imui::Context* ctx, const Rect* rect, bool intersectWithCurrent);
    XG_MODULE_EXPORT void XG_ImUIPopClipRect(imui::Context* ctx);

    XG_MODULE_EXPORT void XG_ImUIDrawLine(imui::Context* ctx, const Vec2* from, const Vec2* to, Color32 color, float thickness);
    XG_MODULE_EXPORT void XG_ImUIDrawRect(imui::Context* ctx, const Rect* rect, Color32 color, float rounding, float thickness);
    XG_MODULE_EXPORT void XG_ImUIDrawRectFilled(imui::Context* ctx, const Rect* rect, Color32 color, float rounding);
    // The standard colour box (ApiVersion 22): the upper-left triangle opaque, the lower-right triangle with the colour's
    // alpha over a straight checker; an opaque colour fills the box.
    XG_MODULE_EXPORT void XG_ImUIDrawColorBox(imui::Context* ctx, const Rect* rect, Color32 color);
    XG_MODULE_EXPORT void XG_ImUIDrawCircle(imui::Context* ctx, const Vec2* center, float radius, Color32 color, float thickness);
    XG_MODULE_EXPORT void XG_ImUIDrawCircleFilled(imui::Context* ctx, const Vec2* center, float radius, Color32 color);
    XG_MODULE_EXPORT void XG_ImUIDrawTriangleFilled(imui::Context* ctx, const Vec2* a, const Vec2* b, const Vec2* c, Color32 color);
    XG_MODULE_EXPORT void XG_ImUIDrawPolyline(imui::Context* ctx, const Vec2* points, int count, Color32 color, bool closed, float thickness);
    XG_MODULE_EXPORT void XG_ImUIDrawText(imui::Context* ctx, const Vec2* position, Color32 color, const char* text);
    // Text turned by quarterTurns * 90 degrees clockwise (1 reads top to bottom, 3 bottom to top). position is the
    // top-left of the turned text's bounds.
    XG_MODULE_EXPORT void XG_ImUIDrawTextRotated(imui::Context* ctx, const Vec2* position, Color32 color, const char* text, int quarterTurns);
    XG_MODULE_EXPORT void XG_ImUIDrawIcon(imui::Context* ctx, imui::Icon icon, const Vec2* center, float size, Color32 color);
    XG_MODULE_EXPORT void XG_ImUIDrawImage(imui::Context* ctx, imui::TextureHandle texture, const Rect* rect, const Vec2* uv0, const Vec2* uv1, Color32 tint);
    // The image with rounded corners (radius rounding), to sit under a rounded outline.
    XG_MODULE_EXPORT void XG_ImUIDrawImageRounded(imui::Context* ctx, imui::TextureHandle texture, const Rect* rect, const Vec2* uv0, const Vec2* uv1, Color32 tint, float rounding);
    // Draws a texture owned by the render target (for example an offscreen render view id).
    XG_MODULE_EXPORT void XG_ImUIDrawExternalTexture(imui::Context* ctx, uint64_t textureId, const Rect* rect, const Vec2* uv0, const Vec2* uv1, Color32 tint);

    XG_MODULE_EXPORT void XG_ImUIStyleToColor(imui::StyleColor token, Color32* outColor);
    XG_MODULE_EXPORT interop::Vec2Abi XG_ImUIMeasureText(const char* text);

    // Scene views: a canvas that shows an externally rendered texture and reports size and input.
    XG_MODULE_EXPORT imui::Result XG_ImUISceneView(imui::Context* ctx, const char* id, const Vec2* size, imui::SceneViewState* state);

    // Textures (RGBA8, row pitch = width * 4)
    XG_MODULE_EXPORT imui::TextureHandle XG_ImUICreateTexture(const uint8_t* rgba, int width, int height);
    XG_MODULE_EXPORT void XG_ImUIDestroyTexture(imui::TextureHandle texture);
}
