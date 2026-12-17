// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // An override and the instance it belongs to (the Apply and Remap menus' target).
    public sealed record PrefabOverrideTarget(PrefabInstance Instance, PrefabOverride Override);

    // A component's overrides on one actor (the group Apply menu's target); Label names the component.
    public sealed record PrefabOverrideGroupTarget(PrefabInstance Instance, List<PrefabOverride> Overrides, string Label);

    // The Inspector's Overrides tab on a prefab instance (any member shows its whole instance): a header with the count
    // and where the instance lives, Revert All and Apply All to each prefab of the chain right-aligned on its lines; a
    // card per actor holding one sub-card per component (actor-level changes first, under "Actor"), each with its own
    // Revert and Apply menu and striped rows of what the instance changes (the field with old -> new, or Added, Removed,
    // Renamed...), each with Revert (Restore for removals) and an Apply menu; then the overrides that no longer apply
    // (Orphaned) with Remap... and Discard.
    public static class PrefabOverridesTab
    {
        public const string ApplySource = "inspector.prefabapply";
        public const string RemapSource = "inspector.prefabremap";

        private const float RowHeight = 26.0f;
        private const float ButtonHeight = 20.0f;
        private const float ButtonGap = 4.0f;
        // Below this width a row puts its buttons on a second line.
        private const float StackWidth = 380.0f;
        private const float HeaderTextX = 34.0f;
        private const float HeaderPad = 6.0f;
        // The header keeps at least this much of a line for its text before Apply All buttons move under it.
        private const float HeaderMinText = 40.0f;
        private const float GroupHeaderHeight = 24.0f;
        private const float GroupGap = 4.0f;

        private static readonly Color32 _groupFill = new(38, 38, 38, 255);
        private static readonly Color32 _groupBorder = new(66, 66, 66, 255);
        private static readonly Color32 _groupHeader = new(54, 54, 54, 255);
        private static readonly Color32 _rowStripe = new(255, 255, 255, 15);
        private static readonly Color32 _rowHover = new(255, 255, 255, 24);

        // One component's overrides on an actor (Key "" = the actor itself); Whole is its Added or Removed entry.
        private sealed record OverrideGroup(string Key, string Name, ComponentIcon Icon, PrefabOverride? Whole, List<PrefabOverride> Rows);

        private static int _hookFrames;

        public static void Draw(ActorID actor, bool readOnly)
        {
            if (PrefabInstances.Of(actor) is not { } instance)
            {
                Gui.Label("Not a prefab instance.");
                return;
            }
            bool editable = !readOnly && !PlayMode.IsActive;
            List<PrefabAppliedOverride> lost = PrefabInstances.Lost(instance);
            List<PrefabOverride> overrides = instance.Overrides.Where(o => !lost.Any(l => Same(l.Override, o))).ToList();
            DrawHeader(instance, overrides, lost.Count, editable);
            if (overrides.Count == 0 && lost.Count == 0)
            {
                Gui.Space(6.0f);
                Gui.Label("Nothing: the instance matches its prefab.");
                return;
            }
            List<string> order = instance.Current.Actors.Select(a => a.Path).ToList();
            foreach (IGrouping<string, PrefabOverride> group in overrides.GroupBy(o => GroupOf(instance, o), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => order.FindIndex(p => string.Equals(p, g.Key, StringComparison.OrdinalIgnoreCase)) is int i and >= 0 ? i : int.MaxValue))
            {
                Gui.Space(EditorStyle.BarGap);
                List<PrefabOverride> entries = group.ToList();
                Gui.CardBadge(entries.Count.ToString(), PrefabStyle.Instance, $"{entries.Count} override(s) on this actor");
                using (Gui.Id(group.Key))
                using (Gui.Card("##overrides_actor", ActorName(instance, group.Key), Icon.Actor, null, Style.Color(StyleColor.IconObject)))
                {
                    List<OverrideGroup> components = GroupsOf(instance, group.Key, entries);
                    for (int i = 0; i < components.Count; i++)
                    {
                        if (i > 0)
                            Gui.Space(GroupGap);
                        using (Gui.Id(components[i].Key))
                            DrawGroup(instance, components[i], editable);
                    }
                }
            }
            if (lost.Count > 0)
                DrawLost(instance, lost, editable);
            UpdateHook(instance, overrides, lost);
        }

        // ------------------------------------------------------------
        // Header
        // ------------------------------------------------------------
        private static void DrawHeader(PrefabInstance instance, List<PrefabOverride> overrides, int lost, bool editable)
        {
            List<string> chain = PrefabInstances.ApplyTargets(instance);
            List<string> applyLabels = chain.Select(g => $"Apply All to {PrefabCache.NameOf(g)}").ToList();
            List<float> applyWidths = applyLabels.Select(l => Gui.MeasureText(l).x + 20.0f).ToList();
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            float revertWidth = Gui.MeasureText("Revert All").x + 20.0f;
            float appliesWidth = applyWidths.Sum() + ButtonGap * MathF.Max(applyWidths.Count - 1, 0);
            bool inline = HeaderTextX + HeaderMinText + appliesWidth + HeaderPad <= width;
            float flowHeight = 0.0f;
            List<Rect> placed = inline ? new() : Flow(applyWidths, width - 16.0f, out flowHeight);
            float height = 48.0f + (inline ? 0.0f : flowHeight + 6.0f);
            using var canvas = Gui.Canvas("##overrides_header", new Vector2(width, height));
            Painter draw = canvas.Draw;
            Rect box = Rect.FromXYWH(0.0f, 0.0f, width, height);
            draw.RectFilled(box, Style.Color(StyleColor.PanelHeaderBg), 4.0f);
            draw.Rect(box, Style.Color(StyleColor.Border), 4.0f);
            draw.Icon(Icon.Prefab, new Vector2(18.0f, 24.0f), 18.0f, instance.IsBroken ? PrefabStyle.Broken : PrefabStyle.Prefab);

            Rect revert = Rect.FromXYWH(width - HeaderPad - revertWidth, 3.0f, revertWidth, ButtonHeight);
            List<Rect> applies = new();
            float x = width - HeaderPad;
            for (int i = applyWidths.Count - 1; i >= 0 && inline; i--)
            {
                x -= applyWidths[i];
                applies.Insert(0, Rect.FromXYWH(x, 25.0f, applyWidths[i], ButtonHeight));
                x -= ButtonGap;
            }
            if (!inline)
                applies.AddRange(placed.Select(r => Rect.FromXYWH(8.0f + r.min.x, 48.0f + r.min.y, r.Width, ButtonHeight)));

            string count = overrides.Count == 1 ? "1 override" : $"{overrides.Count} overrides";
            string title = $"{ActorTree.GetName(instance.Root)} · {count} on {instance.Name}{(lost > 0 ? $" · {lost} orphaned" : string.Empty)}";
            using (Gui.Font(FontStyle.Bold))
            {
                float titleY = MathF.Round(revert.Center.y - Gui.MeasureText("A").y * 0.5f);
                draw.Text(new Vector2(HeaderTextX, titleY), Style.Color(StyleColor.Text), Fit(title, revert.min.x - 8.0f - HeaderTextX));
            }
            string where = instance.Scene.Path is string scene ? System.IO.Path.GetFileName(scene) : "Unsaved scene";
            string lineage = chain.Count > 1 ? $"{PrefabCache.NameOf(chain[0])} is a variant of {string.Join(" of ", chain.Skip(1).Select(PrefabCache.NameOf))}" : $"Instance of {instance.Name}";
            float lineRight = inline && applies.Count > 0 ? applies[0].min.x - 8.0f : width - HeaderPad;
            float lineY = MathF.Round(25.0f + ButtonHeight * 0.5f - Gui.MeasureText("A").y * 0.5f);
            draw.Text(new Vector2(HeaderTextX, lineY), Style.Color(StyleColor.TextDim), Fit($"{where} · {lineage}", lineRight - HeaderTextX));

            if (ToggleButton.Draw(draw, "##revert_all", revert, Icon.None, null, "Revert All", null,
                overrides.Count == 0 ? "Nothing to revert" : $"Drop all {overrides.Count} override(s): the instance matches its prefab again",
                false, editable && overrides.Count > 0, ToggleDot.None).Clicked())
                PrefabInstances.RevertAll(instance);
            for (int i = 0; i < chain.Count; i++)
            {
                string guid = chain[i];
                List<PrefabOverride> applicable = overrides.Where(o => PrefabInstances.ApplyBlockedReason(instance, o, guid) is null).ToList();
                string tip = applicable.Count == 0 ? $"Nothing here can go into {PrefabCache.NameOf(guid)}"
                    : $"Write {applicable.Count} override(s) into {PrefabCache.NameOf(guid)}{(applicable.Count < overrides.Count ? $" ({overrides.Count - applicable.Count} can't)" : string.Empty)}";
                if (ToggleButton.Draw(draw, "##apply_all_" + i, applies[i], Icon.None, null, applyLabels[i], null, tip, false, editable && applicable.Count > 0, ToggleDot.None).Clicked())
                    PrefabInstances.Apply(instance, applicable, guid);
            }
        }

        // Places buttons left to right, wrapping to a new line when the next doesn't fit.
        private static List<Rect> Flow(List<float> widths, float width, out float height)
        {
            List<Rect> placed = new();
            float x = 0.0f;
            float y = 0.0f;
            foreach (float w in widths)
            {
                if (x > 0.0f && x + w > width)
                {
                    x = 0.0f;
                    y += ButtonHeight + ButtonGap;
                }
                placed.Add(Rect.FromXYWH(x, y, w, ButtonHeight));
                x += w + ButtonGap;
            }
            height = y + ButtonHeight;
            return placed;
        }

        // ------------------------------------------------------------
        // Component groups
        // ------------------------------------------------------------
        private static List<OverrideGroup> GroupsOf(PrefabInstance instance, string path, List<PrefabOverride> entries)
        {
            List<OverrideGroup> groups = new();
            List<PrefabOverride> actorRows = entries.Where(e => ComponentOf(e).Length == 0).ToList();
            if (actorRows.Count > 0)
                groups.Add(new OverrideGroup(string.Empty, "Actor", new ComponentIcon(Icon.Actor, null, Style.Color(StyleColor.IconObject)), null, actorRows));
            PrefabResolvedActor? actor = instance.Current.Find(path);
            List<string> order = actor?.Actor.Components.Select(c => c.Id).ToList() ?? new();
            foreach (IGrouping<string, PrefabOverride> byComponent in entries.Where(e => ComponentOf(e).Length > 0).GroupBy(ComponentOf, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key == PrefabResolved.TransformComponent ? -1 : order.FindIndex(id => string.Equals(id, g.Key, StringComparison.OrdinalIgnoreCase)) is int i and >= 0 ? i : int.MaxValue))
            {
                List<PrefabOverride> all = byComponent.ToList();
                PrefabOverride? whole = all.FirstOrDefault(o => o.Op is PrefabOps.Add or PrefabOps.Remove);
                string? type = byComponent.Key == PrefabResolved.TransformComponent ? null
                    : actor?.Component(byComponent.Key)?.Type
                    ?? actor?.RemovedComponents.FirstOrDefault(c => string.Equals(c.Id, byComponent.Key, StringComparison.OrdinalIgnoreCase))?.Type
                    ?? whole?.NewComponent?.Type;
                string name = whole?.Op == PrefabOps.Add && type is not null ? TypeName(type) : ComponentName(instance, path, byComponent.Key);
                groups.Add(new OverrideGroup(byComponent.Key, name, IconOf(byComponent.Key, type), whole, all.Where(o => !ReferenceEquals(o, whole)).ToList()));
            }
            return groups;
        }

        private static string ComponentOf(PrefabOverride entry) => entry.Op switch
        {
            PrefabOps.Set or PrefabOps.Remove => entry.Component,
            PrefabOps.Add => entry.NewComponent?.Id ?? entry.Component,
            _ => string.Empty,
        };

        private static ComponentIcon IconOf(string component, string? typeKey)
        {
            if (component == PrefabResolved.TransformComponent)
                return ComponentIcons.Get(typeof(Transform));
            if (typeKey is null)
                return new ComponentIcon(Icon.Script, null, Style.Color(StyleColor.IconComponent));
            string fullName = typeKey.Split(',')[0].Trim();
            ComponentType? found = ComponentCatalog.Types.FirstOrDefault(t => t.Key == typeKey)
                ?? ComponentCatalog.Types.FirstOrDefault(t => t.Type.FullName == fullName);
            return found is not null ? ComponentIcons.Get(found.Type) : new ComponentIcon(Icon.Script, null, Style.Color(StyleColor.IconComponent));
        }

        private static float RowHeightOf(float width) => width < StackWidth ? RowHeight + ButtonHeight + 4.0f : RowHeight;

        // A sub-card: the component's header (icon, name, Added/Removed chip or count, Revert and Apply for all of it)
        // over its rows, striped.
        private static void DrawGroup(PrefabInstance instance, OverrideGroup group, bool editable)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            float rowHeight = RowHeightOf(width - 2.0f);
            float height = GroupHeaderHeight + group.Rows.Count * rowHeight + (group.Rows.Count > 0 ? 2.0f : 0.0f);
            using var canvas = Gui.Canvas("##override_group", new Vector2(width, height));
            Painter draw = canvas.Draw;
            Rect box = Rect.FromXYWH(0.0f, 0.0f, width, height);
            draw.RectFilled(box, _groupFill, 3.0f);
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, GroupHeaderHeight), _groupHeader, 3.0f);
            if (group.Rows.Count > 0)
            {
                draw.RectFilled(Rect.FromXYWH(0.0f, GroupHeaderHeight - 3.0f, width, 3.0f), _groupHeader);
                draw.Line(new Vector2(0.0f, GroupHeaderHeight), new Vector2(width, GroupHeaderHeight), _groupBorder);
            }
            draw.Rect(box, _groupBorder, 3.0f);
            DrawGroupHeader(draw, instance, group, width, editable);
            for (int i = 0; i < group.Rows.Count; i++)
            {
                Rect row = Rect.FromXYWH(1.0f, GroupHeaderHeight + 1.0f + i * rowHeight, width - 2.0f, rowHeight);
                if (i % 2 == 1)
                    draw.RectFilled(row, _rowStripe);
                using (Gui.Id(i))
                    DrawRow(draw, row, instance, group.Rows[i], group.Key.Length == 0, editable);
            }
        }

        private static void DrawGroupHeader(Painter draw, PrefabInstance instance, OverrideGroup group, float width, bool editable)
        {
            List<PrefabOverride> all = group.Whole is { } whole ? group.Rows.Prepend(whole).ToList() : group.Rows;
            bool restore = group.Whole?.Op == PrefabOps.Remove;
            string revertLabel = restore ? "Restore" : "Revert";
            float revertWidth = Gui.MeasureText(revertLabel).x + 20.0f;
            const float applyWidth = 66.0f;
            const float buttonHeight = 18.0f;
            float buttonY = (GroupHeaderHeight - buttonHeight) * 0.5f;
            Rect apply = Rect.FromXYWH(width - 3.0f - applyWidth, buttonY, applyWidth, buttonHeight);
            Rect revert = Rect.FromXYWH(apply.min.x - ButtonGap - revertWidth, buttonY, revertWidth, buttonHeight);

            group.Icon.Draw(draw, new Vector2(13.0f, GroupHeaderHeight * 0.5f), 14.0f);
            float x = 26.0f;
            draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, MathF.Max(revert.min.x - 6.0f, 0.0f), GroupHeaderHeight));
            Vector2 nameSize;
            using (Gui.Font(FontStyle.Bold))
                nameSize = Gui.MeasureText(group.Name);
            Color32 nameColor = restore ? Style.Color(StyleColor.TextDim) : Style.Color(StyleColor.Text);
            if (group.Whole is not null)
            {
                (string chip, Color32 color) = ChipOf(group.Whole);
                if (x + Gui.MeasureText(chip).x + 18.0f + nameSize.x <= revert.min.x - 6.0f)
                    x += PrefabStyle.Chip(draw, new Vector2(x, 4.0f), GroupHeaderHeight - 8.0f, chip, color) + 6.0f;
                else
                    nameColor = color;
            }
            using (Gui.Font(FontStyle.Bold))
            {
                float nameY = MathF.Round((GroupHeaderHeight - nameSize.y) * 0.5f);
                draw.Text(new Vector2(x, nameY), nameColor, group.Name);
                if (restore)
                    draw.Line(new Vector2(x - 1.0f, GroupHeaderHeight * 0.5f), new Vector2(x + nameSize.x + 1.0f, GroupHeaderHeight * 0.5f), Style.Color(StyleColor.TextDim));
            }
            if (group.Rows.Count > 1 || (group.Whole is null && group.Rows.Count == 1))
            {
                string count = all.Count.ToString();
                Vector2 countSize = Gui.MeasureText(count);
                Rect pill = Rect.FromXYWH(x + nameSize.x + 6.0f, (GroupHeaderHeight - 14.0f) * 0.5f, countSize.x + 10.0f, 14.0f);
                draw.RectFilled(pill, Style.Color(StyleColor.Button), 7.0f);
                draw.Text(new Vector2(pill.min.x + 5.0f, MathF.Round(pill.Center.y - countSize.y * 0.5f)), Style.Color(StyleColor.TextDim), count);
            }
            draw.PopClip();
            if (Gui.HitArea("##group_hit", Rect.FromXYWH(0.0f, 0.0f, revert.min.x - 4.0f, GroupHeaderHeight)).Hovered())
                Gui.Tooltip(group.Key.Length == 0 ? "Changes to the actor itself"
                    : group.Whole?.Op == PrefabOps.Add ? $"{group.Name}: added on this instance"
                    : restore ? $"{group.Name}: removed on this instance" : $"{all.Count} override(s) on {group.Name}");

            string tip = restore ? "Bring the component back from the prefab" : $"Drop the {all.Count} override(s) on {group.Name}";
            if (ToggleButton.Draw(draw, "##group_revert", revert, Icon.None, null, revertLabel, null, tip, false, editable, ToggleDot.None).Clicked())
            {
                HashSet<string> drop = all.Select(o => o.ToJSON().ToJsonString()).ToHashSet();
                PrefabInstances.Revert(instance, o => drop.Contains(o.ToJSON().ToJsonString()));
            }
            List<string> targets = PrefabInstances.ApplyTargets(instance);
            bool anyTarget = targets.Any(g => all.Any(o => PrefabInstances.ApplyBlockedReason(instance, o, g) is null));
            Result applyHit = ToggleButton.Draw(draw, "##group_apply", apply, Icon.None, null, "Apply  ", null,
                anyTarget ? $"Write the overrides on {group.Name} into a prefab of the chain" : "None of them can go into a prefab of the chain", false, editable && anyTarget, ToggleDot.None);
            DrawMenuArrow(draw, apply, editable && anyTarget);
            if (applyHit.Clicked())
                PrefabOverlay.OpenMenu(new ContextMenuContext(ApplySource, new object[] { new PrefabOverrideGroupTarget(instance, all, group.Name) }, null));
        }

        private static void DrawMenuArrow(Painter draw, Rect button, bool enabled)
        {
            Vector2 arrow = new(button.max.x - 12.0f, button.Center.y + 1.0f);
            draw.TriangleFilled(new Vector2(arrow.x - 3.5f, arrow.y - 2.0f), new Vector2(arrow.x + 3.5f, arrow.y - 2.0f), new Vector2(arrow.x, arrow.y + 2.5f),
                Style.Color(enabled ? StyleColor.Text : StyleColor.TextDim));
        }

        // ------------------------------------------------------------
        // Rows
        // ------------------------------------------------------------
        // One override inside its group's sub-card at bounds. Field rows show only the field (the group names the
        // component); actor-level rows keep their chip.
        private static void DrawRow(Painter draw, Rect bounds, PrefabInstance instance, PrefabOverride entry, bool actorLevel, bool editable)
        {
            (string chip, Color32 color) = ChipOf(entry);
            float width = bounds.Width;
            float height = bounds.Height;
            bool stacked = width < StackWidth;
            float ox = bounds.min.x;
            float oy = bounds.min.y;
            Result rowHit = Gui.HitArea("##row_hit", bounds);
            if (rowHit.Hovered())
                draw.RectFilled(bounds, _rowHover);
            draw.RectFilled(Rect.FromXYWH(ox + 5.0f, oy + 4.0f, 3.0f, height - 8.0f), color, 1.0f);

            bool removal = entry.Op is PrefabOps.Remove or PrefabOps.RemoveActor;
            string revertLabel = removal ? "Restore" : "Revert";
            float revertWidth = Gui.MeasureText(revertLabel).x + 20.0f;
            const float applyWidth = 66.0f;
            float right = ox + width - 2.0f;
            float buttonY = oy + (stacked ? RowHeight - 2.0f : (RowHeight - ButtonHeight) * 0.5f);
            Rect apply = Rect.FromXYWH(right - applyWidth, buttonY, applyWidth, ButtonHeight);
            Rect revert = Rect.FromXYWH(apply.min.x - ButtonGap - revertWidth, apply.min.y, revertWidth, ButtonHeight);
            float textRight = stacked ? right - 2.0f : revert.min.x - 6.0f;

            float x = ox + 14.0f;
            if (actorLevel || entry.Op != PrefabOps.Set)
                x += PrefabStyle.Chip(draw, new Vector2(x, oy + 4.0f), RowHeight - 8.0f, chip, color) + 8.0f;
            float textY = oy + MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            draw.PushClip(Rect.FromXYWH(ox, oy, MathF.Max(textRight - ox, 0.0f), RowHeight));
            (string name, string? before, string? after) = Describe(instance, entry);
            if (entry.Op == PrefabOps.Set)
                name = FieldName(entry.Field);
            draw.Text(new Vector2(x, textY), Style.Color(StyleColor.Text), name);
            x += Gui.MeasureText(name).x + 8.0f;
            if (stacked && (before is not null || after is not null))
            {
                draw.PopClip();
                x = ox + 18.0f;
                textY = MathF.Round(revert.Center.y - Gui.MeasureText("A").y * 0.5f);
                draw.PushClip(Rect.FromXYWH(ox, oy + RowHeight - 4.0f, MathF.Max(revert.min.x - 6.0f - ox, 0.0f), height - RowHeight + 4.0f));
                if (before is not null && after is not null && x + Gui.MeasureText(before).x + 21.0f + Gui.MeasureText(after).x > revert.min.x - 6.0f)
                    before = null;
            }
            if (before is not null)
            {
                draw.Text(new Vector2(x, textY), Style.Color(StyleColor.TextDim), before);
                x += Gui.MeasureText(before).x + 5.0f;
                float ay = textY + Gui.MeasureText("A").y * 0.5f;
                draw.Line(new Vector2(x, ay), new Vector2(x + 9.0f, ay), Style.Color(StyleColor.TextDim), 1.2f);
                draw.TriangleFilled(new Vector2(x + 7.0f, ay - 3.0f), new Vector2(x + 11.0f, ay), new Vector2(x + 7.0f, ay + 3.0f), Style.Color(StyleColor.TextDim));
                x += 16.0f;
            }
            if (after is not null)
                draw.Text(new Vector2(x, textY), color, after);
            draw.PopClip();
            if (rowHit.Hovered())
                Gui.Tooltip(entry.Op == PrefabOps.Set ? PrefabOverlay.ChainText(instance.Current, entry.Target, entry.Component, entry.Field) : PrefabApply.Describe(entry, p => ActorName(instance, p)));

            if (ToggleButton.Draw(draw, "##revert", revert, Icon.None, null, revertLabel, null,
                removal ? "Bring it back from the prefab" : "Drop this override: the prefab's value comes back", false, editable, ToggleDot.None).Clicked())
                PrefabInstances.Revert(instance, entry);
            List<string> targets = PrefabInstances.ApplyTargets(instance);
            bool anyTarget = targets.Any(g => PrefabInstances.ApplyBlockedReason(instance, entry, g) is null);
            Result applyHit = ToggleButton.Draw(draw, "##apply", apply, Icon.None, null, "Apply  ", null,
                anyTarget ? "Write it into a prefab of the chain" : "It can't go into any prefab of the chain", false, editable && anyTarget, ToggleDot.None);
            DrawMenuArrow(draw, apply, editable && anyTarget);
            if (applyHit.Clicked())
                PrefabOverlay.OpenMenu(new ContextMenuContext(ApplySource, new object[] { new PrefabOverrideTarget(instance, entry) }, null));
        }

        private static (string Chip, Color32 Color) ChipOf(PrefabOverride entry) => entry.Op switch
        {
            PrefabOps.Add or PrefabOps.AddActor or PrefabOps.AddInstance => ("Added", PrefabStyle.Added),
            PrefabOps.Remove or PrefabOps.RemoveActor => ("Removed", PrefabStyle.Removed),
            PrefabOps.Rename => ("Renamed", PrefabStyle.Instance),
            PrefabOps.Order => ("Order", PrefabStyle.Instance),
            _ => ("Set", PrefabStyle.Instance),
        };

        // The row's name and, for values, the value below this instance and the instance's value.
        private static (string Name, string? Before, string? After) Describe(PrefabInstance instance, PrefabOverride entry)
        {
            switch (entry.Op)
            {
                case PrefabOps.Set:
                {
                    IReadOnlyList<PrefabFieldValue> chain = instance.Current.Chain(entry.Target, entry.Component, entry.Field);
                    PrefabFieldValue? below = chain.LastOrDefault(v => v.Layer != PrefabLayer.Instance);
                    return ($"{ComponentName(instance, entry.Target, entry.Component)}.{FieldName(entry.Field)}",
                        below is not null ? PrefabStyle.ValueText(below.Value) : null, PrefabStyle.ValueText(entry.Value));
                }
                case PrefabOps.Add:
                    return (TypeName(entry.NewComponent?.Type ?? "component"), null, null);
                case PrefabOps.Remove:
                    return (ComponentName(instance, entry.Target, entry.Component), null, null);
                case PrefabOps.AddActor:
                    return (entry.Actor?.Name ?? "actor", null, null);
                case PrefabOps.RemoveActor:
                    return (instance.Current.Find(entry.Target)?.Name ?? entry.Target, null, null);
                case PrefabOps.AddInstance:
                    return (entry.Instance is { } nested ? PrefabCache.NameOf(nested.Prefab) : "prefab", null, null);
                case PrefabOps.Rename:
                    return ("Name", instance.Current.Find(entry.Target)?.Name, entry.Name);
                case PrefabOps.Order:
                    return ("Component order", null, null);
                default:
                    return (PrefabApply.Describe(entry, p => ActorName(instance, p)), null, null);
            }
        }

        // ------------------------------------------------------------
        // Orphaned
        // ------------------------------------------------------------
        private static void DrawLost(PrefabInstance instance, List<PrefabAppliedOverride> lost, bool editable)
        {
            Gui.Space(EditorStyle.BarGap);
            using var card = Gui.Card("##overrides_lost", $"Orphaned · {lost.Count}", Icon.Warning, null, PrefabStyle.Broken);
            for (int i = 0; i < lost.Count; i++)
            {
                PrefabAppliedOverride entry = lost[i];
                using (Gui.Id(i))
                {
                    float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
                    bool stacked = width < StackWidth;
                    float height = stacked ? RowHeight + ButtonHeight + 4.0f : RowHeight;
                    using var canvas = Gui.Canvas("##lost_row", new Vector2(width, height));
                    Painter draw = canvas.Draw;
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, height), PrefabStyle.Fade(PrefabStyle.Broken, i % 2 == 1 ? (byte)26 : (byte)16), 2.0f);
                    draw.RectFilled(Rect.FromXYWH(0.0f, 3.0f, 3.0f, height - 6.0f), PrefabStyle.Broken, 1.0f);
                    float discardWidth = Gui.MeasureText("Discard").x + 20.0f;
                    float remapWidth = Gui.MeasureText("Remap...").x + 20.0f;
                    float buttonY = stacked ? RowHeight - 2.0f : (RowHeight - ButtonHeight) * 0.5f;
                    Rect discard = Rect.FromXYWH(width - 2.0f - discardWidth, buttonY, discardWidth, ButtonHeight);
                    Rect remap = Rect.FromXYWH(discard.min.x - ButtonGap - remapWidth, discard.min.y, remapWidth, ButtonHeight);
                    float textRight = stacked ? width - 4.0f : remap.min.x - 6.0f;
                    float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
                    string what = LostText(instance, entry.Override);
                    string reason = " — " + entry.Reason.TrimStart('!');
                    draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, MathF.Max(textRight, 0.0f), RowHeight));
                    draw.Text(new Vector2(10.0f, textY), Style.Color(StyleColor.Text), what);
                    draw.Text(new Vector2(10.0f + Gui.MeasureText(what).x, textY), Style.Color(StyleColor.TextDim), reason);
                    draw.PopClip();
                    if (Gui.HitArea("##lost_hit", Rect.FromXYWH(0.0f, 0.0f, textRight, RowHeight)).Hovered())
                        Gui.Tooltip(what + reason + "\nKept until you remap it to another field or discard it");
                    bool canRemap = entry.Override.Op == PrefabOps.Set && RemapCandidates(instance, entry.Override).Count > 0;
                    if (ToggleButton.Draw(draw, "##remap", remap, Icon.None, null, "Remap...", null,
                        entry.Override.Op != PrefabOps.Set ? "Only field values can be remapped" : canRemap ? "Point it at another field" : "No field to point it at",
                        false, editable && canRemap, ToggleDot.None).Clicked())
                        PrefabOverlay.OpenMenu(new ContextMenuContext(RemapSource, new object[] { new PrefabOverrideTarget(instance, entry.Override) }, null));
                    if (ToggleButton.Draw(draw, "##discard", discard, Icon.None, null, "Discard", null, "Drop it for good", false, editable, ToggleDot.None).Clicked())
                        PrefabInstances.Revert(instance, entry.Override);
                }
            }
        }

        private static string LostText(PrefabInstance instance, PrefabOverride entry) => entry.Op == PrefabOps.Set
            ? $"{ComponentName(instance, entry.Target, entry.Component)}.{FieldName(entry.Field)} = {PrefabStyle.ValueText(entry.Value)}"
            : PrefabApply.Describe(entry, p => ActorName(instance, p));

        // Fields a lost value can move to: the other fields of its component when that still exists, else fields with
        // the same name on any actor of the instance.
        public static List<(string Path, string Component, string Field, string Label)> RemapCandidates(PrefabInstance instance, PrefabOverride entry)
        {
            List<(string, string, string, string)> result = new();
            string leaf = FieldName(entry.Field);
            if (instance.Current.Find(entry.Target) is { Removed: false } owner && owner.Component(entry.Component) is { } same)
            {
                foreach (string field in FieldsOf(same))
                    if (field != entry.Field)
                        result.Add((owner.Path, same.Id, field, $"{ComponentName(instance, owner.Path, same.Id)}.{FieldName(field)}"));
                return result;
            }
            foreach (PrefabResolvedActor actor in instance.Current.Live)
                foreach (SceneComponentAsset component in actor.Actor.Components)
                    foreach (string field in FieldsOf(component))
                        if (string.Equals(FieldName(field), leaf, StringComparison.OrdinalIgnoreCase))
                            result.Add((actor.Path, component.Id, field, $"{actor.Name} · {TypeName(component.Type)}.{FieldName(field)}"));
            return result;
        }

        private static IEnumerable<string> FieldsOf(SceneComponentAsset component)
        {
            foreach ((string name, JsonNode? _) in component.Fields)
                yield return name;
            for (int i = 0; i < component.Data.Count; i++)
                foreach ((string name, JsonNode? _) in component.Data[i])
                    yield return $"data[{i}].{name}";
        }

        // ------------------------------------------------------------
        // Names
        // ------------------------------------------------------------
        private static string GroupOf(PrefabInstance instance, PrefabOverride entry) => entry.Op switch
        {
            PrefabOps.AddActor or PrefabOps.AddInstance => entry.Parent,
            PrefabOps.RemoveActor => instance.Current.Find(entry.Target)?.Parent ?? entry.Target,
            _ => entry.Target,
        };

        private static string ActorName(PrefabInstance instance, string path) =>
            path.Length == 0 ? ActorTree.GetName(instance.Root)
            : instance.ActorAt(path) is var actor && actor.Value != 0 ? ActorTree.GetName(actor) : instance.Current.Find(path)?.Name ?? path;

        private static string ComponentName(PrefabInstance instance, string path, string component)
        {
            if (component == PrefabResolved.TransformComponent)
                return "Transform";
            PrefabResolvedActor? actor = instance.Current.Find(path);
            string? type = actor?.Component(component)?.Type ?? actor?.RemovedComponents.FirstOrDefault(c => string.Equals(c.Id, component, StringComparison.OrdinalIgnoreCase))?.Type;
            return type is not null ? TypeName(type) : component;
        }

        public static string TypeName(string typeKey)
        {
            string name = typeKey.Split(',')[0];
            int dot = name.LastIndexOf('.');
            return SerializedProperty.Nicify(dot >= 0 ? name[(dot + 1)..] : name);
        }

        public static string FieldName(string field)
        {
            if (field.StartsWith("data[", StringComparison.Ordinal) && field.IndexOf("].", StringComparison.Ordinal) is int cut and > 0)
                field = field[(cut + 2)..];
            return SerializedProperty.Nicify(field);
        }

        private static string Fit(string text, float width)
        {
            if (Gui.MeasureText(text).x <= width)
                return text;
            for (int cut = text.Length - 1; cut > 1; cut--)
                if (Gui.MeasureText(text[..cut] + "...").x <= width)
                    return text[..cut] + "...";
            return text;
        }

        private static bool Same(PrefabOverride a, PrefabOverride b) => a.ToJSON().ToJsonString() == b.ToJSON().ToJsonString();

        // XG_UI_TEST_PREFAB_OVERRIDES=apply|remap: opens the first row's Apply menu (or the first orphan's Remap menu)
        // 90 draws after the tab shows.
        private static void UpdateHook(PrefabInstance instance, List<PrefabOverride> overrides, List<PrefabAppliedOverride> lost)
        {
            string? hook = Environment.GetEnvironmentVariable("XG_UI_TEST_PREFAB_OVERRIDES");
            if (hook is null || _hookFrames < 0 || ++_hookFrames != 90)
                return;
            _hookFrames = -1;
            if (hook == "apply" && overrides.Count > 0)
                PrefabOverlay.OpenMenu(new ContextMenuContext(ApplySource, new object[] { new PrefabOverrideTarget(instance, overrides[0]) }, null), new Vector2(120.0f, 160.0f));
            else if (hook == "remap" && lost.Count > 0)
                PrefabOverlay.OpenMenu(new ContextMenuContext(RemapSource, new object[] { new PrefabOverrideTarget(instance, lost[0].Override) }, null), new Vector2(120.0f, 160.0f));
            Debug.Log($"[Prefabs] Overrides tab: {overrides.Count} override(s), {lost.Count} orphaned; hook {hook}");
        }
    }

    // Apply ▾ on an override row: Apply to each prefab of the instance's chain, disabled with the reason.
    public sealed class PrefabApplyMenu : IContextMenuTool
    {
        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == PrefabOverridesTab.ApplySource && context.Targets.FirstOrDefault() is PrefabOverrideTarget or PrefabOverrideGroupTarget ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is PrefabOverrideGroupTarget group)
            {
                foreach (string guid in PrefabInstances.ApplyTargets(group.Instance))
                {
                    List<PrefabOverride> applicable = group.Overrides.Where(o => PrefabInstances.ApplyBlockedReason(group.Instance, o, guid) is null).ToList();
                    string name = PrefabCache.NameOf(guid);
                    string tip = applicable.Count == 0 ? $"None of the overrides on {group.Label} can go into {name}"
                        : $"Write {applicable.Count} override(s) on {group.Label} into {name}{(applicable.Count < group.Overrides.Count ? $" ({group.Overrides.Count - applicable.Count} can't)" : string.Empty)}; every instance gets them";
                    menu.Item($"Apply to {name}", Icon.Save, () => PrefabInstances.Apply(group.Instance, applicable, guid), enabled: applicable.Count > 0 && !PlayMode.IsActive, tooltip: tip);
                }
                return;
            }
            if (context.Targets.FirstOrDefault() is not PrefabOverrideTarget target)
                return;
            foreach (string guid in PrefabInstances.ApplyTargets(target.Instance))
            {
                string? why = PrefabInstances.ApplyBlockedReason(target.Instance, target.Override, guid);
                menu.Item($"Apply to {PrefabCache.NameOf(guid)}", Icon.Save, () => PrefabInstances.Apply(target.Instance, new[] { target.Override }, guid),
                    enabled: why is null && !PlayMode.IsActive, tooltip: why ?? $"Write it into {PrefabCache.NameOf(guid)}; every instance gets it");
            }
        }
    }

    // Remap... on an orphaned override: the fields it can move to.
    public sealed class PrefabRemapMenu : IContextMenuTool
    {
        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == PrefabOverridesTab.RemapSource && context.Targets.FirstOrDefault() is PrefabOverrideTarget ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is not PrefabOverrideTarget target)
                return;
            List<ContextMenu.ListItem> items = PrefabOverridesTab.RemapCandidates(target.Instance, target.Override).Select(c => new ContextMenu.ListItem(c.Label, Icon.Data, () =>
            {
                PrefabOverride replacement = target.Override.Clone();
                replacement.Target = c.Path;
                replacement.Component = c.Component;
                replacement.Field = c.Field;
                PrefabInstances.Replace(target.Instance, target.Override, replacement);
            }, Tooltip: $"Set {c.Label} to {PrefabStyle.ValueText(target.Override.Value)}")).ToList();
            menu.List("Remap to", items, 10);
        }
    }
}
