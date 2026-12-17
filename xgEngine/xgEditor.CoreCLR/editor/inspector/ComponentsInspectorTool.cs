// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The components of the selected actor as Ribbon-style cards, with fields drawn by PropertyDrawers (built-in ones, or
    // a project's own from its Editor scripts). A vertical tab strip on the side away from the dock edge shows All (every
    // card), one tab per component (its [ComponentIcon]) and + (Add Component). Edits apply immediately to the live
    // components, which may belong to any CoreCLR module. The actor's data is a ComponentsDriver (kept while the actor
    // stays selected); tabs, folds and the Add Component search are each Inspector's ComponentsViewState.
    [InspectorTool("Components", Icon = "Inspector", Priority = 1000, Tooltip = "Components of the selected actor")]
    public sealed class ComponentsInspectorTool : IInspectorTool
    {
        private const float ActorIconBox = 40.0f;
        private const float ActorIconSize = 28.0f;

        private static readonly IReadOnlyList<object> _none = Array.Empty<object>();

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.OfType<ActorID>().Count() >= 2 ? ToolUsability.NotApplicable : ToolUsability.Usable;

        public object? DriverKey(ToolSelection selection) => selection.Last<ActorID>();

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.Last<ActorID>() is ActorID actor ? new ComponentsDriver(actor) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            ComponentsViewState view = context.View.State<ComponentsViewState>();
            ComponentsDriver? driver = context.Driver as ComponentsDriver;
            bool hasActor = driver is { Exists: true };
            if (!hasActor)
                driver = null;
            if (driver is not null && view.LockWhenShowing)
            {
                view.LockWhenShowing = false;
                context.LockAndFocus();
            }
            if (driver is null)
            {
                view.Shown = 0;
                if (!view.KeepTab)
                    view.Tab = 0;
            }
            else
            {
                if (driver.Actor.Value != view.Shown)
                {
                    view.Shown = driver.Actor.Value;
                    if (!view.KeepTab)
                        view.Tab = 0;
                    view.KeepTab = false;
                }
                if (view.PendingAddType != null)
                {
                    if (driver.AddComponent(view.PendingAddType))
                        view.SelectLast = true;
                    view.PendingAddType = null;
                }
                driver.Refresh();
                if (view.SelectLast)
                {
                    view.Tab = driver.Components.Count;
                    view.SelectLast = false;
                }
            }
            IReadOnlyList<object> components = driver?.Components ?? _none;
            if (driver is not null && view.Tab > components.Count)
                view.Tab = 0;
            if (hasActor && view.OpenAddDelay >= 0 && view.OpenAddDelay-- == 0)
                view.OpenAdd = true;

            bool stripRight = TabStrip.Detect(Gui.PanelPlacement) == PanelSide.Left;
            bool readOnly = driver is not null && ActorEditorState.IsLockedInHierarchy(driver.Actor);
            using (Gui.Horizontal(0.0f))
            {
                if (!stripRight)
                    DrawTabs(view, driver, components, TabEdge.Left, hasActor, readOnly);
                DrawContent(context, view, driver, readOnly);
                if (stripRight)
                    DrawTabs(view, driver, components, TabEdge.Right, hasActor, readOnly);
            }
            DrawAddPopup(view, driver, stripRight);
            DrawCopyPopup(view);
            if (driver is not null && view.MenuHookFrames >= 0 && ++view.MenuHookFrames == 240
                && int.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_COMPONENT_MENU"), out int hookIndex) && hookIndex >= 0 && hookIndex < components.Count)
            {
                view.MenuHookFrames = -1;
                view.Menu.Open(new ContextMenuContext(ComponentContextMenu.Source, new object[] { driver.Actor, components[hookIndex] }, driver), new Vector2(view.AddTab.max.x + 40.0f, view.AddTab.min.y - 80.0f));
            }
            view.Menu.OnGUI();
            if (driver is not null && view.IconHookFrames >= 0 && ++view.IconHookFrames == 170 && IconPicker.ParseHook() is { Target: "inspector" } iconHook)
            {
                view.IconHookFrames = -1;
                OpenIconPicker(view, driver.Actor, new Vector2(40.0f, 60.0f));
                view.IconPicker.Hook(iconHook.Search, iconHook.Pick);
                Debug.Log("[Debug] Icon picker opened from the Inspector");
            }
            view.IconPicker.OnGUI();
        }

        // The actor's icon left of its name: a button that opens the icon picker (not for locked or Composition Actors).
        private static void DrawActorIcon(ComponentsViewState view, ActorID actor)
        {
            bool composed = ArchetypeDriver.IsCompositionActor(actor);
            bool editable = EditorIcons.CanEdit(actor);
            using var canvas = Gui.Canvas("##actor_icon", new Vector2(ActorIconBox, ActorIconBox));
            Painter draw = canvas.Draw;
            Rect box = Rect.FromXYWH(0.0f, 0.0f, ActorIconBox, ActorIconBox);
            Result hit = Gui.HitArea("##actor_icon_hit", box);
            bool hovered = editable && hit.Hovered();
            if (hovered)
            {
                draw.RectFilled(box, Style.Color(StyleColor.ButtonHover), 3.0f);
                draw.Rect(box, Style.Color(StyleColor.Accent), 3.0f);
            }
            ComponentIcon icon = composed ? new ComponentIcon(Icon.Actor, null, HierarchyStyle.Composed) : EditorIcons.OfActor(actor);
            icon.Draw(draw, box.Center, ActorIconSize);
            Gui.Tooltip(composed ? "Composition Actors keep their archetype icon" : editable ? "Click to change the actor's icon" : "The actor is locked");
            if (editable && hit.Clicked())
                OpenIconPicker(view, actor, null);
        }

        // The actor's id in dim text under its name.
        private static void DrawActorId(ActorID actor)
        {
            string text = $"ID {actor.Value}";
            Vector2 size = Gui.MeasureText(text);
            using var canvas = Gui.Canvas("##actor_id", new Vector2(size.x, size.y));
            canvas.Draw.Text(new Vector2(0.0f, 0.0f), Style.Color(StyleColor.TextDim), text);
        }

        private static void OpenIconPicker(ComponentsViewState view, ActorID actor, Vector2? position)
        {
            if (!EditorIcons.CanEdit(actor))
                return;
            ActorID[] targets = Selection.Contains(actor) ? Selection.Actors.ToArray() : new[] { actor };
            view.IconPicker.Open(ActorEditorState.GetIcon(actor), Icon.Actor, icon => EditorIcons.SetActors(targets, icon), position);
        }

        private static void OpenComponentMenu(ComponentsViewState view, ComponentsDriver driver, object component) =>
            view.Menu.Open(new ContextMenuContext(ComponentContextMenu.Source, new object[] { driver.Actor, component }, driver));

        // ------------------------------------------------------------
        // Copy value (read-only actors)
        // ------------------------------------------------------------
        private static void RequestCopy(ComponentsViewState view, string label, string text)
        {
            view.CopyLabel = label;
            view.CopyText = text;
            view.OpenCopy = true;
        }

        private static void DrawCopyPopup(ComponentsViewState view)
        {
            const string id = "inspector_copy_value";
            if (view.OpenCopy)
            {
                view.OpenCopy = false;
                view.CopyPosition = Gui.MousePosition;
                Gui.OpenPopup(id);
            }
            using var popup = Gui.Popup(id, view.CopyPosition, new Vector2(ContextMenu.Width, 0.0f));
            if (!popup.IsOpen || view.CopyText is not string text)
                return;
            using var canvas = Gui.Canvas("##copy_rows", new Vector2(ContextMenu.Width, ContextMenu.RowHeight + ContextMenu.Padding * 2.0f));
            Rect row = Rect.FromXYWH(ContextMenu.Padding, ContextMenu.Padding, ContextMenu.Width - ContextMenu.Padding * 2.0f, ContextMenu.RowHeight);
            if (ToggleButton.Draw(canvas.Draw, "##copy", row, Icon.File, null, "Copy Value", null, $"{view.CopyLabel}: {text}", false, true, ToggleDot.None).Clicked())
            {
                Gui.SetClipboard(text);
                Debug.Log($"[Debug] Inspector copied {view.CopyLabel}: {text}");
                Gui.ClosePopup();
            }
        }

        // ------------------------------------------------------------
        // Tabs
        // ------------------------------------------------------------
        private static void DrawTabs(ComponentsViewState view, ComponentsDriver? driver, IReadOnlyList<object> components, TabEdge edge, bool hasActor, bool readOnly)
        {
            List<SideTab> tabs = new(components.Count + 1)
            {
                new SideTab("All components", Icon.Cards)
                {
                    DrawIcon = (draw, center) => new ComponentIcon(Icon.Cards, null, Style.Color(StyleColor.Icon)).Draw(draw, center, SideTabs.IconSize),
                },
            };
            bool reorder = driver is { CanReorder: true } && !readOnly;
            bool pinned = components.Count > 0 && ComponentOrder.IsTransform(components[0]);
            for (int i = 0; i < components.Count; i++)
            {
                Type type = TypeBridge.ToEditor(components[i].GetType());
                ComponentIcon icon = ComponentIcons.Get(type);
                tabs.Add(new SideTab(SerializedProperty.Nicify(type.Name), Icon.Script)
                {
                    DrawIcon = (draw, center) => icon.Draw(draw, center, SideTabs.IconSize),
                    DividerBefore = i == 0,
                    Draggable = reorder && !(pinned && i == 0) && components.Count > 1,
                });
            }
            bool canAdd = hasActor && !readOnly;
            SideTab add = new(canAdd ? "Add Component" : readOnly ? "The actor is locked" : "Select an actor to add components", Icon.Plus) { Enabled = canAdd };
            int selected = view.Tab;
            SideTabsResult result = SideTabs.Draw("##inspector_tabs", 0.0f, edge, tabs, ref selected, add, view.Drag?.TabSlot ?? -1);
            view.Tab = selected;
            view.AddTab = result.TrailingRect;
            if (result.DragStarted > 0 && view.Drag is null && driver is not null)
                view.Drag = ComponentDrag.Start(components, view.Units, result.DragStarted - 1, true, Gui.MousePosition);
            else if (view.Drag is { FromTab: true, HoldFrames: < 0 } drag && result.Hovered && result.HoverSlot >= 1)
                drag.TrackTabs(result.HoverSlot);
            if (result.RightClicked > 0 && driver is not null)
                OpenComponentMenu(view, driver, components[result.RightClicked - 1]);
            if (result.TrailingClicked)
                view.OpenAdd = true;
        }

        // ------------------------------------------------------------
        // Cards
        // ------------------------------------------------------------
        private static void DrawContent(InspectorToolContext context, ComponentsViewState view, ComponentsDriver? driver, bool readOnly)
        {
            using var area = Gui.ScrollArea("##inspector_content", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));

            using (Gui.Horizontal())
            {
                if (driver is not null)
                {
                    DrawActorIcon(view, driver.Actor);
                    using (Gui.Vertical())
                    {
                        using (Gui.Horizontal())
                        {
                            DrawActiveToggle(driver.Actor, readOnly);
                            if (readOnly)
                                DrawLockedMark();
                            using (Gui.Font(FontStyle.Bold))
                                Gui.Label(driver.Name);
                        }
                        DrawActorId(driver.Actor);
                    }
                    Gui.FlexibleSpace();
                    if (readOnly)
                        Gui.Label("read only");
                }
                else
                {
                    Gui.Label(context.Locked ? "The locked selection has no actor." : "Select an actor in the Hierarchy.");
                    Gui.FlexibleSpace();
                }
                context.DrawLock();
            }
            if (driver is null)
                return;
            PrefabBar.Draw(driver.Actor);
            Gui.Space(2.0f);

            IReadOnlyList<object> components = driver.Components;
            if (components.Count == 0)
            {
                Gui.Label("No components.");
                return;
            }

            EditorGUI.RowContext = readOnly ? (label, text) => RequestCopy(view, label, text) : null;
            bool reorder = driver.CanReorder && !readOnly && components.Count > 1;
            bool pinned = ComponentOrder.IsTransform(components[0]);
            ComponentDrag? live = UpdateDrag(view, driver, reorder);
            ComponentDrag? drag = view.Tab == 0 ? live : null;
            while (view.Units.Count < components.Count)
                view.Units.Add(default);
            if (view.Units.Count > components.Count)
                view.Units.RemoveRange(components.Count, view.Units.Count - components.Count);
            Dictionary<string, int> seen = new();
            int startDrag = -1;
            int placed = 0;
            PrefabOverlay.BeginActor(driver.Actor);
            for (int i = 0; i < components.Count; i++)
            {
                if (view.Tab != 0 && view.Tab != i + 1)
                    continue;
                object component = components[i];
                if (view.Tab == 0 && PrefabOverlay.HiddenByLens(driver.Actor, component))
                    continue;
                Type type = TypeBridge.ToEditor(component.GetType());
                string typeKey = TypeBridge.KeyOf(type);
                int occurrence = seen.TryGetValue(typeKey, out int count) ? count : 0;
                seen[typeKey] = occurrence + 1;
                if (drag is not null)
                {
                    if (i == drag.From)
                        continue;
                    if (placed++ == drag.To)
                    {
                        ComponentDrag.DrawSlot(drag.Height);
                        Gui.Space(2.0f);
                    }
                }
                ComponentIcon icon = ComponentIcons.Get(type);
                string title = SerializedProperty.Nicify(type.Name);
                using (Gui.Id(i))
                {
                    if (view.Tab == 0)
                    {
                        string key = occurrence == 0 ? typeKey : $"{typeKey}#{occurrence}";
                        bool open = !view.Open.TryGetValue(key, out bool stored) || stored;
                        SetScriptAction(component);
                        Gui.CardDrag(reorder && drag is null && !(pinned && i == 0));
                        Gui.CardMenu("Component options");
                        using (var card = Gui.Card("##card", title, icon.Icon, icon.Texture, icon.Color, ref open))
                        {
                            TakeScriptAction(component);
                            if (Gui.TakeCardRightClick() || Gui.TakeCardMenu())
                                OpenComponentMenu(view, driver, component);
                            if (Gui.TakeCardDrag())
                                startDrag = i;
                            if (card.IsOpen)
                                DrawBody(view, driver, component, readOnly);
                        }
                        Rect cardRect = Gui.ItemRect;
                        view.Open[key] = open;
                        if (open)
                            DrawPreview(type, component, driver.Actor);
                        view.Units[i] = new Rect(cardRect.min, new Vector2(cardRect.max.x, MathF.Max(cardRect.max.y, Gui.ItemRect.max.y)));
                    }
                    else
                    {
                        SetScriptAction(component);
                        Gui.CardMenu("Component options");
                        using var card = Gui.Card("##card", title, icon.Icon, icon.Texture, icon.Color);
                        TakeScriptAction(component);
                        if (Gui.TakeCardRightClick() || Gui.TakeCardMenu())
                            OpenComponentMenu(view, driver, component);
                        DrawBody(view, driver, component, readOnly);
                    }
                    if (view.Tab != 0)
                        DrawPreview(type, component, driver.Actor);
                }
                Gui.Space(2.0f);
            }
            if (drag is not null)
            {
                if (placed == drag.To)
                    ComponentDrag.DrawSlot(drag.Height);
                drag.DrawGhost(drag.HoldFrames >= 0 ? new Vector2(0.0f, drag.SlotTop + drag.GrabY + 16.0f) : Gui.MousePosition);
            }
            if (startDrag >= 0 && view.Drag is null)
                view.Drag = ComponentDrag.Start(components, view.Units, startDrag, false, Gui.MousePosition);
            UpdateDragHook(view, driver, components);
            PrefabOverlay.UpdateHook(Rect.FromXYWH(Gui.CursorPosition.x, Gui.CursorPosition.y, 10.0f, 10.0f));
            PrefabOverlay.End();
            PrefabOverlay.OnGUI();
        }

        // Follows the mouse, drops on release (Escape cancels). Called in the content's draw space before the cards.
        private static ComponentDrag? UpdateDrag(ComponentsViewState view, ComponentsDriver driver, bool reorder)
        {
            if (view.Drag is not ComponentDrag drag)
                return null;
            IReadOnlyList<object> components = driver.Components;
            if (!reorder || drag.From >= components.Count || !ReferenceEquals(components[drag.From], drag.Component) || Gui.KeyPressed(Key.Escape, false))
            {
                view.Drag = null;
                return null;
            }
            if (drag.HoldFrames >= 0)
            {
                if (drag.HoldFrames-- > 0)
                    return drag;
            }
            else if (Gui.MouseDown(0))
            {
                if (!drag.FromTab || Gui.MousePosition.x >= 0.0f)
                    drag.TrackCards(Gui.MousePosition);
                return drag;
            }
            view.Drag = null;
            if (drag.To != drag.From)
            {
                object? shown = view.Tab > 0 && view.Tab <= components.Count ? components[view.Tab - 1] : null;
                if (driver.MoveComponent(drag.From, drag.To) && shown is not null)
                    view.Tab = IndexOf(driver.Components, shown) + 1;
            }
            return null;
        }

        private static int IndexOf(IReadOnlyList<object> components, object component)
        {
            for (int i = 0; i < components.Count; i++)
                if (ReferenceEquals(components[i], component))
                    return i;
            return -1;
        }

        // XG_UI_TEST_COMPONENT_DRAG=<from>:<to>[:hold]: shows a drag at that drop index (held for a screenshot), then drops it.
        private static void UpdateDragHook(ComponentsViewState view, ComponentsDriver driver, IReadOnlyList<object> components)
        {
            if (view.DragHookFrames < 0 || ++view.DragHookFrames != 200)
                return;
            view.DragHookFrames = -1;
            string[] parts = (Environment.GetEnvironmentVariable("XG_UI_TEST_COMPONENT_DRAG") ?? string.Empty).Split(':');
            if (parts.Length < 2 || !int.TryParse(parts[0], out int from) || !int.TryParse(parts[1], out int to) || from < 0 || from >= components.Count)
                return;
            ComponentDrag drag = ComponentDrag.Start(components, view.Units, from, false, view.Units.Count > from ? view.Units[from].min + new Vector2(20.0f, 11.0f) : default);
            drag.To = Math.Clamp(to, drag.First, components.Count - 1);
            drag.HoldFrames = parts.Length > 2 && parts[2] == "hold" ? 100000 : 120;
            view.Drag = drag;
            Debug.Log($"[Debug] Inspector drag hook: {drag.Title} from {from} to {drag.To} (tab slot {drag.TabSlot})");
        }

        // The Open Script button on a component card's header: dim for engine components, which have no project script.
        private static void SetScriptAction(object component)
        {
            Type type = component.GetType();
            ScriptLocator.ScriptFile? script = ScriptLocator.Find(type);
            string tooltip = script is { } file
                ? $"Open {Path.GetFileName(file.FullPath)} in the script editor"
                : ScriptLocator.IsProjectType(type) ? $"No script under Assets declares {type.Name}" : "Engine component: no project script";
            Gui.CardAction(Icon.Code, tooltip, script is not null);
        }

        private static void TakeScriptAction(object component)
        {
            if (Gui.TakeCardAction() && ScriptLocator.Find(component.GetType()) is { } script)
                ScriptEditor.Open(script.FullPath, script.Line);
        }

        // The optional preview card under a component's card (ComponentEditors.Preview). The component may come from
        // another load context (a project's), so the actor comes from the driver rather than a cast to Component.
        private static void DrawPreview(Type type, object component, ActorID actor)
        {
            IComponentPreview? preview = ComponentEditors.Preview(type);
            if (preview is null || actor == ActorID.InvalidID)
                return;
            Gui.Space(2.0f);
            using var card = Gui.Card("##preview", preview.Title, preview.Icon, null, Style.Color(StyleColor.TextDim));
            preview.OnGUI(actor, component);
        }

        // The amber lock in front of a locked actor's name.
        private static void DrawActiveToggle(ActorID actor, bool readOnly)
        {
            bool active = ActorTree.IsActiveSelf(actor);
            bool before = active;
            using (Gui.Disabled(readOnly))
            {
                if (Gui.Checkbox("##actor_active", ref active) && active != before)
                    SetActive(actor, active);
            }
            Gui.Tooltip(ActorTree.IsActiveInHierarchy(actor) || !active
                ? "Active: an inactive actor and everything under it stop updating, drawing and simulating."
                : "Active, but a parent is inactive, so this actor is inactive in the hierarchy.");
        }

        internal static void SetActive(ActorID actor, bool active)
        {
            if (!ActorTree.SetActive(actor, active))
                return;
            Debug.Log($"[Debug] Inspector set {ActorTree.GetName(actor)} {(active ? "active" : "inactive")}");
        }

        private static void DrawLockedMark()
        {
            using var canvas = Gui.Canvas("##locked_mark", new Vector2(16.0f, Gui.MeasureText("A").y));
            canvas.Draw.Icon(Icon.Lock, new Vector2(8.0f, canvas.Size.y * 0.5f), 12.0f, HierarchyStyle.Lock);
            Gui.Tooltip("Locked in the Hierarchy: the actor can be browsed and copied, not edited");
        }

        private static void DrawBody(ComponentsViewState view, ComponentsDriver driver, object component, bool readOnly)
        {
            using var disabled = Gui.Disabled(readOnly);
            if (component is Transform transform)
            {
                DrawTransform(view, transform, readOnly);
                return;
            }
            PrefabOverlay.BeginComponent(driver.Actor, component);
            SerializedObject serialized = driver.Serialized(component);
            if (DataSetAccess.Of(component) is DataSetAccess set)
            {
                if (serialized.Properties.Count > 0)
                    EditorGUI.ObjectFields(serialized);
                DrawData(set, driver.Actor, readOnly);
                InspectorButtons.Draw(driver.Actor, component, readOnly);
                return;
            }
            DrawFields(serialized);
            InspectorButtons.Draw(driver.Actor, component, readOnly);
        }

        private static void DrawData(DataSetAccess set, ActorID actor, bool readOnly)
        {
            int count = set.Count;
            for (int i = 0; i < count; i++)
            {
                object? boxed = set.GetData(i);
                PrefabOverlay.BeginData(i);
                IComponentDataEditor? editor = ComponentEditors.DataEditor(set.DataType(i));
                if (editor is not null && boxed is not null)
                {
                    object result;
                    using (Gui.Id(1000 + i))
                        result = editor.OnGUI(actor, boxed);
                    if (!readOnly && !ReferenceEquals(result, boxed))
                        set.SetData(i, result);
                    continue;
                }
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(SerializedProperty.Nicify(set.DataType(i).Name));
                if (boxed is null)
                {
                    Gui.Label("Not available.");
                    continue;
                }
                using (Gui.Id(1000 + i))
                    EditorGUI.ObjectFields(new SerializedObject(boxed));
                set.SetData(i, boxed);
            }
            PrefabOverlay.EndData();
        }

        private static bool TransformField(string label, ref Vector3 value, NumberFieldStyle style, float speed)
        {
            Span<float> v = stackalloc float[3] { value.x, value.y, value.z };
            if (!Gui.Field(label, v, style, speed))
                return false;
            value = new Vector3(v[0], v[1], v[2]);
            return true;
        }

        private static void DrawTransform(ComponentsViewState view, Transform transform, bool readOnly)
        {
            if (!transform.IsValid)
            {
                Gui.Label("The transform was removed.");
                return;
            }
            if (ArchetypeDriver.IsCompositionActor(transform.ActorID))
            {
                using (Gui.Horizontal(4.0f))
                {
                    using (var mark = Gui.Canvas("##jointer_mark", new Vector2(16.0f, Gui.MeasureText("A").y)))
                        mark.Draw.Icon(Icon.Link, new Vector2(8.0f, mark.Size.y * 0.5f), 12.0f, HierarchyStyle.Composed);
                    Gui.Label($"Driven by {ActorTree.GetName(ArchetypeDriver.CompositionOwner(transform.ActorID))}'s archetype Jointer (edits snap back)");
                }
            }
            TransformData local = transform.Local;
            Quaternion rotation = local.Rotation;
            if (view.EulerActor != transform.ActorID.Value || !SameRotation(view.EulerSource, rotation))
            {
                view.Euler = Transform.ToEuler(rotation);
                view.EulerSource = rotation;
                view.EulerActor = transform.ActorID.Value;
            }

            Vector3 position = local.Position;
            Vector3 euler = view.Euler;
            Vector3 scale = local.Scale;
            bool changed = false;
            Gui.TakeRowRightClick();
            (Vector2 At, float Width) row = (Gui.CursorPosition, Gui.AvailableSize.x);
            if (TransformField("Position", ref position, NumberFieldStyle.Tagged("x,y,z"), 0.1f))
            {
                local.Position = position;
                changed = true;
            }
            if (TransformRow(row, "position") && readOnly)
                RequestCopy(view, "Position", EditorGUI.ValueText(position));
            row = (Gui.CursorPosition, Gui.AvailableSize.x);
            if (TransformField("Rotation", ref euler, NumberFieldStyle.Ranged(-180.0f, 180.0f, "x,y,z"), 0.5f))
            {
                view.Euler = euler;
                view.EulerSource = Transform.FromEuler(euler);
                local.Rotation = view.EulerSource;
                changed = true;
            }
            if (TransformRow(row, "rotation") && readOnly)
                RequestCopy(view, "Rotation", EditorGUI.ValueText(euler));
            row = (Gui.CursorPosition, Gui.AvailableSize.x);
            if (TransformField("Scale", ref scale, NumberFieldStyle.Tagged("x,y,z"), 0.01f))
            {
                local.Scale = scale;
                changed = true;
            }
            if (TransformRow(row, "scale") && readOnly)
                RequestCopy(view, "Scale", EditorGUI.ValueText(scale));
            if (changed && !readOnly)
                transform.Local = local;

            Vector3 world = transform.Position;
            Gui.PropertyLabel("World position", $"{world.x:0.###}, {world.y:0.###}, {world.z:0.###}");
        }

        // Takes the row's right-click and gives the prefab overlay the row; true when the click is still unhandled.
        private static bool TransformRow((Vector2 At, float Width) row, string field)
        {
            bool rightClicked = Gui.TakeRowRightClick();
            Rect rect = new(row.At, new Vector2(row.At.x + row.Width, MathF.Max(Gui.CursorPosition.y - 2.0f, row.At.y + 4.0f)));
            return !PrefabOverlay.Row(rect, PrefabResolved.TransformComponent, field, rightClicked) && rightClicked;
        }

        private static bool SameRotation(Quaternion a, Quaternion b)
        {
            const float epsilon = 1e-5f;
            return MathF.Abs(a.x - b.x) < epsilon && MathF.Abs(a.y - b.y) < epsilon && MathF.Abs(a.z - b.z) < epsilon && MathF.Abs(a.w - b.w) < epsilon;
        }

        private static void DrawFields(SerializedObject serialized)
        {
            if (serialized.Properties.Count == 0 && !InspectorButtons.Has(serialized.Target.GetType()))
                Gui.Label("No visible fields.");
            EditorGUI.ObjectFields(serialized);
        }

        // ------------------------------------------------------------
        // Add Component
        // ------------------------------------------------------------
        private static void DrawAddPopup(ComponentsViewState view, ComponentsDriver? driver, bool stripRight)
        {
            if (view.OpenAdd)
            {
                view.OpenAdd = false;
                view.Picker.Open();
            }
            Rect addTab = view.AddTab;
            Vector2 position = stripRight
                ? new Vector2(addTab.min.x - ComponentPicker.Width - 2.0f, addTab.min.y)
                : new Vector2(addTab.max.x + 2.0f, addTab.min.y);
            ComponentType? picked = view.Picker.Draw(position, driver?.Components ?? _none);
            if (picked is null || driver is null)
                return;
            if (driver.AddComponent(picked.Type))
            {
                if (picked.Type == typeof(Transform))
                    view.SelectTab(1);
                else
                    view.SelectLast = true;
            }
            else
                Debug.LogError($"[Inspector] Could not add {picked.Name} to {driver.Name}.");
        }
    }
}
