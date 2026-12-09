// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Applies the open project's ProjectSettings/Physics.json to the engine: re-read at most once a second, only when the
    // file's write time changed (or after the Physics settings page applies).
    internal static class PhysicsRuntime
    {
        private static string _path = string.Empty;
        private static DateTime _stamp;
        private static long _lastCheck;

        public static PhysicsProjectSettings Current
        {
            get => PhysicsProjectSettings.Active;
            private set => PhysicsProjectSettings.Active = value;
        }

        public static void Reload() => _stamp = default;

        public static void Update()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            string path = PhysicsProjectSettings.PathIn(assets.Index.ProjectRoot);
            long now = Environment.TickCount64;
            if (path == _path && _stamp != default && now - _lastCheck < 1000)
                return;
            _lastCheck = now;
            DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (path == _path && stamp == _stamp)
                return;
            _path = path;
            _stamp = stamp == default ? DateTime.MinValue : stamp;
            Current = PhysicsProjectSettings.FromJSON(Read(path));
            Apply(Current);
        }

        public static void Apply(PhysicsProjectSettings settings)
        {
            PhysicsSettings native = Physics.GetSettings();
            native.GravityX = settings.Gravity[0];
            native.GravityY = settings.Gravity[1];
            native.GravityZ = settings.Gravity[2];
            native.VelocitySteps = (uint)settings.VelocitySteps;
            native.PositionSteps = (uint)settings.PositionSteps;
            native.AllowSleep = settings.AllowSleep ? 1u : 0u;
            native.DefaultMaterial = AssetReference.FromText(settings.DefaultMaterial);
            for (int i = 0; i < PhysicsProjectSettings.LayerCount; i++)
                Unsafe.Add(ref native.CollisionMatrix0, i) = settings.CollisionMatrix[i];
            Physics.ApplySettings(native);
            Physics.SetFixedUpdate(settings.FixedUpdateHz, settings.MaxFixedSteps);
            Debug.Log($"[Physics] Project settings: gravity ({settings.Gravity[0]:0.##}, {settings.Gravity[1]:0.##}, {settings.Gravity[2]:0.##}), {settings.FixedUpdateHz} Hz, {settings.VelocitySteps}/{settings.PositionSteps} solver steps");
        }

        private static JsonObject? Read(string path)
        {
            try
            {
                return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Physics] Can't read {path}: {e.Message}");
                return null;
            }
        }
    }
}
