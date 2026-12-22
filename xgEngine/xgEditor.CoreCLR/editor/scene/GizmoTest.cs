// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Test hook (XG_UI_TEST_GIZMO=<actor>|group=<group>[+...]:move|rotate|scale|select[:local][:center][:snap][:hover=<handle>]
    // [:drag=<handle>,dx,dy][:hold][:cancel][:pick=x,y]): selects, activates the tool and feeds the Scene view's pointer
    // path (handles x, y, z, px, py, pz, center, view; right, left, top, bottom of an audio portal). hold keeps the button down, pick clicks at a part of the view (0..1).
    internal sealed class GizmoTest
    {
        private const int SetupFrame = 130;
        private const int PressFrame = 150;
        private const int MoveFrames = 20;

        private static readonly string[] _portalHandles = ["right", "left", "top", "bottom"];

        private readonly string[] _parts;
        private readonly string[] _names;
        private int _frame;
        private Vector2 _start;
        private Vector2 _move;
        private GizmoHandle _handle;
        private Vector2? _pick;

        private GizmoTest(string spec)
        {
            _parts = spec.Split(':');
            _names = _parts[0].Split('+');
        }

        public static GizmoTest? Create() =>
            Environment.GetEnvironmentVariable("XG_UI_TEST_GIZMO") is { Length: > 0 } spec ? new GizmoTest(spec) : null;

        private bool Has(string part) => _parts.Contains(part);

        private string? Value(string key) => _parts.FirstOrDefault(p => p.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..];

        private static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);

        private static GizmoHandle Handle(string name) => name switch
        {
            "x" => GizmoHandle.X, "y" => GizmoHandle.Y, "z" => GizmoHandle.Z,
            "px" => GizmoHandle.PlaneX, "py" => GizmoHandle.PlaneY, "pz" => GizmoHandle.PlaneZ,
            "view" => GizmoHandle.View,
            _ => GizmoHandle.Center,
        };

        // Replaces the pointer once the test runs.
        public void Override(SceneViewContext view, ref Vector2 position, ref bool down, ref bool hovered)
        {
            _frame++;
            if (_frame < SetupFrame)
                return;
            Tools? tools = Subsystem.Get<Tools>();
            if (tools is null)
                return;
            if (_frame == SetupFrame)
                Setup(tools);
            TransformTool? tool = tools.ActiveTool as TransformTool;
            hovered = true;
            if (_frame == PressFrame)
                Aim(view, tool);
            position = _start;
            down = false;
            if (_frame < PressFrame)
                return;
            int elapsed = _frame - PressFrame;
            if (_pick is not null)
            {
                down = elapsed is > 2 and < 6;
                if (elapsed == 8)
                    Debug.Log($"[Gizmo] picked {(Selection.Count == 0 ? "nothing" : string.Join(", ", Selection.Actors.Select(ActorTree.GetName)))}");
                return;
            }
            if (Value("drag") is null)
            {
                if (elapsed == 5)
                    Debug.Log($"[Gizmo] hover {tool?.Hover.ToString() ?? "none"}");
                return;
            }
            float t = Math.Clamp((elapsed - 4) / (float)MoveFrames, 0.0f, 1.0f);
            position = new Vector2(_start.x + _move.x * t, _start.y + _move.y * t);
            down = elapsed > 2 && (Has("hold") || elapsed < MoveFrames + 10);
            if (elapsed == 4)
                Debug.Log($"[Gizmo] grabbed {tool?.Hover.ToString() ?? "none"}, dragging {TransformTool.IsDragging}");
            if (elapsed == MoveFrames + 6 && Has("cancel"))
                tool?.Cancel();
            if (elapsed == MoveFrames + 14)
                Log("after");
        }

        private void Setup(Tools tools)
        {
            List<object> actors = new();
            List<ActorID> pending = new();
            ActorTree.GetRoots(pending);
            for (int i = 0; i < pending.Count; i++)
            {
                if (_names.Contains(ActorTree.GetName(pending[i])))
                    actors.Add(pending[i]);
                List<ActorID> children = new();
                ActorTree.GetChildren(pending[i], children);
                pending.AddRange(children);
            }
            foreach (string name in _names.Where(n => n.StartsWith("group=", StringComparison.Ordinal)))
                foreach (EditorScene scene in SceneManager.Scenes)
                    if (scene.Groups.FirstOrDefault(g => g.Name == name[6..]) is { } group)
                        actors.Add(SceneManager.RefOf(scene, group));
            Selection.Set(actors.ToArray());
            TransformTool? tool = Has("move") ? tools.GetTool<MoveTool>() : Has("rotate") ? tools.GetTool<RotateTool>() : Has("scale") ? tools.GetTool<ScaleTool>() : null;
            TransformTool.SetOptions(Has("local"), Has("center"));
            if (tool is not null)
            {
                tool.Snap = Has("snap");
                tools.Activate(tool);
            }
            Debug.Log($"[Gizmo] {actors.Count} item(s), tool {tools.ActiveTool?.GetType().Name ?? "none"}");
            Log("before");
        }

        private void Aim(SceneViewContext view, TransformTool? tool)
        {
            if (Value("pick")?.Split(',') is { Length: 2 } pick)
            {
                _pick = _start = new Vector2(Number(pick[0]) * view.ViewRect.Width, Number(pick[1]) * view.ViewRect.Height);
                return;
            }
            string[] drag = (Value("drag") ?? Value("hover") ?? "").Split(',');
            if (Array.IndexOf(_portalHandles, drag[0]) is var edge && edge >= 0 && drag.Length == 3 && AudioPortalHandles.TryGetPoint(view, edge, out _start))
            {
                _move = new Vector2(Number(drag[1]), Number(drag[2]));
                return;
            }
            _handle = Handle(drag[0]);
            if (drag.Length == 3)
                _move = new Vector2(Number(drag[1]), Number(drag[2]));
            if (drag[0].Length == 0 || tool is null || !tool.TryGetHandlePoint(view, _handle, out _start))
                Debug.Log($"[Gizmo] no handle '{drag[0]}'");
        }

        private static void Log(string when)
        {
            foreach (ActorID actor in SceneManager.SelectedActorsAndGroupMembers())
            {
                if (!Transform.Exists(actor))
                {
                    Debug.Log($"[Gizmo] {when}: {ActorTree.GetName(actor)} has no transform");
                    continue;
                }
                TransformData local = Transform.Of(actor).Local;
                Vector3 euler = Transform.ToEuler(local.Rotation);
                Vector3 world = Transform.Of(actor).Position;
                Debug.Log(FormattableString.Invariant($"[Gizmo] {when}: {ActorTree.GetName(actor)} pos ({local.PositionX:F3}, {local.PositionY:F3}, {local.PositionZ:F3}) rot ({euler.x:F2}, {euler.y:F2}, {euler.z:F2}) scale ({local.ScaleX:F3}, {local.ScaleY:F3}, {local.ScaleZ:F3}) world ({world.x:F3}, {world.y:F3}, {world.z:F3})"));
            }
        }
    }
}
