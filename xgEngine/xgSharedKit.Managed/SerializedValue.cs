// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;

namespace xg
{
    // A class field value the Inspector, scenes, archetypes and hot reload can save: ReloadState writes WriteJSON() and
    // reads it back into a new instance (public parameterless constructor) through ReadJSON. Matched by interface name,
    // so it works across load contexts that each have their own copy of this kit.
    [ScriptBase("A class used as a field value. Scenes, archetypes, play mode and hot reload save it through WriteJSON and restore it into a new instance through ReadJSON. Needs a public parameterless constructor.",
        Label = "Value class", Order = 30)]
    public interface ISerializedValue
    {
        JsonNode WriteJSON();
        void ReadJSON(JsonNode node);
    }

    // A struct or class whose saved form leaves out fields that carry nothing (unused slots). Fields left out keep the
    // value of the object they're read into: zero for a new data element, the constructor's value for a new component.
    public interface ISerializedFieldFilter
    {
        bool WritesField(string name);
    }

    public static class SerializedValues
    {
        private const string InterfaceName = "xg.ISerializedValue";

        public static bool Is(Type type) => !type.IsValueType && type.GetInterface(InterfaceName) is not null;

        public static JsonNode? Write(object value)
        {
            Type? contract = value.GetType().GetInterface(InterfaceName);
            return contract?.GetMethod(nameof(ISerializedValue.WriteJSON))!.Invoke(value, null) as JsonNode;
        }

        // A new instance of type filled from node
        public static object? Read(Type type, JsonNode node)
        {
            Type? contract = type.GetInterface(InterfaceName);
            if (contract is null)
                return null;
            object target = Activator.CreateInstance(type)!;
            try
            {
                contract.GetMethod(nameof(ISerializedValue.ReadJSON))!.Invoke(target, [node]);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                throw e.InnerException;
            }
            return target;
        }

        // Copies value into a new instance of target (same type from another load context, or the same type)
        public static object? Copy(object value, Type target)
            => Write(value) is JsonNode node ? Read(target, node) : null;
    }
}
