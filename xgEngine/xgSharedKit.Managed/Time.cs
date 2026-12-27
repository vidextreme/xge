// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;

namespace xg
{
    // The engine's clock. Game time (DeltaTime, Elapsed) follows Scale; real time (the Unscaled values) doesn't.
    public static unsafe partial class Time
    {
        private static TimeState _none = new() { Scale = 1.0f, FixedAlpha = 1.0f };
        private static TimeState* _state;

        // The engine's own values, so reading one needs no call.
        public static ref readonly TimeState State
        {
            get
            {
                if (_state == null && ScriptRuntime._enginePtr != 0)
                    _state = XG_GetTimeState(ScriptRuntime._enginePtr);
                if (_state == null)
                    return ref _none;
                return ref *_state;
            }
        }

        // How fast the game runs: 1 is normal, 0.25 slow motion, 0 stands still (updates go on, with a DeltaTime of 0).
        // A new value counts from the next frame on.
        public static float Scale
        {
            get => State.Scale;
            set
            {
                if (!float.IsFinite(value) || value < 0.0f)
                    throw new ArgumentOutOfRangeException(nameof(value), "Time.Scale is 0 or more");
                if (ScriptRuntime._enginePtr != 0)
                    XG_SetTimeScale(ScriptRuntime._enginePtr, value);
            }
        }

        // Seconds this frame took.
        public static float DeltaTime => State.DeltaTime;
        public static float UnscaledDeltaTime => State.UnscaledDeltaTime;
        // Seconds since the engine started.
        public static double Elapsed => State.Elapsed;
        public static double UnscaledElapsed => State.UnscaledElapsed;
        public static ulong FrameCount => State.FrameCount;

        [LibraryImport("xgScriptNative")]
        private static partial TimeState* XG_GetTimeState(nint engine);

        [LibraryImport("xgScriptNative")]
        private static partial void XG_SetTimeScale(nint engine, float scale);
    }
}
