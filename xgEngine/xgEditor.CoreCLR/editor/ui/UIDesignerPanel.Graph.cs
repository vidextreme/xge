// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // The Choreo Graph tab: the document's graph in the shared view, with the elements of the document in the left column
    // and a preview of the document below the graph.
    public sealed unsafe partial class UIDesignerPanel : IChoreoGraphHost
    {
        private static readonly string[] _firstCategories = ["UI"];

        private readonly ChoreoGraphView _graph;
        private readonly ChoreoHostCards[] _graphCards;
        private bool _showGraph;
        private ulong _graphView;
        private (int Width, int Height) _graphViewSize;
        private UIView? _graphUI;
        private (int Version, UIDocumentData? Data, UITheme? Theme, int ThemeVersion) _graphShown;

        IReadOnlyList<ChoreoHostCards> IChoreoGraphHost.Cards => _graphCards;
        IReadOnlyList<string> IChoreoGraphHost.FirstCategories => _firstCategories;
        string? IChoreoGraphHost.LowerTab => "UI Preview";

        ChoreoHostDrag? IChoreoGraphHost.Dragged => DragPayload.Items is [ElementDrag { Ids: [{ } id, ..] }] && Document.Find(id) is { } element
            ? new ChoreoHostDrag(element.Title, UILook.IconOf(element.Type), UILook.ColorOf(element.Type), element.Id, p => p.IsElement) : null;

        ChoreoHostPreview? IChoreoGraphHost.Preview => new($"{Driver!.Name}, in UI Preview below", _graphView != 0 ? null : "Open the UI Preview tab below the graph first",
            () => ChoreoScripts.StartUIPreview(Driver!.Guid, _graphView, GraphViewScale));

        private float GraphViewScale => Document.Scaling == UIScaling.FixedPixels ? _graphViewSize.Width / (float)_resolutions[_resolution].Width : 1.0f;
        private bool GraphPreviews => ChoreoPlays.IsPreviewing && ChoreoPlays.PreviewGraph == Document.Graph;

        public void ShowGraph(bool on, string? signal = null)
        {
            _showGraph = on;
            SyncGraph();
            if (signal is not null)
                _graph.ShowSignal(signal);
        }

        // A play stopped at a breakpoint in the graph of the open document.
        public static bool ShowBreak(string guid, int play, string node)
        {
            if (ImUI.RegisteredPanels.OfType<UIDesignerPanel>().FirstOrDefault() is not { IsOpen: true, Driver: { Error: null } driver } panel || driver.Data.Graph != guid)
                return false;
            panel.ShowGraph(true);
            panel._graph.ShowBreak(play, node);
            panel.Focus();
            return true;
        }

        // The view follows the document: another graph, or none.
        private void SyncGraph()
        {
            string? path = Driver is { Error: null } && Document.Graph.Length > 0 ? ProjectService.Assets?.PathOf(Document.Graph) : null;
            if (path is null)
                _graph.Close();
            else if (!string.Equals(_graph.Driver?.Path, path, StringComparison.OrdinalIgnoreCase))
                _graph.Edit(path);
        }

        private void DrawGraph()
        {
            SyncGraph();
            if (_graph.Driver is not null)
            {
                _graph.OnGUI();
                return;
            }
            if (Driver is not { Error: null })
            {
                Gui.Label(Driver?.Error ?? "Open a UI Document (.xui): double-click one in the Navigator, or use Create UI Document");
                return;
            }
            Gui.Label(Document.Graph.Length > 0 ? "The Choreo Graph of this document is missing." : "This document has no Choreo Graph. One plays what happens when it opens, closes and is used.");
            if (ChoreoFields.Buttons("##create_graph", (Icon.Graph, "Create Choreo Graph...", "Makes a graph for this document, next to it", true)) == 0)
                CreateGraph();
        }

        // ------------------------------------------------------------
        // UI Preview
        // ------------------------------------------------------------

        void IChoreoGraphHost.DrawLowerTab(Vector2 size)
        {
            using CanvasScope canvas = Gui.Canvas("##ui_graph_preview", size);
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), Style.Color(StyleColor.AreaBg));
            CanvasInput input = canvas.ReadInput();
            (_, int width, int height) = _resolutions[_resolution];
            float zoom = MathF.Min(MathF.Max(size.x - 8.0f, 16.0f) / width, MathF.Max(size.y - 8.0f, 16.0f) / height);
            Rect screen = Rect.FromXYWH(MathF.Round((size.x - width * zoom) * 0.5f), MathF.Round((size.y - height * zoom) * 0.5f), width * zoom, height * zoom);
            bool previews = GraphPreviews;
            UpdateGraphView((int)MathF.Round(screen.Width), (int)MathF.Round(screen.Height), previews);
            if (_graphView == 0)
            {
                draw.Text(new Vector2(14.0f, 12.0f), Style.Color(StyleColor.TextDim), "No renderer");
                return;
            }
            draw.ExternalImage(_graphView, screen);
            draw.Rect(new Rect(new Vector2(screen.min.x - 1.0f, screen.min.y - 1.0f), new Vector2(screen.max.x + 1.0f, screen.max.y + 1.0f)), previews ? ChoreoGraphView.PreviewColor : Style.Color(StyleColor.Border));
            if (!previews || Document.Scaling == UIScaling.Scale && _graphReference <= 0.0f)
                return;
            float units = _graphReference / screen.Width;
            Vector2 at = new((input.MousePosition.x - screen.min.x) * units, (input.MousePosition.y - screen.min.y) * units);
            int command = -1;
            if (ImUI.FocusedPanel == this && !Gui.InputState.WantTextInput)
                foreach ((Key key, UICommand sent) in _previewKeys)
                    if (Gui.KeyPressed(key))
                        command = (int)sent;
            ChoreoScripts.UIPreviewInput(at.x, at.y, input.Hovered ? input.Wheel : 0.0f, input.Has(CanvasInputFlags.LeftDown) || input.Has(CanvasInputFlags.LeftPressed), input.Hovered && screen.Contains(input.MousePosition), command);
        }

        private static readonly (Key, UICommand)[] _previewKeys = [(Key.Up, UICommand.Up), (Key.Down, UICommand.Down), (Key.Left, UICommand.Left), (Key.Right, UICommand.Right),
            (Key.Tab, UICommand.Next), (Key.Enter, UICommand.Submit), (Key.Escape, UICommand.Back)];

        // UI pixels the preview is wide.
        private float _graphReference;

        // While nothing is previewed it shows the document as it is made.
        private void UpdateGraphView(int width, int height, bool previews)
        {
            if (SceneViews.HasRenderer() == 0)
                return;
            (width, height) = (Math.Max(width, 16), Math.Max(height, 16));
            bool resized = _graphViewSize != (width, height);
            if (previews && _graphUI is not null)
            {
                _graphUI.Dispose();
                _graphUI = null;
            }
            if (_graphView == 0)
                _graphView = SceneViews.Create(width, height);
            else if (resized)
                SceneViews.Resize(_graphView, width, height);
            if (_graphView == 0)
                return;
            _graphViewSize = (width, height);
            SceneViews.SetFlags(_graphView, SceneViews.FlagHideTestScene | SceneViews.FlagHideSceneDraws);
            SceneViews.Camera camera = default;
            camera.Target = new Vector3(0.0f, 0.0f, 1.0f);
            camera.Up = new Vector3(0.0f, 1.0f, 0.0f);
            camera.FovY = 1.0f;
            camera.NearZ = 0.1f;
            camera.FarZ = 1000.0f;
            camera.ClearColor = new Color(0.2f, 0.2f, 0.2f, 1.0f);
            SceneViews.SetCamera(_graphView, &camera);
            if (previews)
                return;
            UIViewOptions options = new() { Target = _graphView, Preview = true, Scale = GraphViewScale, Find = UIAssetReader.Document };
            (int, UIDocumentData?, UITheme?, int) key = (Driver!.Version, Document, Theme, Theme.Version);
            if (_graphUI is null)
                _graphUI = UIView.Create(Document, Theme, options);
            else if (_graphShown != key)
                _graphUI.Rebuild(Document, Theme);
            else if (resized)
                _graphUI.Options = options;
            _graphShown = key;
            _graphUI.Refresh();
            _graphReference = _graphUI.Size.Width;
        }

        private void DropGraphView()
        {
            _graphUI?.Dispose();
            _graphUI = null;
            if (_graphView != 0)
                SceneViews.Destroy(_graphView);
            _graphView = 0;
            _graphViewSize = default;
        }
    }
}
