// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // view_capture: renders the scene into a view of its own and returns it as a PNG. It reads no panel.
    internal static unsafe partial class ViewCaptureCommands
    {
        private const int MinSize = 64;
        private const int MaxSize = 1600;
        private const int MaxAtOnce = 2;
        private const int MaxImage = 3500000;
        private const int SettleUpdates = 3;
        private const float DefaultFov = 45.0f;
        private const uint HideTestScene = 1;
        private const uint HideSceneDraws = 2;
        private const uint HideEditorHidden = 4;

        private static int _active;

        // Mirrors xg::RenderViewCamera (xgCore/public/xgRenderer.h).
        [StructLayout(LayoutKind.Explicit, Size = 80)]
        private struct ViewCamera
        {
            [FieldOffset(0)] public Vector3 Eye;
            [FieldOffset(16)] public Vector3 Target;
            [FieldOffset(32)] public Vector3 Up;
            [FieldOffset(48)] public float FovY;
            [FieldOffset(52)] public float NearZ;
            [FieldOffset(56)] public float FarZ;
            [FieldOffset(64)] public Color ClearColor;
        }

        private struct Pose
        {
            public ViewCamera Camera;
            public float Orthographic;
            public uint Flags;
            public string Shows;
        }

        public static void Register(CommandHost host)
        {
            _active = 0;
            host.Add(new MCPTool("view_capture",
                "Renders the scene and returns it as an image, also during play. Pick one: camera, actor, or position with target; with none of them the whole scene is framed. Editor-hidden actors show only through a camera. Overlays and gizmos aren't drawn. With ui it draws a UI Document instead, as the editor shows it, with preview values in its bindings.",
                CommandKind.Read, MCPTool.Arguments(
                    ("camera", "string", "Through a camera: main, or the id or sceneId of an actor with a Camera. Its viewport rect is ignored."),
                    ("actor", "string", "Frames this actor and its children: an actor id or sceneId."),
                    ("direction", "array", "Which way the view looks when framing, [x,y,z] (default from the upper front right). [0,-1,0] looks straight down."),
                    ("position", "array", "Where to look from, [x,y,z]."),
                    ("target", "array", "What to look at, [x,y,z]."),
                    ("fov", "number", "Vertical field of view in degrees, 10 to 120 (default 45). Not for a camera."),
                    ("ui", "string", "Draws this UI Document (.xui path or GUID) in place of the scene. With camera, actor or position it is drawn over the scene."),
                    ("theme", "string", "With ui: another UI Theme (.xuw) than the document's."),
                    ("state", "object", "With ui: elements to show in a state, {element id or name: Hover, Pressed, Focus, Checked, Disabled or a state of its own}."),
                    ("resolution", "array", "With ui: the screen size it is laid out for, [width, height] (default width and height)."),
                    ("width", "integer", "Pixels, 64 to 1600 (default 960)."),
                    ("height", "integer", "Pixels, 64 to 1600 (default 540).")),
                MCPWork (arguments) => new Capture(arguments)));
        }

        private sealed class Capture : MCPWork
        {
            private readonly MCPArguments _arguments;
            private readonly int _width;
            private readonly int _height;
            private ulong _view;
            private int _updates;
            private xg.ui.UIView? _ui;
            private xg.ui.UITheme? _theme;
            private readonly bool _alone;
            private readonly JsonObject? _layout;

            public Capture(MCPArguments arguments)
            {
                _arguments = arguments;
                _width = arguments.Range("width", 960, MinSize, MaxSize);
                _height = arguments.Range("height", 540, MinSize, MaxSize);
                if (XG_EditorHasSceneRenderer() == 0)
                    throw new MCPException("There is no 3D renderer, so nothing can be captured.");
                if (_active >= MaxAtOnce)
                    throw new MCPException("Other captures are still running. Try again when they have finished.");
                _alone = arguments.Text("ui") is not null && arguments.Text("camera") is null && arguments.Text("actor") is null && arguments.Node("position") is null;
                Pose pose = PoseNow();
                _view = XG_EditorCreateSceneView(_width, _height);
                if (_view == 0)
                    throw new MCPException("The renderer can't create another view.");
                _active++;
                Send(pose);
                try
                {
                    if (arguments.Text("ui") is string document)
                        _layout = OpenUI(document);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            private Pose PoseNow() => _alone
                ? Free(new Vector3(0.0f, 0.0f, 0.0f), new Vector3(0.0f, 0.0f, 1.0f), new Vector3(0.0f, 0.0f, 1.0f), 1.0f, 0.1f, 10.0f, "UI Document") with { Flags = HideTestScene | HideSceneDraws }
                : PoseOf(_arguments, (float)_width / _height);

            private JsonObject OpenUI(string text)
            {
                (string path, string guid) = SceneEditCommands.AssetGuid(text);
                if (!UIAssetFiles.IsDocument(path) || UIAssetReader.Document(guid) is not { } data)
                    throw new MCPException($"{path} isn't a UI Document that can be read.");
                _theme = UIAssetReader.ThemeOf(data);
                if (_arguments.Text("theme") is string wanted)
                {
                    (string themePath, string themeGuid) = SceneEditCommands.AssetGuid(wanted);
                    if (!UIAssetFiles.IsTheme(themePath) || UIAssetReader.Theme(themeGuid) is not { } themeData)
                        throw new MCPException($"{themePath} isn't a UI Theme.");
                    _theme = xg.ui.UITheme.Create(themeData, UIAssetReader.Theme);
                }
                float scale = 1.0f;
                if (_arguments.Node("resolution") is JsonArray { Count: 2 } size)
                {
                    float width = (float)SceneEditCommands.Finite(size[0], "resolution"), height = (float)SceneEditCommands.Finite(size[1], "resolution");
                    if (width < 1.0f || height < 1.0f)
                        throw new MCPException("resolution must be [width, height] of at least 1.");
                    if (MathF.Abs(width / height - (float)_width / _height) > 0.02f)
                        throw new MCPException($"resolution and the image need the same shape. Use a height of {MathF.Round(_width * height / width)} for a width of {_width}.");
                    scale = data.Scaling == xg.ui.UIScaling.FixedPixels ? _width / width : 1.0f;
                }
                _ui = xg.ui.UIView.Create(data, _theme, new xg.ui.UIViewOptions { Target = _view, Preview = true, Scale = scale, Find = UIAssetReader.Document });
                foreach ((string name, JsonNode? state) in _arguments.Node("state") as JsonObject ?? new JsonObject())
                {
                    xg.ui.UIElement element = _ui.FindById(name) ?? _ui.Find(name) ?? throw new MCPException($"the document has no element {SceneEditCommands.Plain(name, "an element")}.");
                    if (JSONRPC.Text(state) is not string shown || !_ui.ShowState(element, shown))
                        throw SceneEditCommands.Wrong(name, "the name of a state");
                }
                return new JsonObject { ["document"] = path };
            }

            public override CallResult? Poll()
            {
                Pose pose = PoseNow();
                if (++_updates < SettleUpdates)
                {
                    Send(pose);
                    return null;
                }
                byte[] pixels = new byte[_width * _height * 4];
                fixed (byte* p = pixels)
                    if (XG_EditorReadSceneView(_view, p, (ulong)pixels.Length) == 0)
                        throw new MCPException("The renderer couldn't read the view back.");
                for (int i = 3; i < pixels.Length; i += 4)
                    pixels[i] = 255;
                byte[] image = Encode(pixels, _width, _height);
                if (image.Length > MaxImage)
                    throw new MCPException($"The image has {image.Length} bytes, more than the limit of {MaxImage}. Ask for a smaller width and height.");
                JsonObject result = new()
                {
                    ["shows"] = _ui is not null && _alone ? _layout!["document"]!.GetValue<string>() : pose.Shows,
                    ["width"] = _width,
                    ["height"] = _height,
                    ["position"] = Array(pose.Camera.Eye),
                    ["target"] = Array(pose.Camera.Target),
                };
                if (_ui is not null)
                {
                    if (_alone)
                    {
                        result.Remove("position");
                        result.Remove("target");
                    }
                    (float width, float height, float scale) = _ui.Size;
                    result["ui"] = new JsonObject { ["document"] = _layout!["document"]!.GetValue<string>(), ["width"] = width, ["height"] = height, ["scale"] = scale };
                }
                return new CallResult(false, result.ToJsonString(JSONRPC.Compact), image);
            }

            public override void Dispose()
            {
                if (_view == 0)
                    return;
                _ui?.Dispose();
                _ui = null;
                _theme?.Release();
                _theme = null;
                XG_EditorDestroySceneView(_view);
                _view = 0;
                _active--;
            }

            private void Send(Pose pose)
            {
                XG_EditorSetSceneViewFlags(_view, pose.Flags);
                XG_EditorSetSceneViewProjection(_view, pose.Orthographic);
                XG_EditorSetSceneViewCamera(_view, &pose.Camera);
            }
        }

        private static Pose PoseOf(MCPArguments arguments, float aspect)
        {
            string? camera = arguments.Text("camera");
            string? actor = arguments.Text("actor");
            bool placed = arguments.Node("position") is not null || arguments.Node("target") is not null;
            if ((camera is null ? 0 : 1) + (actor is null ? 0 : 1) + (placed ? 1 : 0) > 1)
                throw new MCPException("Use only one of camera, actor, or position with target.");
            if (camera is not null)
                return Through(camera, aspect);

            float degrees = arguments.Node("fov") is { } value ? (float)SceneEditCommands.Finite(value, "fov") : DefaultFov;
            float fov = Math.Clamp(degrees, 10.0f, 120.0f) * MathF.PI / 180.0f;
            if (placed)
            {
                Vector3 eye = Vector(arguments, "position");
                Vector3 target = Vector(arguments, "target");
                Vector3 look = Normalize(Minus(target, eye), "position and target can't be the same.");
                return Free(eye, target, look, fov, 0.05f, 2000.0f, "position");
            }

            SceneQuery query = new();
            WorldBounds? bounds = null;
            string shows = "scene";
            if (actor is not null)
            {
                ActorID id = SceneReadCommands.Resolve(actor);
                shows = ActorTree.GetName(id);
                if (query.TryGetBounds(id, true, out WorldBounds box))
                    bounds = box;
            }
            else
            {
                foreach (ActorID member in SceneManager.Scenes.SelectMany(s => s.Members.Keys).Select(id => new ActorID(id)))
                    if (!ActorEditorState.IsHiddenInHierarchy(member) && query.TryGetBounds(member, false, out WorldBounds box))
                        bounds = bounds?.Union(box) ?? box;
            }
            if (bounds is not { } framed)
                throw new MCPException($"{(actor is null ? "The scene" : shows)} draws nothing that can be framed. Use position and target.");
            Vector3 direction = Normalize(arguments.Node("direction") is null ? new Vector3(-0.53f, -0.34f, 0.78f) : Vector(arguments, "direction"), "direction can't be zero.");
            return Frame(framed, direction, fov, aspect, shows);
        }

        private static Pose Through(string text, float aspect)
        {
            ActorID actor = text == "main" ? Camera.Main : SceneReadCommands.Resolve(text);
            if (actor.Value == 0)
                throw new MCPException("The scene has no main camera.");
            if (!ComponentData.TryGet(actor, out CameraData data) || !Transform.Exists(actor))
                throw new MCPException($"{ActorTree.GetName(actor)} has no Camera and Transform.");
            TransformData world = Transform.Of(actor).World;
            Camera.ViewBasis(world, out Vector3 forward, out Vector3 up);
            float near = MathF.Max(data.Near, 0.0001f);
            return new Pose
            {
                Camera = new ViewCamera
                {
                    Eye = world.Position,
                    Target = Along(world.Position, forward, 1.0f),
                    Up = up,
                    FovY = data.VerticalFovRadians(aspect),
                    NearZ = near,
                    FarZ = MathF.Max(data.Far, near + 0.001f),
                    ClearColor = data.Background,
                },
                Orthographic = data.Projection == CameraProjection.Orthographic ? MathF.Max(data.OrthographicSize, 0.001f) : 0.0f,
                Flags = HideTestScene,
                Shows = ActorTree.GetName(actor),
            };
        }

        // The closest eye along the direction that has every corner of the box inside the view, with a small margin.
        private static Pose Frame(WorldBounds bounds, Vector3 look, float fov, float aspect, string shows)
        {
            Vector3 right = Normalize(Cross(UpFor(look), look), "direction can't be zero.");
            Vector3 up = Cross(look, right);
            float tanY = MathF.Tan(fov * 0.5f);
            float tanX = tanY * aspect;
            Vector3 center = bounds.Center;
            float distance = 0.1f;
            float radius = 0.0f;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 p = Minus(new Vector3((corner & 1) != 0 ? bounds.Max.x : bounds.Min.x, (corner & 2) != 0 ? bounds.Max.y : bounds.Min.y,
                    (corner & 4) != 0 ? bounds.Max.z : bounds.Min.z), center);
                float side = MathF.Max(MathF.Abs(Dot(p, right)) / tanX, MathF.Abs(Dot(p, up)) / tanY);
                distance = MathF.Max(distance, side * 1.08f - Dot(p, look));
                radius = MathF.Max(radius, MathF.Sqrt(Dot(p, p)));
            }
            distance = MathF.Max(distance, radius * 1.05f);
            return Free(Along(center, look, -distance), center, look, fov, MathF.Max(distance * 0.005f, 0.001f), (distance + radius) * 4.0f + 100.0f, shows);
        }

        private static Pose Free(Vector3 eye, Vector3 target, Vector3 look, float fov, float near, float far, string shows) => new()
        {
            Camera = new ViewCamera
            {
                Eye = eye,
                Target = target,
                Up = UpFor(look),
                FovY = fov,
                NearZ = near,
                FarZ = far,
                ClearColor = new Color(0.16f, 0.18f, 0.22f, 1.0f),
            },
            Flags = HideTestScene | HideEditorHidden,
            Shows = shows,
        };

        private static byte[] Encode(byte[] pixels, int width, int height)
        {
            string file = Path.Combine(Path.GetTempPath(), $"xge-{Guid.NewGuid():N}.png");
            try
            {
                if (!ImageFile.SavePNG(file, pixels, width, height))
                    throw new MCPException("The image couldn't be encoded.");
                return File.ReadAllBytes(file);
            }
            finally
            {
                File.Delete(file);
            }
        }

        private static Vector3 Vector(MCPArguments arguments, string name) =>
            SceneEditCommands.Vector(arguments.Node(name) ?? throw new MCPException($"{name} is missing."), name);

        private static JsonArray Array(Vector3 v) => new(v.x, v.y, v.z);

        private static Vector3 UpFor(Vector3 look) => MathF.Abs(look.y) > 0.999f ? new Vector3(0.0f, 0.0f, 1.0f) : new Vector3(0.0f, 1.0f, 0.0f);

        private static Vector3 Along(Vector3 from, Vector3 direction, float distance) =>
            new(from.x + direction.x * distance, from.y + direction.y * distance, from.z + direction.z * distance);

        private static Vector3 Minus(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);

        private static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

        private static Vector3 Cross(Vector3 a, Vector3 b) => new(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);

        private static Vector3 Normalize(Vector3 v, string problem)
        {
            float length = MathF.Sqrt(Dot(v, v));
            if (!float.IsFinite(length) || length < 1e-6f)
                throw new MCPException(problem);
            return new Vector3(v.x / length, v.y / length, v.z / length);
        }

        [LibraryImport("xgEditorKernel")]
        private static partial int XG_EditorHasSceneRenderer();

        [LibraryImport("xgEditorKernel")]
        private static partial ulong XG_EditorCreateSceneView(int width, int height);

        [LibraryImport("xgEditorKernel")]
        private static partial void XG_EditorDestroySceneView(ulong id);

        [LibraryImport("xgEditorKernel")]
        private static partial void XG_EditorSetSceneViewCamera(ulong id, ViewCamera* camera);

        [LibraryImport("xgEditorKernel")]
        private static partial void XG_EditorSetSceneViewFlags(ulong id, uint flags);

        [LibraryImport("xgEditorKernel")]
        private static partial void XG_EditorSetSceneViewProjection(ulong id, float orthographicSize);

        [LibraryImport("xgEditorKernel")]
        private static partial int XG_EditorReadSceneView(ulong id, byte* rgba, ulong capacity);
    }
}
