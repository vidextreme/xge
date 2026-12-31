// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg.math;

namespace xg.imui
{
    // Mirrors xg::imui::DockSlot.
    public enum DockSlot
    {
        Floating = 0,
        Center,
        Left,
        Right,
        Bottom,
    }

    // Mirrors xg::imui::PanelFlags.
    [Flags]
    public enum PanelFlags : byte
    {
        None = 0,
        NoScrollbar = 1 << 0,
        NoPadding = 1 << 1,
        StartClosed = 1 << 2,
        // Covers the main window's work area: no title, tab, docking, moving or resizing.
        FillViewport = 1 << 3,
        // A floating tool palette: no title bar, never docked, resizable. The content draws its own header and moves the
        // window with Gui.WindowDragArea (ApiVersion 33).
        Palette = 1 << 4,
        // With FillViewport: covers the whole main window, with its bars, and shows in front of its panels (ApiVersion 68).
        Cover = 1 << 5,
    }

    // Mirrors xg::imui::PanelPlace (ApiVersion 68).
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePanelPlace
    {
        public uint Size;
        public uint Docked;
        public Rect Content;
        public Rect Fullscreen;
        public Vector2 Viewport;
        public nint Shown;
    }

    // Where a panel is in the main window, relative to the window's top left corner. Content is the room under the tabs of
    // its dock group and Fullscreen the one it would fill as a fullscreen panel, both only while it is Docked in the main
    // dock area. Shown is the panel whose tab shows in that group.
    public readonly record struct PanelPlace(bool Docked, Rect Content, Rect Fullscreen, Vector2 Viewport, Panel? Shown);

    // Mirrors xg::imui::FontStyle. Order is part of the ABI: append only.
    public enum FontStyle
    {
        Default = 0,
        Bold,
        Mono,
    }

    // Mirrors xg::imui::DrawLayer.
    public enum DrawLayer
    {
        Panel = 0,
        Foreground,
    }

    // Mirrors xg::imui::Result bits.
    [Flags]
    public enum Result : byte
    {
        None = 0,
        Changed = 1 << 0,
        Clicked = 1 << 1,
        Hovered = 1 << 2,
        Active = 1 << 3,
        DoubleClicked = 1 << 4,
        RightClicked = 1 << 5,
        // A text box's Enter (TextFieldFlags.SubmitOnEnter).
        Submitted = 1 << 6,
    }

