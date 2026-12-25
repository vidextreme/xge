// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Two or more selected actors: the components every one of them has (the k-th component of a type paired by index),
    // fields showing a dash where the actors differ, and edits written to all of them. Add Component adds to every actor
    // that lacks the type; Remove Component removes it from all, after asking. Locked actors make the cards read-only.
    [InspectorTool("Actors", Icon = "Inspector", Priority = 990, Tooltip = "Components shared by the selected actors")]
    public sealed class MultiActorInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.OfType<ActorID>().Count() >= 2 ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => MultiActorDriver.KeyOf(selection.Items<ActorID>());

        public IToolDriver? CreateDriver(ToolSelection selection) => new MultiActorDriver(selection.Items<ActorID>().ToArray());

        public void OnInspectorGUI(InspectorToolContext context)
        {
            if (context.Driver is not MultiActorDriver driver)
                return;
            MultiActorViewState view = context.View.State<MultiActorViewState>();
            driver.Refresh();
            using var area = Gui.ScrollArea("##multi_content", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));
            ActorID[] actors = driver.Actors;
            bool readOnly = actors.Any(ActorEditorState.IsLockedInHierarchy);
            int groups = context.Selection.Items<GroupRef>().Count();
            using (Gui.Horizontal())
            {
                using (Gui.Vertical())
                {
                    using (Gui.Font(FontStyle.Bold))
                        Gui.Label($"{actors.Length} actors");
                    string names = string.Join(", ", actors.Take(6).Select(ActorTree.GetName)) + (actors.Length > 6 ? $" and {actors.Length - 6} more" : string.Empty);
                    Gui.Label(groups > 0 ? $"{names} ({groups} group{(groups == 1 ? "" : "s")} not shown)" : names);
                }
                Gui.FlexibleSpace();
                if (readOnly)
                    Gui.Label("read only");
                context.DrawLock();
            }
            Gui.Space(2.0f);
            if (readOnly)
                Gui.Label("Some selected actors are locked; unlock them to edit.");

            int index = 0;
            foreach (MultiActorDriver.Shared shared in driver.Common)
            {
                using (Gui.Id(index++))
                    DrawCard(driver, shared, readOnly);
                Gui.Space(2.0f);
            }
            if (driver.Partial.Count > 0)
                Gui.Label($"Not on every actor: {string.Join(", ", driver.Partial)}");
            Gui.Space(4.0f);
            using (Gui.Disabled(readOnly))
                if (Gui.Button("Add Component"))
                {
                    Rect item = Gui.ItemRect;
                    view.PickerAt = new Vector2(item.min.x, item.max.y + 2.0f);
                    view.Picker.Open();
                }
            if (view.Picker.Draw(view.PickerAt, driver.Common.Select(c => c.Components[0]).ToList()) is ComponentType picked)
                driver.AddToAll(picked.Type);
            UpdateHook(view, driver);
        }

        private static void DrawCard(MultiActorDriver driver, MultiActorDriver.Shared shared, bool readOnly)
        {
            ComponentIcon icon = ComponentIcons.Get(shared.EditorType);
            string title = SerializedProperty.Nicify(shared.EditorType.Name);
            bool isTransform = shared.Components[0] is Transform;
            if (!isTransform)
                Gui.CardMenu("Component options");
            using var card = Gui.Card("##card", title, icon.Icon, icon.Texture, icon.Color);
            if (!isTransform && (Gui.TakeCardMenu() || Gui.TakeCardRightClick()) && !readOnly)
                ConfirmRemove(driver, shared, title);
            using var disabled = Gui.Disabled(readOnly);
            if (isTransform)
            {
                DrawTransforms(shared.Components.Cast<Transform>().ToArray());
                return;
            }
            SerializedObject serialized = new(shared.Components[0], shared.Components.Skip(1).ToArray());
            if (serialized.Properties.Count > 0)
                EditorGUI.ObjectFields(serialized);
            if (DataSetAccess.Of(shared.Components[0]) is DataSetAccess first)
                DrawData(shared.Components, first);
            else if (serialized.Properties.Count == 0)
                Gui.Label("No visible fields.");
        }

        // Data components: each data struct of the first actor, with the others' structs as extra targets. Custom data
        // editors take one actor, so a struct that has one shows only its top-level fields here.
        private static void DrawData(IReadOnlyList<object> components, DataSetAccess first)
        {
            DataSetAccess?[] sets = components.Select(DataSetAccess.Of).ToArray();
            for (int i = 0; i < first.Count; i++)
            {
                object?[] boxed = sets.Select(s => s is not null && i < s.Count ? s.GetData(i) : null).ToArray();
                if (boxed[0] is not object target || boxed.Any(b => b is null))
                    continue;
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(SerializedProperty.Nicify(first.DataType(i).Name));
                SerializedObject serialized = new(target, boxed.Skip(1).Cast<object>().ToArray());
                bool custom = ComponentEditors.DataEditor(first.DataType(i)) is not null;
                using (Gui.Id(1000 + i))
                    foreach (SerializedProperty property in serialized.Properties)
                        if (property.IsShown && (!custom || !property.HasChildren))
                            EditorGUI.PropertyField(property);
                if (custom)
                    Gui.Label("Select one actor for the full editor.");
                for (int s = 0; s < sets.Length; s++)
                    sets[s]!.SetData(i, boxed[s]!);
            }
        }

        // Position, Euler rotation and scale of every transform: mixed elements show a dash, an edit writes only the
        // elements it changed.
        private static void DrawTransforms(Transform[] transforms)
        {
            Transform[] valid = transforms.Where(t => t.IsValid).ToArray();
            if (valid.Length == 0)
                return;
            TransformData[] locals = valid.Select(t => t.Local).ToArray();
            Vector3[] positions = locals.Select(l => l.Position).ToArray();
            Vector3[] eulers = locals.Select(l => Transform.ToEuler(l.Rotation)).ToArray();
            Vector3[] scales = locals.Select(l => l.Scale).ToArray();
            bool changed = false;
            changed |= Row("Position", positions, NumberFieldStyle.Tagged("x,y,z"), 0.1f);
            bool rotated = Row("Rotation", eulers, NumberFieldStyle.Ranged(-180.0f, 180.0f, "x,y,z"), 0.5f);
            changed |= Row("Scale", scales, NumberFieldStyle.Tagged("x,y,z"), 0.01f);
            if (!changed && !rotated)
                return;
            for (int i = 0; i < valid.Length; i++)
            {
                TransformData local = locals[i];
                local.Position = positions[i];
                local.Scale = scales[i];
                if (rotated)
                    local.Rotation = Transform.FromEuler(eulers[i]);
                valid[i].Local = local;
            }
        }

        private static bool Row(string label, Vector3[] values, NumberFieldStyle style, float speed)
        {
            Span<float> v = stackalloc float[3] { values[0].x, values[0].y, values[0].z };
            uint mask = 0;
            foreach (Vector3 other in values)
            {
                mask |= other.x != values[0].x ? 1u : 0u;
                mask |= other.y != values[0].y ? 2u : 0u;
                mask |= other.z != values[0].z ? 4u : 0u;
            }
            Gui.MixedValue(mask);
            bool edited = Gui.Field(label, v, style, speed);
            Gui.MixedValue(0);
            if (!edited)
                return false;
            for (int i = 0; i < values.Length; i++)
                values[i] = new Vector3(v[0] != values[0].x ? v[0] : values[i].x, v[1] != values[0].y ? v[1] : values[i].y, v[2] != values[0].z ? v[2] : values[i].z);
            return true;
        }

        private static void ConfirmRemove(MultiActorDriver driver, MultiActorDriver.Shared shared, string title)
        {
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Component",
                Message = $"Remove {title} from {driver.Actors.Length} actors?",
                Detail = "Each selected actor loses this component and its values.",
                YesLabel = "Remove",
                NoLabel = "Cancel",
                Confirm = () => driver.RemoveFromAll(shared),
            });
        }

        // XG_UI_TEST_MULTI_INSPECT=add=<full type name>|remove=<type name>|set=<type name>.<field>=<value>[,...]: applied
        // 90 draws after the tool shows; logs [Debug] Multi inspector lines.
        private static void UpdateHook(MultiActorViewState view, MultiActorDriver driver)
        {
            if (view.HookFrames < 0 || ++view.HookFrames < 90)
                return;
            view.HookFrames = -1;
            Debug.Log($"[Debug] Multi inspector: {driver.Actors.Length} actors, shared {string.Join(", ", driver.Common.Select(c => c.EditorType.Name))}; partial {string.Join(", ", driver.Partial)}");
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_MULTI_INSPECT") is not { Length: > 0 } spec)
                return;
            foreach (string step in spec.Split(','))
            {
                string[] parts = step.Split('=', 2);
                switch (parts[0])
                {
                    case "add" when parts.Length == 2:
                        Type? type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(parts[1], false)).FirstOrDefault(t => t is not null);
                        Debug.Log($"[Debug] Multi inspector add {parts[1]}: {(type is not null ? driver.AddToAll(type) : 0)} actor(s)");
                        break;
                    case "remove" when parts.Length == 2 && driver.Common.FirstOrDefault(c => c.EditorType.Name == parts[1]) is { } removed:
                        driver.RemoveFromAll(removed);
                        break;
                    case "set" when parts.Length == 2 && parts[1].Split('=') is [var path, var text] && path.Split('.') is [var typeName, var field]
                        && driver.Common.FirstOrDefault(c => c.EditorType.Name == typeName) is { } target:
                    {
                        SerializedObject serialized = new(target.Components[0], target.Components.Skip(1).ToArray());
                        SerializedProperty? property = serialized.FindProperty(field);
                        Debug.Log($"[Debug] Multi inspector {path} mixed before: {property?.HasMixedValue}");
                        if (property is not null)
                            property.Value = Convert.ChangeType(text, property.FieldType, System.Globalization.CultureInfo.InvariantCulture);
                        Debug.Log($"[Debug] Multi inspector {path} mixed after: {property?.HasMixedValue}");
                        break;
                    }
                }
            }
        }
    }

    public sealed class MultiActorViewState
    {
        public readonly ComponentPicker Picker = new();
        public Vector2 PickerAt;
        public int HookFrames;
    }

    // The selected actors and the components they share. Edits apply immediately, so nothing is ever pending.
    public sealed class MultiActorDriver : IToolDriver
    {
        public sealed record Shared(Type EditorType, string Key, IReadOnlyList<object> Components);

        private readonly List<object> _scratch = new();

        public MultiActorDriver(ActorID[] actors) => Actors = actors;

        public ActorID[] Actors { get; private set; }
        public List<Shared> Common { get; } = new();
        public List<string> Partial { get; } = new();

        public static string KeyOf(IEnumerable<ActorID> actors) => "actors:" + string.Join("+", actors.Select(a => (ulong)a.Value).Order());

        public void Refresh()
        {
            Actors = Actors.Where(a => ActorTree.GetName(a).Length > 0).ToArray();
            Common.Clear();
            Partial.Clear();
            if (Actors.Length == 0)
                return;
            List<List<object>> perActor = new();
            foreach (ActorID actor in Actors)
            {
                _scratch.Clear();
                ActorTree.GetComponents(actor, _scratch);
                ComponentOrder.Sort(actor, _scratch);
                perActor.Add(new List<object>(_scratch));
            }
            Dictionary<string, int> seen = new();
            foreach (object component in perActor[0])
            {
                string key = TypeBridge.KeyOf(component.GetType());
                int nth = seen[key] = seen.GetValueOrDefault(key) + 1;
                List<object> matched = new() { component };
                foreach (List<object> others in perActor.Skip(1))
                    if (others.Where(c => TypeBridge.KeyOf(c.GetType()) == key).Skip(nth - 1).FirstOrDefault() is { } match)
                        matched.Add(match);
                if (matched.Count == Actors.Length)
                    Common.Add(new Shared(TypeBridge.ToEditor(component.GetType()), key, matched));
            }
            HashSet<string> common = Common.Select(c => c.Key).ToHashSet();
            foreach (object component in perActor.SelectMany(c => c))
            {
                string name = SerializedProperty.Nicify(TypeBridge.ToEditor(component.GetType()).Name);
                if (!common.Contains(TypeBridge.KeyOf(component.GetType())) && !Partial.Contains(name))
                    Partial.Add(name);
            }
        }

        // Adds the type to every actor that doesn't have it; returns how many got it.
        public int AddToAll(Type type)
        {
            string key = TypeBridge.KeyOf(type);
            int added = 0;
            foreach (ActorID actor in Actors)
            {
                _scratch.Clear();
                ActorTree.GetComponents(actor, _scratch);
                if (_scratch.Any(c => TypeBridge.KeyOf(c.GetType()) == key) || ActorEditorState.IsLockedInHierarchy(actor))
                    continue;
                if (ActorTree.AddComponent(actor, type))
                {
                    added++;
                    SceneManager.Touch(SceneManager.SceneOf(actor));
                }
            }
            Debug.Log($"[Debug] Multi inspector added {SerializedProperty.Nicify(TypeBridge.ToEditor(type).Name)} to {added} actor(s)");
            return added;
        }

        public void RemoveFromAll(Shared shared)
        {
            int removed = 0;
            for (int i = 0; i < shared.Components.Count && i < Actors.Length; i++)
                if (!ActorEditorState.IsLockedInHierarchy(Actors[i]) && ComponentsDriver.Remove(shared.Components[i]))
                {
                    removed++;
                    SceneManager.Touch(SceneManager.SceneOf(Actors[i]));
                }
            Debug.Log($"[Debug] Multi inspector removed {shared.EditorType.Name} from {removed} actor(s)");
        }

        public void Dispose() => Common.Clear();
    }
}
