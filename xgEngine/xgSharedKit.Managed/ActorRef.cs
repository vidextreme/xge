// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;

namespace xg
{
    // A field that points at another actor. It holds the actor's ID; saved as {"$actorRef": id}. Scenes save the
    // target's scene-local id instead and map it back when they load (MapIds), so a reference survives saves, play
    // mode and hot reload. Archetypes don't keep references to other actors.
    // Self mode points at the actor that holds the component, whichever it is: saved as {"$actorRef": "self"}, so it
    // follows copies and archetype spawns. Its ID is filled in when the component is attached or its fields are applied
    // (BindSelf); until then it is unset.
    public class ActorRef : ISerializedValue
    {
        public const string Key = "$actorRef";
        public const string SelfValue = "self";
        private ActorID _id;

        public ActorRef()
        {
        }

        public ActorRef(ActorID id) => _id = id;

        // Setting an ID leaves self mode.
        public ActorID ID
        {
            get => _id;
            set
            {
                _id = value;
                IsSelf = false;
            }
        }

        public bool IsSelf { get; private set; }

        public void SetSelf()
        {
            IsSelf = true;
            _id = ActorID.InvalidID;
        }

        public bool IsSet => ID.Value != 0 && ActorTree.GetName(ID).Length > 0;

        public string Name => IsSet ? ActorTree.GetName(ID) : string.Empty;

        // The actor when this module knows it (it was created here or has a component of this module).
        public Actor? Actor => IsSet && ActorRegistry.TryGet(ID, out Actor? actor) ? actor : null;

        public JsonNode WriteJSON() => IsSelf ? new JsonObject { [Key] = SelfValue } : new JsonObject { [Key] = (ulong)ID };

        public void ReadJSON(JsonNode node)
        {
            JsonValue? value = node is JsonObject json ? json[Key] as JsonValue : null;
            if (IsSelfValue(value))
                SetSelf();
            else
                ID = value is not null && value.TryGetValue(out ulong id) ? new ActorID(id) : ActorID.InvalidID;
        }

        public static bool IsSelfValue(JsonNode? value) => value is JsonValue json && json.TryGetValue(out string? text) && text == SelfValue;

        // Points every self-mode reference in the holder's visible fields (and in arrays and lists of them) at owner.
        public static void BindSelf(object holder, ActorID owner)
        {
            foreach (FieldInfo field in RefFields(holder.GetType()))
            {
                switch (field.GetValue(holder))
                {
                    case ActorRef reference when reference.IsSelf:
                        reference._id = owner;
                        break;
                    case System.Collections.IEnumerable list when field.FieldType != typeof(string):
                        foreach (object? item in list)
                            if (item is ActorRef element && element.IsSelf)
                                element._id = owner;
                        break;
                }
            }
        }

        // The same, with the owner the holder's module knows (none: left unbound).
        public static void BindSelf(object holder)
        {
            if (ActorRegistry.GetOwner(holder) is { } owner)
                BindSelf(holder, owner.ID);
        }

        // The holder's actor as its module knows it (0 when it has none).
        public static ulong OwnerIdOf(object holder) => ActorRegistry.GetOwner(holder) is { } owner ? (ulong)owner.ID : 0;

        // Binds a holder of any load context: runs BindSelf in the copy of this class that the holder's reference fields use.
        public static void BindSelfAnyContext(object holder) => CallInHolderContext(holder, nameof(BindSelf));

        // OwnerIdOf for a holder of any load context (0 when it has no reference fields or no owner).
        public static ulong OwnerIdAnyContext(object holder) => CallInHolderContext(holder, nameof(OwnerIdOf)) is ulong id ? id : 0;

        private sealed class HolderMethods
        {
            public MethodInfo? BindSelf;
            public MethodInfo? OwnerIdOf;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, HolderMethods> _holderMethods = new();

        private static object? CallInHolderContext(object holder, string method)
        {
            HolderMethods methods = _holderMethods.GetValue(holder.GetType(), static type =>
            {
                foreach (FieldInfo field in ReloadState.Visible(type))
                {
                    if (RefBaseOf(ElementOf(field.FieldType)) is not { } refType)
                        continue;
                    return new HolderMethods
                    {
                        BindSelf = refType.GetMethod(nameof(BindSelf), BindingFlags.Public | BindingFlags.Static, new[] { typeof(object) }),
                        OwnerIdOf = refType.GetMethod(nameof(OwnerIdOf), BindingFlags.Public | BindingFlags.Static, new[] { typeof(object) }),
                    };
                }
                return new HolderMethods();
            });
            MethodInfo? call = method == nameof(BindSelf) ? methods.BindSelf : methods.OwnerIdOf;
            return call?.Invoke(null, new[] { holder });
        }

        private static readonly Dictionary<Type, FieldInfo[]> _refFields = new();

        private static FieldInfo[] RefFields(Type type)
        {
            lock (_refFields)
            {
                if (!_refFields.TryGetValue(type, out FieldInfo[]? fields))
                    _refFields[type] = fields = ReloadState.VisibleFields(type).Where(f => RefBaseOf(ElementOf(f.FieldType)) is not null).ToArray();
                return fields;
            }
        }

        private static Type ElementOf(Type type) =>
            type.IsArray ? type.GetElementType()! : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : type;

        private static Type? RefBaseOf(Type type)
        {
            for (Type? t = type; t is not null; t = t.BaseType)
                if (t.FullName == "xg.ActorRef")
                    return t;
            return null;
        }

        // Rewrites every reference in a saved JSON tree: map gets the stored value (an id number or a saved string) and
        // returns the replacement (null = unset).
        public static void MapIds(JsonNode? node, Func<JsonValue, JsonNode?> map)
        {
            switch (node)
            {
                case JsonObject json when json.Count == 1 && json[Key] is JsonValue value:
                    if (!IsSelfValue(value))
                        json[Key] = map(value) ?? JsonValue.Create(0UL);
                    break;
                case JsonObject json:
                    foreach ((string _, JsonNode? child) in json.ToArray())
                        MapIds(child, map);
                    break;
                case JsonArray array:
                    foreach (JsonNode? child in array)
                        MapIds(child, map);
                    break;
            }
        }

        public override string ToString() => IsSelf ? $"Self ({(IsSet ? Name : "unbound")})" : IsSet ? Name : "None";
    }

    // A field that points at a component of another actor: the actor, resolved to its first component of type T on use.
    public class ComponentRef<T> : ActorRef where T : class
    {
        private T? _cached;
        private ulong _cachedFor;

        public ComponentRef()
        {
        }

        public ComponentRef(ActorID id) : base(id)
        {
        }

        public T? Value
        {
            get
            {
                if (_cached is not null && _cachedFor == (ulong)ID && Has(_cached))
                    return _cached;
                _cached = Resolve(ID);
                _cachedFor = ID;
                return _cached;
            }
        }

        private bool Has(T component) => component is not Transform transform || transform.IsValid;

        public static T? Resolve(ActorID id)
        {
            if (id.Value == 0)
                return null;
            if (typeof(T) == typeof(Transform))
                return Transform.Exists(id) ? Transform.Of(id) as T : null;
            if (ActorRegistry.TryGet(id, out Actor? actor) && actor.GetComponent<T>() is T own)
                return own;
            List<object> components = new();
            ActorTree.GetComponents(id, components);
            return components.OfType<T>().FirstOrDefault();
        }

        public override string ToString() => IsSelf ? $"Self ({(IsSet ? Name : "unbound")}, {typeof(T).Name})" : IsSet ? $"{Name} ({typeof(T).Name})" : "None";
    }
}
