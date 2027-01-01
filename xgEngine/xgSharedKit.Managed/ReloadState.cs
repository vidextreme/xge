// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg
{
    // Keeps a script module's actors and component values across a hot reload. Capture runs in the old scripts' copy of
    // this kit before they unload; Restore runs in the new copy after its Init. Values are the fields the Inspector
    // shows (public or [SerializeField], not [HideInInspector], not static or const): primitives, enums, strings and
    // structs of those (Vector2/3 included), and classes that implement ISerializedValue (FloatCurve). Components whose type is gone, and fields that were renamed or removed or
    // changed type, are skipped and reported.
    public static class ReloadState
    {
        // JSON: { "actors": [ { "id": 12, "adopted": false, "components": [ { "type": "Full.Name, Assembly", "fields": {...} } ] } ] }
        public static string Capture()
        {
            JsonArray actors = new();
            foreach (Actor actor in ActorRegistry.Actors.ToArray())
            {
                JsonArray components = new();
                foreach (object component in actor.Components)
                {
                    Type type = component.GetType();
                    components.Add(new JsonObject
                    {
                        ["type"] = $"{type.FullName}, {type.Assembly.GetName().Name}",
                        ["fields"] = WriteFields(component, type),
                    });
                }
                JsonObject saved = new()
                {
                    ["id"] = (ulong)actor.ID,
                    ["adopted"] = actor.IsAdopted,
                    ["components"] = components,
                };
                if (!actor.IsAdopted)
                {
                    if (!ActorTree.IsActiveSelf(actor.ID))
                        saved["active"] = false;
                    ActorTree.WriteTraits(saved, ActorTree.GetTraits(actor.ID), ActorTree.GetLayer(actor.ID));
                }
                actors.Add(saved);
            }
            JsonArray data = new();
            foreach (Actor actor in ActorRegistry.Actors.ToArray())
                foreach (object component in actor.Components)
                    if (component is ComponentDataSet set)
                        foreach ((uint _, string key) in set.DataTypes)
                            data.Add(new JsonObject { ["type"] = key, ["actor"] = (ulong)actor.ID });
            return new JsonObject { ["actors"] = actors, ["data"] = data }.ToJsonString();
        }

        // Re-creates the captured actors' components in this module and sets their values. Returns a summary.
        public static string Restore(string json)
        {
            JsonNode? root = JsonNode.Parse(json);
            int actorCount = 0;
            int componentCount = 0;
            List<string> skipped = new();
            foreach (JsonNode? node in root?["actors"]?.AsArray() ?? new JsonArray())
            {
                if (node is null)
                    continue;
                ActorID id = new(node["id"]!.GetValue<ulong>());
                if (ActorTree.GetName(id).Length == 0)
                    continue;
                Actor actor = ActorRegistry.TryGet(id, out Actor? existing) ? existing : Actor.Reattach(id, node["adopted"]?.GetValue<bool>() ?? false);
                actorCount++;
                foreach (JsonNode? entry in node["components"]?.AsArray() ?? new JsonArray())
                {
                    string key = entry?["type"]?.GetValue<string>() ?? string.Empty;
                    Type? type = ActorRegistry.FindOwnType(key, false);
                    if (type is null)
                    {
                        skipped.Add($"{key} (type not found)");
                        continue;
                    }
                    try
                    {
                        object component = actor.AddComponent(type);
                        ReadFields(component, type, entry?["fields"] as JsonObject, skipped);
                        ActorRef.BindSelf(component, actor.ID);
                        componentCount++;
                    }
                    catch (Exception e)
                    {
                        skipped.Add($"{key} ({(e as TargetInvocationException)?.InnerException?.Message ?? e.Message})");
                    }
                }
            }
            foreach (string item in skipped)
                Debug.LogWarning($"[Scripts] Not restored: {item}");
            ReleaseHeldData(root);
            return $"{actorCount} actor(s), {componentCount} component(s)";
        }

        // The old scripts kept their data elements through the unload (one reference per component); the restored
        // components added their own, so the old ones are dropped here.
        private static void ReleaseHeldData(JsonNode? root)
        {
            nint engine = ScriptRuntime.EnginePtr;
            if (engine == 0)
                return;
            foreach (JsonNode? entry in root?["data"]?.AsArray() ?? new JsonArray())
            {
                string key = entry?["type"]?.GetValue<string>() ?? string.Empty;
                uint type = key.Length == 0 ? 0 : ComponentData.Native.FindType(engine, ScriptRuntime.ModuleID, key);
                if (type != 0 && entry?["actor"] is JsonNode actor)
                    ComponentData.Native.Release(engine, ScriptRuntime.ModuleID, type, actor.GetValue<ulong>());
            }
        }

        // Puts this module's live actors back to a capture taken earlier in the same load context (play mode in the
        // editor): matches each actor's components by type and order, writes the saved values, adds missing components
        // and removes the ones added since. Actors that no longer exist are skipped. Returns a summary.
        public static string Apply(string json)
        {
            int actorCount = 0;
            int componentCount = 0;
            int removed = 0;
            List<string> skipped = new();
            foreach (JsonNode? node in JsonNode.Parse(json)?["actors"]?.AsArray() ?? new JsonArray())
            {
                if (node?["id"] is not JsonNode idNode || !ActorRegistry.TryGet(new ActorID(idNode.GetValue<ulong>()), out Actor? actor))
                    continue;
                actorCount++;
                if (!actor.IsAdopted)
                {
                    bool active = node["active"]?.GetValue<bool>() ?? true;
                    if (ActorTree.IsActiveSelf(actor.ID) != active)
                        ActorTree.SetActive(actor.ID, active);
                    (NodeTraits traits, uint layer) = ActorTree.ReadTraits(node.AsObject());
                    ActorTree.RestoreTraits(actor.ID, traits, layer);
                }
                List<object> live = actor.Components.ToList();
                HashSet<object> matched = new(ReferenceEqualityComparer.Instance);
                foreach (JsonNode? entry in node["components"]?.AsArray() ?? new JsonArray())
                {
                    string key = entry?["type"]?.GetValue<string>() ?? string.Empty;
                    Type? type = ActorRegistry.FindOwnType(key, false);
                    if (type is null)
                    {
                        skipped.Add($"{key} (type not found)");
                        continue;
                    }
                    object? component = live.FirstOrDefault(c => !matched.Contains(c) && c.GetType() == type);
                    try
                    {
                        component ??= actor.AddComponent(type);
                        matched.Add(component);
                        ReadFields(component, type, entry?["fields"] as JsonObject, skipped);
                        ActorRef.BindSelf(component, actor.ID);
                        componentCount++;
                    }
                    catch (Exception e)
                    {
                        skipped.Add($"{key} ({(e as TargetInvocationException)?.InnerException?.Message ?? e.Message})");
                    }
                }
                foreach (object component in live)
                    if (!matched.Contains(component) && actor.RemoveComponent(component))
                        removed++;
            }
            foreach (string item in skipped)
                Debug.LogWarning($"[Scripts] Not restored: {item}");
            return $"{actorCount} actor(s), {componentCount} component(s), {removed} removed";
        }

        // Destroys this module's own actors that a capture doesn't list (spawned after it was taken). Returns how many.
        public static int DestroyActorsExcept(string json)
        {
            HashSet<ulong> kept = new();
            foreach (JsonNode? node in JsonNode.Parse(json)?["actors"]?.AsArray() ?? new JsonArray())
                if (node?["id"] is JsonNode id)
                    kept.Add(id.GetValue<ulong>());
            int destroyed = 0;
            foreach (Actor actor in ActorRegistry.Actors.ToArray())
            {
                if (actor.IsAdopted || kept.Contains((ulong)actor.ID))
                    continue;
                actor.Destroy();
                destroyed++;
            }
            return destroyed;
        }

        // The Inspector-visible field values of a component, in the capture form ({ name: { type, value } }).
        public static JsonObject CaptureFields(object component) => WriteFields(component, component.GetType());

        // Writes captured field values into a component; returns what couldn't be applied.
        public static List<string> ApplyFields(object component, JsonObject? fields)
        {
            List<string> skipped = new();
            ReadFields(component, component.GetType(), fields, skipped);
            ActorRef.BindSelfAnyContext(component);
            return skipped;
        }

        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly ConditionalWeakTable<Type, FieldInfo[]> _visible = new();
        private static readonly ConditionalWeakTable<Type, FieldInfo[]> _all = new();
        private static readonly ConditionalWeakTable<Type, Dictionary<string, FieldInfo>> _byName = new();

        public static IEnumerable<FieldInfo> VisibleFields(Type type) => Visible(type);

        // Cached per type (weakly, so script types can still unload).
        internal static FieldInfo[] Visible(Type type) => _visible.GetValue(type, static t =>
            t.GetFields(InstanceFields).Where(field => !field.IsLiteral && !HasAttribute(field, typeof(HideInInspectorAttribute))
                && (field.IsPublic || HasAttribute(field, typeof(SerializeFieldAttribute)))).ToArray());

        private static FieldInfo[] AllFields(Type type) => _all.GetValue(type, static t => t.GetFields(InstanceFields));

        private static Dictionary<string, FieldInfo> FieldsByName(Type type) => _byName.GetValue(type, static t =>
        {
            Dictionary<string, FieldInfo> fields = Visible(t).ToDictionary(f => f.Name);
            foreach (FieldInfo renamed in fields.Values.ToList())
                foreach (FormerlyNamedAttribute former in renamed.GetCustomAttributes<FormerlyNamedAttribute>(false))
                    fields.TryAdd(former.FullName, renamed);
            return fields;
        });

        // Matched by full name: a type from another load context carries that context's copy of the attribute.
        private static bool HasAttribute(MemberInfo member, Type attribute) =>
            member.CustomAttributes.Any(a => a.AttributeType.FullName == attribute.FullName);

        private static bool IsHiddenField(Type type, string name) =>
            type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is FieldInfo field
            && !field.IsLiteral && Array.IndexOf(Visible(type), field) < 0;

        private static JsonObject WriteFields(object target, Type type)
        {
            JsonObject fields = new();
            ISerializedFieldFilter? filter = target as ISerializedFieldFilter;
            foreach (FieldInfo field in Visible(type))
            {
                if (filter is not null && !filter.WritesField(field.Name))
                    continue;
                JsonNode? value = WriteValue(field.GetValue(target), field.FieldType, 0);
                if (value is not null)
                    fields[field.Name] = new JsonObject { ["type"] = field.FieldType.FullName, ["value"] = value };
            }
            return fields;
        }

        internal static JsonNode? WriteValue(object? value, Type type, int depth)
        {
            if (value is null)
                return null;
            if (type.IsEnum)
                return JsonValue.Create(value.ToString());
            switch (Type.GetTypeCode(type))
            {
                case TypeCode.Boolean: return JsonValue.Create((bool)value);
                case TypeCode.String: return JsonValue.Create((string)value);
                case TypeCode.Char: return JsonValue.Create(value.ToString());
                case TypeCode.SByte: case TypeCode.Int16: case TypeCode.Int32: case TypeCode.Int64:
                    return JsonValue.Create(Convert.ToInt64(value));
                case TypeCode.Byte: case TypeCode.UInt16: case TypeCode.UInt32: case TypeCode.UInt64:
                    return JsonValue.Create(Convert.ToUInt64(value));
                case TypeCode.Single: return JSONNumber.Write((float)value);
                case TypeCode.Double: return JSONNumber.Write((double)value);
                case TypeCode.Decimal: return JsonValue.Create((decimal)value);
            }
            if (SerializedValues.Is(value.GetType()))
                return SerializedValues.Write(value);
            if (type.IsValueType && !type.IsPrimitive && depth < 8)
            {
                JsonObject fields = new();
                foreach (FieldInfo field in AllFields(type))
                {
                    JsonNode? inner = WriteValue(field.GetValue(value), field.FieldType, depth + 1);
                    if (inner is not null)
                        fields[field.Name] = inner;
                }
                return fields;
            }
            return null;
        }

        private static void ReadFields(object target, Type type, JsonObject? saved, List<string> skipped)
        {
            if (saved is null)
                return;
            Dictionary<string, FieldInfo> fields = FieldsByName(type);
            foreach ((string name, JsonNode? entry) in saved)
            {
                if (!fields.TryGetValue(name, out FieldInfo? field))
                {
                    if (!IsHiddenField(type, name))
                        skipped.Add($"{type.Name}.{name} (field removed or renamed)");
                    continue;
                }
                string? savedType = null;
                if (entry is not JsonObject saving || saving["type"] is not JsonValue typeValue || !typeValue.TryGetValue(out savedType))
                {
                    skipped.Add($"{type.Name}.{name} (malformed: expected an object with a type and a value)");
                    continue;
                }
                if (savedType != field.FieldType.FullName && !field.FieldType.GetCustomAttributes<FormerlyNamedAttribute>(false).Any(a => a.FullName == savedType))
                {
                    skipped.Add($"{type.Name}.{name} (type changed)");
                    continue;
                }
                try
                {
                    field.SetValue(target, ReadValue(saving["value"], field.FieldType, field.GetValue(target), 0));
                }
                catch (Exception e)
                {
                    skipped.Add($"{type.Name}.{name} ({e.Message})");
                }
            }
            if (type.IsValueType)
                ZeroAddedFields(target, fields, saved);
        }

        private static void ZeroAddedFields(object target, Dictionary<string, FieldInfo> fields, JsonObject saved)
        {
            List<FieldInfo> added = fields.Values.Where(f => HasAttribute(f, typeof(AddedLaterAttribute))).Distinct().ToList();
            if (added.Count == 0 || fields.Values.Distinct().Any(f => !added.Contains(f) && !saved.ContainsKey(f.Name)))
                return;
            foreach (FieldInfo field in added)
                if (!saved.ContainsKey(field.Name) && !field.GetCustomAttribute<AddedLaterAttribute>()!.KeepsDefault)
                    field.SetValue(target, Activator.CreateInstance(field.FieldType));
        }

        internal static object? ReadValue(JsonNode? node, Type type, object? current, int depth)
        {
            if (node is null)
                return current;
            if (type.IsEnum)
                return Enum.TryParse(type, node.GetValue<string>(), out object? parsed) ? parsed : current;
            switch (Type.GetTypeCode(type))
            {
                case TypeCode.Boolean: return node.GetValue<bool>();
                case TypeCode.String: return node.GetValue<string>();
                case TypeCode.Char: string text = node.GetValue<string>(); return text.Length > 0 ? text[0] : current;
                case TypeCode.SByte: case TypeCode.Int16: case TypeCode.Int32: case TypeCode.Int64:
                    return Convert.ChangeType(node.GetValue<long>(), type);
                case TypeCode.Byte: case TypeCode.UInt16: case TypeCode.UInt32: case TypeCode.UInt64:
                    return Convert.ChangeType(node.GetValue<ulong>(), type);
                case TypeCode.Single: return JSONNumber.ReadSingle(node);
                case TypeCode.Double: return JSONNumber.ReadDouble(node);
                case TypeCode.Decimal: return node.GetValue<decimal>();
            }
            if (SerializedValues.Is(type))
                return SerializedValues.Read(type, node);
            if (type.IsValueType && node is JsonObject saved && depth < 8)
            {
                object boxed = current is null ? Activator.CreateInstance(type)! : RuntimeHelpers.GetObjectValue(current)!;
                foreach (FieldInfo field in AllFields(type))
                    if (saved.TryGetPropertyValue(field.Name, out JsonNode? inner))
                        field.SetValue(boxed, ReadValue(inner, field.FieldType, field.GetValue(boxed), depth + 1));
                return boxed;
            }
            if (type.IsValueType && depth == 0)
                throw new FormatException($"malformed: expected an object for {type.Name}");
            return current;
        }
    }
}
