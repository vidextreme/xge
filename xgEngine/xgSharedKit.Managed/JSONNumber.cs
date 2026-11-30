// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg
{
    // Floating-point values in JSON. JSON has no NaN or infinity, and writing one throws, so those three are saved as the
    // strings "NaN", "Infinity" and "-Infinity".
    public static class JSONNumber
    {
        public static JsonNode Write(float value) => float.IsFinite(value) ? JsonValue.Create(value) : JsonValue.Create(Name(value));

        public static JsonNode Write(double value) => double.IsFinite(value) ? JsonValue.Create(value) : JsonValue.Create(Name(value));

        public static float ReadSingle(JsonNode node) => Special(node) is double special ? (float)special : node.GetValue<float>();

        public static double ReadDouble(JsonNode node) => Special(node) ?? node.GetValue<double>();

        private static string Name(double value) => double.IsNaN(value) ? "NaN" : value > 0.0 ? "Infinity" : "-Infinity";

        private static double? Special(JsonNode node) => node.GetValueKind() != JsonValueKind.String ? null : node.GetValue<string>() switch
        {
            "NaN" => double.NaN,
            "Infinity" => double.PositiveInfinity,
            "-Infinity" => double.NegativeInfinity,
            _ => null,
        };
    }
}
