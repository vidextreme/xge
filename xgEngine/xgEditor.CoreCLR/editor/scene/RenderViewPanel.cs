// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // A panel showing an offscreen render view: owns the view, follows the panel's size and sends the camera each frame.
    public abstract unsafe class RenderViewPanel : Panel
    {
        private SceneViewState _state;
        private ulong _view;
        private int _width;
        private int _height;
        private ulong _texture;
        private int _textureMode;
        private ulong _textureView;
        private SceneViews.Draw[] _draws = Array.Empty<SceneViews.Draw>();
        private ulong _drawsView;
        private uint _sentFlags = uint.MaxValue;
        private ulong _flagsView;
        private float _sentOrthographic = -1.0f;
        private ulong _projectionView;
        private ulong _splitView;
        private int _splitWidth;
        private int _splitHeight;
        private ulong _splitSetup;
        private bool _splitDirty;
        private DebugSent _sentDebug;
        private DebugSent _sentSplitDebug;
        private SceneViews.Histogram _histogram;
        private bool _histogramValid;
        private readonly DensityOverlay _density = new();
        private ResourceHandle _densityGrid;

        private readonly record struct DebugSent(ulong View, uint Mode, uint Flags, ulong Feature, uint Filter, ulong Texture);

        private static int _testLast = -1;

        // Debug view mode, render feature filter, histogram and A/B split of this view (editor session only), and its grid.
        public ViewDebugOptions DebugView { get; } = new();

        // The second view of the A/B split (0 when the split is off).
        public ulong SplitViewId => _splitView;

        // The render view this panel owns (0 until it first draws).
        public ulong ViewId => _view;

        public override DockSlot Slot => DockSlot.Center;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        protected ref readonly SceneViewState View => ref _state;
        // The view's rect in draw space (this frame, once the view is drawn).
        protected Rect ViewRect { get; private set; }
        protected Vector3 CameraEye { get; set; }
        protected Vector3 CameraTarget { get; set; }
        protected Vector3 CameraUp { get; set; } = new(0.0f, 1.0f, 0.0f);
        protected float CameraFovY { get; set; } = 0.9f;
        protected float CameraNearZ { get; set; } = 0.1f;
        protected float CameraFarZ { get; set; } = 500.0f;
        protected Color ClearColor { get; set; } = new(0.16f, 0.18f, 0.22f, 1.0f);
        // Half the view's height in world units for an orthographic camera; 0 = perspective.
        protected float CameraOrthographicSize { get; set; }
        // The part of the panel the view covers (x, y from the top-left, width, height, in 0..1).
        protected Vector4 Viewport { get; set; } = new(0.0f, 0.0f, 1.0f, 1.0f);
        // Width / height of the view in pixels (last frame).
        protected float Aspect => _state.PixelHeight > 0 ? (float)_state.PixelWidth / _state.PixelHeight : 1.0f;

        // Reads View's input and sets the camera properties.
        protected abstract void UpdateView();

        // The camera the view renders with (other views follow it, like the Pipeline Editor's preview).
        public void GetCamera(out Vector3 eye, out Vector3 target, out Vector3 up, out float fovY)
        {
            eye = CameraEye;
            target = CameraTarget;
            up = CameraUp;
            fovY = CameraFovY;
        }

        // SceneViews.Flag* bits sent to the view (re-sent when they change).
        protected virtual uint ViewFlags => 0;

        // Room at the bottom right of the view the density analysis leaves free.
        protected virtual float OverlayBottom => 8.0f;

        // Whether a click on a box of the density analysis selects its actor (the Scene view selects by its own click).
        protected virtual bool ClickSelects => false;

        // The size to render at instead of the panel's, while the picture is shown somewhere else (pixels).
        protected virtual Vector2? RenderSize => null;

        // Whether the view shows only its picture: no outline, options or other overlays.
        protected virtual bool PictureOnly => false;

        // The picture was drawn at rect (draw space).
        protected virtual void OnPicture(Rect rect)
        {
        }

        // The size the view renders at.
        internal Vector2 ViewSize => new(_width, _height);

        // Draws over the view (rect = the view in draw space).
        protected virtual void DrawOverlay(Rect rect)
        {
        }

        // Meshes drawn in the view (empty clears).
        internal void SetDraws(SceneViews.Draw[] draws)
        {
            _draws = draws;
            _drawsView = 0;
            _splitDirty = true;
        }

        // Binds a renderer texture to the view (0 = none; nothing draws it since the test cube is gone). mode: 0 color, 1 normal, 2 luminance.
        public void SetTexture(ulong textureId, int mode)
        {
            _texture = textureId;
            _textureMode = mode;
            _textureView = 0;
            _splitDirty = true;
        }

        protected override void OnGUI()
        {
            _state.TextureId = _view;
            Vector4 viewport = Viewport;
            if (PictureOnly)
            {
                DrawPicture(viewport);
            }
            else if (viewport.x <= 0.0f && viewport.y <= 0.0f && viewport.z >= 1.0f && viewport.w >= 1.0f)
            {
                Gui.SceneView("##render_view", ref _state, "No 3D renderer (RendererModule is empty)");
                Rect viewRect = Gui.ItemRect;
                ViewRect = viewRect;
                DrawSplit(viewRect);
                DrawOverlay(viewRect);
                DrawDebugOverlay(viewRect);
            }
            else
            {
                DrawViewport(viewport);
            }
            UpdateView();
            NoteUse();

            int width = _state.PixelWidth;
            int height = _state.PixelHeight;
            if (RenderSize is { } fixedSize)
                (width, height) = ((int)fixedSize.x, (int)fixedSize.y);
            if (SceneViews.HasRenderer() == 0 || width <= 0 || height <= 0)
                return;

            if (_view == 0)
            {
                _view = SceneViews.Create(width, height);
                (_width, _height) = (width, height);
            }
            else if (width != _width || height != _height)
            {
                SceneViews.Resize(_view, width, height);
                (_width, _height) = (width, height);
            }
            if (_view == 0)
                return;

            SceneViews.Camera camera = default;
            camera.Eye = CameraEye;
            camera.Target = CameraTarget;
            camera.Up = CameraUp;
            camera.FovY = CameraFovY;
            camera.NearZ = CameraNearZ;
            camera.FarZ = CameraFarZ;
            camera.ClearColor = ClearColor;
            SceneViews.SetCamera(_view, &camera);
            if (CameraOrthographicSize != _sentOrthographic || _projectionView != _view)
            {
                SceneViews.SetProjection(_view, CameraOrthographicSize);
                (_sentOrthographic, _projectionView) = (CameraOrthographicSize, _view);
            }
            uint flags = ViewFlags | (DebugView.Grid ? 0u : SceneViews.FlagHideGrid) | (PlayMode.State == PlayState.Playing ? 0u : SceneViews.FlagKeepUnchanged);
            if (flags != _sentFlags || _flagsView != _view)
            {
                SceneViews.SetFlags(_view, flags);
                (_sentFlags, _flagsView) = (flags, _view);
            }
            if (_textureView != _view)
            {
                SceneViews.SetTexture(_view, _texture, _textureMode);
                _textureView = _view;
            }
            if (_drawsView != _view)
            {
                fixed (SceneViews.Draw* draws = _draws)
                    SceneViews.SetDraws(_view, draws, (uint)_draws.Length);
                _drawsView = _view;
            }
            SendDebug(_view, DebugView.A, (DebugView.Histogram ? SceneViews.DebugHistogram : 0u) | (DebugView.Density ? SceneViews.DebugDensity : 0u), ref _sentDebug);
            if (DebugView.Density)
                _density.Update(_view, DebugView.DensityReference, PipelineRuntime.ProjectDensityTarget);
            else
                _density.Clear();
            _histogramValid = false;
            if (DebugView.Histogram)
            {
                _histogram = default;
                _histogram.Size = (uint)sizeof(SceneViews.Histogram);
                fixed (SceneViews.Histogram* histogram = &_histogram)
                    _histogramValid = SceneViews.GetHistogram(_view, histogram) != 0;
            }
            UpdateSplitView(width, height, &camera, flags);
        }

        // The Scene or Game view that was clicked last, or the one that shows when the other doesn't.
        internal static RenderViewPanel? LastUsed { get; private set; }
        private long _drawnAt;

        private void NoteUse()
        {
            _drawnAt = Environment.TickCount64;
            const SceneViewFlags Buttons = SceneViewFlags.LeftDown | SceneViewFlags.RightDown | SceneViewFlags.MiddleDown;
            if ((_state.Flags & Buttons) != 0 || LastUsed is null || !LastUsed.IsOpen || _drawnAt - LastUsed._drawnAt > 500)
                LastUsed = this;
        }

        // The renderer texture a mode shows: the density grid, 0 until it is loaded.
        private ulong ModeTexture(ViewDebugMode mode)
        {
            if (mode != ViewDebugMode.TextureDensity)
                return 0;
            if (_densityGrid.Value == 0 && Resources.FindType(Resources.TextureType) is var type && type != 0
                && ResourceID.TryParse(EngineAssets.DensityTexture, out ResourceID id))
                _densityGrid = Resources.Acquire(type, id);
            return _densityGrid.Value != 0 && _densityGrid.State == ResourceState.Ready && Resources.GetTexture(_densityGrid, out TextureInfo info) ? info.TextureId : 0;
        }

        private void SendDebug(ulong view, ViewDebugSide side, uint flags, ref DebugSent sent)
        {
            ulong feature = side.Filter == ViewFeatureFilter.All ? 0 : side.Feature;
            var next = new DebugSent(view, (uint)side.Mode, flags, feature, feature == 0 ? 0u : (uint)side.Filter, ModeTexture(side.Mode));
            if (next == sent)
                return;
            if (next.Mode != sent.Mode || next.Flags != sent.Flags || next.Texture != sent.Texture || next.View != sent.View)
            {
                var desc = new SceneViews.DebugDesc { Size = (uint)sizeof(SceneViews.DebugDesc), Mode = next.Mode, Flags = next.Flags, Texture = next.Texture };
                SceneViews.SetDebug(view, &desc);
            }
            if (next.Feature != sent.Feature || next.Filter != sent.Filter || next.View != sent.View)
                SceneViews.SetStage(view, next.Feature, next.Filter);
            sent = next;
        }

        private void UpdateSplitView(int width, int height, SceneViews.Camera* camera, uint flags)
        {
            if (!DebugView.Split)
            {
                DestroySplitView();
                return;
            }
            if (_splitView == 0)
            {
                _splitView = SceneViews.Create(width, height);
                (_splitWidth, _splitHeight) = (width, height);
                _splitSetup = 0;
                _sentSplitDebug = default;
            }
            else if (width != _splitWidth || height != _splitHeight)
            {
                SceneViews.Resize(_splitView, width, height);
                (_splitWidth, _splitHeight) = (width, height);
            }
            if (_splitView == 0)
                return;
            SceneViews.SetCamera(_splitView, camera);
            SceneViews.SetProjection(_splitView, CameraOrthographicSize);
            SceneViews.SetFlags(_splitView, flags);
            if (_splitSetup != _splitView || _splitDirty)
            {
                SceneViews.SetTexture(_splitView, _texture, _textureMode);
                fixed (SceneViews.Draw* draws = _draws)
                    SceneViews.SetDraws(_splitView, draws, (uint)_draws.Length);
                _splitSetup = _splitView;
                _splitDirty = false;
            }
            SendDebug(_splitView, DebugView.B, 0, ref _sentSplitDebug);
        }

        private void DestroySplitView()
        {
            if (_splitView != 0)
                SceneViews.Destroy(_splitView);
            _splitView = 0;
            _sentSplitDebug = default;
        }

        // The B side right of the split line, with the line's drag handle.
        private void DrawSplit(Rect rect)
        {
            if (!DebugView.Split || _splitView == 0 || rect.Width < 16.0f)
                return;
            Painter draw = Gui.Draw;
            float position = Math.Clamp(DebugView.SplitPosition, 0.0f, 1.0f);
            float x = MathF.Round(rect.min.x + rect.Width * position);
            draw.ExternalImage(_splitView, new Rect(new Vector2(x, rect.min.y), rect.max), new Vector2(position, 0.0f), new Vector2(1.0f, 1.0f), new Color32(255, 255, 255, 255));
            draw.Line(new Vector2(x, rect.min.y), new Vector2(x, rect.max.y), new Color32(255, 255, 255, 200), 1.5f);
            Rect handle = Rect.FromXYWH(x - 7.0f, rect.min.y + rect.Height * 0.5f - 18.0f, 14.0f, 36.0f);
            Result hit = Gui.HitArea("##split_handle", handle);
            Gui.Tooltip("Drag to move the A/B split");
            bool active = (hit & Result.Active) != 0;
            draw.RectFilled(handle, active || hit.Hovered() ? Style.Color(StyleColor.Accent) : new Color32(230, 232, 236, 230), 4.0f);
            if (active)
                DebugView.SplitPosition = Math.Clamp((Gui.MousePosition.x - rect.min.x) / rect.Width, 0.02f, 0.98f);
            ViewDebug.DrawChip(draw, new Vector2(rect.min.x + 8.0f, rect.min.y + 8.0f), "A: " + DebugView.A.Describe(), false);
            ViewDebug.DrawChip(draw, new Vector2(rect.max.x - 40.0f, rect.min.y + 8.0f), "B: " + DebugView.B.Describe(), true);
        }

        // The view options button (debug view, features, histogram, split), the mode chip and the histogram.
        private bool _openDebugPopup;

        private void DrawDebugOverlay(Rect rect)
        {
            if (rect.Width < 120.0f || rect.Height < 80.0f || SceneViews.HasRenderer() == 0)
                return;
            Painter draw = Gui.Draw;
            if (DebugView.Density)
                _density.Draw(draw, rect, rect.max.y - (DebugView.Histogram ? 112.0f : 8.0f), rect.max.y - OverlayBottom, ClickSelects, (_state.Flags & SceneViewFlags.Hovered) != 0);
            Rect button = Rect.FromXYWH(rect.max.x - 32.0f, rect.min.y + 6.0f, 26.0f, 24.0f);
            if (ToggleButton.Draw(draw, "##view_debug", button, Icon.View, null, null, null,
                "Debug view, render features, luminance histogram, density analysis and A/B split", DebugView.Active, true, ToggleDot.None).Clicked() || _openDebugPopup)
                Gui.OpenPopup("##view_debug_popup");
            _openDebugPopup = false;
            using (var popup = Gui.Popup("##view_debug_popup", new Vector2(MathF.Max(rect.max.x - ViewDebug.PopupWidth - 6.0f, rect.min.x), button.max.y + 4.0f), new Vector2(ViewDebug.PopupWidth, 0.0f)))
            {
                if (popup.IsOpen)
                    ViewDebug.DrawOptions(DebugView);
            }
            if (!DebugView.Split && !DebugView.A.IsDefault)
                ViewDebug.DrawChip(draw, new Vector2(rect.min.x + 8.0f, rect.min.y + 8.0f), DebugView.A.Describe(), false);
            if (DebugView.Histogram)
            {
                float width = Math.Min(300.0f, rect.Width - 16.0f);
                ViewDebug.DrawHistogram(draw, Rect.FromXYWH(rect.min.x + 8.0f, rect.max.y - 104.0f, width, 96.0f), _histogram, _histogramValid);
            }
        }

        // XG_UI_TEST_VIEW_DEBUG=scene|game[:mode=<ViewDebugMode>][:histogram][:density|density=neighbours][:nogrid][:solo|without|before|after=<feature key>]
        // [:split=<ViewDebugMode>][:bsolo|bwithout|bbefore|bafter=<feature key>][:at=<0..1>][:popup]: applies at frame 60,
        // opens the options popup at 200 (popup) and logs the view's settings and histogram at 240.
        public static void Test(string spec, int frame)
        {
            if (frame == 200 && frame != _testLast && spec.Split(':').Contains("popup"))
            {
                _testLast = frame;
                RenderViewPanel? target = spec.StartsWith("game", StringComparison.Ordinal)
                    ? ImUI.RegisteredPanels.OfType<GamePanel>().FirstOrDefault() : ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault();
                if (target is not null)
                    target._openDebugPopup = true;
                return;
            }
            if (frame == _testLast || (frame != 60 && frame != 240))
                return;
            _testLast = frame;
            string[] options = spec.Split(':');
            string? Option(string name) => options.FirstOrDefault(o => o.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
            RenderViewPanel? panel = options[0] == "game"
                ? ImUI.RegisteredPanels.OfType<GamePanel>().FirstOrDefault() : ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault();
            if (panel is null)
                return;
            ViewDebugOptions debug = panel.DebugView;
            if (frame == 60)
            {
                panel.Focus();
                if (Option("mode") is { } mode && Enum.TryParse(mode, true, out ViewDebugMode parsed))
                    debug.A.Mode = parsed;
                debug.Histogram = options.Contains("histogram");
                debug.Grid = !options.Contains("nogrid");
                debug.Density = options.Contains("density") || Option("density") is not null;
                debug.DensityReference = Option("density") == "neighbours" ? DensityReference.Neighbours : DensityReference.Target;
                List<RenderFeatureInstanceInfo> features = RenderFeatures.GetInstances();
                void Pick(ViewDebugSide side, string prefix)
                {
                    foreach (ViewFeatureFilter filter in new[] { ViewFeatureFilter.Solo, ViewFeatureFilter.Without, ViewFeatureFilter.Before, ViewFeatureFilter.After })
                    {
                        if (Option(prefix + filter.ToString().ToLowerInvariant()) is not { } key)
                            continue;
                        RenderFeatureInstanceInfo? info = features.FirstOrDefault(f => f.Key == key && f.State == RenderFeatureState.Enabled)
                            ?? features.FirstOrDefault(f => f.Key == key);
                        if (info is null)
                        {
                            Debug.LogWarning($"[Debug] View debug: no render feature {key}");
                            continue;
                        }
                        side.Filter = filter;
                        side.Feature = info.Handle;
                        side.FeatureName = info.Name.Length > 0 ? info.Name : info.Key;
                    }
                }
                Pick(debug.A, string.Empty);
                if (Option("split") is { } split)
                {
                    debug.Split = true;
                    debug.B.Filter = ViewFeatureFilter.All;
                    debug.B.Mode = Enum.TryParse(split, true, out ViewDebugMode splitMode) ? splitMode : ViewDebugMode.None;
                    Pick(debug.B, "b");
                    if (Option("at") is { } at && float.TryParse(at, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float position))
                        debug.SplitPosition = position;
                }
                return;
            }
            string histogram = "off";
            if (debug.Histogram)
            {
                SceneViews.Histogram h = panel._histogram;
                int filled = 0;
                for (int i = 0; i < SceneViews.HistogramBins; ++i)
                    filled += h.Bins[i] != 0 ? 1 : 0;
                histogram = panel._histogramValid ? $"{h.Samples} samples in {filled} bins, average {h.AverageEV:0.00} EV, adapted {h.AdaptationEV:0.00} EV (frame {h.Frame})" : "not read yet";
            }
            if (debug.Density)
                Debug.Log($"[Debug] Density {panel.Title}: {panel._density.Describe()}");
            Debug.Log($"[Debug] View debug {panel.Title}: view {panel.ViewId} A {panel.DebugView.A.Describe()}, histogram {histogram}, "
                + $"split {(debug.Split ? $"view {panel._splitView} at {debug.SplitPosition:0.00} B {debug.B.Describe()}" : "off")}");
        }

        private static Rect ViewportRect(Vector4 viewport, Vector2 size)
        {
            float x = Math.Clamp(viewport.x, 0.0f, 1.0f) * size.x;
            float y = Math.Clamp(viewport.y, 0.0f, 1.0f) * size.y;
            float w = MathF.Max(Math.Clamp(viewport.z, 0.0f, 1.0f) * size.x, 8.0f);
            float h = MathF.Max(Math.Clamp(viewport.w, 0.0f, 1.0f) * size.y, 8.0f);
            return Rect.FromXYWH(x, y, MathF.Min(w, size.x - x), MathF.Min(h, size.y - y));
        }

        private void DrawPicture(Vector4 viewport)
        {
            Vector2 size = Gui.AvailableSize;
            using var canvas = Gui.Canvas("##picture", size);
            canvas.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), new Color32(0, 0, 0, 255));
            Rect rect = ViewportRect(viewport, size);
            if (_view != 0)
                canvas.Draw.ExternalImage(_view, rect);
            _state.PixelSize = rect.Size;
            _state.MousePosition = Gui.MousePosition;
            _state.DragLeft = _state.DragRight = _state.DragMiddle = default;
            _state.Wheel = 0.0f;
            _state.Flags = SceneViewFlags.None;
            ViewRect = rect;
            OnPicture(rect);
        }

        // The view inside a part of the panel; the rest is a dark letterbox.
        private void DrawViewport(Vector4 viewport)
        {
            Vector2 size = Gui.AvailableSize;
            using var canvas = Gui.Canvas("##viewport_area", size);
            canvas.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), new Color32(14, 15, 17, 255));
            Rect rect = ViewportRect(viewport, size);
            using var region = Gui.Region("##viewport", rect, out _);
            if (!region.IsOpen)
                return;
            Gui.SceneView("##render_view", ref _state, "No 3D renderer (RendererModule is empty)", rect.Size);
            Rect viewRect = Gui.ItemRect;
            ViewRect = viewRect;
            DrawSplit(viewRect);
            DrawOverlay(viewRect);
            DrawDebugOverlay(viewRect);
        }

        protected override void OnDestroy()
        {
            DestroySplitView();
            if (_view != 0)
                SceneViews.Destroy(_view);
            _view = 0;
            if (_densityGrid.Value != 0)
                _densityGrid.Dispose();
            _densityGrid = default;
        }
    }
}
