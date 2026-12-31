// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // A Tools ribbon group dismounted into its own floating window (a palette). It shows every item of the group, items
    // that don't apply to the selection disabled in place, so the palette keeps its shape. The window id is stable per
    // group, so ImGui's settings (kept in the editor layout) remember where it was.
    // Where a compact palette is attached: the target panel's title, the corner it keeps its offset from and that offset.
    internal sealed record PaletteAttach(string Panel, PanelCorner Corner, Vector2 Offset)
    {
        public static bool Same(PaletteAttach? a, PaletteAttach? b) =>
            a is null || b is null ? a is null && b is null
                : a.Panel == b.Panel && a.Corner == b.Corner && MathF.Abs(a.Offset.x - b.Offset.x) < 0.5f && MathF.Abs(a.Offset.y - b.Offset.y) < 0.5f;
    }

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
        private PaletteAttach? _pendingAttach;
        private int _pickFrames;
        private PaletteAttach? _reported;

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

        // Attaches to the panel with this title once it is registered (a restored layout).
        internal void RestoreAttach(PaletteAttach? attach)
        {
            _pendingAttach = attach;
            _reported = attach;
            _state.Attached = attach != null;
        }

        protected override void OnGUI()
        {
            if (!_owner.EnsureRibbon(!_owner.IsOpen))
                return;
            long left = _pingUntil - Environment.TickCount64;
            bool highlight = left > 0 && (!UIAnimation.Enabled || (left / BlinkMilliseconds) % 2 == 0);
            _owner.Ribbon.DrawPalette(_owner.FindGroup(Key) ?? _missing, _state, highlight);
            SetSizeLimits(_state.MinSize, _state.MaxSize);
            SetFrameAlpha(_state.FrameAlpha);
            if (_state.TakeSizeRequest(out Vector2 size))
                SetSize(size);
            if (_state.TakeCompactToggled())
                _owner.OnCompactChanged(this, size);
            SyncAttach();
        }

        private void SyncAttach()
        {
            if (_state.TakeAttachToggled())
            {
                _pendingAttach = null;
                if (_state.Attached)
                {
                    Attach();
                    _pickFrames = 2;
                }
                else
                {
                    Detach();
                }
            }
            if (_pendingAttach is PaletteAttach pending && ImUI.RegisteredPanels.FirstOrDefault(p => p.Title == pending.Panel) is Panel target)
            {
                Attach(target, pending.Corner, pending.Offset);
                _pendingAttach = null;
            }
            bool attached = TryGetAttach(out Panel? panel, out PanelCorner corner, out Vector2 offset);
            if (attached || _pickFrames == 0 || --_pickFrames == 0)
            {
                _pickFrames = 0;
                if (_pendingAttach == null)
                    _state.Attached = attached;
            }
            PaletteAttach? now = attached ? new PaletteAttach(panel!.Title, corner, offset) : null;
            if (_pendingAttach == null && !PaletteAttach.Same(now, _reported) && _pickFrames == 0)
            {
                _reported = now;
                _owner.OnAttachChanged(this, now);
            }
        }
    }
}
