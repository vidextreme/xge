// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Keeps TraitProjectSettings.Active and LayerProjectSettings.Active the open project's: the files are looked at once a
    // second and read when one changed (or after their settings page applies).
    internal static class NodeLabelRuntime
    {
        private static string _root = string.Empty;
        private static (DateTime Traits, DateTime Layers, DateTime Physics) _stamps;
        private static long _lastCheck;
        private static bool _reload = true;

        public static void Reload() => _reload = true;

        public static void Update()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            string root = assets.Index.ProjectRoot;
            long now = Environment.TickCount64;
            if (root == _root && !_reload && now - _lastCheck < 1000)
                return;
            _lastCheck = now;
            var stamps = (File.GetLastWriteTimeUtc(TraitProjectSettings.PathIn(root)), File.GetLastWriteTimeUtc(LayerProjectSettings.PathIn(root)),
                File.GetLastWriteTimeUtc(PhysicsProjectSettings.PathIn(root)));
            if (root == _root && !_reload && stamps == _stamps)
                return;
            _root = root;
            _stamps = stamps;
            _reload = false;
            TraitProjectSettings.Active = TraitProjectSettings.Load(root, out string? traitError);
            LayerProjectSettings.Active = LayerProjectSettings.Load(root, out string? layerError);
            if (traitError is not null)
                Debug.LogWarning($"[Settings] {traitError}");
            if (layerError is not null)
                Debug.LogWarning($"[Settings] {layerError}");
        }
    }
}
