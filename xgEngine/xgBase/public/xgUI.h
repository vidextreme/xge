// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"
#include "xgResources.h"
#include "xgSubsystem.h"

// The game's UI (xg::ui): documents of elements that stay in memory, are laid out, styled and drawn by the engine and take
// input before the game does. The immediate kit the editor is drawn with is xg::imui, which this has nothing to do with.
namespace xg
{
    class Renderer;
    class InputSystem;
    class Window;
    struct xgEvent;
}

namespace xg::ui
{
    XG_ENUM()
    enum class UIElementType : uint32_t
    {
        // Places its children freely, by their anchors.
        Canvas = 0,
        Row,
        Column,
        // Equal columns, rows as high as their highest child.
        Grid,
        // Children on top of each other.
        Stack,
        // A column or row that is longer than what is shown of it.
        Scroll,
        // A Scroll that repeats one document per item and only makes the visible ones.
        List,
        Text,
        Image,
        Button,
        Progress,
        Slider,
        Toggle,
        Input,
        // The key or button of a control, for the device used last.
        InputIcon,
        // Another document inside this one.
        Document,
        Count,
    };

    // How an element looks right now. A later state wins over an earlier one.
    XG_ENUM()
    enum class UIState : uint32_t
    {
        Normal = 0,
        // A Toggle that is on.
        Checked,
        Custom0,
        Custom1,
        Custom2,
        Custom3,
        Custom4,
        Custom5,
        Custom6,
        Custom7,
        Focus,
        Hover,
        Pressed,
        Disabled,
        Count,
    };

    XG_ENUM()
    enum class UIValueKind : uint32_t
    {
        Number = 0,
        Bool,
        // One of UIPropertyInfo::Choices.
        Choice,
        // Four floats, sRGB with alpha.
        Color,
        Text,
        // A texture: "<asset guid>", later "<asset guid>/<sprite>".
        Image,
        // "<asset guid>", empty for the default font.
        Font,
        // The id of an element of the same document.
        Element,
    };

    // The card of the UI Designer a property is on.
    XG_ENUM()
    enum class UIPropertyCard : uint32_t
    {
        Element = 0,
        Placement,
        Layout,
        Text,
        Image,
        Value,
        Colors,
        Shape,
        Motion,
        Navigation,
        Effects,
    };

    XG_ENUM(flags)
    enum class UIPropertyFlags : uint32_t
    {
        None = 0,
        // Changing it runs the layout.
        Layout = 1u << 0,
        // Can be animated.
        Animatable = 1u << 1,
        // Can be part of a style.
        Styled = 1u << 2,
        // Only for elements directly in a Canvas.
        InCanvas = 1u << 3,
        // Only for elements that aren't directly in a Canvas.
        InFlow = 1u << 4,
        // Kept by the engine or scripts, never saved or shown.
        Internal = 1u << 5,
    };

    XG_ENUM()
    enum class UIAnchor : uint32_t { Start = 0, Center, End, Stretch };
    XG_ENUM()
    enum class UISize : uint32_t { Fixed = 0, Fit, Fill };
    XG_ENUM()
    enum class UIAlign : uint32_t { Start = 0, Center, End, Stretch };
    XG_ENUM()
    enum class UIJustify : uint32_t { Start = 0, Center, End, SpaceBetween };
    XG_ENUM()
    enum class UITextAlign : uint32_t { Start = 0, Center, End };
    XG_ENUM()
    enum class UIOverflow : uint32_t { Visible = 0, Clip, Ellipsis };
    XG_ENUM()
    enum class UIImageFit : uint32_t { Stretch = 0, Contain, Cover };
    XG_ENUM()
    enum class UIGradient : uint32_t { None = 0, Linear, Radial };
    XG_ENUM()
    enum class UIDirection : uint32_t { Vertical = 0, Horizontal, Both };

