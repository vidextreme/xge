// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg.math;

namespace xg.imui
{
    // Base class for managed panels (dockable, listed in the Window menu). Mirrors native xg::imui::Panel.
    //
    //   sealed class StatsPanel : Panel
    //   {
    //       public override string Title => "Stats";
    //       public override DockSlot Slot => DockSlot.Right;
    //       protected override void OnGUI() { Gui.Label("Hello"); }
    //   }
    //   Panel.Open<StatsPanel>();
    public abstract unsafe class Panel
    {
        private const int MaxReportedErrors = 3;

        private nint _handle;
        private GCHandle _self;
        private int _errorCount;

        public abstract string Title { get; }
        public virtual string? MenuPath => null;
        public virtual DockSlot Slot => DockSlot.Floating;
        public virtual Icon PanelIcon => Icon.None;
        public virtual PanelFlags Flags => PanelFlags.None;
        // Initial position and size for floating panels, relative to the main window. Null keeps the default.
        public virtual Rect? InitialRect => null;

        public bool IsRegistered => _handle != 0;
        internal nint Handle => _handle;
        public bool IsOpen => _handle != 0 && Native.IsPanelOpen(_handle) != 0;

        protected abstract void OnGUI();
        // Right after the panel was registered, before it is first drawn: for SetTabButton and SetTint.
        protected virtual void OnRegistered() { }
        protected virtual void OnEnable() { }
        protected virtual void OnDisable() { }
        // Called once when the panel is unregistered (explicitly or by ImUI.ShutdownAll). Release owned resources here.
        protected virtual void OnDestroy() { }

        // Registers a new panel of type T, or returns the already registered one.
        public static T Open<T>() where T : Panel, new()
        {
            foreach (Panel existing in ImUI.Panels)
            {
                if (existing is T found)
                {
                    found.Open();
                    return found;
                }
            }
            var panel = new T();
            panel.Register();
            return panel;
        }

        public bool Register()
        {
            if (_handle != 0)
                return true;
            if (!ImUI.EnsureCompatible())
                return false;

            _self = GCHandle.Alloc(this, GCHandleType.Normal);
            NativePanelDesc desc = default;
            desc.Size = (uint)sizeof(NativePanelDesc);
            desc.Slot = Slot;
            desc.PanelIcon = PanelIcon;
            desc.Flags = Flags;
            desc.OnGUI = &GUITrampoline;
            desc.OnOpen = &OpenTrampoline;
            desc.OnClose = &CloseTrampoline;
            desc.User = GCHandle.ToIntPtr(_self);
            desc.InitialRect = InitialRect ?? default;

            ImUI.Panels.Add(this);
            fixed (byte* title = Utf8.Encode(Title.AsSpan(), 0))
            fixed (byte* menu = Utf8.Encode(MenuPath, 1))
            {
                desc.Title = title;
                desc.MenuPath = menu;
                _handle = Native.RegisterPanel(&desc);
            }

            if (_handle == 0)
            {
                ImUI.Panels.Remove(this);
                _self.Free();
                Debug.LogError($"Panel '{Title}' could not be registered.");
                return false;
            }
            OnRegistered();
            return true;
        }

        public void Unregister()
        {
            if (_handle == 0)
                return;
            Native.UnregisterPanel(_handle);
            _handle = 0;
            ImUI.Panels.Remove(this);
            if (_self.IsAllocated)
                _self.Free();
            try
            {
                OnDestroy();
            }
            catch (Exception e)
            {
                ReportError(e);
            }
        }

        public void Open() { if (_handle != 0) Native.OpenPanel(_handle); }
        public void Close() { if (_handle != 0) Native.ClosePanel(_handle); }
        public void Focus() { if (_handle != 0) Native.FocusPanel(_handle); }
        // Docks the panel into its slot on the next frame, even when the layout file remembers it floating.
        public void Dock() { if (_handle != 0) Native.DockPanel(_handle); }
        // A docked panel fills the main dock area, or the floating window it is docked in, while this is true.
        public bool IsFullscreen => _handle != 0 && Native.IsPanelFullscreen(_handle) != 0;
        // Returns whether the panel is fullscreen now: one that doesn't share its window with docked panels can't be.
        public bool SetFullscreen(bool fullscreen) => _handle != 0 && Native.SetPanelFullscreen(_handle, fullscreen ? (byte)1 : (byte)0) != 0;
        // False when the panel has no window yet.
        public bool TryGetPlace(out PanelPlace place)
        {
            NativePanelPlace native = new() { Size = (uint)sizeof(NativePanelPlace) };
            bool found = _handle != 0 && Native.GetPanelPlace(_handle, &native) != 0;
            place = new PanelPlace(native.Docked != 0, native.Content, native.Fullscreen, native.Viewport, ImUI.FindPanel(native.Shown));
            return found;
        }
        public void Repaint() { if (_handle != 0) Native.RequestRepaint(_handle); }