    // Mirrors xg::imui::Icon. Order is part of the ABI: append only.
    public enum Icon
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
        Eye, FolderOpen, Link,
        Group, GroupOpen,
        Blocks,
        Actor,
        Cursor,
        Message,
        Dismount, Mount,
        Split,
        CSharpFile, ShaderFile,
        // ApiVersion 39.
        Compact, Expand,
        // ApiVersion 40.
        Pin,
        // ApiVersion 41.
        MarkdownFile,
        // ApiVersion 43.
        Puzzle, PuzzleUpright,
        // ApiVersion 47: a prefab (two linked rounded squares with a dot).
        Prefab,
        // ApiVersion 51: curved arrows turning back (Undo) and forward (Redo).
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
    }

    // Mirrors xg::imui::TextFieldFlags.
    [Flags]
    public enum TextFieldFlags : byte
    {
        None = 0,
        // Replaces the text being edited with the buffer's content and puts the caret at its end.
        SetText = 1 << 0,
        // Tab, Up and Down stay with the caller (autocomplete) instead of moving focus.
        CaptureNavKeys = 1 << 1,
        // Text boxes: Enter reports Submitted and Shift+Enter or Ctrl+Enter adds a line.
        SubmitOnEnter = 1 << 2,
        // Single-line fields: a magnifier icon at the left.
        SearchIcon = 1 << 3,
    }

    // Mirrors xg::imui::StyleColor. Order is part of the ABI: append only.
    public enum StyleColor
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
    }

    // Mirrors xg::imui::NumberFieldFlags (ApiVersion 21).
    [Flags]
    public enum NumberFieldFlags : byte
    {
        None = 0,
        Range = 1 << 0,
        Integer = 1 << 1,
        Color = 1 << 2,
        Fine = 1 << 3,
    }

    // How Gui.Field(label, Span<float>, style) draws its elements: Range (Min/Max) clamps and draws a range line per
    // element, Integer shows whole numbers, Color puts a swatch before 3 or 4 elements, Fine shows three decimals. NotchTags: "x,y,z", "deg",
    // "near=#c8a040, far=#a060c8" (see NotchTagsAttribute); null draws no tags.
    public struct NumberFieldStyle
    {
        public NumberFieldFlags Flags;
        public float Min;
        public float Max;
        public string? NotchTags;
        // Elements that only show their value (bit i = element i), dimmed.
        public uint ReadOnlyMask;

        public static NumberFieldStyle Ranged(float min, float max, string? tags = null) =>
            new() { Flags = NumberFieldFlags.Range, Min = min, Max = max, NotchTags = tags };

        public static NumberFieldStyle Tagged(string? tags) => new() { NotchTags = tags };
    }

    // Mirrors xg::imui::ScrollAreaFlags.
    [Flags]
    public enum ScrollAreaFlags : byte
    {
        None = 0,
        Horizontal = 1 << 0,
        Padded = 1 << 1,
        // Stays scrolled to the bottom while it was at the bottom.
        FollowBottom = 1 << 2,
        // Scrolls with the wheel (and Gui.SetScroll) but never shows scrollbars (ApiVersion 39).
        NoScrollbars = 1 << 3,
    }

    // Mirrors xg::imui::StripTabsDesc: the height a panel's vertical tabs need with names, as icons and as icons closer together.
    [StructLayout(LayoutKind.Sequential)]
    internal struct StripTabsDesc
    {
        public uint Size;
        public float Labelled;
        public float Icons;
        public float Compact;
    }

    // Mirrors xg::imui::StripTabsInfo.
    [StructLayout(LayoutKind.Sequential)]
    internal struct StripTabsInfo
    {
        public uint Size;
        public int Level;
        public int Right;
        public Rect Bounds;
    }

    // Mirrors xg::imui::DragHover: a dragged item over a tab. Opens is said once, after the mouse rested on it (ApiVersion 69).
    public enum DragHover
    {
        None = 0,
        Resting,
        Opens,
    }

    // Mirrors xg::imui::StripTabsPlace: where a panel's vertical tabs are drawn (ApiVersion 67).
    public enum StripTabsPlace
    {
        Panel = 0,
        Hidden,
        Strip,
    }

    // How much room the vertical tabs in an auto-hide strip have.
    public enum StripTabsLevel
    {
        Labelled = 0,
        Icons,
        Compact,
    }

    // Mirrors xg::imui::PanelPlacementFlags.
    [Flags]
    public enum PanelPlacementFlags : byte
    {
        None = 0,
        Docked = 1 << 0,
        MainViewport = 1 << 1,
    }

    // Mirrors xg::imui::PanelPlacement: where the current panel is, in screen coordinates. DockNode is the panel's
    // dock node and DockSpace the root of its dock tree (both equal Window while floating).
    [StructLayout(LayoutKind.Sequential)]
    public struct PanelPlacement
    {
        public uint Size;
        public Rect Window;
        public Rect DockNode;
        public Rect DockSpace;
        public PanelPlacementFlags Flags;

        public readonly bool Docked => (Flags & PanelPlacementFlags.Docked) != 0;
    }

    // Mirrors xg::imui::PanelCorner.
    public enum PanelCorner : uint
    {
        TopLeft = 0,
        TopRight,
        BottomLeft,
        BottomRight,
    }

    // Mirrors xg::imui::PanelAttach (Target is a native panel handle).
    [StructLayout(LayoutKind.Sequential)]
    internal struct PanelAttachAbi
    {
        public uint Size;
        public PanelCorner Corner;
        public nint Target;
        public Vector2 Offset;
    }

    // Mirrors xg::imui::CanvasInputFlags. Per mouse button: Pressed and DoubleClicked over the canvas, Released anywhere,
    // Down while the press began on the canvas.
    [Flags]
    public enum CanvasInputFlags : uint
    {
        None = 0,
        Hovered = 1 << 0,
        LeftDown = 1 << 1,
        RightDown = 1 << 2,
        MiddleDown = 1 << 3,
        LeftPressed = 1 << 4,
        RightPressed = 1 << 5,
        MiddlePressed = 1 << 6,
        LeftReleased = 1 << 7,
        RightReleased = 1 << 8,
        MiddleReleased = 1 << 9,
        LeftDoubleClicked = 1 << 10,
    }

    // Mirrors xg::imui::CanvasInputState: the mouse over a canvas, in canvas space.
    [StructLayout(LayoutKind.Sequential)]
    public struct CanvasInput
    {
        internal uint Size;
        public CanvasInputFlags Flags;
        public Vector2 MousePosition;
        public Vector2 MouseDelta;
        public float Wheel;
        public float WheelX;

        public readonly bool Has(CanvasInputFlags flag) => (Flags & flag) != 0;
        public readonly bool Hovered => Has(CanvasInputFlags.Hovered);
    }

    // Mirrors xg::imui::SceneViewFlags.
    [Flags]
    public enum SceneViewFlags : byte
    {
        None = 0,
        Hovered = 1 << 0,
        Active = 1 << 1,
        LeftDown = 1 << 2,
        RightDown = 1 << 3,
        MiddleDown = 1 << 4,
    }

    // Mirrors xg::imui::ShellBar.
    public enum ShellBar
    {
        Toolbar = 0,
        StatusBar,
    }

    // Mirrors xg::imui::SceneViewState. Set TextureId (and optionally Placeholder text) before Gui.SceneView; read the rest after.
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct SceneViewState
    {
        public uint Size;
        public ulong TextureId;
        internal byte* PlaceholderUtf8;
        public Vector2 PixelSize;
        public Vector2 MousePosition;
        public Vector2 DragLeft;
        public Vector2 DragRight;
        public Vector2 DragMiddle;
        public float Wheel;
        public SceneViewFlags Flags;

        public readonly bool Hovered => (Flags & SceneViewFlags.Hovered) != 0;
        public readonly bool Active => (Flags & SceneViewFlags.Active) != 0;
        public readonly int PixelWidth => (int)PixelSize.x;
        public readonly int PixelHeight => (int)PixelSize.y;
    }

    // Mirrors xg::imui::ListFlags.
    [Flags]
    public enum ListFlags : byte
    {
        None = 0,
        ScrollToBottom = 1 << 0,
        AtBottom = 1 << 1,
        // Rows draw no alternating background (the caller tints rows itself).
        NoStripes = 1 << 2,
        // First is an input: scrolls so that row sits in the middle of the list (applied next frame).
        ScrollToFirst = 1 << 3,
    }

    // Mirrors xg::imui::ListState. Set Count and RowHeight (and ScrollToBottom) before Gui.List; read First, Last and AtBottom after.
    [StructLayout(LayoutKind.Sequential)]
    public struct ListState
    {
        public uint Size;
        public int Count;
        public float RowHeight;
        public int First;
        public int Last;
        public ListFlags Flags;

        public readonly bool AtBottom => (Flags & ListFlags.AtBottom) != 0;
    }

    // Mirrors xg::imui::TreeRowFlags.
    [Flags]
    public enum TreeRowFlags : byte
    {
        None = 0,
        HasChildren = 1 << 0,
        Expanded = 1 << 1,
        Selected = 1 << 2,
    }

    // Theme colors resolved by the native kit.
    public static unsafe class Style
    {
        public static Color32 Color(StyleColor token)
        {
            Color32 color;
            Native.StyleToColor(token, &color);
            return color;
        }
    }

    public static class ResultExtensions
    {
        public static bool Clicked(this Result result) => (result & Result.Clicked) != 0;
        public static bool Changed(this Result result) => (result & Result.Changed) != 0;
        public static bool Submitted(this Result result) => (result & Result.Submitted) != 0;
        public static bool Hovered(this Result result) => (result & Result.Hovered) != 0;
    }
}
