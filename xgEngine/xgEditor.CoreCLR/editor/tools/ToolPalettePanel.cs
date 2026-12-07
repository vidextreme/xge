// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // A Tools ribbon group dismounted into its own floating window (a palette). It shows every item of the group, items
    // that don't apply to the selection disabled in place, so the palette keeps its shape. The window id is stable per
    // group, so ImGui's settings (kept in the editor layout) remember where it was.
    public sealed class ToolPalettePanel : Panel
    {
        private const long PingMilliseconds = 1200;
        private const long BlinkMilliseconds = 150;

        private readonly ToolsPanel _owner;
        private readonly string _name;
        private readonly Rect _initial;
        private readonly RibbonGroup _missing;
        private readonly RibbonPaletteState _state = new();
        private long _pingUntil;

        public ToolPalettePanel(ToolsPanel owner, string key, string name, Rect initial)
        {
            _owner = owner;
            Key = key;
            _name = name;
            _initial = initial;
            _missing = new RibbonGroup { Name = name, Key = key, Detached = true };
        }

        public string Key { get; }
        public override string Title => $"{_name}###ToolPalette.{Key}";
        public override DockSlot Slot => DockSlot.Floating;
        public override PanelFlags Flags => PanelFlags.Palette | PanelFlags.NoPadding | PanelFlags.NoScrollbar;
        public override Rect? InitialRect => _initial;

        public RibbonPaletteState State => _state;

        public void Ping() => _pingUntil = Environment.TickCount64 + PingMilliseconds;

        protected override void OnGUI()
        {
            if (!_owner.EnsureRibbon(!_owner.IsOpen))
                return;
            long left = _pingUntil - Environment.TickCount64;
            bool highlight = left > 0 && (left / BlinkMilliseconds) % 2 == 0;
            _owner.Ribbon.DrawPalette(_owner.FindGroup(Key) ?? _missing, _state, highlight);
            SetSizeLimits(_state.MinSize, _state.MaxSize);
            SetFrameAlpha(_state.FrameAlpha);
            if (_state.TakeSizeRequest(out Vector2 size))
                SetSize(size);
            if (_state.TakeCompactToggled())
                _owner.OnCompactChanged(this, size);
        }
    }
}
