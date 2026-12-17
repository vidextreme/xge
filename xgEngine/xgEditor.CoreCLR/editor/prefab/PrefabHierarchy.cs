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
    // (instances of that prefab), "@overrides" (actors with overrides), "@added" (actors added to an instance),
    // "@removed" (actors an instance removed, as ghost rows). Removed actors show as struck-through ghost rows under
    // their parent (right-click to restore); a collapsed row with overrides below it gets a hollow dot and their count.
    public static class PrefabHierarchy
    {
        public const string RemovedSource = "hierarchy.removed";
        public const string RemovedSearch = "@removed";

        // The actors this instance removed (its own overrides) whose parent is the given actor.
        public static List<PrefabResolvedActor> RemovedUnder(ActorID actor)
        {
            List<PrefabResolvedActor> removed = new();
            if (PrefabInstances.Of(actor) is not { } instance || instance.PathOf(actor) is not string path)
                return removed;
            foreach (PrefabResolvedActor resolved in instance.Current.Actors)
                if (resolved.Removed && resolved.RemovedBy == PrefabLayer.Instance && string.Equals(resolved.Parent, path, StringComparison.OrdinalIgnoreCase))
                    removed.Add(resolved);
            return removed;
        }

        // Removed actors of an instance root for a search: every one for "@removed", else those whose name matches.
        public static IEnumerable<PrefabResolvedActor> RemovedMatching(PrefabInstance instance, string search) =>
            instance.Current.Actors.Where(a => a.Removed && a.RemovedBy == PrefabLayer.Instance
                && (search.Equals(RemovedSearch, StringComparison.OrdinalIgnoreCase) || (!search.StartsWith('@') && a.Name.Contains(search, StringComparison.OrdinalIgnoreCase))));

        public static PrefabResolvedActor? Removed(PrefabInstance instance, string path) => instance.Current.Find(path);

        public static int Restore(PrefabInstance instance, string path) =>
            PrefabInstances.Revert(instance, o => o.Op == PrefabOps.RemoveActor && string.Equals(o.Target, path, StringComparison.OrdinalIgnoreCase));

        // Overrides below a collapsed actor: every override of an instance root under it, members' own ones otherwise.
        public static int OverridesBelow(ActorID actor)
        {
            int count = 0;
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
            {
                if (PrefabInstances.OfRoot(child) is { } root)
                {
                    count += root.Overrides.Count;
                    continue;
                }
                if (PrefabInstances.Of(child) is { } instance && instance.PathOf(child) is string path)
                    count += instance.OverridesOf(path).Count(o => o.Op != PrefabOps.AddActor);
                count += OverridesBelow(child);
            }
            if (PrefabInstances.Of(actor) is { } own && own.PathOf(actor) is string ownPath && own.Root.Value != actor.Value)
                count += own.Current.Actors.Count(a => a.Removed && a.RemovedBy == PrefabLayer.Instance && string.Equals(a.Parent, ownPath, StringComparison.OrdinalIgnoreCase));
            return count;
        }

        // The hollow amber dot and count after a collapsed row's name; returns the new extent.
        public static float DrawCollapsedMark(Painter draw, ActorID actor, float x, float extent, float textY, float rowHeight)
        {
            int count = OverridesBelow(actor);
            if (count == 0)
                return extent;
            float mid = rowHeight * 0.5f;
            draw.Circle(new Vector2(x + extent + 1.0f, mid), 3.0f, PrefabStyle.Instance, 1.2f);
            string label = count.ToString();
            draw.Text(new Vector2(x + extent + 7.0f, textY), PrefabStyle.Fade(PrefabStyle.Instance, 200), label);
            float width = 9.0f + Gui.MeasureText(label).x;
            Mark(Rect.FromXYWH(x + extent - 4.0f, 0.0f, width + 6.0f, rowHeight), actor, $"{count} override(s) inside: expand to see them");
            return extent + width + 6.0f;
        }

        // A removed actor's ghost row (x = the name's start): dim red icon, struck-through name and a "removed" chip.
        public static float DrawGhost(Painter draw, PrefabInstance instance, string path, float x, float textY, float rowHeight, bool rowHovered)
        {
            PrefabResolvedActor? removed = Removed(instance, path);
            string name = removed?.Name ?? path;
            Color32 color = PrefabStyle.Fade(PrefabStyle.Removed, 170);
            draw.Icon(Icon.Actor, new Vector2(x + 7.0f, rowHeight * 0.5f), 13.0f, PrefabStyle.Fade(PrefabStyle.Removed, 110));
            draw.Text(new Vector2(x + 18.0f, textY), color, name);
            float width = Gui.MeasureText(name).x;
            float strike = MathF.Round(rowHeight * 0.5f) + 0.5f;
            draw.Line(new Vector2(x + 17.0f, strike), new Vector2(x + 19.0f + width, strike), color, 1.0f);
            float extent = 18.0f + width + 8.0f;
            extent += PrefabStyle.Chip(draw, new Vector2(x + extent, 3.0f), rowHeight - 6.0f, "removed", PrefabStyle.Removed) + 6.0f;
            if (rowHovered)
                Gui.Tooltip($"Removed from this instance of {instance.Name}\nRight-click to restore it");
            return extent;
        }

        public static void OpenRemovedMenu(ContextMenuHost menu, PrefabInstance instance, string path, object owner) =>
            menu.Open(new ContextMenuContext(RemovedSource, new object[] { new PrefabRemovedActor(instance, path) }, owner));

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
            if (search.Equals(RemovedSearch, StringComparison.OrdinalIgnoreCase))
                return false;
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

    // A removed actor's ghost row in the Hierarchy: the instance and the actor's path in it.
    public sealed record PrefabRemovedActor(PrefabInstance Instance, string Path);

    // The menu of a removed actor's ghost row: Restore, Select Instance Root, Open Prefab.
    public sealed class PrefabRemovedMenu : IContextMenuTool
    {
        public string ContextMenuGroup => "Prefab";
        public int ContextMenuPriority => 20;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == PrefabHierarchy.RemovedSource && context.Targets.FirstOrDefault() is PrefabRemovedActor ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is not PrefabRemovedActor target)
                return;
            string name = PrefabHierarchy.Removed(target.Instance, target.Path)?.Name ?? target.Path;
            string? why = ActorEditorState.IsLockedInHierarchy(target.Instance.Root) ? $"{ActorTree.GetName(target.Instance.Root)} is locked"
                : PlayMode.IsActive ? "Stop play mode first" : null;
            menu.Item($"Restore {name}", Icon.Rotate, () =>
            {
                int count = PrefabHierarchy.Restore(target.Instance, target.Path);
                Debug.Log($"[Prefabs] Restored {name} in {ActorTree.GetName(target.Instance.Root)} ({count} override(s) reverted)");
            }, enabled: why is null, tooltip: why ?? "Revert the removal: the actor comes back from the prefab");
            menu.Separator();
            menu.Item("Select Instance Root", Icon.Prefab, () => Selection.Set((object)target.Instance.Root), tooltip: "Select the instance this actor was removed from");
            menu.Item("Open Prefab", Icon.Prefab, () => PrefabMenus.OpenOrPing(target.Instance.Guid), tooltip: "Open the prefab in the Prefab Editor (Alt: show it in the Navigator)");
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
            PrefabMenus.InstanceEntries(menu, instance, actor);
        }
    }
}
