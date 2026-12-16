// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg.imui;
using xg.math;

namespace xg.editor
{
    // Items being dragged between panels (Hierarchy rows onto Inspector fields). The source sets them when a drag
    // starts and releases them when the mouse button comes up over nothing of its own; a target that sees a released
    // payload under the mouse takes it. A released payload no one takes is dropped two frames later.
    public static class DragPayload
    {
        private static int _frame;
        private static int _releasedAt = -1;

        public static object[]? Items { get; private set; }
        public static string Source { get; private set; } = string.Empty;
        public static bool IsDragging => Items is not null && _releasedAt < 0;
        public static bool IsDropping => Items is not null && _releasedAt >= 0;

        public static void Begin(string source, object[] items)
        {
            Source = source;
            Items = items;
            _releasedAt = -1;
        }

        public static void Release()
        {
            if (Items is not null)
                _releasedAt = _frame;
        }

        public static void Cancel()
        {
            Items = null;
            _releasedAt = -1;
        }

        public static object[]? Take()
        {
            object[]? items = Items;
            Cancel();
            return items;
        }

        // Once a frame (from the source panel).
        public static void Tick()
        {
            _frame++;
            if (_releasedAt >= 0 && _frame - _releasedAt > 2)
                Cancel();
        }
    }

    // ActorRef and ComponentRef<T> fields: the target's icon and name, the component type as a chip and a drop-down
    // arrow. The arrow opens the actor picker (ActorPicker); a click anywhere else blinks the target in the Hierarchy and
    // the Scene view, and a double-click also moves the Scene view to it. Dragging a Hierarchy actor over the field
    // outlines it green when it qualifies (red when it lacks the component); releasing sets it on every edited object.
    [CustomPropertyDrawer(typeof(ActorRef), true)]
    public sealed class ReferenceDrawer : PropertyDrawer
    {
        private const string PopupId = "actor_picker";
        private static readonly Color32 _valid = new(92, 200, 120, 255);
        private static readonly Color32 _refused = new(232, 92, 92, 255);
        private readonly ActorPicker _picker = new();
        private Vector2 _popupPosition;

        // Hooks: XG_UI_TEST_REFERENCE_DROP=<actor name> drops that actor on the first reference field drawn, once.
        // XG_UI_TEST_REFERENCE_FIELD=open[:<picker options>]|ping|focus acts on the first reference field drawn, once.
        private static string? _hookDrop = Environment.GetEnvironmentVariable("XG_UI_TEST_REFERENCE_DROP");
        private static string? _hookField = Environment.GetEnvironmentVariable("XG_UI_TEST_REFERENCE_FIELD");
        private static int _hookFrames;

        public override void OnGUI(SerializedProperty property, string label)
        {
            Type? component = ComponentTypeOf(property.FieldType);
            ActorID owner = OwnerOf(property.Target);
            bool self = IsSelf(property.Value);
            ActorID current = self ? owner : IdOf(property.Value);
            bool mixed = property.HasMultipleTargets && property.HasMixedValue;
            bool set = !mixed && current.Value != 0 && ActorTree.GetName(current).Length > 0;
            bool missing = !mixed && !self && current.Value != 0 && !set;
            string text = mixed ? "\u2014" : self ? (set && !property.HasMultipleTargets ? $"Self ({ActorTree.GetName(current)})" : "Self")
                : set ? ActorTree.GetName(current) : missing ? "Missing" : "None";
            ComponentIcon icon = set ? ActorBrowser.Active.IconOf(current) : new ComponentIcon(Icon.Actor, null, Style.Color(StyleColor.TextDim));
            using (Gui.Id(property.PropertyPath))
            {
                Result row = Gui.PickerField(label, text, icon.Icon, icon.Color, icon.Texture, ActorPicker.NameOf(component), _picker.IsOpen);
                Rect rect = Gui.ItemRect;
                float arrow = rect.max.x - (rect.max.y - rect.min.y);
                bool overArrow = Gui.MousePosition.x >= arrow;
                if ((row & Result.Hovered) != 0)
                    Gui.Tooltip(overArrow ? $"Pick {Article(component)}" : self && property.HasMultipleTargets
                        ? "Each actor points at itself"
                        : set
                        ? $"{ActorTree.GetName(current)}: click to show it in the Hierarchy and the Scene view, double-click to go to it"
                        : $"Takes {Article(component)}: drag one here from the Hierarchy or pick one with the arrow");
                if (missing)
                    Gui.Draw.Rect(rect, _refused, 2.0f, 1.0f);
                if ((row & Result.Clicked) != 0)
                {
                    if (overArrow)
                        Open(rect, component, property.HasMultipleTargets ? ActorID.InvalidID : owner);
                    else if (set)
                        ActorBrowser.Active.Ping(current);
                }
                if ((row & Result.DoubleClicked) != 0 && !overArrow && set)
                    ActorBrowser.Active.Focus(current);
                DragTarget(property, component, rect, owner);
                Hooks(property, component, rect, current, owner);
                if (_picker.Draw(PopupId, _popupPosition, current, self) is { } picked && (picked.Self != self || picked.Actor.Value != current.Value))
                {
                    bool toSelf = picked.Self || (picked.Actor.Value != 0 && picked.Actor.Value == owner.Value && !property.HasMultipleTargets);
                    Set(property, picked.Actor, toSelf);
                    Debug.Log($"[Debug] Reference {property.PropertyPath} picked {(toSelf ? "Self" : picked.Actor.Value == 0 ? "None" : ActorTree.GetName(picked.Actor))}");
                }
            }
        }

