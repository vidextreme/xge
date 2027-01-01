// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Layers and traits in the Hierarchy: optional icons after each actor's name (the layer, a line, the traits), which
    // open the same lists as the Inspector, the @layer: and @trait: searches, and a filter by layer and trait that keeps
    // the tree (matching actors under dimmed parents).
    public sealed partial class HierarchyPanel
    {
        private const int NavmeshTrait = 4;
        private const float LabelStep = 16.0f;
        private const float LabelSeparator = 7.0f;
        private const float LayerNameWidth = 400.0f;
        private const float LabelMenuWidth = 220.0f;
        private const float ChipHeight = 18.0f;
        private const float ChipIcon = 12.0f;
        private const float ChipClose = 17.0f;
        private const string ViewMenuId = "##hierarchy_view_menu";
        private const string FilterMenuId = "##hierarchy_filter_menu";
        private const string LayerMenuId = "##hierarchy_layer_menu";
        private const string TraitMenuId = "##hierarchy_trait_menu";
        private const string LayerSearch = "@layer:";
        private const string TraitSearch = "@trait:";
        private const string NoNavmesh = "Not in Navmesh";

        private static readonly Color32 _labelLine = new(255, 255, 255, 56);
        private static readonly Color32 _labelHover = new(255, 255, 255, 36);
        private static readonly Color32 _offNavmesh = new(154, 154, 154, 255);
        private static readonly Color32 _chipBorderBase = new(26, 26, 26, 255);
        private static readonly Color32 _chipFillBase = new(28, 28, 28, 255);

        private readonly record struct Chip(bool IsLayer, int Index, NodeLabelLook Look, string Text);

        private bool _showLayers;
        private bool _showLayerNames = true;
        private bool _showTraits;
        // Bits: layers, and traits as actors have them (Ignore Navigation = not in the navmesh). Nothing set = no filter.
        private uint _filterLayers;
        private uint _filterTraits;
        private bool _filterAllTraits;
        private readonly HashSet<ulong> _filterKept = new();
        private int _filterMatches;
        private int _filterTotal;
        private string? _openLabelMenu;
        private Vector2 _labelMenuAt;
        private ActorID _labelMenuActor;
        // Test hook: this actor's traits show their capsule as if the mouse were on the first one.
        private ActorID _labelTipActor;

        private bool IsFiltering => (_filterLayers | _filterTraits) != 0;

        private void SaveLabelState(JsonObject state)
        {
            state["showLayers"] = _showLayers;
            state["showLayerNames"] = _showLayerNames;
            state["showTraits"] = _showTraits;
            state["filterLayers"] = _filterLayers;
            state["filterTraits"] = _filterTraits;
            state["filterAllTraits"] = _filterAllTraits;
        }

        private void LoadLabelState(JsonObject state)
        {
            _showLayers = state["showLayers"]?.GetValue<bool>() ?? false;
            _showLayerNames = state["showLayerNames"]?.GetValue<bool>() ?? true;
            _showTraits = state["showTraits"]?.GetValue<bool>() ?? false;
            _filterLayers = state["filterLayers"]?.GetValue<uint>() ?? 0;
            _filterTraits = state["filterTraits"]?.GetValue<uint>() ?? 0;
            _filterAllTraits = state["filterAllTraits"]?.GetValue<bool>() ?? false;
        }

        // ------------------------------------------------------------
        // Matching
        // ------------------------------------------------------------
        // The traits the Hierarchy shows of an actor: the project's, Ignore Navigation and Prefab.
        private static uint ShownTraits(ActorID actor) =>
            (uint)ActorTree.GetTraits(actor) & (~0u << TraitProjectSettings.Active.First | 1u << NavmeshTrait | 1u << NodeHeader.Prefab);

        private static string TraitName(int trait) => trait == NavmeshTrait ? NoNavmesh : NodeHeader.NameOf(trait);

        private static NodeLabelLook TraitLook(int trait) => trait == NavmeshTrait
            ? new NodeLabelLook(new ComponentIcon(Icon.SceneGrid, null, _offNavmesh), _offNavmesh, false)
            : NodeHeader.LookOf(trait);

        private bool PassesFilter(ActorID actor)
        {
            if (ArchetypeDriver.IsCompositionActor(actor))
                return false;
            if (_filterLayers != 0 && (_filterLayers & 1u << (int)ActorTree.GetLayer(actor)) == 0)
                return false;
            uint have = (uint)ActorTree.GetTraits(actor) & _filterTraits;
            return _filterTraits == 0 || (_filterAllTraits ? have == _filterTraits : have != 0);
        }

        // null = not a layer or trait search.
        private static bool? MatchesLabel(ActorID actor, string search)
        {
            bool layer = search.StartsWith(LayerSearch, StringComparison.OrdinalIgnoreCase);
            if (!layer && !search.StartsWith(TraitSearch, StringComparison.OrdinalIgnoreCase))
                return null;
            if (ArchetypeDriver.IsCompositionActor(actor))
                return false;
            string text = search[(layer ? LayerSearch : TraitSearch).Length..].Trim();
            if (layer)
                return LayerProjectSettings.Active.Name((int)ActorTree.GetLayer(actor)).Contains(text, StringComparison.OrdinalIgnoreCase);
            uint traits = ShownTraits(actor);
            for (int i = 0; i < NodeLabelSettings.Count; i++)
                if ((traits & 1u << i) != 0 && TraitName(i).Contains(text, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // The actors that match and the parents above them, before the rows are built.
        private void UpdateFilter()
        {
            _filterKept.Clear();
            _filterMatches = 0;
            _filterTotal = 0;
            if (!IsFiltering)
                return;
            foreach (ActorID root in _roots)
                KeepMatching(root);
        }

        private bool KeepMatching(ActorID actor)
        {
            bool kept = false;
            if (!ArchetypeDriver.IsCompositionActor(actor))
            {
                ++_filterTotal;
                if (PassesFilter(actor))
                {
                    ++_filterMatches;
                    kept = true;
                }
            }
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
                kept |= KeepMatching(child);
            if (kept)
                _filterKept.Add(actor.Value);
            return kept;
        }

        // While filtering, a container without a kept row under it goes away again.
        private void CloseFiltered(int index)
        {
            if (index < 0)
                return;
            CloseRow(index);
            if (!IsFiltering)
                return;
            Row row = _rows[index];
            row.HasChildren = row.LastDescendant > index;
            _rows[index] = row;
            if (!row.HasChildren && row.Kind != RowKind.Actor)
                _rows.RemoveAt(index);
        }

        private bool IsContext(Row row) => IsFiltering && ActiveSearch.Length == 0 && (row.Kind != RowKind.Actor || !PassesFilter(new ActorID(row.Id)));

        // ------------------------------------------------------------
        // Toolbar
        // ------------------------------------------------------------
        private void DrawLabelButtons()
        {
            if (Gui.IconButton("##hierarchy_filter", Icon.Filter, 22.0f, Style.Color(IsFiltering ? StyleColor.Accent : StyleColor.Text)))
                OpenLabelMenu(FilterMenuId, Gui.ItemRect.min + new Vector2(0.0f, 24.0f));
            Gui.Tooltip("Filter by layer and trait");
            if (Gui.IconButton("##hierarchy_view", Icon.View, 22.0f, Style.Color(_showLayers || _showTraits ? StyleColor.Accent : StyleColor.Text)))
                OpenLabelMenu(ViewMenuId, Gui.ItemRect.min + new Vector2(0.0f, 24.0f));
            Gui.Tooltip("Show layers and traits in the rows");
        }

        private void OpenLabelMenu(string id, Vector2 position)
        {
            _openLabelMenu = id;
            _labelMenuAt = position;
        }

        private List<Chip> FilterChips()
        {
            List<Chip> chips = new();
            for (int i = 0; i < NodeLabelSettings.Count; i++)
                if ((_filterLayers & 1u << i) != 0)
                    chips.Add(new Chip(true, i, NodeLabelLook.OfLayer(i), LayerProjectSettings.Active.Name(i)));
            for (int i = 0; i < NodeLabelSettings.Count; i++)
                if ((_filterTraits & 1u << i) != 0)
                    chips.Add(new Chip(false, i, TraitLook(i), TraitName(i)));
            return chips;
        }

        // What is filtered, as capsules with an x, then the count and Clear. They wrap in a narrow panel.
        private void DrawFilterLine()
        {
            if (!IsFiltering)
                return;
            List<Chip> chips = FilterChips();
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            string count = $"{_filterMatches} of {_filterTotal}";
            const string clear = "Clear";
            const float pad = 6.0f, gap = 4.0f, line = ChipHeight + 4.0f;
            float clearWidth = Gui.MeasureText(clear).x + 12.0f;
            float tail = Gui.MeasureText(count).x + 8.0f + clearWidth;
            List<Rect> rects = new();
            float x = pad, y = 2.0f;
            using (Gui.Font(FontStyle.Default, 11.0f))
                foreach (Chip chip in chips)
                {
                    float chipWidth = MathF.Min(MathF.Ceiling(7.0f + ChipIcon + 4.0f + Gui.MeasureText(chip.Text).x + 2.0f + ChipClose), width - pad * 2.0f);
                    if (x > pad && x + chipWidth > width - pad)
                    {
                        x = pad;
                        y += line;
                    }
                    rects.Add(Rect.FromXYWH(x, y, chipWidth, ChipHeight));
                    x += chipWidth + gap;
                }
            if (x > pad && x + tail > width - pad)
                y += line;
            using var canvas = Gui.Canvas("##hierarchy_filter_line", new Vector2(0.0f, y + line));
            Painter draw = canvas.Draw;
            for (int i = 0; i < chips.Count; i++)
                using (Gui.Id(i))
                    DrawFilterChip(draw, rects[i], chips[i]);
            float textY = MathF.Round(y + (ChipHeight - Gui.MeasureText("A").y) * 0.5f);
            draw.Text(new Vector2(width - pad - tail, textY), Style.Color(StyleColor.TextDim), count);
            Rect button = Rect.FromXYWH(width - pad - clearWidth, y, clearWidth, ChipHeight);
            Result hit = Gui.HitArea("##clear", button);
            Gui.Tooltip("Show every actor again");
            if (hit.Hovered())
                draw.RectFilled(button, Style.Color(StyleColor.ButtonHover), 2.0f);
            draw.Text(new Vector2(button.min.x + 6.0f, textY), Style.Color(StyleColor.Text), clear);
            if (hit.Clicked())
                ClearFilter();
        }

        private void DrawFilterChip(Painter draw, Rect rect, in Chip chip)
        {
            Color32 tone = NodeLabelLook.Lighten(chip.Look.Color);
            draw.RectFilled(rect, NodeLabelLook.Mix(tone, _chipFillBase, 0.16f), ChipHeight * 0.5f);
            draw.Rect(rect, NodeLabelLook.Mix(tone, _chipBorderBase, 0.5f), ChipHeight * 0.5f);
            float middle = rect.min.y + ChipHeight * 0.5f;
            DrawLabelIcon(draw, chip.Look, new Vector2(rect.min.x + 7.0f + ChipIcon * 0.5f, middle), ChipIcon, tone, !chip.IsLayer && chip.Index == NavmeshTrait);
            Rect close = new(new Vector2(rect.max.x - ChipClose, rect.min.y), rect.max);
            using (Gui.Font(FontStyle.Default, 11.0f))
            {
                float textX = rect.min.x + 7.0f + ChipIcon + 4.0f;
                string text = ComponentsInspectorTool.FitText(chip.Text, close.min.x - textX);
                draw.Text(new Vector2(textX, MathF.Round(middle - Gui.MeasureText("A").y * 0.5f)), tone, text);
            }
            Result hit = Gui.HitArea("##remove", close);
            Gui.Tooltip($"Remove {chip.Text} from the filter");
            tone.a = (byte)(hit.Hovered() ? 255 : 150);
            Vector2 center = new(close.Center.x - 1.0f, close.Center.y);
            draw.Line(center + new Vector2(-2.5f, -2.5f), center + new Vector2(2.5f, 2.5f), tone, 1.2f);
            draw.Line(center + new Vector2(-2.5f, 2.5f), center + new Vector2(2.5f, -2.5f), tone, 1.2f);
            if (hit.Clicked())
                ToggleFilter(chip.IsLayer, chip.Index);
        }

        private void ToggleFilter(bool layer, int index)
        {
            if (layer)
                _filterLayers ^= 1u << index;
            else
                _filterTraits ^= 1u << index;
            _rowsStale = true;
        }

        private void ClearFilter()
        {
            _filterLayers = 0;
            _filterTraits = 0;
            _rowsStale = true;
        }

        // ------------------------------------------------------------
        // Rows
        // ------------------------------------------------------------
        private static void DrawLabelIcon(Painter draw, in NodeLabelLook look, Vector2 center, float size, Color32? tint, bool crossed)
        {
            look.Draw(draw, center, size, tint);
            if (crossed)
                draw.Line(center + new Vector2(-size, -size) * 0.45f, center + new Vector2(size, size) * 0.45f, tint ?? look.Color, 1.4f);
        }

        // Draws the layer and the traits after the name (extent = where the marks end, from x); returns the new extent.
        private float DrawLabels(Painter draw, Row row, float x, float extent, float textY, bool rowHovered, bool inactive)
        {
            ActorID actor = new(row.Id);
            if (!_showLayers && !_showTraits || ArchetypeDriver.IsCompositionActor(actor))
                return extent;
            bool editable = NodeHeader.CanEdit(actor);
            float left = -(TreeArrowOffset + row.Depth * TreeIndent), clip = left + _nameWidth;
            byte alpha = inactive ? (byte)90 : (byte)255;
            uint traits = _showTraits ? ShownTraits(actor) : 0;
            float at = extent;
            int layer = _showLayers ? (int)ActorTree.GetLayer(actor) : 0;
            if (_showLayers)
            {
                string? name = layer != 0 && _showLayerNames && _listWidth >= LayerNameWidth ? LayerProjectSettings.Active.Name(layer) : null;
                float width = LabelStep + (name is null ? 0.0f : Gui.MeasureText(name).x + 3.0f);
                Result hit = LabelHit("##layer", Rect.FromXYWH(x + at, 1.0f, width, RowHeight - 2.0f), clip);
                if (hit.Hovered() && editable)
                    draw.RectFilled(Rect.FromXYWH(x + at, 1.0f, width, RowHeight - 2.0f), _labelHover, 3.0f);
                Vector2 center = new(x + at + LabelStep * 0.5f, RowHeight * 0.5f);
                if (layer != 0)
                {
                    NodeLabelLook look = NodeLabelLook.OfLayer(layer);
                    DrawLabelIcon(draw, look, center, 13.0f, Fade(NodeLabelLook.Lighten(look.Color), alpha), false);
                    if (name is not null)
                        draw.Text(new Vector2(x + at + LabelStep + 1.0f, textY), Fade(Style.Color(StyleColor.TextDim), alpha), name);
                }
                else if (editable && (rowHovered || hit.Hovered()))
                    draw.Icon(Icon.Stack, center, 13.0f, hit.Hovered() ? HierarchyStyle.UnsetHover : HierarchyStyle.Unset);
                if (hit.Hovered())
                    Gui.Tooltip($"Layer: {LayerProjectSettings.Active.Name(layer)}" + (editable ? string.Empty : "\nLocked: unlock the actor to change it"));
                if (hit.Clicked() && editable)
                    OpenRowMenu(LayerMenuId, actor);
                at += width;
                if (layer != 0)
                    extent = at + 4.0f;
            }
            if (!_showTraits)
                return extent;
            if (_showLayers)
            {
                if (layer != 0 && traits != 0)
                    draw.RectFilled(Rect.FromXYWH(MathF.Round(x + at + 3.0f), 4.0f, 1.0f, 12.0f), Fade(_labelLine, (byte)(alpha * _labelLine.a / 255)));
                at += LabelSeparator;
            }
            bool none = (traits & ~(1u << NodeHeader.Prefab)) == 0;
            void AddPlace()
            {
                Rect empty = Rect.FromXYWH(x + at, 1.0f, LabelStep, RowHeight - 2.0f);
                Result hit = editable ? LabelHit("##no_traits", empty, clip) : Result.None;
                if (editable && (rowHovered || hit.Hovered()))
                    draw.Icon(Icon.Plus, empty.Center, 11.0f, hit.Hovered() ? HierarchyStyle.UnsetHover : HierarchyStyle.Unset);
                if (hit.Hovered())
                    Gui.Tooltip("No traits. Click to add one");
                if (hit.Clicked())
                    OpenRowMenu(TraitMenuId, actor);
            }
            if (traits == 0)
            {
                AddPlace();
                return extent;
            }
            for (int i = 0; i < NodeLabelSettings.Count; i++)
            {
                if ((traits & 1u << i) == 0)
                    continue;
                Rect cell = Rect.FromXYWH(x + at, 1.0f, LabelStep, RowHeight - 2.0f);
                NodeLabelLook look = TraitLook(i);
                Result hit;
                using (Gui.Id(i))
                    hit = LabelHit("##trait", cell, clip);
                bool kept = i == NodeHeader.Prefab;
                if (hit.Hovered() && !kept)
                    draw.RectFilled(cell, _labelHover, 3.0f);
                DrawLabelIcon(draw, look, cell.Center, look.Icon is null ? 11.0f : 13.0f, Fade(NodeLabelLook.Lighten(look.Color), alpha), i == NavmeshTrait);
                if (hit.Hovered() || actor == _labelTipActor && (traits & (1u << i) - 1) == 0)
                    NodeHeader.DrawTip(draw, Rect.FromXYWH(left, 0.0f, _listWidth, RowHeight), cell, new NodeHeader.Capsule(i, look, TraitName(i), i != NavmeshTrait, false));
                if (hit.Clicked() && editable && !kept)
                    OpenRowMenu(TraitMenuId, actor);
                at += LabelStep;
            }
            if (none)
                AddPlace();
            return at + 4.0f;
        }

        // The part of the cell inside the name column.
        private static Result LabelHit(string id, Rect cell, float clip)
        {
            float from = MathF.Max(cell.min.x, 0.0f), to = MathF.Min(cell.max.x, clip);
            return to - from < 3.0f ? Result.None : Gui.HitArea(id, new Rect(new Vector2(from, cell.min.y), new Vector2(to, cell.max.y)));
        }

        private static Color32 Fade(Color32 color, byte alpha) => new(color.r, color.g, color.b, alpha);

        // ------------------------------------------------------------
        // Lists
        // ------------------------------------------------------------
        private void OpenRowMenu(string id, ActorID actor)
        {
            _labelMenuActor = actor;
            _openLabelMenu = id;
            _labelMenuAt = new Vector2(float.NaN, 0.0f);
        }

        private void DrawLabelMenus()
        {
            if (_openLabelMenu is { } open)
            {
                _openLabelMenu = null;
                if (float.IsNaN(_labelMenuAt.x))
                    _labelMenuAt = Gui.MousePosition + new Vector2(4.0f, 4.0f);
                Gui.OpenPopup(open);
            }
            DrawViewMenu();
            DrawFilterMenu();
            DrawLayerMenu();
            DrawTraitMenu();
        }

        private PopupScope LabelPopup(string id) => Gui.Popup(id, _labelMenuAt, new Vector2(LabelMenuWidth, 0.0f), 4.0f);

        private void DrawViewMenu()
        {
            using var popup = LabelPopup(ViewMenuId);
            if (!popup.IsOpen)
                return;
            NodeHeader.Heading("Show in Rows");
            float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
            using var canvas = Gui.Canvas("##view_rows", new Vector2(width, NodeLabelRow.Step * 3.0f));
            Painter draw = canvas.Draw;
            if (ToggleButton.Draw(draw, "##layers", Rect.FromXYWH(0.0f, 0.0f, width, NodeLabelRow.Height), Icon.Stack, null, "Layers", null,
                "Each actor's layer after its name, unless it is Default", _showLayers, true, ToggleDot.Check).Clicked())
                _showLayers = !_showLayers;
            if (ToggleButton.Draw(draw, "##names", Rect.FromXYWH(14.0f, NodeLabelRow.Step, width - 14.0f, NodeLabelRow.Height), Icon.UIText, null, "Layer Names", null,
                "The layer's name after its icon, while the panel is wide enough", _showLayerNames, _showLayers, ToggleDot.Check).Clicked() && _showLayers)
                _showLayerNames = !_showLayerNames;
            if (ToggleButton.Draw(draw, "##traits", Rect.FromXYWH(0.0f, NodeLabelRow.Step * 2.0f, width, NodeLabelRow.Height), Icon.Tag, null, "Traits", null,
                "Each actor's traits after its name, and a crossed-out icon when navmesh bakes skip it", _showTraits, true, ToggleDot.Check).Clicked())
                _showTraits = !_showTraits;
        }

        private void DrawFilterMenu()
        {
            using var popup = LabelPopup(FilterMenuId);
            if (!popup.IsOpen)
                return;
            Span<int> onLayer = stackalloc int[NodeLabelSettings.Count];
            Span<int> withTrait = stackalloc int[NodeLabelSettings.Count];
            CountLabels(onLayer, withTrait);
            int[] layerCounts = onLayer.ToArray(), traitCounts = withTrait.ToArray();
            LayerProjectSettings settings = LayerProjectSettings.Active;
            List<int> layers = Enumerable.Range(0, NodeLabelSettings.Count).Where(i => settings.IsListed(i) || layerCounts[i] > 0 || (_filterLayers & 1u << i) != 0).ToList();
            List<int> traits = Enumerable.Range(TraitProjectSettings.Active.First, NodeLabelSettings.Count - TraitProjectSettings.Active.First)
                .Where(i => TraitProjectSettings.Active.Labels[i].IsNamed || traitCounts[i] > 0 || (_filterTraits & 1u << i) != 0).Prepend(NodeHeader.Prefab).Prepend(NavmeshTrait).ToList();
            NodeHeader.Heading("Layers");
            NodeHeader.DrawRows("##filter_layers", layers.Count, (draw, row, rect) =>
                FilterRow(draw, rect, true, layers[row], NodeLabelLook.OfLayer(layers[row]), settings.Name(layers[row]), layerCounts[layers[row]]));
            NodeHeader.Heading("Traits");
            DrawFilterMode();
            NodeHeader.DrawRows("##filter_traits", traits.Count, (draw, row, rect) =>
                FilterRow(draw, rect, false, traits[row], TraitLook(traits[row]), TraitName(traits[row]), traitCounts[traits[row]]));
            float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
            using var canvas = Gui.Canvas("##filter_clear", new Vector2(width, NodeLabelRow.Height));
            if (ToggleButton.Draw(canvas.Draw, "##clear_button", Rect.FromXYWH(0.0f, 0.0f, width, NodeLabelRow.Height), Icon.Trash, null, "Clear", null,
                "Show every actor again", false, IsFiltering, ToggleDot.None).Clicked() && IsFiltering)
                ClearFilter();
        }

        private void DrawFilterMode()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 100.0f), half = MathF.Floor((width - 2.0f) * 0.5f);
            using var canvas = Gui.Canvas("##filter_mode", new Vector2(width, NodeLabelRow.Step));
            for (int i = 0; i < 2; i++)
            {
                bool all = i == 1;
                if (!ToggleButton.Draw(canvas.Draw, all ? "##all" : "##any", Rect.FromXYWH(i * (half + 2.0f), 0.0f, half, NodeLabelRow.Height), Icon.None, null, all ? "All" : "Any", null,
                    all ? "Actors with every picked trait" : "Actors with at least one of the picked traits", _filterAllTraits == all, true, ToggleDot.Radio).Clicked())
                    continue;
                _filterAllTraits = all;
                _rowsStale = true;
            }
        }

        private void FilterRow(Painter draw, Rect rect, bool layer, int index, NodeLabelLook look, string name, int count)
        {
            bool on = ((layer ? _filterLayers : _filterTraits) & 1u << index) != 0;
            string text = count.ToString();
            float textWidth = Gui.MeasureText(text).x;
            string fit = ComponentsInspectorTool.FitText(name, rect.Width - ToggleButton.IconSize - 12.0f - textWidth - 22.0f);
            bool clicked = NodeLabelRow.Draw(draw, (layer ? "##layer" : "##trait") + index, rect, look, fit, $"{name}: {count} actor{(count == 1 ? string.Empty : "s")}", on, ToggleDot.Check);
            draw.Text(new Vector2(rect.max.x - 14.0f - textWidth, MathF.Round(rect.Center.y - Gui.MeasureText("A").y * 0.5f)), Style.Color(on ? StyleColor.TextOnAccent : StyleColor.TextDim), text);
            if (clicked)
                ToggleFilter(layer, index);
        }

        private static void CountLabels(Span<int> layers, Span<int> traits)
        {
            List<ActorID> open = new(), children = new();
            ActorTree.GetRoots(open);
            while (open.Count > 0)
            {
                ActorID actor = open[^1];
                open.RemoveAt(open.Count - 1);
                ActorTree.GetChildren(actor, children);
                open.AddRange(children);
                if (ArchetypeDriver.IsCompositionActor(actor))
                    continue;
                ++layers[(int)ActorTree.GetLayer(actor)];
                uint have = ShownTraits(actor);
                for (int i = 0; i < NodeLabelSettings.Count; i++)
                    if ((have & 1u << i) != 0)
                        ++traits[i];
            }
        }

        // ------------------------------------------------------------
        // Changing them
        // ------------------------------------------------------------
        // The whole selection when the clicked actor is part of it.
        private List<ActorID> LabelTargets()
        {
            IEnumerable<ActorID> picked = Selection.Contains(_labelMenuActor) ? Selection.Actors : [_labelMenuActor];
            return picked.Where(a => ActorTree.GetName(a).Length > 0 && NodeHeader.CanEdit(a)).ToList();
        }

        // The actors under the targets that aren't targets themselves.
        private static List<ActorID> LabelChildren(List<ActorID> targets) =>
            targets.SelectMany(NodeHeader.Descendants).Distinct().Where(a => !targets.Contains(a)).ToList();

        private void DrawLayerMenu()
        {
            int picked = -1;
            List<ActorID> targets;
            using (var popup = LabelPopup(LayerMenuId))
            {
                if (!popup.IsOpen)
                    return;
                targets = LabelTargets();
                if (targets.Count == 0)
                {
                    Gui.ClosePopup();
                    return;
                }
                LayerProjectSettings settings = LayerProjectSettings.Active;
                HashSet<int> current = targets.Select(a => (int)ActorTree.GetLayer(a)).ToHashSet();
                List<int> layers = Enumerable.Range(0, NodeLabelSettings.Count).Where(i => settings.IsListed(i) || current.Contains(i)).ToList();
                NodeHeader.Heading(targets.Count == 1 ? "Layer" : $"Layer of {targets.Count} actors");
                NodeHeader.DrawRows("##layers", layers.Count, (draw, row, rect) =>
                {
                    int layer = layers[row];
                    bool on = current.Contains(layer);
                    if (NodeLabelRow.Draw(draw, "##layer" + layer, rect, NodeLabelLook.OfLayer(layer), $"{layer}: {settings.Name(layer)}",
                            on && current.Count > 1 ? "Some of them are on this layer" : on ? "The current layer. Click to set it on the children" : "Use this layer",
                            on && current.Count == 1, on && current.Count > 1 ? ToggleDot.Mixed : ToggleDot.Radio))
                        picked = layer;
                });
                if (NodeHeader.EditButton("Edit Layers...", "Names, icons and colours of the layers"))
                {
                    Gui.ClosePopup();
                    ProjectSettingsDialog.Open(LayerProjectSettings.Id);
                }
                if (picked >= 0)
                    Gui.ClosePopup();
            }
            if (picked >= 0)
                PickLayer(targets, picked);
        }

        private static void PickLayer(List<ActorID> targets, int layer)
        {
            string name = NodeHeader.Short(LayerProjectSettings.Active.Name(layer));
            ChangeLabels(targets, a => ActorTree.GetLayer(a) != (uint)layer, a => ActorTree.SetLayer(a, (uint)layer), "Set Layer",
                $"Set the children to the layer \"{name}\" too?", $"Set the children to the layer \"{name}\"?", "Set on Children", "on another layer", NodeLabelLook.OfLayer(layer), $"set layer {layer}");
        }

        private void DrawTraitMenu()
        {
            int pressed = -1;
            List<ActorID> targets;
            using (var popup = LabelPopup(TraitMenuId))
            {
                if (!popup.IsOpen)
                    return;
                targets = LabelTargets();
                if (targets.Count == 0)
                {
                    Gui.ClosePopup();
                    return;
                }
                NodeTraits any = targets.Aggregate(NodeTraits.None, (sum, a) => sum | ActorTree.GetTraits(a));
                if (targets.Count > 1)
                    NodeHeader.Heading($"{targets.Count} actors");
                NodeHeader.Heading("Engine");
                NodeHeader.DrawRows("##engine", 1, (draw, _, rect) => pressed = TraitRow(draw, rect, targets, NavmeshTrait) ? NavmeshTrait : pressed);
                NodeHeader.Heading("Project");
                List<int> listed = TraitMaskField.Listed(any);
                if (listed.Count == 0)
                    NodeHeader.Heading("No project traits yet");
                else
                    NodeHeader.DrawRows("##project", listed.Count, (draw, row, rect) => pressed = TraitRow(draw, rect, targets, listed[row]) ? listed[row] : pressed);
                if (NodeHeader.EditButton("Edit Traits...", "Names, icons and colours of the project's traits"))
                {
                    Gui.ClosePopup();
                    ProjectSettingsDialog.Open(TraitProjectSettings.Id);
                }
                if (pressed >= 0 && LabelChildren(targets).Any(a => NodeHeader.Has(a, pressed) == targets.All(t => NodeHeader.Has(t, pressed))))
                    Gui.ClosePopup();
            }
            if (pressed >= 0)
                ChangeTrait(targets, pressed, !targets.All(a => NodeHeader.Has(a, pressed)));
        }

        private static bool TraitRow(Painter draw, Rect rect, List<ActorID> targets, int trait)
        {
            int have = targets.Count(a => NodeHeader.Has(a, trait));
            bool on = have == targets.Count;
            string name = NodeHeader.NameOf(trait);
            string tooltip = trait == NavmeshTrait ? "Navmesh bakes read the actor's colliders" : on ? $"Remove {name}" : $"Add {name}";
            return NodeLabelRow.Draw(draw, "##row" + trait, rect, NodeHeader.LookOf(trait), name, tooltip, on, have > 0 && !on ? ToggleDot.Mixed : ToggleDot.Check);
        }

        private static void ChangeTrait(List<ActorID> targets, int trait, bool on)
        {
            string name = NodeHeader.NameOf(trait), verb = on ? "Add" : "Remove";
            NodeTraits bit = NodeHeader.Bit(trait);
            bool set = on != (trait == NavmeshTrait);
            ChangeLabels(targets, a => NodeHeader.Has(a, trait) != on, a => ActorTree.SetTraits(a, bit, set ? bit : NodeTraits.None), verb + " Trait",
                $"{verb} \"{NodeHeader.Short(name)}\" {(on ? "to" : "from")} the children too?", string.Empty, null, on ? "without it" : "with it", NodeHeader.LookOf(trait),
                $"{(on ? "added" : "removed")} {name}");
        }

        // Changes the targets that differ, and asks when children would change too. alreadyMessage: the question when only the
        // children differ. state says how those children are now.
        private static void ChangeLabels(List<ActorID> targets, Func<ActorID, bool> differs, Action<ActorID> apply, string title, string message, string alreadyMessage, string? childrenLabel,
            string state, NodeLabelLook look, string log)
        {
            List<ActorID> own = targets.Where(differs).ToList();
            List<ActorID> all = LabelChildren(targets), children = all.Where(differs).ToList();
            void Apply(List<ActorID> actors)
            {
                foreach (ActorID actor in actors)
                    apply(actor);
                Debug.Log($"[Debug] Hierarchy {log} on {actors.Count} actor(s)");
            }
            if (children.Count == 0)
            {
                if (own.Count > 0)
                    Apply(own);
                return;
            }
            string owner = targets.Count == 1 ? NodeHeader.Short(ActorTree.GetName(targets[0])) : "them";
            string detail = $"{children.Count} of the {all.Count} actors under {owner} {(children.Count == 1 ? "is" : "are")} {state}.";
            bool childrenOnly = own.Count == 0;
            NodeHeader.Ask(title, childrenOnly ? alreadyMessage : message, detail, look, childrenOnly ? childrenLabel : null, () => Apply([.. own, .. children]), childrenOnly ? null : () => Apply(own),
                oneLabel: targets.Count == 1 ? "This Actor Only" : "These Actors Only");
        }

        // ------------------------------------------------------------
        // Test hook
        // ------------------------------------------------------------
        // Verbs of XG_UI_TEST_HIERARCHY_STATE: labels:<layers|names|nonames|traits|off>[+...], labelfilter:<layer=N|trait=N|all|any|clear>[+...],
        // labelmenu:<view|filter|layer=<actor>|trait=<actor>>, layer:<actor>=<N>, trait:<actor>=<N> (toggles), labeltip:<actor>, labelrows (logs the rows).
        private static bool LabelHook(string verb, string arg)
        {
            if (ImUI.RegisteredPanels.OfType<HierarchyPanel>().FirstOrDefault() is not { } panel)
                return false;
            string[] parts = arg.Split('+', StringSplitOptions.RemoveEmptyEntries);
            switch (verb)
            {
                case "labels":
                    foreach (string part in parts)
                    {
                        panel._showLayers = part == "layers" || part != "off" && panel._showLayers;
                        panel._showTraits = part == "traits" || part != "off" && panel._showTraits;
                        panel._showLayerNames = part == "names" || part != "nonames" && panel._showLayerNames;
                    }
                    return true;
                case "labelfilter":
                    foreach (string part in parts)
                    {
                        if (part == "clear")
                            panel.ClearFilter();
                        else if (part is "all" or "any")
                            panel._filterAllTraits = part == "all";
                        else if (part.Split('=') is [var kind, var number] && int.TryParse(number, out int index) && index is >= 0 and < NodeLabelSettings.Count)
                            panel.ToggleFilter(kind == "layer", index);
                    }
                    panel._rowsStale = true;
                    return true;
                case "labelmenu":
                    string[] menu = arg.Split('=');
                    if (menu.Length == 2 && FindActor(menu[1]) is { } target)
                    {
                        panel._labelMenuActor = target;
                        panel.OpenLabelMenu(menu[0] == "layer" ? LayerMenuId : TraitMenuId, new Vector2(60.0f, 120.0f));
                    }
                    else
                        panel.OpenLabelMenu(arg == "view" ? ViewMenuId : FilterMenuId, new Vector2(60.0f, 30.0f));
                    return true;
                case "layer" or "trait" when arg.Split('=') is [var name, var value] && FindActor(name) is { } changed && int.TryParse(value, out int bit):
                    panel._labelMenuActor = changed;
                    List<ActorID> targets = panel.LabelTargets();
                    if (targets.Count == 0)
                        Debug.Log($"[Debug] Hierarchy {name} can't be changed");
                    else if (verb == "trait" && bit == NodeHeader.Prefab)
                        Debug.Log("[Debug] Hierarchy the Prefab trait can't be changed");
                    else if (verb == "layer")
                        PickLayer(targets, bit);
                    else
                        ChangeTrait(targets, bit, !targets.All(a => NodeHeader.Has(a, bit)));
                    return true;
                case "labeltip" when FindActor(arg) is { } tipped:
                    panel._labelTipActor = tipped;
                    return true;
                case "labelrows":
                    Debug.Log($"[Debug] Hierarchy rows ({panel._filterMatches} of {panel._filterTotal}): " + string.Join(", ", panel._rows.Select(r =>
                        (panel.IsContext(r) ? "~" : string.Empty) + (r.Kind switch
                        {
                            RowKind.Actor => ActorTree.GetName(new ActorID(r.Id)) + $"[{ActorTree.GetLayer(new ActorID(r.Id))}/{ShownTraits(new ActorID(r.Id)):x}]",
                            RowKind.Group => r.Group!.Name,
                            RowKind.Scene => r.Scene?.Name ?? "runtime",
                            _ => r.Key ?? string.Empty,
                        }))));
                    return true;
                default:
                    return false;
            }
        }
    }
}
