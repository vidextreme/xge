// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The physics of the selected Object: its Body, its colliders and what its Jointer allows, plus the Bodies card, which
    // lists the bodies the engine will make of the whole archetype.
    public sealed partial class ArchetypeEditorView
    {
        private const int PhysicsTab = 4;
        private const int JointerTab = 2;
        private const string AddColliderPopup = "object_add_collider";

        private static readonly string[] _bodyNames = { "None", "Static", "Kinematic", "Dynamic" };
        private static readonly string[] _bodyTips =
        {
            "No physics",
            "Never moves; things collide with it",
            "Moved by its actor or a script; pushes dynamic bodies",
            "Moved by the simulation",
        };
        private static readonly string[] _jointNames = { "Fixed", "Hinge", "Slider", "Ball", "Distance", "Custom" };
        private static readonly string[] _shapeNames = { "Box", "Sphere", "Capsule", "Cylinder", "Convex Hull", "Triangle Mesh" };
        private static readonly string[] _motorNames = { "Off", "Velocity", "Position" };
        private static readonly string[] _axisModeNames = { "Locked", "Limited", "Free" };
        private static readonly string[] _customAxisNames = { "Move X", "Move Y", "Move Z", "Turn X", "Turn Y", "Turn Z" };
        private static readonly string[] _axisNames = { "X", "Y", "Z" };

        private readonly Dictionary<(string Node, int Index), CollisionMeshPicker> _colliderMeshes = new();
        private readonly Dictionary<(string Node, int Index), AssetPicker> _colliderMaterials = new();
        private readonly HashSet<(string Node, int Index)> _colliderFolded = new();
        private ArchetypePhysics _physics = new();
        private ArchetypeToolDriver? _physicsDriver;
        private int _physicsVersion = -1;
        private Vector2 _addColliderPosition;
        private int _openAddCollider = -1;
        private string? _jointPreviewNode;
        private PhysicsJointType _jointPreviewType;
        private float _jointPreview;

        // Opens the Add Collider menu after this many frames (test hook).
        public void OpenAddCollider(int frames) => _openAddCollider = frames;

        // Moves the selected Object's Jointer in the preview (test hook).
        public void PreviewJoint(float value) => _jointPreview = value;

        private ArchetypePhysics PhysicsOf(ArchetypeToolDriver driver)
        {
            if (!ReferenceEquals(driver, _physicsDriver) || driver.DraftVersion != _physicsVersion)
            {
                _physicsDriver = driver;
                _physicsVersion = driver.DraftVersion;
                _physics = ArchetypePhysics.Of(driver.Draft);
            }
            return _physics;
        }

        private static int BodyIndexOf(ArchetypePhysics physics, ArchetypeNodeAsset node)
        {
            int index = physics.Nodes.FindIndex(n => string.Equals(n.Id, node.Id, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? -1 : physics.BodyOf[index];
        }

        // Gives the preview the bodies to outline, and the selected Object's Jointer moved by its Preview slider.
        private void SyncPreviewPhysics(ArchetypeToolDriver? driver)
        {
            _preview.Physics = driver is null ? null : PhysicsOf(driver);
            ArchetypeNodeAsset? node = driver?.Find(_selected);
            PhysicsJointType type = node is null ? PhysicsJointType.Fixed : ArchetypePhysics.JointOf(node);
            if (_jointPreviewNode != node?.Id || _jointPreviewType != type)
            {
                _jointPreviewNode = node?.Id;
                _jointPreviewType = type;
                _jointPreview = 0.0f;
            }
            _preview.JointPreview = node is not null && !_simulating && _jointPreview != 0.0f ? (node.Id, _jointPreview) : null;
        }

        private static void Segments(string id, string label, string[] names, string[]? tips, int selected, Action<int> pick, Color32[]? colors = null)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            float labelWidth = label.Length > 0 ? MathF.Round(width * 0.4f) : 0.0f;
            using var canvas = Gui.Canvas(id, new Vector2(width, RowHeight + 2.0f));
            Painter draw = canvas.Draw;
            if (label.Length > 0)
                draw.Text(new Vector2(0.0f, MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f) + 1.0f), Style.Color(StyleColor.Text), label);
            Rect segment = Rect.FromXYWH(labelWidth, 0.0f, width - labelWidth, RowHeight + 2.0f);
            draw.RectFilled(segment, Style.Color(StyleColor.SegmentBg), 3.0f);
            float cell = (segment.Width - 2.0f) / names.Length;
            for (int i = 0; i < names.Length; i++)
            {
                Rect rect = Rect.FromXYWH(segment.min.x + 1.0f + i * cell, 1.0f, cell - 2.0f, RowHeight);
                if (ToggleButton.Draw(draw, "##cell" + i, rect, Icon.None, null, names[i], null, tips?[i], selected == i, true, ToggleDot.None).Clicked() && selected != i)
                    pick(i);
                if (colors is not null)
                    draw.RectFilled(Rect.FromXYWH(rect.min.x + 3.0f, rect.max.y - 3.0f, rect.Width - 6.0f, 2.0f), colors[i]);
            }
        }

        private static bool Number(string label, ref float value, string? unit = null, float min = float.MinValue, float speed = 0.0f)
        {
            Span<float> one = stackalloc float[1] { value };
            if (!Gui.Field(label, one, new NumberFieldStyle { NotchTags = unit }, speed))
                return false;
            value = MathF.Max(one[0], min);
            return true;
        }

        private static bool Vector(string label, float[] values, float speed)
        {
            Span<float> xyz = stackalloc float[3] { values[0], values[1], values[2] };
            if (!Gui.Field(label, xyz, new NumberFieldStyle { NotchTags = "x,y,z" }, speed))
                return false;
            xyz.CopyTo(values);
            return true;
        }

        private static bool MinMax(ref float min, ref float max, float speed, string label = "Range")
        {
            Span<float> range = stackalloc float[2] { min, max };
            if (!Gui.Field(label, range, new NumberFieldStyle { NotchTags = "min,max" }, speed))
                return false;
            (min, max) = (range[0], range[1]);
            return true;
        }

        // ------------------------------------------------------------
        // Body and Colliders cards
        // ------------------------------------------------------------
        private void DrawPhysics(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            DrawBody(driver, node);
            Gui.Space(EditorStyle.BarGap);
            DrawColliders(driver, node);
            Gui.Space(EditorStyle.BarGap);
        }

        private void DrawBody(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            using var card = Gui.Card("##object_body", "Body", Icon.Physics, null, ArchetypeTones.Body(0));
            Segments("##body", string.Empty, _bodyNames, _bodyTips, (int)node.Body, i => SetBody(driver, node, (ArchetypeBody)i));
            if (node.Body == ArchetypeBody.Dynamic)
            {
                float mass = node.Mass;
                if (Number("Mass", ref mass, "kg", 0.0f, 0.1f))
                {
                    node.Mass = mass;
                    driver.Changed();
                }
                Gui.Tooltip("0 = from the colliders' volume and density");
            }
            if (node.Body != ArchetypeBody.None)
            {
                int layer = node.Layer;
                List<string> layers = Enumerable.Range(0, PhysicsProjectSettings.LayerCount).Select(PhysicsProjectSettings.Active.LayerName).ToList();
                if (Gui.Combo("Layer", ref layer, layers))
                {
                    node.Layer = layer;
                    driver.Changed();
                }
            }
            if (node.Parent.Length > 0 && node.Body != ArchetypeBody.None)
            {
                DrawJointType(driver, node, "Jointer");
                float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
                float left = MathF.Round(width * 0.4f);
                using var canvas = Gui.Canvas("##jointer_settings", new Vector2(width, RowHeight + 2.0f));
                if (ToggleButton.Draw(canvas.Draw, "##open", Rect.FromXYWH(left, 1.0f, width - left, RowHeight), Icon.Settings, null, "Jointer Settings", null,
                        "Show the Jointer tab", false, true, ToggleDot.None).Clicked())
                    Tab = JointerTab;
            }
            Gui.Space(2.0f);
            ArchetypePhysics physics = PhysicsOf(driver);
            int body = BodyIndexOf(physics, node);
            if (body >= 0)
            {
                List<string> others = physics.Bodies[body].Nodes.Select(n => physics.Nodes[n]).Where(n => n.Id != node.Id).Select(n => n.Name).ToList();
                string text = others.Count > 0 ? $"Body {body + 1}: compound with {string.Join(", ", others)}" : $"Body {body + 1}";
                if (physics.Bodies[body].MovesActor)
                    text += ". The placed actor follows it.";
                ChoreoFields.Wrapped("##body_note", text, Style.Color(StyleColor.TextDim));
            }
            else if (node.Body == ArchetypeBody.None && node.Colliders.Count > 0)
                ChoreoFields.Wrapped("##body_note", "Without a body its colliders do nothing.", Style.Color(StyleColor.TextDim));
            DrawPhysicsProblems(node);
        }

        private static void DrawPhysicsProblems(ArchetypeNodeAsset node)
        {
            int index = 0;
            foreach (string problem in ArchetypePhysics.Problems(node))
                ChoreoFields.Wrapped("##physics_problem" + index++, problem, Style.Color(StyleColor.IconWarning));
        }

        public void SetBody(ArchetypeToolDriver driver, ArchetypeNodeAsset node, ArchetypeBody body)
        {
            node.Body = body;
            driver.Changed();
        }

        private static Icon ShapeIcon(PhysicsShapeType shape) => shape switch
        {
            PhysicsShapeType.Box => Icon.Object,
            PhysicsShapeType.Sphere => Icon.Sphere,
            PhysicsShapeType.ConvexHull => Icon.Submesh,
            PhysicsShapeType.Mesh => Icon.Mesh,
            _ => Icon.Data,
        };

        private void DrawColliders(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            bool allShown = !Enumerable.Range(0, node.Colliders.Count).Any(i => _preview.HiddenColliders.Contains((node.Id, i)));
            Gui.CardAction(allShown ? Icon.Eye : Icon.EyeOff, allShown ? "Hide this Object's colliders in the preview" : "Show this Object's colliders in the preview",
                node.Colliders.Count > 0);
            using var card = Gui.Card("##object_colliders", "Colliders", Icon.Physics, null, ArchetypeTones.Body(0));
            if (Gui.TakeCardAction())
                for (int i = 0; i < node.Colliders.Count; i++)
                    if (allShown)
                        _preview.HiddenColliders.Add((node.Id, i));
                    else
                        _preview.HiddenColliders.Remove((node.Id, i));
            int remove = -1;
            for (int i = 0; i < node.Colliders.Count; i++)
                using (Gui.Id(i))
                    if (DrawCollider(driver, node, i))
                        remove = i;
            if (remove >= 0)
                RemoveCollider(driver, node, remove);
            if (node.Colliders.Count == 0)
                Gui.Label("No colliders.");
            if (Gui.Button("Add Collider") || _openAddCollider == 0)
                Gui.OpenPopup(AddColliderPopup);
            if (_openAddCollider >= 0)
                _openAddCollider--;
            Rect button = Gui.ItemRect;
            _addColliderPosition = new Vector2(button.min.x, button.max.y + 2.0f);
            DrawAddCollider(driver, node);
        }

        private void RemoveCollider(ArchetypeToolDriver driver, ArchetypeNodeAsset node, int index)
        {
            for (int i = index; i < node.Colliders.Count; i++)
            {
                Shift(_preview.HiddenColliders, node.Id, i);
                Shift(_colliderFolded, node.Id, i);
                _colliderMeshes.Remove((node.Id, i));
                _colliderMaterials.Remove((node.Id, i));
            }
            node.Colliders.RemoveAt(index);
            driver.Changed();
        }

        private static void Shift(HashSet<(string Node, int Index)> set, string node, int index)
        {
            if (set.Contains((node, index + 1)))
                set.Add((node, index));
            else
                set.Remove((node, index));
        }

        // One collider: a header row (fold arrow, shape, eye, remove) over its fields. Returns whether to remove it.
        private bool DrawCollider(ArchetypeToolDriver driver, ArchetypeNodeAsset node, int index)
        {
            ArchetypeColliderAsset collider = node.Colliders[index];
            (string, int) key = (node.Id, index);
            bool folded = _colliderFolded.Contains(key);
            bool shown = !_preview.HiddenColliders.Contains(key);
            bool removed = false;
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            using (var canvas = Gui.Canvas("##collider", new Vector2(width, RowHeight + 2.0f)))
            {
                Painter draw = canvas.Draw;
                float cy = RowHeight * 0.5f + 1.0f;
                Rect row = Rect.FromXYWH(0.0f, 1.0f, width, RowHeight);
                Result hit = Gui.HitArea("##fold", Rect.FromXYWH(0.0f, 1.0f, width - 48.0f, RowHeight));
                draw.RectFilled(row, Style.Color(hit.Hovered() ? StyleColor.PanelHeaderHover : StyleColor.PanelHeaderBg), 2.0f);
                Color32 dim = Style.Color(StyleColor.TextDim);
                if (folded)
                    draw.TriangleFilled(new Vector2(7.0f, cy - 4.0f), new Vector2(13.0f, cy), new Vector2(7.0f, cy + 4.0f), dim);
                else
                    draw.TriangleFilled(new Vector2(6.0f, cy - 3.0f), new Vector2(14.0f, cy - 3.0f), new Vector2(10.0f, cy + 3.0f), dim);
                Color32 color = collider.Trigger ? ArchetypeTones.Trigger : ArchetypeTones.Body(Math.Max(BodyIndexOf(PhysicsOf(driver), node), 0));
                draw.Icon(ShapeIcon(collider.Shape), new Vector2(24.0f, cy), 12.0f, color);
                string name = _shapeNames[(int)collider.Shape];
                float textY = MathF.Round(cy - Gui.MeasureText(name).y * 0.5f);
                draw.Text(new Vector2(35.0f, textY), Style.Color(StyleColor.Text), name);
                if (collider.Trigger)
                    draw.Text(new Vector2(41.0f + Gui.MeasureText(name).x, textY), ArchetypeTones.Trigger, "Trigger");
                if (hit.Clicked() && !_colliderFolded.Remove(key))
                    _colliderFolded.Add(key);
                Result eye = Gui.HitArea("##eye", Rect.FromXYWH(width - 46.0f, 1.0f, 22.0f, RowHeight));
                Gui.Tooltip(shown ? "Hide this collider in the preview" : "Show this collider in the preview");
                draw.Icon(shown ? Icon.Eye : Icon.EyeOff, new Vector2(width - 35.0f, cy), 12.0f, eye.Hovered() ? Style.Color(StyleColor.Text) : shown ? color : dim);
                if (eye.Clicked() && !_preview.HiddenColliders.Remove(key))
                    _preview.HiddenColliders.Add(key);
                Result trash = Gui.HitArea("##remove", Rect.FromXYWH(width - 23.0f, 1.0f, 22.0f, RowHeight));
                Gui.Tooltip("Remove this collider");
                draw.Icon(Icon.Trash, new Vector2(width - 12.0f, cy), 12.0f, Style.Color(trash.Hovered() ? StyleColor.Text : StyleColor.TextDim));
                removed = trash.Clicked();
            }
            if (!folded)
                DrawColliderFields(driver, node, index, collider);
            Gui.Space(2.0f);
            return removed;
        }

        private void DrawColliderFields(ArchetypeToolDriver driver, ArchetypeNodeAsset node, int index, ArchetypeColliderAsset collider)
        {
            bool changed = false;
            int shape = (int)collider.Shape;
            if (Gui.Combo("Shape", ref shape, _shapeNames))
            {
                collider.Shape = (PhysicsShapeType)shape;
                if (collider.IsMesh && collider.Mesh.Length == 0)
                    UseOwnMesh(node, collider);
                changed = true;
            }
            if (collider.IsMesh)
            {
                if (!_colliderMeshes.TryGetValue((node.Id, index), out CollisionMeshPicker? picker))
                    _colliderMeshes[(node.Id, index)] = picker = new CollisionMeshPicker();
                bool triangles = collider.Shape == PhysicsShapeType.Mesh && node.Body != ArchetypeBody.Dynamic;
                picker.Triangles = triangles;
                string mesh = collider.Mesh, item = collider.MeshItem;
                if (picker.Field("collider_mesh", "Mesh", ref mesh, ref item))
                {
                    (collider.Mesh, collider.MeshItem) = (mesh, item);
                    changed = true;
                }
                if (CollisionMeshDrawer.Problem(collider.Mesh, collider.MeshItem, triangles) is string problem)
                    ChoreoFields.Wrapped("##mesh_problem", problem, Style.Color(StyleColor.IconWarning));
            }
            else if (collider.Shape == PhysicsShapeType.Box)
            {
                if (Vector("Size", collider.Size, 0.01f))
                {
                    for (int i = 0; i < 3; i++)
                        collider.Size[i] = MathF.Max(collider.Size[i], 0.001f);
                    changed = true;
                }
            }
            else
            {
                float radius = collider.Radius;
                if (Number("Radius", ref radius, "m", 0.001f, 0.01f))
                {
                    collider.Radius = radius;
                    changed = true;
                }
                float height = collider.Height;
                if (collider.Shape != PhysicsShapeType.Sphere && Number("Height", ref height, "m", 0.001f, 0.01f))
                {
                    collider.Height = height;
                    changed = true;
                }
            }
            changed |= Vector("Center", collider.Center, 0.01f);
            changed |= Vector("Rotation", collider.Rotation, 0.5f);
            if (!_colliderMaterials.TryGetValue((node.Id, index), out AssetPicker? materials))
                _colliderMaterials[(node.Id, index)] = materials = new AssetPicker();
            string material = collider.Material;
            if (materials.Field("collider_material", "Material", "physicsmaterial", ref material))
            {
                collider.Material = material;
                changed = true;
            }
            bool trigger = collider.Trigger;
            if (Gui.Checkbox("Is Trigger", ref trigger))
            {
                collider.Trigger = trigger;
                changed = true;
            }
            Gui.Tooltip("Reports what enters and leaves instead of colliding");
            if (changed)
                driver.Changed();
        }

        private void DrawAddCollider(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            const float width = 190.0f;
            using var popup = Gui.Popup(AddColliderPopup, _addColliderPosition, new Vector2(width, 0.0f));
            if (!popup.IsOpen)
                return;
            bool mesh = node.Kind == ArchetypeNodeKind.Mesh && node.Model.Length > 0;
            float header = Gui.MeasureText("A").y + 6.0f;
            float height = 6.0f + header * (mesh ? 2.0f : 1.0f) + (RowHeight + 2.0f) * (mesh ? 6.0f : 4.0f) + 2.0f;
            using var canvas = Gui.Canvas("##add_collider_rows", new Vector2(width, height));
            Painter draw = canvas.Draw;
            float y = 4.0f;
            void Header(string text)
            {
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(6.0f, y + 2.0f), Style.Color(StyleColor.TextDim), text);
                y += header;
            }
            void Row(PhysicsShapeType shape, string tip)
            {
                if (ToggleButton.Draw(draw, "##add" + (int)shape, Rect.FromXYWH(4.0f, y, width - 8.0f, RowHeight), ShapeIcon(shape), ArchetypeTones.Body(0),
                        _shapeNames[(int)shape], null, tip, false, true, ToggleDot.None).Clicked())
                {
                    AddCollider(driver, node, shape);
                    Gui.ClosePopup();
                }
                y += RowHeight + 2.0f;
            }
            if (mesh)
            {
                Header("From Mesh");
                Row(PhysicsShapeType.ConvexHull, "The convex hull of this Object's mesh");
                Row(PhysicsShapeType.Mesh, "The triangles of this Object's mesh, for Static and Kinematic bodies");
            }
            Header("Primitive");
            for (PhysicsShapeType shape = PhysicsShapeType.Box; shape <= PhysicsShapeType.Cylinder; shape++)
                Row(shape, mesh ? "Sized to this Object's mesh" : "0.5 m across");
        }

        // Adds a collider sized to the Object's mesh (0.5 m for a proxy); an Object without a body becomes Static.
        public void AddCollider(ArchetypeToolDriver driver, ArchetypeNodeAsset node, PhysicsShapeType shape)
        {
            ArchetypeColliderAsset collider = new() { Shape = shape };
            if (collider.IsMesh)
                UseOwnMesh(node, collider);
            else
                FitToMesh(node, collider);
            node.Colliders.Add(collider);
            if (node.Body == ArchetypeBody.None)
                node.Body = ArchetypeBody.Static;
            driver.Changed();
        }

        // The collision of what the Object draws: its one mesh or submesh when it shows only that, else the whole model.
        private static void UseOwnMesh(ArchetypeNodeAsset node, ArchetypeColliderAsset collider)
        {
            collider.Mesh = node.Model;
            collider.MeshItem = CollisionItemOf(node);
        }

        private static string CollisionItemOf(ArchetypeNodeAsset node)
        {
            IReadOnlyList<AssetItem> submeshes = ModelSubmeshes.Of(node.Model);
            List<string> drawn = submeshes.Where(i => node.Parts.Any(p => !p.Hidden && string.Equals(p.Submesh, i.Guid, StringComparison.OrdinalIgnoreCase)))
                .Select(i => i.Path).ToList();
            if (drawn.Count == 0 || drawn.Count == submeshes.Count || AssetBrowser.Current is not { } browser)
                return string.Empty;
            string mesh = drawn[0].Split('/')[0];
            bool wholeMesh = drawn.All(p => p.Split('/')[0] == mesh) && submeshes.Count(i => i.Path.Split('/')[0] == mesh) == drawn.Count;
            string? wanted = wholeMesh ? mesh : drawn.Count == 1 ? drawn[0] : null;
            return wanted is null ? string.Empty : browser.CollisionItemsOf(node.Model).FirstOrDefault(i => i.Mesh == wanted).ItemGuid ?? string.Empty;
        }

        private static unsafe bool MeshBounds(ArchetypeNodeAsset node, out Vector3 center, out Vector3 size)
        {
            center = default;
            size = new Vector3(0.5f, 0.5f, 0.5f);
            if (node.Kind != ArchetypeNodeKind.Mesh || !ResourceID.TryParse(node.Model, out ResourceID id))
                return false;
            if (Physics.TryGetCollision(id.File, CollisionMeshDrawer.ParseGuid(CollisionItemOf(node)), out CollisionInfo info) && info.BoundsMax.y >= info.BoundsMin.y)
            {
                center = (info.BoundsMin + info.BoundsMax) * 0.5f;
                size = info.BoundsMax - info.BoundsMin;
                return true;
            }
            uint type = Resources.FindType(Resources.ModelType);
            using ResourceHandle model = type != 0 ? Resources.Acquire(type, id) : default;
            if (model.Value == 0 || Resources.Wait(model) != ResourceState.Ready || !Resources.GetModel(model, out ModelInfo bounds))
                return false;
            Vector3 min = new(bounds.BoundsMin[0], bounds.BoundsMin[1], bounds.BoundsMin[2]);
            Vector3 max = new(bounds.BoundsMax[0], bounds.BoundsMax[1], bounds.BoundsMax[2]);
            center = (min + max) * 0.5f;
            size = max - min;
            return true;
        }

        private static void FitToMesh(ArchetypeNodeAsset node, ArchetypeColliderAsset collider)
        {
            MeshBounds(node, out Vector3 center, out Vector3 size);
            float[] extent = { MathF.Max(size.x, 0.01f), MathF.Max(size.y, 0.01f), MathF.Max(size.z, 0.01f) };
            collider.Center = new[] { Tidy(center.x), Tidy(center.y), Tidy(center.z) };
            collider.Size = extent.Select(Tidy).ToArray();
            if (collider.Shape == PhysicsShapeType.Sphere)
            {
                collider.Radius = Tidy(extent.Max() * 0.5f);
                return;
            }
            int axis = extent[1] >= extent.Max() * 0.8f ? 1 : extent[0] >= extent[2] ? 0 : 2;
            if (collider.Shape is PhysicsShapeType.Capsule or PhysicsShapeType.Cylinder)
            {
                collider.Height = Tidy(extent[axis]);
                collider.Radius = Tidy(MathF.Max(extent[(axis + 1) % 3], extent[(axis + 2) % 3]) * 0.5f);
                collider.Rotation = axis switch { 0 => new[] { 0.0f, 0.0f, 90.0f }, 2 => new[] { 90.0f, 0.0f, 0.0f }, _ => new float[3] };
                if (node.Kind == ArchetypeNodeKind.Proxy)
                    collider.Radius = collider.Shape == PhysicsShapeType.Capsule ? 0.15f : 0.25f;
            }
        }

        private static float Tidy(float value) => MathF.Round(value, 4);

        // ------------------------------------------------------------
        // Jointer settings
        // ------------------------------------------------------------
        private void DrawJointType(ArchetypeToolDriver driver, ArchetypeNodeAsset node, string label)
        {
            int type = (int)node.JointType;
            if (Gui.Combo(label, ref type, _jointNames))
                SetJointType(driver, node, (PhysicsJointType)type);
            Gui.Tooltip("How this Object is held by its parent: Fixed never moves, the others let its body move");
        }

        public void SetJointType(ArchetypeToolDriver driver, ArchetypeNodeAsset node, PhysicsJointType type)
        {
            if (node.JointType == type)
                return;
            if (type != PhysicsJointType.Fixed)
            {
                ArchetypeJointAsset old = node.Joint;
                ArchetypeJointAsset joint = ArchetypeJointAsset.For(type);
                joint.Anchor = old.Anchor;
                joint.Axis = old.Axis;
                joint.CollideWithParent = old.CollideWithParent;
                joint.BreakForce = old.BreakForce;
                if (joint.Anchor.All(v => v == 0.0f) && MeshBounds(node, out Vector3 center, out _))
                    joint.Anchor = new[] { Tidy(center.x), Tidy(center.y), Tidy(center.z) };
                node.Joint = joint;
            }
            node.JointType = type;
            driver.Changed();
        }

        private void DrawJointSettings(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            PhysicsJointType type = node.JointType;
            if (node.Parent.Length == 0 || type == PhysicsJointType.Fixed)
                return;
            ArchetypeJointAsset joint = node.Joint;
            ArchetypePhysics physics = PhysicsOf(driver);
            int index = physics.Nodes.FindIndex(n => n.Id == node.Id);
            int link = physics.Joints.FindIndex(j => j.Node == index && !j.Held);
            bool changed = false;
            Gui.Space(4.0f);
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(_jointNames[(int)type]);
            if (link >= 0)
                Gui.PropertyLabel("Connects to", physics.Joints[link].BodyA >= 0 ? $"Body {physics.Joints[link].BodyA + 1}" : "Where the actor is placed");

            changed |= Vector("Anchor", joint.Anchor, 0.01f);
            Gui.Tooltip("Where the joint is, in this Object's own space");
            if (type is PhysicsJointType.Hinge or PhysicsJointType.Slider or PhysicsJointType.Ball)
                Segments("##joint_axis", type == PhysicsJointType.Ball ? "Twist Axis" : "Axis", _axisNames, null, joint.Axis, i =>
                {
                    joint.Axis = i;
                    driver.Changed();
                }, ArchetypeTones.Axes);

            float min = joint.Min, max = joint.Max;
            if (type is PhysicsJointType.Hinge or PhysicsJointType.Slider)
            {
                bool limits = joint.Limits;
                if (Gui.Checkbox("Limits", ref limits))
                {
                    joint.Limits = limits;
                    changed = true;
                }
                if (joint.Limits)
                    changed |= MinMax(ref min, ref max, type == PhysicsJointType.Hinge ? 0.5f : 0.01f);
                Gui.Tooltip(type == PhysicsJointType.Hinge ? "Degrees from the pose above" : "Metres from the pose above");
                int motor = (int)joint.Motor;
                if (Gui.Combo("Motor", ref motor, _motorNames))
                {
                    joint.Motor = (PhysicsMotorMode)motor;
                    changed = true;
                }
                if (joint.Motor != PhysicsMotorMode.Off)
                {
                    bool velocity = joint.Motor == PhysicsMotorMode.Velocity;
                    string unit = type == PhysicsJointType.Hinge ? velocity ? "deg/s" : "deg" : velocity ? "m/s" : "m";
                    float target = joint.Target;
                    changed |= Number("Target", ref target, unit, float.MinValue, type == PhysicsJointType.Hinge ? 0.5f : 0.01f);
                    joint.Target = target;
                    float force = joint.MaxForce;
                    changed |= Number(type == PhysicsJointType.Hinge ? "Max Torque" : "Max Force", ref force, type == PhysicsJointType.Hinge ? "Nm" : "N", 0.0f, 1.0f);
                    joint.MaxForce = force;
                    Gui.Tooltip("The strongest the motor pushes; 0 does nothing");
                }
            }
            else if (type == PhysicsJointType.Ball)
            {
                float swing = joint.Swing;
                changed |= Number("Swing", ref swing, "deg", 0.0f, 0.5f);
                joint.Swing = MathF.Min(swing, 180.0f);
                changed |= MinMax(ref min, ref max, 0.5f, "Twist");
            }
            else if (type == PhysicsJointType.Distance)
            {
                changed |= MinMax(ref min, ref max, 0.01f, "Distance");
                Gui.Tooltip("Metres between the anchor and where it started");
                bool spring = joint.Spring;
                if (Gui.Checkbox("Spring", ref spring))
                {
                    joint.Spring = spring;
                    changed = true;
                }
                if (joint.Spring)
                {
                    float frequency = joint.Frequency, damping = joint.Damping;
                    changed |= Number("Frequency", ref frequency, "Hz", 0.0f, 0.05f);
                    changed |= Number("Damping", ref damping, null, 0.0f, 0.01f);
                    (joint.Frequency, joint.Damping) = (frequency, damping);
                }
            }
            else if (type == PhysicsJointType.Custom)
            {
                for (int i = 0; i < 6; i++)
                {
                    ArchetypeJointAxis axis = joint.Axes[i];
                    int mode = (int)axis.Mode;
                    if (Gui.Combo(_customAxisNames[i], ref mode, _axisModeNames))
                    {
                        axis.Mode = (PhysicsAxisMode)mode;
                        if (axis.Mode == PhysicsAxisMode.Limited && axis.Min == 0.0f && axis.Max == 0.0f)
                            (axis.Min, axis.Max) = i < 3 ? (-0.3f, 0.3f) : (-30.0f, 30.0f);
                        changed = true;
                    }
                    if (axis.Mode != PhysicsAxisMode.Limited)
                        continue;
                    float low = axis.Min, high = axis.Max;
                    using (Gui.Id(i))
                        changed |= MinMax(ref low, ref high, i < 3 ? 0.01f : 0.5f, " ");
                    (axis.Min, axis.Max) = (low, high);
                }
            }
            (joint.Min, joint.Max) = (min, max);
            if (type is PhysicsJointType.Hinge or PhysicsJointType.Slider or PhysicsJointType.Ball)
            {
                float friction = joint.Friction;
                changed |= Number("Friction", ref friction, type == PhysicsJointType.Slider ? "N" : "Nm", 0.0f, 0.05f);
                joint.Friction = friction;
            }

            Gui.Space(4.0f);
            using (Gui.Font(FontStyle.Bold))
                Gui.Label("Connection");
            bool collide = joint.CollideWithParent;
            if (Gui.Checkbox("Collide with Parent", ref collide))
            {
                joint.CollideWithParent = collide;
                changed = true;
            }
            float breaks = joint.BreakForce;
            changed |= Number("Break Force", ref breaks, "N", 0.0f, 5.0f);
            joint.BreakForce = breaks;
            Gui.Tooltip("The pull that breaks the joint; 0 never breaks");
            if (changed)
                driver.Changed();
            DrawPhysicsProblems(node);

            if (type is PhysicsJointType.Hinge or PhysicsJointType.Slider or PhysicsJointType.Ball && ArchetypePhysics.HasBody(node) && !_simulating)
            {
                float far = type == PhysicsJointType.Slider ? 0.5f : 180.0f;
                (float low, float high) = type == PhysicsJointType.Ball ? (-joint.Swing, joint.Swing) : joint.Limits && joint.Max > joint.Min ? (joint.Min, joint.Max) : (-far, far);
                Gui.Space(4.0f);
                float preview = Math.Clamp(_jointPreview, low, high);
                if (Gui.Slider("Preview", ref preview, low, high))
                    _jointPreview = preview;
                Gui.Tooltip("Moves it in the preview only; never saved");
            }
        }

        // ------------------------------------------------------------
        // Bodies card
        // ------------------------------------------------------------
        private void DrawBodies(ArchetypeToolDriver? driver)
        {
            if (driver is null || driver.Error is not null)
                return;
            ArchetypePhysics physics = PhysicsOf(driver);
            if (physics.Bodies.Count == 0)
                return;
            Gui.Space(EditorStyle.BarGap);
            using var card = Gui.Card("##object_bodies", "Bodies", Icon.Physics, null, ArchetypeTones.Body(0));
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            float line = MathF.Ceiling(Gui.MeasureText("A").y) + 3.0f;
            int selected = driver.Find(_selected) is { } node ? BodyIndexOf(physics, node) : -1;
            for (int b = 0; b < physics.Bodies.Count; b++)
            {
                ArchetypeBodyGroup body = physics.Bodies[b];
                List<string> texts = new()
                {
                    $"{body.Motion}, {PhysicsProjectSettings.Active.LayerName(body.Layer)}",
                    string.Join(", ", body.Nodes.Select(n => physics.Nodes[n].Name)),
                };
                foreach (ArchetypeJointLink joint in physics.Joints.Where(j => j.BodyB == b))
                    texts.Add($"{(joint.Held ? "Held" : _jointNames[(int)joint.Type])} to {(joint.BodyA >= 0 ? $"Body {joint.BodyA + 1}" : "the placed actor")}");
                float height = 6.0f + line * (texts.Count + 1);
                using (Gui.Id(b))
                using (var canvas = Gui.Canvas("##body_row", new Vector2(width, height)))
                {
                    Painter draw = canvas.Draw;
                    Rect row = Rect.FromXYWH(0.0f, 0.0f, width, height);
                    Result hit = Gui.HitArea("##body", row);
                    Gui.Tooltip(string.Join("\n", texts) + (body.MovesActor ? "\nThe placed actor follows this body" : string.Empty));
                    draw.RectFilled(row, new Color32(255, 255, 255, (byte)((b & 1) == 1 ? 12 : 3)));
                    if (hit.Hovered())
                        draw.RectFilled(row, new Color32(255, 255, 255, 10));
                    if (b == selected)
                    {
                        draw.RectFilled(row, new Color32(255, 255, 255, 14));
                        EditorStyle.SelectionBar(draw, 0.0f, height);
                    }
                    draw.RectFilled(Rect.FromXYWH(8.0f, 3.0f + line * 0.5f - 4.0f, 8.0f, 8.0f), ArchetypeTones.Body(b), 2.0f);
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(22.0f, 3.0f), Style.Color(StyleColor.Text), $"Body {b + 1}");
                    if (body.Nodes.Count > 1)
                    {
                        Vector2 chip = Gui.MeasureText("Compound");
                        Rect pill = Rect.FromXYWH(width - chip.x - 14.0f, 3.0f, chip.x + 10.0f, chip.y + 1.0f);
                        draw.RectFilled(pill, new Color32(24, 25, 28, 255), 3.0f);
                        draw.Text(new Vector2(pill.min.x + 5.0f, pill.min.y), Style.Color(StyleColor.TextDim), "Compound");
                    }
                    for (int i = 0; i < texts.Count; i++)
                        draw.Text(new Vector2(22.0f, 3.0f + line * (i + 1)), Style.Color(i == 1 ? StyleColor.Text : StyleColor.TextDim), Fit(texts[i], width - 28.0f));
                    if (hit.Clicked())
                        _selected = physics.Nodes[body.Nodes[0]].Id;
                }
            }
        }

        private static string Fit(string text, float width)
        {
            if (Gui.MeasureText(text).x <= width)
                return text;
            int length = text.Length;
            while (length > 1 && Gui.MeasureText(text[..length] + "...").x > width)
                length--;
            return text[..length] + "...";
        }
    }

    // Colours of physics in the Archetype Editor: one tone per body, triggers and Jointers.
    internal static class ArchetypeTones
    {
        private static readonly Color32[] _bodies =
        {
            new(124, 196, 127, 255), new(109, 179, 242, 255), new(186, 144, 238, 255), new(236, 132, 98, 255), new(92, 208, 196, 255),
        };

        public static readonly Color32 Trigger = new(242, 184, 64, 255);
        public static readonly Color32 Joint = new(255, 143, 214, 255);
        public static readonly Color32[] Axes = { new(224, 85, 85, 255), new(108, 192, 112, 255), new(90, 141, 224, 255) };

        public static Color32 Body(int index) => _bodies[index % _bodies.Length];
    }
}
