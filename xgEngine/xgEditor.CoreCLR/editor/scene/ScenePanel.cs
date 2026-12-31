// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Scene view: a render view with an orbit camera. Right-drag orbits, middle-drag pans, the wheel zooms; Alt+left
    // orbits, Alt+right zooms and Alt+middle pans. Holding the right button with W/A/S/D (Q/E down/up, Shift faster) flies:
    // the mouse looks around and the wheel changes the fly speed. A short right click that did none of these opens the
    // context menu of the actor under it, or of the scene. The axis widget's knobs snap to the six axis views, and
    // SceneNavigationCommands frame the selection and pick views (animated). Isometric switches to an orthographic
    // projection (half height = distance x tan(fov / 2), so the pivot keeps its size), from the projection button (a cube symbol) under
    // the axis widget or the Isometric toggle. The left button and the wheel go to the
    // active tool first, through Tools.DispatchPointer; Tools.DrawScene draws its overlay.
    [PanelTool("Scene", Icon = "SceneGrid", Unique = true, Priority = 1, Tooltip = "Edit the scene")]
    public sealed class ScenePanel : RenderViewPanel, IPanelTool, IPersistentPanel
    {
        private const float DragThreshold = 4.0f;
        // Holding the right button longer than this is the start of flying, not a click.
        private const float RightClickSeconds = 0.5f;
        private const float MaxPitch = 1.56f;
        private const float AnimationSeconds = 0.25f;
        private const float FastMultiplier = 3.0f;
        private const float OrthographicBack = 250.0f;
        private static readonly float IsometricPitch = MathF.Atan(1.0f / MathF.Sqrt(2.0f));

        private readonly SceneViewContext _context = new();
        private Vector3 _pivot = new(0.0f, 0.5f, 0.0f);
        private float _yaw = -1.2f;
        private float _pitch = 0.3f;
        private float _distance = 5.0f;
        private readonly GizmoTest? _test = GizmoTest.Create();
        private bool _leftDown;
        private bool _hovered;
        private bool _dragging;
        private Vector2 _pressPosition;
        private Vector2 _lastPosition;
        private bool _altLeft;
        private readonly ContextMenuHost _contextMenu = new("##scene_context_menu");
        private bool _rightDown;
        private bool _rightClick;
        private float _rightSeconds;
        private Vector2 _rightDrag;
        private Vector2 _rightPress;
        private bool _flying;
        private float _flySpeed = 5.0f;
        private long _lastTicks;
        private bool _animating;
        private float _animTime;
        private (Vector3 Pivot, float Yaw, float Pitch, float Distance) _animFrom;
        private (Vector3 Pivot, float Yaw, float Pitch, float Distance) _animTo;
        private int _testFrame;
        private static readonly string? _navHook = Environment.GetEnvironmentVariable("XG_UI_TEST_SCENE_NAV");

        // True while a Scene view uses the mouse to move the camera (right button, Alt+drag, fly), so keyboard shortcuts
        // stay away from W/A/S/D/Q/E.
        public static bool Navigating { get; private set; }

        public bool IsFlying => _flying;
        public bool Orthographic { get; private set; }
        public float FlySpeed => _flySpeed;

        // The editor's eye: orbit angles (radians) and distance around the pivot.
        public void SetEye(float yaw, float pitch, float distance)
        {
            _yaw = yaw;
            _pitch = Math.Clamp(pitch, -MaxPitch, MaxPitch);
            _distance = Math.Clamp(distance, 0.5f, 200.0f);
        }

        // Puts the camera at a position, looking where it looked.
        public void LookAround(Vector3 eye)
        {
            Vector3 offset = EyeOffset(_yaw, _pitch, _distance);
            _pivot = new Vector3(eye.x - offset.x, eye.y - offset.y, eye.z - offset.z);
            UpdateCamera();
        }

        public System.Text.Json.Nodes.JsonObject? SaveState()
        {
            System.Text.Json.Nodes.JsonObject state = new() { ["eye"] = new System.Text.Json.Nodes.JsonObject
            {
                ["pivot"] = new System.Text.Json.Nodes.JsonArray(MathF.Round(_pivot.x, 4), MathF.Round(_pivot.y, 4), MathF.Round(_pivot.z, 4)),
                ["yaw"] = MathF.Round(_yaw, 4),
                ["pitch"] = MathF.Round(_pitch, 4),
                ["distance"] = MathF.Round(_distance, 4),
                ["orthographic"] = Orthographic,
            } };
            DebugView.Save(state);
            return state;
        }

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            DebugView.Load(state);
            if (state["eye"] is not System.Text.Json.Nodes.JsonObject eye)
                return;
            if (eye["pivot"] is System.Text.Json.Nodes.JsonArray { Count: 3 } pivot)
                _pivot = new Vector3((float)pivot[0]!.GetValue<double>(), (float)pivot[1]!.GetValue<double>(), (float)pivot[2]!.GetValue<double>());
            SetEye(LayoutState.Number(eye, "yaw", _yaw), LayoutState.Number(eye, "pitch", _pitch), LayoutState.Number(eye, "distance", _distance));
            Orthographic = LayoutState.Flag(eye, "orthographic", false);
            UpdateCamera();
        }

        public override string Title => "Scene";
        public override string? MenuPath => "General/Scene";
        public override Icon PanelIcon => Icon.SceneGrid;
        protected override uint ViewFlags => (ActorEditorState.ShowHidden ? 0u : SceneViews.FlagHideEditorHidden) | (MoodMap.LivePreview ? 0u : SceneViews.FlagNoMoodZones);

        public int InstanceIndex { get; set; }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        protected override void UpdateView()
        {
            ref readonly SceneViewState view = ref View;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            float dt = _lastTicks == 0 ? 0.0f : MathF.Min((float)((now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency), 0.1f);
            _lastTicks = now;

            float wheel = view.Wheel;
            bool leftDown = (view.Flags & SceneViewFlags.LeftDown) != 0;
            bool rightDown = (view.Flags & SceneViewFlags.RightDown) != 0;
            bool middleDown = (view.Flags & SceneViewFlags.MiddleDown) != 0;
            bool alt = (Gui.KeyModifiers & KeyModifiers.Alt) != 0;
            if (leftDown && !_leftDown && alt)
                _altLeft = true;
            else if (!leftDown)
                _altLeft = false;
            UpdateFly(rightDown, dt, ref wheel);
            bool rightClicked = UpdateRightClick(view, dt, alt, out Vector2 rightDrag);
            ApplyCameraDrag(view, alt, rightDrag);
            Navigating = rightDown || middleDown || _altLeft || _flying;
            Animate(dt);
            RunTestHook();
            UpdateCamera();

            Tools? tools = Subsystem.Get<Tools>();
            if (tools is not null)
            {
                FillContext(view);
                bool assetDrop = SceneAssetDrop.Update(this, _context);
                if (!assetDrop && DispatchPointer(tools, view, _altLeft))
                    wheel = 0.0f;
                Painter draw = Gui.Draw;
                draw.PushClip(_context.ViewRect);
                DrawSelection(draw);
                tools.DrawScene(_context);
                NavigationOverlay.DrawScene(draw, _context);
                NavigationHandles.Draw(_context);
                AudioPortalHandles.Draw(_context);
                SceneAssetDrop.Draw(this, draw, _context);
                ActorPing.DrawScene(draw, _context.Projector(_context.ViewRect), _context.ViewRect);
                MoodZoneOverlay.Draw(draw, _context);
                DrawFlyChip(draw);
                draw.PopClip();
                if (rightClicked)
                    OpenContextMenu();
                _contextMenu.OnGUI();
            }
            if (wheel != 0.0f)
            {
                _animating = false;
                _distance = Math.Clamp(_distance * MathF.Pow(0.9f, wheel), 0.5f, 200.0f);
                UpdateCamera();
            }
        }

        private void DrawSelection(Painter draw)
        {
            if (SceneViews.HasRenderer() == 0)
                return;
            GizmoPainter paint = new(draw, _context.Projector(_context.ViewRect));
            foreach (WorldBox box in SelectionBoxes.Current)
                paint.BoxOutline(box, GizmoPainter.Outline);
            int end = paint.AxisWidget(_context.ViewRect);
            if (end >= 0)
                LookFromAxis(end);
            DrawProjectionLabel(draw);
        }

        private void DrawProjectionLabel(Painter draw)
        {
            const float size = 22.0f;
            Vector2 origin = GizmoPainter.AxisWidgetOrigin(_context.ViewRect);
            Rect rect = Rect.FromXYWH(MathF.Round(origin.x - size * 0.5f), origin.y + 42.0f, size, size);
            Result hit = Gui.HitArea("##projection", rect);
            Gui.Tooltip(Orthographic ? "Isometric (orthographic). Click for perspective" : "Perspective. Click for isometric (orthographic)");
            bool hot = hit.Hovered();
            draw.RectFilled(rect, hot ? new Color32(48, 50, 56, 230) : new Color32(16, 17, 20, 150), 3.0f);
            Color32 color = Orthographic ? GizmoPainter.Hot : GizmoPainter.Neutral;
            Vector2 c = new(rect.min.x + size * 0.5f, rect.min.y + size * 0.5f);
            if (Orthographic)
                DrawIsometricCube(draw, c, 7.0f, color);
            else
                DrawPerspectiveCube(draw, c, color);
            if (hit.Clicked())
                SetOrthographic(!Orthographic);
        }

        private static void DrawIsometricCube(Painter draw, Vector2 c, float r, Color32 color)
        {
            float w = r * 0.866f;
            Span<Vector2> hexagon = stackalloc Vector2[]
            {
                new(c.x, c.y - r), new(c.x + w, c.y - r * 0.5f), new(c.x + w, c.y + r * 0.5f),
                new(c.x, c.y + r), new(c.x - w, c.y + r * 0.5f), new(c.x - w, c.y - r * 0.5f),
            };
            draw.Polyline(hexagon, color, true, 1.5f);
            draw.Line(c, hexagon[1], color, 1.5f);
            draw.Line(c, hexagon[3], color, 1.5f);
            draw.Line(c, hexagon[5], color, 1.5f);
        }

        private static void DrawPerspectiveCube(Painter draw, Vector2 c, Color32 color)
        {
            Span<Vector2> front = stackalloc Vector2[]
            {
                new(c.x - 7.0f, c.y - 3.0f), new(c.x + 3.0f, c.y - 3.0f), new(c.x + 3.0f, c.y + 7.0f), new(c.x - 7.0f, c.y + 7.0f),
            };
            Span<Vector2> back = stackalloc Vector2[]
            {
                new(c.x - 2.0f, c.y - 7.0f), new(c.x + 6.0f, c.y - 7.0f), new(c.x + 6.0f, c.y + 1.0f), new(c.x - 2.0f, c.y + 1.0f),
            };
            Color32 dim = GizmoPainter.Fade(color, 0.55f);
            draw.Polyline(back, dim, true, 1.0f);
            for (int i = 0; i < 4; i++)
                draw.Line(front[i], back[i], i == 3 ? dim : color, 1.0f);
            draw.Polyline(front, color, true, 1.5f);
        }

        // Switches between perspective and orthographic. Turning orthographic on from a free angle also turns the view to
        // the nearest isometric angle (45 degrees around, 35.26 degrees down); an axis view stays as it is.
        public void SetOrthographic(bool on)
        {
            if (on == Orthographic)
                return;
            Orthographic = on;
            if (on && !OnAxisView())
            {
                float quarter = MathF.PI * 0.5f;
                float yaw = MathF.Floor(_yaw / quarter) * quarter + quarter * 0.5f;
                AnimateTo(_pivot, yaw, _pitch < 0.0f ? -IsometricPitch : IsometricPitch, _distance);
            }
            UpdateCamera();
            Subsystem.Get<Tools>()?.Invalidate();
            Debug.Log($"[Scene] Projection {(on ? "isometric" : "perspective")}");
        }

        private bool OnAxisView()
        {
            float quarter = MathF.PI * 0.5f;
            float yawOff = MathF.Abs(_yaw / quarter - MathF.Round(_yaw / quarter));
            return MathF.Abs(_pitch) > MaxPitch - 0.01f || (MathF.Abs(_pitch) < 0.01f && yawOff < 0.01f);
        }

        private void DrawFlyChip(Painter draw)
        {
            if (!_flying)
                return;
            string text = $"Fly speed {_flySpeed:0.0}  (wheel changes it, Shift is faster)";
            Vector2 size = Gui.MeasureText(text);
            Rect chip = Rect.FromXYWH(_context.ViewRect.min.x + 8.0f, _context.ViewRect.max.y - size.y - 14.0f, size.x + 14.0f, size.y + 6.0f);
            draw.RectFilled(chip, new Color32(16, 17, 20, 220), 2.0f);
            draw.Text(new Vector2(chip.min.x + 7.0f, chip.min.y + 3.0f), GizmoPainter.Hot, text);
        }

        // ------------------------------------------------------------
        // Views and framing
        // ------------------------------------------------------------
        public enum AxisView { Front, Back, Left, Right, Top, Bottom }

        public void LookFrom(AxisView view)
        {
            (float yaw, float pitch) = view switch
            {
                AxisView.Front => (0.0f, 0.0f),
                AxisView.Back => (MathF.PI, 0.0f),
                AxisView.Right => (MathF.PI * 0.5f, 0.0f),
                AxisView.Left => (-MathF.PI * 0.5f, 0.0f),
                AxisView.Top => (0.0f, MaxPitch),
                _ => (0.0f, -MaxPitch),
            };
            AnimateTo(_pivot, yaw, pitch, _distance);
            Debug.Log($"[Scene] View {view}");
        }

        // An axis widget end (axis * 2, + 1 for negative).
        public void LookFromAxis(int end) => LookFrom(end switch
        {
            0 => AxisView.Right,
            1 => AxisView.Left,
            2 => AxisView.Top,
            3 => AxisView.Bottom,
            4 => AxisView.Back,
            _ => AxisView.Front,
        });

        // Moves the pivot to the selection's bounds and backs off until they fit. False when nothing selected has bounds.
        public bool FrameSelection()
        {
            WorldBounds? all = null;
            foreach (WorldBox box in SelectionBoxes.Current)
                all = all?.Union(box.Bounds) ?? box.Bounds;
            if (all is null)
                foreach (ActorID actor in SceneManager.SelectedActorsAndGroupMembers())
                    if (Transform.Exists(actor))
                    {
                        Vector3 position = Transform.Of(actor).Position;
                        all = all?.Union(new WorldBounds(position, position)) ?? new WorldBounds(position, position);
                    }
            if (all is not WorldBounds bounds)
                return false;
            FrameBounds(bounds, "Frame Selected");
            return true;
        }

        // Moves the view to actors (with their children) without selecting them. False when they have no bounds or position.
        public bool FrameActors(IReadOnlyList<ActorID> actors, string label)
        {
            if (ActorPing.BoundsOf(actors) is not WorldBounds bounds)
                return false;
            FrameBounds(bounds, $"Focus {label}");
            return true;
        }

        private void FrameBounds(WorldBounds bounds, string what)
        {
            Vector3 size = bounds.Size;
            float radius = MathF.Max(0.5f * MathF.Sqrt(size.x * size.x + size.y * size.y + size.z * size.z), 0.25f);
            float distance = Math.Clamp(radius / MathF.Sin(CameraFovY * 0.5f) * 1.1f, 0.5f, 200.0f);
            AnimateTo(bounds.Center, _yaw, _pitch, distance);
            Debug.Log($"[Scene] {what} at {bounds.Center.x:0.###}, {bounds.Center.y:0.###}, {bounds.Center.z:0.###} distance {distance:0.###}");
        }

        private void AnimateTo(Vector3 pivot, float yaw, float pitch, float distance)
        {
            float turn = yaw - _yaw;
            turn -= MathF.Round(turn / (2.0f * MathF.PI)) * 2.0f * MathF.PI;
            _animFrom = (_pivot, _yaw, _pitch, _distance);
            _animTo = (pivot, _yaw + turn, Math.Clamp(pitch, -MaxPitch, MaxPitch), distance);
            _animTime = 0.0f;
            _animating = true;
        }

        private void Animate(float dt)
        {
            if (!_animating)
                return;
            _animTime += dt;
            float t = UIAnimation.Enabled ? MathF.Min(_animTime / AnimationSeconds, 1.0f) : 1.0f;
            float s = 1.0f - (1.0f - t) * (1.0f - t) * (1.0f - t);
            _pivot = Vector3.Lerp(_animFrom.Pivot, _animTo.Pivot, s);
            _yaw = _animFrom.Yaw + (_animTo.Yaw - _animFrom.Yaw) * s;
            _pitch = _animFrom.Pitch + (_animTo.Pitch - _animFrom.Pitch) * s;
            _distance = _animFrom.Distance + (_animTo.Distance - _animFrom.Distance) * s;
            if (t >= 1.0f)
                _animating = false;
        }

        // ------------------------------------------------------------
        // Fly
        // ------------------------------------------------------------
        private static readonly Key[] FlyKeys = [Key.W, Key.A, Key.S, Key.D, Key.Q, Key.E];

        private void UpdateFly(bool rightDown, float dt, ref float wheel)
        {
            if (!rightDown)
            {
                _flying = false;
                return;
            }
            if (!_flying && FlyKeys.Any(FlyKeyDown))
            {
                _flying = true;
                _animating = false;
            }
            if (!_flying)
                return;
            if (wheel != 0.0f)
            {
                _flySpeed = Math.Clamp(_flySpeed * MathF.Pow(1.2f, wheel), 0.1f, 200.0f);
                wheel = 0.0f;
            }
            float forward = (FlyKeyDown(Key.W) ? 1.0f : 0.0f) - (FlyKeyDown(Key.S) ? 1.0f : 0.0f);
            float right = (FlyKeyDown(Key.D) ? 1.0f : 0.0f) - (FlyKeyDown(Key.A) ? 1.0f : 0.0f);
            float up = (FlyKeyDown(Key.E) ? 1.0f : 0.0f) - (FlyKeyDown(Key.Q) ? 1.0f : 0.0f);
            if (forward == 0.0f && right == 0.0f && up == 0.0f)
                return;
            float speed = _flySpeed * dt * ((Gui.KeyModifiers & KeyModifiers.Shift) != 0 || _testFast ? FastMultiplier : 1.0f);
            if (Orthographic)
            {
                _distance = Math.Clamp(_distance - forward * speed, 0.5f, 200.0f);
                forward = 0.0f;
            }
            Vector3 look = -EyeOffset(_yaw, _pitch, 1.0f);
            (float sinYaw, float cosYaw) = (MathF.Sin(_yaw), MathF.Cos(_yaw));
            _pivot = new Vector3(
                _pivot.x + (look.x * forward + cosYaw * right) * speed,
                _pivot.y + (look.y * forward + up) * speed,
                _pivot.z + (look.z * forward + sinYaw * right) * speed);
        }

        // True when the right button was released as a click: not moved, held long, or used to fly, zoom or drag. While it can
        // still be a click the camera waits, and drag gets the whole movement once it can't.
        private bool UpdateRightClick(in SceneViewState view, float dt, bool alt, out Vector2 drag)
        {
            bool down = (view.Flags & SceneViewFlags.RightDown) != 0;
            bool others = (view.Flags & (SceneViewFlags.LeftDown | SceneViewFlags.MiddleDown)) != 0;
            bool clicked = _rightDown && !down && _rightClick && view.Hovered;
            if (down && !_rightDown)
            {
                _rightClick = true;
                _rightSeconds = 0.0f;
                _rightDrag = default;
                _rightPress = view.MousePosition;
            }
            _rightDown = down;
            drag = view.DragRight;
            if (!down || !_rightClick)
                return clicked;
            _rightSeconds += dt;
            _rightDrag = new Vector2(_rightDrag.x + drag.x, _rightDrag.y + drag.y);
            bool moved = _rightDrag.x * _rightDrag.x + _rightDrag.y * _rightDrag.y >= DragThreshold * DragThreshold;
            _rightClick = !(moved || others || alt || _flying || view.Wheel != 0.0f || _rightSeconds > RightClickSeconds);
            drag = _rightClick ? default : _rightDrag;
            return false;
        }

        // The Hierarchy's menu for the actor under the mouse (selected first when it isn't), or for the active scene.
        private void OpenContextMenu()
        {
            ActorID actor = SceneViews.HasRenderer() != 0 ? ScenePicking.ActorAt(_context, _rightPress) : ActorID.InvalidID;
            if (actor.Value != ActorID.InvalidID.Value)
            {
                if (!Selection.Contains(actor))
                    Selection.Set(actor);
                _contextMenu.Open(new ContextMenuContext(SceneContextMenu.ItemSource, [actor], this));
                return;
            }
            object[] scene = SceneManager.Active is { } active ? [active] : [];
            _contextMenu.Open(new ContextMenuContext(SceneContextMenu.BackgroundSource, scene, this));
        }

        private bool FlyKeyDown(Key key) => Gui.KeyDown(key) || (_testKeys is not null && _testKeys.Contains(key));

        private static Vector3 EyeOffset(float yaw, float pitch, float distance)
        {
            float cosPitch = MathF.Cos(pitch);
            return new Vector3(distance * cosPitch * MathF.Sin(yaw), distance * MathF.Sin(pitch), -distance * cosPitch * MathF.Cos(yaw));
        }

        protected override void DrawOverlay(Rect rect) => CameraGizmos.Draw(rect, CameraEye, CameraTarget, CameraUp, CameraFovY, CameraOrthographicSize);

        private void ApplyCameraDrag(in SceneViewState view, bool alt, Vector2 rightDrag)
        {
            Vector2 orbit = _altLeft ? view.DragLeft : alt ? default : rightDrag;
            if (orbit.x != 0.0f || orbit.y != 0.0f)
            {
                _animating = false;
                Vector3 eye = _pivot + EyeOffset(_yaw, _pitch, _distance);
                _yaw -= orbit.x * 0.01f;
                _pitch = Math.Clamp(_pitch + orbit.y * 0.01f, -MaxPitch, MaxPitch);
                if (_flying)
                    _pivot = eye - EyeOffset(_yaw, _pitch, _distance);
            }
            if (alt && !_altLeft && (rightDrag.x != 0.0f || rightDrag.y != 0.0f))
            {
                _animating = false;
                _distance = Math.Clamp(_distance * MathF.Pow(0.99f, rightDrag.x - rightDrag.y), 0.5f, 200.0f);
            }
            if (view.DragMiddle.x == 0.0f && view.DragMiddle.y == 0.0f)
                return;
            _animating = false;
            (float sinYaw, float cosYaw) = (MathF.Sin(_yaw), MathF.Cos(_yaw));
            (float sinPitch, float cosPitch) = (MathF.Sin(_pitch), MathF.Cos(_pitch));
            float scale = _distance * 0.002f;
            float dx = -view.DragMiddle.x * scale;
            float dy = view.DragMiddle.y * scale;
            _pivot = new Vector3(
                _pivot.x + cosYaw * dx - sinPitch * sinYaw * dy,
                _pivot.y + cosPitch * dy,
                _pivot.z + sinYaw * dx + sinPitch * cosYaw * dy);
        }

        private void UpdateCamera()
        {
            CameraTarget = _pivot;
            CameraEye = _pivot + EyeOffset(_yaw, _pitch, Orthographic ? OrthographicBack : _distance);
            CameraOrthographicSize = Orthographic ? _distance * MathF.Tan(CameraFovY * 0.5f) : 0.0f;
        }

        // XG_UI_TEST_SCENE_NAV=<step>[,<step>...]: one step every 40 frames from frame 120, then logs the eye.
        // Steps: front|back|left|right|top|bottom, axis=<0-5>, frame, fly=<keys>[+shift] (holds the right button and
        // those keys for 30 frames).
        private HashSet<Key>? _testKeys;
        private bool _testFast;
        private bool _testFly;

        private void RunTestHook()
        {
            if (_navHook is null || InstanceIndex != 0)
                return;
            ++_testFrame;
            string[] steps = _navHook.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (_testFly && (_testFrame - 120) % 40 == 30)
            {
                _testFly = false;
                _testKeys = null;
                _testFast = false;
                _flying = false;
                LogEye("after fly");
            }
            if (_testFly)
            {
                float unused = 0.0f;
                UpdateFly(true, 1.0f / 60.0f, ref unused);
            }
            if (_testFrame < 120 || (_testFrame - 120) % 40 != 0)
            {
                if (_testFrame >= 120 && (_testFrame - 120) % 40 == 20 && (_testFrame - 120) / 40 < steps.Length)
                    LogEye(steps[(_testFrame - 120) / 40]);
                return;
            }
            int index = (_testFrame - 120) / 40;
            if (index >= steps.Length)
                return;
            string step = steps[index];
            if (Enum.TryParse(step, true, out AxisView axisView))
                LookFrom(axisView);
            else if (step.StartsWith("axis=", StringComparison.Ordinal) && int.TryParse(step[5..], out int end))
                LookFromAxis(end);
            else if (step is "iso" or "persp")
                SetOrthographic(step == "iso");
            else if (step.StartsWith("pick=", StringComparison.Ordinal))
            {
                string[] uv = step[5..].Split(':');
                Vector2 at = new(float.Parse(uv[0], System.Globalization.CultureInfo.InvariantCulture) * _context.ViewRect.Width,
                    float.Parse(uv[1], System.Globalization.CultureInfo.InvariantCulture) * _context.ViewRect.Height);
                ActorID hit = ScenePicking.ActorAt(_context, at);
                Debug.Log($"[Scene] Pick {step[5..]} ({(Orthographic ? "isometric" : "perspective")}): {(hit == ActorID.InvalidID ? "nothing" : ActorTree.GetName(hit))}");
            }
            else if (step == "frame")
                Debug.Log($"[Scene] Frame Selected: {FrameSelection()}");
            else if (step.StartsWith("fly=", StringComparison.Ordinal))
            {
                string keys = step[4..];
                _testFast = keys.EndsWith("+shift", StringComparison.OrdinalIgnoreCase);
                if (_testFast)
                    keys = keys[..^6];
                _testKeys = keys.Select(c => KeyNames.TryParse(c.ToString(), out Key k) ? k : Key.None).Where(k => k != Key.None).ToHashSet();
                LogEye("before fly");
                _testFly = true;
            }
        }

        private void LogEye(string what)
        {
            Vector3 eye = _pivot + EyeOffset(_yaw, _pitch, _distance);
            Debug.Log($"[Scene] Eye {what}: eye {eye.x:0.##}, {eye.y:0.##}, {eye.z:0.##} pivot {_pivot.x:0.##}, {_pivot.y:0.##}, {_pivot.z:0.##} yaw {_yaw:0.###} pitch {_pitch:0.###} distance {_distance:0.##}");
        }

        private void FillContext(in SceneViewState view)
        {
            _context.ViewRect = ViewRect;
            _context.PixelSize = view.PixelSize;
            _context.CameraPosition = CameraEye;
            _context.CameraTarget = CameraTarget;
            _context.CameraUp = CameraUp;
            _context.FovY = CameraFovY;
            _context.OrthographicSize = CameraOrthographicSize;
            _context.NearZ = CameraNearZ;
            _context.FarZ = CameraFarZ;
        }

        // Returns true when the active tool used the wheel.
        private bool DispatchPointer(Tools tools, in SceneViewState view, bool cameraOwnsLeft)
        {
            Vector2 position = view.MousePosition;
            bool down = (view.Flags & SceneViewFlags.LeftDown) != 0 && !cameraOwnsLeft;
            bool hovered = view.Hovered;
            _test?.Override(_context, ref position, ref down, ref hovered);
            if ((AudioPortalHandles.Update(_context, position, down, hovered) | NavigationHandles.Update(_context, position, down, hovered)) && !_leftDown)
                down = hovered = false;
            Vector2 delta = new(position.x - _lastPosition.x, position.y - _lastPosition.y);
            bool moved = delta.x != 0.0f || delta.y != 0.0f;
            _lastPosition = position;

            if (_hovered && !hovered && !down)
                (tools.ActiveTool as TransformTool)?.PointerLeft();
            _hovered = hovered;
            if (moved && (hovered || _leftDown))
                Send(tools, PointerEventType.Move, position, delta);
            if (down && !_leftDown)
            {
                _pressPosition = position;
                Send(tools, PointerEventType.Down, position, delta);
            }
            else if (down)
            {
                float fromPressX = position.x - _pressPosition.x;
                float fromPressY = position.y - _pressPosition.y;
                if (!_dragging && fromPressX * fromPressX + fromPressY * fromPressY >= DragThreshold * DragThreshold)
                {
                    _dragging = true;
                    Send(tools, PointerEventType.BeginDrag, position, delta);
                }
                else if (_dragging && moved)
                {
                    Send(tools, PointerEventType.Drag, position, delta);
                }
            }
            else if (_leftDown)
            {
                Send(tools, PointerEventType.Up, position, delta);
                bool used = Send(tools, _dragging ? PointerEventType.EndDrag : PointerEventType.Click, position, delta);
                if (!_dragging && !used && SceneViews.HasRenderer() != 0)
                    ScenePicking.Pick(_context, position);
                (tools.ActiveTool as TransformTool)?.PointerReleased();
                _dragging = false;
            }
            _leftDown = down;

            return view.Wheel != 0.0f && Send(tools, PointerEventType.Scroll, position, delta, view.Wheel);
        }

        private bool Send(Tools tools, PointerEventType type, Vector2 position, Vector2 delta, float scroll = 0.0f)
        {
            PointerEventData data = new(_context)
            {
                Position = position,
                Delta = delta,
                Button = PointerButton.Left,
                ClickCount = type == PointerEventType.Click ? 1 : 0,
                Scroll = scroll,
            };
            tools.DispatchPointer(type, data);
            return data.Used;
        }
    }
}
