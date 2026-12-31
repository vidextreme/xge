// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // The slot rows of a UI Document component, made from its document. Actors come from the picker or the Hierarchy.
    [CustomPropertyDrawer(typeof(UISlotBindings))]
    public sealed class UISlotsDrawer : PropertyDrawer
    {
        private const string PopupId = "ui_slot_actor";
        private readonly ActorPicker _picker = new();
        private Vector2 _popupAt;
        private string _picking = string.Empty;

        public override void OnGUI(SerializedProperty property, string label)
        {
            string guid = property.Target.GetType().GetField(nameof(UIDocument.Document))?.GetValue(property.Target)?.ToString() ?? string.Empty;
            if (UIAssetReader.Document(guid) is not { } document)
            {
                Gui.PropertyLabel(label, guid.Length == 0 || guid.All(c => c is '0' or '-') ? "Pick a document first" : "The document can't be read");
                return;
            }
            JsonObject json = property.Value is { } value && SerializedValues.Write(value) is JsonObject written ? written : new JsonObject();
            ActorID owner = property.Target.GetType().Assembly.GetType(typeof(ActorRef).FullName!)?.GetMethod(nameof(ActorRef.OwnerIdOf), new[] { typeof(object) })
                ?.Invoke(null, new[] { property.Target }) is ulong id ? new ActorID(id) : ActorID.InvalidID;
            bool changed = false;
            Gui.Space(3.0f);
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(label);
            foreach (UISlotData slot in document.Slots.Where(s => !s.IsItem))
                changed |= DrawSlot(slot, json, owner);
            if (_picker.Draw(PopupId, _popupAt, ActorOf(json, _picking, owner), false) is { } picked)
            {
                Set(json, _picking, picked);
                changed = true;
            }
            if (!changed)
                return;
            foreach (string gone in json.Select(s => s.Key).Where(name => document.Slot(name) is null).ToArray())
                json.Remove(gone);
            property.Value = SerializedValues.Read(property.LiveFieldType, json);
        }

        private bool DrawSlot(UISlotData slot, JsonObject json, ActorID owner)
        {
            string kind = slot.Type.Split(',')[0];
            kind = kind[(kind.LastIndexOf('.') + 1)..];
            if (slot.IsSelf)
            {
                Gui.PropertyLabel(slot.Name, owner.Value == 0 ? "this actor" : $"{ActorTree.GetName(owner)} (this actor)");
                return false;
            }
            Type? type = slot.Type.Length > 0 ? ComponentCatalog.Types.FirstOrDefault(t => t.Key == slot.Type)?.Type : null;
            ActorID current = ActorOf(json, slot.Name, owner);
            string name = current.Value != 0 ? ActorTree.GetName(current) : string.Empty;
            bool set = name.Length > 0, bad = !set && (current.Value != 0 || slot.Required), changed = false;
            using (Gui.Id(slot.Id))
            {
                Result row = Gui.PickerField(slot.Name, set ? name : current.Value != 0 ? "missing" : "(empty)", bad ? Icon.Warning : Icon.Actor,
                    Style.Color(bad ? StyleColor.IconWarning : set ? StyleColor.IconObject : StyleColor.TextDim), chip: kind.Length > 0 ? kind : null);
                Rect rect = Gui.ItemRect;
                Gui.Tooltip((slot.Description.Length > 0 ? slot.Description + "\n" : string.Empty)
                    + (bad ? "Nothing fills this slot. A script can still do it with SetSlot" : $"Pick an actor{(kind.Length > 0 ? $" with a {kind}" : string.Empty)}, or drag one here from the Hierarchy"));
                if (DragPayload.Items is { } items && items.OfType<ActorID>().FirstOrDefault() is var dragged && dragged.Value != 0 && Gui.IsMouseOver(rect))
                {
                    bool valid = ActorPicker.Qualifies(dragged, type);
                    Gui.Draw.Rect(rect, valid ? new Color32(92, 200, 120, 255) : new Color32(230, 90, 80, 255), 3.0f);
                    DragPayload.Hover(rect, valid ? $"Set {slot.Name}" : $"{ActorTree.GetName(dragged)} has no {ActorPicker.NameOf(type)}", valid);
                    if (DragPayload.IsDropping)
                    {
                        DragPayload.Take();
                        if (valid)
                        {
                            Set(json, slot.Name, new ActorPick(dragged, false));
                            changed = true;
                        }
                    }
                }
                if (!row.Clicked())
                    return changed;
                _picking = slot.Name;
                _popupAt = new Vector2(MathF.Max(rect.max.x - ActorPicker.Width, rect.min.x), rect.max.y + 2.0f);
            }
            _picker.Open(PopupId, type, owner);
            return changed;
        }

        private static ActorID ActorOf(JsonObject json, string slot, ActorID owner) =>
            json[slot]?[ActorRef.Key] is not { } saved ? ActorID.InvalidID
                : ActorRef.IsSelfValue(saved) ? owner : saved is JsonValue id && id.TryGetValue(out ulong number) ? new ActorID(number) : ActorID.InvalidID;

        private static void Set(JsonObject json, string slot, ActorPick picked)
        {
            if (picked.Self || picked.Actor.Value != 0)
                json[slot] = new JsonObject { [ActorRef.Key] = picked.Self ? ActorRef.SelfValue : (JsonNode)(ulong)picked.Actor };
            else
                json.Remove(slot);
        }
    }
}
