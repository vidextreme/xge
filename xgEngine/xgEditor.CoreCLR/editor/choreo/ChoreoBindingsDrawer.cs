// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Slots and Blackboard rows of a Choreo Driver, made from its graph. A slot the Choreo Driver fills takes actors from
    // the picker or the Hierarchy; the others say who fills them.
    [CustomPropertyDrawer(typeof(ChoreoBindings))]
    public sealed class ChoreoBindingsDrawer : PropertyDrawer
    {
        private const string PopupId = "choreo_slot_actor";
        private readonly ActorPicker _picker = new();
        private readonly ChoreoRowMarks _marks = new();
        private Vector2 _popupAt;
        private (string Slot, int Index) _picking = (string.Empty, 0);

        public override void OnGUI(SerializedProperty property, string label)
        {
            string guid = ChoreoDrivers.GraphOf(property.Target);
            if (ChoreoGraphFiles.Get(guid) is not { } graph)
            {
                Gui.PropertyLabel("Slots", guid.Length == 0 ? "Pick a graph first" : "The graph can't be read");
                return;
            }
            JsonObject json = property.Value is { } value && SerializedValues.Write(value) is JsonObject written ? written : new JsonObject();
            if (json["slots"] is not JsonObject slots)
                json["slots"] = slots = new JsonObject();
            if (json["values"] is not JsonObject values)
                json["values"] = values = new JsonObject();
            ActorID owner = OwnerOf(property.Target);
            bool changed = false;

            Title("Slots");
            foreach (ChoreoSlot slot in graph.Slots)
                changed |= DrawSlot(graph, slot, slots, owner);
            if (_picker.Draw(PopupId, _popupAt, CurrentOf(slots), false) is { } picked)
            {
                Set(slots, _picking.Slot, _picking.Index, picked);
                changed = true;
            }
            if (graph.Blackboard.Count > 0)
            {
                Title("Blackboard");
                foreach (ChoreoEntry entry in graph.Blackboard)
                    changed |= DrawEntry(entry, values);
            }
            foreach (string gone in slots.Select(s => s.Key).Where(id => graph.FindSlot(id) is null).ToArray())
                if (changed)
                    slots.Remove(gone);
            if (changed)
                property.Value = SerializedValues.Read(property.LiveFieldType, json);
        }

        // The driver's actor, asked in the load context the driver comes from.
        private static ActorID OwnerOf(object driver) =>
            driver.GetType().Assembly.GetType(typeof(ActorRef).FullName!)?.GetMethod(nameof(ActorRef.OwnerIdOf), new[] { typeof(object) })?.Invoke(null, new[] { driver }) is ulong id
                ? new ActorID(id) : ActorID.InvalidID;

        private static void Title(string text)
        {
            Gui.Space(3.0f);
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(text);
        }

        private bool DrawSlot(ChoreoGraphData graph, ChoreoSlot slot, JsonObject slots, ActorID owner)
        {
            Type? type = slot.Type.Length > 0 ? ComponentCatalog.Types.FirstOrDefault(t => t.Key == slot.Type)?.Type : null;
            if (slot.IsSelf)
            {
                bool fits = slot.Type.Length == 0 || type is not null && ActorPicker.Qualifies(owner, type);
                Gui.PropertyLabel(slot.Name, owner.Value == 0 ? "this actor" : $"{ActorTree.GetName(owner)} (this actor)");
                if (!fits)
                    ChoreoFields.Wrapped($"##self_{slot.Id}", $"The graph is made for actors with a {ChoreoCatalog.ShortName(slot.Type)}", ChoreoGraphView.IssueColor, 8.0f);
                return false;
            }
            if (slot.FilledBy != ChoreoSlotSource.ChoreoDriver)
            {
                string from = slot.FilledBy == ChoreoSlotSource.Code ? "from code"
                    : graph.Nodes.Find(n => n.PutResultIn == slot.Id || n.PutContextIn == slot.Id || n.Signals.Exists(s => s.PutContextIn == slot.Id)) is { } step
                        ? $"from {new ChoreoScope(graph, ChoreoScripts.Catalog, _ => null, ChoreoGraphDriver.StepName).TitleOf(step)}" : "from a Step";
                using (Gui.Disabled(true))
                    Gui.PropertyLabel(slot.Name, from);
                return false;
            }
            List<ulong> actors = ActorsOf(slots, slot.Id, owner);
            bool changed = false;
            int rows = slot.Many ? actors.Count + 1 : 1;
            for (int i = 0; i < rows; i++)
            {
                ActorID current = i < actors.Count ? new ActorID(actors[i]) : ActorID.InvalidID;
                string name = current.Value != 0 ? ActorTree.GetName(current) : string.Empty;
                bool set = name.Length > 0;
                string text = set ? name : current.Value != 0 ? "missing" : slot.Many && i > 0 ? "Add..." : "(empty)";
                bool bad = !set && (current.Value != 0 || slot.Required && i == 0);
                using (Gui.Id($"{slot.Id}_{i}"))
                {
                    Result row = Gui.PickerField(i == 0 ? slot.Name : string.Empty, text, bad ? Icon.Warning : Icon.Actor, bad ? Style.Color(StyleColor.IconWarning) : set ? Style.Color(StyleColor.IconObject) : Style.Color(StyleColor.TextDim),
                        chip: slot.Type.Length > 0 ? ChoreoCatalog.ShortName(slot.Type) : null);
                    Rect rect = Gui.ItemRect;
                    Gui.Tooltip((slot.Description.Length > 0 ? slot.Description + "\n" : string.Empty)
                        + (bad ? "The graph doesn't start while this slot is empty" : $"Pick an actor{(slot.Type.Length > 0 ? $" with a {ChoreoCatalog.ShortName(slot.Type)}" : string.Empty)}, or drag one here from the Hierarchy"));
                    if (row.Clicked())
                    {
                        _picking = (slot.Id, i);
                        _popupAt = new Vector2(MathF.Max(rect.max.x - ActorPicker.Width, rect.min.x), rect.max.y + 2.0f);
                    }
                    if (DragPayload.Items is { } items && items.OfType<ActorID>().FirstOrDefault() is var dragged && dragged.Value != 0 && Gui.IsMouseOver(rect))
                    {
                        bool valid = ActorPicker.Qualifies(dragged, type);
                        Gui.Draw.Rect(rect, valid ? new Color32(92, 200, 120, 255) : ChoreoGraphView.IssueColor, 3.0f);
                        DragPayload.Hover(rect, valid ? $"Set {slot.Name}" : $"{ActorTree.GetName(dragged)} has no {ActorPicker.NameOf(type)}", valid);
                        if (DragPayload.IsDropping)
                        {
                            DragPayload.Take();
                            if (valid)
                            {
                                Set(slots, slot.Id, i, new ActorPick(dragged, false));
                                changed = true;
                            }
                        }
                    }
                    if (!row.Clicked())
                        continue;
                }
                _picker.Open(PopupId, type, owner);
            }
            return changed;
        }

        private ActorID CurrentOf(JsonObject slots) => slots[_picking.Slot] is JsonArray actors && _picking.Index < actors.Count && actors[_picking.Index]?[ActorRef.Key] is JsonValue id && id.TryGetValue(out ulong number)
            ? new ActorID(number) : ActorID.InvalidID;

        private static List<ulong> ActorsOf(JsonObject slots, string slot, ActorID owner)
        {
            List<ulong> actors = new();
            foreach (JsonNode? saved in slots[slot] as JsonArray ?? new JsonArray())
                actors.Add(ActorRef.IsSelfValue(saved?[ActorRef.Key]) ? (ulong)owner : saved?[ActorRef.Key] is JsonValue id && id.TryGetValue(out ulong number) ? number : 0);
            return actors;
        }

        private static void Set(JsonObject slots, string slot, int index, ActorPick picked)
        {
            if (slots[slot] is not JsonArray actors)
                slots[slot] = actors = new JsonArray();
            if (index < actors.Count)
                actors.RemoveAt(index);
            if (picked.Self || picked.Actor.Value != 0)
                actors.Insert(Math.Min(index, actors.Count), new JsonObject { [ActorRef.Key] = picked.Self ? ActorRef.SelfValue : (JsonNode)(ulong)picked.Actor });
            if (actors.Count == 0)
                slots.Remove(slot);
        }

        private bool DrawEntry(ChoreoEntry entry, JsonObject values)
        {
            if (ChoreoScripts.ValueType(entry.Type) is not { } live)
            {
                Gui.PropertyLabel(entry.Name, "type missing");
                return false;
            }
            bool own = values.ContainsKey(entry.Id), reverted = false;
            _marks.Own = own;
            _marks.Tooltip = "Differs from the graph";
            _marks.Revert = () => reverted = true;
            _marks.Menu = null;
            IPropertyRowDecorator? before = EditorGUI.RowDecorator;
            EditorGUI.RowDecorator = _marks;
            bool changed;
            JsonNode? edited;
            try
            {
                changed = ChoreoFields.Value($"bind_{entry.Id}", entry.Name, live, null, own ? values[entry.Id] : entry.Value, out edited);
            }
            finally
            {
                EditorGUI.RowDecorator = before;
            }
            if (entry.Tooltip.Length > 0)
                Gui.Tooltip(entry.Tooltip);
            if (reverted)
                values.Remove(entry.Id);
            else if (changed)
                values[entry.Id] = edited;
            return reverted || changed;
        }
    }
}