    // Every property an element can have. UIPropertyInfo (GetUIPropertyInfo) says what each is; new ones go before Count.
    XG_ENUM()
    enum class UIProperty : uint32_t
    {
        Visible = 0,
        Enabled,
        AnchorX,
        AnchorY,
        X,
        Y,
        EndX,
        EndY,
        SafeArea,
        WidthMode,
        Width,
        HeightMode,
        Height,
        MinWidth,
        MinHeight,
        MaxWidth,
        MaxHeight,
        Grow,
        AlignSelf,
        PaddingStart,
        PaddingTop,
        PaddingEnd,
        PaddingBottom,
        Gap,
        Align,
        Justify,
        Wrap,
        Columns,
        Clip,
        Direction,
        ItemSize,
        Text,
        TextKey,
        Placeholder,
        Font,
        FontSize,
        Bold,
        TextAlign,
        TextVertical,
        WrapText,
        Overflow,
        MaxLines,
        LineHeight,
        LetterSpacing,
        Image,
        ImageFit,
        Control,
        Value,
        Minimum,
        Maximum,
        Step,
        MaxLength,
        Password,
        Fill,
        FillOpacity,
        Color,
        Outline,
        OutlineWidth,
        Corners,
        Opacity,
        OffsetX,
        OffsetY,
        Scale,
        Rotation,
        PivotX,
        PivotY,
        Focusable,
        BlockPointer,
        NavigateUp,
        NavigateDown,
        NavigateStart,
        NavigateEnd,
        ItemCount,
        ItemIndex,
        Gradient,
        FillEnd,
        GradientAngle,
        Shadow,
        ShadowX,
        ShadowY,
        ShadowBlur,
        ShadowSpread,
        BackgroundBlur,
        SoftEdge,
        Mask,
        MaskFit,
        TextOutline,
        TextOutlineWidth,
        TextShadow,
        TextShadowX,
        TextShadowY,
        TextShadowBlur,
        Count,
    };

    struct UIPropertyInfo
    {
        UIProperty Id;
        UIValueKind Kind;
        UIPropertyCard Card;
        UIPropertyFlags Flags;
        // One bit per UIElementType that has it.
        uint32_t Types;
        float Default[4];
        float Minimum;
        float Maximum;
        // How the file and scripts name it, how the editor does, what it does, and for a Choice its names, '|' between them.
        const char* Name;
        const char* Label;
        const char* Tooltip;
        const char* Choices;
    };

    XG_ENUM(flags)
    enum class UIDocumentFlags : uint32_t
    {
        None = 0,
        // Not drawn, no input.
        Hidden = 1u << 0,
        // What is below it gets no input.
        Modal = 1u << 1,
        // Wants the mouse: a hidden or locked cursor is given back while it is open.
        Pointer = 1u << 2,
        // One UI pixel is one screen pixel, whatever the size of the screen.
        FixedPixels = 1u << 3,
        // Start is on the right.
        RightToLeft = 1u << 4,
        // Shows how it looks, and takes no input.
        NoInput = 1u << 5,
        // Back closes it (UIEventType::Back is sent, the owner closes it).
        CloseOnBack = 1u << 6,
        // Transitions and animations follow the game's time scale.
        GameTime = 1u << 7,
        // On a flat surface in the scene, drawn by every view of it (UISurfaceDesc).
        World = 1u << 8,
        // Into a render texture (UISurfaceDesc::Texture).
        Texture = 1u << 9,
        // World: shows from behind too.
        DoubleSided = 1u << 10,
        // World: not hidden by what is in front of it.
        AlwaysOnTop = 1u << 11,
        // World: bloom, fog and tone mapping change it.
        AffectedByPost = 1u << 12,
        // World: turns to the camera.
        FaceCamera = 1u << 13,
    };

    // What points at the UI in the scene.
    XG_ENUM()
    enum class UIPointerSource : uint32_t
    {
        // The mouse, or the middle of the screen while the cursor is locked.
        Mouse = 0,
        ScreenCenter = 1,
        // A ray from code.
        Ray = 2,
    };

    // Where a document with UIDocumentFlags::World or Texture is.
    struct UISurfaceDesc
    {
        // Set by the caller (sizeof(UISurfaceDesc)).
        uint32_t Size;
        // The physics layers whose bodies stop the pointer; 0: none.
        uint32_t BlockedBy;
        // How far away the pointer reaches it, in metres; 0: any distance.
        float MaxDistance;
        // World: its size in metres, and how many UI pixels one of them has.
        float PixelsPerMetre;
        float Width;
        float Height;
        // Its own body doesn't stop the pointer.
        uint64_t Actor;
        // Texture: the render texture's asset.
        ResourceGUID Texture;
        // World: its middle, with x to the right and y up; row vectors.
        float ToWorld[16];
    };
    static_assert(sizeof(UISurfaceDesc) == 112, "UISurfaceDesc is mirrored in managed code");

