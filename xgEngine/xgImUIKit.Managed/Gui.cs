// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using xg.math;

namespace xg.imui
{
    // Mirrors xg::imui::InputState (ApiVersion 42): who owns the keyboard this frame.
    [StructLayout(LayoutKind.Sequential)]
    public struct InputState
    {
        internal nint FocusedPanelHandle;
        internal byte WantTextInputByte;
        internal byte PopupOpenByte;
        private ushort _reserved0;
        private uint _reserved1;

        public readonly bool WantTextInput => WantTextInputByte != 0;
        public readonly bool PopupOpen => PopupOpenByte != 0;
        public readonly Panel? FocusedPanel => ImUI.FindPanel(FocusedPanelHandle);
    }

    // Immediate-mode GUI. Valid only inside Panel.OnGUI (the active panel context).
    // Mirrors the native xg::imui::Gui; the Unity-style layout layer will be added on top of this class.
    public static unsafe class Gui
    {
        [ThreadStatic] private static nint _context;

        internal static nint Context
        {
            get
            {
                if (_context == 0)
                    throw new InvalidOperationException("xg.imui.Gui can only be used inside Panel.OnGUI.");
                return _context;
            }
        }

        // Whether the calling code runs inside Panel.OnGUI, where Gui can be used.
        public static bool InContext => _context != 0;

        internal static nint Enter(nint context)
        {
            nint previous = _context;
            _context = context;
            return previous;
        }

        internal static void Leave(nint previous) => _context = previous;

        public static bool IsAvailable => _context != 0;

        // ------------------------------------------------------------
        // Widgets
        // ------------------------------------------------------------
        public static Result Label(string text)
        {
            fixed (byte* p = Utf8.Encode(text.AsSpan()))
                return Native.Label(Context, p);
        }

        public static Result Label(ReadOnlySpan<byte> utf8)
        {
            fixed (byte* p = Utf8.Encode(utf8))
                return Native.Label(Context, p);
        }

        public static bool Button(string label) => (ButtonResult(label) & Result.Clicked) != 0;

        public static bool Button(ReadOnlySpan<byte> utf8Label)
        {
            fixed (byte* p = Utf8.Encode(utf8Label))
                return (Native.Button(Context, p) & Result.Clicked) != 0;
        }

        public static Result ButtonResult(string label)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
                return Native.Button(Context, p);
        }

