// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Tools panel: hosts a Ribbon built by the tool system from the registered tools, buttons, toggles and tool GUIs,
    // rebuilt whenever tools are registered. It also drives the tool system's per-frame upkeep. Groups can be dismounted
    // into floating palettes (ToolPalettePanel); which ones, and whether palettes are shown, is kept in the editor layout.
    public sealed class ToolsPanel : Panel, IPersistentPanel
    {
        private const float PaletteMaxHeight = 480.0f;

        private readonly struct CompactLayout
        {
            public CompactLayout(bool vertical, Vector2 normalSize, PaletteAttach? attach = null)
            {
                Vertical = vertical;
                NormalSize = normalSize;
                Attach = attach;
            }

            public bool Vertical { get; }
            public Vector2 NormalSize { get; }
            public PaletteAttach? Attach { get; }
        }

        private readonly Ribbon _ribbon = new() { AllowDetach = true };
        private readonly Dictionary<string, ToolPalettePanel> _palettes = new();
        private readonly Dictionary<string, CompactLayout> _compact = new();
        private int _builtVersion = -1;
        private bool _palettesVisible = true;
        private int _paletteCount;
        private long _frames;
        private static bool _ticked;

        public ToolsPanel()
        {
            _ribbon.DetachRequested += group => Dismount(group.Key);
            _ribbon.AttachRequested += group => Mount(group.Key);
            _ribbon.LocateRequested += group => Locate(group.Key);
        }

        public override string Title => "Tools";
        public override string? MenuPath => "General/Tools";
        public override DockSlot Slot =>
            Environment.GetEnvironmentVariable("XG_UI_TEST_RIBBON_DOCK") == "bottom" ? DockSlot.Bottom : DockSlot.Left;
        public override Icon PanelIcon => Icon.Gizmo;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public Ribbon Ribbon => _ribbon;
        public bool PalettesVisible => _palettesVisible;
        public IEnumerable<string> PaletteKeys => _palettes.Keys;

        protected override void OnGUI()
        {
            if (!EnsureRibbon(true))
            {
                Gui.Label("The tool system is not running.");
                return;
            }
            Test.Update(this, ++_frames);
            _ribbon.OnGUI();
        }

        protected override void OnDestroy()
        {
            foreach (ToolPalettePanel palette in _palettes.Values.ToArray())
                palette.Unregister();
            _palettes.Clear();
        }

        // Runs the tool system's upkeep (tick) and rebuilds the ribbon when the tools changed. Palettes call it too, ticking
        // only while the Tools panel is closed, so they stay current without it.
        internal bool EnsureRibbon(bool tick)
        {
            Tools? tools = Subsystem.Get<Tools>();
            if (tools is null)
                return false;
            if (tick)
            {
                tools.Tick();
                _ticked = true;
            }
            if (tools.Version != _builtVersion)
            {
                tools.BuildRibbon(_ribbon);
                _builtVersion = tools.Version;
                foreach (RibbonCategory category in _ribbon.Categories)
                    foreach (RibbonGroup group in category.Groups)
                    {
                        group.Key = KeyOf(category, group);
                        group.Detached = _palettes.ContainsKey(group.Key);
                    }
            }
            return true;
        }

        // Every frame in the shell: runs the tool system's upkeep while no panel does, e.g. with the Tools panel on auto hide.
        public static void KeepCurrent()
        {
            if (!_ticked)
                Subsystem.Get<Tools>()?.Tick();
            _ticked = false;
        }

        public static string KeyOf(RibbonCategory category, RibbonGroup group) => $"{category.Name}/{group.Name}";

        internal RibbonGroup? FindGroup(string key)
        {
            foreach (RibbonCategory category in _ribbon.Categories)
                foreach (RibbonGroup group in category.Groups)
                    if (group.Key == key)
                        return group;
            return null;
        }

        // Moves the group (by "<category>/<group>") into a floating palette.
        public void Dismount(string key)
        {
            if (_palettes.ContainsKey(key))
            {
                Locate(key);
                return;
            }
            RibbonGroup? group = FindGroup(key);
            if (group is not null)
                group.Detached = true;
            int index = _paletteCount++ % 8;
            Rect initial = Rect.FromXYWH(260.0f + index * 24.0f, 90.0f + index * 24.0f, 180.0f, 200.0f);
            if (group is not null && Gui.InContext)
            {
                float width = MathF.Max(Ribbon.PaletteMinWidth(group), 170.0f);
                float height = MathF.Min(_ribbon.PaletteHeight(group, width) + 10.0f, PaletteMaxHeight);
                initial = Rect.FromXYWH(initial.min.x, initial.min.y, width + 4.0f, height);
            }
            if (Test.InitialSize is Vector2 size)
                initial = Rect.FromXYWH(initial.min.x, initial.min.y, size.x, size.y);
            if (Test.InitialPosition is Vector2 at)
                initial = Rect.FromXYWH(at.x, at.y, initial.Width, initial.Height);
            if (_compact.TryGetValue(key, out CompactLayout compact) && group is not null && Gui.InContext)
            {
                Vector2 compactSize = _ribbon.PaletteCompactSize(group, compact.Vertical);
                initial = Rect.FromXYWH(initial.min.x, initial.min.y, compactSize.x, compactSize.y);
            }
            ToolPalettePanel palette = new(this, key, group?.Name ?? key[(key.IndexOf('/') + 1)..], initial);
            _palettes[key] = palette;
            ApplyCompact(palette);
            palette.Register();
            if (!_palettesVisible)
                palette.Close();
            Debug.Log($"[Tools] palette {key} dismounted");
        }

        // Closes the palette and puts the group back into the ribbon.
        public void Mount(string key)
        {
            if (!_palettes.Remove(key, out ToolPalettePanel? palette))
                return;
            palette.Unregister();
            if (FindGroup(key) is { } group)
                group.Detached = false;
            Debug.Log($"[Tools] palette {key} mounted");
        }

        // Brings the palette to the front and makes it pulse, showing palettes first when they are hidden.
        public void Locate(string key)
        {
            if (!_palettes.TryGetValue(key, out ToolPalettePanel? palette))
                return;
            if (!_palettesVisible)
            {
                SetPalettesVisible(true);
                Subsystem.Get<Tools>()?.Invalidate();
            }
            palette.Open();
            palette.Focus();
            palette.Ping();
            Debug.Log($"[Tools] palette {key} located");
        }

        // A palette's compact state (kept per group, also while it is mounted, so it comes back the same way).
        private void ApplyCompact(ToolPalettePanel palette)
        {
            if (!_compact.TryGetValue(palette.Key, out CompactLayout compact))
                return;
            palette.State.Compact = true;
            palette.State.Vertical = compact.Vertical;
            palette.State.NormalSize = compact.NormalSize;
            palette.RestoreAttach(compact.Attach);
        }

        internal void OnCompactChanged(ToolPalettePanel palette, Vector2 size)
        {
            RibbonPaletteState state = palette.State;
            if (state.Compact)
                _compact[palette.Key] = new CompactLayout(state.Vertical, state.NormalSize, _compact.GetValueOrDefault(palette.Key).Attach);
            else
                _compact.Remove(palette.Key);
            string shape = state.Compact ? (state.Vertical ? " vertical" : " horizontal") : string.Empty;
            Debug.Log(string.Create(CultureInfo.InvariantCulture,
                $"[Tools] palette {palette.Key} compact {(state.Compact ? "on" : "off")}{shape} size {size.x:0}x{size.y:0}"));
        }

        internal void OnAttachChanged(ToolPalettePanel palette, PaletteAttach? attach)
        {
            if (_compact.TryGetValue(palette.Key, out CompactLayout compact))
                _compact[palette.Key] = new CompactLayout(compact.Vertical, compact.NormalSize, attach);
            Debug.Log(attach is null
                ? $"[Tools] palette {palette.Key} detached"
                : string.Create(CultureInfo.InvariantCulture,
                    $"[Tools] palette {palette.Key} attached to {attach.Panel} {attach.Corner} offset {attach.Offset.x:0},{attach.Offset.y:0}"));
        }

        // Shows or hides every palette; hidden palettes stay dismounted.
        public void SetPalettesVisible(bool visible)
        {
            _palettesVisible = visible;
            foreach (ToolPalettePanel palette in _palettes.Values)
            {
                if (visible)
                    palette.Open();
                else
                    palette.Close();
            }
        }

        public JsonObject? SaveState()
        {
            JsonObject compact = new();
            foreach ((string key, CompactLayout layout) in _compact.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                JsonObject entry = new()
                {
                    ["vertical"] = layout.Vertical,
                    ["width"] = MathF.Round(layout.NormalSize.x),
                    ["height"] = MathF.Round(layout.NormalSize.y),
                };
                if (layout.Attach is PaletteAttach attach)
                    entry["attach"] = new JsonObject
                    {
                        ["panel"] = attach.Panel,
                        ["corner"] = attach.Corner.ToString(),
                        ["x"] = MathF.Round(attach.Offset.x),
                        ["y"] = MathF.Round(attach.Offset.y),
                    };
                compact[key] = entry;
            }
            return new JsonObject
            {
                ["palettes"] = LayoutState.Array(_palettes.Keys),
                ["palettesVisible"] = _palettesVisible,
                ["compactPalettes"] = compact,
            };
        }

        public void LoadState(JsonObject state)
        {
            _palettesVisible = LayoutState.Flag(state, "palettesVisible", true);
            _compact.Clear();
            if (state["compactPalettes"] is JsonObject compact)
                foreach ((string key, JsonNode? node) in compact)
                    if (node is JsonObject layout)
                        _compact[key] = new CompactLayout(LayoutState.Flag(layout, "vertical", false),
                            new Vector2(LayoutState.Number(layout, "width", 0.0f), LayoutState.Number(layout, "height", 0.0f)), ReadAttach(layout));
            foreach (ToolPalettePanel palette in _palettes.Values)
                ApplyCompact(palette);
            HashSet<string> keys = LayoutState.Texts(state, "palettes").ToHashSet();
            foreach (string key in _palettes.Keys.Where(k => !keys.Contains(k)).ToArray())
                Mount(key);
            foreach (string key in keys)
                if (!_palettes.ContainsKey(key))
                    Dismount(key);
            SetPalettesVisible(_palettesVisible);
        }

        private static PaletteAttach? ReadAttach(JsonObject layout)
        {
            if (layout["attach"] is not JsonObject attach || LayoutState.Text(attach, "panel") is not string panel || panel.Length == 0)
                return null;
            PanelCorner corner = Enum.TryParse(LayoutState.Text(attach, "corner"), out PanelCorner parsed) ? parsed : PanelCorner.TopLeft;
            return new PaletteAttach(panel, corner, new Vector2(LayoutState.Number(attach, "x", 0.0f), LayoutState.Number(attach, "y", 0.0f)));
        }

        // XG_UI_TEST_RIBBON_FLOAT=<category>/<group>[,<category>/<group>...][:locate][:size=<w>,<h>][:at=<x>,<y>][:header][:hide]
        // [:compact][:attach][:peek=<label>][:show=<panel title>][:normal]: dismounts the groups at frame 30 (size and at set
        // the palettes' first rect, relative to the main window), turns them compact at 45, attaches them to the panel under
        // them at 50, locates the first at 60, pins the flyout of the compact cell with that label at 75, hides every
        // palette at 90, turns compact off at 105 and focuses the panel with that title at 120 (an attached palette hides
        // when another tab covers its panel); header keeps the palettes' headers shown.
        private static class Test
        {
            private static readonly string[] _parts =
                (Environment.GetEnvironmentVariable("XG_UI_TEST_RIBBON_FLOAT") ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries);

            public static Vector2? InitialSize { get; private set; }
            public static Vector2? InitialPosition { get; private set; }

            private static Vector2? Pair(string part, string prefix)
            {
                if (!part.StartsWith(prefix, StringComparison.Ordinal))
                    return null;
                string[] numbers = part[prefix.Length..].Split(',');
                return numbers.Length == 2 && float.TryParse(numbers[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    && float.TryParse(numbers[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ? new Vector2(x, y) : null;
            }

            public static void Update(ToolsPanel panel, long frame)
            {
                if (_parts.Length == 0)
                    return;
                string[] keys = _parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (frame == 30)
                {
                    foreach (string part in _parts)
                    {
                        InitialSize = Pair(part, "size=") ?? InitialSize;
                        InitialPosition = Pair(part, "at=") ?? InitialPosition;
                    }
                    foreach (string key in keys)
                    {
                        panel.Dismount(key);
                        if (_parts.Contains("header") && panel._palettes.TryGetValue(key, out ToolPalettePanel? palette))
                            palette.State.AlwaysShowHeader = true;
                    }
                }
                if ((frame == 45 && _parts.Contains("compact")) || (frame == 105 && _parts.Contains("normal")))
                    foreach (string key in keys)
                        if (panel._palettes.TryGetValue(key, out ToolPalettePanel? palette))
                            palette.State.RequestCompact(frame == 45);
                if (frame == 50 && _parts.Contains("attach"))
                    foreach (string key in keys)
                        if (panel._palettes.TryGetValue(key, out ToolPalettePanel? palette))
                            palette.State.RequestAttach(true);
                if (frame == 120 && _parts.FirstOrDefault(p => p.StartsWith("show=", StringComparison.Ordinal)) is string show
                    && ImUI.RegisteredPanels.FirstOrDefault(p => p.Title == show["show=".Length..]) is Panel shown)
                {
                    shown.Open();
                    shown.Focus();
                    Debug.Log($"[Tools] focused {shown.Title}");
                }
                if (frame == 75 && _parts.FirstOrDefault(p => p.StartsWith("peek=", StringComparison.Ordinal)) is string peek)
                    foreach (string key in keys)
                        if (panel._palettes.TryGetValue(key, out ToolPalettePanel? palette))
                            palette.State.PinnedFlyout = peek["peek=".Length..];
                if (frame == 60 && _parts.Contains("locate") && keys.Length > 0)
                    panel.Locate(keys[0]);
                if (frame == 90 && _parts.Contains("hide"))
                {
                    panel.SetPalettesVisible(false);
                    Subsystem.Get<Tools>()?.Invalidate();
                    Debug.Log("[Tools] palettes hidden");
                }
            }
        }
    }
}
