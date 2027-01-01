// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using xg.math;

[assembly: DisableRuntimeMarshalling]

namespace xg.imui
{
    // Mirrors xg::imui::PanelDesc.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct NativePanelDesc
    {
        public uint Size;
        public byte* Title;
        public byte* MenuPath;
        public DockSlot Slot;
        public Icon PanelIcon;
        public PanelFlags Flags;
        public delegate* unmanaged<nint, nint, void> OnGUI;
        public delegate* unmanaged<nint, void> OnOpen;
        public delegate* unmanaged<nint, void> OnClose;
        public nint User;
        public Rect InitialRect;
    }

    // 1:1 bindings to xgImUI.h. Every XG_ImUI export used by managed code is declared here.
    // C++ bool crosses as byte; struct arguments cross by pointer.
    internal static unsafe partial class Native
    {
        private const string DLL = "xgImUIKit";
        public const uint ApiVersion = 70;

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetApiVersion")]
        public static partial uint GetApiVersion();

        [LibraryImport(DLL, EntryPoint = "XG_ImUIRegisterPanel")]
        public static partial nint RegisterPanel(NativePanelDesc* desc);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIUnregisterPanel")]
        public static partial void UnregisterPanel(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIOpenPanel")]
        public static partial void OpenPanel(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIClosePanel")]
        public static partial void ClosePanel(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsPanelOpen")]
        public static partial byte IsPanelOpen(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFocusPanel")]
        public static partial void FocusPanel(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDockPanel")]
        public static partial void DockPanel(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIRequestRepaint")]
        public static partial void RequestRepaint(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetPanelSizeLimits")]
        public static partial void SetPanelSizeLimits(nint panel, Vector2* minSize, Vector2* maxSize);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsPanelFullscreen")]
        public static partial byte IsPanelFullscreen(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetPanelPlace")]
        public static partial byte GetPanelPlace(nint panel, NativePanelPlace* place);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawOverlayTexture")]
        public static partial void DrawOverlayTexture(ulong textureId, Rect* rect, Vector2* uv0, Vector2* uv1, Color32 outline);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetPanelFullscreen")]
        public static partial byte SetPanelFullscreen(nint panel, byte fullscreen);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetPanelSize")]
        public static partial void SetPanelSize(nint panel, Vector2* size);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetPanelFrameAlpha")]
        public static partial void SetPanelFrameAlpha(nint panel, float alpha);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetPanelTabButton", StringMarshalling = StringMarshalling.Utf8)]
        public static partial void SetPanelTabButton(nint panel, Icon icon, byte on, string? tooltip);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITakePanelTabButton")]
        public static partial byte TakePanelTabButton(nint panel);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetPanelTint")]
        public static partial void SetPanelTint(nint panel, Color32 color);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetPanelAttach")]
        internal static partial void SetPanelAttach(nint panel, PanelAttachAbi* attach);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetPanelAttach")]
        internal static partial byte GetPanelAttach(nint panel, PanelAttachAbi* attach);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIRegisterMenuItem")]
        public static partial nint RegisterMenuItem(byte* path, byte* shortcut, delegate* unmanaged<nint, void> callback, nint user);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIUnregisterMenuItem")]
        public static partial void UnregisterMenuItem(nint item);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetShellBar")]
        public static partial void SetShellBar(ShellBar bar, delegate* unmanaged<nint, nint, void> callback, nint user);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIResetLayout")]
        public static partial void ResetLayout();

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetLayoutText")]
        public static partial int GetLayoutText(byte* buffer, int capacity);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetLayoutText", StringMarshalling = StringMarshalling.Utf8)]
        public static partial void SetLayoutText(string text);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsLayoutDirty")]
        public static partial byte IsLayoutDirty();

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetDockOutline")]
        public static partial void SetDockOutline(Color32 color);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetLonePanelGrip")]
        public static partial void SetLonePanelGrip(byte enabled);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetAnimations")]
        public static partial void SetAnimations(byte enabled);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIAreAnimationsEnabled")]
        public static partial byte AreAnimationsEnabled();

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetItemDrag")]
        public static partial void SetItemDrag(byte dragging);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsItemDragOverTab")]
        public static partial byte IsItemDragOverTab();

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginStripTabs")]
        public static partial StripTabsPlace BeginStripTabs(nint ctx, StripTabsDesc* desc, StripTabsInfo* info);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIStripTabClicked")]
        public static partial void StripTabClicked(nint ctx, byte selected);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndStripTabs")]
        public static partial void EndStripTabs(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetIconTints")]
        public static partial void SetIconTints(byte enabled);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPushID")]
        public static partial void PushID(nint ctx, byte* id);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPushIDPtr")]
        public static partial void PushIDPtr(nint ctx, nint id);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPushIDInt")]
        public static partial void PushIDInt(nint ctx, int id);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPopID")]
        public static partial void PopID(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUILabel")]
        public static partial Result Label(nint ctx, byte* text);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIButton")]
        public static partial Result Button(nint ctx, byte* label);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFieldFloat")]
        public static partial Result FieldFloat(nint ctx, byte* label, float* value, float speed);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFieldInt")]
        public static partial Result FieldInt(nint ctx, byte* label, int* value, float speed);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFieldVector")]
        public static partial Result FieldVector(nint ctx, byte* label, float* values, int count, float speed);

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        public struct NumberFieldStyleAbi
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(4)] public NumberFieldFlags Flags;
            [FieldOffset(8)] public float Min;
            [FieldOffset(12)] public float Max;
            [FieldOffset(16)] public byte* NotchTags;
            [FieldOffset(24)] public uint ReadOnlyMask;
        }

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFieldNumbers")]
        public static partial Result FieldNumbers(nint ctx, byte* label, float* values, int count, float speed, NumberFieldStyleAbi* style);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFieldText")]
        public static partial Result FieldText(nint ctx, byte* label, byte* buffer, int capacity);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISliderFloat")]
        public static partial Result SliderFloat(nint ctx, byte* label, float* value, float min, float max);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISliderInt")]
        public static partial Result SliderInt(nint ctx, byte* label, int* value, int min, int max);

        [LibraryImport(DLL, EntryPoint = "XG_ImUICheckbox")]
        public static partial Result Checkbox(nint ctx, byte* label, byte* value);

        [LibraryImport(DLL, EntryPoint = "XG_ImUICombo")]
        public static partial Result Combo(nint ctx, byte* label, int* index, byte** items, int count);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIComboDetail")]
        public static partial Result ComboDetail(nint ctx, byte* label, int* index, byte** items, int count, delegate* unmanaged<nint, nint, int, Rect*, void> detail, nint user);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIItemDetail")]
        public static partial byte ItemDetail(nint ctx, byte* id, Vector2* size, Vector2* outPosition);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPlaceBeside")]
        public static partial void PlaceBeside(nint ctx, Rect* anchor, Vector2* size, Vector2* outPosition);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFoldout")]
        public static partial Result Foldout(nint ctx, byte* label, byte* open);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPropertyLabel")]
        public static partial Result PropertyLabel(nint ctx, byte* label, byte* value);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFieldPicker")]
        public static partial Result FieldPicker(nint ctx, byte* label, byte* text, Icon icon, Color32 iconColor, nint thumbnail, byte* chip, byte open);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFieldPickerEx")]
        public static partial Result FieldPickerEx(nint ctx, byte* label, byte* text, Icon icon, Color32 iconColor, nint thumbnail, byte* chip, byte open, float thumbnailSize);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsRectVisible")]
        public static partial byte IsRectVisible(nint ctx, Rect* rect);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIToggleButton")]
        public static partial Result ToggleButton(nint ctx, byte* label, byte* on);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIconToggle")]
        public static partial Result IconToggle(nint ctx, byte* id, Icon icon, byte* on, Color32 color, byte* text);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISearchField")]
        public static partial Result SearchField(nint ctx, byte* id, byte* buffer, int capacity, float width);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIconButton")]
        public static partial Result IconButton(nint ctx, byte* id, Icon icon, Vector2* position, float size, Color32 color);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIHitArea")]
        public static partial Result HitArea(nint ctx, byte* id, Rect* rect);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDragOverTab")]
        public static partial DragHover DragOverTab(nint ctx, byte* id, Rect* rect);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsMouseOver")]
        public static partial byte IsMouseOver(nint ctx, Rect* rect);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIWindowDragArea")]
        public static partial Result WindowDragArea(nint ctx, byte* id, Rect* rect);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIItemTooltip")]
        public static partial void ItemTooltip(nint ctx, byte* text);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIOpenPopup")]
        public static partial void OpenPopup(nint ctx, byte* id);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginModal")]
        public static partial byte BeginModal(nint ctx, byte* id, byte* title, Vector2* size);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginCardModal")]
        public static partial byte BeginCardModal(nint ctx, byte* id, Vector2* size);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndModal")]
        public static partial void EndModal(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUICloseModal")]
        public static partial void CloseModal(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginPopup")]
        public static partial byte BeginPopup(nint ctx, byte* id, Vector2* position, Vector2* size);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetPopupMaxHeight")]
        public static partial float GetPopupMaxHeight(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIScrollToRect")]
        public static partial void ScrollToRect(nint ctx, Rect* rect);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIKeepPopupOnEscape")]
        public static partial void KeepPopupOnEscape(nint ctx, [MarshalAs(UnmanagedType.U1)] bool keep);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginPopupPadded")]
        public static partial byte BeginPopupPadded(nint ctx, byte* id, Vector2* position, Vector2* size, float padding);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndPopup")]
        public static partial void EndPopup(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginOverlay")]
        public static partial byte BeginOverlay(nint ctx, byte* id, Vector2* position, Vector2* size);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndOverlay")]
        public static partial void EndOverlay(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITextField")]
        public static partial Result TextField(nint ctx, byte* id, byte* hint, byte* buffer, int capacity, float width);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITextFieldEx")]
        public static partial Result TextFieldEx(nint ctx, byte* id, byte* hint, byte* buffer, int capacity, float width, TextFieldFlags flags);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsKeyPressed")]
        public static partial byte IsKeyPressed(nint ctx, Key key, byte repeat);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsKeyDown")]
        public static partial byte IsKeyDown(nint ctx, Key key);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetKeyModifiers")]
        public static partial KeyModifiers GetKeyModifiers(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetInputState")]
        public static partial void GetInputState(nint ctx, InputState* state);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsItemActive")]
        public static partial byte IsItemActive(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsAnyItemActive")]
        public static partial byte IsAnyItemActive(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetKeyboardFocusHere")]
        public static partial void SetKeyboardFocusHere(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetClipboardText")]
        public static partial void SetClipboardText(nint ctx, byte* text);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetClipboardVersion")]
        public static partial uint GetClipboardVersion();

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetClipboardText")]
        public static partial nint GetClipboardText(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetItemRect")]
        public static partial byte GetItemRect(nint ctx, Rect* rect);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetCursorPosition")]
        public static partial byte GetCursorPosition(nint ctx, Vector2* position);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetCursorX")]
        public static partial void SetCursorX(nint ctx, float x);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIconFrameButton")]
        public static partial Result IconFrameButton(nint ctx, byte* id, Icon icon, Color32 color);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetMouseCursor")]
        public static partial void SetMouseCursor(nint ctx, MouseCursor cursor);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetMousePosition")]
        public static partial byte GetMousePosition(nint ctx, Vector2* position);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetWindowOrigin")]
        public static partial byte GetWindowOrigin(nint ctx, Vector2* origin);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITextBox")]
        public static partial Result TextBox(nint ctx, byte* id, byte* hint, byte* buffer, int capacity, Vector2* size, TextFieldFlags flags);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITextArea")]
        public static partial Result TextArea(nint ctx, byte* id, byte* text, Vector2* size);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPushFont")]
        public static partial void PushFont(nint ctx, FontStyle style);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPopFont")]
        public static partial void PopFont(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPushFontSized")]
        public static partial void PushFontSized(nint ctx, FontStyle style, float size);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginDisabled")]
        public static partial void BeginDisabled(nint ctx, byte disabled);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndDisabled")]
        public static partial void EndDisabled(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITakeRowRightClick")]
        public static partial byte TakeRowRightClick(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITakeCardRightClick")]
        public static partial byte TakeCardRightClick(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetCardAction", StringMarshalling = StringMarshalling.Utf8)]
        public static partial void SetCardAction(nint ctx, Icon icon, string? tooltip, [MarshalAs(UnmanagedType.U1)] bool enabled);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITakeCardAction")]
        public static partial byte TakeCardAction(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetCardDrag")]
        public static partial void SetCardDrag(nint ctx, [MarshalAs(UnmanagedType.U1)] bool enabled);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITakeCardDrag")]
        public static partial byte TakeCardDrag(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetCardMenu", StringMarshalling = StringMarshalling.Utf8)]
        public static partial void SetCardMenu(nint ctx, string? tooltip);

        [LibraryImport(DLL, EntryPoint = "XG_ImUITakeCardMenu")]
        public static partial byte TakeCardMenu(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIAddCardBadge", StringMarshalling = StringMarshalling.Utf8)]
        public static partial void AddCardBadge(nint ctx, string text, Color32 color, string? tooltip);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIIsMouseDown")]
        public static partial byte IsMouseDown(nint ctx, int button);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetMixedValue")]
        public static partial void SetMixedValue(nint ctx, uint mask);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginToolbar")]
        public static partial void BeginToolbar(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndToolbar")]
        public static partial void EndToolbar(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginHorizontal")]
        public static partial void BeginHorizontal(nint ctx, float spacing);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndHorizontal")]
        public static partial void EndHorizontal(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginVertical")]
        public static partial void BeginVertical(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndVertical")]
        public static partial void EndVertical(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIFlexibleSpace")]
        public static partial void FlexibleSpace(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISpace")]
        public static partial void Space(nint ctx, float pixels);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISameLine")]
        public static partial void SameLine(nint ctx, float spacing);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIAlignRight")]
        public static partial void AlignRight(nint ctx, float width);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIAvailableSize")]
        public static partial Vector2 AvailableSize(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISplitter")]
        public static partial Result Splitter(nint ctx, byte* id, float* size, float minSize, float maxSize);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISplitterVertical")]
        public static partial Result SplitterVertical(nint ctx, byte* id, float* size, float minSize, float maxSize);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginList")]
        public static partial byte BeginList(nint ctx, byte* id, Vector2* size, ListState* state);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndList")]
        public static partial void EndList(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginListRow")]
        public static partial Result BeginListRow(nint ctx, int index, byte selected);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndListRow")]
        public static partial void EndListRow(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginTreeRow")]
        public static partial Result BeginTreeRow(nint ctx, int index, int depth, TreeRowFlags flags);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndTreeRow")]
        public static partial void EndTreeRow(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginScrollArea")]
        public static partial byte BeginScrollArea(nint ctx, byte* id, Vector2* size, ScrollAreaFlags flags);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndScrollArea")]
        public static partial void EndScrollArea(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetScroll")]
        public static partial byte GetScroll(nint ctx, Vector2* scroll, Vector2* maxScroll);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetScroll")]
        public static partial void SetScroll(nint ctx, Vector2* scroll);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginRegion")]
        public static partial byte BeginRegion(nint ctx, byte* id, Rect* rect, Vector2* contentSize);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndRegion")]
        public static partial void EndRegion(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginCard")]
        public static partial byte BeginCard(nint ctx, byte* id, byte* title, Icon icon, nint texture, Color32 iconColor, byte* open);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndCard")]
        public static partial void EndCard(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIGetPanelPlacement")]
        public static partial byte GetPanelPlacement(nint ctx, PanelPlacement* placement);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIBeginCanvas")]
        public static partial Result BeginCanvas(nint ctx, byte* id, Vector2* size, Rect* outRect);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIEndCanvas")]
        public static partial void EndCanvas(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISetDrawLayer")]
        public static partial void SetDrawLayer(nint ctx, DrawLayer layer);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPushClipRect")]
        public static partial void PushClipRect(nint ctx, Rect* rect, byte intersectWithCurrent);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIPopClipRect")]
        public static partial void PopClipRect(nint ctx);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawLine")]
        public static partial void DrawLine(nint ctx, Vector2* from, Vector2* to, Color32 color, float thickness);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawRect")]
        public static partial void DrawRect(nint ctx, Rect* rect, Color32 color, float rounding, float thickness);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawRectFilled")]
        public static partial void DrawRectFilled(nint ctx, Rect* rect, Color32 color, float rounding);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawColorBox")]
        public static partial void DrawColorBox(nint ctx, Rect* rect, Color32 color);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawCircle")]
        public static partial void DrawCircle(nint ctx, Vector2* center, float radius, Color32 color, float thickness);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawCircleFilled")]
        public static partial void DrawCircleFilled(nint ctx, Vector2* center, float radius, Color32 color);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawTriangleFilled")]
        public static partial void DrawTriangleFilled(nint ctx, Vector2* a, Vector2* b, Vector2* c, Color32 color);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawPolyline")]
        public static partial void DrawPolyline(nint ctx, Vector2* points, int count, Color32 color, byte closed, float thickness);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawText")]
        public static partial void DrawText(nint ctx, Vector2* position, Color32 color, byte* text);

        [LibraryImport(DLL, EntryPoint = "XG_ImUICanvasInput")]
        public static partial void CanvasInput(nint ctx, CanvasInput* state);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawTextRotated")]
        public static partial void DrawTextRotated(nint ctx, Vector2* position, Color32 color, byte* text, int quarterTurns);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawIcon")]
        public static partial void DrawIcon(nint ctx, Icon icon, Vector2* center, float size, Color32 color);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawImage")]
        public static partial void DrawImage(nint ctx, nint texture, Rect* rect, Vector2* uv0, Vector2* uv1, Color32 tint);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawImageRounded")]
        public static partial void DrawImageRounded(nint ctx, nint texture, Rect* rect, Vector2* uv0, Vector2* uv1, Color32 tint, float rounding);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDrawExternalTexture")]
        public static partial void DrawExternalTexture(nint ctx, ulong textureId, Rect* rect, Vector2* uv0, Vector2* uv1, Color32 tint);

        [LibraryImport(DLL, EntryPoint = "XG_ImUISceneView")]
        public static partial Result SceneView(nint ctx, byte* id, Vector2* size, SceneViewState* state);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIStyleToColor")]
        public static partial void StyleToColor(StyleColor token, Color32* outColor);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIMeasureText")]
        public static partial Vector2 MeasureText(byte* text);

        [LibraryImport(DLL, EntryPoint = "XG_ImUICreateTexture")]
        public static partial nint CreateTexture(byte* rgba, int width, int height);

        [LibraryImport(DLL, EntryPoint = "XG_ImUIDestroyTexture")]
        public static partial void DestroyTexture(nint texture);
    }
}
