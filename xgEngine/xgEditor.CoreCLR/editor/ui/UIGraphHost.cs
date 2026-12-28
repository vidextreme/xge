// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;
using Row = xgEditor.CoreCLR.ChoreoRows.Row;

namespace xgEditor.CoreCLR
{
    // Elements of a UI Document being dragged, by id.
    internal sealed record ElementDrag(string[] Ids);

    // What the Choreo Graph Editor adds for the graph of a UI Document: its elements in the left column, a preview of the
    // document below the graph, the UI Steps first, and the way to the UI Designer. Nothing for any other graph.
    internal sealed unsafe class UIGraphHost : IChoreoGraphHost
    {
        private static readonly string[] _uiCategories = ["UI"];
        private static readonly (Key, UICommand)[] _previewKeys = [(Key.Up, UICommand.Up), (Key.Down, UICommand.Down), (Key.Left, UICommand.Left), (Key.Right, UICommand.Right),
            (Key.Tab, UICommand.Next), (Key.Enter, UICommand.Submit), (Key.Escape, UICommand.Back)];

        private readonly Panel _owner;
        private readonly Func<string> _graph;
        private readonly ChoreoHostCards[] _cards;
        private readonly ChoreoRows _tree = new("##ui_graph_tree", true);
        private readonly HashSet<string> _closed = new();
        private readonly UIDocumentTheme _theme = new();
        private string _selected = string.Empty;
        private bool _dragging;
        private ulong _view;
        private (int Width, int Height) _viewSize;
        private UIView? _ui;
        private (UIDocumentData? Data, int Version, UITheme? Theme, int ThemeVersion) _shown;
        // UI pixels the preview is wide.
        private float _reference;

        // graph: the GUID of the open graph, or empty.
        public UIGraphHost(Panel owner, Func<string> graph)
        {
            _owner = owner;
            _graph = graph;
            _cards = [new ChoreoHostCards("Elements of the UI Document. Drag one onto the page for the Steps that fit", Icon.Hierarchy, UILook.LayoutColor, DrawElements)];
        }

        private string? Guid => UIGraphs.DocumentGuid(_graph());
        private UIDocumentData? Document => Guid is { } guid ? UIAssetReader.Document(guid) : null;
        private bool Previews => ChoreoPlays.IsPreviewing && ChoreoPlays.PreviewGraph == _graph();

        public IReadOnlyList<ChoreoHostCards> Cards => Document is null ? Array.Empty<ChoreoHostCards>() : _cards;
        public IReadOnlyList<string> FirstCategories => Document is null ? Array.Empty<string>() : _uiCategories;
        public string? LowerTab => Document is null ? null : "UI Preview";

        public ChoreoHostDrag? Dragged => DragPayload.Items is [ElementDrag { Ids: [{ } id, ..] }] && Document?.Find(id) is { } element
            ? new ChoreoHostDrag(element.Title, UILook.IconOf(element.Type), UILook.ColorOf(element.Type), element.Id, p => p.IsElement) : null;

        public ChoreoHostPreview? Preview => Guid is { } guid && UIAssetReader.Document(guid) is { } document
            ? new($"{AssetBrowser.NameOf(guid)}, in UI Preview below", _view != 0 ? null : "Open the UI Preview tab below the graph first", () => ChoreoScripts.StartUIPreview(guid, _view, ScaleOf(document))) : null;

        public ChoreoHostLink? Link => Guid is { } guid && ProjectService.Assets?.PathOf(guid) is { } path
            ? new("UI Document", Icon.UIDocument, AssetIndex.UIDocumentColor, $"Opens {AssetBrowser.NameOf(guid)} in the UI Designer", () => UIDesignerPanel.Open(path)) : null;

        private float ScaleOf(UIDocumentData document) => document.Scaling == UIScaling.FixedPixels ? _viewSize.Width / (float)UIDesignerPanel.ShownScreen.Width : 1.0f;

        // ------------------------------------------------------------
        // Elements
        // ------------------------------------------------------------

        private void DrawElements()
        {
            if (Document is not { } document)
                return;
            List<(UIElementData Element, int Depth)> shown = new();
            void Add(UIElementData element, int depth)
            {
                shown.Add((element, depth));
                if (!_closed.Contains(element.Id))
                    foreach (UIElementData child in element.Children)
                        Add(child, depth + 1);
            }
            Add(document.Root, 0);
            Gui.CardBadge(document.Elements.Count().ToString(), Style.Color(StyleColor.TextDim), "Elements in the UI Document");
            using CardScope card = Gui.Card("##ui_graph_elements", "Elements", Icon.Hierarchy, null, UILook.LayoutColor);
            _tree.Draw(shown.Select(e =>
            {
                string type = UILook.NameOf(e.Element.Type);
                return new Row(e.Element.Title, UILook.IconOf(e.Element.Type), UILook.ColorOf(e.Element.Type), e.Element.Title != type ? type : string.Empty, e.Element.Id == _selected,
                    Tooltip: "Drag it onto the page for the Steps that fit. Double-click shows it in the UI Designer", Depth: e.Depth, HasChildren: e.Element.Children.Count > 0, Open: !_closed.Contains(e.Element.Id));
            }).ToList(), 18, 0.0f);

            if (_tree.Toggled >= 0 && !_closed.Remove(shown[_tree.Toggled].Element.Id))
                _closed.Add(shown[_tree.Toggled].Element.Id);
            int picked = Math.Max(_tree.Clicked, _tree.IconClicked);
            if (picked >= 0)
                _selected = shown[picked].Element.Id;
            if (_tree.DoubleClicked >= 0 && Guid is { } guid && ProjectService.Assets?.PathOf(guid) is { } path)
                UIDesignerPanel.Open(path).ShowElement(shown[_tree.DoubleClicked].Element.Id);
            if (_tree.Dragged >= 0)
            {
                UIElementData moved = shown[_tree.Dragged].Element;
                _selected = moved.Id;
                DragPayload.Begin("choreo_graph", new object[] { new ElementDrag([moved.Id]) }, moved.Title, UILook.IconOf(moved.Type), UILook.ColorOf(moved.Type));
                _dragging = true;
            }
        }