        public static bool Field(string label, ref float value, float speed = 0.1f)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (float* v = &value)
                return (Native.FieldFloat(Context, p, v, speed) & Result.Changed) != 0;
        }

        // ------------------------------------------------------------
        // Property rows: a label column plus the value filling the rest (inspector building blocks)
        // ------------------------------------------------------------
        public static bool Field(string label, ref int value, float speed = 0.2f)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (int* v = &value)
                return (Native.FieldInt(Context, p, v, speed) & Result.Changed) != 0;
        }

        public static bool Field(string label, ref Vector2 value, float speed = 0.1f)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (Vector2* v = &value)
                return (Native.FieldVector(Context, p, (float*)v, 2, speed) & Result.Changed) != 0;
        }

        public static bool Field(string label, ref Vector3 value, float speed = 0.1f)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (Vector3* v = &value)
                return (Native.FieldVector(Context, p, (float*)v, 3, speed) & Result.Changed) != 0;
        }

        // 2 to 4 floats in one row (values.Length).
        public static bool Field(string label, Span<float> values, float speed = 0.1f)
        {
            if (values.Length < 2 || values.Length > 4)
                throw new ArgumentException("Field takes 2 to 4 values", nameof(values));
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (float* v = values)
                return (Native.FieldVector(Context, p, v, values.Length, speed) & Result.Changed) != 0;
        }

        // 1 to 4 numbers in one row with notch tags, a range line per element and an optional colour swatch (style).
        // speed <= 0 picks one from the range or type.
        public static bool Field(string label, Span<float> values, NumberFieldStyle style, float speed = 0.0f)
        {
            if (values.Length < 1 || values.Length > 4)
                throw new ArgumentException("Field takes 1 to 4 values", nameof(values));
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (byte* tags = style.NotchTags is null ? null : Utf8.Encode(style.NotchTags.AsSpan(), 1))
            fixed (float* v = values)
            {
                Native.NumberFieldStyleAbi abi = new()
                {
                    Size = (uint)sizeof(Native.NumberFieldStyleAbi),
                    Flags = style.Flags,
                    Min = style.Min,
                    Max = style.Max,
                    NotchTags = tags,
                    ReadOnlyMask = style.ReadOnlyMask,
                };
                return (Native.FieldNumbers(Context, p, v, values.Length, speed, &abi) & Result.Changed) != 0;
            }
        }

        public static bool Field(string label, TextBuffer text)
        {
            Result result;
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (byte* buffer = text.Buffer)
                result = Native.FieldText(Context, p, buffer, text.Buffer.Length);
            bool changed = (result & Result.Changed) != 0;
            if (changed)
                text.MarkEdited();
            return changed;
        }

        public static bool Slider(string label, ref float value, float min, float max)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (float* v = &value)
                return (Native.SliderFloat(Context, p, v, min, max) & Result.Changed) != 0;
        }

        public static bool Slider(string label, ref int value, int min, int max)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
            fixed (int* v = &value)
                return (Native.SliderInt(Context, p, v, min, max) & Result.Changed) != 0;
        }

        public static bool Checkbox(string label, ref bool value)
        {
            byte on = value ? (byte)1 : (byte)0;
            Result result;
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
                result = Native.Checkbox(Context, p, &on);
            value = on != 0;
            return (result & Result.Changed) != 0;
        }

        public static bool Combo(string label, ref int index, IReadOnlyList<string> items) => Combo(label, ref index, items, null);

        // cards explains the options: the Info Card of the highlighted one shows beside the open list (null = none).
        public static bool Combo(string label, ref int index, IReadOnlyList<string> items, Func<int, xg.imui.InfoCard?>? cards)
        {
            byte[][] encoded = new byte[items.Count][];
            GCHandle[] pins = new GCHandle[items.Count];
            GCHandle user = default;
            nint* pointers = stackalloc nint[Math.Max(items.Count, 1)];
            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    encoded[i] = System.Text.Encoding.UTF8.GetBytes(items[i] + "\0");
                    pins[i] = GCHandle.Alloc(encoded[i], GCHandleType.Pinned);
                    pointers[i] = pins[i].AddrOfPinnedObject();
                }
                fixed (byte* p = Utf8.Encode(label.AsSpan()))
                fixed (int* v = &index)
                {
                    if (cards is null)
                        return (Native.Combo(Context, p, v, (byte**)pointers, items.Count) & Result.Changed) != 0;
                    user = GCHandle.Alloc(cards);
                    return (Native.ComboDetail(Context, p, v, (byte**)pointers, items.Count, &xg.imui.InfoCard.ComboTrampoline, GCHandle.ToIntPtr(user)) & Result.Changed) != 0;
                }
            }
            finally
            {
                if (user.IsAllocated)
                    user.Free();
                for (int i = 0; i < pins.Length; i++)
                    if (pins[i].IsAllocated)
                        pins[i].Free();
            }
        }

        // Full-width collapsible header. Returns whether it is open (after this frame's click).
        public static bool Foldout(string label, ref bool open)
        {
            byte value = open ? (byte)1 : (byte)0;
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
                Native.Foldout(Context, p, &value);
            open = value != 0;
            return open;
        }

        // A picker field row: an inset well with the thumbnail (or icon), text, an optional chip and a dropdown cell. open
        // draws it focused while its popup is open. Check Clicked to open the popup (Gui.ItemRect is the field).
        public static Result PickerField(string label, string text, Icon icon, Color32 iconColor, Texture? thumbnail = null, string? chip = null, bool open = false, float thumbnailSize = 14.0f)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan(), 0))
            fixed (byte* t = Utf8.Encode(text.AsSpan(), 1))
            fixed (byte* c = chip is null ? null : Utf8.Encode(chip.AsSpan(), 2))
                return Native.FieldPickerEx(Context, p, t, icon, iconColor, thumbnail?.Handle ?? 0, c, open ? (byte)1 : (byte)0, thumbnailSize);
        }

        // Whether any of a rect (draw space) is inside the current clip rect; skip expensive row content otherwise.
        public static bool IsVisible(Rect rect) => Native.IsRectVisible(Context, &rect) != 0;

        public static Result PropertyLabel(string label, string value)
        {
            fixed (byte* p = Utf8.Encode(label.AsSpan(), 0))
            fixed (byte* v = Utf8.Encode(value.AsSpan(), 1))
                return Native.PropertyLabel(Context, p, v);
        }

        // ------------------------------------------------------------
        // Identity scopes: using (Gui.Id(item)) { ... }
        // ------------------------------------------------------------
        public static IdScope Id(string id)
        {
            nint ctx = Context;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                Native.PushID(ctx, p);
            return new IdScope(ctx);
        }

        public static IdScope Id(int id)
        {
            nint ctx = Context;
            Native.PushIDInt(ctx, id);
            return new IdScope(ctx);
        }

        public static IdScope Id(object owner)
        {
            nint ctx = Context;
            Native.PushIDInt(ctx, RuntimeHelpers.GetHashCode(owner));
            return new IdScope(ctx);
        }

        // ------------------------------------------------------------
        // Immediate drawing: using (var canvas = Gui.Canvas("view", new Vector2(0, 160))) { canvas.Draw.Line(...); }
        // ------------------------------------------------------------
        public static CanvasScope Canvas(string id, Vector2 size = default)
        {
            nint ctx = Context;
            Rect rect;
            Result result;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                result = Native.BeginCanvas(ctx, p, &size, &rect);
            return new CanvasScope(ctx, rect, result);
        }

        // Vertical tabs at a side edge of the panel. While the panel is folded by Auto Hide they are drawn in its strip:
        //   using StripTabsScope strip = Gui.StripTabs(labelled, icons, compact);
        //   if (strip.Place == StripTabsPlace.Hidden) return;            // folded and not showing them
        //   if (strip.Place == StripTabsPlace.Strip) { ... }             // draw them, (0,0) is the top left corner
        // The heights are what the tabs need with names, as icons and as icons closer together.
        public static StripTabsScope StripTabs(float labelled, float icons, float compact)
        {
            nint ctx = Context;
            StripTabsDesc desc = new() { Size = (uint)sizeof(StripTabsDesc), Labelled = labelled, Icons = icons, Compact = compact };
            StripTabsInfo info = new() { Size = (uint)sizeof(StripTabsInfo) };
            StripTabsPlace place = Native.BeginStripTabs(ctx, &desc, &info);
            return new StripTabsScope(ctx, place, info);
        }

        // Shows an externally rendered texture (state.TextureId) and reports pixel size and input into state.
        public static Result SceneView(string id, ref SceneViewState state, string? placeholder = null, Vector2 size = default)
        {
            nint ctx = Context;
            state.Size = (uint)sizeof(SceneViewState);
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* text = Utf8.Encode(placeholder, 1))
            fixed (SceneViewState* s = &state)
            {
                s->PlaceholderUtf8 = text;
                Result result = Native.SceneView(ctx, p, &size, s);
                s->PlaceholderUtf8 = null;
                return result;
            }
        }

        public static Painter Draw => new(Context);

        // ------------------------------------------------------------
        // Toggles, search and text
        // ------------------------------------------------------------
        public static bool Toggle(string label, ref bool on)
        {
            byte value = on ? (byte)1 : (byte)0;
            Result result;
            fixed (byte* p = Utf8.Encode(label.AsSpan()))
                result = Native.ToggleButton(Context, p, &value);
            on = value != 0;
            return (result & Result.Changed) != 0;
        }

        // A square button as tall as Button with the icon centered, for toolbars mixing icon and text buttons.
        public static bool IconFrameButton(string id, Icon icon, Color32 color)
        {
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                return (Native.IconFrameButton(Context, p, icon, color) & Result.Clicked) != 0;
        }

        public static bool IconToggle(string id, Icon icon, ref bool on, Color32 color, string? text = null)
        {
            byte value = on ? (byte)1 : (byte)0;
            Result result;
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* t = Utf8.Encode(text, 1))
                result = Native.IconToggle(Context, p, icon, &value, color, t);
            on = value != 0;
            return (result & Result.Changed) != 0;
        }

        public static bool SearchField(string id, TextBuffer text, float width = 200.0f)
        {
            Result result;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
            fixed (byte* buffer = text.Buffer)
                result = Native.SearchField(Context, p, buffer, text.Buffer.Length, width);
            bool changed = (result & Result.Changed) != 0;
            if (changed)
                text.MarkEdited();
            return changed;
        }

        // Single-line text box; hint shows while empty. width <= 0 fills the line.
        public static bool TextField(string id, TextBuffer text, string? hint = null, float width = 0.0f)
        {
            Result result;
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* h = Utf8.Encode(hint, 1))
            fixed (byte* buffer = text.Buffer)
                result = Native.TextField(Context, p, h, buffer, text.Buffer.Length, width);
            bool changed = (result & Result.Changed) != 0;
            if (changed)
                text.MarkEdited();
            return changed;
        }

        // Text box with flags (SetText after a programmatic edit, CaptureNavKeys for autocomplete). Returns the full
        // result: Changed when the text changed, Active while it has keyboard focus.
        public static Result TextField(string id, TextBuffer text, string? hint, float width, TextFieldFlags flags)
        {
            Result result;
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* h = Utf8.Encode(hint, 1))
            fixed (byte* buffer = text.Buffer)
                result = Native.TextFieldEx(Context, p, h, buffer, text.Buffer.Length, width, flags);
            if ((result & Result.Changed) != 0)
                text.MarkEdited();
            return result;
        }

        // Whether key went down this frame (repeat: also while held).
        public static bool KeyPressed(Key key, bool repeat = true) => Native.IsKeyPressed(Context, key, repeat ? (byte)1 : (byte)0) != 0;

        // Whether key is held down now.
        public static bool KeyDown(Key key) => Native.IsKeyDown(Context, key) != 0;

        // The modifier keys held down now.
        public static KeyModifiers KeyModifiers => Native.GetKeyModifiers(Context);

        // The focused panel and whether text input or a popup owns the keyboard this frame.
        public static InputState InputState
        {
            get
            {
                InputState state;
                Native.GetInputState(Context, &state);
                return state;
            }
        }

        // Whether the previous item is active (a text field being edited, a button being held).
        public static bool ItemActive => Native.IsItemActive(Context) != 0;

        // Whether any item is active (a field being dragged or edited, a button being held).
        public static bool AnyItemActive => Native.IsAnyItemActive(Context) != 0;

        // Gives keyboard focus to the next item (a text field starts editing).
        public static void FocusNext() => Native.SetKeyboardFocusHere(Context);

        // Puts text on the system clipboard. Both clipboard functions also work outside OnGUI, on the main thread.
        public static void SetClipboard(string text)
        {
            fixed (byte* p = Utf8.Encode(text.AsSpan()))
                Native.SetClipboardText(_context, p);
        }

        // Changes whenever the system clipboard does, also from other programs, so its text is read only then.
        public static uint ClipboardVersion => Native.GetClipboardVersion();

        // The system clipboard's text, empty when it holds none (ApiVersion 54).
        public static string GetClipboard() => System.Runtime.InteropServices.Marshal.PtrToStringUTF8(Native.GetClipboardText(_context)) ?? string.Empty;

        // Rect of the previous item in the current draw space (to place an overlay or popup under a field).
        public static Rect ItemRect
        {
            get
            {
                Rect rect;
                Native.GetItemRect(Context, &rect);
                return rect;
            }
        }

        // Where the next item goes, in the current draw space (ApiVersion 48).
        public static Vector2 CursorPosition
        {
            get
            {
                Vector2 position;
                Native.GetCursorPosition(Context, &position);
                return position;
            }
        }

        // Moves the next item to x in the current draw space, on the same line (ApiVersion 49).
        public static void SetCursorX(float x) => Native.SetCursorX(Context, x);

        // The OS mouse cursor shape for this frame (ApiVersion 50).
        public static void SetMouseCursor(MouseCursor cursor) => Native.SetMouseCursor(Context, cursor);

        // Mouse cursor in the current draw space (to open a context menu at the cursor).
        public static Vector2 MousePosition
        {
            get
            {
                Vector2 position;
                Native.GetMousePosition(Context, &position);
                return position;
            }
        }

        // Where the current draw space starts in its OS window, in pixels (to compare with the window's mouse events).
        public static Vector2 WindowOrigin
        {
            get
            {
                Vector2 origin;
                Native.GetWindowOrigin(Context, &origin);
                return origin;
            }
        }

        // Square flat icon button laid out inline. size <= 0 uses the frame height.
        public static bool IconButton(string id, Icon icon, float size, Color32 color)
        {
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                return (Native.IconButton(Context, p, icon, null, size, color) & Result.Clicked) != 0;
        }

        // Icon button placed at position in the current draw space (row or canvas space, like Painter), over the row.
        public static bool IconButton(string id, Icon icon, Vector2 position, float size, Color32 color)
        {
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                return (Native.IconButton(Context, p, icon, &position, size, color) & Result.Clicked) != 0;
        }

        // Invisible interactive rectangle in the current draw space: Hovered, Clicked, DoubleClicked, RightClicked (on
        // release of the right button, so a context menu opened then stays open).
        public static Result HitArea(string id, Rect rect)
        {
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                return Native.HitArea(Context, p, &rect);
        }

        // For tabs drawn in the current draw space: how long a dragged item is over one (ImUI.SetItemDrag).
        public static DragHover DragOverTab(string id, Rect rect)
        {
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                return Native.DragOverTab(Context, p, &rect);
        }

        // Whether the mouse is over the visible part of a rect and no other panel covers it, also while an item is held. Drop
        // targets ask it.
        public static bool IsMouseOver(Rect rect) => Native.IsMouseOver(Context, &rect) != 0;

        // The same for all of the current draw area.
        public static bool IsMouseOverArea => IsMouseOver(new Rect(new Vector2(-100000.0f, -100000.0f), new Vector2(100000.0f, 100000.0f)));

        // A hit area that moves the window it is in while dragged, like a title bar (PanelFlags.Palette windows).
        public static Result WindowDragArea(string id, Rect rect)
        {
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                return Native.WindowDragArea(Context, p, &rect);
        }

        // Tooltip shown while the previous item is hovered.
        public static void Tooltip(string text)
        {
            fixed (byte* p = Utf8.Encode(text.AsSpan()))
                Native.ItemTooltip(Context, p);
        }

        // An Info Card for the previous item, in place of a tooltip: it stays while the mouse is on it.
        public static void InfoCard(xg.imui.InfoCard card)
        {
            Vector2 size = card.Measure();
            Vector2 position;
            byte shown;
            fixed (byte* p = Utf8.Encode(card.Title.AsSpan()))
                shown = Native.ItemDetail(Context, p, &size, &position);
            if (shown != 0)
                card.Draw(position, size);
        }

        // Where a box of size goes beside anchor: right of it, left without room, inside the screen.
        public static Vector2 PlaceBeside(Rect anchor, Vector2 size)
        {
            Vector2 position;
            Native.PlaceBeside(Context, &anchor, &size, &position);
            return position;
        }

        // Modals: Gui.OpenPopup(id) once, then every frame: using (var m = Gui.Modal(id, title)) { if (m.IsOpen) { ... } }.
        public static void OpenPopup(string id)
        {
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                Native.OpenPopup(Context, p);
        }

        // Centered on the main window, dims it; size.y <= 0 fits the content. Escape closes it.
        public static ModalScope Modal(string id, string title, Vector2 size = default)
        {
            nint ctx = Context;
            byte open;
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* t = Utf8.Encode(title.AsSpan(), 1))
                open = Native.BeginModal(ctx, p, t, &size);
            return new ModalScope(ctx, open != 0);
        }

        // A modal without the title bar, padding and item spacing, for a card that draws its whole face.
        public static ModalScope CardModal(string id, Vector2 size)
        {
            nint ctx = Context;
            byte open;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                open = Native.BeginCardModal(ctx, p, &size);
            return new ModalScope(ctx, open != 0);
        }

        public static void CloseModal() => Native.CloseModal(Context);

        // Flyout: Gui.OpenPopup(id) once, then every frame using (var p = Gui.Popup(id, position, size)) { if (p.IsOpen) { ... } }.
        // position is in the current draw space; size.y <= 0 fits the content. A click outside or Escape closes it.
        // padding insets the content on every side (property rows then end before the right edge).
        public static PopupScope Popup(string id, Vector2 position, Vector2 size = default, float padding = 0.0f)
        {
            nint ctx = Context;
            byte open;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                open = Native.BeginPopupPadded(ctx, p, &position, &size, padding);
            return new PopupScope(ctx, open != 0);
        }

        // The tallest the last begun popup can be on its screen; taller content scrolls.
        public static float PopupMaxHeight => Native.GetPopupMaxHeight(Context);

        // Scrolls the scroll areas around rect (draw space) as little as needed to show it.
        public static void ScrollTo(Rect rect) => Native.ScrollToRect(Context, &rect);

        // Escape doesn't close the next popup this frame: call it before Popup while a search field in it holds text.
        public static void KeepPopupOnEscape(bool keep) => Native.KeepPopupOnEscape(Context, keep);

        // Closes the current popup or modal.
        public static void ClosePopup() => Native.CloseModal(Context);

        // Floating box above everything that never takes focus when it appears, so a text field keeps editing
        // (autocomplete lists). It shows on every frame it is submitted: using (var o = Gui.Overlay(id, pos, size)) { if (o.IsOpen) { ... } }.
        public static OverlayScope Overlay(string id, Vector2 position, Vector2 size = default)
        {
            nint ctx = Context;
            byte open;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                open = Native.BeginOverlay(ctx, p, &position, &size);
            return new OverlayScope(ctx, open != 0);
        }

        // Multi-line, word-wrapped text box; hint shows while empty. size.x <= 0 fills. size.y > 0 is the height, 0 fills
        // and a negative height grows with the text up to -size.y pixels. Escape ends the editing and keeps the text. With
        // SubmitOnEnter, Enter reports Submitted and the box loses focus (FocusNext before drawing it gives it back).
        public static Result TextBox(string id, TextBuffer text, string? hint = null, Vector2 size = default, TextFieldFlags flags = TextFieldFlags.None)
        {
            Result result;
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* h = Utf8.Encode(hint, 1))
            fixed (byte* buffer = text.Buffer)
                result = Native.TextBox(Context, p, h, buffer, text.Buffer.Length, &size, flags);
            if ((result & Result.Changed) != 0)
                text.MarkEdited();
            return result;
        }

        // Read-only, selectable text; size <= 0 fills the available space.
        public static Result TextArea(string id, string text, Vector2 size = default)
        {
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* t = Utf8.Encode(text.AsSpan(), 1))
                return Native.TextArea(Context, p, t, &size);
        }

        // ------------------------------------------------------------
        // Layout
        // ------------------------------------------------------------
        // using (Gui.Font(FontStyle.Mono)) { ... }: widgets and Painter text use the font until disposed.
        public static FontScope Font(FontStyle style)
        {
            nint ctx = Context;
            Native.PushFont(ctx, style);
            return new FontScope(ctx);
        }

        // The same at size pixels (unscaled; <= 0 = the font's own size).
        public static FontScope Font(FontStyle style, float size)
        {
            nint ctx = Context;
            Native.PushFontSized(ctx, style, size);
            return new FontScope(ctx);
        }

        // Items inside don't react to input and draw dimmed (still readable) while disabled is true; property rows still
        // report RightClicked.
        public static DisabledScope Disabled(bool disabled)
        {
            nint ctx = Context;
            Native.BeginDisabled(ctx, disabled ? (byte)1 : (byte)0);
            if (disabled)
                _disabledDepth++;
            return new DisabledScope(ctx, disabled);
        }

        // Whether the items drawn now are inside a disabled Gui.Disabled scope (drop targets refuse then).
        public static bool IsDisabled => _disabledDepth > 0;

        private static int _disabledDepth;

        internal static void EndDisabledScope(bool disabled)
        {
            if (disabled && _disabledDepth > 0)
                _disabledDepth--;
        }

        // True once after a property row was right-clicked (disabled rows too), then cleared.
        public static bool TakeRowRightClick() => Native.TakeRowRightClick(Context) != 0;

        // True once after the header of the last begun card was right-clicked, then cleared.
        public static bool TakeCardRightClick() => Native.TakeCardRightClick(Context) != 0;

        // An icon button at the right end of the next card's header; TakeCardAction() after Gui.Card reports its click.
        public static void CardAction(Icon icon, string? tooltip, bool enabled = true) => Native.SetCardAction(Context, icon, tooltip, enabled);

        // True once after the action button of the last begun card was clicked.
        public static bool TakeCardAction() => Native.TakeCardAction(Context) != 0;

        // Makes the next card's header a drag handle; TakeCardDrag() after Gui.Card is true once when a drag starts.
        public static void CardDrag(bool enabled) => Native.SetCardDrag(Context, enabled);

        public static bool TakeCardDrag() => Native.TakeCardDrag(Context) != 0;

        // A menu button at the right end of the next card's header; TakeCardMenu() after Gui.Card reports its click.
        public static void CardMenu(string? tooltip) => Native.SetCardMenu(Context, tooltip);

        public static bool TakeCardMenu() => Native.TakeCardMenu(Context) != 0;

        // A coloured chip in the next card's header, before its buttons; call once per chip (ApiVersion 49).
        public static void CardBadge(string text, Color32 color, string? tooltip = null) => Native.AddCardBadge(Context, text, color, tooltip);

        // True while the button (0 left, 1 right, 2 middle) is held.
        public static bool MouseDown(int button = 0) => Native.IsMouseDown(Context, button) != 0;

        // The next property field shows several objects that differ: bit i = element i is mixed (a dash). ApiVersion 45.
        public static void MixedValue(uint mask) => Native.SetMixedValue(Context, mask);

        // Toolbars are rows: items go left to right without SameLine.
        public static ToolbarScope Toolbar()
        {
            nint ctx = Context;
            Native.BeginToolbar(ctx);
            return new ToolbarScope(ctx);
        }

        // Layout groups. The panel body (and each modal) is already a column.
        //   using (Gui.Horizontal()) { Gui.Label("Name"); Gui.TextField("##name", name); }   // field fills the rest
        //   using (Gui.Horizontal()) { Gui.FlexibleSpace(); Gui.Button("OK"); Gui.Button("Cancel"); }  // right-aligned
        // Size 0 on TextField, SearchField, TextArea, Canvas and List fills: in a row (width) or column (height) the item
        // shares the space left after the fixed items with FlexibleSpace. Shares use the previous frame's measurements.
        public static LayoutScope Horizontal(float spacing = -1.0f)
        {
            nint ctx = Context;
            Native.BeginHorizontal(ctx, spacing);
            return new LayoutScope(ctx, true);
        }

        public static LayoutScope Vertical()
        {
            nint ctx = Context;
            Native.BeginVertical(ctx);
            return new LayoutScope(ctx, false);
        }

        // Takes the leftover space of the current row or column; several share it equally.
        public static void FlexibleSpace() => Native.FlexibleSpace(Context);

        // Extra gap before the next item in a row, or a vertical gap in a column.
        public static void Space(float pixels) => Native.Space(Context, pixels);

        public static void SameLine(float spacing = -1.0f) => Native.SameLine(Context, spacing);

        public static void AlignRight(float width) => Native.AlignRight(Context, width);

        public static Vector2 AvailableSize => Native.AvailableSize(Context);

        // Where the panel being drawn is (window, dock node and dock tree rects in screen coordinates).
        public static PanelPlacement PanelPlacement
        {
            get
            {
                PanelPlacement placement = default;
                placement.Size = (uint)sizeof(PanelPlacement);
                Native.GetPanelPlacement(Context, &placement);
                return placement;
            }
        }

        // Group card (the Ribbon's group look) around layout content:
        //   using (var card = Gui.Card("##health", "Health", Icon.Physics, null, color, ref open)) { if (card.IsOpen) { ... } }
        // The header click toggles open. texture (when valid) is shown instead of icon.
        public static CardScope Card(string id, string title, Icon icon, Texture? texture, Color32 iconColor, ref bool open)
        {
            nint ctx = Context;
            byte value = open ? (byte)1 : (byte)0;
            byte body;
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* t = Utf8.Encode(title.AsSpan(), 1))
                body = Native.BeginCard(ctx, p, t, icon, texture != null && texture.IsValid ? texture.Handle : 0, iconColor, &value);
            open = value != 0;
            return new CardScope(ctx, body != 0);
        }

        // A card that can't be folded (no arrow); its body is always shown.
        public static CardScope Card(string id, string title, Icon icon, Texture? texture, Color32 iconColor)
        {
            nint ctx = Context;
            byte body;
            fixed (byte* p = Utf8.Encode(id.AsSpan(), 0))
            fixed (byte* t = Utf8.Encode(title.AsSpan(), 1))
                body = Native.BeginCard(ctx, p, t, icon, texture != null && texture.IsValid ? texture.Handle : 0, iconColor, null);
            return new CardScope(ctx, body != 0);
        }

        // using (Gui.ScrollArea("##tools")) { ... }: a region whose scrollbars appear only when the content overflows.
        // The content is a column, or a row when horizontal. Size 0 fills like Canvas.
        public static ScrollAreaScope ScrollArea(string id, Vector2 size = default, bool horizontal = false) =>
            ScrollArea(id, size, horizontal ? ScrollAreaFlags.Horizontal : ScrollAreaFlags.None);

        public static ScrollAreaScope ScrollArea(string id, Vector2 size, ScrollAreaFlags flags)
        {
            nint ctx = Context;
            byte open;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                open = Native.BeginScrollArea(ctx, p, &size, flags);
            return new ScrollAreaScope(ctx, open != 0);
        }

        // Inside a scroll area: its scroll offset, the largest offset (0 on an axis that doesn't overflow), and a new
        // offset, applied on the next frame.
        public static Vector2 Scroll
        {
            get
            {
                Vector2 scroll;
                Native.GetScroll(Context, &scroll, null);
                return scroll;
            }
            set => Native.SetScroll(Context, &value);
        }

        public static Vector2 ScrollMax
        {
            get
            {
                Vector2 max;
                Native.GetScroll(Context, null, &max);
                return max;
            }
        }

        // using (Gui.Region("##options", rect, out Vector2 content)) { ... }: immediate GUI placed at rect in the current draw
        // space (for example inside a canvas). Its content is a column; content is the size it measured on the previous
        // frame, so a host can size the rect to fit one frame later. The layout cursor is left where it was.
        public static RegionScope Region(string id, Rect rect, out Vector2 contentSize)
        {
            nint ctx = Context;
            Vector2 measured = default;
            byte open;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
                open = Native.BeginRegion(ctx, p, &rect, &measured);
            contentSize = measured;
            return new RegionScope(ctx, open != 0);
        }

        // Horizontal bar; dragging it changes size (the height of the area below it).
        public static bool Splitter(string id, ref float size, float minSize, float maxSize)
        {
            Result result;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
            fixed (float* s = &size)
                result = Native.Splitter(Context, p, s, minSize, maxSize);
            return (result & Result.Changed) != 0;
        }

        // Vertical bar between side-by-side areas (in a row); dragging it changes size (the width of the area on its left).
        public static bool SplitterVertical(string id, ref float size, float minSize, float maxSize)
        {
            Result result;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
            fixed (float* s = &size)
                result = Native.SplitterVertical(Context, p, s, minSize, maxSize);
            return (result & Result.Changed) != 0;
        }

        // ------------------------------------------------------------
        // Virtualized lists: using (Gui.List("log", ref state)) for (int i = state.First; i < state.Last; ++i) { using var row = Gui.ListRow(i, sel); }
        // ------------------------------------------------------------
        public static ListScope List(string id, ref ListState state, Vector2 size = default)
        {
            nint ctx = Context;
            state.Size = (uint)sizeof(ListState);
            byte open;
            fixed (byte* p = Utf8.Encode(id.AsSpan()))
            fixed (ListState* s = &state)
                open = Native.BeginList(ctx, p, &size, s);
            return new ListScope(ctx, open != 0);
        }

        // Tree row inside Gui.List: indented by depth, expand arrow when HasChildren. Toggled means the arrow was clicked.
        public static TreeRowScope TreeRow(int index, int depth, TreeRowFlags flags)
        {
            nint ctx = Context;
            Result result = Native.BeginTreeRow(ctx, index, depth, flags);
            return new TreeRowScope(ctx, result);
        }

        public static ListRowScope ListRow(int index, bool selected)
        {
            nint ctx = Context;
            Result result = Native.BeginListRow(ctx, index, selected ? (byte)1 : (byte)0);
            return new ListRowScope(ctx, result);
        }

        public static Vector2 MeasureText(string text)
        {
            fixed (byte* p = Utf8.Encode(text.AsSpan()))
                return Native.MeasureText(p);
        }
    }

    public readonly ref struct IdScope
    {
        private readonly nint _ctx;

        internal IdScope(nint ctx) => _ctx = ctx;

        public void Dispose()
        {
            if (_ctx != 0)
                Native.PopID(_ctx);
        }
    }

    public readonly ref struct FontScope
    {
        private readonly nint _ctx;

        internal FontScope(nint ctx) => _ctx = ctx;

        public void Dispose()
        {
            if (_ctx != 0)
                Native.PopFont(_ctx);
        }
    }

    public readonly ref struct DisabledScope
    {
        private readonly nint _ctx;
        private readonly bool _disabled;

        internal DisabledScope(nint ctx, bool disabled) => (_ctx, _disabled) = (ctx, disabled);

        public void Dispose()
        {
            if (_ctx != 0)
                Native.EndDisabled(_ctx);
            Gui.EndDisabledScope(_disabled);
        }
    }

    public readonly ref struct LayoutScope
    {
        private readonly nint _ctx;
        private readonly bool _horizontal;

        internal LayoutScope(nint ctx, bool horizontal)
        {
            _ctx = ctx;
            _horizontal = horizontal;
        }

        public void Dispose()
        {
            if (_ctx == 0)
                return;
            if (_horizontal)
                Native.EndHorizontal(_ctx);
            else
                Native.EndVertical(_ctx);
        }
    }

    public readonly ref struct StripTabsScope
    {
        private readonly nint _ctx;

        internal StripTabsScope(nint ctx, StripTabsPlace place, in StripTabsInfo info)
        {
            _ctx = ctx;
            Place = place;
            Bounds = info.Bounds;
            Level = (StripTabsLevel)info.Level;
            OnRight = info.Right != 0;
        }

        public StripTabsPlace Place { get; }
        // In the panel's draw space, like CanvasScope.Bounds.
        public Rect Bounds { get; }
        public StripTabsLevel Level { get; }
        // The strip is at the right edge of the window.
        public bool OnRight { get; }
        public Painter Draw => new(_ctx);

        // Call for every click on a tab: it opens the panel. A click on the tab that was selected already folds it again.
        public void Clicked(bool alreadySelected)
        {
            if (Place == StripTabsPlace.Strip)
                Native.StripTabClicked(_ctx, alreadySelected ? (byte)1 : (byte)0);
        }

        public void Dispose()
        {
            if (Place == StripTabsPlace.Strip)
                Native.EndStripTabs(_ctx);
        }
    }

    public readonly ref struct ModalScope
    {
        private readonly nint _ctx;

        internal ModalScope(nint ctx, bool open)
        {
            _ctx = ctx;
            IsOpen = open;
        }

        public bool IsOpen { get; }

        public void Dispose()
        {
            if (_ctx != 0 && IsOpen)
                Native.EndModal(_ctx);
        }
    }

    public readonly ref struct CardScope
    {
        private readonly nint _ctx;

        internal CardScope(nint ctx, bool open)
        {
            _ctx = ctx;
            IsOpen = open;
        }

        public bool IsOpen { get; }

        public void Dispose()
        {
            if (_ctx != 0)
                Native.EndCard(_ctx);
        }
    }

    public readonly ref struct PopupScope
    {
        private readonly nint _ctx;

        internal PopupScope(nint ctx, bool open)
        {
            _ctx = ctx;
            IsOpen = open;
        }

        public bool IsOpen { get; }

        public void Dispose()
        {
            if (_ctx != 0 && IsOpen)
                Native.EndPopup(_ctx);
        }
    }

    public readonly ref struct OverlayScope
    {
        private readonly nint _ctx;

        internal OverlayScope(nint ctx, bool open)
        {
            _ctx = ctx;
            IsOpen = open;
        }

        public bool IsOpen { get; }

        public void Dispose()
        {
            if (_ctx != 0 && IsOpen)
                Native.EndOverlay(_ctx);
        }
    }

    public readonly ref struct ScrollAreaScope
    {
        private readonly nint _ctx;

        internal ScrollAreaScope(nint ctx, bool open)
        {
            _ctx = ctx;
            IsOpen = open;
        }

        public bool IsOpen { get; }

        public void Dispose()
        {
            if (_ctx != 0 && IsOpen)
                Native.EndScrollArea(_ctx);
        }
    }

    public readonly ref struct RegionScope
    {
        private readonly nint _ctx;

        internal RegionScope(nint ctx, bool open)
        {
            _ctx = ctx;
            IsOpen = open;
        }

        public bool IsOpen { get; }

        public void Dispose()
        {
            if (_ctx != 0 && IsOpen)
                Native.EndRegion(_ctx);
        }
    }

    public readonly ref struct ToolbarScope
    {
        private readonly nint _ctx;

        internal ToolbarScope(nint ctx) => _ctx = ctx;

        public void Dispose()
        {
            if (_ctx != 0)
                Native.EndToolbar(_ctx);
        }
    }

    public readonly ref struct ListScope
    {
        private readonly nint _ctx;

        internal ListScope(nint ctx, bool open)
        {
            _ctx = ctx;
            IsOpen = open;
        }

        public bool IsOpen { get; }

        public void Dispose()
        {
            if (_ctx != 0 && IsOpen)
                Native.EndList(_ctx);
        }
    }

    // One list row. Draw in row space: (0,0) is the row top-left.
    public readonly ref struct ListRowScope
    {
        private readonly nint _ctx;

        internal ListRowScope(nint ctx, Result interaction)
        {
            _ctx = ctx;
            Interaction = interaction;
        }

        public Result Interaction { get; }
        public bool Clicked => (Interaction & Result.Clicked) != 0;
        public bool DoubleClicked => (Interaction & Result.DoubleClicked) != 0;
        public Painter Draw => new(_ctx);

        public void Dispose()
        {
            if (_ctx != 0)
                Native.EndListRow(_ctx);
        }
    }

    // One tree row. Draw in row space: (0,0) is just after the expand arrow.
    public readonly ref struct TreeRowScope
    {
        private readonly nint _ctx;

        internal TreeRowScope(nint ctx, Result interaction)
        {
            _ctx = ctx;
            Interaction = interaction;
        }

        public Result Interaction { get; }
        public bool Clicked => (Interaction & Result.Clicked) != 0;
        public bool DoubleClicked => (Interaction & Result.DoubleClicked) != 0;
        public bool Toggled => (Interaction & Result.Changed) != 0;
        public Painter Draw => new(_ctx);

        public void Dispose()
        {
            if (_ctx != 0)
                Native.EndTreeRow(_ctx);
        }
    }

    public readonly ref struct CanvasScope
    {
        private readonly nint _ctx;

        internal CanvasScope(nint ctx, Rect bounds, Result interaction)
        {
            _ctx = ctx;
            Bounds = bounds;
            Interaction = interaction;
        }

        // Canvas bounds in panel content space. Draw in canvas space: (0,0) is the canvas top-left.
        public Rect Bounds { get; }
        public Vector2 Size => Bounds.Size;
        public Result Interaction { get; }
        public Painter Draw => new(_ctx);

        // The mouse over this canvas and its wheel, which then scrolls nothing else. Read it first in the canvas.
        public unsafe CanvasInput ReadInput()
        {
            CanvasInput input = new() { Size = (uint)sizeof(CanvasInput) };
            Native.CanvasInput(_ctx, &input);
            return input;
        }

        public void Dispose()
        {
            if (_ctx != 0)
                Native.EndCanvas(_ctx);
        }
    }
}
