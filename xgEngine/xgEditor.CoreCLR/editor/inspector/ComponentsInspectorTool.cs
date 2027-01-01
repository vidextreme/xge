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
        private const float MinIdWidth = 60.0f;
        private const float MinNameWidth = 60.0f;
        private const float HeadingNameY = 2.0f;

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
                if (!view.KeepTab && view.Tab is not (VisualsTab or AudioTab))
                    view.Tab = 0;
            }
            else
            {
                if (driver.Actor.Value != view.Shown)
                {
                    view.Shown = driver.Actor.Value;
                    if (!view.KeepTab && !(view.Tab is VisualsTab or AudioTab && HasZone(driver)))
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
            bool instance = driver is not null && PrefabInstances.Of(driver.Actor) is not null;
            if (PrefabBar.OverridesRequested)
            {
                PrefabBar.OverridesRequested = false;
                if (instance)
                    view.Tab = OverridesTab;
            }
            if (view.Tab == OverridesTab && !instance || view.Tab is VisualsTab or AudioTab && driver is not null && !HasZone(driver))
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

        // Right of the actor icon: the bold name (an amber lock before it when locked) with the Active chip at the right end,
        // then the dim id with the layer. The chip shortens its label and the id is cut first.
        private static void DrawActorHeading(ComponentsViewState view, ComponentsDriver driver, ActiveChip.State state, bool readOnly)
        {
            const float lockWidth = 16.0f;
            const float gap = 6.0f;
            string name = driver.Name;
            Vector2 nameSize;
            using (Gui.Font(FontStyle.Bold))
                nameSize = Gui.MeasureText(name);
            using (Gui.Canvas("##actor_heading", new Vector2(0.0f, ActorIconBox))) { }
            Rect heading = Gui.ItemRect;
            Painter draw = Gui.Draw;
            float left = heading.min.x + (readOnly ? lockWidth : 0.0f), width = heading.max.x - left;
            if (readOnly)
            {
                draw.Icon(Icon.Lock, new Vector2(heading.min.x + 7.0f, heading.min.y + HeadingNameY + nameSize.y * 0.5f), 12.0f, HierarchyStyle.Lock);
                Gui.HitArea("##locked_mark", Rect.FromXYWH(heading.min.x, heading.min.y + HeadingNameY, lockWidth, nameSize.y));
                Gui.Tooltip("Locked in the Hierarchy: the actor can be browsed and copied, not edited");
            }
            int label = ActiveChip.Fit(state, width - nameSize.x - gap);
            if (label > 1 && ActiveChip.Width(state, 1) <= width - MinNameWidth - gap)
                label = 1;
            float chipX = MathF.Max(left, heading.max.x - ActiveChip.Width(state, label));
            draw.PushClip(new Rect(new Vector2(left, heading.min.y), new Vector2(chipX - gap, heading.max.y)));
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(left, heading.min.y + HeadingNameY), state == ActiveChip.State.Active ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim),
                    FitText(name, chipX - gap - left));
            draw.PopClip();
            if (ActiveChip.Draw(draw, new Vector2(chipX, heading.min.y + 1.0f), state, label, readOnly) && !readOnly)
                SetActive(driver.Actor, state == ActiveChip.State.Inactive);

            float lineY = heading.max.y - ActiveChip.Height - 1.0f;
            float layerX = view.Node.DrawLayerCapsule(driver.Actor, heading.max.x, lineY, heading.Width - MinIdWidth - gap, readOnly || !NodeHeader.CanEdit(driver.Actor));
            string id = $"ID {driver.Actor.Value}";
            draw.Text(new Vector2(heading.min.x, lineY + (ActiveChip.Height - Gui.MeasureText(id).y) * 0.5f), Style.Color(StyleColor.TextDim), FitText(id, layerX - gap - heading.min.x));
        }

        // text, or its start with "..." when it is wider than width ("" when not even that fits).
        internal static string FitText(string text, float width)
        {
            if (Gui.MeasureText(text).x <= width)
                return text;
            for (int length = text.Length - 1; length > 0; length--)
            {
                string cut = text[..length] + "...";
                if (Gui.MeasureText(cut).x <= width)
                    return cut;
            }
            return string.Empty;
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
            if (ToggleButton.Draw(canvas.Draw, "##copy", row, Icon.Copy, null, "Copy Value", null, $"{view.CopyLabel}: {text}", false, true, ToggleDot.None).Clicked())
            {
                Gui.SetClipboard(text);
                Debug.Log($"[Debug] Inspector copied {view.CopyLabel}: {text}");
                Gui.ClosePopup();
            }
        }

        // ------------------------------------------------------------
        // Tabs
        // ------------------------------------------------------------
        // view.Tab: 0 = All, 1..N = one component, OverridesTab = the prefab Overrides tab (instances only; its side tab
        // sits after All, so component slots shift by one there).
        public const int OverridesTab = -1;
        // The Visuals and Audio tabs of a Mood Zone's mood, after the components.
        public const int VisualsTab = -2;
        public const int AudioTab = -3;

        private static MoodPart PartOf(int tab) => tab == VisualsTab ? MoodPart.Visuals : tab == AudioTab ? MoodPart.Audio : MoodPart.All;

        private static bool HasZone(ComponentsDriver driver) => ComponentData.Has<MoodZoneData>(driver.Actor);

        private static MoodDraft? MoodOf(ComponentsDriver driver) =>
            ComponentData.TryGet(driver.Actor, out MoodZoneData zone) ? MoodDraft.Of(zone.Mood.ToString()) : null;

        private static void DrawMood(ComponentsViewState view, ComponentsDriver driver, bool readOnly)
        {
            if (!HasZone(driver))
                return;
            ActorID actor = driver.Actor;
            MoodDraft? mood = MoodOf(driver);
            MoodCards.Header(mood, SceneManager.SceneOf(actor)?.Name ?? string.Empty, readOnly ? null : guid =>
            {
                if (!ComponentData.Has<MoodZoneData>(actor))
                    return;
                ComponentData.Get<MoodZoneData>(actor).Mood = AssetReference.FromText(guid);
                SceneManager.Touch(SceneManager.SceneOf(actor));
            });
            if (MoodZoneNotes.MixesWith(actor) is string note)
                KitGui.WrappedLabel(note);
            if (mood is not null)
                MoodCards.Draw(mood, view.Mood, PartOf(view.Tab));
        }

        private static void DrawTabs(ComponentsViewState view, ComponentsDriver? driver, IReadOnlyList<object> components, TabEdge edge, bool hasActor, bool readOnly)
        {
            List<SideTab> tabs = new(components.Count + 2)
            {
                new SideTab("All components", Icon.Cards)
                {
                    DrawIcon = (draw, center) => new ComponentIcon(Icon.Cards, null, Style.Color(StyleColor.Icon)).Draw(draw, center, SideTabs.IconSize),
                },
            };
            PrefabInstance? instance = driver is not null ? PrefabInstances.Of(driver.Actor) : null;
            int offset = instance is not null ? 1 : 0;
            if (instance is not null)
            {
                int count = instance.Overrides.Count;
                tabs.Add(new SideTab(count == 0 ? "Overrides: the instance matches its prefab" : $"Overrides: {count} change(s) from {instance.Name}", Icon.Prefab)
                {
                    DrawIcon = (draw, center) =>
                    {
                        draw.Icon(Icon.Prefab, center, SideTabs.IconSize, PrefabStyle.Prefab);
                        if (count > 0)
                            draw.CircleFilled(center + new Vector2(6.0f, -6.0f), 3.0f, PrefabStyle.Instance);
                    },
                });
            }
            bool reorder = driver is { CanReorder: true } && !readOnly;
            bool pinned = components.Count > 0 && ComponentOrder.IsTransform(components[0]);
            for (int i = 0; i < components.Count; i++)
            {
                Type type = TypeBridge.ToEditor(components[i].GetType());
                ComponentIcon icon = EditorIcons.OfComponent(type, driver?.Actor ?? default);
                tabs.Add(new SideTab(SerializedProperty.Nicify(type.Name), Icon.Script)
                {
                    DrawIcon = (draw, center) => icon.Draw(draw, center, SideTabs.IconSize),
                    DividerBefore = i == 0 && offset == 0,
                    Draggable = reorder && !(pinned && i == 0) && components.Count > 1,
                });
            }
            bool canAdd = hasActor && !readOnly;
            SideTab add = new(canAdd ? "Add Component" : readOnly ? "The actor is locked" : "Select an actor to add components", Icon.Plus) { Enabled = canAdd };
            if (offset > 0 && tabs.Count > 2)
                tabs[2].DividerBefore = true;
            int visuals = -1;
            if (driver is not null && HasZone(driver))
            {
                visuals = tabs.Count;
                MoodDraft? mood = MoodOf(driver);
                tabs.Add(MoodCards.VisualsTab(mood));
                tabs.Add(MoodCards.AudioTab(mood));
            }
            int selected = view.Tab == VisualsTab ? Math.Max(visuals, 0) : view.Tab == AudioTab ? Math.Max(visuals + 1, 0) : view.Tab == OverridesTab ? 1 : view.Tab == 0 ? 0 : view.Tab + offset;
            int dropSlot = view.Drag?.TabSlot is int slot and >= 0 ? slot + offset : -1;
            SideTabsResult result = SideTabs.Draw("##inspector_tabs", 0.0f, edge, tabs, ref selected, add, dropSlot);
            view.Tab = selected == 0 ? 0 : selected == visuals ? VisualsTab : visuals >= 0 && selected == visuals + 1 ? AudioTab : offset > 0 && selected == 1 ? OverridesTab : selected - offset;
            view.AddTab = result.TrailingRect;
            if (result.DragStarted - offset > 0 && view.Drag is null && driver is not null)
                view.Drag = ComponentDrag.Start(components, view.Units, result.DragStarted - offset - 1, true, Gui.MousePosition);
            else if (view.Drag is { FromTab: true, HoldFrames: < 0 } drag && result.Hovered && result.HoverSlot - offset >= 1)
                drag.TrackTabs(Math.Min(result.HoverSlot - offset, components.Count + 1));
            if (result.RightClicked - offset > 0 && (visuals < 0 || result.RightClicked < visuals) && driver is not null)
                OpenComponentMenu(view, driver, components[result.RightClicked - offset - 1]);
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
            if (context.Locked && driver is not null)
                Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, view.Node.Bottom)), InspectorPanel.LockHeaderTint);

            float headerTop = 0.0f;
            using (Gui.Horizontal())
            {
                if (driver is not null)
                {
                    ActiveChip.State state = ActiveChip.StateOf(driver.Actor);
                    DrawActorIcon(view, driver.Actor);
                    headerTop = Gui.ItemRect.min.y;
                    DrawActorHeading(view, driver, state, readOnly);
                }
                else
                {
                    Gui.Label(context.Locked ? "The locked selection has no actor." : "Select an actor in the Hierarchy.");
                }
            }
            if (driver is null)
                return;
            view.Node.DrawTraits(driver.Actor, readOnly || !NodeHeader.CanEdit(driver.Actor), headerTop, ActiveChip.Stripe(ActiveChip.StateOf(driver.Actor)));
            PrefabBar.Draw(driver.Actor);
            Gui.Space(2.0f);
            if (view.Tab == OverridesTab)
            {
                PrefabOverridesTab.Draw(driver.Actor, readOnly);
                PrefabOverlay.OnGUI();
                return;
            }

            if (view.Tab is VisualsTab or AudioTab)
            {
                DrawMood(view, driver, readOnly);
                return;
            }

            IReadOnlyList<object> components = driver.Components;
            if (components.Count == 0)
            {
                Gui.Label("No components.");
                PrefabOverlay.OnGUI();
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
            if (view.Tab == 0)
                PrefabCards.DrawParameters(driver.Actor, readOnly);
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
                ComponentIcon icon = EditorIcons.OfComponent(type, driver.Actor);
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
                        PrefabCards.Badges(driver.Actor, component);
                        DataBadges(driver.Actor, component);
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
                        PrefabCards.Badges(driver.Actor, component);
                        DataBadges(driver.Actor, component);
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
            if (view.Tab == 0 && drag is null)
                PrefabCards.DrawRemoved(driver.Actor, readOnly);
            if (view.Tab == 0 && drag is null)
                DrawMood(view, driver, readOnly);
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

        private static void DataBadges(ActorID actor, object component)
        {
            if (DataSetAccess.Of(component) is not DataSetAccess set)
                return;
            for (int i = 0; i < set.Count; i++)
                (ComponentEditors.DataEditor(set.DataType(i)) as ICardBadges)?.AddBadges(actor);
        }

        // The optional preview card under a component's card (ComponentEditors.Preview). The component may come from
        // another load context (a project's), so the actor comes from the driver rather than a cast to Component.
        private static void DrawPreview(Type type, object component, ActorID actor)
        {
            IComponentPreview? preview = ComponentEditors.Preview(type);
            if (preview is null || actor == ActorID.InvalidID)
                return;
            Gui.Space(2.0f);
            (preview as ICardBadges)?.AddBadges(actor);
            using var card = Gui.Card("##preview", preview.Title, preview.Icon, null, Style.Color(StyleColor.TextDim));
            preview.OnGUI(actor, component);
        }

        internal static void SetActive(ActorID actor, bool active)
        {
            if (!ActorTree.SetActive(actor, active))
                return;
            Debug.Log($"[Debug] Inspector set {ActorTree.GetName(actor)} {(active ? "active" : "inactive")}");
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
            (Vector2 At, float Width) row = PrefabRowStart();
            if (TransformField("Position", ref position, NumberFieldStyle.Tagged("x,y,z"), 0.1f))
            {
                local.Position = position;
                changed = true;
            }
            if (TransformRow(row, "position") && readOnly)
                RequestCopy(view, "Position", EditorGUI.ValueText(position));
            row = PrefabRowStart();
            if (TransformField("Rotation", ref euler, NumberFieldStyle.Ranged(-180.0f, 180.0f, "x,y,z"), 0.5f))
            {
                view.Euler = euler;
                view.EulerSource = Transform.FromEuler(euler);
                local.Rotation = view.EulerSource;
                changed = true;
            }
            if (TransformRow(row, "rotation") && readOnly)
                RequestCopy(view, "Rotation", EditorGUI.ValueText(euler));
            row = PrefabRowStart();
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

        // Where a Transform row starts; leaves room for the prefab marks before the label on an instance.
        private static (Vector2 At, float Width) PrefabRowStart()
        {
            (Vector2 At, float Width) row = (Gui.CursorPosition, Gui.AvailableSize.x);
            if (PrefabOverlay.Instance is not null)
                Gui.SetCursorX(row.At.x + PrefabOverlay.MarkWidth);
            return row;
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