    // A part of the scene that shows a render texture with UI: the pointer reaches the UI through it.
    struct UIAreaDesc
    {
        // Set by the caller (sizeof(UIAreaDesc)).
        uint32_t Size;
        // The rectangle only; triangles are met from both sides.
        uint32_t DoubleSided;
        uint64_t Actor;
        ResourceGUID Texture;
        // A rectangle around its middle, in metres; or triangles when there are any. Vertices are x, y, z, u, v. null with
        // the counts of before: they stay as they are.
        float Width;
        float Height;
        uint32_t VertexCount;
        uint32_t IndexCount;
        const float* Vertices;
        const uint32_t* Indices;
        float ToWorld[16];
    };
    static_assert(sizeof(UIAreaDesc) == 128, "UIAreaDesc is mirrored in managed code");

    struct UIRayHit
    {
        uint32_t Document;
        // 0: a part of the document nothing is in.
        uint32_t Element;
        float Point[3];
        float Distance;
        // In UI pixels of the document.
        float X;
        float Y;
    };
    static_assert(sizeof(UIRayHit) == 32, "UIRayHit is mirrored in managed code");

    struct UICamera
    {
        float Eye[3];
        float Forward[3];
        float Up[3];
        // Radians, from top to bottom (FovAxis 0) or from side to side (1).
        float FieldOfView;
        uint32_t FovAxis;
        // Half the view's height, 0 for a perspective camera.
        float OrthographicSize;
    };

    // What the UI asks about the scene.
    class UISceneQuery
    {
    public:
        // The main camera; false without one.
        virtual bool GetCamera(UICamera* camera) = 0;
        // Whether a body of these layers is nearer along the ray. actor's own don't count.
        virtual bool IsBlocked(const float* origin, const float* direction, float distance, uint32_t layers, uint64_t actor) = 0;
        // The layer an actor is on, 0 to 31.
        virtual uint32_t GetLayer(uint64_t actor) = 0;

    protected:
        ~UISceneQuery() = default;
    };

    struct UIDocumentDesc
    {
        // Set by the caller (sizeof(UIDocumentDesc)).
        uint32_t Size;
        UIDocumentFlags Flags;
        // Later ones of the same order are on top.
        int32_t Order;
        // The size it was made for; 0 = the project's.
        float ReferenceWidth;
        float ReferenceHeight;
        // Multiplies the scale; 0 = 1.
        float Scale;
        // The render view it is drawn in, 0 = the Game view.
        uint64_t View;
    };
    static_assert(sizeof(UIDocumentDesc) == 32, "UIDocumentDesc is mirrored in managed code");

    struct UIElementInfo
    {
        uint32_t Size;
        UIElementType Type;
        uint32_t Parent;
        uint32_t ChildCount;
        // Its box before transforms, in UI pixels of the document.
        float X;
        float Y;
        float Width;
        float Height;
        // The corners as drawn, in UI pixels: x, y of the top left, top right, bottom right and bottom left.
        float Corners[8];
        // One bit per UIState.
        uint32_t States;
        uint32_t Shown;
        // Scroll and List: how far it is scrolled, and the size of what is in it.
        float ScrollX;
        float ScrollY;
        float ContentWidth;
        float ContentHeight;
        // List: the items that are shown.
        int32_t FirstItem;
        int32_t LastItem;
    };
    static_assert(sizeof(UIElementInfo) == 96, "UIElementInfo is mirrored in managed code");

    XG_ENUM()
    enum class UIEventType : uint32_t
    {
        None = 0,
        Click,
        // Value: the new value of a Slider or Toggle.
        ValueChanged,
        // The text of an Input changed; GetText has it.
        TextChanged,
        // Enter in an Input.
        Submit,
        HoverStart,
        HoverEnd,
        FocusStart,
        FocusEnd,
        // Back was pressed while the document was on top.
        Back,
        // An animation (Animate) reached its end. Value: its UIProperty.
        AnimationEnd,
    };

    struct UIEvent
    {
        UIEventType Type;
        uint32_t Document;
        uint32_t Element;
        float Value;
    };
    static_assert(sizeof(UIEvent) == 16, "UIEvent is mirrored in managed code");

    XG_ENUM()
    enum class UIDevice : uint32_t { Mouse = 0, Keyboard, Gamepad };

    XG_ENUM()
    enum class UICursorMode : uint32_t
    {
        Normal = 0,
        Hidden,
        // Hidden and kept in the window; only its movement counts.
        Locked,
    };

    XG_ENUM()
    enum class UICommand : uint32_t
    {
        None = 0,
        Up,
        Down,
        Left,
        Right,
        Next,
        Previous,
        Submit,
        Back,
    };

