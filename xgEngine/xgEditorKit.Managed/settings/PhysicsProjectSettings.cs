// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.editor
{
    // The project's physics settings (ProjectSettings/Physics.json): gravity, the fixed update clock, solver steps,
    // sleeping, the default physics material and which of the 32 layers collide (LayerProjectSettings names them). The editor
    // applies them while a project is open; a player build gets them as the config's "PhysicsSettings" table.
    public sealed class PhysicsProjectSettings
    {
        public const string Id = "Physics";
        public const int LayerCount = 32;
        public const string GravityKey = "gravity";
        public const string FixedUpdateHzKey = "fixedUpdateHz";
        public const string MaxFixedStepsKey = "maxFixedSteps";
        public const string VelocityStepsKey = "velocitySteps";
        public const string PositionStepsKey = "positionSteps";
        public const string AllowSleepKey = "allowSleep";
        public const string DefaultMaterialKey = "defaultMaterial";
        public const string CollisionMatrixKey = "collisionMatrix";

        public float[] Gravity = { 0.0f, -9.81f, 0.0f };
        public int FixedUpdateHz = 60;
        public int MaxFixedSteps = 4;
        public int VelocitySteps = 10;
        public int PositionSteps = 2;
        public bool AllowSleep = true;
        public string DefaultMaterial = string.Empty;
        public readonly uint[] CollisionMatrix = Enumerable.Repeat(~0u, LayerCount).ToArray();

        // The open project's settings (the editor's PhysicsRuntime keeps it current).
        public static PhysicsProjectSettings Active { get; set; } = new();

        public static string PathIn(string projectRoot) => System.IO.Path.Combine(projectRoot, "ProjectSettings", Id + ".json");

        public bool Collides(int a, int b) => (CollisionMatrix[a] & (1u << b)) != 0;

        public void SetCollides(int a, int b, bool collide)
        {
            if (collide)
            {
                CollisionMatrix[a] |= 1u << b;
                CollisionMatrix[b] |= 1u << a;
            }
            else
            {
                CollisionMatrix[a] &= ~(1u << b);
                CollisionMatrix[b] &= ~(1u << a);
            }
        }

        public static PhysicsProjectSettings FromJSON(JsonObject? root)
        {
            PhysicsProjectSettings settings = new();
            if (root is null)
                return settings;
            if (root[GravityKey] is JsonArray gravity)
                for (int i = 0; i < 3 && i < gravity.Count; i++)
                    settings.Gravity[i] = Number(gravity[i], settings.Gravity[i]);
            settings.FixedUpdateHz = Math.Clamp(Int(root[FixedUpdateHzKey], settings.FixedUpdateHz), 1, 1000);
            settings.MaxFixedSteps = Math.Clamp(Int(root[MaxFixedStepsKey], settings.MaxFixedSteps), 1, 64);
            settings.VelocitySteps = Math.Clamp(Int(root[VelocityStepsKey], settings.VelocitySteps), 1, 64);
            settings.PositionSteps = Math.Clamp(Int(root[PositionStepsKey], settings.PositionSteps), 1, 64);
            if (root[AllowSleepKey] is JsonValue sleep && sleep.TryGetValue(out bool allow))
                settings.AllowSleep = allow;
            if (root[DefaultMaterialKey] is JsonValue material && material.TryGetValue(out string? guid))
                settings.DefaultMaterial = guid ?? string.Empty;
            if (root[CollisionMatrixKey] is JsonArray matrix)
                for (int i = 0; i < LayerCount && i < matrix.Count; i++)
                    settings.CollisionMatrix[i] = TryNumber(matrix[i], out double bits) ? unchecked((uint)(long)bits) : ~0u;
            for (int a = 0; a < LayerCount; a++)
                for (int b = 0; b < LayerCount; b++)
                    if (!settings.Collides(a, b))
                        settings.SetCollides(a, b, false);
            return settings;
        }

        // Writes every key into root (keys it doesn't own stay); defaults are written too, so the file says what runs.
        public void WriteTo(JsonObject root)
        {
            root[GravityKey] = new JsonArray(Gravity.Select(g => (JsonNode?)JsonValue.Create((double)g)).ToArray());
            root[FixedUpdateHzKey] = FixedUpdateHz;
            root[MaxFixedStepsKey] = MaxFixedSteps;
            root[VelocityStepsKey] = VelocitySteps;
            root[PositionStepsKey] = PositionSteps;
            root[AllowSleepKey] = AllowSleep;
            if (DefaultMaterial.Length > 0)
                root[DefaultMaterialKey] = DefaultMaterial;
            else
                root.Remove(DefaultMaterialKey);
            root[CollisionMatrixKey] = new JsonArray(CollisionMatrix.Select(mask => (JsonNode?)JsonValue.Create((long)mask)).ToArray());
        }

        // The "PhysicsSettings" table of a player config.
        public JsonObject ToConfigTable()
        {
            JsonObject table = new();
            WriteTo(table);
            return table;
        }

        private static bool TryNumber(JsonNode? node, out double number)
        {
            number = 0.0;
            if (node is not JsonValue value)
                return false;
            if (value.TryGetValue(out double d))
                number = d;
            else if (value.TryGetValue(out long l))
                number = l;
            else if (value.TryGetValue(out int i))
                number = i;
            else if (value.TryGetValue(out uint u))
                number = u;
            else if (value.TryGetValue(out float f))
                number = f;
            else
                return false;
            return double.IsFinite(number);
        }

        private static float Number(JsonNode? node, float fallback) => TryNumber(node, out double number) ? (float)number : fallback;

        private static int Int(JsonNode? node, int fallback) => TryNumber(node, out double number) ? (int)Math.Clamp(Math.Round(number), int.MinValue, int.MaxValue) : fallback;
    }
}
