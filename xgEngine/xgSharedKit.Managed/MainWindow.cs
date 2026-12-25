// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;

namespace xg
{
    // The engine's main window (position, size, maximized, fullscreen) and the displays' work areas.
    public static unsafe partial class MainWindow
    {
        private const string NativeLib = "xgScriptNative";
        private const uint FlagMaximized = 1;
        private const uint FlagFullscreen = 2;

        public readonly record struct State(int X, int Y, int Width, int Height, bool Maximized, bool Fullscreen);
        public readonly record struct Display(int X, int Y, int Width, int Height, int WorkX, int WorkY, int WorkWidth, int WorkHeight, float DpiScale);

        [StructLayout(LayoutKind.Sequential)]
        private struct StateAbi
        {
            public int X;
            public int Y;
            public int Width;
            public int Height;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorAbi
        {
            public int X, Y, Width, Height;
            public int WorkX, WorkY, WorkWidth, WorkHeight;
            public float DpiScale;
        }

        public static string Title
        {
            get => ScriptRuntime._enginePtr == 0 ? string.Empty : Marshal.PtrToStringUTF8(XG_GetMainWindowTitle(ScriptRuntime._enginePtr)) ?? string.Empty;
            set
            {
                if (ScriptRuntime._enginePtr != 0)
                    XG_SetMainWindowTitle(ScriptRuntime._enginePtr, value);
            }
        }

        public static bool TryGet(out State state)
        {
            state = default;
            StateAbi abi;
            if (ScriptRuntime._enginePtr == 0 || !XG_GetMainWindowState(ScriptRuntime._enginePtr, &abi))
                return false;
            state = new State(abi.X, abi.Y, abi.Width, abi.Height, (abi.Flags & FlagMaximized) != 0, (abi.Flags & FlagFullscreen) != 0);
            return true;
        }

        public static bool Set(State state)
        {
            if (ScriptRuntime._enginePtr == 0)
                return false;
            StateAbi abi = new()
            {
                X = state.X, Y = state.Y, Width = state.Width, Height = state.Height,
                Flags = (state.Maximized ? FlagMaximized : 0) | (state.Fullscreen ? FlagFullscreen : 0),
            };
            return XG_SetMainWindowState(ScriptRuntime._enginePtr, &abi);
        }

        // While held, the user's close requests don't close the window; poll TakeCloseRequest and call
        // ScriptRuntime.RequestQuit to close it.
        public static void HoldCloseRequests(bool hold)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_HoldCloseRequests(ScriptRuntime._enginePtr, hold);
        }

        // Whether the user asked to close the window since the last call.
        public static bool TakeCloseRequest() => ScriptRuntime._enginePtr != 0 && XG_TakeCloseRequest(ScriptRuntime._enginePtr);

        public static void BringToFront()
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_BringMainWindowToFront(ScriptRuntime._enginePtr);
        }

        public static IReadOnlyList<Display> Displays
        {
            get
            {
                MonitorAbi* monitors = stackalloc MonitorAbi[16];
                int count = XG_GetMonitors(monitors, 16);
                List<Display> list = new(Math.Max(count, 0));
                for (int i = 0; i < count; i++)
                {
                    MonitorAbi m = monitors[i];
                    list.Add(new Display(m.X, m.Y, m.Width, m.Height, m.WorkX, m.WorkY, m.WorkWidth, m.WorkHeight, m.DpiScale));
                }
                return list;
            }
        }

        [LibraryImport(NativeLib, EntryPoint = "XG_GetMainWindowTitle")]
        private static partial nint XG_GetMainWindowTitle(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_SetMainWindowTitle", StringMarshalling = StringMarshalling.Utf8)]
        private static partial void XG_SetMainWindowTitle(nint engine, string title);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetMainWindowState")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_GetMainWindowState(nint engine, StateAbi* state);

        [LibraryImport(NativeLib, EntryPoint = "XG_SetMainWindowState")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_SetMainWindowState(nint engine, StateAbi* state);

        [LibraryImport(NativeLib, EntryPoint = "XG_HoldCloseRequests")]
        private static partial void XG_HoldCloseRequests(nint engine, [MarshalAs(UnmanagedType.U1)] bool hold);

        [LibraryImport(NativeLib, EntryPoint = "XG_TakeCloseRequest")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_TakeCloseRequest(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_BringMainWindowToFront")]
        private static partial void XG_BringMainWindowToFront(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetMonitors")]
        private static partial int XG_GetMonitors(MonitorAbi* monitors, int maxCount);
    }
}