    // Where the mouse is over a view, and what is held.
    struct UIPointer
    {
        // UI pixels of the document given with it, or pixels of the view.
        float X;
        float Y;
        float WheelX;
        float WheelY;
        // Bit 0: the left button is down.
        uint32_t Buttons;
        // Whether it is over the view at all.
        uint32_t Inside;
    };
    static_assert(sizeof(UIPointer) == 24, "UIPointer is mirrored in managed code");

    struct UIStatus
    {
        uint32_t Size;
        UIDevice Device;
        UICursorMode Cursor;
        uint32_t PointerOverUI;
        uint32_t FocusDocument;
        uint32_t FocusElement;
        uint32_t HoverDocument;
        uint32_t HoverElement;
        // An Input has the focus: letters are typed, not controls.
        uint32_t Typing;
        uint32_t Documents;
        uint32_t Elements;
        uint32_t Primitives;
        float ViewWidth;
        float ViewHeight;
        // Milliseconds of the last layout and draw.
        float LayoutMs;
        float DrawMs;
    };
    static_assert(sizeof(UIStatus) == 64, "UIStatus is mirrored in managed code");

    // The list the engine, the editor and tools share: types are named by their enum member.
    const UIPropertyInfo* GetUIPropertyInfo(uint32_t property);
    const char* GetUIElementTypeName(uint32_t type);
    const char* GetUIStateName(uint32_t state);
    // What an element of the type starts with: UIPropertyInfo::Default, but for a few.
    void GetUIPropertyDefault(UIElementType type, UIProperty property, float* value);

    // Created by game.kernel. Main thread only. Documents belong to a module and go with it (ReleaseModule). Ids of documents
    // and elements are never 0 and aren't used again soon; calls with an old one do nothing.
    class UISystem : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(UISystem)
    public:
        virtual ~UISystem() = default;

        virtual uint32_t CreateDocument(uint32_t moduleId, const UIDocumentDesc* desc) = 0;
        virtual bool SetDocument(uint32_t document, const UIDocumentDesc* desc) = 0;
        virtual void DestroyDocument(uint32_t document) = 0;
        virtual void ReleaseModule(uint32_t moduleId) = 0;

        // parent 0: the document's root (replaces it). index past the end: last.
        virtual uint32_t CreateElement(uint32_t document, uint32_t parent, UIElementType type, uint32_t index) = 0;
        virtual void DestroyElement(uint32_t document, uint32_t element) = 0;
        virtual bool MoveElement(uint32_t document, uint32_t element, uint32_t parent, uint32_t index) = 0;

        // The element's own values, per state. Numbers, bools, choices, colours and elements are floats; the others text.
        virtual void SetValue(uint32_t document, uint32_t element, UIState state, UIProperty property, const float* value) = 0;
        virtual void SetText(uint32_t document, uint32_t element, UIState state, UIProperty property, const char* text) = 0;
        virtual void ClearValue(uint32_t document, uint32_t element, UIState state, UIProperty property) = 0;
        // What it is now, with its style, state and animations. Text: returns the length, writes up to capacity - 1 bytes.
        virtual bool GetValue(uint32_t document, uint32_t element, UIProperty property, float* value) const = 0;
        virtual uint32_t GetText(uint32_t document, uint32_t element, UIProperty property, char* text, uint32_t capacity) const = 0;
        virtual void SetCustomState(uint32_t document, uint32_t element, UIState state, bool on) = 0;
        // A state shown whatever the input does (the editor); None (Normal) ends it.
        virtual void SetShownState(uint32_t document, uint32_t element, UIState state) = 0;

        virtual uint32_t CreateStyle(uint32_t moduleId) = 0;
        virtual void DestroyStyle(uint32_t style) = 0;
        virtual void ClearStyle(uint32_t style) = 0;
        virtual void SetStyleValue(uint32_t style, UIState state, UIProperty property, const float* value) = 0;
        virtual void SetStyleText(uint32_t style, UIState state, UIProperty property, const char* text) = 0;
        // How an element gets to this state. ease is an EaseType.
        virtual void SetStyleTransition(uint32_t style, UIState state, float seconds, float delay, int32_t ease) = 0;
        virtual void SetElementStyle(uint32_t document, uint32_t element, uint32_t style) = 0;

        // Moves a property from what it is now. hold: it keeps the last value until StopAnimation or SetValue.
        virtual void Animate(uint32_t document, uint32_t element, UIProperty property, const float* to, float seconds, float delay, int32_t ease,
            bool hold) = 0;
        virtual void StopAnimation(uint32_t document, uint32_t element, UIProperty property) = 0;