        private void Open(Rect rect, Type? component, ActorID owner)
        {
            _popupPosition = new Vector2(MathF.Max(rect.max.x - ActorPicker.Width, rect.min.x), rect.max.y + 2.0f);
            _picker.Open(PopupId, component, owner);
        }

        private static string Article(Type? component) => component is null ? "an actor" : $"an actor with a {component.Name}";

        private static void DragTarget(SerializedProperty property, Type? component, Rect rect, ActorID owner)
        {
            if (DragPayload.Items is not { } items || !Contains(rect, Gui.MousePosition))
                return;
            ActorID? dragged = items.OfType<ActorID>().FirstOrDefault() is { } first && first.Value != 0 ? first : null;
            bool valid = dragged is { } actor && ActorPicker.Qualifies(actor, component);
            Gui.Draw.Rect(rect, valid ? _valid : _refused, 3.0f);
            if (!valid)
                Gui.Tooltip(dragged is { } d ? $"{ActorTree.GetName(d)} has no {ActorPicker.NameOf(component)}" : "Only actors can go here");
            if (!DragPayload.IsDropping)
                return;
            DragPayload.Take();
            bool toSelf = valid && dragged!.Value.Value == owner.Value && !property.HasMultipleTargets;
            if (valid)
                Set(property, dragged!.Value, toSelf);
            Debug.Log($"[Debug] Reference {property.PropertyPath} drop {(dragged is { } n ? ActorTree.GetName(n) : "nothing")}: {(valid ? toSelf ? "set to Self" : "set" : "refused")}");
        }

        private static bool Contains(Rect rect, Vector2 point) => point.x >= rect.min.x && point.x <= rect.max.x && point.y >= rect.min.y && point.y <= rect.max.y;

        private void Hooks(SerializedProperty property, Type? component, Rect rect, ActorID current, ActorID owner)
        {
            if ((_hookDrop is null && _hookField is null) || ++_hookFrames < 30)
                return;
            if (_hookDrop is { } name)
            {
                _hookDrop = null;
                ActorID? found = ActorBrowser.Active.List().Select(c => c.Actor).FirstOrDefault(a => ActorTree.GetName(a) == name);
                bool valid = found is { } actor && ActorPicker.Qualifies(actor, component);
                bool toSelf = valid && found!.Value.Value == owner.Value && !property.HasMultipleTargets;
                if (valid)
                    Set(property, found!.Value, toSelf);
                Debug.Log($"[Debug] Reference {property.PropertyPath} drop {name}: {(valid ? toSelf ? "set to Self" : "set" : "refused")}");
                return;
            }
            string[] parts = _hookField!.Split(':');
            _hookField = null;
            switch (parts[0])
            {
                case "open":
                    Open(rect, component, property.HasMultipleTargets ? ActorID.InvalidID : owner);
                    _picker.ApplyTest(ItemPicker.HookOptions(parts.Skip(1)));
                    break;
                case "ping":
                    ActorBrowser.Active.Ping(current);
                    break;
                case "focus":
                    ActorBrowser.Active.Focus(current);
                    break;
            }
            Debug.Log($"[Debug] Reference {property.PropertyPath} hook {parts[0]} on {ActorTree.GetName(current)}");
        }

        // The T of a ComponentRef<T> (null for a plain ActorRef).
        public static Type? ComponentTypeOf(Type fieldType)
        {
            for (Type? t = fieldType; t is not null; t = t.BaseType)
                if (t.IsGenericType && t.GetGenericTypeDefinition().FullName == "xg.ComponentRef`1")
                    return t.GetGenericArguments()[0];
            return null;
        }

        private static ActorID IdOf(object? value) =>
            value is not null && SerializedValues.Write(value) is JsonObject json && json[ActorRef.Key] is JsonValue id && id.TryGetValue(out ulong number)
                ? new ActorID(number) : ActorID.InvalidID;

        private static bool IsSelf(object? value) =>
            value is not null && SerializedValues.Write(value) is JsonObject json && ActorRef.IsSelfValue(json[ActorRef.Key]);

        // The actor that holds the edited object (InvalidID when unknown).
        private static ActorID OwnerOf(object target) => new(ActorRef.OwnerIdAnyContext(target));

        private static void Set(SerializedProperty property, ActorID actor, bool self = false)
        {
            JsonObject json = self ? new JsonObject { [ActorRef.Key] = ActorRef.SelfValue } : new JsonObject { [ActorRef.Key] = (ulong)actor };
            if (SerializedValues.Read(property.LiveFieldType, json) is not { } value)
                return;
            property.Value = value;
            if (self)
                foreach (object target in property.Targets)
                    ActorRef.BindSelfAnyContext(target);
        }
    }
}
