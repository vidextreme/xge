// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // The middle: the document drawn by the game's own UI into a render view, with selecting, dragging and resizing over it.
    public sealed unsafe partial class UIDesignerPanel
    {
        private const int LargestView = 4096;
        private static readonly (string Name, int Width, int Height)[] _resolutions =
        {
            ("Full HD", 1920, 1080), ("QHD", 2560, 1440), ("4K", 3840, 2160), ("HD", 1280, 720), ("Steam Deck", 1280, 800), ("Ultrawide", 3440, 1440), ("4:3", 1024, 768), ("Phone", 1080, 2340), ("Phone, Wide", 2340, 1080), ("Tablet", 2048, 1536),
        };
        // The screen chosen here, for the other previews of UI Documents.
        internal static (int Width, int Height) ShownScreen
        {
            get
            {
                (_, int width, int height) = _resolutions[ImUI.RegisteredPanels.OfType<UIDesignerPanel>().FirstOrDefault()?._resolution ?? 0];
                return (width, height);
            }
        }

        private static readonly (string Name, string Tooltip)[] _backdrops =
        {
            ("Dark", "A dark grey"), ("Light", "A light grey, to check how readable it is"), ("Game", "What the main camera of the open scenes sees"),
        };

        private enum DragKind { None, Pan, RightPan, Press, Move, Resize, Order }

        private UIView? _ui;
        private ulong _view;
        private int _viewWidth;
        private int _viewHeight;
        private int _resolution;
        private int _backdrop;
        private bool _safeArea;
        private bool _safeSet;
        private bool _snap = true;
        private bool _preview;
        private bool _fit = true;
        private float _zoom = 0.5f;
        private Vector2 _pan;
        private string _lastEvent = string.Empty;

        // What the view was last built from.
        private int _shownVersion = -1;
        private int _shownTheme = -1;
        private int _shownScripts = -1;
        private UIDocumentData? _shownData;
        private UITheme? _shownWith;
        private (string Id, string State) _shownState;

        private DragKind _drag;
        private Vector2 _dragFrom;
        private bool _dragged;
        private int _handleX;
        private int _handleY;
        private string? _pressed;
        private readonly List<(UIElementData Element, JsonObject Values, Rect Box)> _dragging = new();
        private readonly List<(bool Vertical, float At, float From, float To)> _guides = new();
        private (UIElementData Parent, int Index, Rect Line)? _place;

        // ------------------------------------------------------------
        // The view
        // ------------------------------------------------------------

        private void DropView()
        {
            _ui?.Dispose();
            _ui = null;
            if (_view != 0)
                SceneViews.Destroy(_view);
            _view = 0;
            (_shownVersion, _shownData, _drag) = (-1, null, DragKind.None);
            _dragging.Clear();
            if (_safeSet)
                UI.SetSafeArea(0.0f, 0.0f, 0.0f, 0.0f);
            _safeSet = false;
        }

        private float ViewScale => Document.Scaling == UIScaling.FixedPixels ? _viewWidth / (float)_resolutions[_resolution].Width : 1.0f;

        private void UpdateView()
        {
            (_, int width, int height) = _resolutions[_resolution];
            float shrink = MathF.Min(MathF.Min(_zoom, LargestView / (float)width), LargestView / (float)height);
            int w = Math.Max((int)MathF.Round(width * shrink), 16), h = Math.Max((int)MathF.Round(height * shrink), 16);
            if (SceneViews.HasRenderer() == 0)
                return;
            if (_view == 0)
                _view = SceneViews.Create(w, h);
            else if (w != _viewWidth || h != _viewHeight)
                SceneViews.Resize(_view, w, h);
            if (_view == 0)
                return;
            bool resized = w != _viewWidth || h != _viewHeight;
            (_viewWidth, _viewHeight) = (w, h);
            SceneViews.SetFlags(_view, _backdrop == 2 ? SceneViews.FlagHideTestScene | SceneViews.FlagHideEditorHidden | SceneViews.FlagUseMainCamera : SceneViews.FlagHideTestScene | SceneViews.FlagHideSceneDraws);
            SceneViews.Camera camera = default;
            camera.Target = new Vector3(0.0f, 0.0f, 1.0f);
            camera.Up = new Vector3(0.0f, 1.0f, 0.0f);
            camera.FovY = 1.0f;
            camera.NearZ = 0.1f;
            camera.FarZ = 1000.0f;
            float grey = _backdrop == 1 ? 0.72f : 0.2f;
            camera.ClearColor = new Color(grey, grey, grey, 1.0f);
            SceneViews.SetCamera(_view, &camera);
            if (_safeArea && (resized || !_safeSet))
                UI.SetSafeArea(w * 0.05f, h * 0.03f, w * 0.05f, h * 0.06f);
            else if (!_safeArea && _safeSet)
                UI.SetSafeArea(0.0f, 0.0f, 0.0f, 0.0f);
            _safeSet = _safeArea;

            UITheme theme = Theme;
            int version = Driver!.Version + AssetDrafts.All.OfType<UIDocumentDriver>().Where(d => d != Driver).Sum(d => d.Version);
            bool build = _ui is null || !ReferenceEquals(_shownData, Document) || !ReferenceEquals(_shownWith, theme) || _shownVersion != version || _shownTheme != theme.Version || _shownScripts != UIScripts.Generation;
            UIViewOptions options = new() { Target = _view, Preview = true, Scale = ViewScale, Find = UIAssetReader.Document };
            if (_ui is null)
            {
                _ui = UIView.Create(Document, theme, options);
                _ui.Event += OnPreviewEvent;
            }
            else if (build)
                _ui.Rebuild(Document, theme);
            if (resized)
                _ui.Options = options;
            if (build)
            {
                (_shownData, _shownWith, _shownVersion, _shownTheme, _shownScripts, _shownState) = (Document, theme, version, theme.Version, UIScripts.Generation, default);
                foreach (UISlotData slot in Document.Slots)
                    if (_previewed.TryGetValue(slot.Id, out ActorID actor) && actor.Value != 0 && ActorTree.GetName(actor).Length > 0)
                        _ui.SetSlot(slot.Name, new UIPreviewSource(path => UIScripts.Read(actor.Value, path)));
                    else
                        _ui.SetSlot(slot.Name, null);
                if (!_preview)
                    foreach (string id in _hidden)
                        if (_ui.FindById(id) is { } hidden)
                            hidden.Opacity = 0.0f;
            }
            (string Id, string State) state = !_preview && Active is { } active ? (active.Id, _state) : default;
            if (state != _shownState)
            {
                if (_shownState.Id is { } last && _ui.FindById(last) is { } before)
                    _ui.ShowState(before, "Normal");
                if (state.Id is not null && _ui.FindById(state.Id) is { } now)
                    _ui.ShowState(now, state.State);
                _shownState = state;
            }
            _ui.Refresh();
        }

        private void OnPreviewEvent(UIElement element, UIEventType type, object? value)
        {
            if (!_preview || UIView.NameOf(type) is not { Length: > 0 } name)
                return;
            string calls = element.Data.Events.TryGetValue(name, out string? target) ? UISignal.TryParse(target, out string? signal) ? $", sends {signal}" : $", calls {target}" : string.Empty;
            _lastEvent = $"{name}: {element.Data.Title}{(value is not null ? $" = {value}" : string.Empty)}{calls}";
        }

        // ------------------------------------------------------------
        // Drawing
        // ------------------------------------------------------------

        private Vector2 _size;

        // UI pixels of the document to pixels of the canvas.
        private float PerPixel => _ui is { } ui && ui.Size.Width > 0.0f ? _resolutions[_resolution].Width * _zoom / ui.Size.Width : 1.0f;
        private Vector2 ToCanvas(float x, float y) => new(_pan.x + x * PerPixel, _pan.y + y * PerPixel);
        private Vector2 ToUI(Vector2 at) => new((at.x - _pan.x) / PerPixel, (at.y - _pan.y) / PerPixel);
        private Rect ToCanvas(Rect box) => new(ToCanvas(box.min.x, box.min.y), ToCanvas(box.max.x, box.max.y));

        private Rect? BoxOf(UIElementData element) =>
            _ui?.FindById(element.Id) is { } shown && shown.Info is var info ? Rect.FromXYWH(info.X, info.Y, info.Width, info.Height) : null;

        private void DrawCenter(Vector2 size)
        {
            using CanvasScope canvas = Gui.Canvas("##ui_canvas", size);
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), Style.Color(StyleColor.AreaBg));
            if (Driver is not { Error: null })
            {
                string text = Driver?.Error ?? "Open a UI Document (.xui): double-click one in the Navigator, or use Create UI Document";
                draw.Text(new Vector2(14.0f, 12.0f), Style.Color(StyleColor.TextDim), text);
                return;
            }
            CanvasInput input = canvas.ReadInput();
            (_, int width, int height) = _resolutions[_resolution];
            if (_fit || size.x != _size.x || size.y != _size.y)
            {
                if (_fit || _size.x == 0.0f)
                {
                    _zoom = Math.Clamp(MathF.Min((size.x - 40.0f) / width, (size.y - 40.0f) / height), 0.05f, 4.0f);
                    _pan = new Vector2(MathF.Round((size.x - width * _zoom) * 0.5f), MathF.Round((size.y - height * _zoom) * 0.5f));
                }
                else
                    _pan = new Vector2(_pan.x + MathF.Round((size.x - _size.x) * 0.5f), _pan.y + MathF.Round((size.y - _size.y) * 0.5f));
                _fit = false;
                _size = size;
            }
            UpdateView();
            Handle(input);
            Rect screen = Rect.FromXYWH(_pan.x, _pan.y, width * _zoom, height * _zoom);
            draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y));
            if (_view != 0)
                draw.ExternalImage(_view, screen);
            else
                draw.Text(new Vector2(14.0f, 12.0f), Style.Color(StyleColor.TextDim), "No renderer");
            draw.Rect(new Rect(new Vector2(screen.min.x - 1.0f, screen.min.y - 1.0f), new Vector2(screen.max.x + 1.0f, screen.max.y + 1.0f)), Style.Color(StyleColor.Border));
            if (_safeArea)
                Dashed(draw, Rect.FromXYWH(screen.min.x + screen.Width * 0.05f, screen.min.y + screen.Height * 0.03f, screen.Width * 0.9f, screen.Height * 0.91f), new Color32(255, 200, 80, 200));
            if (!_preview && _ui is not null)
                DrawOverlay(draw, input);
            draw.PopClip();
        }

        private static void Dashed(Painter draw, Rect rect, Color32 color)
        {
            const float dash = 5.0f;
            for (float x = rect.min.x; x < rect.max.x; x += dash * 2.0f)
            {
                float to = MathF.Min(x + dash, rect.max.x);
                draw.Line(new Vector2(x, rect.min.y), new Vector2(to, rect.min.y), color);
                draw.Line(new Vector2(x, rect.max.y), new Vector2(to, rect.max.y), color);
            }
            for (float y = rect.min.y; y < rect.max.y; y += dash * 2.0f)
            {
                float to = MathF.Min(y + dash, rect.max.y);
                draw.Line(new Vector2(rect.min.x, y), new Vector2(rect.min.x, to), color);
                draw.Line(new Vector2(rect.max.x, y), new Vector2(rect.max.x, to), color);
            }
        }

        private Vector2[]? CornersOf(UIElementData element)
        {
            if (_ui?.FindById(element.Id) is not { } shown)
                return null;
            UIElementInfo info = shown.Info;
            Vector2[] corners = new Vector2[4];
            for (int i = 0; i < 4; i++)
                corners[i] = ToCanvas(info.Corners[i * 2], info.Corners[i * 2 + 1]);
            return corners;
        }

        private void DrawOverlay(Painter draw, CanvasInput input)
        {
            Color32 accent = Style.Color(StyleColor.Accent);
            List<UIElementData> selected = Selected;
            if (_drag == DragKind.None && input.Hovered && !DragPayload.IsDragging && _ui!.HitTest(ToUI(input.MousePosition).x, ToUI(input.MousePosition).y) is { } under
                && Document.Find(under.Id) is { } hovered && !_selected.Contains(hovered.Id) && CornersOf(hovered) is { } hoverCorners)
                draw.Polyline(hoverCorners, new Color32(accent.r, accent.g, accent.b, 130), true);
            foreach (UIElementData element in selected)
            {
                if (selected.Count == 1 && Document.ParentOf(element) is { } parent && BoxOf(parent) is { } around)
                    Dashed(draw, ToCanvas(around), new Color32(224, 160, 90, 170));
                if (CornersOf(element) is { } corners)
                    draw.Polyline(corners, accent, true, 1.5f);
            }
            foreach ((bool vertical, float at, float from, float to) in _guides)
                if (vertical)
                    draw.Line(ToCanvas(at, from), ToCanvas(at, to), new Color32(255, 80, 160, 255));
                else
                    draw.Line(ToCanvas(from, at), ToCanvas(to, at), new Color32(255, 80, 160, 255));
            if (_place is { } place)
            {
                if (BoxOf(place.Parent) is { } into)
                    draw.Rect(ToCanvas(into), new Color32(92, 200, 120, 255), 0.0f, 1.5f);
                if (place.Line.Width > 0.0f || place.Line.Height > 0.0f)
                    draw.Line(ToCanvas(place.Line.min.x, place.Line.min.y), ToCanvas(place.Line.max.x, place.Line.max.y), new Color32(92, 200, 120, 255), 3.0f);
            }
            if (selected.Count != 1 || CornersOf(selected[0]) is not { } box)
                return;
            UIElementData only = selected[0];
            string label = Document.ParentOf(only) is { } holder ? $"{only.Title} · in {(holder.Name.Length > 0 ? holder.Name : UILook.NameOf(holder.Type))}" : only.Title;
            if (_drag is DragKind.Move or DragKind.Resize && BoxOf(only) is { } now)
                label = $"{only.Title}  {now.min.x:0}, {now.min.y:0}  {now.Width:0} x {now.Height:0}";
            Vector2 text = Gui.MeasureText(label);
            float top = box.Min(c => c.y), leftmost = box.Min(c => c.x);
            float y = top >= text.y + 6.0f ? top - text.y - 5.0f : top + 3.0f;
            draw.RectFilled(Rect.FromXYWH(leftmost, y, text.x + 10.0f, text.y + 4.0f), accent, 2.0f);
            draw.Text(new Vector2(leftmost + 5.0f, y + 2.0f), new Color32(255, 255, 255, 255), label);
            foreach ((int hx, int hy) in HandlesOf(only))
            {
                Vector2 at = HandleAt(box, hx, hy);
                Rect knob = Rect.FromXYWH(at.x - 4.0f, at.y - 4.0f, 8.0f, 8.0f);
                draw.RectFilled(knob, new Color32(255, 255, 255, 255), 1.0f);
                draw.Rect(knob, accent, 1.0f);
            }
        }

        // -1 = left or top edge, 0 = middle, 1 = right or bottom edge.
        private IEnumerable<(int X, int Y)> HandlesOf(UIElementData element)
        {
            if (Document.ParentOf(element) is not { } parent)
                yield break;
            bool free = parent.Type == UIElementType.Canvas;
            int near = Document.RightToLeft ? -1 : 1;
            for (int y = -1; y <= 1; y++)
                for (int x = -1; x <= 1; x++)
                    if ((x != 0 || y != 0) && (free || (x == 0 || x == near) && y >= 0))
                        yield return (x, y);
        }

        private static Vector2 HandleAt(Vector2[] box, int x, int y)
        {
            float u = (x + 1) * 0.5f, v = (y + 1) * 0.5f;
            Vector2 top = new(box[0].x + (box[1].x - box[0].x) * u, box[0].y + (box[1].y - box[0].y) * u);
            Vector2 bottom = new(box[3].x + (box[2].x - box[3].x) * u, box[3].y + (box[2].y - box[3].y) * u);
            return new Vector2(top.x + (bottom.x - top.x) * v, top.y + (bottom.y - top.y) * v);
        }

        // ------------------------------------------------------------
        // Mouse
        // ------------------------------------------------------------

        private void ZoomTo(float zoom, Vector2 around)
        {
            float before = _zoom;
            _zoom = Math.Clamp(zoom, 0.05f, 4.0f);
            float by = _zoom / before;
            _pan = new Vector2(around.x - (around.x - _pan.x) * by, around.y - (around.y - _pan.y) * by);
        }

        private void Handle(CanvasInput input)
        {
            Vector2 mouse = input.MousePosition;
            _guides.Clear();
            _place = null;
            if (_ui is null)
                return;
            if (input.Wheel != 0.0f && (!_preview || Gui.KeyModifiers == KeyModifiers.Ctrl))
                ZoomTo(_zoom * MathF.Pow(1.12f, input.Wheel), mouse);
            if (input.Has(CanvasInputFlags.MiddlePressed) && _drag == DragKind.None)
                _drag = DragKind.Pan;
            if (input.Has(CanvasInputFlags.RightPressed) && _drag == DragKind.None)
                (_drag, _dragFrom, _dragged) = (DragKind.RightPan, mouse, false);
            if (_preview && _drag is not (DragKind.Pan or DragKind.RightPan))
            {
                Vector2 at = ToUI(mouse);
                _ui.SendPointer(new UIPointer { X = at.x, Y = at.y, WheelX = input.WheelX, WheelY = Gui.KeyModifiers == KeyModifiers.Ctrl ? 0.0f : input.Wheel,
                    Buttons = input.Has(CanvasInputFlags.LeftDown) || input.Has(CanvasInputFlags.LeftPressed) ? 1u : 0u, Inside = input.Hovered ? 1u : 0u });
                return;
            }
            if (TakesDrag())
            {
                HandleDrop(input, ToUI(mouse));
                return;
            }
            if (input.Has(CanvasInputFlags.LeftPressed) && _drag == DragKind.None)
                Press(mouse);
            switch (_drag)
            {
                case DragKind.Pan:
                    _pan = new Vector2(_pan.x + input.MouseDelta.x, _pan.y + input.MouseDelta.y);
                    if (!input.Has(CanvasInputFlags.MiddleDown))
                        _drag = DragKind.None;
                    break;
                case DragKind.RightPan:
                    _dragged |= MathF.Abs(mouse.x - _dragFrom.x) + MathF.Abs(mouse.y - _dragFrom.y) > 4.0f;
                    if (_dragged)
                        _pan = new Vector2(_pan.x + input.MouseDelta.x, _pan.y + input.MouseDelta.y);
                    if (input.Has(CanvasInputFlags.RightReleased) || !input.Has(CanvasInputFlags.RightDown) && !input.Has(CanvasInputFlags.RightPressed))
                    {
                        _drag = DragKind.None;
                        if (!_dragged && !_preview)
                        {
                            if (HitAt(mouse) is { } hit && !_selected.Contains(hit.Id))
                                Select(hit);
                            OpenElementMenu();
                        }
                    }
                    break;
                case DragKind.Press or DragKind.Move or DragKind.Resize or DragKind.Order:
                    Drag(input, mouse);
                    break;
                default:
                    if (input.Hovered && HandleUnder(mouse) is not null)
                        Gui.SetMouseCursor(MouseCursor.Hand);
                    break;
            }
        }

        private UIElementData? HitAt(Vector2 mouse)
        {
            Vector2 at = ToUI(mouse);
            for (UIElement? hit = _ui!.HitTest(at.x, at.y); hit is not null; hit = hit.Parent)
                if (Document.Find(hit.Id) is { } element && !_hidden.Contains(element.Id))
                    return element;
            return null;
        }

        private (int X, int Y)? HandleUnder(Vector2 mouse)
        {
            if (_selected.Count != 1 || Active is not { } active || CornersOf(active) is not { } box)
                return null;
            foreach ((int x, int y) in HandlesOf(active))
            {
                Vector2 at = HandleAt(box, x, y);
                if (MathF.Abs(mouse.x - at.x) <= 6.0f && MathF.Abs(mouse.y - at.y) <= 6.0f)
                    return (x, y);
            }
            return null;
        }

        private void Press(Vector2 mouse)
        {
            (_dragFrom, _dragged, _pressed) = (mouse, false, null);
            if (HandleUnder(mouse) is { } handle)
            {
                (_handleX, _handleY) = handle;
                BeginDrag(DragKind.Resize);
                return;
            }
            UIElementData? hit = HitAt(mouse);
            Vector2 at = ToUI(mouse);
            bool more = (Gui.KeyModifiers & (KeyModifiers.Ctrl | KeyModifiers.Shift)) != 0;
            bool inside = Movable().Any(e => BoxOf(e) is { } box && box.Contains(at) && (hit is null || e.All().Contains(hit)));
            if (more && hit is not null)
                ToggleSelected(hit);
            else if (inside)
                _pressed = hit?.Id;
            else if (hit is not null)
                Select(hit);
            else
            {
                Select(Document.Root);
                return;
            }
            _drag = DragKind.Press;
        }

        private void BeginDrag(DragKind kind)
        {
            _drag = kind;
            _dragging.Clear();
            foreach (UIElementData element in kind == DragKind.Resize ? Selected : Movable())
                if (BoxOf(element) is { } box)
                    _dragging.Add((element, element.Values.DeepClone().AsObject(), box));
            if (_dragging.Count == 0)
                _drag = DragKind.None;
        }

        private void Drag(CanvasInput input, Vector2 mouse)
        {
            bool released = input.Has(CanvasInputFlags.LeftReleased) || !input.Has(CanvasInputFlags.LeftDown) && !input.Has(CanvasInputFlags.LeftPressed);
            if (_drag != DragKind.Press && Gui.KeyPressed(Key.Escape, false))
            {
                foreach ((UIElementData element, JsonObject values, _) in _dragging)
                    element.Values = values;
                Driver!.Changed();
                EndDrag();
                return;
            }
            _dragged |= MathF.Abs(mouse.x - _dragFrom.x) + MathF.Abs(mouse.y - _dragFrom.y) > 4.0f;
            if (_drag == DragKind.Press && _dragged)
            {
                List<UIElementData> moved = Movable();
                BeginDrag(moved.Count > 0 && moved.All(e => Document.ParentOf(e)?.Type == UIElementType.Canvas) ? DragKind.Move : DragKind.Order);
            }
            if (_dragged && _drag is DragKind.Move or DragKind.Resize)
                MoveEdges(new Vector2((mouse.x - _dragFrom.x) / PerPixel, (mouse.y - _dragFrom.y) / PerPixel));
            else if (_drag == DragKind.Order)
                _place = PlaceAt(ToUI(mouse), _dragging.Select(d => d.Element).ToList());
            if (!released)
                return;
            if (_drag == DragKind.Press)
            {
                if (_pressed is not null && Document.Find(_pressed) is { } pressed)
                    Select(pressed);
            }
            else if (_drag == DragKind.Order && _place is { } place)
                MoveInto(_dragging.Select(d => d.Element).ToList(), place.Parent, place.Index);
            else if (_dragged && _drag is DragKind.Move or DragKind.Resize)
                using (ChoreoUndo.Current?.Group($"{(_drag == DragKind.Move ? "Move" : "Resize")} {(_dragging.Count == 1 ? _dragging[0].Element.Title : $"{_dragging.Count} Elements")}"))
                    Driver!.Changed();
            EndDrag();
        }

        private void EndDrag()
        {
            _drag = DragKind.None;
            _dragging.Clear();
            _place = null;
            _guides.Clear();
        }

        private void MoveEdges(Vector2 by)
        {
            bool moves = _drag == DragKind.Move;
            Rect box = _dragging[0].Box;
            foreach ((_, _, Rect other) in _dragging)
                box = new Rect(new Vector2(MathF.Min(box.min.x, other.min.x), MathF.Min(box.min.y, other.min.y)), new Vector2(MathF.Max(box.max.x, other.max.x), MathF.Max(box.max.y, other.max.y)));
            UIElementData? parent = Document.ParentOf(_dragging[0].Element);
            bool snaps = _snap != (Gui.KeyModifiers == KeyModifiers.Ctrl);
            float dx = moves || _handleX != 0 ? Snapped(parent, box, by.x, false, moves, _handleX, snaps) : 0.0f;
            float dy = moves || _handleY != 0 ? Snapped(parent, box, by.y, true, moves, _handleY, snaps) : 0.0f;
            foreach ((UIElementData element, JsonObject values, Rect at) in _dragging)
            {
                element.Values = values.DeepClone().AsObject();
                bool free = Document.ParentOf(element)?.Type == UIElementType.Canvas;
                float start = moves || _handleX < 0 ? dx : 0.0f, end = moves || _handleX > 0 ? dx : 0.0f;
                if (Document.RightToLeft)
                    (start, end) = (-end, -start);
                if (start != 0.0f || end != 0.0f)
                    UIEdit.Drag(element, free, false, start, end, at.Width);
                float top = moves || _handleY < 0 ? dy : 0.0f, bottom = moves || _handleY > 0 ? dy : 0.0f;
                if (top != 0.0f || bottom != 0.0f)
                    UIEdit.Drag(element, free, true, top, bottom, at.Height);
            }
            Driver!.Changed();
        }

        // The movement along one axis, changed so that an edge or the center meets one of the neighbours or the container.
        private float Snapped(UIElementData? parent, Rect box, float by, bool vertical, bool moves, int handle, bool snaps)
        {
            float low = vertical ? box.min.y : box.min.x, high = vertical ? box.max.y : box.max.x;
            float whole = moves || handle < 0 ? MathF.Round(low + by) - low : MathF.Round(high + by) - high;
            if (!snaps || parent is null || parent.Type != UIElementType.Canvas)
                return whole;
            float[] own = moves ? new[] { low, (low + high) * 0.5f, high } : new[] { handle < 0 ? low : high };
            float best = 7.0f / PerPixel, result = whole;
            (float At, Rect Of)? guide = null;
            foreach (Rect other in parent.Children.Where(c => _dragging.All(d => !ReferenceEquals(d.Element, c)) && !_hidden.Contains(c.Id)).Append(parent).Select(BoxOf).OfType<Rect>())
            {
                float from = vertical ? other.min.y : other.min.x, to = vertical ? other.max.y : other.max.x;
                foreach (float line in new[] { from, (from + to) * 0.5f, to })
                    foreach (float edge in own)
                        if (MathF.Abs(line - edge - by) is var distance && distance < best)
                            (best, result, guide) = (distance, line - edge, (line, other));
            }
            if (guide is { } shown)
                _guides.Add(vertical ? (false, shown.At, MathF.Min(shown.Of.min.x, box.min.x), MathF.Max(shown.Of.max.x, box.max.x)) : (true, shown.At, MathF.Min(shown.Of.min.y, box.min.y), MathF.Max(shown.Of.max.y, box.max.y)));
            return result;
        }

        // ------------------------------------------------------------
        // Dropping
        // ------------------------------------------------------------

        private void HandleDrop(CanvasInput input, Vector2 at)
        {
            Vector2 mouse = input.MousePosition;
            if (mouse.x < 0.0f || mouse.y < 0.0f || mouse.x > _size.x || mouse.y > _size.y || !Gui.IsMouseOverArea)
                return;
            _place = PlaceAt(at, Dragged().ToList());
            if (_place is not { } place)
            {
                DragPayload.Hover(this, "Nothing here can hold it", false);
                return;
            }
            DragPayload.Hover(this, $"Into {place.Parent.Title}", true);
            if (!DragPayload.IsDropping)
                return;
            Vector2? inCanvas = null;
            if (place.Parent.Type == UIElementType.Canvas && BoxOf(place.Parent) is { } box)
                inCanvas = new Vector2(MathF.Round(Document.RightToLeft ? box.max.x - at.x : at.x - box.min.x), MathF.Round(at.y - box.min.y));
            Drop(place.Parent, place.Index, inCanvas);
            _place = null;
        }

        // The innermost container under a point and where between its children.
        private (UIElementData Parent, int Index, Rect Line)? PlaceAt(Vector2 at, List<UIElementData> moved)
        {
            UIElementData? into = null;
            for (UIElement? hit = _ui!.HitTest(at.x, at.y) ?? _ui.Root; hit is not null; hit = hit.Parent)
                if (Document.Find(hit.Id) is { } element && UICatalog.HoldsChildren(element.Type) && moved.All(m => !m.All().Contains(element)))
                {
                    into = element;
                    break;
                }
            if (into is null || BoxOf(into) is not { } box)
                return null;
            if (into.Type is UIElementType.Canvas or UIElementType.Stack)
                return (into, -1, default);
            bool grid = into.Type == UIElementType.Grid;
            bool sideways = into.Type == UIElementType.Row || grid || into.Type == UIElementType.Scroll && into.Values["Direction"]?.ToString() == "Horizontal";
            bool mirrored = sideways && Document.RightToLeft;
            int index = 0;
            Rect? last = null;
            foreach (UIElementData child in into.Children)
            {
                if (BoxOf(child) is not { } c)
                    continue;
                bool before = grid ? at.y < c.min.y || at.y < c.max.y && (mirrored ? at.x > c.Center.x : at.x < c.Center.x)
                    : sideways ? mirrored ? at.x > c.Center.x : at.x < c.Center.x : at.y < c.Center.y;
                if (before)
                    return (into, index, LineBeside(c, sideways, mirrored));
                last = c;
                index++;
            }
            return (into, index, last is { } end ? LineBeside(end, sideways, !mirrored) : LineBeside(box, sideways, mirrored));
        }

        private static Rect LineBeside(Rect box, bool sideways, bool after) => sideways
            ? new Rect(new Vector2(after ? box.max.x : box.min.x, box.min.y), new Vector2(after ? box.max.x : box.min.x, box.max.y))
            : new Rect(new Vector2(box.min.x, after ? box.max.y : box.min.y), new Vector2(box.max.x, after ? box.max.y : box.min.y));

        private void PreviewKeys()
        {
            if (_ui is null)
                return;
            bool back = (Gui.KeyModifiers & KeyModifiers.Shift) != 0;
            foreach ((Key key, UICommand command) in new[] { (Key.Up, UICommand.Up), (Key.Down, UICommand.Down), (Key.Left, UICommand.Left), (Key.Right, UICommand.Right),
                         (Key.Tab, back ? UICommand.Previous : UICommand.Next), (Key.Enter, UICommand.Submit), (Key.Escape, UICommand.Back) })
                if (Gui.KeyPressed(key))
                    _ui.SendCommand(command);
        }
    }
}
