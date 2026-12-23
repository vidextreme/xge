// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace xg
{
    // Debug Standalone: holds a game's scripts back until a C# debugger is attached. The editor passes a file in
    // XGE_WAIT_FOR_DEBUGGER; the wait ends when a debugger attaches, when Enter is pressed in the game's window or when
    // that file is deleted, and the game deletes it then, which tells the editor that the scripts started. Any text in
    // the file asks the game to quit.
    internal static class DebuggerWait
    {
        public const string Variable = "XGE_WAIT_FOR_DEBUGGER";

        private const double SettleSeconds = 0.5;
        private const double CheckSeconds = 0.1;

        private static string _file = string.Empty;
        private static string _title = string.Empty;
        private static double _untilCheck;
        private static double _attached;

        public static bool IsWaiting { get; private set; }

        // Whether the scripts have to wait. Never in a native build, which a C# debugger can't attach to.
        public static bool Begin()
        {
            string? file = Environment.GetEnvironmentVariable(Variable);
            if (!RuntimeFeature.IsDynamicCodeSupported || string.IsNullOrEmpty(file) || !File.Exists(file) || Debugger.IsAttached)
                return false;
            _file = file;
            _title = MainWindow.Title;
            _attached = 0.0;
            _untilCheck = CheckSeconds;
            IsWaiting = true;
            MainWindow.Title = $"Waiting for a debugger - process {Environment.ProcessId} (Enter starts without one)";
            Debug.Log($"[Debugger] Waiting for a C# debugger to attach to process {Environment.ProcessId}; Enter in the game's window starts without one");
            return true;
        }

        // True once the scripts may start.
        public static bool Update(float deltaTime)
        {
            if (Debugger.IsAttached)
            {
                _attached += deltaTime;
                return _attached >= SettleSeconds && End("A debugger is attached");
            }
            _attached = 0.0;
            if (Input.KeyPressed(InputKey.Enter) || Input.KeyPressed(InputKey.KeypadEnter))
                return End("Started without a debugger");
            _untilCheck -= deltaTime;
            if (_untilCheck > 0.0)
                return false;
            _untilCheck = CheckSeconds;
            FileInfo file = new(_file);
            if (!file.Exists)
                return End("Started without a debugger");
            if (file.Length > 0)
                ScriptRuntime.RequestQuit();
            return false;
        }

        private static bool End(string reason)
        {
            IsWaiting = false;
            MainWindow.Title = _title;
            Debug.Log($"[Debugger] {reason}; starting the scripts");
            try
            {
                File.Delete(_file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Debugger] {e.Message}");
            }
            return true;
        }
    }
}