        // Limits the floating window's size every frame (a max component <= 0 = no limit; all zero clears them).
        public void SetSizeLimits(Vector2 minSize, Vector2 maxSize)
        {
            if (_handle != 0)
                Native.SetPanelSizeLimits(_handle, &minSize, &maxSize);
        }

        // Resizes the floating window on the next frame.
        public void SetSize(Vector2 size)
        {
            if (_handle != 0)
                Native.SetPanelSize(_handle, &size);
        }

        // Palettes: alpha of the window frame (0..1), applied on the next draw; the content stays opaque.
        public void SetFrameAlpha(float alpha) { if (_handle != 0) Native.SetPanelFrameAlpha(_handle, alpha); }

        // A small button on the panel's tab, after its name: faint until the mouse is over it, clear while on. Icon.None
        // removes it. Take its clicks with TakeTabButton in OnGUI.
        public void SetTabButton(Icon icon, bool on, string tooltip)
        {
            if (_handle != 0)
                Native.SetPanelTabButton(_handle, icon, on ? (byte)1 : (byte)0, tooltip);
        }

        // True once after a click on the tab's button, which also shows the panel.
        public bool TakeTabButton() => _handle != 0 && Native.TakePanelTabButton(_handle) != 0;

        // Marks the panel: its tab in this colour, a line around its content and a faint wash over it. Null = none.
        public void SetTint(Color32? color)
        {
            if (_handle != 0)
                Native.SetPanelTint(_handle, color ?? default);
        }

        // Palettes: attaches the window to target (null = the panel under the window's centre, picked on the next draw):
        // it keeps offset from target's corner, stays inside it and hides while target isn't shown.
        public void Attach(Panel? target = null, PanelCorner corner = PanelCorner.TopLeft, Vector2 offset = default)
        {
            if (_handle == 0 || (target != null && target._handle == 0))
                return;
            PanelAttachAbi attach = new() { Size = (uint)sizeof(PanelAttachAbi), Corner = corner, Target = target?._handle ?? 0, Offset = offset };
            Native.SetPanelAttach(_handle, &attach);
        }

        public void Detach() { if (_handle != 0) Native.SetPanelAttach(_handle, null); }

        // The panel this palette is attached to now, with its corner and offset.
        public bool TryGetAttach(out Panel? target, out PanelCorner corner, out Vector2 offset)
        {
            target = null;
            corner = PanelCorner.TopLeft;
            offset = default;
            if (_handle == 0)
                return false;
            PanelAttachAbi attach = new() { Size = (uint)sizeof(PanelAttachAbi) };
            if (Native.GetPanelAttach(_handle, &attach) == 0)
                return false;
            foreach (Panel panel in ImUI.Panels)
                if (panel._handle == attach.Target)
                    target = panel;
            corner = attach.Corner;
            offset = attach.Offset;
            return target != null;
        }

        private static Panel? FromUser(nint user) =>
            user == 0 ? null : GCHandle.FromIntPtr(user).Target as Panel;

        [UnmanagedCallersOnly]
        private static void GUITrampoline(nint ctx, nint user)
        {
            Panel? window = FromUser(user);
            if (window is null)
                return;
            nint previous = Gui.Enter(ctx);
            try
            {
                window.OnGUI();
            }
            catch (Exception e)
            {
                window.ReportError(e);
            }
            finally
            {
                Gui.Leave(previous);
            }
        }

        [UnmanagedCallersOnly]
        private static void OpenTrampoline(nint user)
        {
            Panel? window = FromUser(user);
            try
            {
                window?.OnEnable();
            }
            catch (Exception e)
            {
                window?.ReportError(e);
            }
        }

        [UnmanagedCallersOnly]
        private static void CloseTrampoline(nint user)
        {
            Panel? window = FromUser(user);
            try
            {
                window?.OnDisable();
            }
            catch (Exception e)
            {
                window?.ReportError(e);
            }
        }

        private void ReportError(Exception e)
        {
            ++_errorCount;
            if (_errorCount <= MaxReportedErrors)
                Debug.LogException(e);
            if (_errorCount == MaxReportedErrors)
                Debug.LogWarning($"Panel '{Title}': further exceptions are suppressed.");
        }
    }
}
