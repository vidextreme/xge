using xg;
using xg.editor;
using xg.imui;
using xg.math;

[assembly: ToolCategory("Sample", Icon = "Star", Priority = 500, Tooltip = "Tools from the SampleGame project's Editor scripts")]
[assembly: ToolGroup("Sample", "Layout", IconColumns = 4, Width = 220.0f, Tooltip = "Lay out actors")]

namespace SampleGame.Editor
{
    public enum ArrangeShape
    {
        Row,
        Ring,
        Grid,
    }

    // Custom editor tool example. An [EditorTool] class deriving from EditorTool gets a ribbon item under its Category
    // and Group (declared above with [assembly: ToolCategory/ToolGroup]); OnSelectItems says when it's usable. While it
    // is the active tool, IEditorGUIDraw.OnGUI draws its options in the ribbon ([ToolGUI] picks the group).
    // It arranges the children of the selected actor, or the selected actors when several are selected. Edits to
    // transforms mark the scene dirty like any other edit. Try it on "Bobbers" in Scenes/Showcase.
    [EditorTool("Arrange", Category = "Sample", Group = "Layout", Icon = "SceneGrid", Style = ToolItemStyle.Icon,
        Tooltip = "Lay out the selected actors, or the children of the selected actor, in a row, ring or grid")]
    [ToolGUI(Group = "Layout")]
    public sealed class ArrangeTool : EditorTool, IEditorGUIDraw
    {
        private static readonly string[] _shapes = Enum.GetNames<ArrangeShape>();

        private int _shape;
        private float _spacing = 1.5f;
        private int _columns = 3;

        public override ToolUsability OnSelectItems(object[] selection) =>
            Targets().Count > 1 ? ToolUsability.Usable : ToolUsability.Unusable;

        public void OnGUI()
        {
            List<ActorID> targets = Targets();
            using (Gui.Font(FontStyle.Bold))
                Gui.Label($"{targets.Count} actor(s)");
            Gui.Combo("Shape", ref _shape, _shapes);
            Gui.Field("Spacing", ref _spacing, 0.05f);
            if ((ArrangeShape)_shape == ArrangeShape.Grid)
                Gui.Field("Columns", ref _columns);
            if (Gui.Button("Apply"))
                Arrange(targets, (ArrangeShape)_shape, MathF.Max(_spacing, 0.0f), Math.Max(_columns, 1));
        }

        // The actors the tool works on: the selection, or the active actor's children when one actor is selected.
        private static List<ActorID> Targets()
        {
            List<ActorID> actors = Selection.Actors.Where(Transform.Exists).ToList();
            if (actors.Count == 1)
            {
                List<ActorID> children = new();
                ActorTree.GetChildren(actors[0], children);
                actors = children.Where(Transform.Exists).ToList();
            }
            return actors;
        }

        private static void Arrange(List<ActorID> actors, ArrangeShape shape, float spacing, int columns)
        {
            int count = actors.Count;
            float ringRadius = spacing * count / (2.0f * MathF.PI);
            for (int i = 0; i < count; i++)
            {
                Transform transform = Transform.Of(actors[i]);
                float y = transform.LocalPosition.y;
                Vector3 position = shape switch
                {
                    ArrangeShape.Ring => new Vector3(MathF.Cos(2.0f * MathF.PI * i / count) * ringRadius, y, MathF.Sin(2.0f * MathF.PI * i / count) * ringRadius),
                    ArrangeShape.Grid => new Vector3((i % columns - (columns - 1) * 0.5f) * spacing, y, (i / columns) * spacing),
                    _ => new Vector3((i - (count - 1) * 0.5f) * spacing, y, 0.0f),
                };
                transform.LocalPosition = position;
            }
            Debug.Log($"[Sample] Arranged {count} actor(s) in a {shape.ToString().ToLowerInvariant()}");
        }

        // Tool buttons don't need a tool: a static [ToolButton] method anywhere in Editor scripts gets a ribbon button.
        // Validate names a [ToolValidator] that disables (Unusable) or hides (NotApplicable) it.
        [ToolButton("Reset Rotation", Category = "Sample", Group = "Layout", Icon = "Rotate", Priority = 10,
            Validate = nameof(HasActors), Tooltip = "Clear the rotation of the selected actors")]
        public static void ResetRotation()
        {
            foreach (ActorID actor in Selection.Actors.Where(Transform.Exists))
                Transform.Of(actor).LocalRotation = new Quaternion(0.0f, 0.0f, 0.0f, 1.0f);
            Debug.Log($"[Sample] Reset the rotation of {Selection.Actors.Count} actor(s)");
        }

        [ToolValidator]
        public static ToolUsability HasActors() => Selection.Actors.Any(Transform.Exists) ? ToolUsability.Usable : ToolUsability.Unusable;
    }
}
