using xg;
using xg.editor;
using xg.imui;
using xg.math;

[assembly: ToolGroup("Sample Kits", "Level", Width = 260.0f, Tooltip = "Build and dress levels")]

namespace xg.SampleKits.EditorTools
{
    public enum TrackPiece
    {
        Straight,
        RampUp,
        RampDown,
        TurnLeft,
        TurnRight,
        Gap,
    }

    // Builds a track piece by piece: Tools > Sample Kits > Level > Track Builder, pick a piece, press Add Piece, repeat.
    // A piece is an actor with floors and walls under it (cubes with Collider Shapes) and an empty child "End" that marks
    // where the next one goes, so the track continues from the selected piece. With nothing to continue it starts at the
    // selected actor, or at the origin. The game needs nothing from this kit to run the result.
    // An editor kit can't call the editor's scene code, so the actors come from its Create Actor commands, which also put
    // them in the right scene and group.
    [EditorTool("Track Builder", Category = "Sample Kits", Group = "Level", Icon = "Blocks",
        Tooltip = "Build a course piece by piece, each one continuing from the selected piece")]
    [ToolGUI(Group = "Level")]
    public sealed class TrackBuilder : EditorTool, IEditorGUIDraw
    {
        private const string CreateActor = "xgEditor.CoreCLR.SceneCommands.CreateEmpty";
        private const string CreateChild = "xgEditor.CoreCLR.SceneCommands.CreateChild";
        private const string EndName = "End";
        private const float Thickness = 0.5f;
        private const float WallWidth = 0.4f;
        private const float WallHeight = 0.7f;
        private const float DegreesPerSegment = 11.25f;

        private static readonly AssetReference _cube = AssetReference.FromText("9060820164184503952b088bf330dba4");
        private static readonly string[] _pieces = { "Straight", "Ramp Up", "Ramp Down", "Turn Left", "Turn Right", "Gap" };

        private sealed class Look
        {
            [AssetType("material")]
            public AssetReference Material = default;

            [AssetType("physicsmaterial")]
            public AssetReference Surface = default;
        }

        private readonly Look _look = new();
        private SerializedObject? _lookFields;
        private int _piece;
        private float _width = 6.0f;
        private float _length = 8.0f;
        private float _slope = 14.0f;
        private float _angle = 90.0f;
        private bool _leftWall = true;
        private bool _rightWall = true;

        public void OnGUI()
        {
            Gui.Combo("Piece", ref _piece, _pieces);
            TrackPiece piece = (TrackPiece)_piece;
            Gui.Field("Width", ref _width, 0.1f);
            Gui.Field(piece is TrackPiece.TurnLeft or TrackPiece.TurnRight ? "Radius" : "Length", ref _length, 0.1f);
            if (piece is TrackPiece.RampUp or TrackPiece.RampDown)
                Gui.Field("Slope", ref _slope, 0.5f);
            if (piece is TrackPiece.TurnLeft or TrackPiece.TurnRight)
                Gui.Field("Angle", ref _angle, 1.0f);
            Gui.Checkbox("Left Wall", ref _leftWall);
            Gui.SameLine();
            Gui.Checkbox("Right Wall", ref _rightWall);
            _lookFields ??= new SerializedObject(_look);
            EditorGUI.ObjectFields(_lookFields);
            if (Gui.Button("Add Piece"))
                Add(piece);
        }

        private void Add(TrackPiece piece)
        {
            if (Context is null)
                return;
            _width = Math.Clamp(_width, 1.0f, 100.0f);
            _length = Math.Clamp(_length, 0.5f, 200.0f);
            _slope = Math.Clamp(_slope, 1.0f, 60.0f);
            _angle = Math.Clamp(_angle, 5.0f, 180.0f);
            using IDisposable step = Context.Undo.Group($"Add {_pieces[(int)piece]}");
            (Vector3 position, Quaternion rotation) = Start();
            if (Create(CreateActor, $"Track {_pieces[(int)piece]}") is not { } root)
                return;
            Transform place = Place(root, default, default, new Vector3(1.0f, 1.0f, 1.0f));
            place.Position = position;
            place.Rotation = rotation;
            (Vector3 end, float turn) = piece switch
            {
                TrackPiece.Straight => Slab(root, 0.0f),
                TrackPiece.RampUp => Slab(root, _slope),
                TrackPiece.RampDown => Slab(root, -_slope),
                TrackPiece.TurnLeft => Turn(root, -1.0f),
                TrackPiece.TurnRight => Turn(root, 1.0f),
                _ => (new Vector3(0.0f, 0.0f, _length), 0.0f),
            };
            if (Child(root, EndName) is { } marker)
                Place(marker, end, new Vector3(0.0f, turn, 0.0f), new Vector3(1.0f, 1.0f, 1.0f));
            Selection.Set(root.ID);
            Debug.Log($"[SampleKits] Added {root.Name}");
        }

