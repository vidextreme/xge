// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Prefab marks on Hierarchy rows: instance roots get the prefab icon (rose; red when broken) and a dim prefab name
    // chip when renamed, an amber dot when the instance has overrides and a red "N removed" chip for actors it removed;
    // members get a rose rail by the icon (teal when they come from a nested prefab), added actors a green "+", and
    // members with their own overrides an amber dot. Searches: "@prefab" (every instance actor), "@prefab:<name>"
    // (instances of that prefab), "@overrides" (actors with overrides), "@added" (actors added to an instance).
    public static class PrefabHierarchy
    {
        public static ComponentIcon? IconOf(ActorID actor)
        {
            if (PrefabInstances.OfRoot(actor) is not { } instance || ActorEditorState.GetIcon(actor) is not null)
                return null;
            return new ComponentIcon(Icon.Prefab, null, instance.IsBroken ? PrefabStyle.Broken : PrefabStyle.Prefab);
        }

        // null = not a prefab search (the plain name match applies).
        public static bool? Matches(ActorID actor, string search)
        {
            if (!search.StartsWith('@'))
                return null;
            PrefabInstance? instance = PrefabInstances.Of(actor);
            if (search.Equals("@prefab", StringComparison.OrdinalIgnoreCase))
                return instance is not null;
            if (search.StartsWith("@prefab:", StringComparison.OrdinalIgnoreCase))
                return PrefabInstances.OfRoot(actor) is { } root && root.Name.Contains(search[8..], StringComparison.OrdinalIgnoreCase);
            if (search.Equals("@overrides", StringComparison.OrdinalIgnoreCase))
                return instance is not null && instance.PathOf(actor) is string path
                    && (instance.Root.Value == actor.Value ? instance.Overrides.Count > 0 : instance.OverridesOf(path).Any());
            if (search.Equals("@added", StringComparison.OrdinalIgnoreCase))
                return instance?.Resolved(actor) is { Layer: PrefabLayer.Instance, Prefab.Length: 0 } && instance.Root.Value != actor.Value;
            return null;
        }

        // Draws the marks after the name (extent = the name's end from x) and returns the new extent.
        public static float DrawMarks(Painter draw, ActorID actor, float x, float extent, float textY, float rowHeight, bool rowHovered)
        {
            if (PrefabInstances.Of(actor) is not { } instance)
                return extent;
            float mid = rowHeight * 0.5f;
            if (instance.Root.Value == actor.Value)
            {
                string name = ActorTree.GetName(actor);
                if (!string.Equals(name, instance.Name, StringComparison.Ordinal))
                {
                    draw.Text(new Vector2(x + extent - 4.0f, textY), PrefabStyle.Fade(PrefabStyle.Prefab, 190), instance.Name);
                    extent += Gui.MeasureText(instance.Name).x + 4.0f;
                }
                if (instance.Overrides.Count > 0)
                {
                    draw.CircleFilled(new Vector2(x + extent + 1.0f, mid), 3.0f, PrefabStyle.Instance);
                    Mark(new Rect(new Vector2(x + extent - 4.0f, 0.0f), new Vector2(x + extent + 6.0f, rowHeight)), actor, $"{instance.Overrides.Count} override(s) on this instance");
                    extent += 12.0f;
                }
                int removed = instance.Current.Actors.Count(a => a.Removed && a.RemovedBy == PrefabLayer.Instance);
                if (removed > 0)
                {
                    string text = $"{removed} removed";
                    float width = PrefabStyle.Chip(draw, new Vector2(x + extent, 3.0f), rowHeight - 6.0f, text, PrefabStyle.Removed);
                    Mark(Rect.FromXYWH(x + extent, 0.0f, width, rowHeight), actor,
                        "Removed from this instance:\n" + string.Join("\n", instance.Current.Actors.Where(a => a.Removed && a.RemovedBy == PrefabLayer.Instance).Select(a => a.Name)) + "\nRevert them from the Inspector's overrides list");
                    extent += width + 6.0f;
                }
                if (instance.IsBroken || instance.Current.Errors.Count > 0)
                {
                    float width = PrefabStyle.Chip(draw, new Vector2(x + extent, 3.0f), rowHeight - 6.0f, "broken", PrefabStyle.Broken, true);
                    Mark(Rect.FromXYWH(x + extent, 0.0f, width, rowHeight), actor, string.Join("\n", instance.Current.Errors));
                    extent += width + 6.0f;
                }
                if (rowHovered)
                    Gui.Tooltip($"Instance of {instance.Name}{(instance.Overrides.Count > 0 ? $", {instance.Overrides.Count} override(s)" : string.Empty)}");
                return extent;
            }
            PrefabResolvedActor? resolved = instance.Resolved(actor);
            bool added = resolved is { Layer: PrefabLayer.Instance, Prefab.Length: 0 };
            Color32 rail = resolved?.Layer == PrefabLayer.Nested ? PrefabStyle.Nested : added ? PrefabStyle.Added : PrefabStyle.Prefab;
            draw.RectFilled(Rect.FromXYWH(x - 4.0f, 3.0f, 2.0f, rowHeight - 6.0f), PrefabStyle.Fade(rail, 200));
            if (added)
            {
                Vector2 badge = new(x + 13.0f, mid + 5.0f);
                draw.CircleFilled(badge, 4.5f, PrefabStyle.Added);
                draw.Line(new Vector2(badge.x - 2.5f, badge.y), new Vector2(badge.x + 2.5f, badge.y), new Color32(20, 20, 20, 255), 1.5f);
                draw.Line(new Vector2(badge.x, badge.y - 2.5f), new Vector2(badge.x, badge.y + 2.5f), new Color32(20, 20, 20, 255), 1.5f);
            }
            if (instance.PathOf(actor) is string path && instance.OverridesOf(path).Any(o => o.Op != PrefabOps.AddActor))
            {
                draw.CircleFilled(new Vector2(x + extent + 1.0f, mid), 3.0f, PrefabStyle.Instance);
                extent += 12.0f;
            }
            if (rowHovered)
                Gui.Tooltip(added ? $"Added to this instance of {instance.Name}" : resolved?.Layer == PrefabLayer.Nested
                    ? $"Part of {instance.Name} (from {PrefabCache.NameOf(resolved.Prefab)})" : $"Part of {instance.Name}");
            return extent;
        }

        private static void Mark(Rect rect, ActorID actor, string tooltip)
        {
            using (Gui.Id((int)(actor.Value & 0x7fffffff)))
                Gui.HitArea("##prefab_mark" + (int)rect.min.x, rect);
            Gui.Tooltip(tooltip);
        }
    }

    // Prefab entries in the Hierarchy's actor menu.
    public sealed class PrefabContextMenu : IContextMenuTool
    {
        // Convert to Prefab: the selection when the clicked actor is part of it, else the clicked actor.
        private static void ConvertEntry(ContextMenu menu, ActorID actor)
        {
            List<ActorID> actors = Selection.Contains(actor) ? PrefabCreate.ConvertTargets(Selection.Objects, actor) : new List<ActorID> { actor };
            string? why = PrefabCreate.FromActorsBlockedReason(actors);
            string label = actors.Count > 1 ? $"Convert {actors.Count} Actors to Prefab..." : "Convert to Prefab...";
            string tooltip = actors.Count > 1 ? "Put these actors under a new root and save it as a prefab; the root becomes an instance of it"
                : "Save this actor and its children as a prefab; it becomes an instance of it";
            menu.Item(label, Icon.Prefab, () => PrefabCreate.FromActors(actors, ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.Folder ?? AssetIndex.RootFolder),
                enabled: why is null, tooltip: why ?? tooltip);
        }

        public string ContextMenuGroup => "Prefab";
        public int ContextMenuPriority => 20;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == SceneContextMenu.ItemSource && context.Targets.FirstOrDefault() is ActorID ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is not ActorID actor)
                return;
            PrefabInstance? instance = PrefabInstances.Of(actor);
            if (instance is null)
            {
                ConvertEntry(menu, actor);
                return;
            }
            if (instance.Root.Value == actor.Value && Selection.Contains(actor) && Selection.Actors.Count > 1)
                ConvertEntry(menu, actor);
            string? path = PrefabCache.PathOf(instance.Guid);
            bool editable = !PlayMode.IsActive;
            menu.Item("Open Prefab", Icon.Prefab, () => PrefabEditorPanel.Open(path!), enabled: path is not null, tooltip: $"Edit {instance.Name} in the Prefab Editor");
            menu.Item("Select Prefab Asset", Icon.Project, () => Selection.Set(new AssetRef(path!)), enabled: path is not null, tooltip: "Select the .xcf in the Navigator");
            if (instance.Root.Value != actor.Value)
                menu.Item("Select Instance Root", Icon.Hierarchy, () => Selection.Set(instance.Root), tooltip: $"Select {ActorTree.GetName(instance.Root)}");
            int count = instance.Overrides.Count;
            string? none = count == 0 ? "The instance has no overrides" : null;
            menu.Item("Revert All Overrides", Icon.None, () => PrefabInstances.RevertAll(instance), enabled: editable && count > 0, tooltip: none ?? $"Drop all {count} override(s)");
            menu.Item($"Apply All to {instance.Name}", Icon.Save, () => PrefabInstances.Apply(instance, instance.Overrides.ToList(), instance.Guid),
                enabled: editable && count > 0, tooltip: none ?? "Write every override into the prefab");
            menu.Item("Save as Variant...", Icon.Prefab, () => PrefabCreate.SaveAsVariant(instance), enabled: editable, tooltip: "Make a variant from this instance's overrides and link the instance to it");
            menu.Item("Unpack Prefab", Icon.None, () => PrefabInstances.Unpack(instance), enabled: editable && instance.Root.Value == actor.Value,
                tooltip: instance.Root.Value == actor.Value ? "Turn the instance into plain scene actors" : "Unpack from the instance root");
        }
    }
}
