// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Hook XG_UI_TEST_ASSET_DROP=<asset path>:scene=u,v[:alt][:shift][:hold] | :hierarchy=<before|into|after>:<target>
    // | :field: at frame 200 starts a Navigator drag of the asset (posted mouse input can't drive ImGui), aims it at the
    // Scene view point (u, v in 0..1), the Hierarchy row named target, or the first asset field that takes it, logs
    // what the target says at +25 and releases at +30; with hold it keeps the drag (for a capture) and cancels at +900.
    internal static class AssetDropTest
    {
        private const int StartFrame = 200;

        private static readonly string? _spec = Environment.GetEnvironmentVariable("XG_UI_TEST_ASSET_DROP");
        private static string _asset = string.Empty;
        private static string _target = string.Empty;
        private static Vector2 _point;
        private static bool _hold;
        private static int _frame;
        private static bool _running;

        public static bool? Alt { get; private set; }
        public static bool? Shift { get; private set; }

        // The Hierarchy target: place and row name (null when the hook isn't aiming at the Hierarchy).
        public static (string Place, string Row)? HierarchyTarget { get; private set; }

        public static bool IsRunning => _running;

        // Where the ghost chip is drawn while the hook aims at the Scene view (the real mouse stays put).
        public static Vector2? GhostPoint { get; private set; }

        public static Vector2? ScenePoint(Rect view)
        {
            GhostPoint = _running && _target == "scene" ? new Vector2(view.min.x + view.Width * _point.x, view.min.y + view.Height * _point.y) : null;
            return GhostPoint;
        }

        // From ScriptEntry.Update.
        public static void Update()
        {
            if (string.IsNullOrEmpty(_spec))
                return;
            _frame++;
            if (_frame == StartFrame)
                Start();
            if (!_running)
                return;
            if (_frame == StartFrame + 25)
                Debug.Log($"[Drop] Test hover on {_target}: {DragPayload.HoverText ?? "nothing claimed"} ({(DragPayload.HoverText is null ? "none" : DragPayload.HoverValid ? "valid" : "refused")})");
            if (_frame == StartFrame + 30 && !_hold)
                DragPayload.Release();
            if (_frame == StartFrame + 40 && !_hold)
                Stop();
            if (_frame == StartFrame + 900)
            {
                DragPayload.Cancel();
                Stop();
            }
        }

        private static void Start()
        {
            string[] parts = _spec!.Split(':');
            _asset = parts[0];
            foreach (string part in parts.Skip(1))
            {
                if (part.StartsWith("scene=", StringComparison.Ordinal))
                {
                    _target = "scene";
                    string[] uv = part[6..].Split(',');
                    _point = new Vector2(float.Parse(uv[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(uv[1], System.Globalization.CultureInfo.InvariantCulture));
                }
                else if (part.StartsWith("hierarchy=", StringComparison.Ordinal))
                    _target = "hierarchy";
                else if (part == "field")
                    _target = "field";
                else if (part == "alt")
                    Alt = true;
                else if (part == "shift")
                    Shift = true;
                else if (part == "hold")
                    _hold = true;
            }
            int hierarchy = Array.FindIndex(parts, p => p.StartsWith("hierarchy=", StringComparison.Ordinal));
            if (hierarchy >= 0)
                HierarchyTarget = (parts[hierarchy][10..], hierarchy + 1 < parts.Length ? parts[hierarchy + 1] : string.Empty);
            Alt ??= false;
            Shift ??= false;
            AssetRef asset = new(_asset);
            DragPayload.Begin("navigator", new object[] { asset }, asset.DisplayName, Icon.File);
            DragPayload.TestTarget = _target;
            _running = true;
            Debug.Log($"[Drop] Test drag of {_asset} to {_target}");
        }

        private static void Stop()
        {
            _running = false;
            DragPayload.TestTarget = null;
            HierarchyTarget = null;
            Alt = Shift = null;
        }
    }
}
