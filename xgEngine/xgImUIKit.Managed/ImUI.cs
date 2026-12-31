// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using xg.math;

namespace xg.imui
{
    // Lifetime of everything this assembly registered with xgImUIKit.
    // ShutdownAll runs automatically when the owning load context unloads (hot reload); call it from module shutdown too.
    public static class ImUI
    {
        internal static readonly List<Panel> Panels = new();

        // Every registered managed panel, in registration order.
        public static IReadOnlyList<Panel> RegisteredPanels => Panels;

        // The registered panel with keyboard focus this frame, or null (inside a GUI callback only).
        public static Panel? FocusedPanel => Gui.InContext ? Gui.InputState.FocusedPanel : null;

        internal static Panel? FindPanel(nint handle)
        {
            if (handle == 0)
                return null;
            foreach (Panel panel in Panels)
                if (panel.Handle == handle)
                    return panel;
            return null;
        }
        private static readonly List<IDisposable> _resources = new();
        private static readonly ShellBarBinding?[] _shellBars = new ShellBarBinding?[2];
        private static bool? _compatible;

        static ImUI()
        {
            AssemblyLoadContext? context = AssemblyLoadContext.GetLoadContext(typeof(ImUI).Assembly);
            if (context is not null && context.IsCollectible)
                context.Unloading += _ => ShutdownAll();
        }

        public static uint NativeApiVersion => Native.GetApiVersion();

        internal static bool EnsureCompatible()
        {
            if (_compatible is bool known)
                return known;
            uint version = Native.GetApiVersion();
            _compatible = version >= Native.ApiVersion;
            if (_compatible != true)
                Debug.LogError($"xgImUIKit API version {version} is older than xgImUIKit.Managed requires ({Native.ApiVersion}); immediate UI disabled.");
            return _compatible.Value;
        }

        // Draws an editor shell bar with action every frame (an implicit row); null clears it.
        public static void SetShellBar(ShellBar bar, Action? action)
        {
            int index = (int)bar;
            _shellBars[index]?.Dispose();
            _shellBars[index] = action is not null && EnsureCompatible() ? new ShellBarBinding(bar, action) : null;
        }

        // Rebuilds the dock layout from the panel slots on the next frame.
        public static void ResetLayout() => Native.ResetLayout();

        // The window and docking layout as ImGui's ini text (for hosts that keep it in their own file); reading it
        // clears IsLayoutDirty.
        public static unsafe string GetLayoutText()
        {
            int size = Native.GetLayoutText(null, 0);
            if (size <= 0)
                return string.Empty;
            byte[] buffer = new byte[size + 1];
            fixed (byte* p = buffer)
                Native.GetLayoutText(p, buffer.Length);
            return System.Text.Encoding.UTF8.GetString(buffer, 0, size);
        }

        // Loads a saved layout and keeps it instead of the default dock layout on start.
        public static void SetLayoutText(string text) => Native.SetLayoutText(text);

        // True when windows moved, docked or resized since the layout was last read.
        public static bool IsLayoutDirty => Native.IsLayoutDirty() != 0;

        // Draws a 2 px outline around the editor shell's dock area; a zero alpha removes it.
        public static void SetDockOutline(Color32 color)
        {
            if (EnsureCompatible())
                Native.SetDockOutline(color);
        }

        // Whether a docked panel alone in its dock area hides its tab behind a grip bar (default true).
        public static void SetLonePanelGrip(bool enabled)
        {
            if (EnsureCompatible())
                Native.SetLonePanelGrip(enabled ? (byte)1 : (byte)0);
        }

        // The one switch for every animation of the editor's UI (Settings > Interface > Editor Animations). Code that animates
        // uses UIAnimation, which asks it.
        public static void SetAnimations(bool enabled)
        {
            if (EnsureCompatible())
                Native.SetAnimations(enabled ? (byte)1 : (byte)0);
        }

        // Whether an item is being dragged that other panels may take; set it every frame. Meanwhile resting on a tab opens it
        // and an opened auto-hide panel folds once the mouse leaves it.
        public static void SetItemDrag(bool dragging)
        {
            if (EnsureCompatible())
                Native.SetItemDrag(dragging ? (byte)1 : (byte)0);
        }

        // The dragged item is over a tab that opens when the mouse rests on it.
        public static bool IsItemDragOverTab => EnsureCompatible() && Native.IsItemDragOverTab() != 0;

        // Draws a renderer texture over everything in the main window this frame, without taking input. rect is relative to
        // the main window (PanelPlace); an outline with a zero alpha isn't drawn. Call it inside a GUI callback.
        public static unsafe void DrawOverlay(ulong textureId, Rect rect, Vector2 uv0, Vector2 uv1, Color32 outline) =>
            Native.DrawOverlayTexture(textureId, &rect, &uv0, &uv1, outline);

        public static bool IconTints { get; private set; } = true;

        // Whether icons drawn in the plain StyleColor.Icon take their own colour (default true).
        public static void SetIconTints(bool enabled)
        {
            if (!EnsureCompatible())
                return;
            Native.SetIconTints(enabled ? (byte)1 : (byte)0);
            IconTints = enabled;
        }

        internal static void Track(IDisposable resource) => _resources.Add(resource);
        internal static void Untrack(IDisposable resource) => _resources.Remove(resource);

        // Unregisters the panels and menu commands whose code lives in context (scripts that are about to unload).
        public static void UnregisterFrom(AssemblyLoadContext context)
        {
            for (int i = Panels.Count - 1; i >= 0; --i)
                if (AssemblyLoadContext.GetLoadContext(Panels[i].GetType().Assembly) == context)
                    Panels[i].Unregister();
            for (int i = _resources.Count - 1; i >= 0; --i)
                if (_resources[i] is MenuCommand command && command.BelongsTo(context))
                    command.Dispose();
        }

        public static void ShutdownAll()
        {
            for (int i = Panels.Count - 1; i >= 0; --i)
                Panels[i].Unregister();
            for (int i = _resources.Count - 1; i >= 0; --i)
                _resources[i].Dispose();
            Panels.Clear();
            _resources.Clear();
            Array.Clear(_shellBars);
        }

        private sealed unsafe class ShellBarBinding : IDisposable
        {
            private readonly ShellBar _bar;
            private readonly Action _action;
            private GCHandle _self;
            private bool _reported;

            public ShellBarBinding(ShellBar bar, Action action)
            {
                _bar = bar;
                _action = action;
                _self = GCHandle.Alloc(this, GCHandleType.Normal);
                Native.SetShellBar(bar, &Trampoline, GCHandle.ToIntPtr(_self));
                Track(this);
            }

            public void Dispose()
            {
                if (!_self.IsAllocated)
                    return;
                Native.SetShellBar(_bar, null, 0);
                _self.Free();
                Untrack(this);
            }

            [UnmanagedCallersOnly]
            private static void Trampoline(nint ctx, nint user)
            {
                if (GCHandle.FromIntPtr(user).Target is not ShellBarBinding binding)
                    return;
                nint previous = Gui.Enter(ctx);
                try
                {
                    binding._action();
                }
                catch (Exception e)
                {
                    if (!binding._reported)
                        Debug.LogException(e);
                    binding._reported = true;
                }
                finally
                {
                    Gui.Leave(previous);
                }
            }
        }
    }
}