        // Where the next piece goes: the End of the selected piece (or of the piece the selected actor belongs to), else
        // the selected actor, else the origin.
        private static (Vector3 Position, Quaternion Rotation) Start()
        {
            ActorID? first = Selection.Actors.Count > 0 ? Selection.ActiveActor : null;
            for (ActorID? actor = first; actor is { } id; actor = ActorTree.GetParent(id))
            {
                List<ActorID> children = new();
                ActorTree.GetChildren(id, children);
                foreach (ActorID child in children)
                    if (ActorTree.GetName(child) == EndName && Transform.Exists(child))
                        return (Transform.Of(child).Position, Transform.Of(child).Rotation);
            }
            return first is { } start && Transform.Exists(start)
                ? (Transform.Of(start).Position, Transform.Of(start).Rotation)
                : (default, new Quaternion(0.0f, 0.0f, 0.0f, 1.0f));
        }

        // A floor along +Z, tilted up by slope degrees, with its top through the start.
        private (Vector3 End, float Turn) Slab(Actor root, float slope)
        {
            Quaternion tilt = Transform.FromEuler(new Vector3(-slope, 0.0f, 0.0f));
            Vector3 euler = new(-slope, 0.0f, 0.0f);
            Vector3 along = tilt.Forward();
            Vector3 up = tilt * new Vector3(0.0f, 1.0f, 0.0f);
            Vector3 middle = along * (_length * 0.5f);
            Box(root, "Floor", middle - up * (Thickness * 0.5f), euler, new Vector3(_width, Thickness, _length));
            foreach (float side in Walls())
                Box(root, side < 0.0f ? "Left Wall" : "Right Wall", middle + up * (WallHeight * 0.5f) + new Vector3(side * (_width - WallWidth) * 0.5f, 0.0f, 0.0f),
                    euler, new Vector3(WallWidth, WallHeight, _length));
            return (along * _length, 0.0f);
        }

        // A flat curve of short floors around a point beside the start. Length is the radius of its middle line. Each floor
        // reaches to the outer edge of the next one and sits half a millimetre lower, so they don't flicker.
        private (Vector3 End, float Turn) Turn(Actor root, float side)
        {
            float radius = MathF.Max(_length, _width * 0.5f + 0.1f);
            int count = Math.Max(1, (int)MathF.Ceiling(_angle / DegreesPerSegment));
            float each = _angle / count;
            float half = MathF.Tan(each * 0.5f * MathX.Deg2Rad);
            Vector3 center = new(side * radius, 0.0f, 0.0f);
            Vector3 At(float degrees, float distance)
            {
                float a = degrees * MathX.Deg2Rad;
                return center + new Vector3(-side * MathF.Cos(a) * distance, 0.0f, MathF.Sin(a) * distance);
            }
            for (int i = 0; i < count; i++)
            {
                float angle = (i + 0.5f) * each;
                Vector3 euler = new(0.0f, side * angle, 0.0f);
                Vector3 drop = new(0.0f, -Thickness * 0.5f - 0.0005f * (i % 2), 0.0f);
                Box(root, $"Floor {i + 1}", At(angle, radius) + drop, euler, new Vector3(_width, Thickness, 2.0f * half * (radius + _width * 0.5f)));
                foreach (float wall in Walls())
                {
                    float distance = radius - side * wall * (_width - WallWidth) * 0.5f;
                    Box(root, $"{(wall < 0.0f ? "Left" : "Right")} Wall {i + 1}", At(angle, distance) + new Vector3(0.0f, WallHeight * 0.5f, 0.0f), euler,
                        new Vector3(WallWidth, WallHeight, 2.0f * half * (distance + WallWidth * 0.5f)));
                }
            }
            return (At(_angle, radius), side * _angle);
        }

        private IEnumerable<float> Walls()
        {
            if (_leftWall)
                yield return -1.0f;
            if (_rightWall)
                yield return 1.0f;
        }

        private void Box(Actor root, string name, Vector3 position, Vector3 euler, Vector3 size)
        {
            if (Child(root, name) is not { } box)
                return;
            Place(box, position, euler, size);
            MeshRenderer renderer = box.AddComponent<MeshRenderer>();
            renderer.Model = _cube;
            renderer.Material = _look.Material;
            box.AddComponent<ColliderShape>().Material = _look.Surface;
        }

        private static Transform Place(Actor actor, Vector3 position, Vector3 euler, Vector3 scale)
        {
            Transform transform = actor.Transform ?? actor.AddTransform();
            transform.SetLocal(position, Transform.FromEuler(euler), scale);
            return transform;
        }

        private Actor? Child(Actor parent, string name)
        {
            Selection.Set(parent.ID);
            return Create(CreateChild, name);
        }

        private Actor? Create(string command, string name)
        {
            if (!Context!.System.TryRun(command, null, out string error))
            {
                Debug.LogWarning($"[SampleKits] Track Builder can't add an actor: {error}");
                return null;
            }
            if (!ActorRegistry.TryGet(Selection.ActiveActor, out Actor? actor))
                return null;
            actor.Name = name;
            return actor;
        }
    }
}