        // After everything of the panel was drawn.
        public void ReleaseDrag()
        {
            if (!_dragging || Gui.MouseDown())
                return;
            _dragging = false;
            DragPayload.Release();
        }

        // ------------------------------------------------------------
        // UI Preview
        // ------------------------------------------------------------

        public void DrawLowerTab(Vector2 size)
        {
            if (Document is not { } document)
                return;
            using CanvasScope canvas = Gui.Canvas("##ui_graph_preview", size);
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), Style.Color(StyleColor.AreaBg));
            CanvasInput input = canvas.ReadInput();
            (int width, int height) = UIDesignerPanel.ShownScreen;
            float zoom = MathF.Min(MathF.Max(size.x - 8.0f, 16.0f) / width, MathF.Max(size.y - 8.0f, 16.0f) / height);
            Rect screen = Rect.FromXYWH(MathF.Round((size.x - width * zoom) * 0.5f), MathF.Round((size.y - height * zoom) * 0.5f), width * zoom, height * zoom);
            bool previews = Previews;
            UpdateView(document, (int)MathF.Round(screen.Width), (int)MathF.Round(screen.Height), previews);
            if (_view == 0)
            {
                draw.Text(new Vector2(14.0f, 12.0f), Style.Color(StyleColor.TextDim), "No renderer");
                return;
            }
            draw.ExternalImage(_view, screen);
            draw.Rect(new Rect(new Vector2(screen.min.x - 1.0f, screen.min.y - 1.0f), new Vector2(screen.max.x + 1.0f, screen.max.y + 1.0f)), previews ? ChoreoGraphView.PreviewColor : Style.Color(StyleColor.Border));
            if (!previews || document.Scaling == UIScaling.Scale && _reference <= 0.0f)
                return;
            float units = _reference / screen.Width;
            Vector2 at = new((input.MousePosition.x - screen.min.x) * units, (input.MousePosition.y - screen.min.y) * units);
            int command = -1;
            if (ImUI.FocusedPanel == _owner && !Gui.InputState.WantTextInput)
                foreach ((Key key, UICommand sent) in _previewKeys)
                    if (Gui.KeyPressed(key))
                        command = (int)sent;
            ChoreoScripts.UIPreviewInput(at.x, at.y, input.Hovered ? input.Wheel : 0.0f, input.Has(CanvasInputFlags.LeftDown) || input.Has(CanvasInputFlags.LeftPressed), input.Hovered && screen.Contains(input.MousePosition), command);
        }

        // While nothing is previewed it shows the document as it is made.
        private void UpdateView(UIDocumentData document, int width, int height, bool previews)
        {
            if (SceneViews.HasRenderer() == 0)
                return;
            (width, height) = (Math.Max(width, 16), Math.Max(height, 16));
            bool resized = _viewSize != (width, height);
            if (previews)
                DropUI();
            if (_view == 0)
                _view = SceneViews.Create(width, height);
            else if (resized)
                SceneViews.Resize(_view, width, height);
            if (_view == 0)
                return;
            _viewSize = (width, height);
            SceneViews.SetFlags(_view, SceneViews.FlagHideTestScene | SceneViews.FlagHideSceneDraws);
            SceneViews.Camera camera = default;
            camera.Target = new Vector3(0.0f, 0.0f, 1.0f);
            camera.Up = new Vector3(0.0f, 1.0f, 0.0f);
            camera.FovY = 1.0f;
            camera.NearZ = 0.1f;
            camera.FarZ = 1000.0f;
            camera.ClearColor = new Color(0.2f, 0.2f, 0.2f, 1.0f);
            SceneViews.SetCamera(_view, &camera);
            if (previews)
                return;
            UITheme theme = _theme.Of(document);
            UIViewOptions options = new() { Target = _view, Preview = true, Scale = ScaleOf(document), Find = UIAssetReader.Document };
            (UIDocumentData?, int, UITheme?, int) key = (document, UIAssetReader.Draft(document)?.Version ?? -1, theme, theme.Version);
            if (_ui is null)
                _ui = UIView.Create(document, theme, options);
            else if (_shown != key)
                _ui.Rebuild(document, theme);
            if (resized)
                _ui.Options = options;
            _shown = key;
            _ui.Refresh();
            _reference = _ui.Size.Width;
        }

        private void DropUI()
        {
            _ui?.Dispose();
            _ui = null;
        }

        // The panel isn't shown. A running preview keeps its picture.
        public void Hide()
        {
            if (!Previews)
                Drop();
        }

        public void Drop()
        {
            DropUI();
            _theme.Release();
            if (_view != 0)
                SceneViews.Destroy(_view);
            _view = 0;
            _viewSize = default;
        }
    }
}
