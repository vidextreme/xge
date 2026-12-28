// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.ui
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct UIDocumentDescAbi
    {
        public uint Size;
        public UIDocumentFlags Flags;
        public int Order;
        public float ReferenceWidth;
        public float ReferenceHeight;
        public float Scale;
        public ulong View;
    }

    // Where an element is and what state it is in (UIElement.Info).
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UIElementInfo
    {
        internal uint Size;
        public UIElementType Type;
        internal uint Parent;
        public uint ChildCount;
        // Its box before transforms, in UI pixels of the document.
        public float X;
        public float Y;
        public float Width;
        public float Height;
        // As drawn: x, y of the top left, top right, bottom right and bottom left.
        public fixed float Corners[8];
        // One bit per UIState.
        public uint States;
        internal uint Shown;
        public float ScrollX;
        public float ScrollY;
        public float ContentWidth;
        public float ContentHeight;
        public int FirstItem;
        public int LastItem;

        public readonly bool IsShown => Shown != 0;
        public readonly bool Is(UIState state) => (States & (1u << (int)state)) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UIEventAbi
    {
        public UIEventType Type;
        public uint Document;
        public uint Element;
        public float Value;
    }

    // Where the mouse is over a document, in its UI pixels.
    [StructLayout(LayoutKind.Sequential)]
    public struct UIPointer
    {
        public float X;
        public float Y;
        public float WheelX;
        public float WheelY;
        // Bit 0: the left button is down.
        public uint Buttons;
        public uint Inside;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UIStatus
    {
        internal uint Size;
        public UIDevice Device;
        public UICursorMode Cursor;
        internal uint OverUI;
        internal uint FocusDocument;
        internal uint FocusElement;
        internal uint HoverDocument;
        internal uint HoverElement;
        internal uint TypingFlag;
        public uint Documents;
        public uint Elements;
        public uint Primitives;
        public float ViewWidth;
        public float ViewHeight;
        public float LayoutMs;
        public float DrawMs;

        public readonly bool PointerOverUI => OverUI != 0;
        public readonly bool Typing => TypingFlag != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Vector3Abi(xg.math.Vector3 v)
    {
        public float X = v.x;
        public float Y = v.y;
        public float Z = v.z;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UISurfaceDescAbi
    {
        public uint Size;
        public uint BlockedBy;
        public float MaxDistance;
        public float PixelsPerMetre;
        public float Width;
        public float Height;
        public ulong Actor;
        public ResourceGUID Texture;
        public xg.math.Matrix4x4 ToWorld;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct UIAreaDescAbi
    {
        public uint Size;
        public uint DoubleSided;
        public ulong Actor;
        public ResourceGUID Texture;
        public float Width;
        public float Height;
        public uint VertexCount;
        public uint IndexCount;
        public float* Vertices;
        public uint* Indices;
        public xg.math.Matrix4x4 ToWorld;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UIRayHitAbi
    {
        public uint Document;
        public uint Element;
        public Vector3Abi Point;
        public float Distance;
        public float X;
        public float Y;
    }

    internal static unsafe partial class UINative
    {
        private const string DLL = "xgScriptNative";

        [StructLayout(LayoutKind.Sequential)]
        public struct PropertyInfoAbi
        {
            public UIProperty Id;
            public UIValueKind Kind;
            public UIPropertyCard Card;
            public UIPropertyFlags Flags;
            public uint Types;
            public fixed float Default[4];
            public float Minimum;
            public float Maximum;
            public nint Name;
            public nint Label;
            public nint Tooltip;
            public nint Choices;
        }

        public static nint Engine => ScriptRuntime._enginePtr;
        public static uint Module => ScriptRuntime.ModuleID;

        [LibraryImport(DLL)] public static partial PropertyInfoAbi* XG_UIGetPropertyInfo(uint property);
        [LibraryImport(DLL)] public static partial void XG_UIGetPropertyDefault(UIElementType type, UIProperty property, float* value);
        [LibraryImport(DLL)] public static partial uint XG_UICreateDocument(nint engine, uint module, UIDocumentDescAbi* desc);
        [LibraryImport(DLL)] public static partial int XG_UISetDocument(nint engine, uint module, uint document, UIDocumentDescAbi* desc);
        [LibraryImport(DLL)] public static partial void XG_UIDestroyDocument(nint engine, uint module, uint document);
        [LibraryImport(DLL)] public static partial uint XG_UICreateElement(nint engine, uint module, uint document, uint parent, UIElementType type, uint index);
        [LibraryImport(DLL)] public static partial void XG_UIDestroyElement(nint engine, uint module, uint document, uint element);
        [LibraryImport(DLL)] public static partial int XG_UIMoveElement(nint engine, uint module, uint document, uint element, uint parent, uint index);
        [LibraryImport(DLL)] public static partial void XG_UISetValue(nint engine, uint module, uint document, uint element, UIState state, UIProperty property, float* value);
        [LibraryImport(DLL, StringMarshalling = StringMarshalling.Utf8)] public static partial void XG_UISetText(nint engine, uint module, uint document, uint element, UIState state, UIProperty property, string text);
        [LibraryImport(DLL)] public static partial void XG_UIClearValue(nint engine, uint module, uint document, uint element, UIState state, UIProperty property);
        [LibraryImport(DLL)] public static partial int XG_UIGetValue(nint engine, uint module, uint document, uint element, UIProperty property, float* value);
        [LibraryImport(DLL)] public static partial uint XG_UIGetText(nint engine, uint module, uint document, uint element, UIProperty property, byte* text, uint capacity);
        [LibraryImport(DLL)] public static partial void XG_UISetCustomState(nint engine, uint module, uint document, uint element, UIState state, int on);
        [LibraryImport(DLL)] public static partial void XG_UISetShownState(nint engine, uint module, uint document, uint element, UIState state);
        [LibraryImport(DLL)] public static partial uint XG_UICreateStyle(nint engine, uint module);
        [LibraryImport(DLL)] public static partial void XG_UIDestroyStyle(nint engine, uint module, uint style);
        [LibraryImport(DLL)] public static partial void XG_UIClearStyle(nint engine, uint module, uint style);
        [LibraryImport(DLL)] public static partial void XG_UISetStyleValue(nint engine, uint module, uint style, UIState state, UIProperty property, float* value);
        [LibraryImport(DLL, StringMarshalling = StringMarshalling.Utf8)] public static partial void XG_UISetStyleText(nint engine, uint module, uint style, UIState state, UIProperty property, string text);
        [LibraryImport(DLL)] public static partial void XG_UISetStyleTransition(nint engine, uint module, uint style, UIState state, float seconds, float delay, int ease);
        [LibraryImport(DLL)] public static partial void XG_UISetElementStyle(nint engine, uint module, uint document, uint element, uint style);
        [LibraryImport(DLL)] public static partial void XG_UIAnimate(nint engine, uint module, uint document, uint element, UIProperty property, float* to, float seconds, float delay, int ease, int hold);
        [LibraryImport(DLL)] public static partial void XG_UIShowValue(nint engine, uint module, uint document, uint element, UIProperty property, float* value);
        [LibraryImport(DLL)] public static partial int XG_UIGetRestValue(nint engine, uint module, uint document, uint element, UIProperty property, float* value);
        [LibraryImport(DLL)] public static partial void XG_UIStopAnimation(nint engine, uint module, uint document, uint element, UIProperty property);
        [LibraryImport(DLL)] public static partial int XG_UIGetElementInfo(nint engine, uint module, uint document, uint element, UIElementInfo* info);
        [LibraryImport(DLL)] public static partial int XG_UIGetDocumentSize(nint engine, uint module, uint document, float* width, float* height, float* scale);
        [LibraryImport(DLL)] public static partial uint XG_UIHitTest(nint engine, uint module, uint document, float x, float y, int blocking);
        [LibraryImport(DLL)] public static partial void XG_UISendPointer(nint engine, uint module, uint document, UIPointer* pointer);
        [LibraryImport(DLL)] public static partial void XG_UISendCommand(nint engine, uint module, uint document, UICommand command);
        [LibraryImport(DLL, StringMarshalling = StringMarshalling.Utf8)] public static partial void XG_UISendText(nint engine, uint module, uint document, string text);
        [LibraryImport(DLL)] public static partial void XG_UISetFocus(nint engine, uint module, uint document, uint element);
        [LibraryImport(DLL)] public static partial void XG_UIScrollTo(nint engine, uint module, uint document, uint element, float x, float y);
        [LibraryImport(DLL)] public static partial uint XG_UITakeEvents(nint engine, uint module, UIEventAbi* events, uint capacity);
        [LibraryImport(DLL)] public static partial void XG_UIGetStatus(nint engine, uint module, UIStatus* status);
        [LibraryImport(DLL)] public static partial uint XG_UIGetDocuments(nint engine, uint module, uint* documents, uint capacity);
        [LibraryImport(DLL)] public static partial void XG_UISetReferenceSize(nint engine, uint module, float width, float height);
        [LibraryImport(DLL)] public static partial void XG_UISetFallbackFonts(nint engine, uint module, ResourceGUID* fonts, uint count);
        [LibraryImport(DLL)] public static partial void XG_UIGetDefaultTheme(nint engine, uint module, ResourceGUID* theme);
        [LibraryImport(DLL)] public static partial void XG_UISetUserScale(nint engine, uint module, float scale);
        [LibraryImport(DLL)] public static partial float XG_UIGetUserScale(nint engine, uint module);
        [LibraryImport(DLL)] public static partial void XG_UISetSafeArea(nint engine, uint module, float* insets);
        [LibraryImport(DLL)] public static partial void XG_UISetCursorMode(nint engine, uint module, UICursorMode mode);
        [LibraryImport(DLL)] public static partial void XG_UISetReduceMotion(nint engine, uint module, int on);
        [LibraryImport(DLL)] public static partial void XG_UISetGameViewRect(nint engine, uint module, ulong view, float x, float y, float width, float height);
        [LibraryImport(DLL)] public static partial void XG_UISetInputActive(nint engine, uint module, int active);
        [LibraryImport(DLL)] public static partial void XG_UISetSurface(nint engine, uint module, uint document, UISurfaceDescAbi* surface);
        [LibraryImport(DLL)] public static partial uint XG_UISetArea(nint engine, uint module, uint area, UIAreaDescAbi* desc);
        [LibraryImport(DLL)] public static partial void XG_UISetPointerSource(nint engine, uint module, UIPointerSource source, Vector3Abi* origin, Vector3Abi* direction, int pressed);
        [LibraryImport(DLL)] public static partial int XG_UIRaycast(nint engine, uint module, Vector3Abi* origin, Vector3Abi* direction, float maxDistance, UIRayHitAbi* hit);
        [LibraryImport(DLL)] public static partial void XG_UIInvalidateAsset(nint engine, uint module, ResourceGUID* asset);
    }
}