        virtual bool GetElementInfo(uint32_t document, uint32_t element, UIElementInfo* info) = 0;
        // The size of the document in UI pixels, and how many view pixels one of them is.
        virtual bool GetDocumentSize(uint32_t document, float* width, float* height, float* scale) = 0;
        // The topmost element under a point in UI pixels, 0 when there is none. blocking: only those that take the pointer.
        virtual uint32_t HitTest(uint32_t document, float x, float y, bool blocking) = 0;

        // Input from code (the editor's preview, tools): as if a device had sent it to this document only.
        virtual void SendPointer(uint32_t document, const UIPointer* pointer) = 0;
        virtual void SendCommand(uint32_t document, UICommand command) = 0;
        virtual void SendText(uint32_t document, const char* text) = 0;
        // element 0: no focus.
        virtual void SetFocus(uint32_t document, uint32_t element) = 0;
        virtual void ScrollTo(uint32_t document, uint32_t element, float x, float y) = 0;

        // The module's events since the last call, oldest first. Returns how many were written.
        virtual uint32_t TakeEvents(uint32_t moduleId, UIEvent* events, uint32_t capacity) = 0;
        virtual void GetStatus(UIStatus* status) const = 0;
        // The open documents of the Game view, topmost first. Returns how many there are.
        virtual uint32_t GetDocuments(uint32_t* documents, uint32_t capacity) const = 0;

        // Project settings: the reference size, the fonts tried when one lacks a letter, and the player's own UI scale.
        virtual void SetReferenceSize(float width, float height) = 0;
        virtual void SetFallbackFonts(const ResourceGUID* fonts, uint32_t count) = 0;
        virtual void SetUserScale(float scale) = 0;
        virtual float GetUserScale() const = 0;
        // Parts of the screen's edges that are covered or cut off, in pixels: left, top, right, bottom.
        virtual void SetSafeArea(const float* insets) = 0;
        // What the game wants the cursor to be; a document with UIDocumentFlags::Pointer overrules it while it is open.
        virtual void SetCursorMode(UICursorMode mode) = 0;
        // Shortens transitions and animations to their end.
        virtual void SetReduceMotion(bool on) = 0;

        // Where a Game view is in the window, in pixels (the editor; the player's view fills the window). width 0: not shown.
        virtual void SetGameViewRect(uint64_t view, float x, float y, float width, float height) = 0;
        // Whether the game's UI takes input (play mode).
        virtual void SetInputActive(bool active) = 0;

        // The engine, once a frame: before the game updates, and before the frame is drawn.
        virtual void UpdateInput(InputSystem* input, Window* window, const xgEvent* events, int32_t eventCount, float dt) = 0;
        virtual void Update(Renderer* renderer, float dt, float gameDt) = 0;
        virtual void DetachRenderer() = 0;

        // Forgets a font or image that was built again.
        virtual void InvalidateAsset(const ResourceGUID* asset) = 0;

        // The project's theme, for the managed side: a player gets it from its GameSettings.xgs.
        virtual void SetDefaultTheme(const ResourceGUID* theme) = 0;
        virtual void GetDefaultTheme(ResourceGUID* theme) const = 0;

        // Shows a value in place of its own until StopAnimation, SetValue or Animate: a motion that is worked out elsewhere.
        virtual void ShowValue(uint32_t document, uint32_t element, UIProperty property, const float* value) = 0;
        // What it is without animations.
        virtual bool GetRestValue(uint32_t document, uint32_t element, UIProperty property, float* value) = 0;

        // Where a World or Texture document is; it shows nothing before the first call.
        virtual void SetSurface(uint32_t document, const UISurfaceDesc* surface) = 0;
        // area 0: makes one. surface null: removes it. Returns its id.
        virtual uint32_t SetArea(uint32_t moduleId, uint32_t area, const UIAreaDesc* desc) = 0;
        // pressed counts as the left mouse button. origin and direction are for UIPointerSource::Ray.
        virtual void SetPointerSource(UIPointerSource source, const float* origin, const float* direction, bool pressed) = 0;
        // The nearest World or Texture document on a ray, whatever is solid before it.
        virtual bool Raycast(const float* origin, const float* direction, float maxDistance, UIRayHit* hit) = 0;
        // Valid until it is replaced or null.
        virtual void SetSceneQuery(UISceneQuery* query) = 0;
    };
}
